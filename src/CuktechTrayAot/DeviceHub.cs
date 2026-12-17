#if WINDOWS
using System.Drawing;
#endif

namespace CuktechTray;

/// <summary>
/// 多台的「车队」：同时持有 N 个 <see cref="DeviceClient"/>，负责串行启动、采样相位错开、单台失败隔离，
/// 并且对界面**假装成一台**（实现 <see cref="IDeviceView"/>，所有读写都转发给「当前那台」）。
///
/// 为什么要有它：0.5.x 全程序只有一个 client、一份配置，界面各处直接抓着那一个 client。
/// 0.6.0 要么把每个窗口都改成「先选设备再取值」，要么让它们继续以为只有一台 —— 选了后者，
/// 于是 PanelWindow / CaptureWindow / DeviceSettingsWindow 只把字段类型从 DeviceClient 换成 IDeviceView。
/// </summary>
internal sealed class DeviceHub : IDeviceView
{
    private readonly Settings _settings;
    private readonly SynchronizationContext? _ui;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Entry> _all = new();
    private IDeviceClient? _current;

    private sealed class Entry
    {
        public required DeviceProfile Profile;
        public required IDeviceClient Client;
    }

    /// <summary>按设备档案里的 Kind 挑后端：AP01 走米家云 RPC，其余走原来的 BLE 直连。</summary>
    private static IDeviceClient CreateClient(DeviceProfile p, Settings settings, SynchronizationContext? ui)
        => p.IsAp01 ? new Ap01DeviceClient(p, settings, ui) : new DeviceClient(p, settings, ui);

    public DeviceHub(Settings settings, SynchronizationContext? ui)
    {
        _settings = settings;
        _ui = ui;

        foreach (var p in settings.Devices.Where(d => d.Enabled).ToList())
        {
            var client = CreateClient(p, settings, ui);
            _all.Add(new Entry { Profile = p, Client = client });
            Wire(p, client);
        }

        _current = (_all.FirstOrDefault(e => e.Profile.IsComplete) ?? _all.FirstOrDefault())?.Client;
    }

    /// <summary>把一台设备的事件接到车队上：任意一台都往上抛，只有当前那台的才冒充「本机」。</summary>
    private void Wire(DeviceProfile p, IDeviceClient client)
    {
        client.Updated += snap =>
        {
            AnyUpdated?.Invoke(p, snap);
            if (ReferenceEquals(_current, client)) Updated?.Invoke(snap);
        };
        client.SettingsUpdated += s =>
        {
            if (ReferenceEquals(_current, client)) SettingsUpdated?.Invoke(s);
        };
        client.CaptureUpdated += a =>
        {
            if (ReferenceEquals(_current, client)) CaptureUpdated?.Invoke(a);
        };
        client.CaptureFinished += r =>
        {
            if (ReferenceEquals(_current, client)) CaptureFinished?.Invoke(r);
        };
    }

    /// <summary>
    /// 设备表变了（向导刚配对完；0.6.x 以后在设置里启用/停用某台也走这里）：
    /// 把手上这些连接全部丢掉，按当前 settings.Devices 重新建一遍。
    /// 旧的异步停掉、不等它 —— 配对完马上要重连，等反而是拖时间。
    /// </summary>
    public void Rebuild()
    {
        var old = _all.ToArray();
        _all.Clear();
        _current = null;
        foreach (var e in old)
        {
            var c = e.Client;
            _ = Task.Run(async () => { try { await c.StopAsync().ConfigureAwait(false); } catch { } });
        }

        foreach (var p in _settings.Devices.Where(d => d.Enabled).ToList())
        {
            var client = CreateClient(p, _settings, _ui);
            _all.Add(new Entry { Profile = p, Client = client });
            Wire(p, client);
        }
        _current = (_all.FirstOrDefault(e => e.Profile.IsComplete) ?? _all.FirstOrDefault())?.Client;
        LogSink.Write("[hub] 重建 n=" + _all.Count);
    }

    // ==================== 车队信息 ====================

    /// <summary>所有被管着的设备（含暂时禁用的那些没参与）。</summary>
    public IReadOnlyList<DeviceProfile> Devices => _all.Select(e => e.Profile).ToList();

    /// <summary>当前在看的那台（界面上的「这台」）。</summary>
    public DeviceProfile? CurrentProfile => _current?.Profile;

    /// <summary>
    /// 每台自己的界面门面（按配置顺序）。0.6.0 起每台一块独立面板，
    /// 各自订阅自己那台的 Updated —— 面板 A 收到的是 A 的读数，跟 B 互不干扰。
    /// </summary>
    public IReadOnlyList<(DeviceProfile Profile, IDeviceView View)> Views
        => _all.Select(e => (e.Profile, (IDeviceView)e.Client)).ToList();

    /// <summary>某一台的门面；没有这台（被停用 / 删掉了）返回 null。</summary>
    public IDeviceView? ViewOf(string id) => _all.FirstOrDefault(x => x.Profile.Id == id)?.Client;

    /// <summary>每台设备当前的读数（任务栏 / tooltip 用）。</summary>
    public Snapshot SnapshotOf(string id)
    {
        var e = _all.FirstOrDefault(x => x.Profile.Id == id);
        return e?.Client.Last ?? new Snapshot();
    }

    public bool IsConnected(string id) => _all.FirstOrDefault(x => x.Profile.Id == id)?.Client.Last.Connected == true;

    /// <summary>任意一台都行的时候用：有几台在线。</summary>
    public int ConnectedCount => _all.Count(e => e.Client.Last.Connected);

    /// <summary>全部在线设备的合计功率。</summary>
    public double TotalWatts => _all.Sum(e => e.Client.Last.TotalWatts);

    /// <summary>切到某台。返回 false 表示没有这台或本来就是它。</summary>
    public bool Select(string id)
    {
        var e = _all.FirstOrDefault(x => x.Profile.Id == id);
        if (e is null || ReferenceEquals(e.Client, _current)) return false;
        _current = e.Client;
        CurrentChanged?.Invoke(e.Profile);
        Updated?.Invoke(e.Client.Last);   // 界面立刻换成这一台的最新读数
        return true;
    }

    /// <summary>任意一台更新了（TrayApp 用来算合计、刷 tooltip）。</summary>
    public event Action<DeviceProfile, Snapshot>? AnyUpdated;

    /// <summary>当前那台换了。</summary>
    public event Action<DeviceProfile>? CurrentChanged;

    // ==================== 生命周期 ====================

    /// <summary>
    /// 串行启动：第 i 台等第 i-1 台认证完成（或 6 秒超时）再开始。
    /// 同时打 N 个握手会互相排队，反而更慢、更容易失败。
    /// </summary>
    public void Start() => _ = BootAsync();

    private async Task BootAsync()
    {
        var ct = _cts.Token;
        var n = Math.Max(1, _all.Count);
        for (int i = 0; i < _all.Count; i++)
        {
            if (ct.IsCancellationRequested) return;
            var e = _all[i];
            e.Client.Start();

            if (i < _all.Count - 1)
            {
                // 等这台连上（认证完成）再放下一台；6 秒还没好也别干等
                for (int w = 0; w < 60 && !e.Client.IsReady && !ct.IsCancellationRequested; w++)
                {
                    try { await Task.Delay(100, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }

                // 相位错开：第 i 台的整体采样往后推 i * PollMs / N，别让两台的命令在适配器里撞在一起
                var stagger = Math.Clamp(_settings.PollMs * (i + 1) / n, 0, 2000);
                if (stagger > 0)
                {
                    try { await Task.Delay(stagger, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                }
            }
        }
    }

    public void Restart()
    {
        foreach (var e in _all) e.Client.Restart();
    }

    public async Task StopAsync()
    {
        try { _cts.Cancel(); } catch { }
        foreach (var e in _all)
        {
            try { await e.Client.StopAsync().ConfigureAwait(false); }
            catch { /* 单台停不下来不影响别台 */ }
        }
    }

    // ==================== IDeviceView：全部转发给「当前那台」 ====================

    public event Action<Snapshot>? Updated;
    public event Action<DeviceSettingsState>? SettingsUpdated;
    public event Action<CaptureAccumulator>? CaptureUpdated;
    public event Action<CaptureResult>? CaptureFinished;

    public Snapshot Last => _current?.Last ?? new Snapshot();
    public int PortSwitch => _current?.PortSwitch ?? 0x0F;
    public int SceneMode => _current?.SceneMode ?? -1;
    public bool IsReady => _current?.IsReady ?? false;
    public DeviceSettingsState DeviceSettings => _current?.DeviceSettings ?? new DeviceSettingsState();
    public bool Capturing => _current?.Capturing ?? false;
    public int CapturePort => _current?.CapturePort ?? -1;
    public CaptureAccumulator? CaptureStats => _current?.CaptureStats;
    public CaptureResult? LastCapture => _current?.LastCapture;

    public Task<DeviceClient.ControlResult> SetPortEnabledAsync(int portIndex, bool enabled, CancellationToken ct = default)
        => _current?.SetPortEnabledAsync(portIndex, enabled, ct) ?? Task.FromResult(DeviceClient.ControlResult.Fail("还没有连上任何一台"));

    public Task<DeviceClient.ControlResult> SetPortSwitchAsync(int mask, CancellationToken ct = default)
        => _current?.SetPortSwitchAsync(mask, ct) ?? Task.FromResult(DeviceClient.ControlResult.Fail("还没有连上任何一台"));

    public Task<DeviceClient.ControlResult> SetSceneModeAsync(int mode, CancellationToken ct = default)
        => _current?.SetSceneModeAsync(mode, ct) ?? Task.FromResult(DeviceClient.ControlResult.Fail("还没有连上任何一台"));

    public Task<DeviceClient.ControlResult> RefreshSceneModeAsync(CancellationToken ct = default)
        => _current?.RefreshSceneModeAsync(ct) ?? Task.FromResult(DeviceClient.ControlResult.Fail("还没有连上任何一台"));

    public Task<DeviceClient.ControlResult> RefreshAsync(CancellationToken ct = default)
        => _current?.RefreshAsync(ct) ?? Task.FromResult(DeviceClient.ControlResult.Fail("还没有连上任何一台"));

    public Task<DeviceSettingsState> ReadDeviceSettingsAsync(CancellationToken ct = default)
        => _current?.ReadDeviceSettingsAsync(ct) ?? Task.FromResult(new DeviceSettingsState());

    public Task<DeviceClient.ControlResult> SetScreenTimeoutAsync(int value, CancellationToken ct = default)
        => _current?.SetScreenTimeoutAsync(value, ct) ?? Task.FromResult(DeviceClient.ControlResult.Fail("还没有连上任何一台"));

    public Task<DeviceClient.ControlResult> SetIdleScreenOffAsync(bool on, CancellationToken ct = default)
        => _current?.SetIdleScreenOffAsync(on, ct) ?? Task.FromResult(DeviceClient.ControlResult.Fail("还没有连上任何一台"));

    public Task<DeviceClient.ControlResult> SetScreenLockAsync(bool on, CancellationToken ct = default)
        => _current?.SetScreenLockAsync(on, ct) ?? Task.FromResult(DeviceClient.ControlResult.Fail("还没有连上任何一台"));

    public Task<DeviceClient.ControlResult> SetUsbLowCurrentAsync(bool on, CancellationToken ct = default)
        => _current?.SetUsbLowCurrentAsync(on, ct) ?? Task.FromResult(DeviceClient.ControlResult.Fail("还没有连上任何一台"));

    public Task<DeviceClient.ControlResult> SetLanguageAsync(int value, CancellationToken ct = default)
        => _current?.SetLanguageAsync(value, ct) ?? Task.FromResult(DeviceClient.ControlResult.Fail("还没有连上任何一台"));

    public Task<DeviceClient.ControlResult> SetProtocolAsync(int portIndex, ProtocolCap cap, bool on, CancellationToken ct = default)
        => _current?.SetProtocolAsync(portIndex, cap, on, ct) ?? Task.FromResult(DeviceClient.ControlResult.Fail("还没有连上任何一台"));

    public Task<DeviceClient.ControlResult> SetCountdownAsync(int portIndex, int minutes, CancellationToken ct = default)
        => _current?.SetCountdownAsync(portIndex, minutes, ct) ?? Task.FromResult(DeviceClient.ControlResult.Fail("还没有连上任何一台"));

    public DeviceClient.ControlResult StartCapture(int portIndex)
        => _current?.StartCapture(portIndex) ?? DeviceClient.ControlResult.Fail("还没有连上任何一台");

    public void StopCapture() => _current?.StopCapture();
}


/// <summary>
/// 多设备数据层的自测（纯内存，不连蓝牙、不写配置）：--multi-selftest 调用。
/// 覆盖老配置迁移、Primary/Active 的选择规则、AddOrUpdate 的同一台判定。
/// </summary>
internal static class MultiDeviceSelfTest
{
    public static int Run()
    {
        int bad = 0;
        void Check(string what, bool ok)
        {
            if (ok) return;
            bad++;
            LogSink.Write("[multi-selftest] 失败：" + what);
        }

        const string tok = "00112233445566778899aabb";

        // 1) 老配置（v2，只有顶层 Mac/TokenHex）搬进 Devices，面板状态一起搬
        var old = new Settings
        {
            ConfigVersion = 2,
            Mac = " 02:11:22:33:44:55 ",
            TokenHex = tok,
            PanelPinned = true,
            PanelX = 120,
            PanelY = 240,
            PanelAlwaysOnTop = true,
            PanelDock = "left",
            PanelCollapsed = true,
            ChartSeconds = 300,
        };
        Check("老配置迁移前就算配好", old.IsComplete);
        old.Migrate();
        Check("迁移后正好一台", old.Devices.Count == 1);
        if (old.Devices.Count == 1)
        {
            var d0 = old.Devices[0];
            Check("MAC 去掉首尾空格", d0.Mac == "02:11:22:33:44:55");
            Check("面板状态搬给第一台",
                d0.PanelPinned && d0.PanelX == 120 && d0.PanelY == 240 && d0.PanelAlwaysOnTop && d0.ChartSeconds == 300
                && d0.PanelDock == "left" && d0.PanelCollapsed);
            Check("镜像回顶层", old.Mac == d0.Mac && old.TokenHex == d0.TokenHex);
        }
        old.Migrate();
        Check("迁移幂等（再跑一次还是一台）", old.Devices.Count == 1);

        // 2) 唯一键：MAC 统一小写
        Check("Id 转小写", new DeviceProfile { Mac = "02:11:22:33:44:5A" }.Id == "02:11:22:33:44:5a");

        // 3) 名字：没起名就用 MAC 末四位
        var anonymous = new DeviceProfile { Mac = "02:11:22:33:44:5A" };
        Check("自动名带末四位", anonymous.DisplayName.EndsWith("445A", StringComparison.Ordinal));
        var named = new DeviceProfile { Mac = "02:11:22:33:44:55", Name = "书房" };
        Check("起了名就用起的", named.DisplayName == "书房");

        // 4) 两台：Primary 跳过禁用那台，Active 只算启用的
        var two = new Settings { ConfigVersion = 3 };
        two.Devices.Add(new DeviceProfile { Mac = "02:11:22:33:44:55", TokenHex = tok, Enabled = false, Name = "书房" });
        two.Devices.Add(new DeviceProfile { Mac = "02:11:22:33:44:6a", TokenHex = tok, Enabled = true, Name = "客厅" });
        Check("Primary 挑启用的那台", two.Primary?.Name == "客厅");
        Check("Active 只有一台", two.Active.Count == 1);
        Check("两台都配好时有配置", two.IsComplete);

        // 5) 配对结果落盘：同一个 MAC 不新增（大小写不同也算同一台），新 MAC 追加
        var updated = two.AddOrUpdate("02:11:22:33:44:6A", "aabbccddeeff001122334455", "客厅 2");
        Check("同 MAC 不新增", two.Devices.Count == 2);
        Check("同 MAC 更新到那台", updated.Name == "客厅 2" && updated.TokenHex == "aabbccddeeff001122334455");
        Check("重新配对会把它打开", updated.Enabled);
        two.AddOrUpdate("02:11:22:33:44:77", tok, "");
        Check("新 MAC 追加第三台", two.Devices.Count == 3);

        // 6) token 不像 token 的不算配好
        var broken = new Settings { ConfigVersion = 3 };
        broken.Devices.Add(new DeviceProfile { Mac = "02:11:22:33:44:55", TokenHex = "xyz" });
        Check("token 不对不算配好", !broken.IsComplete);

        // 7) 任务栏那串的拼法（/ 分隔、掉线写 --、四台起留省略号）
        Check("单台 32.2W", WidgetLabel.Compose(new[] { (true, 32.2) }, out _) == "32.2W");
        Check("单台没连写 --", WidgetLabel.Compose(new[] { (false, 0.0) }, out _) == "--");
        Check("两台 20.1/32.2W", WidgetLabel.Compose(new[] { (true, 20.1), (true, 32.2) }, out _) == "20.1/32.2W");
        Check("掉线那台写 --", WidgetLabel.Compose(new[] { (true, 20.1), (false, 0.0) }, out _) == "20.1/--W");
        Check("都没连是 --/--W", WidgetLabel.Compose(new[] { (false, 0.0), (false, 0.0) }, out bool noneOn) == "--/--W" && !noneOn);
        Check("三台全写", WidgetLabel.Compose(new[] { (true, 1.0), (true, 2.0), (true, 3.0) }, out _) == "1.0/2.0/3.0W");
        Check("四台留省略号",
            WidgetLabel.Compose(new[] { (true, 1.0), (true, 2.0), (true, 3.0), (true, 4.0) }, out _) == "1.0/2.0/3.0/…W");

        // 8) AP01（电能基站万象屏）后端：档案判定、默认名、解码
        var ap = new DeviceProfile { Kind = "ap01", Did = "123456789", Model = "njcuk.enstor.ap01", TokenHex = new string('a', 32) };
        Check("AP01 没 MAC 也算配好", ap.IsComplete);
        Check("AP01 Id 用 did", ap.Id == "did:123456789");
        Check("AP01 默认名 15 号电能基站", ap.AutoName.StartsWith("15 号电能基站 · ", StringComparison.Ordinal));
        var apAdded = new Settings { ConfigVersion = 3 }.AddOrUpdate("", new string('b', 32), "桌充", "njcuk.enstor.ap01", "blt.3.abc12345");
        Check("AddOrUpdate 识别 AP01", apAdded.IsAp01 && apAdded.IsComplete && apAdded.DisplayName == "桌充");
        Check("AP01 解码自测", Ap01DeviceClient.SelfTest(out var apReport));
        if (!string.IsNullOrEmpty(apReport) && apReport != "ok") LogSink.Write("[multi-selftest] ap01: " + apReport);

        // 贴边浮球只存在于 AOT 版（EdgeDock.cs 不在 Linux 工程的编译列表里），
        // 所以这里用 WINDOWS 条件编译：net8.0-windows 会定义它，Linux 的 net8.0 不会。
#if WINDOWS
        // 9) 任务栏四口网格（AP01）的纯函数：格式化 / 配色 / 字号 / 摆位 / 无效格 / 对齐样式迁移
        Check("默认 1 位带空格 65.0 W", TaskbarGrid.FormatWatts(65.0, 1, true, true) == "65.0 W");
        Check("自动小数 ≥100 取整 120 W", TaskbarGrid.FormatWatts(120.4, -1, true, true) == "120 W");
        Check("0W 仍是 0.0 W", TaskbarGrid.FormatWatts(0.0, 1, true, true) == "0.0 W");
        Check("固定 0 位 65 W", TaskbarGrid.FormatWatts(65.0, 0, true, true) == "65 W");
        Check("固定 2 位 65.00 W", TaskbarGrid.FormatWatts(65.0, 2, true, true) == "65.00 W");
        Check("隐藏单位", TaskbarGrid.FormatWatts(65.0, 1, false, true) == "65.0");
        Check("不加空格 65.0W", TaskbarGrid.FormatWatts(65.0, 1, true, false) == "65.0W");
        Check("自动小数/无单位不带 W", TaskbarGrid.FormatWatts(65.0, -1, false, true) == "65.0");
        Check("数值模板跟设置一致",
            TaskbarGrid.ValueTemplate(1, true, true) == "188.8 W"
            && TaskbarGrid.ValueTemplate(-1, true, true) == "188.8 W"
            && TaskbarGrid.ValueTemplate(2, true, true) == "188.88 W"
            && TaskbarGrid.ValueTemplate(0, false, true) == "188"
            && TaskbarGrid.ValueTemplate(1, false, true) == "188.8");

        Check("深色 C1..A 分色",
            TaskbarGrid.PortColor(0, false, "port") == Color.FromArgb(0x60, 0xA5, 0xFA)
            && TaskbarGrid.PortColor(1, false, "port") == Color.FromArgb(0x4A, 0xDE, 0x80)
            && TaskbarGrid.PortColor(2, false, "port") == Color.FromArgb(0xFB, 0xBF, 0x24)
            && TaskbarGrid.PortColor(3, false, "port") == Color.FromArgb(0xC4, 0xB5, 0xFD));
        Check("浅色 C1..A 分色（C2 #166534 / C3 #92400E）",
            TaskbarGrid.PortColor(0, true, "port") == Color.FromArgb(0x1D, 0x4E, 0xD8)
            && TaskbarGrid.PortColor(1, true, "port") == Color.FromArgb(0x16, 0x65, 0x34)
            && TaskbarGrid.PortColor(2, true, "port") == Color.FromArgb(0x92, 0x40, 0x0E)
            && TaskbarGrid.PortColor(3, true, "port") == Color.FromArgb(0x6D, 0x28, 0xD9));
        Check("单色 深色 #FFFFFF / 浅色 #000000",
            TaskbarGrid.PortColor(0, false, "mono") == Color.FromArgb(0xFF, 0xFF, 0xFF)
            && TaskbarGrid.PortColor(2, true, "mono") == Color.FromArgb(0x00, 0x00, 0x00));
        Check("辅助灰 深 #9AA0A6 / 浅 #4A5560",
            TaskbarGrid.Dim(false) == Color.FromArgb(0x9A, 0xA0, 0xA6)
            && TaskbarGrid.Dim(true) == Color.FromArgb(0x4A, 0x55, 0x60));
        Check("空态色随着色模式",
            TaskbarGrid.EmptyColor(false, "mono") == Color.FromArgb(0xFF, 0xFF, 0xFF)
            && TaskbarGrid.EmptyColor(true, "mono") == Color.FromArgb(0x00, 0x00, 0x00)
            && TaskbarGrid.EmptyColor(false, "port") == Color.FromArgb(0x9A, 0xA0, 0xA6)
            && TaskbarGrid.EmptyColor(true, "port") == Color.FromArgb(0x4A, 0x55, 0x60));

        Check("默认字号恒 12 / 标签同 12",
            TaskbarGrid.AlignEmDip == 12 && TaskbarGrid.EmDipForHeight(48) == 12
            && TaskbarGrid.EmDipForHeight(40) == 12 && TaskbarGrid.LabelDip(12) == 12);
        Check("行高 12→16 / 14→19 / 16→22（4/3 取整）",
            TaskbarGrid.RowHDip(12) == 16 && TaskbarGrid.RowHDip(14) == 19 && TaskbarGrid.RowHDip(16) == 22);
        Check("上下边距 48dip→8 / 40dip→4",
            TaskbarGrid.MarginVDip(48, 12) == 8 && TaskbarGrid.MarginVDip(40, 12) == 4);
        Check("列距 8 / 标签后空格 4 / 行距 0 / 左右内边距 2",
            TaskbarGrid.ColGapDip == 8 && TaskbarGrid.LabelGapDip == 4
            && TaskbarGrid.RowGapDip == 0 && TaskbarGrid.PadXDip == 2);
        Check("手动字号收边距保字号（48：14→5、16→2；40：14→1）",
            TaskbarGrid.MarginVDip(48, 14, true) == 5 && TaskbarGrid.MarginVDip(48, 16, true) == 2
            && TaskbarGrid.MarginVDip(40, 14, true) == 1);
        Check("手动档优先 / 自动档 12",
            TaskbarGrid.WantedEmDip(11, 48, 1.0) == 11 && TaskbarGrid.WantedEmDip(0, 48, 1.0) == 12
            && TaskbarGrid.WantedEmDip(14, 48, 1.0) == 14 && TaskbarGrid.WantedEmDip(16, 48, 1.0) == 16);
        Check("自动档 48/40dip 不降档仍 12",
            TaskbarGrid.FitEmDip(TaskbarGrid.WantedEmDip(0, 48, 1.0), 48, 1.0) == 12
            && TaskbarGrid.FitEmDip(TaskbarGrid.WantedEmDip(0, 40, 1.0), 40, 1.0) == 12);
        Check("矮任务栏才降档 30dip 自动→11",
            TaskbarGrid.FitEmDip(TaskbarGrid.WantedEmDip(0, 30, 1.0), 30, 1.0) == 11);
        Check("手动档保字号优先（48 不降；40 的 16→14；30 的 16→10）",
            TaskbarGrid.FitEmDip(16, 48, 1.0) == 16 && TaskbarGrid.FitEmDip(16, 40, 1.0) == 14
            && TaskbarGrid.FitEmDip(16, 30, 1.0) == 10 && TaskbarGrid.FitEmDip(14, 32, 1.0) == 11);

        // Right 档：命中 TrafficMonitor 直接贴它左沿（0dip 间距）；没 TM 回退托盘左边；没托盘贴最右；最后夹在任务栏内
        Check("Right 贴 TrafficMonitor 左边（0 dip 间距）",
            TaskbarWindow.PlaceX(TaskbarPlace.Right, 2560, 160, 10, 600, 640, 1785, -1, 1.25, 1200) == 1040);
        Check("Right 没 TM 回退托盘左边（仍 8dip 间距）",
            TaskbarWindow.PlaceX(TaskbarPlace.Right, 2560, 160, 10, 600, 640, 1785, -1, 1.25) == 1615);
        Check("Right 没托盘贴任务栏右边",
            TaskbarWindow.PlaceX(TaskbarPlace.Right, 2560, 160, 10, 600, 640, -1, -1, 1.25) == 2390);
        Check("Right 不越界",
            TaskbarWindow.PlaceX(TaskbarPlace.Right, 2560, 160, 10, 600, 640, -1, -1, 1.25, 5000) == 2400
            && TaskbarWindow.PlaceX(TaskbarPlace.Right, 2560, 160, 10, 600, 640, -1, -1, 1.25, 50) == 0);

        // 格子数据：有读数 / 0W / 合并从属 / 未连接 / 陈旧 / 没读数；整格同色
        var gs = new Snapshot { Connected = true, At = DateTime.Now };
        gs.Ports[0].HasData = true; gs.Ports[0].Idle = false; gs.Ports[0].Enabled = true; gs.Ports[0].Watts = 65.0;
        var gc0 = TaskbarGrid.MakeCell(gs, 0, DateTime.Now, 1, true, true, "port", false);
        Check("C1 65.0 W 分色",
            gc0.Label == "C1" && gc0.Text == "65.0 W" && !gc0.Dim
            && gc0.Color == TaskbarGrid.PortColor(0, false, "port"));
        gs.Ports[1].HasData = true; gs.Ports[1].Idle = true; gs.Ports[1].Enabled = true; gs.Ports[1].Watts = 0.0;
        var gc1 = TaskbarGrid.MakeCell(gs, 1, DateTime.Now, 1, true, true, "port", false);
        Check("0W 写 0.0 W 仍是口色",
            gc1.Text == "0.0 W" && !gc1.Dim && gc1.Color == TaskbarGrid.PortColor(1, false, "port"));

        // 默认单色模式：标签/数值整格墨色（深底白 / 浅底黑）
        var gcMonoDark = TaskbarGrid.MakeCell(gs, 0, DateTime.Now, 1, true, true, "mono", false);
        Check("单色 0.0 W 用墨色（深底白）",
            gcMonoDark.Text == "65.0 W" && !gcMonoDark.Dim
            && gcMonoDark.Color == Color.FromArgb(0xFF, 0xFF, 0xFF));
        var gcMonoLight = TaskbarGrid.MakeCell(gs, 0, DateTime.Now, 1, true, true, "mono", true);
        Check("单色用墨色（浅底纯黑）", gcMonoLight.Color == Color.FromArgb(0x00, 0x00, 0x00));

        var gm = new Snapshot { Connected = true, At = DateTime.Now };
        gm.Ports[2].HasData = true; gm.Ports[2].Idle = false; gm.Ports[2].State = 0x11; gm.Ports[2].Watts = 30.0;
        gm.Ports[3].HasData = true; gm.Ports[3].Idle = true; gm.Ports[3].State = 0x11;
        Check("C3+A 合并 follower 判空", gm.C3AMerged && gm.IsMergedFollower(3));
        var gcA = TaskbarGrid.MakeCell(gm, 3, DateTime.Now, 1, true, true, "port", false);
        var gc3 = TaskbarGrid.MakeCell(gm, 2, DateTime.Now, 1, true, true, "port", false);
        Check("合并从属写 -- 分色辅助灰且不带单位",
            gcA.Label == "A" && gcA.Text == "--" && gcA.Dim && gcA.Color == TaskbarGrid.Dim(false));
        Check("合并正主照常显示", gc3.Text == "30.0 W" && !gc3.Dim);

        var gone = new Snapshot { Connected = false, At = DateTime.Now };
        Check("未连接写 --",
            TaskbarGrid.MakeCell(gone, 0, DateTime.Now, 1, true, true, "port", false).Text == "--");
        var staleSnap = new Snapshot { Connected = true, At = DateTime.Now.AddSeconds(-20) };
        staleSnap.Ports[0].HasData = true; staleSnap.Ports[0].Watts = 12.0;
        Check("超 15 秒判陈旧写 --",
            TaskbarGrid.MakeCell(staleSnap, 0, DateTime.Now, 1, true, true, "port", false).Text == "--");
        var noData = new Snapshot { Connected = true, At = DateTime.Now };
        Check("没读数写 --", TaskbarGrid.MakeCell(noData, 0, DateTime.Now, 1, true, true, "port", false).Text == "--");
        var noUnit = TaskbarGrid.MakeCell(gs, 0, DateTime.Now, 1, false, true, "port", false);
        Check("隐藏单位时不带 W", noUnit.Text == "65.0");
        var monoEmptyDark = TaskbarGrid.MakeCell(gone, 0, DateTime.Now, 1, true, true, "mono", false);
        var monoEmptyLight = TaskbarGrid.MakeCell(gone, 0, DateTime.Now, 1, true, true, "mono", true);
        Check("单色空态也是墨色（不是灰）",
            monoEmptyDark.Text == "--" && monoEmptyDark.Dim
            && monoEmptyDark.Color == Color.FromArgb(0xFF, 0xFF, 0xFF)
            && monoEmptyLight.Color == Color.FromArgb(0x00, 0x00, 0x00));
        var blank = TaskbarGrid.BlankCells(true, "port");
        Check("BlankCells 按着色模式取空态色",
            TaskbarGrid.BlankCells(true, "mono")[0].Color == Color.FromArgb(0x00, 0x00, 0x00)
            && blank[0].Color == TaskbarGrid.Dim(true));
        var built = TaskbarGrid.BuildCells(gs, DateTime.Now, new Settings(), false);
        Check("默认设置 BuildCells：单色 + 0.0 W 式样",
            built[0].Text == "65.0 W" && built[0].Color == Color.FromArgb(0xFF, 0xFF, 0xFF)
            && built[1].Text == "0.0 W" && built[2].Text == "--");

        // Settings：默认对齐网速样式 + 一次性迁移（用临时文件承接 Save，别碰用户配置）
        var defS = new Settings();
        defS.RefreshTaskbarStyle();
        Check("Settings 默认对齐网速样式",
            defS.IsAlignedTaskbarStyle() && defS.TaskbarStyle == "tm" && !defS.TaskbarBold
            && defS.TaskbarFontSizeDip == 0 && defS.TaskbarDecimals == 1
            && defS.TaskbarColorMode == "mono" && defS.TaskbarSpaceBeforeUnit
            && defS.TaskbarShowLabels && defS.TaskbarShowUnit && defS.TaskbarFontName == ""
            && defS.TaskbarAlignVersion == 0);

        var savedOverride = Settings.FilePathOverride;
        string tmpSettings = Path.Combine(Path.GetTempPath(), "cuktech-selftest-" + Guid.NewGuid().ToString("N") + ".json");
        Settings.FilePathOverride = tmpSettings;
        try
        {
            // 老默认（微软雅黑 / 自动字号 / 常规 / 无空格 / 自动小数 / 分色）→ 无阻碍 → tm
            var legacy = new Settings
            {
                ConfigVersion = 3,
                TaskbarFontName = "微软雅黑",
                TaskbarBold = false,
                TaskbarFontSizeDip = 0,
                TaskbarShowLabels = true,
                TaskbarShowUnit = true,
                TaskbarSpaceBeforeUnit = false,
                TaskbarDecimals = -1,
                TaskbarColorMode = "port",
                TaskbarAlignVersion = 0,
                TaskbarPlace = "right",
                TaskbarTheme = "dark",
            };
            legacy.MigrateTaskbarAlignV1();
            Check("对齐迁移旧默认→tm",
                legacy.TaskbarColorMode == "mono" && legacy.TaskbarDecimals == 1
                && legacy.TaskbarSpaceBeforeUnit && legacy.TaskbarFontName == ""
                && legacy.TaskbarStyle == "tm" && legacy.TaskbarAlignVersion == 1
                && legacy.TaskbarAlignJustMigrated
                && legacy.TaskbarPlace == "right" && legacy.TaskbarTheme == "dark");
            // 迁移后用户手点「着色：按口分色」→ 变 custom；退出重启（Load 里会再调 MigrateTaskbarAlignV1）
            // 也不能被再迁回单色（AlignVersion=1 挡住）
            legacy.TaskbarColorMode = "port";
            legacy.RefreshTaskbarStyle();
            legacy.TaskbarAlignJustMigrated = false;   // 模拟 TrayApp 首次启动已消费过提示（不落盘字段）
            bool pickedCustom = legacy.TaskbarStyle == "custom";
            legacy.MigrateTaskbarAlignV1();
            Check("对齐迁移幂等（迁移后手选分色重启不再被迁回）",
                pickedCustom && legacy.TaskbarColorMode == "port"
                && legacy.TaskbarStyle == "custom" && legacy.TaskbarAlignVersion == 1
                && !legacy.TaskbarAlignJustMigrated);

            // 旧默认里的加粗 true 不算阻碍（旧程序自带默认），一并变回常规
            var oldBold = new Settings
            {
                ConfigVersion = 3,
                TaskbarFontName = "",
                TaskbarBold = true,
                TaskbarSpaceBeforeUnit = false,
                TaskbarDecimals = -1,
                TaskbarColorMode = "port",
            };
            oldBold.MigrateTaskbarAlignV1();
            Check("旧默认加粗不算阻碍→tm 且回常规",
                oldBold.TaskbarStyle == "tm" && !oldBold.TaskbarBold
                && oldBold.TaskbarDecimals == 1 && oldBold.TaskbarColorMode == "mono"
                && oldBold.TaskbarAlignJustMigrated);

            // 有阻碍（字号 14 / 自选字体 / 隐藏口名 / 小数位 0）：保留用户选择，只归一字体名 + 补单位前空格
            var block = new Settings
            {
                ConfigVersion = 3,
                TaskbarFontSizeDip = 14,
                TaskbarFontName = "等线",
                TaskbarBold = true,
                TaskbarColorMode = "port",
                TaskbarDecimals = 2,
                TaskbarSpaceBeforeUnit = false,
                TaskbarAlignVersion = 0,
                TaskbarPlace = "center",
                TaskbarTheme = "light",
            };
            block.MigrateTaskbarAlignV1();
            Check("带阻碍保留用户设置→custom",
                block.TaskbarFontSizeDip == 14 && block.TaskbarFontName == "等线" && block.TaskbarBold
                && block.TaskbarColorMode == "port" && block.TaskbarDecimals == 2
                && block.TaskbarSpaceBeforeUnit && block.TaskbarStyle == "custom"
                && block.TaskbarAlignVersion == 1 && !block.TaskbarAlignJustMigrated
                && block.TaskbarPlace == "center" && block.TaskbarTheme == "light");

            var blockedFont = new Settings
            {
                ConfigVersion = 3,
                TaskbarFontName = "Microsoft YaHei UI",
                TaskbarSpaceBeforeUnit = false,
                TaskbarColorMode = "port",
                TaskbarDecimals = -1,
            };
            blockedFont.MigrateTaskbarAlignV1();
            Check("非微软雅黑字体算阻碍",
                blockedFont.TaskbarFontName == "Microsoft YaHei UI" && blockedFont.TaskbarStyle == "custom"
                && blockedFont.TaskbarAlignVersion == 1 && !blockedFont.TaskbarAlignJustMigrated);

            var blockedLabel = new Settings
            {
                ConfigVersion = 3,
                TaskbarShowLabels = false,
                TaskbarSpaceBeforeUnit = false,
                TaskbarColorMode = "port",
                TaskbarDecimals = -1,
            };
            blockedLabel.MigrateTaskbarAlignV1();
            Check("隐藏口名算阻碍", blockedLabel.TaskbarStyle == "custom" && !blockedLabel.TaskbarShowLabels);

            var blockedUnit = new Settings
            {
                ConfigVersion = 3,
                TaskbarShowUnit = false,
                TaskbarSpaceBeforeUnit = false,
                TaskbarColorMode = "port",
                TaskbarDecimals = -1,
            };
            blockedUnit.MigrateTaskbarAlignV1();
            Check("隐藏单位算阻碍", blockedUnit.TaskbarStyle == "custom" && !blockedUnit.TaskbarShowUnit);

            var blockedDec = new Settings
            {
                ConfigVersion = 3,
                TaskbarDecimals = 0,
                TaskbarSpaceBeforeUnit = false,
                TaskbarColorMode = "port",
            };
            blockedDec.MigrateTaskbarAlignV1();
            Check("小数位 0 算阻碍", blockedDec.TaskbarStyle == "custom" && blockedDec.TaskbarDecimals == 0);

            // 字体名归一（Microsoft YaHei 也算默认微软雅黑）
            Check("字体名归一",
                Settings.NormalizeTaskbarFontName(" 微软雅黑 ") == ""
                && Settings.NormalizeTaskbarFontName("Microsoft YaHei") == ""
                && Settings.NormalizeTaskbarFontName("microsoft yahei") == ""
                && Settings.NormalizeTaskbarFontName("等线") == "等线"
                && Settings.NormalizeTaskbarFontName(null) == "");

            // 文字重置：只回对齐参数，不动位置 / 主题 / 宽度
            var rs = new Settings
            {
                TaskbarStyle = "custom",
                TaskbarFontName = "等线",
                TaskbarBold = true,
                TaskbarFontSizeDip = 14,
                TaskbarShowLabels = false,
                TaskbarShowUnit = false,
                TaskbarSpaceBeforeUnit = false,
                TaskbarDecimals = 2,
                TaskbarColorMode = "port",
                TaskbarPlace = "center",
                TaskbarTheme = "dark",
                TaskbarWidthDip = 104,
            };
            rs.ResetTaskbarTextToAlign();
            Check("重置文字对齐：不动位置/主题/宽度",
                rs.TaskbarStyle == "tm" && rs.TaskbarFontName == "" && !rs.TaskbarBold
                && rs.TaskbarFontSizeDip == 0 && rs.TaskbarShowLabels && rs.TaskbarShowUnit
                && rs.TaskbarSpaceBeforeUnit && rs.TaskbarDecimals == 1 && rs.TaskbarColorMode == "mono"
                && rs.TaskbarPlace == "center" && rs.TaskbarTheme == "dark" && rs.TaskbarWidthDip == 104);
        }
        finally
        {
            Settings.FilePathOverride = savedOverride;
            try { if (File.Exists(tmpSettings)) File.Delete(tmpSettings); } catch { }
        }
        LogSink.Write("[multi-selftest] 任务栏四口网格（对齐样式 v1：格式化/配色/字号/间距/摆位/--/迁移）断言已跑");

        // 设置窗（0.6.4）：各页签行数（不建可见窗口，只跑 headless 布局）+ 恢复默认的样式档派生
        {
            var rc = TaskbarSettingsWindow.RowCountsForTest();
            Check("设置窗 任务栏（分口 2×2）13 行", rc[0] == 13);
            Check("设置窗 任务栏（总功率）10 行", rc[1] == 10);
            // 单行形态：显示与排列（开关 / 位置）2 + 大小 1 + 外观（主题）1 = 4 行
            Check("设置窗 任务栏（单行）4 行", rc[2] == 4);
            Check("设置窗 通用 7 行（示例配置：2 面板 + AP01）", rc[3] == 7);
            Check("设置窗 关于 6 行", rc[4] == 6);
            var rs = new Settings { TaskbarFontSizeDip = 14, TaskbarBold = true, TaskbarColorMode = "port", TaskbarTheme = "dark" };
            rs.RefreshTaskbarStyle();
            Check("恢复默认前是自定义样式", rs.TaskbarStyle == "custom");
            rs.ResetTaskbarTextToAlign();
            rs.TaskbarTheme = "auto";
            Check("恢复默认后回对齐样式", rs.TaskbarStyle == "tm" && rs.TaskbarTheme == "auto" && rs.TaskbarFontSizeDip == 0);
            LogSink.Write("[multi-selftest] 设置窗行数 " + string.Join("/", rc));
        }

        // 10) 任务栏块新增：间距 / 显示形态 / 总功率（默认值、收敛规则、格式与配色、恢复默认、菜单第 3 项）
        {
            var def = new Settings();
            Check("默认 列距 8 / 行距 0 / 显示模式 grid / 总功率字号 0(自动 16) / 总功率着色 mono",
                def.TaskbarColGapDip == 8 && def.TaskbarRowGapDip == 0
                && def.TaskbarShowMode == "grid" && def.TaskbarTotalFontSizeDip == 0
                && def.TaskbarTotalColorMode == "mono");
            Check("默认值归一化 / 显示模式判定",
                TaskbarGrid.NormalizeColGap(12) == 12 && TaskbarGrid.NormalizeColGap(7) == 8
                && TaskbarGrid.NormalizeRowGap(4) == 4 && TaskbarGrid.NormalizeRowGap(5) == 0
                && TaskbarGrid.NormalizeTotalFontSize(20) == 20 && TaskbarGrid.NormalizeTotalFontSize(13) == 0
                && TaskbarGrid.TotalEmDip(0) == 16 && TaskbarGrid.TotalEmDip(12) == 12
                && TaskbarGrid.IsTotalMode("total") && !TaskbarGrid.IsTotalMode("grid") && !TaskbarGrid.IsTotalMode(""));

            // 行间距收敛（dip）：先按 gap=0 定字号，再把剩余高度分给行距；偶数、下限 0
            Check("行距 48dip/em12：0→0、6→6 不收敛",
                TaskbarGrid.FitRowGapDip(0, 48, 12, false, out bool c0) == 0 && !c0
                && TaskbarGrid.FitRowGapDip(6, 48, 12, false, out bool c1) == 6 && !c1);
            Check("行距 em16(手动) 48dip：6→2 收敛、2→2 不收敛",
                TaskbarGrid.FitRowGapDip(6, 48, 16, true, out bool c2) == 2 && c2
                && TaskbarGrid.FitRowGapDip(2, 48, 16, true, out bool c3) == 2 && !c3);
            Check("行距 40dip/em12：6→6（gapMax=8）",
                TaskbarGrid.FitRowGapDip(6, 40, 12, false, out bool c4) == 6 && !c4
                && TaskbarGrid.FitRowGapDip(12, 40, 12, false, out bool c5) == 8 && c5);
            Check("行距 48dip 手动 16 号：请求 6 被压到 2（预览同规则）",
                TaskbarGrid.RowGapClampedAt48(6, 16) && TaskbarGrid.RowGapClampedAt48(4, 16)
                && !TaskbarGrid.RowGapClampedAt48(6, 0) && !TaskbarGrid.RowGapClampedAt48(6, 14));
            Check("行距矮任务栏收敛到 0（28dip 自动 12：gapMax=0）",
                TaskbarGrid.FitRowGapDip(4, 28, 12, false, out bool c6) == 0 && c6);
            // 列间距进块宽：块宽 = 2×cellW + colGap + 2×padX（+4dip → 宽 +4dip×scale）
            int GW(int cellW, int colDip, double sc)
                => 2 * cellW + (int)Math.Round(TaskbarGrid.NormalizeColGap(colDip) * sc)
                   + 2 * (int)Math.Round(TaskbarGrid.PadXDip * sc);
            Check("列间距 +4dip → 块宽 +4dip×scale",
                GW(80, 8, 1.0) - GW(80, 4, 1.0) == 4 && GW(80, 16, 1.25) - GW(80, 12, 1.25) == 5);

            // 总功率：同一套格式化（共用 TaskbarDecimals / ShowUnit / SpaceBeforeUnit）
            var ts = new Settings { TaskbarDecimals = 1 };
            var tsnap = new Snapshot { Connected = true, At = DateTime.Now };
            tsnap.Ports[0].HasData = true; tsnap.Ports[0].Idle = false; tsnap.Ports[0].Watts = 65.0;
            tsnap.Ports[1].HasData = true; tsnap.Ports[1].Idle = false; tsnap.Ports[1].Watts = 12.4;
            tsnap.Ports[3].HasData = true; tsnap.Ports[3].Idle = false; tsnap.Ports[3].Watts = 9.8;
            var tc1 = TaskbarGrid.TotalCell(tsnap, DateTime.Now, ts, false);
            Check("总功率 87.2 W（单色深底 = 墨白）", tc1.Text == "87.2 W" && tc1.Color == Color.FromArgb(0xFF, 0xFF, 0xFF));
            ts.TaskbarDecimals = 2;
            Check("总功率 2 位小数 87.20 W", TaskbarGrid.TotalCell(tsnap, DateTime.Now, ts, false).Text == "87.20 W");
            ts.TaskbarDecimals = 0;
            Check("总功率 0 位小数 87 W", TaskbarGrid.TotalCell(tsnap, DateTime.Now, ts, false).Text == "87 W");
            ts.TaskbarDecimals = 1; ts.TaskbarShowUnit = false;
            Check("总功率隐藏单位 87.2", TaskbarGrid.TotalCell(tsnap, DateTime.Now, ts, false).Text == "87.2");
            ts.TaskbarShowUnit = true;
            var gone2 = new Snapshot { Connected = false, At = DateTime.Now };
            var tcGone = TaskbarGrid.TotalCell(gone2, DateTime.Now, ts, false);
            Check("总功率未连接写 --（单色墨色）", tcGone.Text == "--" && tcGone.Color == Color.FromArgb(0xFF, 0xFF, 0xFF));
            var emptySnap = new Snapshot { Connected = true, At = DateTime.Now };
            Check("总功率无读数写 --", TaskbarGrid.TotalCell(emptySnap, DateTime.Now, ts, true).Text == "--");
            var staleT = new Snapshot { Connected = true, At = DateTime.Now.AddSeconds(-20) };
            staleT.Ports[0].HasData = true; staleT.Ports[0].Idle = false; staleT.Ports[0].Watts = 50;
            Check("总功率陈旧 >15s 写 --", TaskbarGrid.TotalCell(staleT, DateTime.Now, ts, false).Text == "--");
            Check("总功率单色浅底 = 纯黑",
                TaskbarGrid.TotalColor(87.2, true, "mono") == Color.FromArgb(0x00, 0x00, 0x00));
            Check("总功率按档分色 深色沿用 WattStyle.Total",
                TaskbarGrid.TotalColor(0.5, false, "watt") == WattStyle.Cool
                && TaskbarGrid.TotalColor(30, false, "watt") == WattStyle.Ok
                && TaskbarGrid.TotalColor(65, false, "watt") == WattStyle.Warn
                && TaskbarGrid.TotalColor(120, false, "watt") == WattStyle.Bad
                && TaskbarGrid.TotalColor(0, false, "watt") == WattStyle.Dim);
            Check("总功率按档分色 浅色压深表",
                TaskbarGrid.TotalColor(0.5, true, "watt") == Color.FromArgb(0x07, 0x59, 0x85)
                && TaskbarGrid.TotalColor(30, true, "watt") == Color.FromArgb(0x16, 0x65, 0x34)
                && TaskbarGrid.TotalColor(65, true, "watt") == Color.FromArgb(0x92, 0x40, 0x0E)
                && TaskbarGrid.TotalColor(120, true, "watt") == Color.FromArgb(0xB9, 0x1C, 0x1C)
                && TaskbarGrid.TotalColor(0, true, "watt") == Color.FromArgb(0x4A, 0x55, 0x60));
            ts.TaskbarTotalColorMode = "watt";
            var tcWatt = TaskbarGrid.TotalCell(tsnap, DateTime.Now, ts, false);
            Check("总功率 watt 模式 87.2 → Warn 档", tcWatt.Color == WattStyle.Warn);
            Check("总功率字号自动 16 / 放不下降档至 ≥9",
                TaskbarGrid.TotalEmDip(0) == 16 && TaskbarGrid.FitTotalEmDip(16, 48) == 16
                && TaskbarGrid.FitTotalEmDip(20, 20) <= 20                 && TaskbarGrid.FitTotalEmDip(20, 50) == 20
                && TaskbarGrid.FitTotalEmDip(20, 24) == 18 && TaskbarGrid.FitTotalEmDip(16, 8) == 9);

            // 「恢复默认」重置任务栏页全部字段（不动 TaskbarWidget）
            var page = new Settings
            {
                TaskbarWidget = true, TaskbarFontName = "等线", TaskbarFontSizeDip = 14, TaskbarBold = true,
                TaskbarShowLabels = false, TaskbarShowUnit = false, TaskbarSpaceBeforeUnit = false,
                TaskbarDecimals = 2, TaskbarColorMode = "port", TaskbarStyle = "custom", TaskbarTheme = "dark",
                TaskbarShowMode = "total", TaskbarColGapDip = 16, TaskbarRowGapDip = 6,
                TaskbarTotalFontSizeDip = 20, TaskbarTotalColorMode = "watt",
                TaskbarPlace = "center", TaskbarLeftDip = 300, TaskbarWidthDip = 104,
            };
            page.ResetTaskbarTextToAlign();
            page.TaskbarTheme = "auto";
            page.TaskbarPlace = TaskbarWindow.PlaceKey(TaskbarPlace.Right);
            page.TaskbarLeftDip = -1;
            page.TaskbarWidthDip = TaskbarWindow.BaseWidthDip;
            Check("恢复默认重置任务栏页全部字段（不动开关）",
                page.TaskbarFontName == "" && page.TaskbarFontSizeDip == 0 && !page.TaskbarBold
                && page.TaskbarShowLabels && page.TaskbarShowUnit && page.TaskbarSpaceBeforeUnit
                && page.TaskbarDecimals == 1 && page.TaskbarColorMode == "mono" && page.TaskbarStyle == "tm"
                && page.TaskbarTheme == "auto" && page.TaskbarShowMode == "grid" && page.TaskbarColGapDip == 8
                && page.TaskbarRowGapDip == 0 && page.TaskbarTotalFontSizeDip == 0
                && page.TaskbarTotalColorMode == "mono" && page.TaskbarPlace == "right"
                && page.TaskbarLeftDip == -1 && page.TaskbarWidthDip == 84 && page.TaskbarWidget);

            // 主菜单第 3 项条件：有可见非球面板 → 收起面板；只剩浮球 → 关闭浮球；都没有 → 不出现
            Check("菜单第 3 项：有整块 → 收起面板",
                TrayApp.ThirdItemKind(anyVisibleExpanded: true, anyBall: false) == TrayApp.MenuThirdKind.CollapsePanels
                && TrayApp.ThirdItemKind(true, true) == TrayApp.MenuThirdKind.CollapsePanels);
            Check("菜单第 3 项：只剩浮球 → 关闭浮球",
                TrayApp.ThirdItemKind(false, true) == TrayApp.MenuThirdKind.DismissEdgeBalls);
            Check("菜单第 3 项：什么都没有 → 不出现",
                TrayApp.ThirdItemKind(false, false) == TrayApp.MenuThirdKind.None);
            LogSink.Write("[multi-selftest] 任务栏块新增（间距/显示模式/总功率/重置/菜单）断言已跑");
        }

        Check("贴边几何", EdgeDock.SelfCheck(out var dockReport));
        if (dockReport.Length > 0 && dockReport != "ok")
            LogSink.Write("[multi-selftest] 贴边\n" + dockReport);
        LogSink.Write("[multi-selftest] " + (bad == 0 ? "ok 迁移/唯一键/名字/Primary/AddOrUpdate/任务栏串/贴边 全过" : "failed " + bad));
#else
        LogSink.Write("[multi-selftest] " + (bad == 0 ? "ok 迁移/唯一键/名字/Primary/AddOrUpdate/任务栏串 全过" : "failed " + bad));
#endif
        return bad == 0 ? 0 : 1;
    }
}
