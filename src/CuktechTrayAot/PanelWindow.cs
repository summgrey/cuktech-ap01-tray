using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace CuktechTray;

/// <summary>
/// 无边框深色浮层，三个页签：读数 / 控制 / 模式。
/// 这是 v0.4.0 的 NativeAOT + Win32 版本，画法与旧 WinForms 版逐像素对齐
/// （同一套设计尺寸、同一套颜色、同一批字体字号），区别只是画笔从 TextRenderer/GDI+ 换成自己封的 GdiText/GDI+。
/// </summary>
internal sealed class PanelWindow : WinBase
{
    // ---- 设计尺寸（96 DPI 下的逻辑像素，实际按 DPI 缩放）----
    private const int DesignW = 320;
    /// <summary>整块面板的设计宽（dip）：TrayApp 算固定落点时不用先建窗口 / 读窗口矩形。</summary>
    internal const int FullWidthDip = DesignW;
    // 0.4.2：原来 360 高、行距 42，四行读数一路顶到页脚，看着挤成一坨。
    // 现在整体放高 36，行距 42→48，模式卡 44→50、卡距 52→58，页脚跟着下沉。
    private const int DesignH = 404;
    /// <summary>整块面板的设计高（dip）。</summary>
    internal const int FullHeightDip = DesignH;
    private const int TabY = 46;
    private const int TabH = 24;
    private const int TabW = 58;
    private const int TabGap = 6;
    private const int BigY = 82;
    private const int LineY = 146;
    private const int HeadY = 152;
    private const int RowTop = 176;
    private const int RowStep = 48;
    private const int FootY = 372;
    // 曲线页（0.5.4 新增的第四个页签）：图表区上沿在副标题下面，下沿给图例和峰值/平均留两行
    private const int ChartTop = 138;
    private const int ChartBottom = 330;
    private const int ChartAxisW = 30;      // 左边留给刻度数字（"160W" 这种）

    private static readonly Color BgTop = Color.FromArgb(34, 38, 45);
    private static readonly Color BgBottom = Color.FromArgb(20, 23, 28);
    private static readonly Color BorderColor = Color.FromArgb(58, 64, 74);
    private static readonly Color Fg = Color.FromArgb(232, 234, 237);
    private static readonly Color Dim = WattStyle.Dim;
    private static readonly Color Faint = Color.FromArgb(110, 117, 126);
    private static readonly Color Ok = WattStyle.Ok;
    private static readonly Color Warn = WattStyle.Warn;
    private static readonly Color Bad = WattStyle.Bad;
    private static readonly Color SepColor = Color.FromArgb(44, 49, 57);
    // 0.4.8：原来 C2 / A 那两行有一层隔行底纹（8% 白），被指出「四行应该长得一样」，整条去掉了
    private static readonly Color BarIdle = Color.FromArgb(58, 63, 72);

    private const string PinGlyph = "\uE718";
    private const string UnpinGlyph = "\uE77A";

    public enum Tab { Read, Control, Mode, Chart }

    private enum StatusKind { None, Busy, Ok, Bad }

    private readonly IDeviceView _client;
    private readonly DeviceProfile? _profile;

    /// <summary>当前这台的模式表：10 号 Ultra 四档（AI/数码生态/单口/均衡）与 AP01 四档（AI/极速单充/均衡/自定义）语义不同。</summary>
    private (int Value, string Name, string Hint)[] ModeList
        => _profile?.IsAp01 == true ? Ap01DeviceClient.Modes : DeviceClient.SceneModes;
    private readonly UiDispatcher _ui;
    private readonly Settings _settings;
    private Snapshot _snap = new();
    private Tab _tab = Tab.Read;

    private DateTime _shownAt;
    private bool _dragging;
    private bool _dragMoved;
    private int _downX, _downY;
    private int _grabAlong;
    private Native.POINT _dragGrab;

    // 贴边 / 浮球。_along 是自由轴上的期望起点（左右 = 顶边 Y，上下 = 左边 X），
    // int.MinValue = 还没摆过，第一次显示时沿这条边居中。
    private DockEdge _dock;
    private bool _collapsed;
    private bool _peek;          // 悬停临时展开，松手缩回，不改静息态
    private bool _hold;          // 点开了，但静息态仍是浮球：失焦缩回浮球，不彻底收起
    private int _along = int.MinValue;
    private int _seedX = int.MinValue;
    private int _seedY = int.MinValue;
    private bool _collapseHover;
    private bool _ballHover;
    private bool _hoverArmed;
    private bool _resumeAfterLock;

    private bool _busy;
    private bool _demoRender;   // --render-demo：假装已就绪，好看到「能操作」时的配色
    private string _status = "";
    private StatusKind _statusKind;
    private int _hoverTab = -1;
    private bool _hoverSpan;
    private int _hoverSwitch = -1;
    private int _hoverPortName = -1;

    /// <summary>0.6.1：控制页点接口名（C1/C3+A…）就要给这口设个定时，由 TrayApp 接过去弹小菜单。</summary>
    public Action<int>? PortTimerRequested;
    private int _hoverMode = -1;
    private bool _pinHover;
    private int _awayTicks;
    private string _footOverride = "";
    private DateTime _footOverrideUntil;

    private GdiFont _fTitle = null!, _fStatus = null!, _fBig = null!, _fUnit = null!,
                    _fHead = null!, _fName = null!, _fVal = null!, _fValBold = null!,
                    _fFoot = null!, _fTab = null!, _fIcon = null!, _fBall = null!, _fBallUnit = null!;

    public int AutoHideAfterMs { get; set; }
    public bool SuppressAutoHide { get; set; }
    public bool Pinned { get; private set; }

    /// <summary>
    /// 面板是否「始终在最前」。跟 Pinned 互相独立：Pinned 只是「不自动收起」，
    /// 这个是压在别的窗口上面；两个可以同时开（固定住、又始终在最前）。
    /// </summary>
    public bool AlwaysOnTop { get; private set; }
    public Tab CurrentTab => _tab;

    /// <summary>贴在哪条边上。None = 自由浮着，跟 0.6.2 以前一样。</summary>
    public DockEdge Dock => _dock;

    /// <summary>静息态是浮球（贴边之后才有意义）。悬停展开时这个仍是 true。</summary>
    public bool EdgeCollapsed => _dock != DockEdge.None && _collapsed;

    /// <summary>现在屏幕上就是那颗浮球，不是展开的面板，也不是悬停预览。</summary>
    public bool ShowingBall => Visible && BallChrome;

    /// <summary>
    /// 贴着边、而且现在就是整块展开的样子（不是球、也不是悬停预览）。
    /// 菜单文案要用这个而不是 EdgeCollapsed（PR #12 审查 M2）：_collapsed 记的是「静息态」，
    /// 用户点开球看着的时候它仍是 true，菜单就会写着「展开贴边浮球」而面板明明已经展开。
    /// </summary>
    public bool ExpandedNow => _dock != DockEdge.None && !BallChrome;

    /// <summary>贴边或收起状态变了，TrayApp 负责写进 settings.json。</summary>
    public event Action? DockChanged;

    /// <summary>最近一次自动收起的时间。点托盘图标的瞬间常常先触发一次「失焦收起」，
    /// 这一次点击不应该又把它弹回来，靠这个时间戳做 300ms 去抖。</summary>
    public DateTime LastAutoHiddenAt { get; private set; }

    public event Action? PinChanged;
    public event Action? CloseRequested;

    public PanelWindow(IDeviceView client, Settings settings, UiDispatcher ui, DeviceProfile? profile = null)
    {
        _client = client;
        _profile = profile;
        _ui = ui;
        _settings = settings;
        LogSink.Write("[panel] 1 CreateWin");
        CreateWin(DesignW, DesignH, Native.WS_EX_TOOLWINDOW, Native.WS_POPUP,
            IntPtr.Zero, "panel");
        LogSink.Write("[panel] 2 hwnd=" + Hwnd + " scale=" + Scale.ToString("F2"));
        if (Hwnd == IntPtr.Zero) return;
        _snap = client.Last ?? new Snapshot();
        LogSink.Write("[panel] 3 snap");
        ApplyScale();
        LogSink.Write("[panel] 4 scaled");
        Native.SetTimer(Hwnd, (UIntPtr)1, 350, IntPtr.Zero);
        client.Updated += OnClientUpdated;
        LogSink.Write("[panel] 建立 ok scale=" + Scale.ToString("F2"));
    }

    // 截断而不是四舍五入：旧版每一处都写的 (int)(v * _s)，1.25 倍下 6*1.25=7.5 会被截成 7，
    // 用 Math.Round 会变 8，页签/卡片这些靠间距累加的横坐标就一格一格错开（第三格差 2px）
    private int S(float v) => (int)(v * Scale);

    /// <summary>窗口圆角半径（像素）。绘制和 SetWindowRgn 必须用同一个整数值，
    /// 否则 region 比背景圆角大半个像素时，抗锯齿边缘会和底色混出一丝暗角。</summary>
    private int RadiusPx => S(14);

    /// <summary>能不能真的下发命令（决定按钮是亮色还是灰掉）。</summary>
    private bool CanWrite => (_demoRender || _client.IsReady) && _snap.Connected && !_busy;

    private void OnClientUpdated(Snapshot snap)
        => _ui.Post(_ =>
        {
            _snap = snap?.Clone() ?? new Snapshot();
            Invalidate();
        }, null);

    protected override void OnDpiChanged(float scale, Native.RECT suggested)
    {
        ApplyScale(suggested);
    }

    /// <summary>字体量化基准：真机是窗口 DPI 缩放；--render-scale 诊断渲染时由外部指定 1.25。</summary>
    private float _fontBase;

    private void ApplyScale(Native.RECT suggested = default)
    {
        DisposeFonts();
        float s = Scale;
        float fb = _fontBase > 0f ? _fontBase : s;
        LogSink.Write("[panel] fonts start s=" + s.ToString("F2"));
        _fTitle = GdiFont.Create("Microsoft YaHei UI", 13, s, bold: true, fontBase: fb);
        LogSink.Write("[panel] f1=" + _fTitle.Handle);
        _fStatus = GdiFont.Create("Microsoft YaHei UI", 11.5f, s, fontBase: fb);
        _fBig = GdiFont.Create("Segoe UI", 38, s, bold: true, fontBase: fb);
        _fUnit = GdiFont.Create("Segoe UI", 14, s, fontBase: fb);
        // 表头要显示「接口/电压/电流/功率」，必须用中文字体：写成 Segoe UI 时汉字走
        // 字体链接回退，回退字体的 ascent 与 Segoe UI 不同，DrawText 垂直居中会整体上移 2px
        // （旧版 PanelForm.cs:191 用的就是 Microsoft YaHei UI）
        _fHead = GdiFont.Create("Microsoft YaHei UI", 11, s, fontBase: fb);
        _fName = GdiFont.Create("Segoe UI", 13, s, bold: true, fontBase: fb);
        _fVal = GdiFont.Create("Segoe UI", 13, s, fontBase: fb);
        _fValBold = GdiFont.Create("Segoe UI", 14, s, bold: true, fontBase: fb);
        _fFoot = GdiFont.Create("Microsoft YaHei UI", 10.5f, s, fontBase: fb);
        _fTab = GdiFont.Create("Microsoft YaHei UI", 11.5f, s, fontBase: fb);
        _fIcon = GdiFont.Create("Segoe MDL2 Assets", 13, s, fontBase: fb);
        _fBall = GdiFont.Create("Segoe UI", 15, s, bold: true, fontBase: fb);
        _fBallUnit = GdiFont.Create("Segoe UI", 9, s, fontBase: fb);
        LogSink.Write("[panel] fonts ok");
        // 只要贴着边，一律交给 ApplyDockLayout 重排（PR #12 审查 H1）。
        // 以前这里写的是「球 / 悬停预览 / 临时展开」这三种情况才重排，漏掉了最普通的一种：
        // 贴边 + 静息展开。DPI 一变只改尺寸不改位置，贴右边的面板左缘留在旧位置、宽度变大，
        // 右边缘就被推出屏幕；贴左边遇到缩放变小时反过来留一条缝，而且之后没有任何代码会补。
        if (_dock != DockEdge.None)
        {
            // 贴边时位置由工作区决定，系统建议的那个矩形直接用不上（尺寸也是按我们的设计稿算的）
            ApplyDockLayout(show: Visible, activate: false);
        }
        else
        {
            // 没贴边：位置是用户自己拖的，就用系统建议的矩形（审查 M6）。
            // 以前把 suggested 整个丢掉，跨屏、改缩放之后面板会「字变大了但位置没动」，
            // 一半探到屏幕外或者跟任务栏叠在一起。
            bool useSuggested = suggested.Right > suggested.Left && suggested.Bottom > suggested.Top;
            Native.SetWindowPos(Hwnd, IntPtr.Zero,
                useSuggested ? suggested.Left : 0, useSuggested ? suggested.Top : 0,
                S(DesignW), S(DesignH),
                (useSuggested ? 0 : (int)Native.SWP_NOMOVE) | (int)Native.SWP_NOZORDER | (int)Native.SWP_NOACTIVATE);
            // 圆角是用窗口 region 裁出来的，不是画出来的：双缓冲走的是屏幕兼容 DDB（没有 alpha
            // 通道），Paint 只铺一块圆角背景，矩形窗口的四个角就会露出底色（0.4.2 之前就是这样，
            // 用户看到的是「圆角外补了四个黑角」）。贴边浮球的圆形 region 在 ApplyDockLayout 里另设。
            SetRoundedRegion(RadiusPx);
        }
        LogSink.Write("[panel] pos ok");
        LogSink.Write("[panel] region r=" + S(14) + " w=" + Width + " h=" + Height);
        Invalidate();
    }

    private void DisposeFonts()
    {
        _fTitle?.Dispose(); _fStatus?.Dispose(); _fBig?.Dispose(); _fUnit?.Dispose();
        _fHead?.Dispose(); _fName?.Dispose(); _fVal?.Dispose(); _fValBold?.Dispose();
        _fFoot?.Dispose(); _fTab?.Dispose(); _fIcon?.Dispose();
        _fBall?.Dispose(); _fBallUnit?.Dispose();
    }

    // ==================== 绘制 ====================

    private Color BackdropAt(int y)
    {
        int h = Math.Max(1, Height);
        float t = Math.Clamp(y / (float)h, 0f, 1f);
        return Color.FromArgb(
            (int)Math.Round(BgTop.R + (BgBottom.R - BgTop.R) * t),
            (int)Math.Round(BgTop.G + (BgBottom.G - BgTop.G) * t),
            (int)Math.Round(BgTop.B + (BgBottom.B - BgTop.B) * t));
    }

    private void Text(Graphics g, string? text, GdiFont font, Color color, float x, float y, float w, float h,
        TextAnchor anchor = TextAnchor.Left)
    {
        if (string.IsNullOrEmpty(text)) return;
        var rect = new Rectangle((int)x, (int)y, (int)w, (int)h);
        Color c = color.A < 255 ? GdiText.Blend(color, BackdropAt(rect.Y + rect.Height / 2)) : color;
        GdiText.Draw(g, text, font, c, rect, anchor, ellipsis: true);
    }

    private int MeasureText(Graphics g, string? text, GdiFont font)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        IntPtr hdc = g.GetHdc();
        try { return font.Measure(text, hdc); }
        finally { g.ReleaseHdc(hdc); }
    }

    /// <summary>这块面板绑的那台设备（占位面板 / 未配置时为 null）。</summary>
    public DeviceProfile? Profile => _profile;

    /// <summary>当前缩放（外面算默认摆位要估窗口宽度时用得到；WinBase 里是 protected）。</summary>
    internal float ScaleFactor => Scale;

    /// <summary>外面改了显示内容（比如刚给这台改完名）之后叫它重画一次。</summary>
    internal void Repaint() => Invalidate();

    /// <summary>曲线数据的桶名：每台一份，单台 / 占位用空串。</summary>
    private string DeviceKey => _profile?.Id ?? string.Empty;

    /// <summary>
    /// 顶栏那个名字。只有一台设备时仍是产品名「酷态科 10 号 Ultra」—— 与 0.5.x 逐像素一致，
    /// 单台用户不该看到面板上冒出一个「10 号 Ultra · 4455」；两台以上才写各自的名字，
    /// 否则两块面板长得一模一样，根本分不清哪块是哪台。
    /// </summary>
    private string TitleText
    {
        get
        {
            bool single = _profile is null || _settings.Devices.Count(d => d.Enabled) <= 1;
            if (_profile?.IsAp01 == true)
                return single ? "酷态科 15 号电能基站" : _profile.DisplayName;
            return single ? "酷态科 10 号 Ultra" : _profile!.DisplayName;
        }
    }

    private float TitleWidth
    {
        get
        {
            bool single = _profile is null || _settings.Devices.Count(d => d.Enabled) <= 1;
            if (_profile?.IsAp01 == true) return single ? 190 : 168;
            return single ? 150 : 168;
        }
    }

    protected override void Paint(Graphics g)
    {
        if (BallChrome)
        {
            PaintBall(g);
            return;
        }

        float s = Scale;
        var full = new RectangleF(0, 0, Width, Height);

        using (var path = RoundRect(full, RadiusPx))
        using (var bg = new LinearGradientBrush(new PointF(0, 0), new PointF(0, Height), BgTop, BgBottom))
            g.FillPath(bg, path);
        StrokeRound(g, new RectangleF(0, 0, Width - 1, Height - 1), RadiusPx, BorderColor, 1f);

        float pad = 16 * s;
        Text(g, TitleText, _fTitle, Fg, pad, 12 * s, TitleWidth * s, 22 * s);

        Color dotColor = _snap.Connected
            ? Ok
            : (_snap.Status.Contains('…') || _snap.Status.Contains("连接") ? Warn : Bad);
        var pinRect = PinButtonRect;
        int statusRight = ShowCollapseButton ? CollapseButtonRect.Left : pinRect.Left;
        DrawStatusLabel(g, _snap.Status, dotColor, statusRight - 10 * s);

        using (var pinPath = RoundRect(pinRect, 6 * s))
        {
            // 平时不给底（0.3.3 就是这样）：常显的淡底会让顶部比旧版多一块灰斑
            Color pinBg = Pinned ? Color.FromArgb(40, Ok) : _pinHover ? Color.FromArgb(24, Fg) : Color.FromArgb(0, Fg);
            if (pinBg.A > 0)
                using (var b = new SolidBrush(pinBg)) g.FillPath(b, pinPath);
            // 不加描边：0.3.3 的图钉固定后只有一层绿底（PanelForm.cs:243-248），
            // 多描一圈边会让按钮看着比旧版亮一块
        }
        GdiText.Draw(g, Pinned ? UnpinGlyph : PinGlyph, _fIcon,
            Pinned ? Ok : (_pinHover ? Fg : Faint), pinRect, TextAnchor.Center);

        if (ShowCollapseButton)
        {
            var tuckRect = CollapseButtonRect;
            if (_collapseHover)
            {
                using var tuckPath = RoundRect(tuckRect, 6 * s);
                using var b = new SolidBrush(Color.FromArgb(24, Fg));
                g.FillPath(b, tuckPath);
            }
            GdiText.Draw(g, CollapseGlyph, _fIcon, _collapseHover ? Fg : Faint, tuckRect, TextAnchor.Center);
        }

        DrawTab(g, TabReadRect, "读数", _tab == Tab.Read, _hoverTab == 0);
        DrawTab(g, TabControlRect, "控制", _tab == Tab.Control, _hoverTab == 1);
        DrawTab(g, TabModeRect, "模式", _tab == Tab.Mode, _hoverTab == 2);
        DrawTab(g, TabChartRect, "曲线", _tab == Tab.Chart, _hoverTab == 3);

        if (_tab == Tab.Read) PaintReadPage(g);
        else if (_tab == Tab.Control) PaintControlPage(g);
        else if (_tab == Tab.Mode) PaintModePage(g);
        else PaintChartPage(g);

        var (footText, footColor) = FootStatus();
        Text(g, footText, _fFoot, footColor, pad, FootY * s, Width - pad * 2, 18 * s);
    }

    /// <summary>贴边浮球：深色圆底、靠屏幕那一侧一条薄荷色，中间是这台的总功率。</summary>
    private void PaintBall(Graphics g)
    {
        var full = new RectangleF(0, 0, Width, Height);
        int rad = Math.Max(1, Math.Min(Width, Height) / 2);
        using (var path = RoundRect(full, rad))
        using (var bg = new LinearGradientBrush(new PointF(0, 0), new PointF(0, Height), BgTop, BgBottom))
            g.FillPath(bg, path);
        Color ring = _ballHover ? Ok : BorderColor;
        StrokeRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Math.Max(1, rad - 1), ring, Math.Max(1f, Scale));

        int thick = Math.Max(3, S(4));
        RectangleF tick = _dock switch
        {
            DockEdge.Right => new RectangleF(Width - S(3) - thick, Height * 0.28f, thick, Height * 0.44f),
            DockEdge.Top => new RectangleF(Width * 0.28f, S(3), Width * 0.44f, thick),
            DockEdge.Bottom => new RectangleF(Width * 0.28f, Height - S(3) - thick, Width * 0.44f, thick),
            _ => new RectangleF(S(3), Height * 0.28f, thick, Height * 0.44f),
        };
        FillRound(g, tick, thick / 2f, _snap.Connected ? Ok : Faint);

        string num = _snap.Connected ? WattStyle.Format(_snap.TotalWatts) : "--";
        Color numColor = _snap.Connected ? WattStyle.Total(_snap.TotalWatts) : Faint;
        var numRect = _snap.Connected
            ? new Rectangle(S(2), S(8), Math.Max(1, Width - S(4)), S(28))
            : new Rectangle(S(2), S(12), Math.Max(1, Width - S(4)), S(32));
        // 球是个圆形 region，文字一溢出就被直接切掉半个数字（PR #12 审查 L4）。
        // 正常情况「6.0 / 99.9」装得下，但字体回退、系统里换了等宽字体、OEM 放大字体都可能撑破，
        // 所以这里量一次，装不下就把字号按比例降下来。
        int avail = Math.Max(1, Width - S(8));
        int numW = MeasureText(g, num, _fBall);
        if (numW > avail)
        {
            float shrunk = 15f * Math.Max(0.55f, avail / (float)numW);
            var small = GdiFont.Create("Segoe UI", shrunk, Scale, bold: true,
                fontBase: _fontBase > 0f ? _fontBase : Scale);
            try { GdiText.Draw(g, num, small, numColor, numRect, TextAnchor.Center); }
            finally { small.Dispose(); }
        }
        else
        {
            GdiText.Draw(g, num, _fBall, numColor, numRect, TextAnchor.Center);
        }
        if (_snap.Connected)
            GdiText.Draw(g, "W", _fBallUnit, Dim, new Rectangle(S(2), S(34), Math.Max(1, Width - S(4)), S(16)), TextAnchor.Center);
    }

    private void PaintReadPage(Graphics g)
    {
        float s = Scale;
        float pad = 16 * s;

        double total = _snap.TotalWatts;
        string big = _snap.Connected ? WattStyle.Format(total) : "--";
        Color bigColor = _snap.Connected ? WattStyle.Total(total) : Faint;
        var bigRect = new Rectangle((int)pad, (int)(BigY * s), (int)(220 * s), (int)(52 * s));
        GdiText.Draw(g, big, _fBig, bigColor, bigRect, TextAnchor.Left);
        int bigW = MeasureText(g, big, _fBig);
        Text(g, "W", _fUnit, Dim, pad + bigW + 4 * s, (BigY + 14) * s, 30 * s, 24 * s);
        Text(g, "总输出", _fHead, Faint, pad + bigW + 40 * s, (BigY + 16) * s, 70 * s, 20 * s);

        using (var pen = new Pen(SepColor, Math.Max(1, s)))
            g.DrawLine(pen, pad, LineY * s, Width - pad, LineY * s);

        Text(g, "接口", _fHead, Faint, pad, HeadY * s, 40 * s, 18 * s);
        Text(g, "电压", _fHead, Faint, 56 * s, HeadY * s, 76 * s, 18 * s, TextAnchor.Right);
        Text(g, "电流", _fHead, Faint, 132 * s, HeadY * s, 76 * s, 18 * s, TextAnchor.Right);
        Text(g, "功率", _fHead, Faint, 208 * s, HeadY * s, 96 * s, 18 * s, TextAnchor.Right);

        for (int i = 0; i < 4; i++)
            DrawPort(g, _snap.Ports[i], RowTop * s + i * RowStep * s, i);
    }

    private void PaintControlPage(Graphics g)
    {
        float s = Scale;
        float pad = 16 * s;

        Text(g, "点右边的开关即断/通；点接口名能定时关", _fFoot, Dim, pad, 112 * s, 260 * s, 18 * s);

        Text(g, "接口", _fHead, Faint, pad, HeadY * s, 40 * s, 18 * s);
        Text(g, "实时读数", _fHead, Faint, 54 * s, HeadY * s, 120 * s, 18 * s);
        Text(g, "开关", _fHead, Faint, 256 * s, HeadY * s, 48 * s, 18 * s, TextAnchor.Right);

        for (int i = 0; i < 4; i++)
            DrawControlRow(g, _snap.Ports[i], RowTop * s + i * RowStep * s, i);
    }

    private void PaintModePage(Graphics g)
    {
        float s = Scale;
        float pad = 16 * s;
        Text(g, "点一下就切，充电器立刻换策略，不用再保存", _fFoot, Dim, pad, 100 * s, 262 * s, 18 * s);
        for (int i = 0; i < ModeList.Length; i++)
            DrawModeCard(g, ModeCardRect(i), i);
    }

    // ==================== 曲线页（0.5.4） ====================

    /// <summary>四路各自的线色：蓝 / 绿 / 橙 / 紫。挑的是深色底上能互相区分、也不跟「绿=正常、红=报错」撞的色相。</summary>
    private static readonly Color[] LineColors =
    {
        Color.FromArgb(59, 130, 246),
        Color.FromArgb(34, 197, 94),
        Color.FromArgb(245, 158, 11),
        Color.FromArgb(167, 139, 250),
    };

    /// <summary>点时长胶囊循环的四档（秒）。</summary>
    internal static readonly int[] SpanChoices = { 60, 300, 900, 1800 };

    /// <summary>这台面板的曲线时长存在自己的 DeviceProfile 里，两台可以各自看不同的窗口。</summary>
    private int ChartSecondsStored
    {
        get => _profile?.ChartSeconds ?? _settings.ChartSeconds;
        set
        {
            if (_profile is not null) _profile.ChartSeconds = value;
            else _settings.ChartSeconds = value;
        }
    }

    internal int ChartSpan
    {
        get
        {
            int v = ChartSecondsStored;
            return v >= 10 && v <= 1800 ? v : 60;
        }
    }

    internal static string SpanLabel(int sec) => sec switch
    {
        60 => "最近 1 分钟",
        300 => "最近 5 分钟",
        900 => "最近 15 分钟",
        1800 => "最近 30 分钟",
        _ => "最近 " + sec + " 秒",
    };

    /// <summary>点一下时长胶囊：在四档预设里循环；当前是自定义值（菜单里填的）就回到最小那档。</summary>
    private void CycleChartSpan()
    {
        int cur = ChartSpan;
        int next = SpanChoices[0];
        for (int i = 0; i < SpanChoices.Length; i++)
        {
            if (SpanChoices[i] == cur) { next = SpanChoices[(i + 1) % SpanChoices.Length]; break; }
        }
        SetChartSpan(next);
    }

    internal void SetChartSpan(int sec)
    {
        if (sec < 10 || sec > 1800) return;
        ChartSecondsStored = sec;
        _settings.Save();
        Invalidate();
    }

    /// <summary>纵轴顶：20W 一档向上取整，最小 20W。固定 20 的倍数，刻度写出来是整数，看着不脏。</summary>
    private static double NiceMax(double w)
        => w <= 20 ? 20 : Math.Ceiling(w / 20.0) * 20;

    private void PaintChartPage(Graphics g)
    {
        float s = Scale;
        float pad = 16 * s;
        int span = ChartSpan;

        var pts = PowerHistory.Snapshot(DeviceKey, span);
        double max = 0;
        // 每一路自己在窗口里的峰值：整条都是 0 的那一路不画线（插着但没输出，画出来就是贴在 0 轴上的一条横线，
        // 看着像坐标轴重了一条，其实一点信息都没有 —— 用户就是这么反馈的第一眼印象）
        var peakEach = new double[4];
        foreach (var p0 in pts)
        {
            for (int i = 0; i < 4; i++)
            {
                double w = p0.At(i);
                if (w > max) max = w;
                if (w > peakEach[i]) peakEach[i] = w;
            }
        }
        double top = NiceMax(max);

        // 0.5.7：副标题直接点名「现在哪几路在输出」。只有 C3 输出时，不用再去底下图例里对颜色
        Text(g, ChartSubtitle(peakEach), _fFoot, Dim, pad, 100 * s, 196 * s, 18 * s);
        var spanRect = ChartSpanRect;
        using (var path = RoundRect(spanRect, 10 * s))
        {
            using (var b = new SolidBrush(_hoverSpan ? Color.FromArgb(38, 44, 54) : Color.FromArgb(26, 30, 36)))
                g.FillPath(b, path);
            using (var pen = new Pen(BorderColor, 1f)) g.DrawPath(pen, path);
        }
        Text(g, SpanLabel(span), _fFoot, Fg, spanRect.X, spanRect.Y, spanRect.Width, spanRect.Height, TextAnchor.Center);

        int x0 = S(16 + ChartAxisW), x1 = S(DesignW - 16), y0 = S(ChartTop), y1 = S(ChartBottom);

        for (int k = 0; k <= 2; k++)
        {
            double v = top * k / 2.0;
            int y = y1 - (int)((y1 - y0) * (v / top));
            using (var pen = new Pen(k == 0 ? Color.FromArgb(52, 57, 66) : SepColor, 1f))
                g.DrawLine(pen, x0, y, x1, y);
            if (k > 0)
                Text(g, ((int)Math.Round(v)) + "W", _fFoot, Faint, pad, y - S(9), S(ChartAxisW - 4), S(16), TextAnchor.Right);
        }
        Text(g, "0W", _fFoot, Faint, pad, y1 - S(9), S(ChartAxisW - 4), S(16), TextAnchor.Right);

        // 每条线的末端位置，画完线统一在末端标口名（标在线里面会被后画的线压住）
        var endPts = new List<(PointF P, int I)>();

        if (pts.Count < 2)
        {
            Text(g, "数据还不够，等十几秒再看", _fFoot, Faint, x0, S((ChartTop + ChartBottom) / 2), x1 - x0, S(18), TextAnchor.Center);
        }
        else
        {
            double from = PowerHistory.Now - span;
            var seg = new List<PointF>();
            for (int i = 0; i < 4; i++)
            {
                if (peakEach[i] < 0.5) continue;   // 这一路整段都没输出，不画
                seg.Clear();
                using var pen = new Pen(LineColors[i], Math.Max(1f, 1.6f * s)) { LineJoin = LineJoin.Round };
                void Flush()
                {
                    if (seg.Count >= 2) g.DrawLines(pen, seg.ToArray());
                    else if (seg.Count == 1)
                        using (var b = new SolidBrush(LineColors[i]))
                            g.FillEllipse(b, seg[0].X - 1.5f * s, seg[0].Y - 1.5f * s, 3 * s, 3 * s);
                    seg.Clear();
                }
                bool hasLast = false;
                PointF last = default;
                foreach (var p0 in pts)
                {
                    double w = p0.At(i);
                    if (w < 0) { Flush(); continue; }
                    float x = x0 + (float)((p0.T - from) / span * (x1 - x0));
                    if (x < x0) x = x0;
                    if (x > x1) x = x1;
                    float y = y1 - (float)(Math.Min(w, top) / top * (y1 - y0));
                    last = new PointF(x, y);
                    hasLast = true;
                    seg.Add(last);
                }
                Flush();
                if (hasLast) endPts.Add((last, i));
            }

            // 线末端标口名：一眼看出这条线是哪一路，不用回图例对颜色。靠右了就写到线的左边，
            // 两条线末端挨太近就往下错开一行（免得叠成一坨）
            float labelW = 34 * s;
            endPts.Sort((a, b) => a.P.Y.CompareTo(b.P.Y));
            float prevY = float.MinValue;
            foreach (var (lp, li) in endPts)
            {
                float ly = lp.Y - S(18);
                if (ly < y0) ly = y0;
                if (prevY > float.MinValue && ly < prevY + S(13)) ly = prevY + S(13);
                if (ly + S(16) > y1) ly = y1 - S(16);
                prevY = ly;
                float lx = lp.X + S(5);
                if (lx + labelW > x1) lx = lp.X - S(5) - labelW;
                if (lx < x0) lx = x0;
                // 标签垫一层半透明底：线正好从字下面穿过时也读得清
                string label = NameOf(li);
                float tw = MeasureText(g, label, _fFoot);
                using (var bgPath = RoundRect(new RectangleF(lx - S(3), ly - S(1), tw + S(6), S(17)), 4 * s))
                {
                    using var bgBrush = new SolidBrush(Color.FromArgb(205, 22, 26, 32));
                    g.FillPath(bgBrush, bgPath);
                }
                Text(g, label, _fFoot, LineColors[li], lx, ly, labelW, S(16), TextAnchor.Left);
            }
        }

        // 图例：四个小方块 + 名字，一行排开
        float lx0 = pad;
        for (int i = 0; i < 4; i++)
        {
            var box = new Rectangle((int)lx0, (int)(336 * s + 3 * s), S(10), S(10));
            bool live = peakEach[i] >= 0.5;
            FillRound(g, box, 2 * s, live ? LineColors[i] : Faint);
            Text(g, NameOf(i), _fFoot, live ? Dim : Faint, lx0 + 14 * s, 334 * s, 52 * s, 16 * s);
            lx0 += 62 * s;
        }

        if (pts.Count >= 2)
        {
            double peak = 0, sum = 0;
            int n = 0;
            foreach (var p0 in pts)
            {
                double w = Math.Max(0, p0.At(0)) + Math.Max(0, p0.At(1)) + Math.Max(0, p0.At(2)) + Math.Max(0, p0.At(3));
                if (w > peak) peak = w;
                sum += w;
                n++;
            }
            Text(g, "峰值 " + WattStyle.Format(peak) + " W", _fFoot, Dim, pad, FootY * s - 18 * s, 132 * s, 16 * s);
            Text(g, "平均 " + WattStyle.Format(n > 0 ? sum / n : 0) + " W", _fFoot, Dim, 150 * s, FootY * s - 18 * s, 138 * s, 16 * s);
        }
    }

    /// <summary>图例与线末标签里的口名：C3 与 A 合并时第三路写 C3+A，分开时就是 C3。</summary>
    private string NameOf(int i) => i switch
    {
        0 => "C1",
        1 => "C2",
        2 => _snap.C3AMerged ? "C3+A" : "C3",
        _ => "A",
    };

    /// <summary>曲线页副标题：有哪几路在输出就点名，一路都没有就退回原来那句说明。</summary>
    private string ChartSubtitle(double[] peakEach)
    {
        var live = new List<string>();
        for (int i = 0; i < 4; i++)
            if (peakEach[i] >= 0.5) live.Add(NameOf(i));
        return live.Count == 0 ? "每路一条线，点右边换时长" : "在输出：" + string.Join("、", live);
    }
    private void DrawModeCard(Graphics g, Rectangle r, int index)
    {
        float s = Scale;
        var (value, name, hint) = ModeList[index];
        bool active = _snap.SceneMode == value;
        bool hover = _hoverMode == index;
        bool canWrite = CanWrite;

        int alpha = active ? 28 : hover ? 16 : 9;
        using (var path = RoundRect(r, 10 * s))
        {
            using (var b = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255))) g.FillPath(b, path);
            var edge = active
                ? Color.FromArgb(canWrite ? 96 : 44, Ok)
                : Color.FromArgb(hover ? 44 : 16, 255, 255, 255);
            using (var pen = new Pen(edge, 1f)) g.DrawPath(pen, path);
        }

        if (active)
        {
            var bar = new Rectangle(r.X + S(1), r.Y + S(10), Math.Max(1, S(3)), r.Height - S(20));
            using var barPath = RoundRect(bar, 1.5f * s);
            using var barBrush = new SolidBrush(canWrite ? Ok : Color.FromArgb(110, Ok));
            g.FillPath(barBrush, barPath);
        }

        var nameColor = active ? Fg : canWrite ? Color.FromArgb(198, 205, 213) : Color.FromArgb(126, 133, 142);
        Text(g, name, _fName, nameColor, r.X + 14 * s, r.Y + 6 * s, r.Width - 84 * s, 20 * s);
        var hintColor = active ? Color.FromArgb(158, 166, 176) : Color.FromArgb(116, 124, 134);
        Text(g, hint, _fFoot, hintColor, r.X + 14 * s, r.Y + 26 * s, r.Width - 84 * s, 16 * s);

        if (active)
        {
            string tag = "当前";
            int tw = (int)(MeasureText(g, tag, _fFoot) + 16 * s);
            var tr = new Rectangle(r.Right - tw - S(12), r.Y + (r.Height - S(20)) / 2, tw, S(20));
            using (var tp = RoundRect(tr, 10 * s))
            using (var tb = new SolidBrush(Color.FromArgb(canWrite ? 60 : 34, Ok)))
                g.FillPath(tb, tp);
            Text(g, tag, _fFoot, canWrite ? Ok : Color.FromArgb(130, Ok), tr.X, tr.Y, tr.Width, tr.Height, TextAnchor.Center);
        }
    }

    private void DrawControlRow(Graphics g, PortReading p, float top, int index)
    {
        float s = Scale;
        float pad = 16 * s;
        bool on = p.Enabled;

        var barColor = !p.Enabled ? Color.FromArgb(70, 76, 86)
                     : p.Working ? WattStyle.Port(p.Watts)
                     : BarIdle;
        var bar = new Rectangle(S(4), (int)(top + 4 * s), Math.Max(1, S(3)), S(14));
        FillRound(g, bar, 1.5f * s, barColor);

        bool mergedOwner = _snap.IsMergedOwner(index);
        // 鼠标压到接口名上就变绿，提示这里能点（点开是这口的定时菜单）
        var nameColor = _hoverPortName == index ? Ok : on ? Fg : Color.FromArgb(80, 85, 94);
        Text(g, mergedOwner ? Snapshot.MergedName : p.Name, _fName, nameColor, pad, top, 40 * s, 22 * s);

        string vals;
        Color valColor;
        // 灰阶跟 0.3.3 完全一致：(95,100,109) 用于「已断电 / — / 空载」，别用 Dim(154,160,166)
        if (!p.Enabled) { vals = "已断电"; valColor = Color.FromArgb(95, 100, 109); }
        else if (_snap.IsMergedFollower(index)) { vals = "并入 " + Snapshot.MergedName; valColor = Color.FromArgb(95, 100, 109); }
        else if (!p.HasData) { vals = "—"; valColor = Color.FromArgb(95, 100, 109); }
        else if (p.Idle) { vals = "空载"; valColor = Color.FromArgb(95, 100, 109); }
        else
        {
            vals = p.Volts.ToString("F1") + "V · " + p.Amps.ToString("F2") + "A · " + p.Watts.ToString("F1") + "W";
            valColor = Fg;
        }
        Text(g, vals, _fVal, valColor, 54 * s, top, 196 * s, 22 * s);

        DrawSwitch(g, SwitchRect(index), p.Enabled, _hoverSwitch == index);
    }

    private void DrawSwitch(Graphics g, Rectangle r, bool on, bool hover)
    {
        float s = Scale;
        if (r.Width < 8 || r.Height < 6) return;

        bool canWrite = CanWrite;
        Color track = on
            ? (canWrite ? Ok : Color.FromArgb(56, 96, 82))
            : (canWrite ? Color.FromArgb(74, 80, 92) : Color.FromArgb(58, 63, 72));

        float radius = Math.Min(r.Width, r.Height) / 2f;
        using (var path = RoundRect(r, radius))
        {
            using (var b = new SolidBrush(track)) g.FillPath(b, path);
            using (var pen = new Pen(Color.FromArgb(hover ? 170 : 52, 255, 255, 255), 1f))
                g.DrawPath(pen, path);
        }

        int d = r.Height - S(6);
        if (d < 6) d = r.Height - 2;
        if (d < 4) return;
        int ky = r.Y + (r.Height - d) / 2;
        int kx = on ? r.Right - d - S(3) : r.X + S(3);
        using (var knob = new SolidBrush(canWrite ? Color.FromArgb(242, 246, 248) : Color.FromArgb(146, 154, 162)))
            g.FillEllipse(knob, kx, ky, d, d);

        string label = on ? "开" : "关";
        var labelColor = on ? Color.FromArgb(16, 38, 30) : Color.FromArgb(214, 221, 229);
        int lx = on ? r.X + S(7) : r.X + d + S(5);
        int lw = r.Width - d - S(9);
        if (lw > 4) Text(g, label, _fTab, labelColor, lx, r.Y, lw, r.Height);
    }

    /// <summary>
    /// 顶部状态：一个圆点 + 「已连接」几个字，**不铺任何底色、不描边**。
    /// 0.4.3 一度把底色连同文字一起去掉，用户说文字是要的，只是那块 30% 透明绿底比读数还抢眼。
    /// 文字串仍取 _snap.Status（已连接 / 连接中… / 未连接）。
    /// </summary>
    private void DrawStatusLabel(Graphics g, string text, Color dotColor, float right)
    {
        float s = Scale;
        float dot = 8 * s;
        float gap = 6 * s;
        float tw = MeasureText(g, text, _fStatus);
        float h = 22 * s;               // 跟原来胶囊同高同中线（y=11..33）
        float x = right - (dot + gap + tw);
        float y = 11 * s;
        using (var b = new SolidBrush(dotColor))
            g.FillEllipse(b, x, y + (h - dot) / 2f, dot, dot);
        Text(g, text, _fStatus, Fg, x + dot + gap, y, tw + 2 * s, h);
    }

    private void DrawTab(Graphics g, Rectangle r, string text, bool active, bool hover)
    {
        int alpha = active ? 34 : hover ? 18 : 10;
        using (var path = RoundRect(r, r.Height / 2f))
        {
            using (var b = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255))) g.FillPath(b, path);
            if (active)
                using (var pen = new Pen(Color.FromArgb(70, Ok))) g.DrawPath(pen, path);
        }
        Text(g, text, _fTab, active ? Fg : Faint, r.X, r.Y, r.Width, r.Height, TextAnchor.Center);
    }

    private void DrawPort(Graphics g, PortReading p, float top, int index)
    {
        float s = Scale;
        float pad = 16 * s;
        bool on = _snap.Connected && p.Enabled;
        bool working = on && p.Working;

        var barColor = working ? WattStyle.Port(p.Watts) : BarIdle;
        var bar = new Rectangle(S(4), (int)(top + 4 * s), Math.Max(1, S(3)), S(14));
        FillRound(g, bar, 1.5f * s, barColor);

        // 合并显示（issue #1）：C3+A 共用一路功率计，正主那行写「C3+A」，另一行说明并到哪去了
        bool mergedOwner = _snap.IsMergedOwner(index);

        var nameColor = working ? Fg : p.Enabled ? Faint : Color.FromArgb(80, 85, 94);
        Text(g, mergedOwner ? Snapshot.MergedName : p.Name, _fName, nameColor, pad, top, 40 * s, 22 * s);

        if (working)
        {
            Text(g, p.Volts.ToString("F1"), _fVal, Fg, 56 * s, top, 62 * s, 22 * s, TextAnchor.Right);
            Text(g, "V", _fFoot, Faint, 56 * s + 62 * s + 1 * s, top, 12 * s, 22 * s);
            Text(g, p.Amps.ToString("F2"), _fVal, Fg, 132 * s, top, 62 * s, 22 * s, TextAnchor.Right);
            Text(g, "A", _fFoot, Faint, 132 * s + 62 * s + 1 * s, top, 12 * s, 22 * s);
            Text(g, p.Watts.ToString("F1"), _fValBold, WattStyle.Port(p.Watts), 200 * s, top, 92 * s, 22 * s, TextAnchor.Right);
            Text(g, "W", _fFoot, Faint, Width - pad - 8 * s, top, 12 * s, 22 * s);
        }
        else if (_snap.IsMergedFollower(index))
        {
            // 这一路的功率被并进了上面那行，所以不说「空闲」，直接说明它去哪了
            Text(g, "并入 " + Snapshot.MergedName, _fVal, Color.FromArgb(120, 127, 137),
                56 * s, top, Width - pad - 56 * s, 22 * s, TextAnchor.Right);
        }
        else
        {
            string hint = !p.Enabled ? "已关闭" : p.HasData ? "空闲" : "—";
            Text(g, hint, _fVal, Color.FromArgb(95, 100, 109), 56 * s, top, Width - pad - 56 * s, 22 * s, TextAnchor.Right);
        }
    }

    private (string Text, Color Color) FootStatus()
    {
        if (_footOverride.Length > 0 && DateTime.UtcNow < _footOverrideUntil)
            return (_footOverride, Fg);
        if (_status.Length > 0)
        {
            Color c = _statusKind switch
            {
                StatusKind.Ok => Ok,
                StatusKind.Bad => Bad,
                StatusKind.Busy => Dim,
                _ => Faint,
            };
            return (_status, c);
        }
        if (_snap.Error is { Length: > 0 } err) return (err, Bad);
        if (_snap.At == DateTime.MinValue) return ("等待数据…", Faint);
        return ("固件 " + (_snap.Firmware.Length > 0 ? _snap.Firmware : "?") + " · 更新 " + _snap.At.ToString("HH:mm:ss"), Faint);
    }

    // ==================== 命中区域 ====================

    private Rectangle TabReadRect => new(S(16), S(TabY), S(TabW), S(TabH));

    private Rectangle TabControlRect
    {
        get
        {
            var r = TabReadRect;
            return new Rectangle(r.Right + S(TabGap), r.Y, r.Width, r.Height);
        }
    }

    private Rectangle TabModeRect
    {
        get
        {
            var r = TabControlRect;
            return new Rectangle(r.Right + S(TabGap), r.Y, r.Width, r.Height);
        }
    }

    private Rectangle TabChartRect
    {
        get
        {
            var r = TabModeRect;
            return new Rectangle(r.Right + S(TabGap), r.Y, r.Width, r.Height);
        }
    }

    /// <summary>曲线页右上角那枚「最近 N 分钟」胶囊，点一下换一档。</summary>
    private Rectangle ChartSpanRect => new(Width - S(16) - S(92), S(94), S(92), S(20));

    private Rectangle ModeCardRect(int i) => new(S(14), S(128 + i * 58), Width - S(28), S(50));

    private int ModeHit(int x, int y)
    {
        if (_tab != Tab.Mode) return -1;
        var p = new Point(x, y);
        for (int i = 0; i < ModeList.Length; i++)
            if (ModeCardRect(i).Contains(p)) return i;
        return -1;
    }

    /// <summary>控制页每行左边那个接口名的点击区：点它给这口设定时（0.6.1）。</summary>
    private Rectangle PortNameRect(int i) => new(S(16), S(RowTop + i * RowStep - 3), S(40), S(28));

    private int PortNameHit(int x, int y)
    {
        if (_tab != Tab.Control) return -1;
        var p = new Point(x, y);
        for (int i = 0; i < 4; i++)
            if (PortNameRect(i).Contains(p)) return i;
        return -1;
    }

    private Rectangle SwitchRect(int i) => new(Width - S(16) - S(48), S(RowTop + i * RowStep - 3), S(48), S(28));

    private int SwitchHit(int x, int y)
    {
        if (_tab != Tab.Control) return -1;
        var p = new Point(x, y);
        for (int i = 0; i < 4; i++)
            if (SwitchRect(i).Contains(p)) return i;
        return -1;
    }

    /// <summary>跟右边那个状态点同一行：点在 y=11..33，图钉 20×20 落在 10..30，看着是一条线。</summary>
    // 20×20、距右 16、距顶 10，与旧版 PanelForm.cs:635-636 完全一致
    private Rectangle PinButtonRect => new(Width - S(16) - S(20), S(10), S(20), S(20));

    /// <summary>贴边且正处于展开（含悬停预览、点开暂留）时，图钉左边多一枚朝向屏幕边的箭头。</summary>
    private bool ShowCollapseButton => _dock != DockEdge.None && !BallChrome;

    private Rectangle CollapseButtonRect => new(PinButtonRect.Left - S(6) - S(20), S(10), S(20), S(20));

    private string CollapseGlyph => _dock switch
    {
        DockEdge.Right => "\uE76C",
        DockEdge.Top => "\uE70D",
        DockEdge.Bottom => "\uE70E",
        _ => "\uE76B",
    };

    /// <summary>静息态是浮球，而且现在没有被悬停或点开撑开。</summary>
    private bool BallChrome => _dock != DockEdge.None && _collapsed && !_peek && !_hold;

    /// <summary>浮球和悬停预览压在别的窗口上面；展开后的整块面板仍听「始终在最前」。</summary>
    private bool WantsTopMost => AlwaysOnTop || BallChrome || _peek;

    // ==================== 交互 ====================

    protected override bool WantsHandCursor(int x, int y)
        => BallChrome
        || (!BallChrome && PinButtonRect.Contains(x, y))
        || (ShowCollapseButton && CollapseButtonRect.Contains(x, y))
        || TabReadRect.Contains(x, y) || TabControlRect.Contains(x, y)
        || TabModeRect.Contains(x, y) || TabChartRect.Contains(x, y)
        || SwitchHit(x, y) >= 0 || ModeHit(x, y) >= 0 || PortNameHit(x, y) >= 0
        || (_tab == Tab.Chart && ChartSpanRect.Contains(x, y));

    protected override void OnLeftDown(int x, int y)
    {
        if (BallChrome)
        {
            // 浮球只有 56dip，面板上的页签 / 图钉矩形会落进这颗圆里。这里整颗都是拖动或点开。
            BeginDrag();
            return;
        }
        if (_peek)
        {
            // 悬停撑开之后点了一下：改成「点开暂留」，鼠标离开不再立刻缩回，失焦才回浮球。
            _peek = false;
            _hold = _collapsed;
            Native.KillTimer(Hwnd, (UIntPtr)3);
        }
        if (ShowCollapseButton && CollapseButtonRect.Contains(x, y)) { CollapseToEdge(); return; }
        if (PinButtonRect.Contains(x, y)) { TogglePin(); return; }
        if (TabReadRect.Contains(x, y)) { SetTab(Tab.Read); return; }
        if (TabControlRect.Contains(x, y)) { SetTab(Tab.Control); return; }
        if (TabModeRect.Contains(x, y)) { SetTab(Tab.Mode); return; }
        if (TabChartRect.Contains(x, y)) { SetTab(Tab.Chart); return; }
        if (_tab == Tab.Chart && ChartSpanRect.Contains(x, y)) { CycleChartSpan(); return; }

        int mode = ModeHit(x, y);
        if (mode >= 0) { _ = SetModeAsync(ModeList[mode].Value); return; }

        int pn = PortNameHit(x, y);
        if (pn >= 0) { PortTimerRequested?.Invoke(pn); return; }

        int sw = SwitchHit(x, y);
        if (sw >= 0) { _ = TogglePortAsync(sw); return; }

        BeginDrag();
    }

    private void BeginDrag()
    {
        _dragging = true;
        _dragMoved = false;
        Native.GetCursorPos(out var pt);
        _downX = pt.X;
        _downY = pt.Y;
        Native.GetWindowRect(Hwnd, out var wr);
        _dragGrab = new Native.POINT(pt.X - wr.Left, pt.Y - wr.Top);
        _grabAlong = _dock is DockEdge.Left or DockEdge.Right ? pt.Y - wr.Top : pt.X - wr.Left;
    }

    protected override void OnLeftUp(int x, int y) => EndPointer();

    protected override void OnCaptureLost() => EndPointer();

    protected override void OnMouseMove(int x, int y, bool entering)
    {
        if (BallChrome && !_dragging && !_hoverArmed)
        {
            _hoverArmed = true;
            Native.SetTimer(Hwnd, (UIntPtr)2, 220, IntPtr.Zero);
        }
        if (_peek)
            Native.KillTimer(Hwnd, (UIntPtr)3);

        bool ballHover = BallChrome;
        bool collapseHover = ShowCollapseButton && CollapseButtonRect.Contains(x, y);
        bool pinHover = !BallChrome && PinButtonRect.Contains(x, y);
        bool changed = pinHover != _pinHover;
        _pinHover = pinHover;

        int tabHover = TabReadRect.Contains(x, y) ? 0
                     : TabControlRect.Contains(x, y) ? 1
                     : TabModeRect.Contains(x, y) ? 2
                     : TabChartRect.Contains(x, y) ? 3 : -1;
        bool spanHover = _tab == Tab.Chart && ChartSpanRect.Contains(x, y);
        if (spanHover != _hoverSpan) changed = true;
        _hoverSpan = spanHover;
        int swHover = SwitchHit(x, y);
        int modeHover = ModeHit(x, y);
        int pnHover = PortNameHit(x, y);
        if (tabHover != _hoverTab || swHover != _hoverSwitch || modeHover != _hoverMode
            || pnHover != _hoverPortName) changed = true;
        _hoverTab = tabHover;
        _hoverSwitch = swHover;
        _hoverMode = modeHover;
        _hoverPortName = pnHover;
        if (collapseHover != _collapseHover || ballHover != _ballHover) changed = true;
        _collapseHover = collapseHover;
        _ballHover = ballHover;
        if (changed) Invalidate();

        if (_dragging)
        {
            Native.GetCursorPos(out var pt);
            if (Math.Abs(pt.X - _downX) + Math.Abs(pt.Y - _downY) >= S(6))
                _dragMoved = true;
            if (!_dragMoved) return;

            if (BallChrome)
            {
                // 浮球拖动：整球随光标自由移动（不吸附、不改 _along）。松手时在 FinishDrag 里判定
                // 「离边 ≤ 48dip 吸回去成球 / > 48dip 脱边变回整块面板」。
                int bx = pt.X - _dragGrab.X, by = pt.Y - _dragGrab.Y;
                ClampKeepVisible(ref bx, ref by, Width, Height, Width, Height);
                Native.SetWindowPos(Hwnd, IntPtr.Zero, bx, by, 0, 0,
                    Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                return;
            }

            int nx = pt.X - _dragGrab.X, ny = pt.Y - _dragGrab.Y;
            // 别让面板被拖到屏幕外面去：至少留 60dip 露在屏幕里，否则位置一存盘下次就找不回来了
            ClampKeepVisible(ref nx, ref ny, S(DesignW), S(DesignH), S(60), S(60));
            if (_dock != DockEdge.None)
            {
                _along = _dock is DockEdge.Left or DockEdge.Right ? ny : nx;
                _seedX = nx + S(DesignW) / 2;
                _seedY = ny + S(DesignH) / 2;
            }
            Native.SetWindowPos(Hwnd, IntPtr.Zero, nx, ny, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
    }

    protected override void OnMouseLeave()
    {
        _hoverArmed = false;
        Native.KillTimer(Hwnd, (UIntPtr)2);
        if (_peek)
            Native.SetTimer(Hwnd, (UIntPtr)3, 280, IntPtr.Zero);
        if (_hoverTab == -1 && _hoverSwitch == -1 && _hoverMode == -1 && _hoverPortName == -1
            && !_pinHover && !_hoverSpan && !_collapseHover && !_ballHover) return;
        _hoverTab = -1;
        _hoverSwitch = -1;
        _hoverMode = -1;
        _hoverPortName = -1;
        _hoverSpan = false;
        _pinHover = false;
        _collapseHover = false;
        _ballHover = false;
        Invalidate();
    }

    protected override void OnKeyDown(int vk)
    {
        if (vk == 0x1B) { HideNow("esc"); return; }  // ESC
        if (vk == 0x09)                              // TAB：循环切页
        {
            SetTab(_tab switch
            {
                Tab.Read => Tab.Control,
                Tab.Control => Tab.Mode,
                Tab.Mode => Tab.Chart,
                _ => Tab.Read,
            });
            return;
        }
        // 1/2/3/4 直达四页，跟页签从左到右上顺序一致
        if (vk >= 0x31 && vk <= 0x34) SetTab((Tab)(vk - 0x31));
    }

    protected override void OnActivate(bool active)
    {
        if (active) return;
        if (SuppressAutoHide) return;
        if ((DateTime.UtcNow - _shownAt).TotalMilliseconds <= 350) return;
        if (_peek)
        {
            EndPeek();
            return;
        }
        HideNow("deactivate");
    }

    protected override void OnWake() => _ui.Drain();

    protected override void OnTimer(int id)
    {
        if (id == 2)
        {
            _hoverArmed = false;
            Native.KillTimer(Hwnd, (UIntPtr)2);
            if (BallChrome && !_dragging && ContainsCursor()) BeginPeek();
            return;
        }
        if (id == 3)
        {
            Native.KillTimer(Hwnd, (UIntPtr)3);
            if (_peek && !_dragging && !ContainsCursor()) EndPeek();
            return;
        }
        if (id != 1) return;
        GuardTick();
    }

    /// <summary>开发期自检用：塞一份假快照，好在没设备的时候检查读数页排版。</summary>
    internal void SetDemoSnapshot(Snapshot snap)
    {
        _snap = snap;
        _demoRender = true;
        Invalidate();
    }

    /// <summary>渲染诊断用：强制按指定缩放画（例如 2.5 倍，好跟旧版 800x900 截图逐像素比）。</summary>
    internal void ForceScale(float scale, float fontBase = 1.25f)
    {
        if (scale < 0.5f || scale > 4f) return;
        Scale = scale;
        _fontBase = fontBase > 0f ? fontBase : scale;
        ApplyScale();   // 字体是按 Scale 建的，改缩放必须重建，否则字号和排版对不上
    }

    /// <summary>把当前一帧画进 PNG（会话内自检用：不依赖截图工具，也不受 DPI 虚拟化影响）。</summary>
    public void SaveRender(string path)
    {
        bool ball = BallChrome;
        int w = ball ? Math.Max(1, S(EdgeDock.BallDip)) : Math.Max(1, S(DesignW));
        int h = ball ? Math.Max(1, S(EdgeDock.BallDip)) : Math.Max(1, S(DesignH));
        int clipR = ball ? Math.Max(1, Math.Min(w, h) / 2) : RadiusPx;
        // Paint 是照 Width/Height 画的（窗口客户区），渲染时得让它们跟位图一致，
        // 否则 ForceScale 之后背景只铺满原来的客户区，右下一大片空白。
        int ow = Width, oh = Height;
        Width = w;
        Height = h;
        try
        {
            // 必须走跟真机完全同一条渲染路径（屏幕兼容 DDB）：换成 Bitmap+FromImage
            // 导出的图会比真机还虚，拿它跟旧版截图比对会得出错误结论。
            using var surf = Surface.Create(w, h);
            if (surf is null) return;
            surf.G.Clear(BgBottom);
            Paint(surf.G);
            using var bmp = surf.ToBitmap();
            // 导出的诊断图也把四角抠成透明：文档和视频素材直接用这些 PNG，四角留一块深色方块很扎眼。
            using var shot = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g2 = Graphics.FromImage(shot))
            {
                g2.Clear(Color.Transparent);
                using var clip = RoundRect(new RectangleF(0, 0, w, h), clipR);
                g2.SetClip(clip);
                g2.DrawImage(bmp, 0, 0, w, h);
            }
            shot.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        finally
        {
            Width = ow;
            Height = oh;
        }
    }

    private void GuardTick()
    {
        if (ShowingBall) { _awayTicks = 0; return; }
        if (_peek)
        {
            if (!_dragging && !ContainsCursor()) EndPeek();
            _awayTicks = 0;
            return;
        }
        if (!Visible || Pinned || SuppressAutoHide) { _awayTicks = 0; return; }

        var alive = DateTime.UtcNow - _shownAt;
        if (AutoHideAfterMs > 0 && alive.TotalMilliseconds > AutoHideAfterMs) { HideNow("ttl"); return; }
        if (alive.TotalMilliseconds < 400) { _awayTicks = 0; return; }
        if (IsOwnWindow(Native.GetForegroundWindow())) { _awayTicks = 0; return; }
        if (++_awayTicks < 2) return;
        _awayTicks = 0;
        HideNow("guard");
    }

    private static bool IsOwnWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == (uint)Environment.ProcessId;
    }

    public void TogglePin()
    {
        Pinned = !Pinned;
        SuppressAutoHide = Pinned;
        if (Pinned)
        {
            _shownAt = DateTime.UtcNow;
            // 固定的是整块面板。原先收成浮球的，下次启动也按展开的面板恢复。
            if (_collapsed || _peek)
            {
                _collapsed = false;
                _peek = false;
                _hold = false;
                if (_dock != DockEdge.None && IsValid) ApplyDockLayout(show: true, activate: false);
                NotifyDock();
            }
        }
        FootOverride(Pinned ? "已固定" : "已取消固定");
        PinChanged?.Invoke();
        Invalidate();
    }

    public void RestorePinned(bool value)
    {
        Pinned = value;
        SuppressAutoHide = value;
    }

    /// <summary>
    /// 置顶开关。置顶是窗口的一个持久样式，跟显示/隐藏无关，所以这里直接落一次即可；
    /// 每次 ShowAt 里会再落一次，防止某些显示路径把 Z 序拉回去。
    /// </summary>
    /// <param name="toast">true = 在页脚提示一句（用户主动切换时）；启动时按配置恢复就不吵。</param>
    public void SetAlwaysOnTop(bool value, bool toast = false)
    {
        bool changed = AlwaysOnTop != value;
        AlwaysOnTop = value;
        ApplyTopMost();
        if (changed)
        {
            LogSink.Write("[panel] alwaysOnTop=" + value);
            if (toast) FootOverride(value ? "已置顶" : "已取消置顶");
        }
        Invalidate();
    }

    public void ToggleAlwaysOnTop() => SetAlwaysOnTop(!AlwaysOnTop, toast: true);

    /// <summary>只改 Z 序：不移动、不改大小、不抢焦点。</summary>
    private void ApplyTopMost()
    {
        if (!IsValid) return;
        Native.SetWindowPos(Hwnd,
            new IntPtr(WantsTopMost ? Native.HWND_TOPMOST : Native.HWND_NOTOPMOST),
            0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    private void FootOverride(string text, double seconds = 3.0)
    {
        _footOverride = text;
        _footOverrideUntil = DateTime.UtcNow.AddSeconds(seconds);
    }

    public void SetTab(Tab tab)
    {
        _tab = tab;
        _hoverTab = -1;
        _hoverSwitch = -1;
        _hoverMode = -1;
        _status = "";
        _statusKind = StatusKind.None;
        _snap = _client.Last?.Clone() ?? _snap;
        if (tab == Tab.Mode) _ = RefreshModeAsync();
        Invalidate();
    }

    private void SetStatus(string text, StatusKind kind)
    {
        _status = text;
        _statusKind = kind;
        Invalidate();
    }

    private async Task RefreshModeAsync()
    {
        if (!_client.IsReady) return;
        try
        {
            var res = await _client.RefreshSceneModeAsync();
            if (!res.Ok) _ui.Post(_ => SetStatus("读当前模式失败：" + res.Error, StatusKind.Bad), null);
        }
        catch { }
    }

    private async Task SetModeAsync(int mode)
    {
        if (_busy) return;
        if (!_client.IsReady || !_snap.Connected)
        {
            SetStatus("还没连上充电器，先等下", StatusKind.Bad);
            return;
        }
        _busy = true;
        SetStatus("正在切换…", StatusKind.Busy);
        try
        {
            var res = await _client.SetSceneModeAsync(mode);
            string name = "未知";
            foreach (var m in ModeList) if (m.Value == mode) name = m.Name;
            _ui.Post(_ =>
            {
                _busy = false;
                _snap.SceneMode = mode;
                if (res.Ok) SetStatus("已切到「" + name + "」", StatusKind.Ok);
                else SetStatus("切换失败：" + res.Error, StatusKind.Bad);
            }, null);
        }
        catch (Exception ex)
        {
            _ui.Post(_ => { _busy = false; SetStatus("切换失败：" + ex.Message, StatusKind.Bad); }, null);
        }
    }

    private async Task TogglePortAsync(int index)
    {
        if (_busy) return;
        if (!_client.IsReady || !_snap.Connected)
        {
            SetStatus("还没连上充电器，先等下", StatusKind.Bad);
            return;
        }
        var port = _snap.Ports[index];
        bool target = !port.Enabled;
        _busy = true;
        SetStatus("正在" + (target ? "打开 " : "关闭 ") + port.Name + "…", StatusKind.Busy);
        try
        {
            var res = await _client.SetPortEnabledAsync(index, target);
            _ui.Post(_ =>
            {
                _busy = false;
                if (res.Ok)
                {
                    port.Enabled = target;
                    SetStatus(port.Name + (target ? " 已通电" : " 已断电"), StatusKind.Ok);
                }
                else SetStatus(port.Name + " 操作失败：" + res.Error, StatusKind.Bad);
            }, null);
        }
        catch (Exception ex)
        {
            _ui.Post(_ => { _busy = false; SetStatus(port.Name + " 操作失败：" + ex.Message, StatusKind.Bad); }, null);
        }
    }

    // ==================== 显示 / 隐藏 ====================

    public void ShowNear(Native.POINT anchor)
    {
        int w = S(DesignW), h = S(DesignH);
        IntPtr mon = Native.MonitorFromPoint(anchor, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfoW(mon, ref mi)) return;
        var wa = mi.rcWork;
        // 整窗夹进工作区（上下左右各留 8dip），底部永不被任务栏 / 屏幕边截断
        int margin = Math.Max(1, S(8));
        int loX = wa.Left + margin, hiX = Math.Max(loX, wa.Right - w - margin);
        int loY = wa.Top + margin, hiY = Math.Max(loY, wa.Bottom - h - margin);
        int x = Math.Clamp(anchor.X - w / 2, loX, hiX);
        int y = Math.Clamp(anchor.Y - h - margin, loY, hiY);
        ShowAt(x, y);
    }

    public void ShowAt(int x, int y)
    {
        Native.SetWindowPos(Hwnd, IntPtr.Zero, x, y, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        _shownAt = DateTime.UtcNow;
        _awayTicks = 0;
        Native.ShowWindow(Hwnd, Native.SW_SHOW);
        ApplyTopMost();   // 显示之后再压一次：浮球要压在上面，普通面板按「始终在最前」
        if (!Pinned)
        {
            Native.SetForegroundWindow(Hwnd);
            Native.SetActiveWindow(Hwnd);
            Native.SetFocus(Hwnd);
        }
        Invalidate();
    }

    /// <summary>
    /// 按记住的位置显示。位置已经不在任何屏幕上（换过分辨率、缩放过、或者被拖出了界）就挪回离它最近的屏幕，
    /// 否则窗口照样「存在且可见」，但用户什么都看不见 —— 0.5.1 就是这么把面板弄丢的。
    /// </summary>
    public void ShowAtClamped(int x, int y)
    {
        int w = S(DesignW), h = S(DesignH);
        int nx = x, ny = y;
        ClampKeepVisible(ref nx, ref ny, w, h, w, h);
        if (nx != x || ny != y)
            LogSink.Write("[panel] 记住的位置在屏幕外 " + x + "," + y + " → 挪到 " + nx + "," + ny);
        ShowAt(nx, ny);
    }

    /// <summary>
    /// 把窗口左上角收进离它最近的那块屏幕。keepW/keepH 是必须露在屏幕里的宽高：
    /// 给整块宽高 = 完全收进来；给小一点 = 允许一半探出去（拖动时用）。
    /// </summary>
    private static void ClampKeepVisible(ref int x, ref int y, int w, int h, int keepW, int keepH)
    {
        var pt = new Native.POINT { X = x, Y = y };
        IntPtr mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfoW(mon, ref mi)) return;
        var wa = mi.rcWork;
        int loX = wa.Left - w + keepW, hiX = wa.Right - keepW;
        int loY = wa.Top - h + keepH, hiY = wa.Bottom - keepH;
        if (loX <= hiX) { if (x < loX) x = loX; if (x > hiX) x = hiX; }
        if (loY <= hiY) { if (y < loY) y = loY; if (y > hiY) y = hiY; }
    }

    public void ShowAtCurrent()
    {
        Native.GetWindowRect(Hwnd, out var r);
        _shownAt = DateTime.UtcNow;
        _awayTicks = 0;
        Native.ShowWindow(Hwnd, Native.SW_SHOW);
        ApplyTopMost();
        if (!Pinned)
        {
            Native.SetForegroundWindow(Hwnd);
            Native.SetActiveWindow(Hwnd);
        }
        Invalidate();
    }

    public void HideNow(string why, bool force = false)
    {
        // 「固定」的判断必须排在最前面（PR #12 审查 H4）：以前收起分支在前面，
        // 固定面板一旦被要求收起，就会被缩成一颗浮球 —— 固定与浮球是互斥的两个意思。
        if (Pinned && !force) return;
        if (!force && _dock != DockEdge.None)
        {
            // 贴着边的面板「收起来」= 缩回浮球，不是彻底隐藏。
            // 以前这里还要求 _collapsed（已经是球），于是「贴边 + 静息展开」落到下面的 SW_HIDE，
            // 系统进入「没有球、也没有面板」的状态，用户只剩菜单里的「重置位置」能救（审查 H3）。
            if (!ShowingBall) TuckToBall(why, stamp: true);
            return;
        }
        if (!Visible) return;
        LastAutoHiddenAt = DateTime.UtcNow;
        Native.ShowWindow(Hwnd, Native.SW_HIDE);
        LogSink.Write("[panel] hide (" + why + ")");
        CloseRequested?.Invoke();
    }

    /// <summary>锁屏 / 切换用户 / 远程断开：没人看着的时候浮层没必要留着。</summary>
    public void OnSessionLocked()
    {
        if (_dock != DockEdge.None && (_collapsed || _peek))
        {
            _resumeAfterLock = true;
            _peek = false;
            _hold = false;
            if (Visible)
            {
                Native.ShowWindow(Hwnd, Native.SW_HIDE);
                LogSink.Write("[panel] hide (session-lock)");
            }
            return;
        }
        _resumeAfterLock = false;
        if (!Pinned) HideNow("session-lock");
    }

    /// <summary>解锁后把锁屏前收起来的浮球放回去。展开着的面板跟以前一样不自动再弹。</summary>
    public void OnSessionUnlocked()
    {
        if (!_resumeAfterLock) return;
        _resumeAfterLock = false;
        if (_dock != DockEdge.None && _collapsed) ShowBall();
    }

    // ==================== 贴边 / 浮球 ====================

    /// <summary>启动时按配置恢复，先不显示。坐标是上次记下的展开位置；自由轴上的 int.MinValue 会居中。</summary>
    public void RestoreEdge(DockEdge edge, bool collapsed, int x, int y)
    {
        _dock = edge;
        _collapsed = edge != DockEdge.None && collapsed;
        _seedX = x;
        _seedY = y;
        _along = edge is DockEdge.Left or DockEdge.Right ? y
            : edge is DockEdge.Top or DockEdge.Bottom ? x
            : int.MinValue;
    }

    /// <summary>
    /// 把浮球摆出来。不抢焦点，压在别的窗口上面。
    /// <paramref name="slot"/> 只在还没记过沿边位置时用：多台同时居中会叠在一起，按序号错开一颗球。
    /// </summary>
    public void ShowBall(int slot = 0)
    {
        if (_dock == DockEdge.None) return;
        _collapsed = true;
        _peek = false;
        _hold = false;
        _hoverArmed = false;
        Native.KillTimer(Hwnd, (UIntPtr)2);
        Native.KillTimer(Hwnd, (UIntPtr)3);
        AutoHideAfterMs = 0;
        if (_along == int.MinValue && slot > 0 && TryDockWork(out var work))
        {
            var centered = EdgeDock.Place(_dock, true, int.MinValue, S(DesignW), S(DesignH), S(EdgeDock.BallDip), work);
            int step = S(EdgeDock.BallDip) + S(8);
            int baseAlong = _dock is DockEdge.Left or DockEdge.Right ? centered.Y : centered.X;
            // 多台一起贴同一条边时按序号错开。以前是单向累加，单向叠到尽头会被 FitAlong 全夹到同一处，
            // 两颗球叠成一颗（PR #12 审查 L2）；现在奇数号往上/往左、偶数号往下/往右分头走。
            _along = baseAlong + (slot % 2 == 1 ? -1 : 1) * (((slot + 1) / 2) * step);
        }
        ApplyDockLayout(show: true, activate: false);
        LogSink.Write("[panel] ball " + EdgeDock.ToKey(_dock) + " along=" + _along);
    }

    /// <summary>
    /// 把贴边面板展开。静息态仍是浮球时，这是一次「点开」：失焦缩回浮球，不改配置。
    /// 静息态本来就是展开的，就跟普通面板一样，失焦收起。
    /// </summary>
    public void OpenDocked()
    {
        if (_dock == DockEdge.None) return;
        _peek = false;
        _hold = _collapsed;
        AutoHideAfterMs = 0;
        ApplyDockLayout(show: true, activate: true);
        LogSink.Write("[panel] open dock=" + EdgeDock.ToKey(_dock) + " hold=" + _hold);
    }

    /// <summary>菜单「贴边收成浮球」。还没贴边就先吸到离窗口最近的一边。</summary>
    public void CollapseToEdge()
    {
        if (_dock == DockEdge.None) DockToNearest();
        _collapsed = true;
        _peek = false;
        _hold = false;
        _hoverArmed = false;
        Native.KillTimer(Hwnd, (UIntPtr)2);
        Native.KillTimer(Hwnd, (UIntPtr)3);
        AutoHideAfterMs = 0;
        ApplyDockLayout(show: true, activate: false);
        NotifyDock();
    }

    /// <summary>菜单「展开贴边浮球」：静息态改回整块面板，失焦就按原来的规则收起。</summary>
    public void ExpandEdge()
    {
        if (_dock == DockEdge.None) DockToNearest();
        _collapsed = false;
        _peek = false;
        _hold = false;
        ApplyDockLayout(show: true, activate: true);
        NotifyDock();
    }

    /// <summary>忘掉贴边和浮球。可见的话先藏起来，下次按右下角或鼠标重新摆。</summary>
    public void ClearEdge()
    {
        _dock = DockEdge.None;
        _collapsed = false;
        _peek = false;
        _hold = false;
        _hoverArmed = false;
        _along = int.MinValue;
        if (!IsValid) return;
        Native.KillTimer(Hwnd, (UIntPtr)2);
        Native.KillTimer(Hwnd, (UIntPtr)3);
        Native.SetWindowPos(Hwnd,
            new IntPtr(AlwaysOnTop ? Native.HWND_TOPMOST : Native.HWND_NOTOPMOST),
            0, 0, S(DesignW), S(DesignH),
            Native.SWP_NOMOVE | Native.SWP_NOACTIVATE);
        SetRoundedRegion(RadiusPx);
        if (Visible) Native.ShowWindow(Hwnd, Native.SW_HIDE);
        Invalidate();
        // 菜单「重置位置」走这里，以前什么都不打，用户点完面板消失、日志里也没有痕迹（审查 M7）
        LogSink.Write("[panel] undock（取消贴边并隐藏）");
    }

    /// <summary>
    /// 菜单「关闭浮球」：清掉贴边并隐藏（尺寸 / 圆角已复位），随后通知 DockChanged —— TrayApp 据此把
    /// 配置里的 Dock="" / Collapsed=false 落盘。不是固定面板（固定面板本来就不会是浮球）。
    /// </summary>
    public void CloseEdgeBall()
    {
        if (_dock == DockEdge.None) return;
        ClearEdge();
        NotifyDock();
    }

    /// <summary>--render-dock 用：不靠真屏幕，只把绘制状态拨到贴边或浮球。</summary>
    internal void PrepareDockRender(DockEdge edge, bool collapsed)
    {
        _dock = edge;
        _collapsed = collapsed;
        _peek = false;
        _hold = false;
        _along = 80;
    }

    /// <summary>
    /// 该写进配置的左上角。贴边时自由轴存原始 along（浮球可以比面板更靠尽头），
    /// 另一轴存吸边之后的展开位置。没贴边就用窗口现在的位置。
    /// </summary>
    public bool TryPersistedOrigin(out int x, out int y)
    {
        x = 0;
        y = 0;
        if (_dock == DockEdge.None)
        {
            if (!Visible || !IsValid) return false;
            var r = ScreenRect();
            if (r.Width <= 0 || r.Height <= 0) return false;
            x = r.Left;
            y = r.Top;
            return true;
        }
        if (!TryDockWork(out var work)) return false;
        MaterializeAlong(work);
        var lay = EdgeDock.Place(_dock, false, _along, S(DesignW), S(DesignH), S(EdgeDock.BallDip), work);
        if (_dock is DockEdge.Left or DockEdge.Right)
        {
            x = lay.X;
            y = _along;
        }
        else
        {
            x = _along;
            y = lay.Y;
        }
        return true;
    }

    private void EndPointer()
    {
        if (!_dragging) return;
        bool moved = _dragMoved;
        _dragging = false;
        _dragMoved = false;
        if (!moved)
        {
            if (BallChrome)
            {
                _hoverArmed = false;
                Native.KillTimer(Hwnd, (UIntPtr)2);
                OpenDocked();
            }
            return;
        }
        FinishDrag();
    }

    private void FinishDrag()
    {
        if (!IsValid || !Native.GetWindowRect(Hwnd, out var wr) || wr.Width <= 0 || wr.Height <= 0) return;

        // 拖的是浮球：松手时看球心离最近工作区边多远。
        //   ≤ 48dip：还是贴边成球（吸到最近那条边，可沿边滑动）；
        //   >  48dip：脱边 —— 恢复整块面板，以球心为中心摆好、整窗夹进工作区、不固定（失焦按普通面板隐藏），
        //            并通知 DockChanged 持久化 Dock="" Collapsed=false（清除贴边）。
        if (BallChrome)
        {
            int bx = wr.Left + wr.Width / 2, by = wr.Top + wr.Height / 2;
            if (!TryWorkAt(bx, by, out var bwork)) { NotifyDock(); return; }
            int dL = Math.Abs(bx - bwork.Left), dR = Math.Abs(bwork.Right - bx);
            int dT = Math.Abs(by - bwork.Top), dB = Math.Abs(bwork.Bottom - by);
            int d = Math.Min(Math.Min(dL, dR), Math.Min(dT, dB));
            if (d <= S(48))
            {
                // 离边够近：仍走原有吸边（TrySnap 优先左右，其次上下；不够近就吸到最近边）
                if (EdgeDock.TrySnap(wr.Left, wr.Top, wr.Width, wr.Height, bwork,
                        S(EdgeDock.SnapDip), S(EdgeDock.TuckDip), out var bedge, out _))
                    _dock = bedge;
                else
                    _dock = EdgeDock.Nearest(wr.Left, wr.Top, wr.Width, wr.Height, bwork);
                _seedX = bx;
                _seedY = by;
                _along = _dock is DockEdge.Left or DockEdge.Right ? wr.Top : wr.Left;
                _collapsed = true;
                _peek = false;
                _hold = false;
                ApplyDockLayout(show: true, activate: false);
                LogSink.Write("[panel] drag-ball -> " + EdgeDock.ToKey(_dock) + " along=" + _along);
                NotifyDock();
                return;
            }

            // 脱边：恢复整块尺寸，以松手时球心为中心的整块位置，完整收进工作区
            int fullW = S(DesignW), fullH = S(DesignH);
            _dock = DockEdge.None;
            _collapsed = false;
            _peek = false;
            _hold = false;
            _hoverArmed = false;
            _along = int.MinValue;
            Native.KillTimer(Hwnd, (UIntPtr)2);
            Native.KillTimer(Hwnd, (UIntPtr)3);
            int fx = bx - fullW / 2, fy = by - fullH / 2;
            fx = Math.Clamp(fx, bwork.Left, Math.Max(bwork.Left, bwork.Right - fullW));
            fy = Math.Clamp(fy, bwork.Top, Math.Max(bwork.Top, bwork.Bottom - fullH));
            Width = fullW;
            Height = fullH;
            _seedX = fx + fullW / 2;
            _seedY = fy + fullH / 2;
            Native.SetWindowPos(Hwnd,
                new IntPtr(AlwaysOnTop ? Native.HWND_TOPMOST : Native.HWND_NOTOPMOST),
                fx, fy, fullW, fullH, Native.SWP_NOACTIVATE);
            SetRoundedRegion(RadiusPx);
            _shownAt = DateTime.UtcNow;
            _awayTicks = 0;
            Native.ShowWindow(Hwnd, Native.SW_SHOW);
            ApplyTopMost();
            // 脱边后按普通面板规则：不固定就正常激活（失焦才收），固定的话保持不抢焦点
            if (!Pinned)
            {
                Native.SetForegroundWindow(Hwnd);
                Native.SetActiveWindow(Hwnd);
                Native.SetFocus(Hwnd);
            }
            Invalidate();
            LogSink.Write("[panel] drag-ball -> none at " + fx + "," + fy);
            NotifyDock();
            return;
        }
        int cx = wr.Left + wr.Width / 2;
        int cy = wr.Top + wr.Height / 2;
        if (!TryWorkAt(cx, cy, out var work)) return;

        var prev = _dock;
        if (EdgeDock.TrySnap(wr.Left, wr.Top, wr.Width, wr.Height, work,
                S(EdgeDock.SnapDip), S(EdgeDock.TuckDip), out var edge, out bool tuck))
        {
            _seedX = cx;
            _seedY = cy;
            _along = edge is DockEdge.Left or DockEdge.Right ? wr.Top : wr.Left;
            _dock = edge;
            // 固定住的面板不收成浮球（PR #12 审查 H4）：固定 = 「失焦不收、我要它一直在」，
            // 变成一颗小球既违背这个意思，菜单里「固定面板」还打着勾，用户完全无从理解。
            // 固定的时候拖到边缘外只是「贴到边上、仍然是整块」。
            bool tuckNow = tuck && !Pinned;
            if (tuck) _collapsed = tuckNow;              // 拖到边缘外：能收就收成球，固定的话保持整块
            else if (prev == DockEdge.None) _collapsed = false;
            if (tuck)
            {
                _peek = false;
                _hold = false;
                ApplyDockLayout(show: true, activate: false);
                LogSink.Write("[panel] snap " + EdgeDock.ToKey(edge) + " tuck=" + tuck + " pinned=" + Pinned);
                NotifyDock();
                return;
            }
            _peek = false;
            ApplyDockLayout(show: true, activate: false);
            LogSink.Write("[panel] snap " + EdgeDock.ToKey(edge) + " tuck=false");
            NotifyDock();
            return;
        }

        if (prev != DockEdge.None)
        {
            _dock = DockEdge.None;
            _collapsed = false;
            _peek = false;
            _hold = false;
            Native.SetWindowPos(Hwnd,
                new IntPtr(AlwaysOnTop ? Native.HWND_TOPMOST : Native.HWND_NOTOPMOST),
                0, 0, S(DesignW), S(DesignH),
                Native.SWP_NOMOVE | Native.SWP_NOACTIVATE);
            SetRoundedRegion(RadiusPx);
            LogSink.Write("[panel] drag -> none（离开屏幕边缘）");
            NotifyDock();
            Invalidate();
        }
    }

    private void BeginPeek()
    {
        if (!BallChrome || _dragging) return;
        _peek = true;
        _hold = false;
        ApplyDockLayout(show: true, activate: false);
        LogSink.Write("[panel] peek " + EdgeDock.ToKey(_dock));
    }

    private void EndPeek()
    {
        if (!_peek) return;
        _peek = false;
        _hold = false;
        if (_collapsed && _dock != DockEdge.None)
            ApplyDockLayout(show: true, activate: false);
        LogSink.Write("[panel] unpeek dock=" + EdgeDock.ToKey(_dock));
    }

    private void TuckToBall(string why, bool stamp)
    {
        ShowBall();
        if (stamp) LastAutoHiddenAt = DateTime.UtcNow;
        LogSink.Write("[panel] tuck (" + why + ")");
    }

    private void DockToNearest()
    {
        int x = 200, y = 200, w = S(DesignW), h = S(DesignH);
        if (IsValid && Native.GetWindowRect(Hwnd, out var wr) && wr.Width > 40 && wr.Height > 40)
        {
            x = wr.Left;
            y = wr.Top;
            w = wr.Width;
            h = wr.Height;
        }
        int cx = x + w / 2, cy = y + h / 2;
        if (!TryWorkAt(cx, cy, out var work) && !TryWorkAt(40, 40, out work))
        {
            _dock = DockEdge.Right;
            _along = int.MinValue;
            _seedX = x;
            _seedY = y;
            return;
        }
        _dock = EdgeDock.Nearest(x, y, w, h, work);
        _along = _dock is DockEdge.Left or DockEdge.Right ? y : x;
        _seedX = cx;
        _seedY = cy;
    }

    private void NotifyDock()
    {
        LogSink.Write("[panel] dock=" + EdgeDock.ToKey(_dock) + " collapsed=" + _collapsed + " along=" + _along);
        DockChanged?.Invoke();
    }

    // 贴边布局失败的路径以前一声不响（PR #12 审查 M7）：真机上「球不见了 / 面板没贴边」时，
    // app.log 里只剩上一次成功的 dock=，看不出这次到底是跳过了还是窗口失效。
    // 同一个原因一秒一条，免得 --render 那种每秒重绘把日志刷爆。
    private string _lastSkipWhy = "";
    private DateTime _lastSkipAt;

    private void LogDockSkip(string why)
    {
        var now = DateTime.UtcNow;
        if (why == _lastSkipWhy && (now - _lastSkipAt).TotalMilliseconds < 1000) return;
        _lastSkipWhy = why;
        _lastSkipAt = now;
        LogSink.Write("[panel] dock-layout 跳过 why=" + why);
    }

    private void ApplyDockLayout(bool show, bool activate)
    {
        if (_dock == DockEdge.None) { LogDockSkip("none"); return; }
        if (!IsValid) { LogDockSkip("invalid"); return; }
        if (!TryDockWork(out var work)) { LogDockSkip("nowork seed=" + _seedX + "," + _seedY); return; }
        MaterializeAlong(work);
        bool ball = BallChrome;
        int fullW = S(DesignW), fullH = S(DesignH), ballPx = S(EdgeDock.BallDip);
        var lay = EdgeDock.Place(_dock, ball, _along, fullW, fullH, ballPx, work);
        _seedX = lay.X + lay.W / 2;
        _seedY = lay.Y + lay.H / 2;
        Width = lay.W;
        Height = lay.H;
        int z = WantsTopMost ? Native.HWND_TOPMOST : Native.HWND_NOTOPMOST;
        Native.SetWindowPos(Hwnd, new IntPtr(z), lay.X, lay.Y, lay.W, lay.H, Native.SWP_NOACTIVATE);
        // 尺寸要重读（PR #12 审查 M1）：跨 DPI 的 SetWindowPos 会同步派发 WM_DPICHANGED，
        // 内层 ApplyScale 已经按新缩放又排过一遍，Width/Height 也跟着改了。
        // 这里若还拿外层算出来的 lay 设 region，圆形 region 就会比窗口小一圈，球被切成方角。
        int rw = Width > 0 ? Width : lay.W;
        int rh = Height > 0 ? Height : lay.H;
        int rad = ball ? Math.Max(1, Math.Min(rw, rh) / 2) : RadiusPx;
        SetRoundedRegion(rad);
        if (show)
        {
            _shownAt = DateTime.UtcNow;
            _awayTicks = 0;
            bool focus = activate && !Pinned && !ball && !_peek;
            Native.ShowWindow(Hwnd, focus ? Native.SW_SHOW : Native.SW_SHOWNOACTIVATE);
            if (focus)
            {
                Native.SetForegroundWindow(Hwnd);
                Native.SetActiveWindow(Hwnd);
                Native.SetFocus(Hwnd);
            }
        }
        Invalidate();
    }

    private void MaterializeAlong(WorkArea work)
    {
        if (_along != int.MinValue || _dock == DockEdge.None) return;
        var ball = EdgeDock.Place(_dock, true, int.MinValue, S(DesignW), S(DesignH), S(EdgeDock.BallDip), work);
        _along = _dock is DockEdge.Left or DockEdge.Right ? ball.Y : ball.X;
    }

    private bool TryDockWork(out WorkArea work)
    {
        int x = _seedX == int.MinValue ? 40 : _seedX;
        int y = _seedY == int.MinValue ? 40 : _seedY;
        // 点正好落在两块屏幕的接缝上时，往这台屏幕内侧偏一点
        if (_dock == DockEdge.Left) x += 12;
        else if (_dock == DockEdge.Right) x -= 12;
        else if (_dock == DockEdge.Top) y += 12;
        else if (_dock == DockEdge.Bottom) y -= 12;
        if (TryWorkAt(x, y, out work)) return true;
        return TryWorkAt(40, 40, out work);
    }

    private bool TryWorkAt(int x, int y, out WorkArea work)
    {
        work = default;
        var pt = new Native.POINT(x, y);
        IntPtr mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (mon == IntPtr.Zero || !Native.GetMonitorInfoW(mon, ref mi)) return false;
        var r = mi.rcWork;
        work = new WorkArea(r.Left, r.Top, r.Right, r.Bottom);
        return !work.IsEmpty;
    }

    /// <summary>窗口在屏幕上的矩形（算面板位置、判断鼠标在不在里面都靠它）。</summary>
    public Native.RECT ScreenRect()
    {
        if (!IsValid) return default;
        Native.GetWindowRect(Hwnd, out var r);
        return r;
    }

    public bool ContainsCursor()
    {
        if (!Visible) return false;
        if (!Native.GetCursorPos(out var pt)) return false;
        var r = ScreenRect();
        return pt.X >= r.Left && pt.X < r.Right && pt.Y >= r.Top && pt.Y < r.Bottom;
    }

    public bool IsForeground => IsValid && Native.GetForegroundWindow() == Hwnd;

    /// <summary>--panel-zombie 诊断用：把自己的窗口销毁掉，模拟真机上出现过的「窗口没了、对象还在」。</summary>
    public bool KillForTest()
    {
        if (!IsValid) return false;
        Native.DestroyWindow(Hwnd);
        return true;
    }

    public override void Dispose()
    {
        // 面板窗口凭空消失过一次（进程还在、对象还在、hwnd 没了），只靠现有日志查不出是谁销毁的。
        // 这里把销毁点和调用栈打一行，下次再出现就能一眼看出是重建、退出，还是别的什么在动手。
        try
        {
            var frames = new System.Diagnostics.StackTrace(1, false).GetFrames();
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < frames.Length && i < 5; i++)
            {
                var m = frames[i].GetMethod();
                if (m is null) continue;
                if (sb.Length > 0) sb.Append(" <- ");
                sb.Append(m.DeclaringType?.Name).Append('.').Append(m.Name);
            }
            LogSink.Write("[panel] dispose hwnd=0x" + Hwnd.ToString("X")
                + " 线程=" + Environment.CurrentManagedThreadId + " 栈=" + sb);
        }
        catch { }
        _client.Updated -= OnClientUpdated;
        DisposeFonts();
        Native.KillTimer(Hwnd, (UIntPtr)1);
        Native.KillTimer(Hwnd, (UIntPtr)2);
        Native.KillTimer(Hwnd, (UIntPtr)3);
        base.Dispose();
    }
}