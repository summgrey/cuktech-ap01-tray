using System.Collections.Generic;

namespace CuktechTray;

/// <summary>
/// 定时关闭的执行端：谁去关、关成什么样，由上层决定（真机是 <see cref="HubTimerSink"/>，
/// 自测里换成假的）。把它抽出来只有一个目的 —— <see cref="TimerService"/> 的调度逻辑
/// 能在不连充电器的情况下用 <c>--timer-selftest</c> 跑一遍。
/// </summary>
internal interface ITimerSink
{
    /// <summary>这台现在能不能执行（连上了、认证完了）。</summary>
    bool CanRun(string deviceId);

    /// <summary>真去关。</summary>
    Task<(bool Ok, string Error)> ApplyAsync(DeviceProfile profile, TimerRule rule);
}

/// <summary>真机执行端：找到这台设备的连接，按规则关掉端口（PIID 16）。</summary>
internal sealed class HubTimerSink : ITimerSink
{
    private readonly Func<string, IDeviceView?> _lookup;

    public HubTimerSink(DeviceHub hub) : this(hub.ViewOf) { }

    /// <summary>给自测用：不经过 <see cref="DeviceHub"/>，直接塞一个假的视图进来。</summary>
    internal HubTimerSink(Func<string, IDeviceView?> lookup) => _lookup = lookup;

    public bool CanRun(string deviceId) => _lookup(deviceId) is { IsReady: true };

    public async Task<(bool Ok, string Error)> ApplyAsync(DeviceProfile profile, TimerRule rule)
    {
        var view = _lookup(profile.Id);
        if (view is null) return (false, "这台现在没连着");
        if (!view.IsReady) return (false, "还没连上充电器");

        // issue #11 高危：这里原来是「拿缓存里的 PortSwitch（默认 0x0F）自己算 mask & ~bit，再整块写回」。
        // 那份缓存是 DeviceClient 认证后 GET 一次得来的，GET 失败就被吞掉、停在默认的 0x0F，
        // 于是「只关 C1」会把用户早就关掉的 C2/C3/A 一起打开 —— 定时关闭变成定时全开。
        // 现在两条路都不再依赖缓存：关单个口走 SetPortEnabledAsync（先读设备当前值 → 改这一位 → 写回 → 回读校验），
        // 关全部口直接写 0x00（全关不需要知道当前状态，怎么写都是全关）。
        if (rule.Port is < 0 or > 3)
        {
            var all = await view.SetPortSwitchAsync(0).ConfigureAwait(false);
            return (all.Ok, all.Error ?? "");
        }
        var one = await view.SetPortEnabledAsync(rule.Port, false).ConfigureAwait(false);
        return (one.Ok, one.Error ?? "");
    }
}

/// <summary>
/// 「到点关掉输出」的调度器（0.6.1）。由 TrayApp 的 100ms 定时器按秒闸门驱动，
/// 每秒过一遍所有设备上存着的 <see cref="TimerRule"/>。
///
/// 三条必须记住的行为：
/// 1. 时间基准是墙钟（<c>DateTime.Now</c>），不是 TickCount —— 睡眠时计数值停走，墙钟才靠谱；
/// 2. 睡过头 / 程序没开时，2 小时以内的补执行一次，超过 2 小时直接作废并弹气泡说明（别半夜突然断电）；
/// 3. 到点时没连上不算失败：挂着等（每 tick 重试），最多等 5 分钟，等不到再作废并弹气泡。
/// </summary>
internal sealed class TimerService
{
    private static readonly TimeSpan PendingLimit = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan LateLimit = TimeSpan.FromHours(2);

    // 下面三个是 internal 而不是 private：自测要把等待时间调小，否则跑一遍要等 9 秒。
    /// <summary>一次「到点执行」最多试几次（0.6.3）。写失败以前一次就放弃，用户以为关了其实没关。</summary>
    internal static int Attempts = 3;

    /// <summary>两次尝试之间歇多久（蓝牙命令本身有 4 次回读校验，太密会自己打自己）。</summary>
    internal static TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

    /// <summary>一次性规则整轮失败后，隔多久再补一次（2 小时宽限窗内都算数）。</summary>
    internal static TimeSpan RetryBackoff = TimeSpan.FromSeconds(30);

    private readonly Settings _settings;
    private readonly ITimerSink _sink;
    private readonly Action<string, string> _balloon;

    // 下面三张表都由 _gate 保护：Tick 在 UI 线程上跑，而「真去关」在后台线程上跑。
    private readonly object _gate = new();
    private readonly Dictionary<TimerRule, DateTime> _pending = new();   // 到点但还没连上
    private readonly HashSet<TimerRule> _running = new();                // 正在写（别让下一 tick 又开一轮）
    private readonly Dictionary<TimerRule, DateTime> _retryAt = new();    // 整轮失败后，下次可以再试的时刻

    /// <summary>最近一次「真去关」的后台任务（自测里要等它跑完才好断言）。</summary>
    private Task _lastRun = Task.CompletedTask;

    public TimerService(Settings settings, ITimerSink sink, Action<string, string> balloon)
    {
        _settings = settings;
        _sink = sink;
        _balloon = balloon;
    }

    /// <summary>等最后一次执行跑完（只有自测用得上；正常运行时它自己跑）。</summary>
    internal Task WaitIdle() => _lastRun;

    /// <summary>正在等连接的那几条（界面/日志用）。</summary>
    public int PendingCount
    {
        get { lock (_gate) return _pending.Count; }
    }

    /// <summary>每秒调一次。</summary>
    public void Tick(DateTime now)
    {
        foreach (var profile in _settings.Devices.ToArray())
        {
            if (profile.Timers.Count == 0) continue;
            foreach (var rule in profile.Timers.ToArray())
            {
                try { Consider(profile, rule, now); }
                catch (Exception ex) { LogSink.Write("[timer] tick: " + ex.Message); }
            }
        }
    }

    private void Consider(DeviceProfile profile, TimerRule rule, DateTime now)
    {
        // 上一轮还在写（蓝牙一次要几秒）：等它出结果，别再开一轮。
        // 整轮失败过的，按 RetryBackoff 歇一会儿再补 —— 不这样的话写失败会变成每秒一次的刷屏重试。
        lock (_gate)
        {
            if (_running.Contains(rule)) return;
            if (_retryAt.TryGetValue(rule, out var next) && now < next) return;
        }

        // 每天重复的那条：今天已经执行过就不再执行（否则 5 分钟宽限窗里会连着响好几次）
        if (rule.Repeats && rule.LastFireUnix > 0)
        {
            var last = DateTimeOffset.FromUnixTimeSeconds(rule.LastFireUnix).LocalDateTime;
            if (last.Date == now.Date) return;
        }

        var due = rule.Due(now);
        if (due is null)
        {
            Drop(profile, rule);
            LogSink.Write("[timer] drop device=" + profile.DisplayName + " 过期没执行 " + rule.WhenLabel + " " + rule.WhatLabel);
            _balloon("有个定时没执行", profile.DisplayName + " 的「" + rule.WhenLabel + "」过去太久了，已经取消。");
            return;
        }
        if (due.Value > now) return;

        if (!_sink.CanRun(profile.Id))
        {
            DateTime since;
            lock (_gate)
            {
                if (!_pending.TryGetValue(rule, out since)) { _pending[rule] = now; since = now; }
            }
            if (now - since >= PendingLimit)
            {
                Drop(profile, rule);
                LogSink.Write("[timer] fail device=" + profile.DisplayName + " 等了 5 分钟还没连上，放弃 " + rule.WhenLabel);
                _balloon("定时关闭没执行", profile.DisplayName + " 一直没连上，这次算了。");
            }
            return;
        }

        Fire(profile, rule, now);
    }

    /// <summary>
    /// 到点执行。issue #11 高危之二：这里以前是「先把 LastFireUnix 记上、一次性规则当场删掉、Save 落盘」，
    /// 然后才去写设备。写失败了什么都不回滚 —— 规则已经没了、时间戳已经记了，
    /// 用户以为到了一个点就会关，其实那次什么都没关，而且再也不会关。
    /// 现在改成 3 次尝试（每次间隔 3 秒）都成功之后才记账；失败按重复/一次性分开处理（见下）。
    /// </summary>
    private void Fire(DeviceProfile profile, TimerRule rule, DateTime now)
    {
        lock (_gate) { _pending.Remove(rule); _running.Add(rule); }

        string what = rule.WhatLabel;
        LogSink.Write("[timer] fire device=" + profile.DisplayName + " action=" + what + " when=" + rule.WhenLabel);

        _lastRun = Task.Run(async () =>
        {
            string err = "";
            for (int attempt = 1; attempt <= Attempts; attempt++)
            {
                bool ok;
                try
                {
                    (ok, err) = await _sink.ApplyAsync(profile, rule).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ok = false;
                    err = ex.GetType().Name + ": " + ex.Message;
                }

                if (ok) { MarkDone(profile, rule, now, what); return; }

                LogSink.Write("[timer] run 第 " + attempt + "/" + Attempts + " 次没成功 device="
                    + profile.DisplayName + " action=" + what + " err=" + err);
                if (attempt < Attempts)
                {
                    try { await Task.Delay(RetryDelay).ConfigureAwait(false); } catch { }
                }
            }

            MarkFailed(profile, rule, now, what, err);
        });
    }

    /// <summary>真关掉了：这时候才记「已执行 / 删规则 / 落盘」，顺序反过来就是 issue #11 那个坑。</summary>
    private void MarkDone(DeviceProfile profile, TimerRule rule, DateTime now, string what)
    {
        rule.LastFireUnix = new DateTimeOffset(now).ToUnixTimeSeconds();
        if (!rule.Repeats) profile.Timers.Remove(rule);
        _settings.Save();
        lock (_gate) { _running.Remove(rule); _retryAt.Remove(rule); }
        LogSink.Write("[timer] run device=" + profile.DisplayName + " action=" + what + " ok=True");
        _balloon("定时关闭已执行", profile.DisplayName + " 已经" + what + "（" + rule.WhenLabel + "）。");
    }

    /// <summary>
    /// 整轮都失败了。两条不同的处理：
    /// · 每天重复的：记上今天执行过（不然 5 分钟宽限窗里会连着响），弹一次气泡说没关成；
    /// · 一次性的：规则留在原地，30 秒后再补一次（设备可能刚好被别的连接占着）。
    ///   补到什么时候算完？规则自己有过期时间 —— 超过 2 小时 Consider 就会 Drop 它并弹气泡，不会无限重试。
    /// </summary>
    private void MarkFailed(DeviceProfile profile, TimerRule rule, DateTime now, string what, string err)
    {
        lock (_gate)
        {
            _running.Remove(rule);
            _retryAt[rule] = now + RetryBackoff;
        }

        if (rule.Repeats)
        {
            rule.LastFireUnix = new DateTimeOffset(now).ToUnixTimeSeconds();
            _settings.Save();
            LogSink.Write("[timer] run device=" + profile.DisplayName + " action=" + what + " ok=False（今天不再试）err=" + err);
            _balloon("定时关闭没成功", profile.DisplayName + " " + what + " 失败：" + err + "。今天不会再试了。");
            return;
        }

        LogSink.Write("[timer] run device=" + profile.DisplayName + " action=" + what + " ok=False（"
            + (int)RetryBackoff.TotalSeconds + " 秒后再补一次）err=" + err);
        _balloon("定时关闭没成功", profile.DisplayName + " " + what + " 失败：" + err + "。稍后自动再试。");
    }

    private void Drop(DeviceProfile profile, TimerRule rule)
    {
        lock (_gate) { _pending.Remove(rule); _running.Remove(rule); _retryAt.Remove(rule); }
        if (profile.Timers.Remove(rule)) _settings.Save();
    }

    // ==================== 自测（不连真机） ====================

    /// <summary>纯内存自测：<c>--timer-selftest</c>。把 Due() 的时间算子和调度三条行为都跑一遍。</summary>
    internal static class SelfTest
    {
        public static int Run()
        {
            int bad = 0;
            void Check(bool ok, string what)
            {
                if (ok) return;
                bad++;
                LogSink.Write("[timer-selftest] 失败：" + what);
            }

            var now = new DateTime(2026, 11, 30, 21, 0, 0);

            // 1) 「N 分钟后」：按建立时刻 + N 算，跟 tick 的时刻无关
            var after = new TimerRule
            {
                Kind = "after",
                Minutes = 30,
                CreatedUnix = new DateTimeOffset(now).ToUnixTimeSeconds(),
            };
            Check(after.Due(now) == now.AddMinutes(30), "after: 30 分钟后");
            Check(after.Due(now.AddMinutes(10)) == now.AddMinutes(30), "after: 中途算出来的时刻不变");
            Check(after.Due(now.AddHours(3)) is null, "after: 超过 2 小时应当作废");
            Check(after.Due(now.AddMinutes(30)) == now.AddMinutes(30), "after: 正点应当触发");
            Check(!after.Repeats, "after: 不重复");

            // 2) 「今天 22:30」一次性：时刻锚在建规则的那一刻，睡着了就作废，不会顺延到明天
            var at2230 = now.Date.AddHours(22).AddMinutes(30);
            var clock = new TimerRule
            {
                Kind = "clock",
                AtLocal = "22:30",
                CreatedUnix = new DateTimeOffset(now).ToUnixTimeSeconds(),
            };
            Check(clock.Due(now) == at2230, "clock: 今天的 22:30");
            Check(clock.Due(at2230) == at2230, "clock: 正点触发");
            Check(clock.Due(now.Date.AddHours(23)) == at2230, "clock: 过了 1 小时还在宽限窗内（补执行）");
            Check(clock.Due(now.Date.AddDays(1).AddHours(3)) is null, "clock: 过了 2 小时作废");
            Check(clock.Due(now.Date.AddDays(5)) is null, "clock: 隔了好几天更要作废");
            Check(clock.WhenLabel == "22:30", "clock: 文案");

            // 3) 「每天 07:00」
            var daily = new TimerRule { Kind = "clock", AtLocal = "07:00", Daily = true };
            Check(daily.Due(now) == now.Date.AddDays(1).AddHours(7), "daily: 今天 07:00 已过就是明天");
            Check(daily.Due(now.Date.AddHours(6)) == now.Date.AddHours(7), "daily: 今天还没到就是今天");
            Check(daily.Repeats, "daily: 重复");

            // 4) 调度行为：没连上先挂着，连上了就执行并删掉
            var settings = new Settings();
            var profile = new DeviceProfile { Mac = "AA:BB:CC:DD:EE:FF", TokenHex = "00112233445566778899aabb" };
            var rule = new TimerRule
            {
                Kind = "after",
                Minutes = 1,
                CreatedUnix = new DateTimeOffset(now).ToUnixTimeSeconds(),
            };
            profile.Timers.Add(rule);
            settings.Devices.Add(profile);

            var sink = new FakeSink { Ready = false };
            var svc = new TimerService(settings, sink, (_, _) => { });
            svc.Tick(now);                                  // 还没到点
            Check(sink.Applied == 0, "调度: 没到点不执行");

            svc.Tick(now.AddMinutes(1));                     // 到点了，但没连上
            Check(sink.Applied == 0, "调度: 没连上先等着");
            Check(svc.PendingCount == 1, "调度: 挂起计数");
            Check(profile.Timers.Count == 1, "调度: 挂着时规则还在");

            sink.Ready = true;
            svc.Tick(now.AddMinutes(2));                     // 连上了，补执行
            svc.WaitIdle().GetAwaiter().GetResult();          // 关的动作在后台跑，等它跑完再断言
            Check(sink.Applied == 1, "调度: 连上后补执行");
            Check(profile.Timers.Count == 0, "调度: 一次性规则执行完就删");
            Check(svc.PendingCount == 0, "调度: 挂起清空");
            Check(sink.LastPort == -1, "调度: 关全部口时传 -1");

            // 5) 挂 5 分钟还连不上就作废
            var p2 = new DeviceProfile { Mac = "AA:BB:CC:DD:EE:01", TokenHex = "00112233445566778899aabb" };
            p2.Timers.Add(new TimerRule
            {
                Kind = "after",
                Minutes = 1,
                CreatedUnix = new DateTimeOffset(now).ToUnixTimeSeconds(),
            });
            settings.Devices.Add(p2);
            var sink2 = new FakeSink { Ready = false };
            var svc2 = new TimerService(settings, sink2, (_, _) => { });
            svc2.Tick(now.AddMinutes(1));
            svc2.Tick(now.AddMinutes(5));
            Check(p2.Timers.Count == 1, "调度: 5 分钟以内还留着");
            svc2.Tick(now.AddMinutes(6));
            Check(p2.Timers.Count == 0, "调度: 等不到就作废");

            // 6) 写失败要重试，而且「成功了才记账」（issue #11 高危之二）
            var oldAttempts = Attempts;
            var oldDelay = RetryDelay;
            var oldBackoff = RetryBackoff;
            Attempts = 3;
            RetryDelay = TimeSpan.FromMilliseconds(20);
            RetryBackoff = TimeSpan.Zero;
            try
            {
                var p3 = new DeviceProfile { Mac = "AA:BB:CC:DD:EE:02", TokenHex = "00112233445566778899aabb" };
                var r3 = new TimerRule { Kind = "after", Minutes = 1, CreatedUnix = new DateTimeOffset(now).ToUnixTimeSeconds() };
                p3.Timers.Add(r3);
                // 每段自测用自己的一份 settings：Tick 会遍历所有设备，共用会把上一段留下的规则也算进来。
                var st3 = new Settings();
                st3.Devices.Add(p3);
                var sink3 = new FakeSink { Ready = true, FailTimes = 1 };   // 第一次失败、第二次成功
                var svc3 = new TimerService(st3, sink3, (_, _) => { });
                svc3.Tick(now.AddMinutes(1));
                svc3.WaitIdle().GetAwaiter().GetResult();
                Check(sink3.Applied == 2, "重试: 第一次失败后应当再试一次（实际 " + sink3.Applied + " 次）");
                Check(p3.Timers.Count == 0, "重试: 成功后一次性规则才删");
                Check(r3.LastFireUnix == new DateTimeOffset(now.AddMinutes(1)).ToUnixTimeSeconds(), "重试: 成功后记下执行时刻");

                // 7) 三次都失败：一次性规则不许当场删掉（否则用户以为关了、其实永远没人再关）
                var p4 = new DeviceProfile { Mac = "AA:BB:CC:DD:EE:03", TokenHex = "00112233445566778899aabb" };
                var r4 = new TimerRule { Kind = "after", Minutes = 1, CreatedUnix = new DateTimeOffset(now).ToUnixTimeSeconds() };
                p4.Timers.Add(r4);
                var st4 = new Settings();
                st4.Devices.Add(p4);
                var sink4 = new FakeSink { Ready = true, FailTimes = 99 };
                var svc4 = new TimerService(st4, sink4, (_, _) => { });
                svc4.Tick(now.AddMinutes(1));
                svc4.WaitIdle().GetAwaiter().GetResult();
                Check(sink4.Applied == 3, "失败: 应当试满 3 次（实际 " + sink4.Applied + " 次）");
                Check(p4.Timers.Count == 1, "失败: 一次性规则要留在原地等补执行");
                Check(r4.LastFireUnix == 0, "失败: 不许把没关成的记成已执行");

                // 8) 每天重复的失败：当天不再试，但要记上「今天已经轮过了」
                var p5 = new DeviceProfile { Mac = "AA:BB:CC:DD:EE:04", TokenHex = "00112233445566778899aabb" };
                var r5 = new TimerRule { Kind = "clock", AtLocal = "20:59", Daily = true };
                p5.Timers.Add(r5);
                var st5 = new Settings();
                st5.Devices.Add(p5);
                var sink5 = new FakeSink { Ready = true, FailTimes = 99 };
                var svc5 = new TimerService(st5, sink5, (_, _) => { });
                svc5.Tick(now);                                            // 20:59 已过 1 分钟，落在宽限窗里
                svc5.WaitIdle().GetAwaiter().GetResult();
                int after1 = sink5.Applied;
                svc5.Tick(now.AddSeconds(61));                             // 一分钟后再来一次 tick：不该再写
                svc5.WaitIdle().GetAwaiter().GetResult();
                Check(after1 > 0, "重复: 到点应当尝试写");
                Check(sink5.Applied == after1, "重复: 失败后当天不再重复写（" + after1 + " -> " + sink5.Applied + "）");

                // 9) HubTimerSink 现在的写法：单口只走「读-改-写」的单口接口，关全部口才整块写 0x00
                var view = new FakeView { Ready = true, PortSwitch = 0x01 };  // 只有 C1 开着，C2/C3/A 是用户关掉的
                var sink9 = new HubTimerSink(_ => view);
                var p9 = new DeviceProfile { Mac = "AA:BB:CC:DD:EE:05", TokenHex = "00112233445566778899aabb" };
                var one = new TimerRule { Kind = "after", Minutes = 1, Port = 0 };
                var ok1 = sink9.ApplyAsync(p9, one).GetAwaiter().GetResult();
                Check(ok1.Ok, "单口: 应当成功");
                Check(view.EnabledCalls == 1 && view.EnabledPort == 0 && !view.EnabledValue, "单口: 走 SetPortEnabledAsync(C1, false)");
                Check(view.MaskCalls == 0, "单口: 不许再用整块掩码写回（那会把用户关掉的其它口打开）");
                var all = new TimerRule { Kind = "after", Minutes = 1, Port = -1 };
                var ok2 = sink9.ApplyAsync(p9, all).GetAwaiter().GetResult();
                Check(ok2.Ok, "全部口: 应当成功");
                Check(view.MaskCalls == 1 && view.Mask == 0, "全部口: 直接写 0x00");
            }
            finally
            {
                Attempts = oldAttempts;
                RetryDelay = oldDelay;
                RetryBackoff = oldBackoff;
            }

            LogSink.Write("[timer-selftest] " + (bad == 0 ? "ok 时间算子/挂起/补执行/作废/重试/单口 全过" : "failed " + bad));
            return bad == 0 ? 0 : 1;
        }

        private sealed class FakeSink : ITimerSink
        {
            public bool Ready;
            public int Applied;
            public int LastPort = int.MinValue;

            /// <summary>前 N 次执行故意失败（0 = 一直成功，99 = 一直失败）。</summary>
            public int FailTimes;

            public bool CanRun(string deviceId) => Ready;

            public Task<(bool Ok, string Error)> ApplyAsync(DeviceProfile profile, TimerRule rule)
            {
                Applied++;
                LastPort = rule.Port;
                if (Applied <= FailTimes) return Task.FromResult((false, "假失败（自测）"));
                return Task.FromResult((true, ""));
            }
        }

        /// <summary>假的设备视图：只记「调了哪个接口、参数是什么」，用来验证 HubTimerSink 的写法。</summary>
        private sealed class FakeView : IDeviceView
        {
            public bool Ready = true;
            public int PortSwitch;
            public int EnabledCalls, EnabledPort, MaskCalls, Mask;

            public event Action<Snapshot>? Updated { add { } remove { } }
            public Snapshot Last => new();
            int IDeviceView.PortSwitch => PortSwitch;
            public int SceneMode => -1;
            public bool IsReady => Ready;
            public DeviceSettingsState DeviceSettings => new();
            public event Action<DeviceSettingsState>? SettingsUpdated { add { } remove { } }
            public bool Capturing => false;
            public int CapturePort => -1;
            public CaptureAccumulator? CaptureStats => null;
            public CaptureResult? LastCapture => null;
            public event Action<CaptureAccumulator>? CaptureUpdated { add { } remove { } }
            public event Action<CaptureResult>? CaptureFinished { add { } remove { } }

            public Task<DeviceClient.ControlResult> SetPortEnabledAsync(int portIndex, bool enabled, CancellationToken ct = default)
            {
                EnabledCalls++;
                EnabledPort = portIndex;
                EnabledValue = enabled;
                return Task.FromResult(DeviceClient.ControlResult.Success());
            }

            public Task<DeviceClient.ControlResult> SetPortSwitchAsync(int mask, CancellationToken ct = default)
            {
                MaskCalls++;
                Mask = mask;
                return Task.FromResult(DeviceClient.ControlResult.Success());
            }

            public Task<DeviceClient.ControlResult> SetSceneModeAsync(int mode, CancellationToken ct = default) => Task.FromResult(DeviceClient.ControlResult.Success());
            public Task<DeviceClient.ControlResult> RefreshSceneModeAsync(CancellationToken ct = default) => Task.FromResult(DeviceClient.ControlResult.Success());
            public Task<DeviceClient.ControlResult> RefreshAsync(CancellationToken ct = default) => Task.FromResult(DeviceClient.ControlResult.Success());
            public Task<DeviceSettingsState> ReadDeviceSettingsAsync(CancellationToken ct = default) => Task.FromResult(new DeviceSettingsState());
            public Task<DeviceClient.ControlResult> SetScreenTimeoutAsync(int value, CancellationToken ct = default) => Task.FromResult(DeviceClient.ControlResult.Success());
            public Task<DeviceClient.ControlResult> SetIdleScreenOffAsync(bool on, CancellationToken ct = default) => Task.FromResult(DeviceClient.ControlResult.Success());
            public Task<DeviceClient.ControlResult> SetScreenLockAsync(bool on, CancellationToken ct = default) => Task.FromResult(DeviceClient.ControlResult.Success());
            public Task<DeviceClient.ControlResult> SetUsbLowCurrentAsync(bool on, CancellationToken ct = default) => Task.FromResult(DeviceClient.ControlResult.Success());
            public Task<DeviceClient.ControlResult> SetLanguageAsync(int value, CancellationToken ct = default) => Task.FromResult(DeviceClient.ControlResult.Success());
            public Task<DeviceClient.ControlResult> SetProtocolAsync(int portIndex, ProtocolCap cap, bool on, CancellationToken ct = default) => Task.FromResult(DeviceClient.ControlResult.Success());
            public Task<DeviceClient.ControlResult> SetCountdownAsync(int portIndex, int minutes, CancellationToken ct = default) => Task.FromResult(DeviceClient.ControlResult.Success());
            public DeviceClient.ControlResult StartCapture(int portIndex) => DeviceClient.ControlResult.Success();
            public void StopCapture() { }

            public bool EnabledValue;
        }
    }
}
