using System.Globalization;
using System.Text;
using System.Text.Json;
using CuktechLogin;

namespace CuktechTray;

/// <summary>
/// 电能基站万象屏 AP01（njcuk.enstor.ap01，10/15 号电能基站通用）的云端后端 —— 方案 B。
///
/// 为什么单独写一个客户端，而不是改 DeviceClient：
/// · 原 DeviceClient 是给 10 号 Ultra 充电器写的：BLE MIoT、SIID=2、PIID 1..4 各 4 字节；
/// · AP01 是 Wi-Fi 设备，米家能力挂在万象屏上，数据结构完全不同：
///   SIID=4（charger）19 个属性，端口信息是 u32（高字节电压×10、次高字节电流×10），
///   开关是 PIID 2/5/8/10 四个 bool，模式是 PIID 1（1 AI / 2 极速单充 / 3 均衡输出 / 4 自定义）；
/// · 数据通道走米家云 RPC：POST /app/home/rpc/{did}，method=get_properties / set_properties。
///   这是 interli3/cuktech-ap01-workbench 的 power_reader.py 验证过的路径（5 秒一采，延迟 1~5 秒）。
///
/// 能做的：4 个 USB 口（C1/C2/C3/A）的 V/A/W、总功率、每口开关、场景模式、曲线/托盘/任务栏；
/// 不能做的（协议里没有，不是没实现）：4 个 AC 插口的数据和单独开关、设备端倒计时、
/// 快充协议位掩码、屏幕语言/方向锁等 10 号 Ultra 专有设置、单口采集（5 秒一采精度不够）。
/// </summary>
internal sealed class Ap01DeviceClient : IDeviceClient
{
    // ---- AP01 MIoT spec（home.miot-spec.com/spec/njcuk.enstor.ap01）----
    private const int SiidCharger = 4;

    private const int PiidSceneMode = 1;
    private static readonly int[] SwitchPiids = { 2, 5, 8, 10 };   // C1 / C2 / C3 / A 口开关（bool）
    private static readonly int[] InfoPiids = { 4, 7, 9, 11 };     // C1 / C2 / C3 / A 口信息（u32）
    private const int PiidTotalPower = 16;                         // 总功率 u8（W），只读
    private const int PiidModelType = 18;                          // 1=TA1208(10号) 2=TA1408(15号)，只读

    /// <summary>AP01 充电模式（PIID 1）。和 10 号 Ultra 的四档不是一套语义，不能混用。</summary>
    public static readonly (int Value, string Name, string Hint)[] Modes =
    {
        (1, "AI 智配", "插上什么就按什么给，自动分配功率"),
        (2, "极速单充", "只给一路快充，其余让路"),
        (3, "均衡输出", "多口平分功率"),
        (4, "自定义", "每口上限要在米家 App 里设"),
    };

    private const int MinPollMs = 5000;   // 云端 RPC 不建议快于 5 秒（参考实现就是 5 秒）
    private const int MaxPollMs = 30000;

    private readonly DeviceProfile _profile;
    private readonly Settings _settings;
    private readonly SynchronizationContext? _ui;
    private readonly SemaphoreSlim _cmdLock = new(1, 1);

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private volatile XiaomiClient? _rpc;
    private int _pollMs = MinPollMs;

    private volatile bool _ready;
    private int _portSwitch = 0x0F;
    private int _sceneMode = -1;
    private int _modelType;

    private DeviceSettingsState _deviceSettings = new();

    public Ap01DeviceClient(DeviceProfile profile, Settings settings, SynchronizationContext? ui)
    {
        _profile = profile;
        _settings = settings;
        _ui = ui;
    }

    public DeviceProfile Profile => _profile;

    public event Action<Snapshot>? Updated;
    public event Action<DeviceSettingsState>? SettingsUpdated;
    public event Action<CaptureAccumulator>? CaptureUpdated;
    public event Action<CaptureResult>? CaptureFinished;

    public Snapshot Last { get; private set; } = new();
    public int PortSwitch => Volatile.Read(ref _portSwitch);
    public int SceneMode => Volatile.Read(ref _sceneMode);
    public bool IsReady => _ready;
    public DeviceSettingsState DeviceSettings => _deviceSettings;

    // 单口采集：云端 5 秒一采，算出来的 Wh 误差太大，这一版不做
    public bool Capturing => false;
    public int CapturePort => -1;
    public CaptureAccumulator? CaptureStats => null;
    public CaptureResult? LastCapture => null;

    // ==================== 生命周期 ====================

    public void Start()
    {
        _pollMs = Math.Clamp(_settings.PollMs, MinPollMs, MaxPollMs);
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    public void Restart()
    {
        // 云端没有持久连接：停掉当前循环、重建会话后重新开始
        _ = Task.Run(async () =>
        {
            try { await StopAsync().ConfigureAwait(false); } catch { }
            try { Start(); } catch { }
        });
    }

    public async Task StopAsync()
    {
        try { _cts?.Cancel(); } catch { }
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); } catch { }
        }
        _rpc?.Dispose();
        _rpc = null;
        _ready = false;
    }

    private async Task RunAsync(CancellationToken ct)
    {
        PublishStatus("正在连接米家云…", connected: false, ready: false);

        int failures = 0;
        while (!ct.IsCancellationRequested)
        {
            XiaomiClient? rpc = null;
            try
            {
                string sessionPath = SecretFile.SessionPath();
                if (!File.Exists(sessionPath))
                {
                    PublishDisconnected("还没有米家登录会话 · 右键「重新配置设备」扫码");
                    _ready = false;
                    await DelayAsync(5000, ct).ConfigureAwait(false);
                    continue;
                }

                rpc = new XiaomiClient();
                rpc.LoadSession(sessionPath);
                if (!rpc.IsLoggedIn)
                {
                    rpc.Dispose();
                    PublishDisconnected("米家登录会话不完整 · 右键「重新配置设备」重新扫码");
                    _ready = false;
                    await DelayAsync(5000, ct).ConfigureAwait(false);
                    continue;
                }

                _rpc = rpc;
                _ready = true;
                failures = 0;

                while (!ct.IsCancellationRequested)
                {
                    var tick = DateTime.UtcNow;
                    bool ok;
                    await _cmdLock.WaitAsync(ct).ConfigureAwait(false);
                    try { ok = await RefreshLockedAsync(rpc, ct).ConfigureAwait(false); }
                    finally { _cmdLock.Release(); }

                    if (!ok)
                    {
                        // 单次失败不换会话（云端偶发超时很常见），连续失败才重来
                        failures++;
                        Log($"[ap01] 轮询失败 #{failures}");
                        if (failures >= 3)
                        {
                            PublishDisconnected("米家云连续无响应 · 正在重试（也可能登录已失效）");
                            break;
                        }
                    }
                    else
                    {
                        failures = 0;
                    }

                    int spent = (int)(DateTime.UtcNow - tick).TotalMilliseconds;
                    await DelayAsync(Math.Max(500, _pollMs - spent), ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log("[ap01] 会话异常: " + ex.GetType().Name + ": " + ex.Message);
                PublishDisconnected("米家云连接失败 · 正在重试");
                _ready = false;
                await DelayAsync(5000, ct).ConfigureAwait(false);
            }
            finally
            {
                if (ReferenceEquals(_rpc, rpc)) _rpc = null;
                _ready = false;
                try { rpc?.Dispose(); } catch { }
            }
        }
    }

    private static async Task DelayAsync(int ms, CancellationToken ct)
    {
        try { await Task.Delay(ms, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
    }

    // ==================== 轮询与解码 ====================

    /// <summary>读一遍 SIID 4 的全部核心属性，组装 Snapshot 并发布。调用方必须已持有 _cmdLock。</summary>
    private async Task<bool> RefreshLockedAsync(XiaomiClient rpc, CancellationToken ct)
    {
        var props = new List<(int Siid, int Piid)>
        {
            (SiidCharger, PiidSceneMode),
            (SiidCharger, SwitchPiids[0]), (SiidCharger, SwitchPiids[1]),
            (SiidCharger, SwitchPiids[2]), (SiidCharger, SwitchPiids[3]),
            (SiidCharger, InfoPiids[0]), (SiidCharger, InfoPiids[1]),
            (SiidCharger, InfoPiids[2]), (SiidCharger, InfoPiids[3]),
            (SiidCharger, PiidTotalPower),
            (SiidCharger, PiidModelType),
        };

        var res = await rpc.RpcAsync(_profile.Did, "get_properties", BuildGetParams(props), ct).ConfigureAwait(false);
        if (res is null) return false;
        if (!IsCodeZero(res.Value))
        {
            Log("[ap01] get_properties 非 0: " + Short(res.Value.GetRawText()));
            return false;
        }

        var map = CollectValues(res.Value);
        if (map is null || map.Count == 0) return false;

        Publish(BuildSnapshot(map));
        return true;
    }

    private Snapshot BuildSnapshot(Dictionary<(int Siid, int Piid), JsonElement> map)
    {
        int oldMask = Volatile.Read(ref _portSwitch);
        int newMask = 0;
        int mode = Volatile.Read(ref _sceneMode);
        int modelType = _modelType;

        if (map.TryGetValue((SiidCharger, PiidSceneMode), out var mv) && TryInt(mv, out int m)) mode = m;
        if (map.TryGetValue((SiidCharger, PiidModelType), out var tv) && TryInt(tv, out int t)) modelType = t;

        var snap = new Snapshot
        {
            Connected = true,
            Status = "已连接（米家云）",
            Firmware = modelType switch
            {
                2 => "TA1408（15 号电能基站）· AP01",
                1 => "TA1208（10 号电能基站）· AP01",
                _ => "AP01 · 万象屏",
            },
            SceneMode = mode,
            At = DateTime.Now,
        };

        for (int i = 0; i < 4; i++)
        {
            var p = snap.Ports[i];
            bool enabled = (oldMask & (1 << i)) != 0;
            if (map.TryGetValue((SiidCharger, SwitchPiids[i]), out var sv) && TryBool(sv, out bool en))
            {
                enabled = en;
            }
            else
            {
                // 开关项读不到时不要把上次状态清零：宁可显示上次值，别让 UI 以为口被关了
                Log($"[ap01] 没读到 {Snapshot.PortNames[i]} 开关，沿用上次值");
            }

            p.Enabled = enabled;
            if (enabled) newMask |= 1 << i;

            p.HasData = false;
            p.Idle = true;
            p.State = 0;
            p.Code = 0;
            if (map.TryGetValue((SiidCharger, InfoPiids[i]), out var iv) && TryUInt32(iv, out uint raw))
            {
                DecodePort(raw, out double volts, out double amps);
                double watts = Math.Round(volts * amps, 1);
                p.HasData = true;
                p.Volts = volts;
                p.Amps = amps;
                p.Watts = watts;
                // 零压零流 = 没插东西 / 没输出；有电压没电流（待机）算 Idle 但仍有读数
                p.Idle = watts <= 0.05 && volts <= 0.05;
            }
        }

        Volatile.Write(ref _portSwitch, newMask);
        Volatile.Write(ref _sceneMode, mode);
        _modelType = modelType;
        return snap;
    }

    /// <summary>
    /// AP01 端口 u32 解码（与 interli3/cuktech-ap01-workbench docs/08 一致，已和原厂屏对照）：
    /// 最高字节 = 电压 × 10，次高字节 = 电流 × 10；低 16 位是别的字段，不参与计算。
    /// 例：0xC30F1703 → 19.5V / 1.5A / 29.25W。
    /// </summary>
    internal static void DecodePort(uint raw, out double volts, out double amps)
    {
        volts = ((raw >> 24) & 0xFF) / 10.0;
        amps = ((raw >> 16) & 0xFF) / 10.0;
    }

    /// <summary>
    /// 命令行实测（--ap01-live）：不带界面，用 settings.json 里的 AP01 档案跑一遍云端轮询，
    /// 把快照写进日志后退出。只读，不写任何设备属性。返回 0 = 连上且四口都有读数。
    /// </summary>
    internal static async Task<int> LiveProbeAsync(Settings settings)
    {
        var profile = settings.Devices.FirstOrDefault(d => d.IsAp01);
        if (profile is null)
        {
            Log("[ap01-live] settings.json 里没有 AP01 设备档案");
            return 2;
        }

        var client = new Ap01DeviceClient(profile, settings, null);
        client.Updated += snap => Log("[ap01-live] 更新: " + DescribeSnapshot(snap));
        client.Start();
        for (int i = 0; i < 60 && !client.Last.Connected; i++)
        {
            try { await Task.Delay(250).ConfigureAwait(false); } catch { break; }
        }
        var last = client.Last;
        Log("[ap01-live] 最终: " + DescribeSnapshot(last));
        await client.StopAsync().ConfigureAwait(false);
        return last.Connected && last.Ports.Any(p => p.HasData) ? 0 : 1;
    }

    private static string DescribeSnapshot(Snapshot s)
    {
        var sb = new StringBuilder();
        sb.Append($"connected={s.Connected} status={s.Status} fw={s.Firmware} mode={s.SceneMode} mask=0x{s.PortSwitch:X2} total={s.TotalWatts:F1}W");
        for (int i = 0; i < 4; i++)
        {
            var p = s.Ports[i];
            sb.Append($" | {p.Name} enabled={(p.Enabled ? "1" : "0")} has={p.HasData} {p.Volts:F1}V/{p.Amps:F1}A/{p.Watts:F1}W");
        }
        if (!string.IsNullOrEmpty(s.Error)) sb.Append(" err=" + s.Error);
        return sb.ToString();
    }

    /// <summary>离线自测：解码样本 + 模式表。--multi-selftest 会调用。</summary>
    internal static bool SelfTest(out string report)
    {
        var sb = new StringBuilder();
        int bad = 0;
        void Check(string what, bool ok)
        {
            if (!ok) { bad++; sb.Append("失败:" + what + " "); }
        }

        DecodePort(0xC30F1703u, out double v, out double a);
        Check("0xC30F1703 解出 19.5V", Math.Abs(v - 19.5) < 1e-9);
        Check("0xC30F1703 解出 1.5A", Math.Abs(a - 1.5) < 1e-9);
        Check("0xC30F1703 功率 29.25W", Math.Abs(v * a - 29.25) < 1e-9);

        DecodePort(0, out double v0, out double a0);
        Check("0 解出 0V/0A", v0 == 0 && a0 == 0);

        DecodePort(0xDC640000u, out double v1, out double a1);   // 22.0V 10.0A
        Check("0xDC640000 解出 22.0V/10.0A", Math.Abs(v1 - 22.0) < 1e-9 && Math.Abs(a1 - 10.0) < 1e-9);

        Check("模式 4 档", Modes.Length == 4 && Modes[0].Value == 1 && Modes[3].Value == 4);

        report = sb.Length == 0 ? "ok" : sb.ToString();
        return bad == 0;
    }

    // ==================== JSON / 解析小工具 ====================

    private static string Q(string s) => MiCrypto.JsonQuote(s);

    private string BuildGetParams(IEnumerable<(int Siid, int Piid)> props)
    {
        var sb = new StringBuilder("[");
        bool first = true;
        foreach (var (siid, piid) in props)
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append("{\"did\":").Append(Q(_profile.Did))
              .Append(",\"siid\":").Append(siid)
              .Append(",\"piid\":").Append(piid).Append('}');
        }
        sb.Append(']');
        return sb.ToString();
    }

    private string BuildSetParams(int siid, int piid, string valueJson)
        => "[{\"did\":" + Q(_profile.Did) + ",\"siid\":" + siid + ",\"piid\":" + piid + ",\"value\":" + valueJson + "}]";

    private static Dictionary<(int, int), JsonElement>? CollectValues(JsonElement res)
    {
        if (!res.TryGetProperty("result", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var map = new Dictionary<(int, int), JsonElement>();
        foreach (var row in arr.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            if (!row.TryGetProperty("code", out var c) || !TryInt(c, out int code) || code != 0) continue;
            if (!row.TryGetProperty("siid", out var s) || !TryInt(s, out int siid)) continue;
            if (!row.TryGetProperty("piid", out var p) || !TryInt(p, out int piid)) continue;
            if (row.TryGetProperty("value", out var v)) map[(siid, piid)] = v;
        }
        return map;
    }

    private static bool IsCodeZero(JsonElement res)
        => res.ValueKind == JsonValueKind.Object && res.TryGetProperty("code", out var c) && TryInt(c, out int v) && v == 0;

    private static bool TryInt(JsonElement el, out int value)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value)) return true;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
        value = 0;
        return false;
    }

    private static bool TryUInt32(JsonElement el, out uint value)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetUInt32(out value)) return true;
        if (el.ValueKind == JsonValueKind.String && uint.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value)) return true;
        value = 0;
        return false;
    }

    private static bool TryBool(JsonElement el, out bool value)
    {
        if (el.ValueKind == JsonValueKind.True) { value = true; return true; }
        if (el.ValueKind == JsonValueKind.False) { value = false; return true; }
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int n)) { value = n != 0; return true; }
        value = false;
        return false;
    }

    private static string Short(string s) => s.Length <= 160 ? s : s[..160] + "…";

    // ==================== 控制：端口开关 / 场景模式 ====================

    public async Task<DeviceClient.ControlResult> SetPortEnabledAsync(int portIndex, bool enabled, CancellationToken ct = default)
    {
        if (portIndex is < 0 or > 3) return Fail("端口序号只能是 0~3（C1/C2/C3/A）");
        var rpc = _rpc;
        if (rpc is null) return Fail("还没连上米家云，请等面板显示「已连接」");
        if (!await _cmdLock.WaitAsync(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false)) return Fail("上一条命令还没回来，稍后再试");
        try
        {
            string val = enabled ? "true" : "false";
            var res = await rpc.RpcAsync(_profile.Did, "set_properties", BuildSetParams(SiidCharger, SwitchPiids[portIndex], val), ct).ConfigureAwait(false);
            string? err = DescribeSetError(res);
            if (err is not null) return Fail(err);

            var back = await ReadOneLockedAsync(rpc, SiidCharger, SwitchPiids[portIndex], ct).ConfigureAwait(false);
            if (back is null || !TryBool(back.Value, out bool now)) return Fail("已写入，但回读失败，实际状态未知（等下一轮刷新）");

            await RefreshLockedAsync(rpc, ct).ConfigureAwait(false);
            if (now != enabled) return Fail($"设备回读是「{(now ? "开" : "关")}」（请求「{(enabled ? "开" : "关")}」）");
            return Success();
        }
        catch (OperationCanceledException) { return Fail("操作被取消"); }
        catch (Exception ex) { return Fail(Humanize(ex)); }
        finally { _cmdLock.Release(); }
    }

    public async Task<DeviceClient.ControlResult> SetPortSwitchAsync(int mask, CancellationToken ct = default)
    {
        var rpc = _rpc;
        if (rpc is null) return Fail("还没连上米家云，请等面板显示「已连接」");
        if (!await _cmdLock.WaitAsync(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false)) return Fail("上一条命令还没回来，稍后再试");
        try
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < 4; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"did\":").Append(Q(_profile.Did))
                  .Append(",\"siid\":").Append(SiidCharger)
                  .Append(",\"piid\":").Append(SwitchPiids[i])
                  .Append(",\"value\":").Append((mask & (1 << i)) != 0 ? "true" : "false").Append('}');
            }
            sb.Append(']');

            var res = await rpc.RpcAsync(_profile.Did, "set_properties", sb.ToString(), ct).ConfigureAwait(false);
            string? err = DescribeSetError(res);
            if (err is not null) return Fail(err);

            if (!await RefreshLockedAsync(rpc, ct).ConfigureAwait(false)) return Fail("已写入，但回读失败，实际状态未知");
            int now = Volatile.Read(ref _portSwitch);
            if (now != (mask & 0x0F)) return Fail($"设备回读掩码是 0x{now:X2}（请求 0x{mask & 0x0F:X2}）");
            return Success();
        }
        catch (OperationCanceledException) { return Fail("操作被取消"); }
        catch (Exception ex) { return Fail(Humanize(ex)); }
        finally { _cmdLock.Release(); }
    }

    public async Task<DeviceClient.ControlResult> SetSceneModeAsync(int mode, CancellationToken ct = default)
    {
        if (mode == 4) return Fail("「自定义」要在米家 App 里设每口上限，这里只能切 AI 智配 / 极速单充 / 均衡输出");
        if (mode is < 1 or > 3) return Fail("充电模式只有 1~4（AI 智配 / 极速单充 / 均衡输出 / 自定义）");
        var rpc = _rpc;
        if (rpc is null) return Fail("还没连上米家云，请等面板显示「已连接」");
        if (!await _cmdLock.WaitAsync(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false)) return Fail("上一条命令还没回来，稍后再试");
        try
        {
            var res = await rpc.RpcAsync(_profile.Did, "set_properties",
                BuildSetParams(SiidCharger, PiidSceneMode, mode.ToString(CultureInfo.InvariantCulture)), ct).ConfigureAwait(false);
            string? err = DescribeSetError(res);
            if (err is not null) return Fail(err);

            var back = await ReadOneLockedAsync(rpc, SiidCharger, PiidSceneMode, ct).ConfigureAwait(false);
            if (back is null || !TryInt(back.Value, out int now)) return Fail("已写入，但回读失败，实际模式未知");
            Volatile.Write(ref _sceneMode, now);
            await RefreshLockedAsync(rpc, ct).ConfigureAwait(false);
            if (now != mode) return Fail($"设备只接受了模式 {now}（请求 {mode}）");
            return Success();
        }
        catch (OperationCanceledException) { return Fail("操作被取消"); }
        catch (Exception ex) { return Fail(Humanize(ex)); }
        finally { _cmdLock.Release(); }
    }

    public async Task<DeviceClient.ControlResult> RefreshSceneModeAsync(CancellationToken ct = default)
    {
        var rpc = _rpc;
        if (rpc is null) return Fail("还没连上米家云");
        if (!await _cmdLock.WaitAsync(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false)) return Fail("设备正忙，稍后再试");
        try
        {
            var back = await ReadOneLockedAsync(rpc, SiidCharger, PiidSceneMode, ct).ConfigureAwait(false);
            if (back is null || !TryInt(back.Value, out int now)) return Fail("没读到当前充电模式");
            Volatile.Write(ref _sceneMode, now);
            var snap = Last.Clone();
            snap.SceneMode = now;
            Publish(snap);
            return Success();
        }
        catch (OperationCanceledException) { return Fail("操作被取消"); }
        catch (Exception ex) { return Fail(Humanize(ex)); }
        finally { _cmdLock.Release(); }
    }

    public async Task<DeviceClient.ControlResult> RefreshAsync(CancellationToken ct = default)
    {
        var rpc = _rpc;
        if (rpc is null) return Fail("还没连上米家云");
        if (!await _cmdLock.WaitAsync(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false)) return Fail("设备正忙，稍后再试");
        try
        {
            bool ok = await RefreshLockedAsync(rpc, ct).ConfigureAwait(false);
            return ok ? Success() : Fail("米家云这次没返回读数");
        }
        catch (OperationCanceledException) { return Fail("操作被取消"); }
        catch (Exception ex) { return Fail(Humanize(ex)); }
        finally { _cmdLock.Release(); }
    }

    /// <summary>读单个属性（调用方须持有 _cmdLock）。</summary>
    private async Task<JsonElement?> ReadOneLockedAsync(XiaomiClient rpc, int siid, int piid, CancellationToken ct)
    {
        var res = await rpc.RpcAsync(_profile.Did, "get_properties", BuildGetParams(new[] { (siid, piid) }), ct).ConfigureAwait(false);
        if (res is null || !IsCodeZero(res.Value)) return null;
        var map = CollectValues(res.Value);
        return map is not null && map.TryGetValue((siid, piid), out var v) ? v : null;
    }

    /// <summary>set_properties 的响应体检：null=成功，否则返回一句人话。</summary>
    private static string? DescribeSetError(JsonElement? res)
    {
        if (res is null) return "米家云没有响应（网络断了，或登录已失效，可右键「重新配置设备」重扫）";
        var r = res.Value;
        if (r.ValueKind != JsonValueKind.Object) return "米家云返回了看不懂的内容";
        if (!r.TryGetProperty("code", out var c) || !TryInt(c, out int top) || top != 0)
        {
            string msg = r.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
            return $"米家云拒绝（code={c} {msg}）".Trim();
        }
        if (r.TryGetProperty("result", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in arr.EnumerateArray())
            {
                if (row.TryGetProperty("code", out var rc) && TryInt(rc, out int code) && code != 0)
                    return $"设备拒绝写入（属性 code={code}）";
            }
        }
        return null;
    }

    // ==================== 设备设置：AP01 这版不做 ====================

    public Task<DeviceSettingsState> ReadDeviceSettingsAsync(CancellationToken ct = default)
        => Task.FromResult(_deviceSettings);

    private static Task<DeviceClient.ControlResult> UnsupportedSettings()
        => Task.FromResult(Fail("AP01 云端版暂不支持这项设置，请在米家 App 里改（后续版本再加）"));

    public Task<DeviceClient.ControlResult> SetScreenTimeoutAsync(int value, CancellationToken ct = default) => UnsupportedSettings();
    public Task<DeviceClient.ControlResult> SetIdleScreenOffAsync(bool on, CancellationToken ct = default) => UnsupportedSettings();
    public Task<DeviceClient.ControlResult> SetScreenLockAsync(bool on, CancellationToken ct = default) => UnsupportedSettings();
    public Task<DeviceClient.ControlResult> SetUsbLowCurrentAsync(bool on, CancellationToken ct = default) => UnsupportedSettings();
    public Task<DeviceClient.ControlResult> SetLanguageAsync(int value, CancellationToken ct = default) => UnsupportedSettings();
    public Task<DeviceClient.ControlResult> SetProtocolAsync(int portIndex, ProtocolCap cap, bool on, CancellationToken ct = default) => UnsupportedSettings();
    public Task<DeviceClient.ControlResult> SetCountdownAsync(int portIndex, int minutes, CancellationToken ct = default) => UnsupportedSettings();

    // ==================== 单口采集：云端 5 秒一采，暂不做 ====================

    public DeviceClient.ControlResult StartCapture(int portIndex)
        => Fail("AP01 云端版暂不支持单口采集（米家云 5 秒一采，算电量误差太大）");

    public void StopCapture() { }

    // ==================== 发布 ====================

    private void Publish(Snapshot snap)
    {
        Last = snap;
        Post(() => Updated?.Invoke(snap));
    }

    private void PublishStatus(string status, bool connected, bool ready)
    {
        _ready = ready;
        var snap = Last.Clone();
        snap.Status = status;
        snap.Connected = connected;
        Publish(snap);
    }

    private void PublishDisconnected(string error)
    {
        var snap = Last.Clone();
        snap.Connected = false;
        snap.Status = "未连接";
        snap.Error = error;
        foreach (var p in snap.Ports)
        {
            p.HasData = false;
            p.Idle = true;
        }
        Publish(snap);
    }

    private void Post(Action a)
    {
        if (_ui is null) a();
        else _ui.Post(_ => a(), null);
    }

    private static DeviceClient.ControlResult Success() => DeviceClient.ControlResult.Success();
    private static DeviceClient.ControlResult Fail(string error) => DeviceClient.ControlResult.Fail(error);

    private static string Humanize(Exception ex) => ex switch
    {
        TimeoutException => "米家云超时，稍后再试",
        IOException => "网络不可用，稍后再试",
        _ => "请求失败：" + ex.Message,
    };

    private static void Log(string s) => LogSink.Write(s);
}
