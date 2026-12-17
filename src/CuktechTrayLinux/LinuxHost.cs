using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CuktechTray;

namespace CuktechTrayLinux;

internal sealed class LinuxHost
{
    private static LinuxHost? _current;

    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly DemoDevice? _demo;
    private readonly UiSync _sync = new();
    private DeviceHub? _hub;
    private bool _booted;
    private bool _clockStarted;
    private int _holds;
    private PanelWindow? _panel;
    private PillWindow? _pill;
    private TrayIcon? _tray;
    private NativeMenu? _menu;
    private NativeMenuItem? _statusItem;
    private NativeMenuItem? _updateItem;
    private NativeMenuItem? _pinItem;
    private NativeMenuItem? _topItem;
    private NativeMenuItem? _pillItem;
    private NativeMenuItem? _autoItem;
    private NativeMenuItem? _checkItem;
    private NativeMenu? _timers;
    private int _iconArgb = int.MinValue;
    private LinuxUpdate.Check? _update;
    private bool _checking;

    public Settings Settings { get; }
    public bool Demo { get; }
    public bool SuppressHide { get; set; }
    public bool SuspendAutoHide => _holds > 0;

    public IDeviceView View => (IDeviceView?)_hub ?? _demo!;
    public DeviceProfile? Profile => _hub?.CurrentProfile ?? Settings.Primary;
    public string ProfileName => Profile?.DisplayName ?? "酷态科";
    public string HistoryKey => Demo ? "" : Profile?.Id ?? "";
    public bool Pinned => Profile?.PanelPinned ?? Settings.PanelPinned;
    public bool AlwaysOnTop => Profile?.PanelAlwaysOnTop ?? Settings.PanelAlwaysOnTop;
    public int ChartSeconds => Profile is { ChartSeconds: > 0 } p ? p.ChartSeconds : Settings.ChartSeconds;
    public IReadOnlyList<(DeviceProfile Profile, IDeviceView View)> Devices
        => _hub?.Views.ToList() ?? new List<(DeviceProfile, IDeviceView)>();

    private LinuxHost(IClassicDesktopStyleApplicationLifetime desktop, Settings settings, bool demo)
    {
        _desktop = desktop;
        Settings = settings;
        Demo = demo;
        if (demo) _demo = new DemoDevice();
    }

    public static void RequestShow()
    {
        try { Dispatcher.UIThread.Post(() => _current?.ShowPanel()); }
        catch { _current?.ShowPanel(); }
    }

    public static void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var host = new LinuxHost(desktop, LinuxOptions.Settings, LinuxOptions.Demo);
        _current = host;
        _ = host.RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            LogSink.Write("[start] CuktechTray Linux " + LinuxVersion.Current + (Demo ? " demo" : ""));
            if (!Demo && !Settings.PrivacyAccepted)
            {
                var consent = new ConsentWindow();
                await ShowChild(consent);
                if (!consent.Agreed)
                {
                    _desktop.Shutdown();
                    return;
                }
                Settings.PrivacyAccepted = true;
                Settings.Save();
            }

            if (!Demo)
            {
                _hub = new DeviceHub(Settings, _sync);
                View.Updated += OnUpdated;
                if (Settings.IsComplete && !LinuxOptions.Setup)
                    Boot();
                if (!Settings.IsComplete || LinuxOptions.Setup)
                {
                    await ShowChild(new WizardWindow(this));
                    if (!_booted && Settings.IsComplete) Boot();
                }
                if (Settings.AutoStart)
                    LinuxInstall.SetAutostart(true);
            }
            else
            {
                PowerHistory.Clear();
                PowerHistory.SeedDemo();
                View.Updated += OnUpdated;
            }

            BuildTray();
            if (Settings.TaskbarWidget) ShowPill();
            RefreshChrome(View.Last);
            if (LinuxOptions.ShowPanel || LinuxOptions.ScreenshotDir is not null)
                ShowPanel();

            if (!Demo && Settings.CheckUpdatesOnStart)
                _ = DelayedUpdateCheck();

            if (LinuxOptions.ScreenshotDir is { } dir)
            {
                SuppressHide = true;
                await Task.Delay(400);
                await SaveShots(dir);
                Quit();
            }
        }
        catch (Exception ex)
        {
            LogSink.Write("[fatal] " + ex);
            Console.Error.WriteLine(ex);
            _desktop.Shutdown(1);
        }
    }

    public void ShowPanel()
    {
        if (_panel is null)
        {
            _panel = new PanelWindow(this);
            _panel.Closed += (_, _) => _panel = null;
        }
        _panel.Present();
    }

    public void TogglePanel()
    {
        if (_panel is { IsVisible: true }) _panel.Hide();
        else ShowPanel();
    }

    public void ShowPill()
    {
        if (_pill is not null) { _pill.Show(); return; }
        _pill = new PillWindow(this);
        _pill.Closed += (_, _) => _pill = null;
        _pill.Show();
        RefreshChrome(View.Last);
    }

    public void SetPinned(bool on)
    {
        Settings.PanelPinned = on;
        if (Profile is { } p) p.PanelPinned = on;
        SaveSoon();
        _panel?.Apply(View.Last);
        RefreshMenuChecks();
    }

    public void SetTop(bool on)
    {
        Settings.PanelAlwaysOnTop = on;
        if (Profile is { } p) p.PanelAlwaysOnTop = on;
        SaveSoon();
        if (_panel is not null) _panel.Topmost = on;
        RefreshMenuChecks();
    }

    public void SetPillVisible(bool on)
    {
        Settings.TaskbarWidget = on;
        SaveSoon();
        if (on) ShowPill();
        else _pill?.Hide();
        RefreshMenuChecks();
    }

    public void SetAutostart(bool on)
    {
        Settings.AutoStart = on;
        if (!Demo) LinuxInstall.SetAutostart(on);
        SaveSoon();
        RefreshMenuChecks();
    }

    public void SetAutoCheck(bool on)
    {
        Settings.CheckUpdatesOnStart = on;
        SaveSoon();
        RefreshMenuChecks();
    }

    public void SetChartSeconds(int seconds)
    {
        Settings.ChartSeconds = seconds;
        if (Profile is { } p) p.ChartSeconds = seconds;
        SaveSoon();
    }

    public (int X, int Y) PanelPosition()
    {
        if (Profile is { PanelX: not int.MinValue } p) return (p.PanelX, p.PanelY);
        return (Settings.PanelX, Settings.PanelY);
    }

    public void RememberPanel(int x, int y)
    {
        Settings.PanelX = x;
        Settings.PanelY = y;
        if (Profile is { } p) { p.PanelX = x; p.PanelY = y; }
        SaveSoon();
    }

    public void SelectDevice(string id) => _hub?.Select(id);

    public void Reconnect()
    {
        if (Demo)
        {
            SetFooter(DemoDevice.Note);
            return;
        }
        _hub?.Restart();
        SetFooter("正在重连…");
    }

    public void AcceptDevice(string mac, string token, string name)
    {
        Settings.AddOrUpdate(mac, token, name);
        if (!Demo) Settings.Save();
        if (_hub is null) return;
        _hub.Rebuild();
        _hub.Start();
        _booted = true;
        EnsureClock();
        ShowPanel();
    }

    public void SetFooter(string text) => _panel?.SetFooter(text);

    public async Task ShowSettings() => await ShowChild(new DeviceSettingsWindow(this));
    public async Task ShowTimers() => await ShowChild(new TimerWindow(this));
    public async Task ShowAbout() => await ShowChild(new AboutWindow(this));
    public async Task ShowCapture(int port) => await ShowChild(new CaptureWindow(this, port));

    public async Task ConfirmInstall()
    {
        if (LinuxInstall.IsInstalledHere)
        {
            var ok = await Ask("从这台电脑卸载？", "会删掉 ~/.local/share/CuktechTray、应用程序菜单和开机自启。正在运行的这份也会退出。", "卸载", "取消");
            if (!ok) return;
            LinuxInstall.Uninstall();
            Quit();
            return;
        }
        var yes = await Ask("安装到本机？",
            "复制到 ~/.local/share/CuktechTray，并写一条应用程序菜单。只动当前用户的目录，不需要管理员。装好之后请退出这一份，从菜单打开装好的那份。",
            "安装", "取消");
        if (!yes) return;
        try
        {
            string dir = LinuxInstall.Install(Settings.AutoStart);
            await Ask("已经装好", "程序在 " + dir + "。这一份还在跑，退出后从应用程序菜单打开装好的那份。", "好", "关闭");
        }
        catch (Exception ex)
        {
            await Ask("没装上", ex.Message, "好", "关闭");
        }
    }

    public async Task CheckUpdate(bool manual)
    {
        if (_checking) return;
        _checking = true;
        try
        {
            var check = await LinuxUpdate.RunAsync();
            _update = check;
            RefreshMenuChecks();
            if (!manual) return;
            string text = LinuxUpdate.Describe(check);
            if (check.Newer && check.File is { } asset)
            {
                var yes = await Ask("有新的 Linux 包", text + "下载到程序旁边？校验通过才留文件，不会覆盖正在运行的这份。", "下载", "以后再说");
                if (!yes) return;
                string dest = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? ".", asset.Name);
                try
                {
                    string path = await LinuxUpdate.DownloadAsync(asset, dest, CancellationToken.None);
                    await Ask("下载完成", "已保存到 " + path + "。退出后解压替换即可。", "好", "关闭");
                }
                catch (Exception ex)
                {
                    await Ask("下载没完成", ex.Message, "好", "关闭");
                }
            }
            else
            {
                var open = await Ask("检查更新", text, "打开发布页", "关闭");
                if (open) LinuxLaunch.Open(check.ReleaseUrl);
            }
        }
        finally { _checking = false; }
    }

    public void SaveSoon()
    {
        if (Demo) return;
        _ = SaveLater();
    }

    public void Quit()
    {
        _ = QuitAsync();
    }

    private async Task QuitAsync()
    {
        try { if (_hub is not null) await _hub.StopAsync().ConfigureAwait(false); } catch { }
        Dispatcher.UIThread.Post(() => _desktop.Shutdown());
    }

    private void Boot()
    {
        if (_booted || _hub is null) return;
        _booted = true;
        _hub.Start();
        EnsureClock();
    }

    /// <summary>墙钟只挂一次。重新配对会 Rebuild 出新的连接，调度器还是看同一份 Settings。</summary>
    private void EnsureClock()
    {
        if (_clockStarted || _hub is null) return;
        _clockStarted = true;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var service = new TimerService(Settings, new HubTimerSink(_hub), (title, body) =>
        {
            LogSink.Write("[timer] " + title + " " + body);
            Dispatcher.UIThread.Post(() => Toast(title, body));
        });
        timer.Tick += (_, _) =>
        {
            try { service.Tick(DateTime.Now); } catch (Exception ex) { LogSink.Write("[timer] " + ex.Message); }
        };
        timer.Start();
    }

    private void OnUpdated(Snapshot snap)
    {
        void Apply()
        {
            if (!Demo) PowerHistory.Add(HistoryKey, snap);
            _panel?.Apply(snap);
            RefreshChrome(snap);
        }
        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }

    private void RefreshChrome(Snapshot snap)
    {
        if (_pill is not null && Settings.TaskbarWidget)
        {
            string text = PillText(snap);
            var color = snap.Connected ? WattStyle.Total(snap.TotalWatts) : WattStyle.Dim;
            if (_hub is { Views.Count: > 1 })
            {
                bool any = _hub.ConnectedCount > 0;
                color = any ? WattStyle.Total(_hub.TotalWatts) : WattStyle.Dim;
            }
            _pill.Apply(text, color);
        }
        if (_tray is not null)
        {
            _tray.ToolTipText = Tip(snap);
            int argb = snap.Connected ? WattStyle.Total(snap.TotalWatts).ToArgb() : WattStyle.Dim.ToArgb();
            if (argb != _iconArgb)
            {
                _iconArgb = argb;
                var c = snap.Connected ? Ui.FromDrawing(WattStyle.Total(snap.TotalWatts)) : Ui.Dim;
                _tray.Icon = TrayArt.Bolt(c);
            }
        }
        if (_statusItem is not null) _statusItem.Header = StatusLine(snap);
        if (_updateItem is not null)
            _updateItem.Header = _update is { Newer: true, File: { } f } ? "检查更新…（有 " + f.Version + "）" : "检查更新…";
    }

    private string PillText(Snapshot snap)
    {
        if (_hub is { Views.Count: > 1 } hub)
        {
            var list = hub.Views.Select(v => (hub.IsConnected(v.Profile.Id), hub.SnapshotOf(v.Profile.Id).TotalWatts)).ToList();
            return WidgetLabel.Compose(list, out _);
        }
        return snap.Connected ? WattStyle.Format(snap.TotalWatts) + "W" : "--";
    }

    private string Tip(Snapshot snap)
    {
        if (!snap.Connected) return "酷态科 · " + (snap.Error ?? snap.Status);
        var parts = snap.Ports.Select(p =>
        {
            string name = snap.IsMergedOwner(Array.IndexOf(snap.Ports, p)) ? Snapshot.MergedName : p.Name;
            if (snap.IsMergedFollower(Array.IndexOf(snap.Ports, p))) return p.Name + " 并入";
            return name + " " + (p.Working ? WattStyle.Format(p.Watts) + "W" : "—");
        });
        return "总 " + WattStyle.Format(snap.TotalWatts) + "W · " + string.Join("  ", parts);
    }

    private string StatusLine(Snapshot snap)
    {
        if (!Settings.IsComplete && !Demo) return "未配置：还没有 MAC / token";
        if (!snap.Connected) return snap.Error ?? snap.Status;
        if (_hub is { Views.Count: > 1 })
            return "已连接 " + _hub.ConnectedCount + "/" + _hub.Views.Count + " · 合计 " + _hub.TotalWatts.ToString("0.0") + " W";
        return "已连接 · 总 " + snap.TotalWatts.ToString("0.0") + " W";
    }

    private void BuildTray()
    {
        _menu = new NativeMenu();
        _statusItem = Item(StatusLine(View.Last));
        _statusItem.IsEnabled = false;
        _menu.Items.Add(_statusItem);
        _menu.Items.Add(new NativeMenuItemSeparator());
        Add("显示功率面板", (_, _) => ShowPanel());
        Add("设备设置…", async (_, _) => await ShowSettings());
        _timers = new NativeMenu();
        var timerRoot = new NativeMenuItem("定时关闭") { Menu = _timers };
        _menu.Items.Add(timerRoot);
        _menu.Opening += (_, _) => RebuildTimers();
        Add("重新连接", (_, _) => Reconnect());
        Add("重新配置设备…", async (_, _) => await ShowChild(new WizardWindow(this)));
        _menu.Items.Add(new NativeMenuItemSeparator());
        _pillItem = Check("在桌面显示功率", Settings.TaskbarWidget, v => SetPillVisible(v));
        _pinItem = Check("固定面板", Pinned, SetPinned);
        _topItem = Check("面板始终在最前", AlwaysOnTop, SetTop);
        _autoItem = Check("开机自启", Settings.AutoStart, SetAutostart);
        _checkItem = Check("启动时自动检查更新", Settings.CheckUpdatesOnStart, SetAutoCheck);
        _menu.Items.Add(_pillItem);
        _menu.Items.Add(_pinItem);
        _menu.Items.Add(_topItem);
        _menu.Items.Add(_autoItem);
        _menu.Items.Add(_checkItem);
        _menu.Items.Add(new NativeMenuItemSeparator());
        Add("打开日志", (_, _) => LinuxLaunch.Open(Path.Combine(AppContext.BaseDirectory, "logs")));
        Add("显示配置文件", (_, _) => LinuxLaunch.Open(Settings.FilePath));
        _updateItem = Item("检查更新…");
        _updateItem.Click += async (_, _) => await CheckUpdate(true);
        _menu.Items.Add(_updateItem);
        Add("关于", async (_, _) => await ShowAbout());
        Add(LinuxInstall.IsInstalledHere ? "从这台电脑卸载…" : "安装到本机…", async (_, _) => await ConfirmInstall());
        _menu.Items.Add(new NativeMenuItemSeparator());
        Add("退出", (_, _) => Quit());

        _tray = new TrayIcon
        {
            ToolTipText = "酷态科",
            IsVisible = true,
            Menu = _menu,
            Icon = TrayArt.Bolt(Ui.Dim),
        };
        _tray.Clicked += (_, _) => TogglePanel();
        var icons = new TrayIcons { _tray };
        TrayIcon.SetIcons((Application)Application.Current!, icons);
    }

    private void RebuildTimers()
    {
        if (_timers is null) return;
        _timers.Items.Clear();
        int n = 0;
        foreach (var profile in Settings.Devices)
        {
            foreach (var rule in profile.Timers.ToArray())
            {
                n++;
                var capturedProfile = profile;
                var captured = rule;
                var item = Item(profile.DisplayName + " · " + rule.WhenLabel + " · " + rule.WhatLabel);
                item.Click += (_, _) =>
                {
                    capturedProfile.Timers.Remove(captured);
                    SaveSoon();
                };
                _timers.Items.Add(item);
            }
        }
        if (n == 0) 
        {
            var empty = Item("没有定时");
            empty.IsEnabled = false;
            _timers.Items.Add(empty);
        }
        var custom = Item("自定义…");
        custom.Click += async (_, _) => await ShowTimers();
        _timers.Items.Add(custom);
        var clear = Item("取消全部定时");
        clear.Click += (_, _) =>
        {
            foreach (var profile in Settings.Devices) profile.Timers.Clear();
            SaveSoon();
        };
        _timers.Items.Add(clear);
    }

    private void RefreshMenuChecks()
    {
        if (_pillItem is not null) _pillItem.IsChecked = Settings.TaskbarWidget;
        if (_pinItem is not null) _pinItem.IsChecked = Pinned;
        if (_topItem is not null) _topItem.IsChecked = AlwaysOnTop;
        if (_autoItem is not null) _autoItem.IsChecked = Settings.AutoStart;
        if (_checkItem is not null) _checkItem.IsChecked = Settings.CheckUpdatesOnStart;
    }

    private void Add(string header, EventHandler click)
    {
        var item = Item(header);
        item.Click += click;
        _menu!.Items.Add(item);
    }

    private static NativeMenuItem Item(string header) => new(header);

    private static NativeMenuItem Check(string header, bool on, Action<bool> set)
    {
        var item = new NativeMenuItem(header)
        {
            ToggleType = NativeMenuItemToggleType.CheckBox,
            IsChecked = on,
        };
        item.Click += (_, _) => set(item.IsChecked == true);
        return item;
    }

    private async Task DelayedUpdateCheck()
    {
        try
        {
            await Task.Delay(8000);
            await CheckUpdate(manual: false);
        }
        catch (Exception ex) { LogSink.Write("[update] " + ex.Message); }
    }

    private async Task<bool> Ask(string title, string body, string yes, string no)
    {
        var w = new AskWindow(title, body, yes, no);
        await ShowChild(w);
        return w.Yes;
    }

    private async Task ShowChild(Window window)
    {
        _holds++;
        try
        {
            var done = new TaskCompletionSource();
            window.Closed += (_, _) => done.TrySetResult();
            window.Show();
            await done.Task;
        }
        finally { _holds--; }
    }

    private async Task SaveLater()
    {
        try { await Task.Delay(400); } catch { return; }
        try { Settings.Save(); } catch { }
    }

    private void Toast(string title, string body)
    {
        var w = new AskWindow(title, body, "好", "关闭");
        w.ShowActivated = false;
        w.Topmost = true;
        w.Show();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        timer.Tick += (_, _) => { timer.Stop(); w.Close(); };
        timer.Start();
    }

    private async Task SaveShots(string dir)
    {
        Directory.CreateDirectory(dir);
        ShowPanel();
        await Task.Delay(200);
        await Shot(_panel!, Path.Combine(dir, "panel-read.png"), 0);
        await Shot(_panel!, Path.Combine(dir, "panel-control.png"), 1);
        await Shot(_panel!, Path.Combine(dir, "panel-mode.png"), 2);
        await Shot(_panel!, Path.Combine(dir, "panel-chart.png"), 3);
        if (_pill is not null)
        {
            _pill.Show();
            await Task.Delay(150);
            SaveBitmap(_pill, Path.Combine(dir, "pill.png"));
        }
        LogSink.Write("[shot] " + dir);
    }

    private static async Task Shot(PanelWindow panel, string path, int tab)
    {
        panel.SelectTab(tab);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Task.Delay(80);
        SaveBitmap(panel, path);
    }

    private static void SaveBitmap(Window window, string path)
    {
        double scale = window.RenderScaling;
        if (scale < 1) scale = 1;
        double w = window.Bounds.Width > 1 ? window.Bounds.Width : window.Width;
        double h = window.Bounds.Height > 1 ? window.Bounds.Height : window.Height;
        int px = Math.Max(1, (int)Math.Ceiling(w * scale));
        int py = Math.Max(1, (int)Math.Ceiling(h * scale));
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(px, py), new Avalonia.Vector(96 * scale, 96 * scale));
        bitmap.Render(window);
        bitmap.Save(path);
    }

    private sealed class UiSync : System.Threading.SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => Dispatcher.UIThread.Post(() => d(state));
        public override void Send(SendOrPostCallback d, object? state) => Dispatcher.UIThread.Invoke(() => d(state));
    }
}

internal static class LinuxOptions
{
    public static bool Demo;
    public static bool ShowPanel;
    public static bool Setup;
    public static string? ScreenshotDir;
    public static Settings Settings = new();
}
