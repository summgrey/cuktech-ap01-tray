using Microsoft.Win32;

namespace CuktechTray;

/// <summary>
/// 托盘常驻主体（NativeAOT 版）：图标只是一枚状态徽标，左键开面板，右键功能菜单。
/// 实时功率交给任务栏那块数字（--taskbar）和悬停提示，托盘图标不再画数字。
///
/// 自己就是一个隐藏窗口 —— 托盘图标的回调消息、定时器、锁屏通知都发到它身上，
/// 这样不需要 WinForms 的 ApplicationContext，也不需要任何可见窗口。
/// </summary>
internal sealed class TrayApp : WinBase
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "CuktechTray";
    private static readonly UIntPtr TimerId = new(1);

    /// <summary>已连接：图标底色用面板那套绿，跟通知/状态胶囊一个色系。</summary>
    private static readonly Color ColorOn = Color.FromArgb(26, 138, 86);
    /// <summary>未连接 / 未配置：灰。</summary>
    private static readonly Color ColorOff = Color.FromArgb(94, 99, 106);

    private readonly Settings _settings;
    private readonly UiDispatcher _ui;
    private readonly DeviceHub _hub;

    /// <summary>
    /// 每台启用设备一块自己的面板（0.6.0）。没配对时这里只有一块占位面板（Profile 为 null），
    /// 好让「未配置」那些文案有地方显示。菜单 / 托盘左键 / 快捷键作用在「焦点那块」上。
    /// </summary>
    private readonly List<PanelWindow> _panels = new();
    private PanelWindow? _focus;

    private readonly TrayIcon _tray;

    /// <summary>定时关闭的调度器（0.6.1）：每秒过一遍每台设备上存着的定时。</summary>
    private readonly TimerService? _timer;
    private long _timerAt = -1;

    private TaskbarWindow? _widget;
    private WizardWindow? _wizard;
    private long _wizardAt = -1;
    private Icon? _icon;
    private string _iconKey = string.Empty;
    private string _tip = string.Empty;
    private Snapshot _snap = new();
    private string _statusOverride = string.Empty;
    private DateTime _statusOverrideUntil = DateTime.MinValue;

    private long _controlAt = -1;
    private long _updateAt = -1;
    private string _newVersion = string.Empty;
    private bool _checking;
    private bool _clientStarted;
    private long _releaseAt = -1;
    private long _saveAt = -1;
    private bool _releasePending;
    private bool _showPending;
    private bool _quitting;
    private bool _updating;

    // 面板车队自愈 / 弹出后回看（0.6.2）：真机上出现过「面板窗口被人销毁、_panels 里还是老对象」的
    // 僵尸态 —— 之后托盘左键、双击 exe、菜单里点「显示功率面板」全都毫无反应，而且一行日志都不留。
    private long _healAt = -1;
    private long _showVerifyAt = -1;
    private int _showRetry;
    private long _menuClosedAt = -1;

    public TrayApp(Settings settings, ShowOnStart showOnStart, UiDispatcher ui, bool openControl = false)
    {
        _settings = settings;
        _ui = ui;

        // 宿主窗口：不可见，只用来收托盘回调 / 定时器 / 锁屏消息
        CreateWin(0, 0, Native.WS_EX_TOOLWINDOW, Native.WS_POPUP, IntPtr.Zero, "shell");
        if (!IsValid) throw new InvalidOperationException("托盘宿主窗口建不起来");
        _ui.Attach(Hwnd, Native.WM_APP_POST);

        // 显示一下再挪到虚拟屏外：右键菜单的 owner 就是它，而 SetForegroundWindow 对
        // 从来没 ShowWindow 过的窗口是空操作 —— 拿不到前台的 owner 弹出 TrackPopupMenuEx，
        // 菜单会「出来之后不自己收起」（用户点外面也不走），鼠标点一下就是双份右键消息。
        // 挪到 -32000 只有内部记账在用，用户看不见，也不会进 Alt+Tab（WS_EX_TOOLWINDOW）。
        Native.SetWindowPos(Hwnd, IntPtr.Zero, -32000, -32000, 1, 1,
            Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        Native.ShowWindow(Hwnd, Native.SW_SHOWNOACTIVATE);

        // 车队：每台启用的设备各自一个 DeviceClient，面板各订阅自己那一台
        _hub = new DeviceHub(settings, ui);

        // 每台一块面板；一台都没有（还没配对 / 全停用了）就先建一块占位面板
        foreach (var view in _hub.Views) AddPanel(view.Profile);
        if (_panels.Count == 0) AddPanel(null);
        _focus = _panels[0];

        // 任务栏里那一小块实时功率（AP01 焦点设备 → 分口 2×2 / 总功率；否则还是单行总功率）
        if (settings.TaskbarWidget)
            _widget = new TaskbarWindow(settings, () => ShowPanel(true), GridMode(), RefreshShell, OnWidgetRightClick);

        _hub.Updated += OnSnapshot;
        _hub.AnyUpdated += OnAnyUpdated;

        _tray = new TrayIcon(Hwnd, 1, Native.WM_TRAYICON);
        _icon = WattIcon.Create(ColorOff);
        _iconKey = "off";
        _tray.Add(_icon, ProductName());

        // 定时关闭（0.6.1）：调度逻辑跟界面分开，这里只把「真去关」的权力交给 DeviceHub。
        // 气泡走 _tray，所以必须等它建好之后才能构造。
        _timer = new TimerService(settings, new HubTimerSink(_hub), (title, text) =>
            _ui.Post(_ => _tray.ShowBalloon(title, text, Native.NIIF_INFO), null));

        // 只在「蹲托盘、不弹面板」的启动方式下介绍一次自己的位置，免得第一次用的人找不到图标
        if (showOnStart == ShowOnStart.None && !settings.ShowedTrayTip)
        {
            settings.ShowedTrayTip = true;
            settings.Save();
            _tray.ShowBalloon("酷态科功率已就绪", "左键弹菜单，右键更多设置。");
        }

        if (!settings.IsComplete)
        {
            _statusOverride = "未配置：还没配对";
            _statusOverrideUntil = DateTime.MaxValue;
            // 构造函数里还不能弹窗（消息循环没跑起来，窗口画不出来），
            // 交给定时器等 800ms 再开向导；这会儿托盘图标已经在了，用户不会两眼一抹黑。
            _wizardAt = Environment.TickCount64 + 800;
        }

        // 没配对就不起蓝牙循环：settings 里 Mac 是空的，DeviceClient 每轮都会抛
        // 「MAC 格式应为 AA:BB:CC:DD:EE:FF」刷一屏日志，还白占着适配器。
        // 配对完成时 OnWizardCompleted 会把循环起起来（见那边 _clientStarted 的判断）。
        if (settings.IsComplete)
        {
            _hub.Start();
            _clientStarted = true;
        }

        // 锁屏 / 解锁：把「谁在最上面」这件事重新摆正一次
        Native.WTSRegisterSessionNotification(Hwnd, 0 /* NOTIFY_FOR_THIS_SESSION */);

        // 先把任务栏那块刷一帧：网格形态一启动就有 2×2 的占位（--），不用等第一拍数据
        RefreshShell();

        // 老配置刚被「对齐网速窗」迁移过：状态行提示一次（不落盘、不重复）
        if (settings.TaskbarAlignJustMigrated)
        {
            settings.TaskbarAlignJustMigrated = false;
            SetStatus("任务栏数字已对齐网速窗样式", 12);
        }

        // --control：启动后直接把面板翻到控制页
        if (openControl) _controlAt = Environment.TickCount64 + 500;

        // 默认每次启动查一遍新版。等 8 秒再查：先让蓝牙连上，别跟握手抢网络和 CPU
        if (settings.CheckUpdatesOnStart) _updateAt = Environment.TickCount64 + 8000;

        // 启动后是否主动弹一下面板。
        // 固定到桌面的那几块必须无条件恢复 —— 开机自启的命令行是 --tray-only（showOnStart=None），
        // 要只看这个开关，「固定了面板、重启后又没影了」就成了永远查不出来的一类问题。
        bool anyPinned = _panels.Any(x => x.Pinned);
        bool anyEdge = _panels.Any(x => x.Dock != DockEdge.None);
        if (showOnStart != ShowOnStart.None || anyPinned || anyEdge) _showAt = Environment.TickCount64 + 700;
        _showOnStart = showOnStart;

        Native.SetTimer(Hwnd, TimerId, 100, IntPtr.Zero);
    }

    private ShowOnStart _showOnStart = ShowOnStart.None;
    private long _showAt = -1;

    /// <summary>托盘提示 / 气泡里的产品名：当前设备是 AP01 就叫 15 号电能基站，否则保持原样。</summary>
    private string ProductName()
        => _hub.CurrentProfile?.IsAp01 == true ? "酷态科 15 号电能基站" : "酷态科 10 号 Ultra";

    // ---------------- 面板车队 ----------------

    /// <summary>菜单、托盘左键、快捷键作用的那块面板（最近开过的那块）。</summary>
    private PanelWindow ActivePanel
    {
        get
        {
            if (_focus is { } f) return f;
            _focus = _panels.Count > 0 ? _panels[0] : AddPanel(null);
            return _focus;
        }
    }

    /// <summary>给一台设备建一块面板（profile 为 null = 还没配对时的占位面板）。</summary>
    private PanelWindow AddPanel(DeviceProfile? profile)
    {
        IDeviceView view = profile is null ? _hub : (_hub.ViewOf(profile.Id) ?? _hub);
        var panel = new PanelWindow(view, _settings, _ui, profile);
        panel.RestorePinned(PinnedOf(profile));
        panel.SetAlwaysOnTop(TopMostOf(profile));
        panel.RestoreEdge(EdgeDock.Parse(DockOf(profile)), CollapsedOf(profile), PanelXOf(profile), PanelYOf(profile));
        panel.PinChanged += () => OnPinChanged(panel);
        panel.DockChanged += () => OnDockChanged(panel);
        panel.PortTimerRequested = i => ShowPortTimerMenu(panel, i);
        _panels.Add(panel);
        return panel;
    }

    // 面板的位置 / 固定 / 置顶 / 曲线时长：有设备档案就存档案里（每台各记各的），
    // 占位面板（还没配对）退回顶层那几个老字段 —— 老配置也是这么存的，迁移时搬进第一台。
    private bool PinnedOf(DeviceProfile? p) => p?.PanelPinned ?? _settings.PanelPinned;
    private void SetPinned(DeviceProfile? p, bool v) { if (p is not null) p.PanelPinned = v; else _settings.PanelPinned = v; }
    private bool TopMostOf(DeviceProfile? p) => p?.PanelAlwaysOnTop ?? _settings.PanelAlwaysOnTop;
    private void SetTopMost(DeviceProfile? p, bool v) { if (p is not null) p.PanelAlwaysOnTop = v; else _settings.PanelAlwaysOnTop = v; }
    private int PanelXOf(DeviceProfile? p) => p?.PanelX ?? _settings.PanelX;
    private void SetPanelX(DeviceProfile? p, int v) { if (p is not null) p.PanelX = v; else _settings.PanelX = v; }
    private int PanelYOf(DeviceProfile? p) => p?.PanelY ?? _settings.PanelY;
    private void SetPanelY(DeviceProfile? p, int v) { if (p is not null) p.PanelY = v; else _settings.PanelY = v; }
    private string DockOf(DeviceProfile? p) => p?.PanelDock ?? _settings.PanelDock;
    private void SetDock(DeviceProfile? p, string v) { if (p is not null) p.PanelDock = v; else _settings.PanelDock = v; }
    private bool CollapsedOf(DeviceProfile? p) => p?.PanelCollapsed ?? _settings.PanelCollapsed;
    private void SetCollapsed(DeviceProfile? p, bool v) { if (p is not null) p.PanelCollapsed = v; else _settings.PanelCollapsed = v; }

    protected override void Paint(Graphics g) { }

    protected override void OnWake()
    {
        _ui.Drain();
        if (_showPending)
        {
            _showPending = false;
            // 这条路径就是「用户又双击了一次 exe」：必须保证真有东西出来，
            // 所以弹完记一个回看时刻，700ms 后发现没东西就自愈重建（见 OnTimer）
            ShowPanel(false, null, verify: true);
        }
    }

    /// <summary>别的实例（用户又双击了一次 exe）请求把面板弹出来。</summary>
    public void RequestShow()
    {
        _showPending = true;
        Native.PostMessageW(Hwnd, Native.WM_APP_POST, IntPtr.Zero, IntPtr.Zero);
    }

    protected override bool OnAppMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != Native.WM_TRAYICON) return false;

        // NOTIFYICON_VERSION_4：低 16 位是鼠标事件，高 16 位是图标 ID
        uint evt = (uint)(lParam.ToInt64() & 0xFFFF);
        switch (evt)
        {
            // 左键和右键都弹菜单（issue #11 第三节 1）。Windows 上托盘图标左键弹菜单本来就是常态
            // （音量、网络、电池都是这样），而以前左键是「开关面板」——同一颗图标上有两套习惯，
            // 用户点一下没看到面板出来就会以为程序死了。现在统一成菜单：
            // 菜单第一项「显示功率面板」是加粗的默认项，一点就到，还多出「收起面板」可以显式收。
            // 连点两下不会「闪一下就关」：ShowTrayMenu 对刚关掉的那个菜单有 250ms 去抖。
            case Native.WM_LBUTTONUP:
            case Native.NIN_SELECT:
            case Native.NIN_KEYSELECT:
            case Native.WM_RBUTTONUP:
            case Native.WM_CONTEXTMENU:
                ShowTrayMenu();
                return true;
        }
        return true;
    }

    protected override void OnSessionChange(int reason)
    {
        if (reason is Native.WTS_SESSION_LOCK or Native.WTS_CONSOLE_DISCONNECT or Native.WTS_REMOTE_DISCONNECT)
            foreach (var panel in _panels) panel.OnSessionLocked();
        else if (reason is Native.WTS_SESSION_UNLOCK or Native.WTS_CONSOLE_CONNECT or Native.WTS_REMOTE_CONNECT)
            foreach (var panel in _panels) panel.OnSessionUnlocked();
    }

    protected override void OnTimer(int id)
    {
        if (id != 1 || _quitting) return;
        long now = Environment.TickCount64;
        try
        {
            if (_controlAt >= 0 && now >= _controlAt)
            {
                _controlAt = -1;
                ShowPanel(true, PanelWindow.Tab.Control);
            }

            if (_showAt >= 0 && now >= _showAt)
            {
                _showAt = -1;
                StartupShow();
            }

            if (_wizardAt >= 0 && now >= _wizardAt)
            {
                _wizardAt = -1;
                ShowWizard();
            }

            if (_updateAt >= 0 && now >= _updateAt)
            {
                _updateAt = -1;
                RunUpdateCheck(false);
            }

            if (_releasePending && _releaseAt >= 0 && now >= _releaseAt)
            {
                _releasePending = false;
                _releaseAt = -1;
                foreach (var panel in _panels)
                {
                    panel.SuppressAutoHide = false;
                    if (panel.Visible && !panel.IsForeground && !panel.ContainsCursor())
                        panel.HideNow("startup-timeout");
                }
            }

            // 固定模式下面板可能被拖走：位置变了就延后 1.2 秒存盘，别每像素写一次盘。
            // 每块面板各记各的坐标（多台时它们是各自独立拖动的）。
            foreach (var panel in _panels)
            {
                // 贴边的浮球也要记沿边位置，哪怕没点「固定」——否则下次启动浮球回到默认居中。
                if (!panel.Pinned && panel.Dock == DockEdge.None) continue;
                // 没显示出来的那块不记（GetWindowRect 这时给的是 0,0 或上次的旧值，
                // 记下来等于把用户拖好的位置写成屏幕左上角 —— 实测踩过一次）
                if (!panel.Visible) continue;
                if (!panel.TryPersistedOrigin(out int x, out int y)) continue;
                if (x == PanelXOf(panel.Profile) && y == PanelYOf(panel.Profile)) continue;
                LogSink.Write("[panel] drag-save was=" + PanelXOf(panel.Profile) + "," + PanelYOf(panel.Profile) +
                              " now=" + x + "," + y + " dock=" + EdgeDock.ToKey(panel.Dock));
                SetPanelX(panel.Profile, x);
                SetPanelY(panel.Profile, y);
                _saveAt = now + 1200;
            }

            // 面板点名（0.6.2）：每 5 秒核一遍车队里每个窗口是不是还活着。
            // 真机上出现过「窗口销毁了、_panels 还留着」的状态，那时整个程序等于死了：
            // 点托盘没反应、双击 exe 也没反应、菜单里点「显示功率面板」还是没反应。
            if (_healAt < 0 || now >= _healAt)
            {
                _healAt = now + 5000;
                int dead = 0;
                foreach (var panel in _panels) if (!panel.IsValid) dead++;
                if (dead > 0 || _panels.Count == 0) EnsurePanelsAlive("watchdog");
            }

            // 回看：刚弹过面板却没看见的话，重建一次再弹（最多两次，免得死循环）。
            // 判断依据是「窗口还在不在」，不是「有没有一块可见」（issue #11 四(a)）：
            // 以前只要没看见可见面板就重建再弹，用户手快、刚弹出来就按 Esc/点别处收起，
            // 700ms 后会被硬弹回来一次，像是在跟人抢窗口。现在只有「窗口真的没了」才重试。
            if (_showVerifyAt >= 0 && now >= _showVerifyAt)
            {
                _showVerifyAt = -1;
                int alive = 0, deadPanels = 0;
                foreach (var p in _panels) { if (p.IsValid) alive++; else deadPanels++; }
                if (_panels.Count > 0 && _panels.Any(x => x.IsValid && x.Visible))
                {
                    _showRetry = 0;
                }
                else if (deadPanels == 0 && alive > 0)
                {
                    // 窗口都活着、只是没显示：用户自己收起了，或者面板按自己的规则自动隐藏了。别抢。
                    _showRetry = 0;
                    LogSink.Write("[panel] 回看：窗口都在（" + alive + "），只是没显示，不再硬弹");
                }
                else if (_showRetry < 2)
                {
                    _showRetry++;
                    LogSink.Write("[panel] 弹完没看见面板（n=" + _panels.Count + " 可见=0），自愈重建后重试 " + _showRetry);
                    try { RebuildPanels(); } catch (Exception ex) { LogSink.Write("[panel] 自愈重建失败: " + ex.Message); }
                    ShowPanel(false);
                    _showVerifyAt = now + 900;
                }
                else
                {
                    LogSink.Write("[panel] 重试 " + _showRetry + " 次仍然没弹出来，这次先放弃（下一次点击再试）");
                    _showRetry = 0;
                }
            }

            // 定时关闭：1 秒一次就够（时间基准是墙钟，跟这个 100ms 定时器无关）
            if (_timer is not null && now >= _timerAt)
            {
                _timerAt = now + 900;
                _timer.Tick(DateTime.Now);
            }

            if (_saveAt >= 0 && now >= _saveAt)
            {
                _saveAt = -1;
                _settings.Save();
            }
        }
        catch (Exception ex)
        {
            LogSink.Write("[tray] tick: " + ex.Message);
        }
    }

    private void StartupShow()
    {
        LogSink.Write("[panel] startup tick mode=" + _showOnStart);
        if (_showOnStart == ShowOnStart.Center)
        {
            // 开发用：屏幕中央弹出一排并且不自动收起，方便截图核对排版。
            // 多台时横向错开半个面板宽，否则两块完全重叠、看着还是一块。
            var wa = WorkArea();
            int h = PanelHeight();
            for (int i = 0; i < _panels.Count; i++)
            {
                var panel = _panels[i];
                int w = PanelWidth(panel);
                int cx = wa.Left + wa.Width / 2 + (i - (_panels.Count - 1) / 2) * (w + 16);
                panel.RestorePinned(true);
                panel.SuppressAutoHide = true;
                panel.ShowNear(new Native.POINT(cx, wa.Top + wa.Height / 2 + h));
            }
            return;
        }

        bool anyPinned = _panels.Any(x => x.Pinned);
        bool anyEdge = _panels.Any(x => x.Dock != DockEdge.None);
        if (anyPinned || anyEdge)
        {
            // 浮球开机就在边上；贴边但没收起的，停在那条边上，而不是再闪一次右下角。
            // 有一块固定时，没贴边的那几块仍按老规矩一起弹出来。
            for (int i = 0; i < _panels.Count; i++)
            {
                var panel = _panels[i];
                if (panel.EdgeCollapsed)
                {
                    panel.ShowBall(i);
                    LogSink.Write("[panel] startup ball " + EdgeDock.ToKey(panel.Dock));
                    continue;
                }
                if (panel.Dock != DockEdge.None && !panel.Pinned)
                {
                    // 贴边、但静息态是展开的（上次是点开状态）：开机照样摆成浮球（PR #12 审查 M4）。
                    // 以前这里会先弹一块面板，12 秒后被 _releasePending 收掉 —— 用户看到的是
                    // 「开机冒出一块面板，十几秒后凭空消失，屏上什么都没有」。贴边的归宿就是那颗球。
                    panel.ShowBall(i);
                    LogSink.Write("[panel] startup ball(=贴边展开) " + EdgeDock.ToKey(panel.Dock));
                    continue;
                }
                if (panel.Pinned)
                {
                    ShowPanelOne(panel, false, null, i);
                    continue;
                }
                if (anyPinned)
                {
                    panel.SuppressAutoHide = true;
                    ShowPanelOne(panel, false, null, i);
                }
            }
            if (_panels.Any(x => x.Visible && !x.ShowingBall && !x.Pinned))
            {
                _releasePending = true;
                _releaseAt = Environment.TickCount64 + 12000;
            }
            _showVerifyAt = Environment.TickCount64 + 700;
            return;
        }

        // 正常启动：锚在工作区右下角。先临时关掉「失焦自动收起」——
        // 启动瞬间窗口没有前台输入权，很容易刚显示就被抢焦点收掉。
        foreach (var panel in _panels) panel.SuppressAutoHide = true;
        ShowPanel(false, null, verify: true);
        _releasePending = true;
        _releaseAt = Environment.TickCount64 + 12000;
    }

    private int PanelHeight()
    {
        var r = ActivePanel.ScreenRect();
        return r.Height;
    }

    private static Native.RECT WorkArea()
    {
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfoW(Native.MonitorFromPoint(new Native.POINT(0, 0), Native.MONITOR_DEFAULTTONEAREST), ref mi);
        return mi.rcWork;
    }

    // ---------------- 数据 ----------------

    private void OnSnapshot(Snapshot snap)
    {
        _snap = snap ?? new Snapshot();
        RefreshShell();
    }

    /// <summary>任意一台更新了（多台时每台都走这里）：记自己那条曲线、刷任务栏与托盘提示。</summary>
    private void OnAnyUpdated(DeviceProfile profile, Snapshot snap)
    {
        // 曲线页的数据只活在内存里，每天 1800 点封顶（30 分钟 @1Hz），所以两台不会互相盖掉
        PowerHistory.Add(profile.Id, snap);
        RefreshShell();
    }

    /// <summary>刷新「跟全部设备有关」的那几处：任务栏那串、托盘图标与悬停提示。</summary>
    private void RefreshShell()
    {
        if (_widget is { } w)
        {
            bool grid = GridMode();
            w.SetGridMode(grid);
            if (grid)
            {
                // AP01 形态：取焦点那一台自己的 Snapshot（不是所有设备之和）
                var snap = FocusProfile() is { } p ? _hub.SnapshotOf(p.Id) : new Snapshot();
                bool light = TaskbarGrid.ResolveLight(_settings.TaskbarTheme);
                if (TaskbarGrid.IsTotalMode(_settings.TaskbarShowMode))
                {
                    // 总功率形态：单行总功率（TaskbarShowMode = total）
                    var cell = TaskbarGrid.TotalCell(snap, DateTime.Now, _settings, light);
                    w.ApplyTotal(cell.Text, cell.Color);
                }
                else
                {
                    // 分口形态：四口各算一格
                    w.ApplyGrid(TaskbarGrid.BuildCells(snap, DateTime.Now, _settings, light));
                }
            }
            else
            {
                var (text, color) = WidgetLabel();
                w.Apply(text, color);
            }
        }
        UpdateTray();
    }

    /// <summary>
    /// 任务栏跟哪台设备走：优先焦点面板那台（ActivePanel.Profile），其次车队的当前那台，
    /// 再其次「唯一启用的那台」。一台都没有（没配对 / 全停用）返回 null。
    /// </summary>
    private DeviceProfile? FocusProfile()
    {
        if (ActivePanel.Profile is { } p) return p;
        if (_hub.CurrentProfile is { } c) return c;
        var active = _settings.Devices.Where(d => d.Enabled).ToList();
        return active.Count == 1 ? active[0] : null;
    }

    /// <summary>
    /// 任务栏形态只看焦点设备的 Kind：AP01 电能基站 → 2×2 四口；其它 → 原来那行总功率。
    /// 不看设备连没连上（没连上也照样占 2×2，四格写 --）。
    /// </summary>
    private bool GridMode() => FocusProfile()?.IsAp01 == true;

    /// <summary>
    /// 任务栏那串：单台还是「32.2W」；多台按配置顺序用 / 分隔（20.1/32.2W），
    /// 掉线那台写 --，超过三台只留前三台加一个省略号（再长就顶到 160 dip 装不下了）。
    /// 「W」只在最后出现一次 —— 每段都带 W 会挤成一片。
    /// </summary>
    private (string Text, Color Color) WidgetLabel()
    {
        var views = _hub.Views;
        var list = new List<(bool Connected, double Watts)>(views.Count);
        double total = 0;
        foreach (var v in views)
        {
            var snap = _hub.SnapshotOf(v.Profile.Id);
            list.Add((snap.Connected, snap.TotalWatts));
            if (snap.Connected) total += snap.TotalWatts;
        }

        string text = ComposeWidgetLabel(list, out bool any);
        return (text, any ? WattStyle.Total(total) : WattStyle.Dim);
    }

    /// <summary>
    /// 任务栏那串的拼法（单独抽出来是为了 --multi-selftest 能在不连设备的情况下断言，
    /// 任务栏在低权限会话里挂不上、根本看不到画出来的样子）。
    /// 单台「32.2W」；多台「20.1/32.2W」；掉线的写 --；四台起只留前三台再加一个省略号。
    /// </summary>
    internal static string ComposeWidgetLabel(IReadOnlyList<(bool Connected, double Watts)> list, out bool anyConnected)
        => global::CuktechTray.WidgetLabel.Compose(list, out anyConnected);

    private string StatusLine()
    {
        if (_statusOverride.Length > 0 && DateTime.UtcNow < _statusOverrideUntil) return _statusOverride;
        if (!_settings.IsComplete) return "未配置：还没配对";

        int n = _hub.Views.Count;
        int on = _hub.ConnectedCount;
        if (on == 0) return "未连接 · " + (_snap.Error ?? _snap.Status);
        if (n <= 1) return "已连接 · 总 " + _snap.TotalWatts.ToString("F1") + " W";
        return "已连接 " + on + "/" + n + " 台 · 合计 " + _hub.TotalWatts.ToString("F1") + " W";
    }

    private void SetStatus(string text, double seconds = 8)
    {
        _statusOverride = text;
        _statusOverrideUntil = DateTime.UtcNow.AddSeconds(seconds);
    }

    private void UpdateTray()
    {
        // 图标只表达「有没有一台连上」：实时功率看任务栏那块数字，不必再挤进 16px 的图标里
        int on = _hub.ConnectedCount;
        bool connected = on > 0;
        Color color = connected ? ColorOn : ColorOff;

        bool badge = _newVersion.Length > 0;
        string key = (connected ? "on" : "off") + (badge ? "+new" : "");
        bool iconChanged = key != _iconKey;
        if (iconChanged)
        {
            _iconKey = key;
            var next = WattIcon.Create(color, badge);
            var previous = _icon;
            _icon = next;
            // 系统需要短暂保留旧句柄，延后释放
            if (previous is not null) Task.Delay(2000).ContinueWith(_ => { try { previous.Dispose(); } catch { } });
        }

        string tip;
        if (!connected)
        {
            tip = ProductName() + "\n" + (_snap.Error ?? _snap.Status);
        }
        else if (_hub.Views.Count <= 1)
        {
            var parts = _snap.Ports.Where(p => p.Working).Select(p => p.Name + " " + p.Watts.ToString("F0") + "W");
            var detail = string.Join(" · ", parts);
            tip = "总 " + _snap.TotalWatts.ToString("F1") + " W" + (detail.Length > 0 ? "\n" + detail : "\n四口空闲");
        }
        else
        {
            // 多台：第一行合计，后面每台一行（托盘提示就这么点地方，每台的明细只写各口瓦数）
            var lines = new List<string> { "合计 " + _hub.TotalWatts.ToString("F1") + " W" };
            foreach (var v in _hub.Views)
            {
                var snap = _hub.SnapshotOf(v.Profile.Id);
                string head = v.Profile.DisplayName;
                if (!snap.Connected) { lines.Add(head + " 没连上"); continue; }
                var parts = snap.Ports.Where(x => x.Working).Select(x => x.Name + " " + x.Watts.ToString("F0") + "W");
                string detail = string.Join(" · ", parts);
                lines.Add(head + " " + snap.TotalWatts.ToString("F1") + " W" + (detail.Length > 0 ? "（" + detail + "）" : "（四口空闲）"));
            }
            tip = string.Join("\n", lines);
        }
        if (tip.Length > 120) tip = tip[..120];

        if (iconChanged || tip != _tip)
        {
            _tip = tip;
            if (_icon is not null) _tray.Update(_icon, tip);
        }
    }

    // ---------------- 面板 ----------------

    private void OnPinChanged(PanelWindow panel)
    {
        var profile = panel.Profile;
        SetPinned(profile, panel.Pinned);
        if (panel.Pinned)
        {
            var r = panel.ScreenRect();
            SetPanelX(profile, r.Left);
            SetPanelY(profile, r.Top);
        }
        _settings.Save();
        LogSink.Write("[panel] pinned=" + panel.Pinned + (profile is null ? "" : " dev=" + profile.Mac));
    }

    private void OnDockChanged(PanelWindow panel)
    {
        var profile = panel.Profile;
        SetDock(profile, EdgeDock.ToKey(panel.Dock));
        SetCollapsed(profile, panel.EdgeCollapsed);
        if (panel.TryPersistedOrigin(out int x, out int y))
        {
            SetPanelX(profile, x);
            SetPanelY(profile, y);
        }
        _settings.Save();
        LogSink.Write("[panel] dock-save " + EdgeDock.ToKey(panel.Dock) + " collapsed=" + panel.EdgeCollapsed
            + (profile is null ? "" : " dev=" + profile.Mac));
    }

    /// <summary>菜单「贴边收成浮球」：把看得见的整块贴边面板收成浮球（球态不提供展开项，点球 / 第 1 项展开）。</summary>
    private void ToggleEdgeBall()
    {
        int n = 0;
        foreach (var panel in _panels)
        {
            if (!panel.Visible || panel.ShowingBall) continue;
            panel.CollapseToEdge();
            n++;
        }
        if (n > 0) SetStatus("已收成浮球");
        LogSink.Write("[panel] 贴边收成浮球 n=" + n);
    }

    /// <summary>菜单「关闭浮球」：屏幕上的浮球一律清掉贴边并收起，配置里 Dock/Collapsed 一起清空。</summary>
    private void CloseEdgeBalls()
    {
        EnsurePanelsAlive("close-balls");
        int n = 0;
        foreach (var panel in _panels)
        {
            if (!panel.ShowingBall) continue;
            panel.CloseEdgeBall();
            n++;
        }
        _settings.Save();
        if (n > 0) SetStatus("已关闭浮球");
        LogSink.Write("[panel] 关闭浮球 n=" + n);
    }

    /// <summary>主菜单第 3 项（动态）：有可见非球面板 → 收起面板；只剩浮球 → 关闭浮球；都没有 → 不出现。</summary>
    internal enum MenuThirdKind { None, CollapsePanels, DismissEdgeBalls }

    internal static MenuThirdKind ThirdItemKind(bool anyVisibleExpanded, bool anyBall)
        => anyVisibleExpanded ? MenuThirdKind.CollapsePanels
         : anyBall ? MenuThirdKind.DismissEdgeBalls
         : MenuThirdKind.None;

    /// <summary>面板在车队里的序号（多块时默认位置依次往左错开）。</summary>
    private int PanelIndexOf(PanelWindow panel)
    {
        int i = _panels.IndexOf(panel);
        return i < 0 ? 0 : i;
    }

    private int PanelWidth(PanelWindow panel)
    {
        var r = panel.ScreenRect();
        return r.Width > 0 ? r.Width : (int)Math.Round(320 * (panel.ScaleFactor > 0 ? panel.ScaleFactor : 1.0));
    }

    /// <summary>
    /// 面板「始终在最前」。跟「固定面板到桌面」是两件事：那个只是不自动收起，
    /// 这个是压在别的窗口上面，两个开关可以同时开。
    /// </summary>
    private void ToggleAlwaysOnTop()
    {
        var panel = ActivePanel;
        panel.ToggleAlwaysOnTop();
        SetTopMost(panel.Profile, panel.AlwaysOnTop);
        _settings.Save();
    }

    /// <summary>
    /// 菜单里的「收起面板」：把看得见的面板都收掉。
    /// 0.6.2 之前这是托盘左键的行为（TogglePanel），左键改成弹菜单之后挪到这里，
    /// 逻辑原样保留：贴边的缩回浮球、固定的跳过（固定面板本来就不该被收起）、其余隐藏。
    /// </summary>
    private void HideAllPanels()
    {
        // 僵尸态（窗口没了）先修掉：否则下面全是死窗口，什么都不会发生，用户以为「点了没反应」。
        EnsurePanelsAlive("hide");

        int pinnedSkipped = 0, tucked = 0, hidden = 0;
        foreach (var panel in _panels)
        {
            if (!panel.Visible) continue;
            if (panel.ShowingBall) continue;                        // 已经是球了，本来就等于收着
            if (panel.Pinned) { pinnedSkipped++; continue; }        // 固定的不收（跟 HideNow 保持一致）
            if (panel.Dock != DockEdge.None) { panel.ShowBall(); tucked++; }   // 贴边的一律缩回浮球
            else { panel.HideNow("menu"); hidden++; }
        }
        LogSink.Write("[panel] 菜单收起 缩回浮球=" + tucked + " 隐藏=" + hidden + " 固定跳过=" + pinnedSkipped);
    }

    /// <param name="anchorToCursor">true = 出现在鼠标旁边；false = 停在右下角。</param>
    /// <param name="tab">指定停在面板的哪一页；null = 保持原样。</param>
    /// <param name="verify">true = 700ms 后回看，真弹出来了没有（没出来就自愈重建再弹）。</param>
    private void ShowPanel(bool anchorToCursor, PanelWindow.Tab? tab = null, bool verify = false)
    {
        EnsurePanelsAlive("show");
        LogSink.Write("[panel] show n=" + _panels.Count + " anchor=" + anchorToCursor +
                      (tab is { } t0 ? " tab=" + t0 : "") + (verify ? " verify" : ""));
        for (int i = 0; i < _panels.Count; i++) ShowPanelOne(_panels[i], anchorToCursor, tab, i);
        if (verify) _showVerifyAt = Environment.TickCount64 + 700;
    }

    /// <summary>
    /// 摆其中一块。多块默认位置依次往左错开（一块宽 + 12px）——
    /// 否则开机全弹出来只看得见一块，底下其实叠着好几块。
    /// </summary>
    private void ShowPanelOne(PanelWindow panel, bool anchorToCursor, PanelWindow.Tab? tab, int index)
    {
        if (!panel.IsValid)
        {
            // 窗口已经没了：以前这里会一路静默（句柄上什么都做不了，也不报错），
            // 用户看到的就是「点了没反应」，日志里一个字都没有。
            LogSink.Write("[panel] 这块面板的窗口已经没了，跳过（" + (panel.Profile?.DisplayName ?? "占位") + "）");
            return;
        }
        try
        {
            ShowPanelOneCore(panel, anchorToCursor, tab, index);
        }
        catch (Exception ex)
        {
            LogSink.Write("[panel] 摆面板失败: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    private void ShowPanelOneCore(PanelWindow panel, bool anchorToCursor, PanelWindow.Tab? tab, int index)
    {
        if (tab is { } wanted) panel.SetTab(wanted);
        var profile = panel.Profile;

        if (panel.Dock != DockEdge.None)
        {
            // 贴边后面板住在那条边上，不再跟着鼠标或右下角跑。
            // 静息态是浮球时，这一下是「点开」：失焦缩回浮球，不把偏好改成展开。
            panel.AutoHideAfterMs = 0;
            panel.OpenDocked();
            if (panel.TryPersistedOrigin(out int ox, out int oy)
                && (ox != PanelXOf(profile) || oy != PanelYOf(profile)))
            {
                SetPanelX(profile, ox);
                SetPanelY(profile, oy);
                _saveAt = Environment.TickCount64 + 1200;
            }
            LogSink.Write("[panel] dock-show " + EdgeDock.ToKey(panel.Dock)
                + " collapsed=" + panel.EdgeCollapsed + " visible=" + panel.Visible
                + (profile is null ? "" : " dev=" + profile.Mac));
            return;
        }

        if (panel.Pinned)
        {
            panel.AutoHideAfterMs = 0;
            int px = PanelXOf(profile), py = PanelYOf(profile);
            if (px != int.MinValue)
            {
                panel.ShowAtClamped(px, py);
                // 位置要是被挪回来了，就把修好的坐标写回去，别每次启动都再修一遍
                var fixedRect = panel.ScreenRect();
                LogSink.Write("[panel] restore want=" + px + "," + py + " got=" + fixedRect.Left + "," + fixedRect.Top +
                              " visible=" + panel.Visible + (profile is null ? "" : " dev=" + profile.Mac));
                if (fixedRect.Left != px || fixedRect.Top != py)
                {
                    SetPanelX(profile, fixedRect.Left);
                    SetPanelY(profile, fixedRect.Top);
                    _saveAt = Environment.TickCount64 + 1200;
                }
            }
            else
            {
                var wa = WorkArea();
                panel.ShowNear(new Native.POINT(wa.Right - index * (PanelWidth(panel) + 12), wa.Bottom));
                var r = panel.ScreenRect();
                SetPanelX(profile, r.Left);
                SetPanelY(profile, r.Top);
                // 这条分支以前不打日志：固定面板还没有坐标记录时（比如刚重置过位置）
                // 走了它也看不出任何痕迹，查起「点了没反应」来一片空白。
                LogSink.Write("[panel] restore(首次定位) got=" + r.Left + "," + r.Top +
                              " visible=" + panel.Visible + (profile is null ? "" : " dev=" + profile.Mac));
            }
            return;
        }

        // 非固定、非贴边：固定落点 —— 光标所在显示器工作区的右下角（右沿 −16dip、底沿 −12dip），
        // 多台按序号向左错开（块宽 + 12dip）；整窗 clamp 进工作区，底部永不被任务栏/屏幕边截断。
        // anchorToCursor 不再影响落点（菜单 / 托盘左键 / 任务栏块左键一律同一点）。
        panel.AutoHideAfterMs = 0;   // 主动点开的浮层不自己消失，失焦才收
        var (x, y) = CornerPanelOrigin(panel, index);
        panel.ShowAt(x, y);
        LogSink.Write("[panel] show corner=" + x + "," + y + " index=" + index + " visible=" + panel.Visible +
                      (profile is null ? "" : " dev=" + profile.Mac));
    }

    /// <summary>
    /// 非固定面板的固定落点（物理像素）：光标所在显示器工作区右下角。
    /// 右沿 = wa.Right − 16dip、底沿 = wa.Bottom − 12dip；多块第 i 块向左错开 (块宽 + 12dip)；
    /// x / y 都夹进工作区（左右各留 8dip，上下也留 8dip），所以整窗完整落在工作区内。
    /// </summary>
    private (int X, int Y) CornerPanelOrigin(PanelWindow panel, int index)
    {
        float s = panel.ScaleFactor > 0 ? panel.ScaleFactor : 1f;
        int w = (int)Math.Round(PanelWindow.FullWidthDip * s), h = (int)Math.Round(PanelWindow.FullHeightDip * s);
        var wa = CursorWorkArea();
        int mR = (int)Math.Round(16 * s), mB = (int)Math.Round(12 * s), mX = (int)Math.Round(8 * s), mY = (int)Math.Round(8 * s);
        int x = wa.Right - mR - w - index * (w + (int)Math.Round(12 * s));
        int y = wa.Bottom - mB - h;
        int loX = wa.Left + mX, hiX = Math.Max(loX, wa.Right - w - mX);
        int loY = wa.Top + mY, hiY = Math.Max(loY, wa.Bottom - h - mY);
        x = Math.Clamp(x, loX, hiX);
        y = Math.Clamp(y, loY, hiY);
        return (x, y);
    }

    /// <summary>光标所在显示器的工作区（物理像素）：多屏 / 负坐标屏都跟着光标走。</summary>
    private static Native.RECT CursorWorkArea()
    {
        Native.POINT pt = default;
        if (!Native.GetCursorPos(out pt)) pt = new Native.POINT(0, 0);
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (Native.GetMonitorInfoW(Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST), ref mi))
            return mi.rcWork;
        return WorkArea();
    }

    // ---------------- 菜单 ----------------

    /// <summary>--menu-demo：启动后把右键菜单摊在固定位置，方便截图比对（给文档/视频用）。</summary>
    public void DemoMenu()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(1200);
            _ui.Post(_ =>
            {
                // 截图/视频要的是「已连接 · 总 6.0 W」那一行，跟面板渲染图同一组数；
                // 演示模式没有真设备，所以直接借 SetStatus 的临时状态行（10 分钟足够截图）。
                SetStatus("已连接 · 总 6.0 W", 600);
                NativeMenu.Show(Hwnd, BuildMenu(), 200, 200);
                LogSink.Write("[menu] demo shown");
            }, null);
        });
    }

    /// <summary>--menu-demo-taskbar：只摊出「任务栏数字」这一层子菜单，给截图与人工核对用。</summary>
    public void DemoMenuTaskbar()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(1200);
            _ui.Post(_ =>
            {
                SetStatus("已连接 · 总 6.0 W", 600);
                NativeMenu.Show(Hwnd, TaskbarItems(), 200, 140);
                LogSink.Write("[menu] taskbar demo shown");
            }, null);
        });
    }

    private void ShowTrayMenu()
    {
        // NOTIFYICON_VERSION_4 下右键会同时来 WM_RBUTTONUP 和 WM_CONTEXTMENU，
        // 两条都开菜单就会出现「关掉一个紧接着再开一个」。菜单自己开着时也忽略。
        long now = Environment.TickCount64;
        if (NativeMenu.IsOpen)
        {
            LogSink.Write("[menu] 上一个菜单还开着，忽略这次");
            return;
        }
        if (_menuClosedAt >= 0 && now - _menuClosedAt < 250)
        {
            LogSink.Write("[menu] 刚关掉 " + (now - _menuClosedAt) + "ms，忽略重复的右键消息");
            return;
        }
        if (!Native.GetCursorPos(out var pt))
        {
            LogSink.Write("[menu] 取鼠标位置失败");
            return;
        }
        LogSink.Write("[menu] show at " + pt.X + "," + pt.Y);
        NativeMenu.Show(Hwnd, BuildMenu(), pt.X, pt.Y);
        _menuClosedAt = Environment.TickCount64;
    }

    private MenuEntry[] BuildMenu()
    {
        var modeItems = new List<MenuEntry>();
        bool modeUsable = _snap.SceneMode > 0 && _hub.IsReady;
        foreach (var m in DeviceClient.SceneModes)
        {
            int value = m.Value;
            modeItems.Add(new MenuEntry
            {
                Text = m.Name,
                Checked = _snap.SceneMode == value,
                Enabled = modeUsable,
                Click = () => SetSceneModeFromMenu(value),
            });
        }

        // 面板那三项（固定 / 置顶 / 重置）作用在焦点那块上；单台时 ActivePanel 就是唯一那块，跟以前一样
        var panel = ActivePanel;
        bool many = _panels.Count > 1;

        // 0.6.4：主菜单只留「天天要用」的几件事，其余（随 Windows 启动 / 曲线时长 / 重置位置 /
        // 重新连接 / 重新配置 / 单口采集 / 检查更新 / 关于 / 日志 / 设置文件 / 安装卸载）全部搬进
        // 自绘的「设置」窗口（TaskbarSettingsWindow）—— 系统菜单一长串，翻半天找不到想点的那条。
        bool anyVisibleExpanded = _panels.Any(x => x.Visible && !x.ShowingBall);
        bool anyBall = _panels.Any(x => x.ShowingBall);

        var items = new List<MenuEntry>
        {
            // 托盘左键/右键都弹这个菜单（issue #11 第三节 1），所以面板相关的两个动作放在最上面：
            // 「显示功率面板」加粗 = 默认项，回车/双击也能到；球态下点它就是展开那颗球（OpenDocked）。
            MenuEntry.BoldItem("显示功率面板", () => ShowPanel(true)),
            MenuEntry.Item("显示控制页", () => ShowPanel(true, PanelWindow.Tab.Control)),
        };
        // 第 3 项动态：有可见非球面板 → 「收起面板」；只剩浮球 → 「关闭浮球」；都没有就不出现
        switch (ThirdItemKind(anyVisibleExpanded, anyBall))
        {
            case MenuThirdKind.CollapsePanels:
                items.Add(MenuEntry.Item("收起面板", HideAllPanels));
                break;
            case MenuThirdKind.DismissEdgeBalls:
                items.Add(MenuEntry.Item("关闭浮球", CloseEdgeBalls));
                break;
        }
        items.Add(MenuEntry.Sep());
        if (many) items.Add(MenuEntry.WithSub("设备（" + _panels.Count + " 台）", DeviceItems()));
        // AP01（电能基站万象屏）云端版没有：设备设置（10 号 Ultra 专有属性）、单口采集（云端 5 秒一采）
        bool ap01 = panel.Profile?.IsAp01 == true;
        if (!ap01) items.Add(MenuEntry.Item("设备设置…", OpenDeviceSettings));
        items.AddRange(new[]
        {
            MenuEntry.WithSub(TimerSubTitle(), TimerItems()),
            MenuEntry.WithSub("充电模式", modeItems.ToArray()),
            MenuEntry.CheckItem("固定面板到桌面", panel.Pinned, () => panel.TogglePin()),
            MenuEntry.CheckItem("面板始终在最前", panel.AlwaysOnTop, ToggleAlwaysOnTop),
        });
        // 贴边收成浮球：只在屏幕上有可见的整块（非球）面板时出现；球态的展开走第 1 项 / 点球
        if (anyVisibleExpanded)
            items.Add(MenuEntry.Item("贴边收成浮球", ToggleEdgeBall));
        items.AddRange(new[]
        {
            MenuEntry.WithSub("任务栏数字", TaskbarItems()),
            MenuEntry.Sep(),
            MenuEntry.Dim(StatusLine()),
            MenuEntry.Sep(),
            _newVersion.Length > 0
                ? MenuEntry.DotItem("设置…（有 " + _newVersion + "）", () => OpenTaskbarSettings(TaskbarSettingsWindow.TabTaskbar))
                : MenuEntry.Item("设置…", () => OpenTaskbarSettings(TaskbarSettingsWindow.TabTaskbar)),
            MenuEntry.Item("退出", ExitApp),
        });
        return items.ToArray();
    }

    /// <summary>
    /// 「设备」子菜单：每台一行，勾在焦点那块面板对应的那台上，行尾写它自己的状态。
    /// 点一行 = 把焦点切过去，并把那块面板弹到最前（没显示的就显出来）。
    /// </summary>
    private MenuEntry[] DeviceItems()
    {
        // 每台一行，行尾写它自己的状态；点开这一行是这台自己的几件事（弹面板 / 改名 / 启停 / 忘记）。
        // 焦点那台用粗体标出来 —— 自绘菜单里勾选只对叶子项有意义，父项带子菜单就没地方放勾了。
        var items = new List<MenuEntry>();
        foreach (var panel in _panels)
        {
            if (panel.Profile is not { } profile) continue;
            var self = panel;
            var snap = _hub.SnapshotOf(profile.Id);
            string state = !snap.Connected ? "没连上" : snap.TotalWatts.ToString("F1") + " W";

            var sub = new List<MenuEntry>
            {
                MenuEntry.Item("把这台面板弹出来", () => FocusPanel(self)),
                MenuEntry.Item("改名为…", () => RenameDevice(self)),
            };
            if (profile.Enabled)
            {
                sub.Add(MenuEntry.Item("停用（不再连它，面板也收起来）", () => SetDeviceEnabled(self, false)));
            }
            else
            {
                sub.Add(MenuEntry.Item("启用（开始连它）", () => SetDeviceEnabled(self, true)));
            }
            sub.Add(MenuEntry.Sep());
            sub.Add(MenuEntry.Item("忘记这台…", () => ForgetDevice(self)));

            items.Add(new MenuEntry
            {
                Text = profile.DisplayName + "  " + state,
                Bold = ReferenceEquals(ActivePanel, panel),
                Sub = sub.ToArray(),
            });
        }
        if (items.Count == 0) items.Add(MenuEntry.Dim("还没有配对任何设备"));
        return items.ToArray();
    }

    /// <summary>给一台起名字（空名字 = 回到自动名「10 号 Ultra · 4455」）。</summary>
    private void RenameDevice(PanelWindow panel)
    {
        if (panel.Profile is not { } profile || _modalOpen) return;
        _modalOpen = true;
        try
        {
            using var w = new RenameWindow(profile.Name, profile.Mac);
            if (!w.IsValid) return;
            string? name = w.Ask();
            if (name is null) return;                     // 取消：什么都不动
            profile.Name = name;
            _settings.Save();
            LogSink.Write("[device] 改名 -> 「" + profile.DisplayName + "」");
            foreach (var p in _panels)
                if (ReferenceEquals(p.Profile, profile)) p.Repaint();
            SetStatus("名字改成「" + profile.DisplayName + "」");
        }
        finally { _modalOpen = false; }
    }

    /// <summary>启用 / 停用一台：停用等于从「车队」里摘出去，面板收掉，设置留着随时能再开。</summary>
    private void SetDeviceEnabled(PanelWindow panel, bool enabled)
    {
        if (panel.Profile is not { } profile) return;
        profile.Enabled = enabled;
        _settings.Save();
        LogSink.Write("[device] " + profile.DisplayName + " enabled=" + enabled);

        RebuildPanels();
        if (_settings.Devices.Any(d => d.Enabled && d.IsComplete)) _hub.Start();
        SetStatus((enabled ? "已启用 " : "已停用 ") + profile.DisplayName);
    }

    /// <summary>彻底忘掉一台：只删本机的配对信息，充电器那边什么都不变。</summary>
    private void ForgetDevice(PanelWindow panel)
    {
        if (panel.Profile is not { } profile) return;
        string msg = "要忘记「" + profile.DisplayName + "」吗？\n\n" +
                     "配对信息（MAC 和 token）会从本机设置里删掉，充电器那边什么都不变。\n" +
                     "想再连得重新扫码。";
        int ans = Native.MessageBoxW(Hwnd, msg, "酷态科托盘", Native.MB_YESNO | Native.MB_ICONWARNING);
        if (ans != Native.IDYES) return;

        _settings.Devices.RemoveAll(d => d.Id == profile.Id);
        _settings.SyncPrimary();
        _settings.Save();
        LogSink.Write("[device] 已忘记 " + profile.DisplayName + "（剩 " + _settings.Devices.Count + " 台）");

        RebuildPanels();
        if (_settings.Devices.Any(d => d.Enabled && d.IsComplete)) _hub.Start();
        SetStatus("已忘记 " + profile.DisplayName);
    }

    /// <summary>
    /// 设备表变了（向导刚配对完）：旧面板一块块 Dispose 掉，按新的设备表重建 ——
    /// 新配的那台从这一刻起就有自己的一块面板。
    /// </summary>
    private void RebuildPanels()
    {
        int old = _panels.Count;
        foreach (var panel in _panels) { try { panel.Dispose(); } catch { } }
        _panels.Clear();
        _focus = null;

        // 这里每一步都可能抛（设备表坏了、建窗口失败）。以前一抛就留在「车队空了」的状态：
        // 面板全没了、谁也不会再补，日志里只有一条 [ui] 回调异常。现在逐步兜住，保证最后至少有一块。
        try { _hub.Rebuild(); }
        catch (Exception ex) { LogSink.Write("[panel] 重建时刷设备表失败: " + ex.GetType().Name + ": " + ex.Message); }
        try { foreach (var view in _hub.Views) AddPanel(view.Profile); }
        catch (Exception ex) { LogSink.Write("[panel] 建面板失败: " + ex.GetType().Name + ": " + ex.Message); }
        if (_panels.Count == 0)
        {
            try { AddPanel(null); }
            catch (Exception ex) { LogSink.Write("[panel] 占位面板也建不起来: " + ex.GetType().Name + ": " + ex.Message); }
        }
        _focus = _panels.Count > 0 ? _panels[0] : null;

        // 重建后按「静息态」摆回来：贴边的一律是球（跟启动时一致，PR #12 审查 M4），fixed 的整块留着。
        // 以前条件只认 EdgeCollapsed，贴边但静息展开的会被落下 → 自愈之后屏上什么都没有。
        if (_panels.Any(x => x.Pinned || x.Dock != DockEdge.None))
        {
            for (int i = 0; i < _panels.Count; i++)
            {
                var p = _panels[i];
                if (p.Pinned) ShowPanelOne(p, false, null, i);
                else if (p.Dock != DockEdge.None) p.ShowBall(i);
            }
        }
        RefreshShell();
        LogSink.Write("[panel] 重建 n=" + _panels.Count + "（原 " + old + "）");
    }

    /// <summary>
    /// 车队自愈：只要有面板的窗口已经不在了（或车队空着），就整队重建。
    /// 真机上的僵尸态就是「_panels 里还挂着对象、HWND 早被销毁」，那种状态下什么都弹不出来。
    /// </summary>
    private void EnsurePanelsAlive(string why)
    {
        int dead = 0;
        foreach (var panel in _panels) if (!panel.IsValid) dead++;
        if (dead == 0 && _panels.Count > 0)
        {
            // 队列齐整：顺手把指向死对象的焦点清掉
            if (_focus is { } f && !f.IsValid) _focus = _panels[0];
            return;
        }
        LogSink.Write("[panel] 自愈(" + why + ")：车队 n=" + _panels.Count + " 死=" + dead + " -> 重建");
        try { RebuildPanels(); }
        catch (Exception ex) { LogSink.Write("[panel] 自愈失败: " + ex.GetType().Name + ": " + ex.Message); }
    }

    /// <summary>--panel-zombie 诊断用：把面板窗口偷偷销毁，模拟真机上出现过的那次僵尸态。
    /// 必须在 UI 线程上做（DestroyWindow 跨线程销毁窗口会把这个线程的消息处理搅死）。</summary>
    public void KillPanelsForTest()
    {
        _ui.Post(_ =>
        {
            int n = 0;
            foreach (var panel in _panels)
            {
                try { if (panel.KillForTest()) n++; } catch { }
            }
            LogSink.Write("[panel] 诊断：已销毁 " + n + " 块面板窗口（模拟僵尸态，等自愈）");
        }, null);
    }

    /// <summary>把某块面板设为焦点并弹到最前。</summary>
    private void FocusPanel(PanelWindow panel)
    {
        _focus = panel;
        panel.ShowAtCurrent();
        // 焦点换了 → 任务栏跟的那台也换了（AP01 ↔ Ultra 还要换形态），立刻刷一帧
        RefreshShell();
        LogSink.Write("[panel] focus -> " + (panel.Profile?.DisplayName ?? "占位"));
    }

    private void SetSceneModeFromMenu(int mode)
    {
        string name = "模式 " + mode;
        foreach (var m in DeviceClient.SceneModes)
            if (m.Value == mode) name = m.Name;

        _ = Task.Run(async () =>
        {
            var res = await _hub.SetSceneModeAsync(mode);
            _ui.Post(_ =>
            {
                if (res.Ok)
                {
                    SetStatus("充电模式已切到「" + name + "」（设备回读 " + _hub.SceneMode + "）");
                }
                else
                {
                    SetStatus("切到「" + name + "」失败：" + res.Error);
                    _tray.ShowBalloon("充电模式没切成", res.Error ?? string.Empty, Native.NIIF_WARNING);
                }
            }, null);
        });
    }

    private void ToggleTaskbarWidget()
    {
        if (_widget is null)
        {
            _widget = new TaskbarWindow(_settings, () => ShowPanel(true), GridMode(), RefreshShell, OnWidgetRightClick);
            RefreshShell();
        }
        else
        {
            _widget.Stop();
            _widget = null;
        }

        _settings.TaskbarWidget = _widget is not null;
        _settings.Save();
        LogSink.Write("[taskbar] enabled=" + (_widget is not null));
    }

    /// <summary>
    /// 「任务栏数字」子菜单（0.6.4 瘦身）：只剩两件事 —— 开 / 关，以及把「任务栏数字设置…」这扇门。
    /// 位置、字体、字号、粗体、口名、单位、小数位、着色、主题、大小、重置全部搬进设置窗
    /// （<see cref="TaskbarSettingsWindow"/>）的「任务栏」页签；系统菜单做不到分组单选，留着就是长串平铺。
    /// 开关保留在这儿是为了「不想开设置窗、随手点一下」的场景。
    /// </summary>
    private MenuEntry[] TaskbarItems()
    {
        bool on = _widget is not null;
        var list = new List<MenuEntry>
        {
            MenuEntry.CheckItem("显示任务栏数字", on, ToggleTaskbarWidget),
        };
        // AP01（分口 2×2 / 总功率两态）才有第 3 项；legacy 单行不参与
        if (GridMode())
        {
            bool total = TaskbarGrid.IsTotalMode(_settings.TaskbarShowMode);
            list.Add(MenuEntry.Item(total ? "切到分口 2×2" : "切到总功率",
                () => SetTaskbarShowMode(total ? "grid" : "total")));
        }
        list.Add(MenuEntry.Item("任务栏数字设置…", () => OpenTaskbarSettings(TaskbarSettingsWindow.TabTaskbar)));
        return list.ToArray();
    }

    // ---- 任务栏块形态 / 间距 / 总功率样式（设置窗与菜单共用；一律即时生效）----

    /// <summary>任务栏块右键：分口 2×2 ↔ 总功率，静默切换（不弹菜单、不弹气泡、不写状态行）。legacy 不触发。</summary>
    private void OnWidgetRightClick()
    {
        if (!GridMode()) return;
        string next = TaskbarGrid.IsTotalMode(_settings.TaskbarShowMode) ? "grid" : "total";
        _settings.TaskbarShowMode = next;
        _settings.Save();
        _widget?.ReloadSettings();
        RefreshShell();
        LogSink.Write("[taskbar] showmode=" + next + " by=widget-rightclick");
    }

    private void SetTaskbarShowMode(string mode, bool quiet = false)
    {
        string next = TaskbarGrid.IsTotalMode(mode) ? "total" : "grid";
        bool same = string.Equals(_settings.TaskbarShowMode, next, StringComparison.OrdinalIgnoreCase);
        _settings.TaskbarShowMode = next;
        _settings.Save();
        _widget?.ReloadSettings();
        RefreshShell();
        LogSink.Write("[taskbar] showmode=" + next + " quiet=" + quiet + (same ? " same" : ""));
        if (!quiet) SetStatus("任务栏数字：" + (next == "total" ? "总功率" : "分口 2×2"), 8);
    }

    private void SetTaskbarColGap(int dip, bool quiet = true)
    {
        int next = TaskbarGrid.NormalizeColGap(dip);
        _settings.TaskbarColGapDip = next;
        _settings.Save();
        _widget?.ReloadSettings();
        RefreshShell();
        LogSink.Write("[taskbar] colgap=" + next + " quiet=" + quiet);
    }

    private void SetTaskbarRowGap(int dip, bool quiet = true)
    {
        int want = TaskbarGrid.NormalizeRowGap(dip);
        _settings.TaskbarRowGapDip = want;
        _settings.Save();
        _widget?.ReloadSettings();
        RefreshShell();
        bool clamped;
        int got;
        if (_widget is not null && _widget.DockOk)
        {
            got = _widget.RowGapGotDip;
            clamped = _widget.RowGapClamped;
        }
        else
        {
            int em = TaskbarGrid.FitEmDip(
                TaskbarGrid.WantedEmDip(_settings.TaskbarFontSizeDip, 48, 1.0), 48, 1.0);
            got = TaskbarGrid.FitRowGapDip(want, 48, em, TaskbarGrid.IsManualEm(_settings.TaskbarFontSizeDip),
                out clamped);
        }
        LogSink.Write("[taskbar] rowgap want=" + want + " got=" + got + " clamped=" + (clamped ? 1 : 0) + " quiet=" + quiet);
    }

    private void SetTaskbarTotalFontSize(int dip, bool quiet = true)
    {
        int next = TaskbarGrid.NormalizeTotalFontSize(dip);
        _settings.TaskbarTotalFontSizeDip = next;
        _settings.Save();
        _widget?.ReloadSettings();
        RefreshShell();
        LogSink.Write("[taskbar] totalfont=" + next + " quiet=" + quiet);
    }

    private void SetTaskbarTotalColorMode(string mode, bool quiet = true)
    {
        string next = TaskbarGrid.IsMono(mode) ? "mono" : "watt";
        _settings.TaskbarTotalColorMode = next;
        _settings.Save();
        _widget?.ReloadSettings();
        RefreshShell();
        LogSink.Write("[taskbar] totalcolor=" + next + " quiet=" + quiet);
    }

    /// <summary>
    /// 任务栏数字换位置。quiet=true 时不动托盘状态行（设置窗里改的，菜单没开着，说了也没人看得见）。
    /// 注意 _widget 开着和关着是两条落盘路径（见 ux 交互契约的坑 #1）：两条都要静默。
    /// </summary>
    private void SetTaskbarPlace(TaskbarPlace place, bool quiet = false)
    {
        if (_widget is not null) _widget.SetPlace(place);
        else
        {
            _settings.TaskbarPlace = TaskbarWindow.PlaceKey(place);
            _settings.Save();
        }
        if (!quiet) SetStatus("任务栏数字位置：" + TaskbarPlaceName(place));
        LogSink.Write("[taskbar] place=" + TaskbarWindow.PlaceKey(place) + " quiet=" + quiet);
    }

    private void SetTaskbarWidth(int dip, bool quiet = false)
    {
        if (_widget is not null) _widget.SetWidthDip(dip);
        else
        {
            _settings.TaskbarWidthDip = TaskbarWindow.ClampWidth(dip);
            _settings.Save();
        }
        if (!quiet) SetStatus("任务栏数字宽度：" + dip + "（字号约 " + (11.0 * dip / 84).ToString("F1") + " 号）");
        LogSink.Write("[taskbar] width=" + dip + " quiet=" + quiet);
    }

    private static string TaskbarPlaceName(TaskbarPlace place) => place switch
    {
        TaskbarPlace.Center => "屏幕正中",
        TaskbarPlace.Right => "贴托盘左边（有 TrafficMonitor 时贴其左侧）",
        TaskbarPlace.Custom => "自定义左边距",
        _ => "贴开始菜单左边（自动）",
    };

    // ---- 任务栏网格的文字设置（AP01 形态，默认对齐 TrafficMonitor 网速窗）----

    /// <summary>
    /// 文字类设置改完的统一收尾：按新字段推样式档（tm / custom）→ 存盘 → 重算字体/列宽 → 立即重画，
    /// 再按变化前后给出状态行文案（8 秒）与一行日志，让用户知道「现在还是不是对齐网速样式」。
    /// </summary>
    /// <param name="field">日志里的字段名（FontSize / Bold / ShowLabels / ShowUnit / Decimals / ColorMode / Font / Theme）</param>
    /// <param name="value">日志里的值（如 port / mono / 14 / true）</param>
    /// <param name="display">状态行动作名（如「着色：按口分色」「字号：中 14」）</param>
    /// <param name="same">点的是当前已选项（值没变）</param>
    /// <param name="quiet">true = 不写托盘状态行（设置窗里改的）；只写日志。落盘与刷新照旧</param>
    private void AfterTaskbarTextChanged(string field, string value, string display, bool same, bool quiet = false)
    {
        var s = _settings;
        bool wasTm = string.Equals(s.TaskbarStyle, "tm", StringComparison.OrdinalIgnoreCase);
        s.RefreshTaskbarStyle();
        bool nowTm = string.Equals(s.TaskbarStyle, "tm", StringComparison.OrdinalIgnoreCase);
        s.Save();
        if (_widget is not null)
        {
            _widget.ReloadSettings();
            RefreshShell();
        }
        else
        {
            RefreshShell();
        }
        LogSink.Write("[taskbar] style=" + s.TaskbarStyle + " changed=" + field + " value=" + value +
                      (quiet ? " quiet" : ""));
        if (quiet) return;

        string msg;
        if (field == "Font")
        {
            msg = same
                ? "样式仍为" + (nowTm ? "对齐网速" : "自定义")
                : "字体：" + display + "，样式" + (nowTm ? "回到对齐网速" : "转为自定义");
        }
        else if (same)
        {
            msg = "样式仍为" + (nowTm ? "对齐网速" : "自定义");
        }
        else if (!wasTm && nowTm)
        {
            msg = "已改回「" + display + "」，样式回到对齐网速";
        }
        else if (wasTm && !nowTm)
        {
            msg = "已改「" + display + "」，样式转为自定义（其它项仍是对齐参数）";
        }
        else
        {
            // 样式档没变（自定义里继续改 / 只改了主题这类不属于样式的项）
            msg = "已改「" + display + "」，样式仍为" + (nowTm ? "对齐网速" : "自定义");
        }
        SetStatus(msg);
    }

    private void SetTaskbarFontSize(int dip, bool quiet = false)
    {
        int old = _settings.TaskbarFontSizeDip;
        int next = dip is 11 or 14 or 16 ? dip : 0;
        _settings.TaskbarFontSizeDip = next;
        string label = next switch
        {
            11 => "字号：小 11",
            14 => "字号：中 14",
            16 => "字号：大 16",
            _ => "字号：自动（对齐网速 9 磅 = 12 dip）",
        };
        AfterTaskbarTextChanged("FontSize", next.ToString(), label, old == next, quiet);
    }

    private void SetTaskbarBold(bool on, bool quiet = false)
    {
        bool old = _settings.TaskbarBold;
        _settings.TaskbarBold = on;
        AfterTaskbarTextChanged("Bold", on ? "true" : "false", "数值加粗：" + (on ? "开" : "关"), old == on, quiet);
    }

    private void SetTaskbarShowLabels(bool on, bool quiet = false)
    {
        bool old = _settings.TaskbarShowLabels;
        _settings.TaskbarShowLabels = on;
        AfterTaskbarTextChanged("ShowLabels", on ? "true" : "false", "显示口名：" + (on ? "开" : "关"), old == on, quiet);
    }

    private void SetTaskbarShowUnit(bool on, bool quiet = false)
    {
        bool old = _settings.TaskbarShowUnit;
        _settings.TaskbarShowUnit = on;
        AfterTaskbarTextChanged("ShowUnit", on ? "true" : "false", "显示单位：" + (on ? "开" : "关"), old == on, quiet);
    }

    private void SetTaskbarDecimals(int n, bool quiet = false)
    {
        int old = _settings.TaskbarDecimals;
        int next = n is 0 or 1 or 2 ? n : -1;
        _settings.TaskbarDecimals = next;
        string label = next switch
        {
            0 => "小数位：0",
            1 => "小数位：1",
            2 => "小数位：2",
            _ => "小数位：自动（≥100 取整）",
        };
        AfterTaskbarTextChanged("Decimals", next.ToString(), label, old == next, quiet);
    }

    private void SetTaskbarColorMode(string mode, bool quiet = false)
    {
        string old = _settings.TaskbarColorMode;
        string next = TaskbarGrid.IsMono(mode) ? "mono" : "port";
        _settings.TaskbarColorMode = next;
        string label = next == "mono" ? "着色：单色" : "着色：按口分色";
        AfterTaskbarTextChanged("ColorMode", next, label,
            string.Equals(old, next, StringComparison.OrdinalIgnoreCase), quiet);
    }

    private void SetTaskbarTheme(string theme, bool quiet = false)
    {
        string old = (_settings.TaskbarTheme ?? "").Trim().ToLowerInvariant();
        string t = (theme ?? "").Trim().ToLowerInvariant();
        string next = t is "dark" or "light" ? t : "auto";
        _settings.TaskbarTheme = next;
        string label = next switch { "dark" => "主题：深色", "light" => "主题：浅色", _ => "主题：跟随系统" };
        AfterTaskbarTextChanged("Theme", next, label, old == next, quiet);
    }

    // ---- 设置窗（TaskbarSettingsWindow）用的静默入口 ----
    // 设置窗里每一次改动都是「立即生效」：写字段 → Save → RefreshTaskbarStyle → widget.ReloadSettings
    // → RefreshShell。这里几条只是把现有 setter 的 quiet 路径包一层，不复制落盘逻辑。

    /// <summary>设置窗选了字体（已经 NormalizeTaskbarFontName 归一；空串 = 微软雅黑）。加粗是独立的一行 toggle，这里不碰它。</summary>
    internal void ApplyTaskbarFont(string normalizedName)
    {
        string old = _settings.TaskbarFontName;
        _settings.TaskbarFontName = normalizedName;
        string shown = TaskbarGrid.FontDisplayName(normalizedName);
        AfterTaskbarTextChanged("Font", shown, shown + "（" + (_settings.TaskbarBold ? "加粗" : "常规") + "）",
            string.Equals(old, normalizedName, StringComparison.Ordinal), quiet: true);
        LogSink.Write("[taskbar] 设置窗字体 -> " + shown);
    }

    /// <summary>设置窗填了自定义左边距（dip）：直接进自定义档并立即重摆。</summary>
    internal void ApplyTaskbarCustomLeft(double dip)
    {
        if (_widget is not null) _widget.SetCustomLeft(dip);
        else
        {
            _settings.TaskbarLeftDip = Math.Round(Math.Max(0, dip), 2);
            _settings.TaskbarPlace = TaskbarWindow.PlaceKey(TaskbarPlace.Custom);
            _settings.Save();
        }
        RefreshShell();
        LogSink.Write("[taskbar] 设置窗自定义左边距 dip=" + _settings.TaskbarLeftDip.ToString("F2"));
    }

    /// <summary>「撤销恢复默认」之后把样式档 / 字体 / 列宽 / 任务栏全刷一遍（字段已经由设置窗写回去了）。</summary>
    internal void QuietRefreshTaskbar()
    {
        _settings.RefreshTaskbarStyle();
        _settings.Save();
        if (_widget is not null) _widget.ReloadSettings();
        RefreshShell();
        LogSink.Write("[taskbar] 设置窗恢复/撤销 style=" + _settings.TaskbarStyle + " place=" + _settings.TaskbarPlace);
    }

    /// <summary>曲线时长（设置窗）：跟菜单里的 SetChartSpan 同一份落盘，只是不写托盘状态行。</summary>
    internal void SetChartSpanQuiet(int sec)
    {
        ActivePanel.SetChartSpan(sec);
        LogSink.Write("[panel] 设置窗曲线时长 " + sec + "s");
    }

    /// <summary>「启动时检查更新」：只改配置，不拦人。</summary>
    internal void SetCheckUpdatesOnStart(bool on)
    {
        _settings.CheckUpdatesOnStart = on;
        _settings.Save();
        LogSink.Write("[update] CheckUpdatesOnStart=" + on);
    }

    /// <summary>
    /// 「随 Windows 启动」（设置窗）：写注册表 Run 项。成功返回 true；失败返回 false 并带原因
    /// （设置窗要在底部红字反馈，不能弹 MessageBox —— 那是托盘隐藏窗的 owner，会压在设置窗下面）。
    /// </summary>
    internal bool TrySetAutoStart(bool on, out string error)
    {
        error = string.Empty;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) { error = "打不开启动项"; return false; }
            if (on) key.SetValue(RunValueName, "\"" + (Environment.ProcessPath ?? string.Empty) + "\" --tray-only");
            else key.DeleteValue(RunValueName, throwOnMissingValue: false);
            _settings.AutoStart = IsAutoStartEnabled();
            _settings.Save();
            LogSink.Write("[autostart] 设置窗 set=" + on + " now=" + _settings.AutoStart);
            return true;
        }
        catch (Exception ex)
        {
            LogSink.Write("[autostart] " + ex.Message);
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 任务栏文字类字段回「对齐网速窗」默认（网格形态用；单行形态这些字段本来就不读，一起清掉无害）。
    /// 主题也回跟随系统（UX 规范：重置即回 auto）；位置 / 宽度不在这里动。
    /// </summary>
    private void ResetTaskbarTextFields()
    {
        _settings.ResetTaskbarTextToAlign();
        _settings.TaskbarTheme = "auto";
    }

    private void ResetTaskbarPosition(bool quiet = false)
    {
        ResetTaskbarTextFields();
        // 网格形态位置回默认的「贴托盘左边 / 网速窗左侧」（Right 档）；单行形态仍回自动（开始按钮左边）
        string placeKey = TaskbarWindow.PlaceKey(GridMode() ? TaskbarPlace.Right : TaskbarPlace.Auto);
        if (_widget is null)
        {
            _settings.TaskbarLeftDip = -1;
            _settings.TaskbarPlace = placeKey;
            _settings.TaskbarWidthDip = TaskbarWindow.BaseWidthDip;
            _settings.Save();
            if (!quiet) SetStatus("任务栏数字未开启，已恢复默认");
            LogSink.Write("[taskbar] 设置窗/菜单 已重置位置与文字（任务栏数字关着） style=" + _settings.TaskbarStyle);
            return;
        }

        // ResetPosition 会把位置清成自动（网格形态 Reposition 里再落到默认 Right 档）、宽度回 84 并 Save；
        // 随后 ReloadSettings 按新文字设置重算字体/列宽并立即重画
        _widget.ResetPosition();
        _widget.ReloadSettings();
        RefreshShell();
        if (!quiet) SetStatus("已重置位置与文字（回对齐网速）");
        LogSink.Write("[taskbar] 已重置位置与文字（回对齐网速） style=" + _settings.TaskbarStyle +
                      " place=" + _settings.TaskbarPlace);
    }

    /// <summary>
    /// 面板位置记坏了（拖出屏幕、换过分辨率）时的后路：清掉记住的坐标，开着「固定」就立刻显一次，
    /// 让它按右下角重新算一遍位置存回去。
    /// </summary>
    private void ResetPanelPosition(bool quiet = false)
    {
        var panel = ActivePanel;
        panel.ClearEdge();
        SetDock(panel.Profile, "");
        SetCollapsed(panel.Profile, false);
        SetPanelX(panel.Profile, int.MinValue);
        SetPanelY(panel.Profile, int.MinValue);
        _settings.Save();
        LogSink.Write("[panel] 位置已重置 dev=" + (panel.Profile?.DisplayName ?? "占位") + (quiet ? " quiet" : ""));

        if (panel.Pinned)
        {
            ShowPanelOne(panel, false, null, PanelIndexOf(panel));
            var r = panel.ScreenRect();
            SetPanelX(panel.Profile, r.Left);
            SetPanelY(panel.Profile, r.Top);
            _settings.Save();
            if (!quiet) SetStatus("面板已回到右下角");
        }
        else
        {
            if (!quiet) SetStatus("面板位置已清空，下次打开在右下角");
        }
    }

    /// <summary>
    /// 多台时菜单里多一项「全部面板位置一起重置」：每块的位置记忆都清掉，
    /// 固定在桌面上的那几块立刻按默认位（右下角依次往左排）摆好并存回去。
    /// </summary>
    private void ResetAllPanelPositions(bool quiet = false)
    {
        foreach (var panel in _panels)
        {
            panel.ClearEdge();
            SetDock(panel.Profile, "");
            SetCollapsed(panel.Profile, false);
            SetPanelX(panel.Profile, int.MinValue);
            SetPanelY(panel.Profile, int.MinValue);
        }
        _settings.Save();

        for (int i = 0; i < _panels.Count; i++)
        {
            if (!_panels[i].Pinned) continue;
            ShowPanelOne(_panels[i], false, null, i);
            var r = _panels[i].ScreenRect();
            SetPanelX(_panels[i].Profile, r.Left);
            SetPanelY(_panels[i].Profile, r.Top);
        }
        _settings.Save();
        LogSink.Write("[panel] 全部面板位置已重置 n=" + _panels.Count + (quiet ? " quiet" : ""));
        if (!quiet) SetStatus("全部面板都回到右下角");
    }

    // ---------------- 设置窗（0.6.4） ----------------

    /// <summary>
    /// 设置窗（TaskbarSettingsWindow）的后端：只往窗口里递「读当前值」和「按现有 setter 落盘」两组回调，
    /// 落盘 / 刷新 / 派生样式档全走上面那些方法，不复制第二套配置逻辑。
    /// </summary>
    private SettingsHost BuildSettingsHost()
    {
        var host = new SettingsHost
        {
            S = _settings,
            WidgetOn = () => _widget is not null,
            Grid = () => GridMode(),
            HasData = () =>
            {
                var p = FocusProfile();
                if (p is null) return false;
                var snap = _hub.SnapshotOf(p.Id);
                return snap.Connected && snap.At != DateTime.MinValue
                       && (DateTime.UtcNow - snap.At).TotalSeconds <= TaskbarGrid.StaleSeconds;
            },
            RowGapClamped = want => _widget?.RowGapWouldClamp(want)
                                    ?? TaskbarGrid.RowGapClampedAt48(want, _settings.TaskbarFontSizeDip),
            NewVersion = () => _newVersion,
            Version = () => UpdateCheck.Current.ToString(),
            PanelCount = () => _panels.Count,
            InstalledHere = () => Installer.IsInstalledHere,
            AutoStartOn = () => IsAutoStartEnabled(),
            ChartSpan = () => ActivePanel.ChartSpan,
            PlaceLimits = () => _widget?.PlaceLimits() ?? (0, 1200),
            SetWidgetOn = v =>
            {
                if ((_widget is not null) != v) ToggleTaskbarWidget();
            },
            SetPlace = p => SetTaskbarPlace(p, quiet: true),
            SetCustomLeft = d => ApplyTaskbarCustomLeft(d),
            SetWidth = dip => SetTaskbarWidth(dip, quiet: true),
            SetFontSize = dip => SetTaskbarFontSize(dip, quiet: true),
            SetBold = on => SetTaskbarBold(on, quiet: true),
            SetShowLabels = on => SetTaskbarShowLabels(on, quiet: true),
            SetShowUnit = on => SetTaskbarShowUnit(on, quiet: true),
            SetDecimals = n => SetTaskbarDecimals(n, quiet: true),
            SetColorMode = m => SetTaskbarColorMode(m, quiet: true),
            SetTheme = t => SetTaskbarTheme(t, quiet: true),
            SetShowMode = m => SetTaskbarShowMode(m, quiet: true),
            SetColGap = dip => SetTaskbarColGap(dip, quiet: true),
            SetRowGap = dip => SetTaskbarRowGap(dip, quiet: true),
            SetTotalFontSize = dip => SetTaskbarTotalFontSize(dip, quiet: true),
            SetTotalColorMode = m => SetTaskbarTotalColorMode(m, quiet: true),
            SetFontName = n => ApplyTaskbarFont(n),
            ResetTaskbar = () => ResetTaskbarPosition(quiet: true),
            RestoreTaskbar = () => QuietRefreshTaskbar(),
            SetAutoStart = on => TrySetAutoStart(on, out _),
            SetCheckUpdates = on => SetCheckUpdatesOnStart(on),
            SetChartSpan = sec => SetChartSpanQuiet(sec),
            ResetPanelPos = () => ResetPanelPosition(quiet: true),
            ResetAllPanelPos = () => ResetAllPanelPositions(quiet: true),
            Reconnect = () => _hub.Restart(),
            Reconfigure = () => ReconfigureDevice(),
            OpenCapture = () => OpenCapture(),
            CheckUpdates = () => CheckUpdates(),
            ShowAbout = () => ShowAbout(),
            OpenLogFile = () => OpenLog(),
            OpenSettingsFile = () => OpenSettings(),
            InstallOrUninstall = () =>
            {
                if (Installer.IsInstalledHere) UninstallFromMachine();
                else InstallToMachine();
            },
        };
        return host;
    }

    /// <summary>
    /// 打开设置窗（挂在 _modalOpen 闸下）。窗口里那些「会再弹 MessageBox / 向导 / 模态窗」的动作
    /// （检查更新、重新配置、单口采集、关于、安装、卸载、设置文件）统一走 host.AfterClose：
    /// 先把设置窗关掉、释放 _modalOpen，再执行 —— 否则 MessageBox 的 owner 是托盘隐藏窗，
    /// 会被 TOPMOST 的设置窗压在底下，看着像「点了没反应」。
    /// </summary>
    internal void OpenTaskbarSettings(int tab)
    {
        if (_modalOpen) return;
        _modalOpen = true;
        var host = BuildSettingsHost();
        try
        {
            using var w = new TaskbarSettingsWindow(host, tab);
            if (w.IsValid) w.ShowModal();
        }
        finally { _modalOpen = false; }

        var after = host.AfterClose;
        if (after is not null)
        {
            try { after(); }
            catch (Exception ex) { LogSink.Write("[settings] 关窗后动作失败: " + ex.GetType().Name + ": " + ex.Message); }
        }
    }

    // ---------------- 杂项 ----------------

    private static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(RunValueName) is string s && s.Trim().Length > 0;
        }
        catch { return false; }
    }

    private void ToggleAutoStart()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return;
            if (IsAutoStartEnabled()) key.DeleteValue(RunValueName, throwOnMissingValue: false);
            else key.SetValue(RunValueName, "\"" + (Environment.ProcessPath ?? string.Empty) + "\" --tray-only");
            _settings.AutoStart = IsAutoStartEnabled();
            _settings.Save();
        }
        catch (Exception ex)
        {
            LogSink.Write("[autostart] " + ex.Message);
            MessageBox("写入注册表失败：" + ex.Message, Native.MB_OK | Native.MB_ICONWARNING);
        }
    }

    private void ReconfigureDevice() => ShowWizard();

    // 三个自绘小窗共用一把「一次只开一个」的闸：它们各自跑自己的消息循环，
    // 叠成两层嵌套循环时 Esc / 关窗的归属会变得说不清。
    private bool _modalOpen;

    // ---------------- 定时关闭（0.6.1） ----------------

    /// <summary>子菜单抬头：有几条定时就写几条，多台时点明作用在哪台上。</summary>
    private string TimerSubTitle()
    {
        var p = ActivePanel.Profile;
        int n = p?.Timers.Count ?? 0;
        string title = n > 0 ? "定时关闭（" + n + " 条）" : "定时关闭";
        if (_panels.Count > 1 && p is not null) title += " · " + p.DisplayName;
        return title;
    }

    /// <summary>
    /// 「定时关闭」子菜单。系统菜单只支持一层子菜单，所以这里的快捷项都是「关全部口」——
    /// 想只关某口或者定到某个钟点，进「自定义…」那个窗口选。
    /// </summary>
    private MenuEntry[] TimerItems()
    {
        var p = ActivePanel.Profile;
        if (p is null) return new[] { MenuEntry.Dim("还没配对设备") };

        var list = new List<MenuEntry>
        {
            MenuEntry.Dim(_panels.Count > 1 ? "下面是「" + p.DisplayName + "」的" : "到点关全部口"),
            MenuEntry.Item("30 分钟后关全部口", () => QuickTimer(30)),
            MenuEntry.Item("1 小时后关全部口", () => QuickTimer(60)),
            MenuEntry.Item("2 小时后关全部口", () => QuickTimer(120)),
            MenuEntry.Item("自定义（选口 / 选钟点）…", OpenTimerWindow),
        };

        if (p.Timers.Count > 0)
        {
            list.Add(MenuEntry.Sep());
            foreach (var t in p.Timers.Take(6))
            {
                var rule = t;
                list.Add(MenuEntry.Item("取消：" + rule.WhenLabel + " " + rule.WhatLabel, () => CancelTimer(p, rule)));
            }
            if (p.Timers.Count > 1)
                list.Add(MenuEntry.Item("全部取消（" + p.Timers.Count + " 条）", () => CancelAllTimers(p)));
        }
        return list.ToArray();
    }

    /// <summary>菜单里的快捷项：一律「关全部口」，由本机执行（设备端倒计时只支持单口）。</summary>
    private void QuickTimer(int minutes)
    {
        if (ActivePanel.Profile is not { } p) return;
        if (!AddTimer(p, new TimerRule
            {
                Kind = "after",
                Minutes = minutes,
                Port = -1,
                CreatedUnix = DateTimeOffset.Now.ToUnixTimeSeconds(),
            })) return;

        LogSink.Write("[timer] 新增 device=" + p.DisplayName + " " + minutes + " 分钟后关全部口");
        SetStatus(minutes + " 分钟后关全部口（" + p.DisplayName + "）", 8);
    }

    /// <summary>加一条本机定时（太长的列表不让人无限堆，留 12 条上限）。</summary>
    private bool AddTimer(DeviceProfile p, TimerRule rule)
    {
        if (p.Timers.Count >= 12)
        {
            SetStatus("定时太多了（上限 12 条），先取消几条");
            return false;
        }
        p.Timers.Add(rule);
        _settings.Save();
        return true;
    }

    private void CancelTimer(DeviceProfile p, TimerRule rule)
    {
        if (!p.Timers.Remove(rule)) return;
        _settings.Save();
        LogSink.Write("[timer] 取消 device=" + p.DisplayName + " " + rule.WhenLabel + " " + rule.WhatLabel);
        SetStatus("取消了「" + rule.WhenLabel + " " + rule.WhatLabel + "」", 6);
    }

    private void CancelAllTimers(DeviceProfile p)
    {
        int n = p.Timers.Count;
        if (n == 0) return;
        p.Timers.Clear();
        _settings.Save();
        LogSink.Write("[timer] 全部取消 device=" + p.DisplayName + " n=" + n);
        SetStatus("把 " + p.DisplayName + " 的 " + n + " 条定时都取消了", 6);
    }

    /// <summary>
    /// 面板控制页点头口名弹出来的小菜单（0.6.1）：几档常用时长直接写设备端倒计时
    /// （设备自己断电，电脑关着也有效），想按钟点或者关全部口就走「更多定时…」那个窗口。
    /// </summary>
    private void ShowPortTimerMenu(PanelWindow panel, int index)
    {
        if (_modalOpen) return;
        var profile = panel.Profile;
        if (profile is null) return;
        var view = _hub.ViewOf(profile.Id);
        if (view is null) return;
        if (!view.IsReady)
        {
            SetStatus("「" + profile.DisplayName + "」现在没连着，先等它连上", 6);
            return;
        }

        string name = Snapshot.PortNames[index];
        var items = new List<MenuEntry>();
        if (!profile.IsAp01)
        {
            // 设备端倒计时（PIID 9~12）是 10 号 Ultra 的属性；AP01 云端版没有这一项，只留本机定时
            items.Add(MenuEntry.Dim(name + " 多久之后断电"));
            items.Add(MenuEntry.Item("15 分钟后", () => SetPortCountdown(profile, view, index, 15)));
            items.Add(MenuEntry.Item("30 分钟后", () => SetPortCountdown(profile, view, index, 30)));
            items.Add(MenuEntry.Item("1 小时后", () => SetPortCountdown(profile, view, index, 60)));
            items.Add(MenuEntry.Item("2 小时后", () => SetPortCountdown(profile, view, index, 120)));
            items.Add(MenuEntry.Sep());
            items.Add(MenuEntry.Item("取消 " + name + " 的倒计时", () => SetPortCountdown(profile, view, index, 0)));
        }
        items.Add(MenuEntry.Item("更多定时（钟点 / 关全部口）…", OpenTimerWindow));

        Native.GetCursorPos(out var pt);
        NativeMenu.Show(Hwnd, items.ToArray(), pt.X, pt.Y);
    }

    private void SetPortCountdown(DeviceProfile profile, IDeviceView view, int port, int minutes)
    {
        string name = Snapshot.PortNames[port];
        _ = Task.Run(async () =>
        {
            DeviceClient.ControlResult res;
            try { res = await view.SetCountdownAsync(port, minutes).ConfigureAwait(false); }
            catch (Exception ex) { res = new DeviceClient.ControlResult(false, ex.Message); }

            _ui.Post(_ =>
            {
                if (res.Ok)
                {
                    string what = minutes == 0
                        ? "把 " + name + " 的倒计时取消了"
                        : minutes + " 分钟后关 " + name;
                    SetStatus(what + "（充电器自己执行）", 8);
                    _tray.ShowBalloon("定时定好了", profile.DisplayName + "：" + what + "。");
                    LogSink.Write("[timer] 设备端倒计时 device=" + profile.DisplayName + " port=" + port + " min=" + minutes);
                }
                else
                {
                    SetStatus("写定时失败：" + res.Error, 8);
                    _tray.ShowBalloon("定时没设上", res.Error ?? string.Empty, Native.NIIF_WARNING);
                    LogSink.Write("[timer] 设备端倒计时失败 port=" + port + " min=" + minutes + " err=" + res.Error);
                }
            }, null);
        });
    }

    private void OpenTimerWindow()
    {
        if (_modalOpen) return;
        _modalOpen = true;
        try
        {
            using var w = new TimerWindow(_settings, ActivePanel.Profile);
            if (!w.IsValid) return;
            var r = w.Ask();
            if (r is null) return;                        // 关闭：什么都不动
            ApplyTimerEdit(r);
        }
        finally { _modalOpen = false; }
    }

    /// <summary>
    /// 把窗口里的选择落地。两条路：
    /// 单口 + 「N 分钟后」→ 写设备端倒计时（PIID 9~12，设备自己断电，电脑关着也有效，实测有效）；
    /// 其它 → 存进 settings，由 <see cref="TimerService"/> 到点执行（电脑得开着）。
    /// </summary>
    private void ApplyTimerEdit(TimerEditResult r)
    {
        if (r.Profile is not { } p) return;
        string what = r.Port < 0 || r.Port > 3 ? "关全部口" : "只关 " + Snapshot.PortNames[r.Port];
        string when = r.Kind == "after"
            ? r.Minutes + " 分钟后"
            : (r.Daily ? "每天 " : "今天 ") + r.AtLocal;

        if (r.DeviceCountdown)
        {
            var view = _hub.ViewOf(p.Id);
            if (view is null)
            {
                SetStatus("「" + p.DisplayName + "」现在没连着，这条没设上", 8);
                return;
            }

            LogSink.Write("[timer] 写设备端倒计时 device=" + p.DisplayName + " port=" + r.Port + " min=" + r.Minutes);
            _ = Task.Run(async () =>
            {
                DeviceClient.ControlResult res;
                try { res = await view.SetCountdownAsync(r.Port, r.Minutes).ConfigureAwait(false); }
                catch (Exception ex) { res = new DeviceClient.ControlResult(false, ex.Message); }

                _ui.Post(_ =>
                {
                    if (res.Ok)
                    {
                        SetStatus("充电器会在 " + when + what + "（它自己执行）", 8);
                        _tray.ShowBalloon("定时定好了", p.DisplayName + "：" + when + what + "，充电器自己会断电。");
                    }
                    else
                    {
                        SetStatus("写定时失败：" + res.Error, 8);
                        _tray.ShowBalloon("定时没设上", res.Error ?? string.Empty, Native.NIIF_WARNING);
                    }
                }, null);
            });
            return;
        }

        if (!AddTimer(p, new TimerRule
            {
                Kind = r.Kind,
                Minutes = r.Minutes,
                AtLocal = r.AtLocal,
                Daily = r.Daily,
                Port = r.Port,
                CreatedUnix = DateTimeOffset.Now.ToUnixTimeSeconds(),
            })) return;

        LogSink.Write("[timer] 新增本机定时 device=" + p.DisplayName + " " + when + " " + what
                      + (r.Daily ? " daily" : ""));
        SetStatus("定好了：" + when + what + "（本机执行，电脑得开着）", 10);
    }

    private void OpenDeviceSettings()
    {
        if (_modalOpen) return;
        _modalOpen = true;
        try
        {
            using var w = new DeviceSettingsWindow(_hub);
            if (w.IsValid) w.ShowModal();
        }
        finally { _modalOpen = false; }
    }

    private void OpenCapture()
    {
        if (_modalOpen) return;
        _modalOpen = true;
        try
        {
            using var w = new CaptureWindow(_hub);
            if (w.IsValid) w.ShowModal();
        }
        finally { _modalOpen = false; }
    }

    private void ShowAbout()
    {
        if (_modalOpen) return;
        _modalOpen = true;
        try
        {
            using var w = new AboutWindow();
            if (w.IsValid) w.ShowModal();
        }
        finally { _modalOpen = false; }
    }

    /// <summary>
    /// 扫码配对向导：菜单「重新配置设备…」和「首次启动还没配对」都走这里。
    /// 窗口自己画（0.3.3 那份是 WinForms，AOT 版没有 WinForms），完成后
    /// settings 已经落盘，这里只负责把设备连接重启一次。
    /// </summary>
    public void ShowWizard()
    {
        if (_wizard is { IsValid: true })
        {
            _wizard.ShowWizard();
            return;
        }
        if (_wizard is not null)
        {
            var dead = _wizard;
            _wizard = null;
            dead.Dispose();
        }

        var w = new WizardWindow(_settings, _ui);
        if (!w.IsValid)
        {
            w.Dispose();
            MessageBox("向导窗口建不起来（系统资源不足或 DPI 异常），先用托盘菜单里的「打开设置文件」手工填 Mac / TokenHex。",
                Native.MB_OK | Native.MB_ICONERROR);
            return;
        }
        _wizard = w;
        w.Completed += () =>
        {
            _wizard?.Dispose();
            _wizard = null;
            OnWizardCompleted();
        };
        w.Cancelled += () =>
        {
            _wizard?.Dispose();
            _wizard = null;
        };
        w.ShowWizard();
    }

    private void OnWizardCompleted()
    {
        _statusOverride = string.Empty;
        _statusOverrideUntil = DateTime.MinValue;
        SetStatus("配对好了，正在连…", 20);
        RebuildPanels();                                    // 配对完设备表可能变了：按新表重建面板
        if (_clientStarted) _hub.Restart();
        else { _hub.Start(); _clientStarted = true; }        // 首次配对：循环这时候才第一次起来
        _tray.ShowBalloon("配对好了", "正在连这台充电器，连上就能看功率了。");
        ShowPanel(true);
    }

    /// <summary>菜单「检查更新…」：用户主动点的，那就什么都直说。</summary>
    private void CheckUpdates() => RunUpdateCheck(true);

    /// <param name="manual">
    /// true = 用户点的菜单，有话直说（弹框、告诉他已经是最新版）；
    /// false = 启动时自动查的那一遍，安静点：只有真发现新版才点红点 + 冒个气泡，不拿弹框拦人。
    /// </param>
    private void RunUpdateCheck(bool manual)
    {
        if (_updating)
        {
            if (manual) MessageBox("正在下载新版本，等它下完再说。", Native.MB_OK | Native.MB_ICONINFORMATION);
            return;
        }

        if (_checking)
        {
            if (manual) SetStatus("正在检查更新，稍等一下…", 6);
            return;
        }

        _checking = true;
        if (manual) SetStatus("正在检查更新…", 20);
        _ = Task.Run(async () =>
        {
            var res = await UpdateCheck.RunAsync();
            _ui.Post(_ =>
            {
                _checking = false;
                AfterUpdateCheck(res, manual);
            }, null);
        });
    }

    /// <summary>
    /// 查到版本之后：能原地替换就问「下不下」，不能就老实退回打开下载页。
    /// 「不能」的三种情况都在这里提前判掉，免得下完 9 MB 才发现装不进去。
    /// </summary>
    private void AfterUpdateCheck(UpdateCheck.Result res, bool manual)
    {
        if (_quitting) return;
        var cur = UpdateCheck.Current;

        if (!res.Ok)
        {
            LogSink.Write("[update] 检查失败: " + res.Error);
            if (manual)
                MessageBox("这次没检查成：" + res.Error + "\n\n可能是没网，或者 GitHub 一时连不上。稍后再试，也可以自己去这里看：\n" +
                          UpdateCheck.RepoUrl + "/releases", Native.MB_OK | Native.MB_ICONWARNING);
            return;
        }

        if (res.Latest is null)
        {
            LogSink.Write("[update] 没读出最新版本号");
            if (manual)
                MessageBox("没读出最新版本号，自己去这里看吧：\n" + UpdateCheck.RepoUrl + "/releases",
                    Native.MB_OK | Native.MB_ICONINFORMATION);
            return;
        }

        if (res.Latest <= cur)
        {
            // 之前查到的那个版本已经不新了（或者已经装上去了）：把红点收掉
            if (_newVersion.Length > 0)
            {
                _newVersion = string.Empty;
                UpdateTray();
            }
            if (manual)
                MessageBox("已经是最新版（" + cur + "）。", Native.MB_OK | Native.MB_ICONINFORMATION);
            return;
        }

        LogSink.Write("[update] 有新版本 " + res.Latest + "（当前 " + cur + "）asset=" + res.AssetName +
                      " size=" + res.AssetSize + " sha=" + res.AssetSha256);
        SetStatus("有新版本 " + res.Latest, manual ? 30 : 120);

        string latest = res.Latest.ToString();
        bool first = _newVersion != latest;
        _newVersion = latest;
        UpdateTray();   // 托盘图标右上角点亮红点，菜单里「检查更新…」也会带上版本号

        if (!manual)
        {
            // 启动时自动查到的：不拦人，只冒一个气泡；要不要装交给用户自己点
            if (first)
                _tray.ShowBalloon("有新版本 " + res.Latest,
                    "右键点这个图标 →「检查更新…」就能自动下载替换。不想每次启动都查，可以在设置文件里把 CheckUpdatesOnStart 改成 false。",
                    Native.NIIF_INFO);
            return;
        }

        string head = "有新版了：" + res.Latest + "（你现在用的是 " + cur + "）。\n\n";

        string? blocker = null;
        if (res.AssetUrl.Length == 0) blocker = "这次发布里没找到能直接替换的 exe";
        else if (res.AssetSize <= 0) blocker = "发布里没写文件大小，没法校验";
        else if (!UpdateCheck.IsSha256(res.AssetSha256)) blocker = "发布里没写 SHA256，没法确认下到的是不是原文件";
        else if (!Updater.CanWriteDir(Installer.SelfDir)) blocker = "程序所在目录不可写（" + Installer.SelfDir + "）";

        if (blocker is not null)
        {
            LogSink.Write("[update] 不能自动更新: " + blocker);
            int openPage = Native.MessageBoxW(Hwnd,
                head + "这一份没法自动更新：" + blocker + "。\n\n现在打开下载页？",
                "检查更新", Native.MB_YESNO | Native.MB_ICONINFORMATION);
            if (openPage == Native.IDYES) OpenUrl(res.ReleaseUrl);
            return;
        }

        int go = Native.MessageBoxW(Hwnd,
            head +
            "现在下载并更新吗？\n\n" +
            "• 下载 " + Mb(res.AssetSize) + "，先校验 SHA256 再替换\n" +
            "• 装在哪就更新到哪，不需要管理员权限\n" +
            "• 换好之后程序自动重启，充电器要重新连一次（约 4 秒）\n\n" +
            "选「否」只打开下载页，不动现在的程序。",
            "检查更新", Native.MB_YESNOCANCEL | Native.MB_ICONQUESTION);

        if (go == Native.IDYES) StartUpdate(res);
        else if (go == Native.IDNO) OpenUrl(res.ReleaseUrl);
    }

    /// <summary>下载到 exe 同目录（同卷改名才是原子的），进度写进托盘悬停提示。</summary>
    private void StartUpdate(UpdateCheck.Result res)
    {
        _updating = true;
        string staged = Updater.StagedPath;
        long reported = 0;
        SetStatus("正在下载更新 0%（共 " + Mb(res.AssetSize) + "）", 600);
        LogSink.Write("[update] 开始下载 " + res.AssetUrl + " -> " + staged);

        _ = Task.Run(async () =>
        {
            void Progress(long got, long total)
            {
                if (got == reported) return;
                reported = got;
                string text = "正在下载更新 " + Percent(got, total) + "%（" + Mb(got) + "/" + Mb(total) + "）";
                _ui.Post(_ => SetStatus(text, 600), null);
            }

            var r = await Updater.DownloadAsync(res.AssetUrl, res.AssetSize, res.AssetSha256, staged, Progress, CancellationToken.None);
            _ui.Post(_ => AfterUpdateDownloaded(res, r), null);
        });
    }

    private void AfterUpdateDownloaded(UpdateCheck.Result res, Updater.DownloadResult r)
    {
        _updating = false;
        if (_quitting) return;

        if (!r.Ok)
        {
            SetStatus("更新下载失败", 30);
            int go = Native.MessageBoxW(Hwnd,
                "新版本没下载成：\n" + r.Error + "\n\n要不要打开下载页手动下载？",
                "更新没成", Native.MB_YESNO | Native.MB_ICONWARNING);
            if (go == Native.IDYES) OpenUrl(res.ReleaseUrl);
            return;
        }

        LogSink.Write("[update] 校验通过，准备替换：" + r.Path);

        // 正在跑的 exe 换不掉，只能起一份副本在自己退出后动手
        if (!Updater.LaunchApply(out var err))
        {
            LogSink.Write("[update] 起更新助手失败: " + err);
            MessageBox("新版本下载好了，但没法自动替换（" + err + "）。\n\n" +
                       "关掉本程序，再把这个文件改名成 CuktechTray.exe 覆盖原文件：\n" + r.Path,
                Native.MB_OK | Native.MB_ICONWARNING);
            return;
        }

        SetStatus("正在重启完成更新…", 600);
        MessageBox("下载好了，点确定就开始重启，几秒后自动回来。\n\n升级完充电器会重新连一次。",
            Native.MB_OK | Native.MB_ICONINFORMATION);
        ExitApp();
    }

    private static string Mb(long bytes) => bytes <= 0 ? "?" : (bytes / 1048576.0).ToString("F1") + " MB";

    private static int Percent(long got, long total) =>
        total <= 0 ? 0 : (int)Math.Clamp(got * 100L / total, 0, 100);

// ---------------- 安装 / 卸载 ----------------

    /// <summary>
    /// 这一版把安装做进了主程序：绿色版和安装版共用一个 exe，
    /// 「安装」= 把正在跑的这份复制到用户目录 + 开始菜单快捷方式 + HKCU 卸载入口，无需 UAC。
    /// </summary>
    private void InstallToMachine()
    {
        string dir = Installer.DefaultDir;
        if (Installer.IsInstalledHere)
        {
            MessageBox("这一份就是从安装目录跑起来的，不用再装一遍。\n\n" + Installer.SelfDir,
                Native.MB_OK | Native.MB_ICONINFORMATION);
            return;
        }

        string? existing = Installer.InstalledDir;
        string hint = existing is not null && !Installer.SamePath(existing, dir)
            ? "\n\n（这台电脑现在记的安装位置是：" + existing + "，安装会把它改到上面这个目录）"
            : string.Empty;

        int r = Native.MessageBoxW(Hwnd,
            "把「" + Installer.ShortName + "」装到这台电脑？\n\n" +
            "安装位置：" + dir + "\n" +
            "会创建开始菜单快捷方式，并在「设置 → 应用」里留下卸载入口；\n" +
            "只写当前用户（HKCU + 用户目录），不需要管理员权限。" +
            hint + "\n\n装完请从开始菜单打开装好的那一份，这份绿色版可以直接退出。",
            "安装到本机", Native.MB_YESNO | Native.MB_ICONQUESTION);
        if (r != Native.IDYES) return;

        SetStatus("正在安装…");
        _ = Task.Run(() =>
        {
            bool ok = Installer.Install(dir, IsAutoStartEnabled(), false, out var error, out var warn);
            _ui.Post(_ =>
            {
                if (ok)
                {
                    LogSink.Write("[install] 用户从托盘菜单安装成功 dir=" + dir);
                    MessageBox("已经装好了：\n" + dir +
                        "\n\n开始菜单里能找到「" + Installer.ShortName + "」，" +
                        "「设置 → 应用」里也有卸载入口。\n\n现在可以从开始菜单打开装好的那一份了。" +
                        (string.IsNullOrEmpty(warn) ? "" : "\n\n（有件事没成：" + warn + "）"),
                        Native.MB_OK | Native.MB_ICONINFORMATION);
                }
                else
                {
                    MessageBox("安装没成：" + error, Native.MB_OK | Native.MB_ICONWARNING);
                }
            }, null);
        });
    }

    private void UninstallFromMachine()
    {
        string dir = Installer.InstalledDir ?? Installer.SelfDir;
        int r = Native.MessageBoxW(Hwnd,
            "从这台电脑上卸掉「" + Installer.ShortName + "」？\n\n" +
            "会删除：" + dir + "\n" +
            "还有开始菜单快捷方式，以及「设置 → 应用」里的这条记录。\n\n" +
            "不会动 %LOCALAPPDATA%\\CuktechTray 里的设置和日志。",
            "卸载", Native.MB_YESNO | Native.MB_ICONQUESTION);
        if (r != Native.IDYES) return;

        SetStatus("正在卸载…");
        _ = Task.Run(() =>
        {
            bool ok = Installer.Uninstall(out var error);
            _ui.Post(_ =>
            {
                if (ok)
                {
                    LogSink.Write("[uninstall] 用户从托盘菜单卸载成功");
                    MessageBox("已卸载，程序就要退出了。", Native.MB_OK | Native.MB_ICONINFORMATION);
                    ExitApp();
                }
                else
                {
                    MessageBox("卸载没成：" + error, Native.MB_OK | Native.MB_ICONWARNING);
                }
            }, null);
        });
    }

    private void MessageBox(string text, uint type)
    {
        Native.MessageBoxW(Hwnd, text, "酷态科托盘", type);
    }

    private void OpenUrl(string url)
    {
        try { Native.ShellExecuteW(Hwnd, "open", url, null, null, Native.SW_SHOWNORMAL); }
        catch (Exception ex) { LogSink.Write("[update] 打开链接失败: " + ex.Message); }
    }

    private void OpenLog()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "logs");
        Directory.CreateDirectory(path);
        Native.ShellExecuteW(Hwnd, "open", path, null, null, Native.SW_SHOWNORMAL);
    }

    private void OpenSettings()
    {
        if (File.Exists(Settings.FilePath))
            Native.ShellExecuteW(Hwnd, "open", Settings.FilePath, null, null, Native.SW_SHOWNORMAL);
        else
            MessageBox("配置文件不存在：\n" + Settings.FilePath + "\n\n请重新运行程序以自动导入，或手工创建。",
                Native.MB_OK | Native.MB_ICONINFORMATION);
    }

    public void ExitApp()
    {
        if (_quitting) return;
        _quitting = true;
        try { _widget?.Stop(); } catch { }
        _widget = null;
        try { _wizard?.Dispose(); } catch { }
        _wizard = null;
        try { _tray.Remove(); } catch { }
        try
        {
            if (IsValid) Native.WTSUnRegisterSessionNotification(Hwnd);
            Native.KillTimer(Hwnd, TimerId);
        }
        catch { }
        try
        {
            // 别让蓝牙断开卡住退出：最多等 1.5 秒
            var stop = Task.Run(() => _hub.StopAsync());
            stop.Wait(1500);
        }
        catch { }
        _icon?.Dispose();
        _icon = null;
        foreach (var panel in _panels) { try { panel.Dispose(); } catch { } }
        _panels.Clear();
        Native.PostQuitMessage(0);
    }

    public override void Dispose()
    {
        try { Native.KillTimer(Hwnd, TimerId); } catch { }
        _icon?.Dispose();
        _icon = null;
        base.Dispose();
    }
}

/// <summary>启动时是否主动弹一次面板。</summary>
internal enum ShowOnStart
{
    None,
    Corner,
    Center,
}