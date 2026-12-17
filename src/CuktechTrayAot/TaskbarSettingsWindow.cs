using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace CuktechTray;

/// <summary>
/// 设置窗（0.6.4）的后端回调包：窗口只认这一个对象，不直接碰 TrayApp / DeviceHub。
/// 读当前值走 Func，落盘一律走 TrayApp 现有的 setter（quiet 版，不写托盘状态行）——
/// 这样「字段 → RefreshTaskbarStyle → Save → widget.ReloadSettings → RefreshShell」那条链只在一处。
/// --settings-render 离线渲染时用 <see cref="ForRender"/> 造一份空回调的内存配置（不读不写 settings.json）。
/// </summary>
internal sealed class SettingsHost
{
    public Settings S = new();

    public Func<bool> WidgetOn = () => true;
    public Func<bool> Grid = () => true;
    public Func<bool> HasData = () => false;
    /// <summary>行间距请求值会不会被任务栏高度压小（选中的「行间距」chip 描边改警示黄用）。</summary>
    public Func<int, bool> RowGapClamped = _ => false;
    public Func<string> NewVersion = () => "";
    public Func<string> Version = () => "";
    public Func<int> PanelCount = () => 1;
    public Func<bool> InstalledHere = () => false;
    public Func<bool> AutoStartOn = () => false;
    public Func<int> ChartSpan = () => 60;
    public Func<(int Min, int Max)> PlaceLimits = () => (0, 1200);

    public Action<bool> SetWidgetOn = _ => { };
    public Action<TaskbarPlace> SetPlace = _ => { };
    public Action<double> SetCustomLeft = _ => { };
    public Action<int> SetWidth = _ => { };
    public Action<int> SetFontSize = _ => { };
    public Action<bool> SetBold = _ => { };
    public Action<bool> SetShowLabels = _ => { };
    public Action<bool> SetShowUnit = _ => { };
    public Action<int> SetDecimals = _ => { };
    public Action<string> SetColorMode = _ => { };
    public Action<string> SetTheme = _ => { };
    public Action<string> SetShowMode = _ => { };
    public Action<int> SetColGap = _ => { };
    public Action<int> SetRowGap = _ => { };
    public Action<int> SetTotalFontSize = _ => { };
    public Action<string> SetTotalColorMode = _ => { };
    public Action<string> SetFontName = _ => { };
    public Action ResetTaskbar = () => { };
    public Action RestoreTaskbar = () => { };
    public Func<bool, bool> SetAutoStart = _ => true;
    public Action<bool> SetCheckUpdates = _ => { };
    public Action<int> SetChartSpan = _ => { };
    public Action ResetPanelPos = () => { };
    public Action ResetAllPanelPos = () => { };
    public Action Reconnect = () => { };
    public Action Reconfigure = () => { };
    public Action OpenCapture = () => { };
    public Action CheckUpdates = () => { };
    public Action ShowAbout = () => { };
    public Action OpenLogFile = () => { };
    public Action OpenSettingsFile = () => { };
    public Action InstallOrUninstall = () => { };

    /// <summary>关窗之后才执行的动作（会弹 MessageBox / 向导 / 模态窗的那几项，见 TrayApp.OpenTaskbarSettings）。</summary>
    public Action? AfterClose;

    /// <summary>
    /// 离线渲染：内存配置 + 假状态，所有写回调都是空操作（绝不碰磁盘上的 settings.json）。
    /// <paramref name="showMode"/> = "grid"（分口 2×2）/ "total"（总功率）；<paramref name="enabled"/> = 任务栏数字开关。
    /// </summary>
    internal static SettingsHost ForRender(bool grid, bool enabled, bool hasData, string showMode = "grid")
    {
        var s = new Settings();
        s.TaskbarPlace = TaskbarWindow.PlaceKey(grid ? TaskbarPlace.Right : TaskbarPlace.Auto);
        s.TaskbarWidthDip = TaskbarWindow.BaseWidthDip;
        s.TaskbarTheme = "auto";
        s.TaskbarShowMode = TaskbarGrid.IsTotalMode(showMode) ? "total" : "grid";
        s.RefreshTaskbarStyle();
        return new SettingsHost
        {
            S = s,
            WidgetOn = () => enabled,
            Grid = () => grid,
            HasData = () => hasData,
            RowGapClamped = want => TaskbarGrid.RowGapClampedAt48(want, s.TaskbarFontSizeDip),
            Version = () => UpdateCheck.Current.ToString(),
            PanelCount = () => 2,
            InstalledHere = () => false,
            AutoStartOn = () => true,
            ChartSpan = () => 60,
        };
    }
}

/// <summary>
/// 「设置」窗口（0.6.4）：640×600 dip 自绘、科技感（电光青单强调色 + 点阵网格 + 预览卡）。
/// 承接从托盘右键主菜单搬出来的那些设置项（启动 / 曲线时长 / 重置 / 重连 / 更新 / 关于 / 日志 / 安装），
/// 以及原来的「任务栏数字」长菜单（位置 / 字体 / 字号 / 粗体 / 口名 / 单位 / 小数位 / 着色 / 主题 / 大小）。
/// <para>
/// 三个页签：任务栏（网格形态 10 行 / 单行形态 5 行，按焦点设备是不是 AP01 自动切）· 通用（8 行）· 关于（6 行）。
/// 所有改动**即时生效**：改字段 → 落盘 → 刷新真实任务栏 → 预览卡重画，没有「确定 / 取消」。
/// 绘制只有一条路 <see cref="Render"/>：窗口的 Paint 和 --settings-render 离线渲染都调它，不维护第二套坐标。
/// </para>
/// </summary>
internal sealed class TaskbarSettingsWindow : WinBase
{
    // ==================== 常量（dip，视觉规范 v1.2） ====================

    internal const int TabTaskbar = 0;
    internal const int TabGeneral = 1;
    internal const int TabAbout = 2;

    private const int DesignW = 640;
    private const int DesignH = 600;
    private const int RowH = 40;
    private const int GroupHeadH = 30;
    private const int ChipGap = 8;
    private const int CardX = 24;
    private const int GroupGap = 12;
    private const int GroupPadBottom = 8;
    // ---- 统一栅格 / 预览卡 token（视觉规范 v1）----
    private const int PadX = 24;                 // 左边距
    private const int CardRightInset = 32;       // 内容卡右沿 = W − 32
    private const int CardWInset = 56;           // 卡宽 = W − 56
    private const int CtrlRightInset = 46;       // 控件右沿 = W − 46
    private const int LabelX = 38;               // 行标签左沿
    private const int ChipH = 28;
    private const int ToggleW = 44, ToggleH = 24;
    private const int FontBtnW = 200, FontBtnH = 30;
    private const int BtnHDip = 36;
    private const int ResetBtnW = 104;
    private const int OkBtnW = 96, OkBtnInset = 128;
    private const int CloseX = 36;
    private const int PreviewCardX = 24, PreviewCardY = 108, PreviewCardH = 90;
    private const int StageX = 36, StageY = 132, StageH = 54;
    private const int PreviewViewportY = 210;
    private const int PreviewViewportNonPreviewY = 108;

    // ---- 色板：全页唯一强调色相 = 电光青；绿只做语义（成功反馈），不当选中色 ----
    private static readonly Color BgTop = Color.FromArgb(0x0F, 0x18, 0x23);
    private static readonly Color BgBottom = Color.FromArgb(0x07, 0x0B, 0x11);
    private static readonly Color Accent = Color.FromArgb(0x22, 0xD3, 0xEE);
    private static readonly Color AccentHi = Color.FromArgb(0x5C, 0xE1, 0xF2);
    private static readonly Color AccentPress = Color.FromArgb(0x0F, 0xB6, 0xD4);
    private static readonly Color OnAccent = Color.FromArgb(0x04, 0x14, 0x1A);
    private static readonly Color SelGradA = Color.FromArgb(0x12, 0x45, 0x5A);
    private static readonly Color SelGradB = Color.FromArgb(0x0C, 0x2F, 0x3F);
    private static readonly Color CardBg = Color.FromArgb(0x11, 0x1B, 0x26);
    private static readonly Color CardStroke = Color.FromArgb(0x1E, 0x2C, 0x3B);
    private static readonly Color LineCol = Color.FromArgb(0x16, 0x21, 0x2D);
    private static readonly Color CtrlBg = Color.FromArgb(0x14, 0x20, 0x30);
    private static readonly Color CtrlBgHover = Color.FromArgb(0x1B, 0x2B, 0x3D);
    private static readonly Color CtrlBgPress = Color.FromArgb(0x0F, 0x18, 0x25);
    private static readonly Color CtrlStroke = Color.FromArgb(0x27, 0x38, 0x4B);
    private static readonly Color CtrlStrokeHover = Color.FromArgb(0x3E, 0x5C, 0x79);
    private static readonly Color Text1 = Color.FromArgb(0xE9, 0xEE, 0xF4);
    private static readonly Color TextLabel = Color.FromArgb(0xDC, 0xE6, 0xF0);
    private static readonly Color Text2 = Color.FromArgb(0x93, 0xA4, 0xB6);
    private static readonly Color TextHead = Color.FromArgb(0x8F, 0xA6, 0xBC);
    private static readonly Color OkCol = Color.FromArgb(0x34, 0xD3, 0x99);
    private static readonly Color WarnCol = Color.FromArgb(0xFB, 0xBF, 0x24);
    private static readonly Color BadCol = Color.FromArgb(0xF8, 0x71, 0x71);
    private static readonly Color FbOkText = Color.FromArgb(0xB6, 0xC6, 0xD6);
    private static readonly Color ChipText = Color.FromArgb(0x9F, 0xB0, 0xC2);
    private static readonly Color ChipTextHover = Color.FromArgb(0xD5, 0xE2, 0xEF);
    private static readonly Color ChipTextSel = Color.FromArgb(0xE8, 0xFB, 0xFF);
    private static readonly Color ToggleOffBg = Color.FromArgb(0x22, 0x30, 0x3F);
    private static readonly Color ToggleOffStroke = Color.FromArgb(0x33, 0x46, 0x5C);
    private static readonly Color ToggleOffKnob = Color.FromArgb(0xB9, 0xC7, 0xD6);
    private static readonly Color ToggleOnKnob = Color.FromArgb(0xF3, 0xFC, 0xFF);
    private static readonly Color ToggleOnA = Color.FromArgb(0x2A, 0xE0, 0xF7);
    private static readonly Color ToggleOnB = Color.FromArgb(0x12, 0xB4, 0xD2);
    private static readonly Color CloseNormal = Color.FromArgb(0x8F, 0xA3, 0xB8);
    private static readonly Color CloseHover = Color.FromArgb(0xEA, 0xF2, 0xFA);
    private static readonly Color StatusOff = Color.FromArgb(0x4E, 0x5D, 0x6E);
    private static readonly Color StageDark = Color.FromArgb(0x1B, 0x1F, 0x24);
    private static readonly Color StageLight = Color.FromArgb(0xED, 0xF1, 0xF5);

    private static readonly string UiFamilyName = ResolveFirstFamily("Microsoft YaHei UI", "微软雅黑", "Segoe UI");

    private static StringFormat MakeFmt(StringAlignment align, bool ellipsis)
    {
        var f = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = align,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
        };
        if (ellipsis) f.Trimming = StringTrimming.EllipsisCharacter;
        return f;
    }

    private static readonly StringFormat FmtNear = MakeFmt(StringAlignment.Near, false);
    private static readonly StringFormat FmtCenter = MakeFmt(StringAlignment.Center, false);
    private static readonly StringFormat FmtFar = MakeFmt(StringAlignment.Far, false);
    private static readonly StringFormat FmtNearEll = MakeFmt(StringAlignment.Near, true);

    // ==================== 行 / 命中区模型 ====================

    private enum Ctl { Toggle, Chips, Font, Action, Value }
    private enum HotKind { None, Close, Tab, Toggle, Chip, Font, Action, Reset, Ok, Undo, Scroll }
    private enum FocusKind { None, Tabs, Row, Reset, Ok }

    /// <summary>一个可点区域（px）。A / B 是语义下标：行号（_rows 下标）/ 页签号 / chip 号。</summary>
    private readonly record struct Hot(HotKind Kind, int A, int B, RectangleF Rect);

    private sealed class RowDef
    {
        public string Label = "";
        public Ctl Kind;
        public string Id = "";
        public Func<bool>? Get;
        public Action<bool>? Set;
        public string[] Chips = Array.Empty<string>();
        public float[] ChipW = Array.Empty<float>();
        public Func<int>? ChipSel;
        /// <summary>某枚 chip 是否需要警示描边（行间距被任务栏高度压小时选中的那枚改黄）。</summary>
        public Func<int, bool>? ChipWarn;
        public Action<int>? Pick;
        public Action? Act;
        public Func<string>? Val;
    }

    private sealed class GroupDef
    {
        public string Title = "";
        public List<RowDef> Rows = new();
    }

    private sealed class RowLay
    {
        public RowDef Def = null!;
        public int Index;
        public float Y, H;
        public RectangleF RowRect, ToggleRect, FontRect, ChipsRect;
        public RectangleF[] Chips = Array.Empty<RectangleF>();
    }

    private sealed class CardLay
    {
        public string Title = "";
        public float Top, Bottom;
        public int FirstRow, LastRow;
    }

    private struct TaskbarSnap
    {
        public string FontName, ColorMode, Style, Theme, Place, ShowMode, TotalColorMode;
        public int FontSize, Decimals, ColGap, RowGap, TotalFontSize;
        public bool Bold, ShowLabels, ShowUnit, SpaceBefore;
        public double LeftDip, WidthDip;
    }

    // ==================== 实例状态 ====================

    private readonly SettingsHost _host;
    private int _tab;
    private int _w = DesignW, _h = DesignH;
    private float _workW = 1280, _workH = 720;

    private bool _closed;
    private bool _subModal;
    private bool _keyboard;
    private bool _dragScroll;
    private float _dragGrab;
    private float _scroll, _maxScroll, _contentH;
    // 标题栏拖动整窗：按下时记住「光标 − 窗口左上」，移动期间 SetWindowPos（不改布局、不触发控件）
    private bool _winDrag;
    private Native.POINT _winGrab;

    private Hot _hover;
    private Hot _press;
    private readonly List<Hot> _hots = new();
    private List<GroupDef> _groups = new();
    private readonly List<RowLay> _rows = new();
    private readonly List<CardLay> _cards = new();
    private readonly List<int> _focusable = new();
    private readonly RectangleF[] _tabRects = new RectangleF[3];

    private FocusKind _focusKind = FocusKind.None;
    private int _focusRow = -1;
    private int _focusChip = -1;

    private string _feedback = "";
    private int _fbKind;              // 0 无 / 1 成功 / 2 失败
    private long _fbUntil;
    private Action? _undo;
    private bool _fbVisible, _undoVisible;
    private RectangleF _fbBar, _fbText, _undoRect, _undoTextRect;

    private bool _lastEnabled, _lastHasData, _lastGrid;

    private Font _fTitle = null!, _fTab = null!, _fTabBold = null!, _fLabel = null!, _fChip = null!,
                 _fChipBold = null!, _fSmall = null!, _fMicro = null!, _fHead = null!, _fBtn = null!,
                 _fBtnBold = null!, _fUndo = null!;
    private Bitmap? _measureBmp;
    private Graphics? _measureG;

    // ==================== 构造 / 生命周期 ====================

    internal TaskbarSettingsWindow(SettingsHost host, int tab)
    {
        _host = host;
        _tab = Math.Clamp(tab, 0, 2);
        CreateWin(DesignW, DesignH, Native.WS_EX_TOOLWINDOW, Native.WS_POPUP, IntPtr.Zero, "tasksettings");
        if (Hwnd == IntPtr.Zero)
        {
            LogSink.Write("[settings] CreateWin 失败 err=" + Marshal.GetLastWin32Error());
            return;
        }
        ReadWorkArea();
        ComputeDesignSize();
        RebuildFonts();
        int w = (int)Math.Round(P(_w)), h = (int)Math.Round(P(_h));
        Native.SetWindowPos(Hwnd, IntPtr.Zero, 0, 0, w, h,
            Native.SWP_NOMOVE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        Width = w;
        Height = h;
        SetRoundedRegion((int)Math.Round(P(16)));
        SnapshotRuntime();
        LogSink.Write("[settings] 建立 ok tab=" + _tab + " " + _w + "×" + _h +
                      " scale=" + Scale.ToString("F2"));
    }

    /// <summary>离线渲染用：不建窗口，只借同一个 <see cref="Render"/> 画到 Bitmap 上。</summary>
    private TaskbarSettingsWindow(SettingsHost host, int tab, float scale)
    {
        _host = host;
        _tab = Math.Clamp(tab, 0, 2);
        Scale = scale;
        _w = DesignW;
        _h = DesignH;
        RebuildFonts();
        Width = (int)Math.Round(P(_w));
        Height = (int)Math.Round(P(_h));
        SnapshotRuntime();
        EnsureLayout();
    }

    private void SnapshotRuntime()
    {
        _lastEnabled = _host.WidgetOn();
        _lastHasData = _host.HasData();
        _lastGrid = _host.Grid();
    }

    /// <summary>dip → 物理像素（float，绘制与命中都用这一份）。</summary>
    private float P(float dip) => dip * Scale;

    private RectangleF R(float x, float y, float w, float h) => new(P(x), P(y), P(w), P(h));

    private bool ShowPreview => _h >= 500;
    private int HeaderH => _h < 400 ? 48 : 56;
    private int TabH => _h < 400 ? 40 : 44;
    private int TabY => HeaderH;
    // 预览卡 24,108,584×90 + 舞台 36,132,560×54 → 滚动视口从 210 起、底沿 524（H−76）
    private int ViewportY => _h < 400 ? 96 : (ShowPreview ? PreviewViewportY : PreviewViewportNonPreviewY);
    private int ViewportH => Math.Max(0, _h - (_h < 400 ? 160 : (ShowPreview ? 286 : 176)));
    private float BtnH => _h < 400 ? 32 : BtnHDip;
    private float BtnY => _h - 16 - BtnH;
    private float DividerY => BtnY - 16;
    private float CardW => _w - CardWInset;
    private float CardRight => _w - CardRightInset;
    private float CtrlRight => _w - CtrlRightInset;
    private float TrackX => _w - PadX;

    private RectangleF ViewportRect => R(CardX, ViewportY, CardW, ViewportH);
    private RectangleF PreviewCardRect => R(PreviewCardX, PreviewCardY, _w - CardWInset, PreviewCardH);
    private RectangleF StageRect => R(StageX, StageY, _w - 80, StageH);
    private RectangleF ResetRect => R(PadX, BtnY, ResetBtnW, BtnH);
    private RectangleF OkRect => R(_w - OkBtnInset, BtnY, OkBtnW, BtnH);
    private RectangleF CloseRect => R(_w - 52, 10, CloseX, CloseX);
    private RectangleF TrackRect => R(TrackX, ViewportY, 6, ViewportH);
    private RectangleF ScrollHitRect => R(TrackX - 8, ViewportY, 24, ViewportH);

    private void ReadWorkArea()
    {
        if (!Native.GetCursorPos(out var pt)) return;
        IntPtr mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfoW(mon, ref mi)) return;
        float s = Scale > 0 ? Scale : 1f;
        _workW = (mi.rcWork.Right - mi.rcWork.Left) / s;
        _workH = (mi.rcWork.Bottom - mi.rcWork.Top) / s;
    }

    /// <summary>尺寸公式（降级三档）：W = clamp(640, 560, workW−32)，H = clamp(600, 396, workH−40)。</summary>
    private void ComputeDesignSize()
    {
        _w = (int)Math.Clamp((double)DesignW, 560, Math.Max(560, _workW - 32));
        _h = (int)Math.Clamp((double)DesignH, 396, Math.Max(396, _workH - 40));
    }

    public void ShowModal()
    {
        if (!IsValid) return;
        ShowCentered();
        EnsureLayout();
        Native.SetTimer(Hwnd, (UIntPtr)1, 250, IntPtr.Zero);
        LogSink.Write("[settings] 显示 tab=" + _tab);
        while (!_closed && IsValid)
        {
            int r = Native.GetMessageW(out var msg, IntPtr.Zero, 0, 0);
            if (r == 0 || r == -1) break;
            Native.TranslateMessage(ref msg);
            Native.DispatchMessageW(ref msg);
        }
        if (IsValid) Native.KillTimer(Hwnd, (UIntPtr)1);
        LogSink.Write("[settings] 关闭");
    }

    private void ShowCentered()
    {
        int w = (int)Math.Round(P(_w)), h = (int)Math.Round(P(_h));
        int x = 80, y = 40;
        if (Native.GetCursorPos(out var pt))
        {
            IntPtr mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
            var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
            if (Native.GetMonitorInfoW(mon, ref mi))
            {
                var wa = mi.rcWork;
                x = wa.Left + Math.Max(0, (wa.Right - wa.Left - w) / 2);
                y = wa.Top + Math.Max(0, (wa.Bottom - wa.Top - h) / 2);
            }
        }
        Native.SetWindowPos(Hwnd, new IntPtr(Native.HWND_TOPMOST), x, y, w, h,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        Native.ShowWindow(Hwnd, Native.SW_SHOW);
        Native.SetForegroundWindow(Hwnd);
        Native.SetFocus(Hwnd);
    }

    private void Close()
    {
        _closed = true;
        if (IsValid) Native.DestroyWindow(Hwnd);
    }

    protected override bool OnClose()
    {
        _closed = true;
        if (IsValid) Native.KillTimer(Hwnd, (UIntPtr)1);
        return true;
    }

    protected override void OnDestroy()
    {
        _closed = true;
        if (Hwnd != IntPtr.Zero) Native.KillTimer(Hwnd, (UIntPtr)1);
    }

    protected override void OnDpiChanged(float scale, Native.RECT suggested)
    {
        ReadWorkArea();
        ComputeDesignSize();
        RebuildFonts();
        int w = (int)Math.Round(P(_w)), h = (int)Math.Round(P(_h));
        int x = suggested.Right > suggested.Left ? suggested.Left : 0;
        int y = suggested.Bottom > suggested.Top ? suggested.Top : 0;
        Native.SetWindowPos(Hwnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        Width = w;
        Height = h;
        SetRoundedRegion((int)Math.Round(P(16)));
        EnsureLayout();
        if (IsValid) Invalidate();
    }

    public override void Dispose()
    {
        DisposeFonts();
        _measureG?.Dispose();
        _measureG = null;
        _measureBmp?.Dispose();
        _measureBmp = null;
        base.Dispose();
    }

    // ==================== 字体 ====================

    private static string ResolveFirstFamily(params string[] candidates)
    {
        foreach (var f in candidates)
        {
            try { using var ff = new FontFamily(f); return f; }
            catch { /* 系统里没有这个族，试下一个 */ }
        }
        return FontFamily.GenericSansSerif.Name;
    }

    private void RebuildFonts()
    {
        DisposeFonts();
        Font F(float dip, FontStyle st) => new(UiFamilyName, Math.Max(1f, P(dip)), st, GraphicsUnit.Pixel);
        _fTitle = F(16, FontStyle.Bold);
        _fTab = F(12, FontStyle.Regular);
        _fTabBold = F(12, FontStyle.Bold);
        _fLabel = F(12, FontStyle.Regular);
        _fChip = F(11, FontStyle.Regular);
        _fChipBold = F(11, FontStyle.Bold);
        _fSmall = F(10.5f, FontStyle.Regular);
        _fMicro = F(9.5f, FontStyle.Regular);
        _fHead = F(10.5f, FontStyle.Bold);
        _fBtn = F(11.5f, FontStyle.Regular);
        _fBtnBold = F(12, FontStyle.Bold);
        _fUndo = F(11, FontStyle.Bold);
    }

    private void DisposeFonts()
    {
        _fTitle?.Dispose(); _fTab?.Dispose(); _fTabBold?.Dispose(); _fLabel?.Dispose();
        _fChip?.Dispose(); _fChipBold?.Dispose(); _fSmall?.Dispose(); _fMicro?.Dispose();
        _fHead?.Dispose(); _fBtn?.Dispose(); _fBtnBold?.Dispose(); _fUndo?.Dispose();
    }

    private float Measure(string? text, Font f)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        if (_measureG is null)
        {
            _measureBmp = new Bitmap(1, 1);
            _measureG = Graphics.FromImage(_measureBmp);
        }
        return _measureG.MeasureString(text, f, new PointF(0, 0), FmtNear).Width;
    }

    private void DrawText(Graphics g, string? text, Font f, Color c, RectangleF r,
        StringAlignment align = StringAlignment.Near, bool ellipsis = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (ellipsis && align != StringAlignment.Near)
        {
            using var ef = MakeFmt(align, true);
            using var eb = new SolidBrush(c);
            g.DrawString(text, f, eb, r, ef);
            return;
        }
        var fmt = ellipsis ? FmtNearEll : align switch
        {
            StringAlignment.Center => FmtCenter,
            StringAlignment.Far => FmtFar,
            _ => FmtNear,
        };
        using var br = new SolidBrush(c);
        g.DrawString(text, f, br, r, fmt);
    }

    // ==================== 布局 ====================

    private void EnsureLayout()
    {
        int oldRows = _rows.Count;
        _groups = BuildGroups();
        int newRows = 0;
        foreach (var g0 in _groups) newRows += g0.Rows.Count;
        // 行数变了（切显示模式 / 设备数变化）→ 滚动位置回 0，别停在切走那套行集的偏移上
        if (oldRows > 0 && oldRows != newRows) _scroll = 0;
        _rows.Clear();
        _cards.Clear();
        _focusable.Clear();
        MeasureContent();
        LayoutTabs();

        float rowH = P(RowH), headH = P(GroupHeadH), padB = P(GroupPadBottom), gap = P(GroupGap);
        float cardX = P(CardX), cardW = P(CardW);
        float y = P(ViewportY) - _scroll;
        foreach (var g in _groups)
        {
            var card = new CardLay { Title = g.Title, Top = y, FirstRow = _rows.Count };
            y += headH;
            foreach (var rd in g.Rows)
            {
                var lay = new RowLay
                {
                    Def = rd,
                    Index = _rows.Count,
                    Y = y,
                    H = rowH,
                    RowRect = new RectangleF(cardX, y, cardW, rowH),
                };
                if (rd.Kind == Ctl.Toggle)
                    lay.ToggleRect = new RectangleF(P(CtrlRight) - P(ToggleW), y + (rowH - P(ToggleH)) * 0.5f,
                        P(ToggleW), P(ToggleH));
                else if (rd.Kind == Ctl.Font)
                    lay.FontRect = new RectangleF(P(CtrlRight) - P(FontBtnW), y + (rowH - P(FontBtnH)) * 0.5f,
                        P(FontBtnW), P(FontBtnH));
                else if (rd.Kind == Ctl.Chips)
                    LayoutChips(lay, rd, y + (rowH - P(ChipH)) * 0.5f);

                if (rd.Kind != Ctl.Value) _focusable.Add(_rows.Count);
                _rows.Add(lay);
                y += rowH;
            }
            card.LastRow = _rows.Count - 1;
            y += padB;
            card.Bottom = y;
            _cards.Add(card);
            y += gap;
        }

        LayoutFeedback();
        BuildHots();
    }

    private void MeasureContent()
    {
        int rows = 0;
        foreach (var g in _groups) rows += g.Rows.Count;
        int groups = _groups.Count;
        _contentH = groups * (P(GroupHeadH) + P(GroupPadBottom)) + rows * P(RowH)
                    + Math.Max(0, groups - 1) * P(GroupGap);
        _maxScroll = Math.Max(0, _contentH - P(ViewportH));
        if (_scroll > _maxScroll) _scroll = _maxScroll;
        if (_scroll < 0) _scroll = 0;
    }

    private void LayoutTabs()
    {
        float x = P(28);
        for (int i = 0; i < 3; i++)
        {
            string t = TabTitle(i);
            float tw = Measure(t, _fTabBold);
            float w = Math.Max(P(56), tw + P(30));
            _tabRects[i] = new RectangleF(x, P(TabY), w, P(TabH));
            x += w;
        }
    }

    private void LayoutChips(RowLay lay, RowDef rd, float y)
    {
        int n = rd.Chips.Length;
        float[] ws = new float[n];
        float total = 0;
        for (int i = 0; i < n; i++)
        {
            // 规范给了每枚的基准宽；文本更宽时按文本撑开（自定义 240 之类会超 96），保证不被截断
            float w = Math.Max(P(rd.ChipW[i]), Measure(rd.Chips[i], _fChipBold) + P(24));
            ws[i] = w;
            total += w;
        }
        total += P(ChipGap) * (n - 1);
        float x = P(CtrlRight) - total;
        lay.Chips = new RectangleF[n];
        for (int i = 0; i < n; i++)
        {
            lay.Chips[i] = new RectangleF(x, y, ws[i], P(ChipH));
            x += ws[i] + P(ChipGap);
        }
        lay.ChipsRect = new RectangleF(lay.Chips[0].X, y, total, P(ChipH));
    }

    private void LayoutFeedback()
    {
        _fbVisible = _fbKind != 0 && _feedback.Length > 0 && Environment.TickCount64 < _fbUntil;
        _undoVisible = _fbVisible && _fbKind == 1 && _undo is not null;
        _fbBar = RectangleF.Empty;
        _fbText = RectangleF.Empty;
        _undoRect = RectangleF.Empty;
        _undoTextRect = RectangleF.Empty;
        if (!_fbVisible) return;

        float cy = P(BtnY + BtnH * 0.5f);
        float h = P(22);
        float barW = Math.Max(1f, P(3));
        float gap = P(6);
        float tw = Measure(_feedback, _fSmall);
        float lw = _undoVisible ? Measure("撤销", _fUndo) : 0f;
        float total = barW + gap + tw + (_undoVisible ? P(10) + lw + P(12) : 0f);
        float x0 = P(_w - 144) - total;
        if (x0 < P(140)) x0 = P(140);
        _fbBar = new RectangleF(x0, cy - P(8), barW, P(16));
        _fbText = new RectangleF(x0 + barW + gap, cy - h * 0.5f, tw + P(2), h);
        if (_undoVisible)
        {
            float lx = x0 + barW + gap + tw + P(10);
            _undoRect = new RectangleF(lx, cy - h * 0.5f, lw + P(12), h);
            _undoTextRect = new RectangleF(lx + P(6), cy - h * 0.5f, lw + P(2), h);
        }
    }

    private void BuildHots()
    {
        _hots.Clear();
        _hots.Add(new Hot(HotKind.Close, 0, 0, CloseRect));
        for (int i = 0; i < 3; i++) _hots.Add(new Hot(HotKind.Tab, i, 0, _tabRects[i]));

        var vp = ViewportRect;
        foreach (var lay in _rows)
        {
            if (lay.Y + lay.H <= vp.Top || lay.Y >= vp.Bottom) continue;
            switch (lay.Def.Kind)
            {
                case Ctl.Toggle:
                {
                    // toggle 整行可点（行高 40，含标签）
                    var r = RectangleF.Intersect(lay.RowRect, vp);
                    if (r.Width > 1 && r.Height > 1) _hots.Add(new Hot(HotKind.Toggle, lay.Index, 0, r));
                    break;
                }
                case Ctl.Action:
                {
                    var r = RectangleF.Intersect(lay.RowRect, vp);
                    if (r.Width > 1 && r.Height > 1) _hots.Add(new Hot(HotKind.Action, lay.Index, 0, r));
                    break;
                }
                case Ctl.Font:
                {
                    var r = RectangleF.Intersect(lay.FontRect, vp);
                    if (r.Width > 1 && r.Height > 1) _hots.Add(new Hot(HotKind.Font, lay.Index, 0, r));
                    break;
                }
                case Ctl.Chips:
                    for (int c = 0; c < lay.Chips.Length; c++)
                    {
                        var r = RectangleF.Intersect(lay.Chips[c], vp);
                        if (r.Width > 1 && r.Height > 1) _hots.Add(new Hot(HotKind.Chip, lay.Index, c, r));
                    }
                    break;
            }
        }

        if (_tab != TabAbout) _hots.Add(new Hot(HotKind.Reset, 0, 0, ResetRect));
        _hots.Add(new Hot(HotKind.Ok, 0, 0, OkRect));
        if (_undoVisible) _hots.Add(new Hot(HotKind.Undo, 0, 0, _undoRect));
        if (_maxScroll > 0.5f) _hots.Add(new Hot(HotKind.Scroll, 0, 0, ScrollHitRect));
    }

    private RectangleF ThumbRect()
    {
        float vh = P(ViewportH);
        if (_contentH <= 1 || vh <= 1) return RectangleF.Empty;
        float thumbH = Math.Min(vh, Math.Max(P(36), vh * vh / _contentH));
        float t = _maxScroll > 0 ? Math.Clamp(_scroll / _maxScroll, 0f, 1f) : 0f;
        float ty = P(ViewportY) + (vh - thumbH) * t;
        return new RectangleF(P(TrackX), ty, P(6), thumbH);
    }

    private Hot HitAt(int x, int y)
    {
        for (int i = _hots.Count - 1; i >= 0; i--)
            if (_hots[i].Rect.Contains(x, y)) return _hots[i];
        return default;
    }

    // ==================== 行定义（每个页签一组） ====================

    private static string TabTitle(int tab) => tab switch
    {
        TabGeneral => "通用",
        TabAbout => "关于",
        _ => "任务栏",
    };

    private List<GroupDef> BuildGroups()
    {
        var s = _host.S;
        var gs = new List<GroupDef>();
        if (_tab == TabTaskbar)
        {
            bool grid = _host.Grid();
            if (!grid)
            {
                // 非 AP01 单行（4 行 3 组）：显示与排列 [显示任务栏数字、位置] / 大小 / 外观 [主题]。
                // 字形、列行间距、口名、总功率这些任务栏根本不读的字段不给假控件。
                var gShowSingle = new GroupDef { Title = "显示与排列" };
                gShowSingle.Rows.Add(WidgetToggleRow());
                gShowSingle.Rows.Add(PositionRow());
                gs.Add(gShowSingle);
                var gSize = new GroupDef { Title = "大小" };
                gSize.Rows.Add(WidthRow());
                gs.Add(gSize);
                var gLookSingle = new GroupDef { Title = "外观" };
                gLookSingle.Rows.Add(ThemeRow());
                gs.Add(gLookSingle);
                return gs;
            }

            bool total = TaskbarGrid.IsTotalMode(s.TaskbarShowMode);
            if (total)
            {
                // AP01 总功率形态（10 行 3 组）
                var gShowT = new GroupDef { Title = "显示与排列" };
                gShowT.Rows.Add(WidgetToggleRow());
                gShowT.Rows.Add(ShowModeRow());
                gShowT.Rows.Add(PositionRow());
                gs.Add(gShowT);

                var gTextT = new GroupDef { Title = "文字" };
                gTextT.Rows.Add(new RowDef { Label = "字体", Kind = Ctl.Font, Id = "font" });
                gTextT.Rows.Add(new RowDef
                {
                    Label = "字号", Kind = Ctl.Chips, Id = "totalfontsize",
                    Chips = new[] { "自动", "12", "16", "20" },
                    ChipW = new float[] { 46, 46, 46, 46 },
                    ChipSel = () => s.TaskbarTotalFontSizeDip switch { 12 => 1, 16 => 2, 20 => 3, _ => 0 },
                    Pick = i => _host.SetTotalFontSize(i switch { 1 => 12, 2 => 16, 3 => 20, _ => 0 }),
                });
                gTextT.Rows.Add(new RowDef
                {
                    Label = "加粗", Kind = Ctl.Toggle, Id = "bold",
                    Get = () => s.TaskbarBold,
                    Set = v => _host.SetBold(v),
                });
                gTextT.Rows.Add(new RowDef
                {
                    Label = "单位", Kind = Ctl.Toggle, Id = "unit",
                    Get = () => s.TaskbarShowUnit,
                    Set = v => _host.SetShowUnit(v),
                });
                gTextT.Rows.Add(DecimalsRow());
                gs.Add(gTextT);

                var gLookT = new GroupDef { Title = "外观" };
                gLookT.Rows.Add(new RowDef
                {
                    Label = "着色", Kind = Ctl.Chips, Id = "totalcolormode",
                    Chips = new[] { "单色", "按档分色" },
                    ChipW = new float[] { 64, 88 },
                    ChipSel = () => TaskbarGrid.IsMono(s.TaskbarTotalColorMode) ? 0 : 1,
                    Pick = i => _host.SetTotalColorMode(i == 1 ? "watt" : "mono"),
                });
                gLookT.Rows.Add(ThemeRow());
                gs.Add(gLookT);
                return gs;
            }

            // AP01 分口 2×2 形态（13 行 3 组）
            var gShow = new GroupDef { Title = "显示与排列" };
            gShow.Rows.Add(WidgetToggleRow());
            gShow.Rows.Add(ShowModeRow());
            gShow.Rows.Add(PositionRow());
            gShow.Rows.Add(new RowDef
            {
                Label = "列间距", Kind = Ctl.Chips, Id = "colgap",
                Chips = new[] { "4", "8", "12", "16" },
                ChipW = new float[] { 46, 46, 46, 46 },
                ChipSel = () =>
                {
                    int cur = TaskbarGrid.NormalizeColGap(s.TaskbarColGapDip);
                    return cur switch { 4 => 0, 8 => 1, 12 => 2, 16 => 3, _ => 1 };
                },
                Pick = i => _host.SetColGap(i switch { 0 => 4, 2 => 12, 3 => 16, _ => 8 }),
            });
            gShow.Rows.Add(new RowDef
            {
                Label = "行间距", Kind = Ctl.Chips, Id = "rowgap",
                Chips = new[] { "0", "2", "4", "6" },
                ChipW = new float[] { 46, 46, 46, 46 },
                ChipSel = () =>
                {
                    int cur = TaskbarGrid.NormalizeRowGap(s.TaskbarRowGapDip);
                    return cur switch { 2 => 1, 4 => 2, 6 => 3, _ => 0 };
                },
                // 任务栏高度压小了实际行间距时：选中的那枚 chip 描边改警示黄（不改字色 / 不加字 / 不置灰）
                ChipWarn = i =>
                {
                    int cur = TaskbarGrid.NormalizeRowGap(s.TaskbarRowGapDip);
                    int sel = cur switch { 2 => 1, 4 => 2, 6 => 3, _ => 0 };
                    return i == sel && _host.RowGapClamped(cur);
                },
                Pick = i => _host.SetRowGap(i switch { 1 => 2, 2 => 4, 3 => 6, _ => 0 }),
            });
            gs.Add(gShow);

            var gText = new GroupDef { Title = "文字" };
            gText.Rows.Add(new RowDef { Label = "字体", Kind = Ctl.Font, Id = "font" });
            gText.Rows.Add(new RowDef
            {
                Label = "字号", Kind = Ctl.Chips, Id = "fontsize",
                Chips = new[] { "自动", "11", "14", "16" },
                ChipW = new float[] { 46, 46, 46, 46 },
                ChipSel = () => s.TaskbarFontSizeDip switch { 11 => 1, 14 => 2, 16 => 3, _ => 0 },
                Pick = i => _host.SetFontSize(i switch { 1 => 11, 2 => 14, 3 => 16, _ => 0 }),
            });
            gText.Rows.Add(new RowDef
            {
                Label = "加粗", Kind = Ctl.Toggle, Id = "bold",
                Get = () => s.TaskbarBold,
                Set = v => _host.SetBold(v),
            });
            gText.Rows.Add(new RowDef
            {
                Label = "口名", Kind = Ctl.Toggle, Id = "labels",
                Get = () => s.TaskbarShowLabels,
                Set = v => _host.SetShowLabels(v),
            });
            gText.Rows.Add(new RowDef
            {
                Label = "单位", Kind = Ctl.Toggle, Id = "unit",
                Get = () => s.TaskbarShowUnit,
                Set = v => _host.SetShowUnit(v),
            });
            gText.Rows.Add(DecimalsRow());
            gs.Add(gText);

            var gLook = new GroupDef { Title = "外观" };
            gLook.Rows.Add(new RowDef
            {
                Label = "着色", Kind = Ctl.Chips, Id = "colormode",
                Chips = new[] { "单色", "按口分色" },
                ChipW = new float[] { 64, 88 },
                ChipSel = () => TaskbarGrid.IsMono(s.TaskbarColorMode) ? 0 : 1,
                Pick = i => _host.SetColorMode(i == 1 ? "port" : "mono"),
            });
            gLook.Rows.Add(ThemeRow());
            gs.Add(gLook);
            return gs;
        }

        if (_tab == TabGeneral)
        {
            var gStart = new GroupDef { Title = "启动" };
            gStart.Rows.Add(new RowDef
            {
                Label = "随 Windows 启动", Kind = Ctl.Toggle, Id = "autostart",
                Get = () => _host.AutoStartOn(),
                Set = v =>
                {
                    // 写失败回弹：值没变，下次重画 Get 还是旧值；底部红字说清原因
                    if (!_host.SetAutoStart(v)) ShowFeedback(2, "写入注册表失败", null);
                },
            });
            gStart.Rows.Add(new RowDef
            {
                Label = "启动时检查更新", Kind = Ctl.Toggle, Id = "checkstart",
                Get = () => s.CheckUpdatesOnStart,
                Set = v => _host.SetCheckUpdates(v),
            });
            gs.Add(gStart);

            var gPanel = new GroupDef { Title = "面板" };
            gPanel.Rows.Add(new RowDef
            {
                Label = "曲线时长", Kind = Ctl.Chips, Id = "chartspan",
                Chips = new[] { "1 分钟", "5 分钟", "15 分钟", "30 分钟" },
                ChipW = new float[] { 76, 76, 76, 76 },
                ChipSel = () =>
                {
                    int cur = _host.ChartSpan();
                    for (int i = 0; i < PanelWindow.SpanChoices.Length; i++)
                        if (PanelWindow.SpanChoices[i] == cur) return i;
                    return -1;   // 当前不在四档里：全不选中
                },
                Pick = i =>
                {
                    if (i >= 0 && i < PanelWindow.SpanChoices.Length) _host.SetChartSpan(PanelWindow.SpanChoices[i]);
                },
            });
            gPanel.Rows.Add(new RowDef
            {
                Label = "重置面板位置", Kind = Ctl.Action, Id = "resetpanel",
                Act = () => _host.ResetPanelPos(),
            });
            if (_host.PanelCount() > 1)
                gPanel.Rows.Add(new RowDef
                {
                    Label = "重置全部位置", Kind = Ctl.Action, Id = "resetall",
                    Act = () => _host.ResetAllPanelPos(),
                });
            gs.Add(gPanel);

            var gDev = new GroupDef { Title = "设备" };
            gDev.Rows.Add(new RowDef
            {
                Label = "重新连接", Kind = Ctl.Action, Id = "reconnect",
                Act = () => _host.Reconnect(),
            });
            gDev.Rows.Add(new RowDef
            {
                Label = "重新配置设备", Kind = Ctl.Action, Id = "reconfigure",
                Act = () => CloseThen(() => _host.Reconfigure()),
            });
            if (!_host.Grid())
                gDev.Rows.Add(new RowDef
                {
                    Label = "单口采集", Kind = Ctl.Action, Id = "capture",
                    Act = () => CloseThen(() => _host.OpenCapture()),
                });
            gs.Add(gDev);
            return gs;
        }

        // ---- 关于 ----
        var gAbout = new GroupDef { Title = "关于" };
        gAbout.Rows.Add(new RowDef { Label = "版本", Kind = Ctl.Value, Id = "version", Val = () => _host.Version() });
        gAbout.Rows.Add(new RowDef
        {
            Label = "检查更新", Kind = Ctl.Action, Id = "checkupdate",
            Val = () =>
            {
                var v = _host.NewVersion();
                return v.Length > 0 ? "有 " + v : "";
            },
            Act = () => CloseThen(() => _host.CheckUpdates()),
        });
        gAbout.Rows.Add(new RowDef
        {
            Label = "关于本软件", Kind = Ctl.Action, Id = "about",
            Act = () => CloseThen(() => _host.ShowAbout()),
        });
        gs.Add(gAbout);

        var gFile = new GroupDef { Title = "文件" };
        gFile.Rows.Add(new RowDef { Label = "打开日志", Kind = Ctl.Action, Id = "log", Act = () => _host.OpenLogFile() });
        gFile.Rows.Add(new RowDef
        {
            Label = "设置文件", Kind = Ctl.Action, Id = "settingsfile",
            Act = () => CloseThen(() => _host.OpenSettingsFile()),
        });
        gs.Add(gFile);

        var gInstall = new GroupDef { Title = "安装" };
        gInstall.Rows.Add(new RowDef
        {
            Label = _host.InstalledHere() ? "从这台电脑卸载" : "安装到本机", Kind = Ctl.Action, Id = "install",
            Act = () => CloseThen(() => _host.InstallOrUninstall()),
        });
        gs.Add(gInstall);
        return gs;
    }

    /// <summary>会弹 MessageBox / 向导 / 模态窗的动作：先关设置窗，动作留到 _modalOpen 放掉之后再执行。</summary>
    private void CloseThen(Action action)
    {
        _host.AfterClose = action;
        Close();
    }

    private RowDef WidgetToggleRow() => new()
    {
        Label = "显示任务栏数字", Kind = Ctl.Toggle, Id = "widget",
        Get = () => _host.WidgetOn(),
        Set = v => _host.SetWidgetOn(v),
    };

    private RowDef ShowModeRow() => new()
    {
        Label = "显示模式", Kind = Ctl.Chips, Id = "showmode",
        Chips = new[] { "分口 2×2", "总功率" },
        ChipW = new float[] { 84, 64 },
        ChipSel = () => TaskbarGrid.IsTotalMode(_host.S.TaskbarShowMode) ? 1 : 0,
        Pick = i => _host.SetShowMode(i == 1 ? "total" : "grid"),
    };

    private RowDef DecimalsRow() => new()
    {
        Label = "小数位", Kind = Ctl.Chips, Id = "decimals",
        Chips = new[] { "自动", "0", "1", "2" },
        ChipW = new float[] { 52, 52, 52, 52 },
        ChipSel = () => _host.S.TaskbarDecimals switch { 0 => 1, 1 => 2, 2 => 3, _ => 0 },
        Pick = i => _host.SetDecimals(i switch { 1 => 0, 2 => 1, 3 => 2, _ => -1 }),
    };

    private RowDef PositionRow() => new()
    {
        Label = "位置", Kind = Ctl.Chips, Id = "place",
        Chips = PositionChipTexts(),
        ChipW = new float[] { 56, 56, 64, 96 },
        ChipSel = () => (int)CurrentPlace(),
        Pick = i => PickPlace(i),
    };

    private TaskbarPlace CurrentPlace() => TaskbarWindow.ParsePlace(_host.S.TaskbarPlace);

    private string[] PositionChipTexts()
    {
        var place = CurrentPlace();
        int left = (int)Math.Round(_host.S.TaskbarLeftDip >= 0 ? _host.S.TaskbarLeftDip : 0);
        return new[] { "自动", "居中", "托盘左", place == TaskbarPlace.Custom ? "自定义 " + left : "自定义" };
    }

    private void PickPlace(int i)
    {
        switch (i)
        {
            case 0: _host.SetPlace(TaskbarPlace.Auto); break;
            case 1: _host.SetPlace(TaskbarPlace.Center); break;
            case 2: _host.SetPlace(TaskbarPlace.Right); break;
            default: AskCustomLeft(); break;    // 已选自定义时再点一次 → 重新弹窗（取消不改）
        }
    }

    private void AskCustomLeft()
    {
        var lim = _host.PlaceLimits();
        int min = Math.Max(0, lim.Min), max = Math.Max(min, lim.Max);
        int cur = Math.Clamp((int)Math.Round(_host.S.TaskbarLeftDip >= 0 ? _host.S.TaskbarLeftDip : 0), min, max);
        var v = AskNumberWindow("自定义左边距", "从任务栏左边算起", "dip",
            min, max, cur, "可以填 " + min + " 到 " + max);
        if (v is null) return;      // 取消：一个字段都不动，选中项保持原样
        _host.SetCustomLeft(v.Value);
    }

    private RowDef WidthRow() => new()
    {
        Label = "大小", Kind = Ctl.Chips, Id = "width",
        Chips = WidthChipTexts(),
        ChipW = new float[] { 92, 92, 92, 92 },
        ChipSel = () => CurrentWidthIndex(),
        Pick = i => PickWidth(i),
    };

    private int CurrentWidthIndex()
    {
        int w = TaskbarWindow.ClampWidth(_host.S.TaskbarWidthDip);
        return w == 72 ? 0 : w == 84 ? 1 : w == 104 ? 2 : 3;
    }

    private string[] WidthChipTexts()
    {
        int w = TaskbarWindow.ClampWidth(_host.S.TaskbarWidthDip);
        return new[] { "小", "中", "大", CurrentWidthIndex() == 3 ? "自定义 " + w : "自定义" };
    }

    private void PickWidth(int i)
    {
        switch (i)
        {
            case 0: _host.SetWidth(72); break;
            case 1: _host.SetWidth(84); break;
            case 2: _host.SetWidth(104); break;
            default: AskCustomWidth(); break;
        }
    }

    private void AskCustomWidth()
    {
        int cur = TaskbarWindow.ClampWidth(_host.S.TaskbarWidthDip);
        var v = AskNumberWindow("自定义宽度", "", "dip",
            TaskbarWindow.MinWidthDip, TaskbarWindow.MaxWidthDip, cur,
            "可以填 " + TaskbarWindow.MinWidthDip + " 到 " + TaskbarWindow.MaxWidthDip);
        if (v is null) return;
        _host.SetWidth(v.Value);
    }

    private RowDef ThemeRow() => new()
    {
        Label = "主题", Kind = Ctl.Chips, Id = "theme",
        Chips = new[] { "跟随系统", "深色", "浅色" },
        ChipW = new float[] { 80, 56, 56 },
        ChipSel = () =>
        {
            var t = (_host.S.TaskbarTheme ?? "").Trim().ToLowerInvariant();
            return t == "dark" ? 1 : t == "light" ? 2 : 0;
        },
        Pick = i => _host.SetTheme(i == 1 ? "dark" : i == 2 ? "light" : "auto"),
    };

    // ==================== 交互 ====================

    private int? AskNumberWindow(string title, string sub, string unit, int min, int max, int initial, string hint)
    {
        if (_subModal) return null;
        _subModal = true;
        Invalidate();
        try
        {
            return NumberWindow.Ask(title, sub, unit, min, max, initial, hint);
        }
        finally
        {
            _subModal = false;
            if (IsValid)
            {
                Native.SetForegroundWindow(Hwnd);
                Native.SetFocus(Hwnd);
            }
            EnsureLayout();
            Invalidate();
        }
    }

    /// <summary>
    /// 系统字体对话框：owner = 设置窗自己（不然对话框会跑到 TOPMOST 的设置窗后面，看着像「点了没反应」）。
    /// 只取 lfFaceName 并归一（微软雅黑 / Microsoft YaHei → 空串 = 默认族）；
    /// **不回写 lfWeight**——加粗已经是一行独立的 toggle，两处抢同一字段会让开关自己跳。
    /// </summary>
    private unsafe void PickFont()
    {
        if (_subModal) return;
        string current = TaskbarGrid.FontDisplayName(_host.S.TaskbarFontName);
        var lf = new Native.LOGFONTW();
        int n = Math.Min(current.Length, 31);
        for (int i = 0; i < n; i++) lf.lfFaceName[i] = current[i];
        lf.lfFaceName[n] = '\0';
        lf.lfWeight = _host.S.TaskbarBold ? Native.FW_BOLD : Native.FW_NORMAL;
        lf.lfCharSet = (byte)Native.DEFAULT_CHARSET;

        var cf = new Native.CHOOSEFONTW
        {
            lStructSize = Marshal.SizeOf<Native.CHOOSEFONTW>(),
            hwndOwner = Hwnd,
            Flags = Native.CF_SCREENFONTS | Native.CF_INITTOLOGFONTSTRUCT | Native.CF_NOSCRIPTSEL
                    | Native.CF_NOVECTORFONTS | Native.CF_NOVERTFONTS | Native.CF_LIMITSIZE,
            nSizeMin = 8,
            nSizeMax = 24,
        };
        Native.LOGFONTW* p = &lf;
        cf.lpLogFont = (IntPtr)p;

        _subModal = true;
        bool ok;
        try { ok = Native.ChooseFontW(ref cf); }
        finally
        {
            _subModal = false;
            if (IsValid)
            {
                Native.SetForegroundWindow(Hwnd);
                Native.SetFocus(Hwnd);
            }
            EnsureLayout();
            Invalidate();
        }
        if (!ok) return;        // 取消：不改

        char* fp = p->lfFaceName;
        int len = 0;
        while (len < 32 && fp[len] != '\0') len++;
        if (len <= 0) return;
        string face = new string(fp, 0, len);
        string norm = Settings.NormalizeTaskbarFontName(face);
        if (string.Equals(norm, _host.S.TaskbarFontName, StringComparison.Ordinal)) return;
        _host.SetFontName(norm);
    }

    private void SetTab(int tab)
    {
        if (tab < 0) tab = 0;
        if (tab > 2) tab = 2;
        if (_tab == tab) return;
        _tab = tab;
        _scroll = 0;
        _focusKind = FocusKind.None;
        _focusRow = -1;
        _focusChip = -1;
        _hover = default;
        _press = default;
        ClearFeedback();
        EnsureLayout();
        if (IsValid) Invalidate();
    }

    private void ClearFeedback()
    {
        _fbKind = 0;
        _feedback = "";
        _fbUntil = 0;
        _undo = null;
    }

    private void ShowFeedback(int kind, string text, Action? undo)
    {
        _fbKind = kind;
        _feedback = text;
        _undo = kind == 1 ? undo : null;
        _fbUntil = Environment.TickCount64 + 8000;
        EnsureLayout();
        if (IsValid) Invalidate();
    }

    private void ActivateHot(Hot h)
    {
        if (_closed || _subModal) return;
        switch (h.Kind)
        {
            case HotKind.Close:
            case HotKind.Ok:
                Close();
                return;
            case HotKind.Tab:
                SetTab(h.A);
                return;
            case HotKind.Toggle:
                if (h.A >= 0 && h.A < _rows.Count && _rows[h.A].Def.Get is { } get && _rows[h.A].Def.Set is { } set)
                    set(!get());
                break;
            case HotKind.Chip:
                if (h.A >= 0 && h.A < _rows.Count) _rows[h.A].Def.Pick?.Invoke(h.B);
                break;
            case HotKind.Font:
                PickFont();
                break;
            case HotKind.Action:
                if (h.A >= 0 && h.A < _rows.Count) _rows[h.A].Def.Act?.Invoke();
                break;
            case HotKind.Reset:
                DoResetDefaults();
                break;
            case HotKind.Undo:
                DoUndo();
                break;
            default:
                return;
        }
        EnsureLayout();
        if (IsValid) Invalidate();
    }

    private void DoResetDefaults()
    {
        if (_tab == TabTaskbar)
        {
            var s = _host.S;
            var snap = new TaskbarSnap
            {
                FontName = s.TaskbarFontName, FontSize = s.TaskbarFontSizeDip, Bold = s.TaskbarBold,
                ShowLabels = s.TaskbarShowLabels, ShowUnit = s.TaskbarShowUnit, SpaceBefore = s.TaskbarSpaceBeforeUnit,
                Decimals = s.TaskbarDecimals, ColorMode = s.TaskbarColorMode, Style = s.TaskbarStyle,
                Theme = s.TaskbarTheme, Place = s.TaskbarPlace, LeftDip = s.TaskbarLeftDip, WidthDip = s.TaskbarWidthDip,
                ShowMode = s.TaskbarShowMode, ColGap = s.TaskbarColGapDip, RowGap = s.TaskbarRowGapDip,
                TotalFontSize = s.TaskbarTotalFontSizeDip, TotalColorMode = s.TaskbarTotalColorMode,
            };
            _host.ResetTaskbar();       // 重置任务栏页全部字段；不动 TaskbarWidget / 面板 / 其它页签
            ShowFeedback(1, "已恢复默认", () =>
            {
                var t = _host.S;
                t.TaskbarFontName = snap.FontName;
                t.TaskbarFontSizeDip = snap.FontSize;
                t.TaskbarBold = snap.Bold;
                t.TaskbarShowLabels = snap.ShowLabels;
                t.TaskbarShowUnit = snap.ShowUnit;
                t.TaskbarSpaceBeforeUnit = snap.SpaceBefore;
                t.TaskbarDecimals = snap.Decimals;
                t.TaskbarColorMode = snap.ColorMode;
                t.TaskbarStyle = snap.Style;
                t.TaskbarTheme = snap.Theme;
                t.TaskbarPlace = snap.Place;
                t.TaskbarLeftDip = snap.LeftDip;
                t.TaskbarWidthDip = snap.WidthDip;
                t.TaskbarShowMode = snap.ShowMode;
                t.TaskbarColGapDip = snap.ColGap;
                t.TaskbarRowGapDip = snap.RowGap;
                t.TaskbarTotalFontSizeDip = snap.TotalFontSize;
                t.TaskbarTotalColorMode = snap.TotalColorMode;
                _host.RestoreTaskbar();
            });
        }
        else if (_tab == TabGeneral)
        {
            int span = _host.ChartSpan();
            bool check = _host.S.CheckUpdatesOnStart;
            _host.SetChartSpan(60);
            _host.SetCheckUpdates(true);
            ShowFeedback(1, "已恢复默认", () =>
            {
                _host.SetChartSpan(span);
                _host.SetCheckUpdates(check);
            });
        }
    }

    private void DoUndo()
    {
        var u = _undo;
        ClearFeedback();
        EnsureLayout();
        if (IsValid) Invalidate();
        try { u?.Invoke(); }
        catch (Exception ex) { LogSink.Write("[settings] 撤销失败: " + ex.GetType().Name + ": " + ex.Message); }
        EnsureLayout();
        if (IsValid) Invalidate();
    }

    private void ScrollBy(float dy)
    {
        float next = Math.Clamp(_scroll + dy, 0, Math.Max(0, _maxScroll));
        if (Math.Abs(next - _scroll) < 0.5f) return;
        _scroll = next;
        EnsureLayout();
        if (IsValid) Invalidate();
    }

    private void ScrollRowIntoView(int index)
    {
        if (index < 0 || index >= _rows.Count) return;
        var lay = _rows[index];
        float top = P(ViewportY), bottom = P(ViewportY + ViewportH);
        if (lay.Y < top) ScrollBy(lay.Y - top);
        else if (lay.Y + lay.H > bottom) ScrollBy(lay.Y + lay.H - bottom);
    }

    // ---- 鼠标 ----

    protected override bool WantsHandCursor(int x, int y)
    {
        if (_subModal) return false;
        return HitAt(x, y).Kind != HotKind.None;
    }

    /// <summary>标题栏可拖动区（client px）：y∈[10,56)、x∈[24, W−60]，排除关闭按钮命中区。</summary>
    private bool InTitleDrag(int x, int y)
        => y >= P(10) && y < P(56) && x >= P(PadX) && x < P(_w - 60) && !CloseRect.Contains(x, y);

    protected override void OnMouseMove(int x, int y, bool entering)
    {
        if (_subModal) return;
        if (_winDrag)
        {
            if (Native.GetCursorPos(out var wp))
                Native.SetWindowPos(Hwnd, IntPtr.Zero, wp.X - _winGrab.X, wp.Y - _winGrab.Y, 0, 0,
                    Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            return;
        }
        if (_dragScroll)
        {
            float trackTop = P(ViewportY), vh = P(ViewportH);
            float thumbH = ThumbRect().Height;
            float usable = Math.Max(1f, vh - thumbH);
            float t = Math.Clamp((y - _dragGrab - trackTop) / usable, 0f, 1f);
            float next = _maxScroll * t;
            if (Math.Abs(next - _scroll) > 0.5f)
            {
                _scroll = next;
                EnsureLayout();
                if (IsValid) Invalidate();
            }
            return;
        }
        var h = HitAt(x, y);
        if (h.Kind != _hover.Kind || h.A != _hover.A || h.B != _hover.B)
        {
            _hover = h;
            if (IsValid) Invalidate();
        }
    }

    protected override void OnMouseLeave()
    {
        if (_subModal) return;
        if (_hover.Kind != HotKind.None)
        {
            _hover = default;
            if (IsValid) Invalidate();
        }
    }

    protected override void OnLeftDown(int x, int y)
    {
        if (_subModal) return;
        if (InTitleDrag(x, y))
        {
            // 标题栏：拖整窗（不落 _press、不触发任何控件/页签点击；不改布局；不持久化位置）
            _keyboard = false;
            _press = default;
            _winDrag = false;
            if (Native.GetCursorPos(out var wp) && Native.GetWindowRect(Hwnd, out var wr))
            {
                _winGrab = new Native.POINT { X = wp.X - wr.Left, Y = wp.Y - wr.Top };
                _winDrag = true;
            }
            if (IsValid) Invalidate();
            return;
        }
        _keyboard = false;              // 鼠标一出手，焦点环就收起来（只有键盘操作后才显示）
        var h = HitAt(x, y);
        _press = h;
        if (h.Kind == HotKind.Scroll)
        {
            var thumb = ThumbRect();
            if (thumb.Contains(x, y))
            {
                _dragScroll = true;
                _dragGrab = y - thumb.Top;
            }
            else
            {
                ScrollBy(y < thumb.Top ? -P(ViewportH) * 0.9f : P(ViewportH) * 0.9f);
            }
        }
        if (IsValid) Invalidate();
    }

    protected override void OnLeftUp(int x, int y)
    {
        if (_subModal) return;
        if (_winDrag)
        {
            _winDrag = false;
            _press = default;
            return;
        }
        if (_dragScroll)
        {
            _dragScroll = false;
            _press = default;
            if (IsValid) Invalidate();
            return;
        }
        var h = HitAt(x, y);
        var p = _press;
        _press = default;
        // 按下与松开必须在同一控件上才算点击（滚轮 / 拖动 / 误触不会翻掉 toggle）
        if (p.Kind == HotKind.None || h.Kind != p.Kind || h.A != p.A || h.B != p.B)
        {
            if (IsValid) Invalidate();
            return;
        }
        ActivateHot(p);
    }

    protected override void OnCaptureLost()
    {
        _winDrag = false;
        _dragScroll = false;
        _press = default;
    }

    protected override bool OnMouseWheel(int delta, int x, int y)
    {
        if (_subModal) return true;
        if (delta == 0 || _maxScroll <= 0.5f) return true;
        // 只滚行区；一格（120）= 3 行，触控板的小增量按比例走
        ScrollBy(-delta / 120f * P(RowH) * 3f);
        return true;
    }

    // ---- 键盘 ----

    protected override void OnKeyDown(int vk)
    {
        if (_subModal || _closed) return;
        switch (vk)
        {
            case 9:     // Tab / Shift+Tab
                _keyboard = true;
                MoveFocus((Native.GetKeyState(Native.VK_SHIFT) & 0x8000) != 0 ? -1 : 1);
                break;
            case 27:    // Esc
                Close();
                return;
            case 13:    // Enter
            case 32:    // Space
                _keyboard = true;
                ActivateFocus();
                break;
            case 37:    // ←
                _keyboard = true;
                ArrowHorizontal(-1);
                break;
            case 39:    // →
                _keyboard = true;
                ArrowHorizontal(1);
                break;
            case 38:    // ↑
                _keyboard = true;
                ArrowVertical(true);
                break;
            case 40:    // ↓
                _keyboard = true;
                ArrowVertical(false);
                break;
            case 33:    // PageUp
                _keyboard = true;
                ScrollBy(-P(ViewportH) * 0.9f);
                break;
            case 34:    // PageDown
                _keyboard = true;
                ScrollBy(P(ViewportH) * 0.9f);
                break;
            case 36:    // Home
                _keyboard = true;
                HomeEnd(true);
                break;
            case 35:    // End
                _keyboard = true;
                HomeEnd(false);
                break;
            default:
                return;
        }
        if (IsValid) Invalidate();
    }

    private List<(FocusKind Kind, int Row)> FocusOrder()
    {
        var list = new List<(FocusKind, int)> { (FocusKind.Tabs, -1) };
        foreach (int r in _focusable) list.Add((FocusKind.Row, r));
        if (_tab != TabAbout) list.Add((FocusKind.Reset, -1));
        list.Add((FocusKind.Ok, -1));
        return list;
    }

    private void MoveFocus(int step)
    {
        var order = FocusOrder();
        if (order.Count == 0) return;
        int cur = -1;
        for (int i = 0; i < order.Count; i++)
        {
            if (order[i].Kind == _focusKind && (_focusKind != FocusKind.Row || order[i].Row == _focusRow)) { cur = i; break; }
        }
        int next = cur < 0
            ? (step > 0 ? 0 : order.Count - 1)
            : ((cur + step) % order.Count + order.Count) % order.Count;
        var item = order[next];
        _focusKind = item.Kind;
        _focusRow = item.Row;
        _focusChip = -1;
        if (item.Kind == FocusKind.Row && item.Row >= 0 && item.Row < _rows.Count)
        {
            var rd = _rows[item.Row].Def;
            if (rd.Kind == Ctl.Chips) _focusChip = Math.Max(0, rd.ChipSel?.Invoke() ?? 0);
            ScrollRowIntoView(item.Row);
        }
    }

    private void ArrowHorizontal(int dir)
    {
        if (_focusKind == FocusKind.Tabs)
        {
            SetTab((_tab + (dir > 0 ? 1 : 2)) % 3);
            _focusKind = FocusKind.Tabs;
            return;
        }
        if (_focusKind != FocusKind.Row || _focusRow < 0 || _focusRow >= _rows.Count) return;
        var rd = _rows[_focusRow].Def;
        if (rd.Kind != Ctl.Chips || rd.Pick is null) return;
        int n = rd.Chips.Length;
        int cur = _focusChip >= 0 ? _focusChip : Math.Max(0, rd.ChipSel?.Invoke() ?? 0);
        int next = Math.Clamp(cur + dir, 0, n - 1);
        _focusChip = next;
        if (next != cur) rd.Pick(next);       // chip 组内 ←→ 切了即生效
    }

    private void ArrowVertical(bool up)
    {
        switch (_focusKind)
        {
            case FocusKind.None:
                _focusKind = FocusKind.Tabs;
                return;
            case FocusKind.Tabs:
                if (up) { _focusKind = FocusKind.Ok; _focusRow = -1; _focusChip = -1; }
                else MoveFocus(1);
                return;
            case FocusKind.Row:
            case FocusKind.Reset:
            case FocusKind.Ok:
                MoveFocus(up ? -1 : 1);
                return;
        }
    }

    private void HomeEnd(bool home)
    {
        if (_focusKind == FocusKind.Row && _focusable.Count > 0)
        {
            _focusRow = home ? _focusable[0] : _focusable[^1];
            var rd = _rows[_focusRow].Def;
            _focusChip = rd.Kind == Ctl.Chips ? Math.Max(0, rd.ChipSel?.Invoke() ?? 0) : -1;
            ScrollRowIntoView(_focusRow);
            return;
        }
        ScrollBy(home ? -1000000f : 1000000f);
    }

    private void ActivateFocus()
    {
        switch (_focusKind)
        {
            case FocusKind.None:
                _focusKind = FocusKind.Tabs;
                return;
            case FocusKind.Tabs:
                return;     // 页签用 ←→ 切，Space/Enter 不做事
            case FocusKind.Reset:
                DoResetDefaults();
                EnsureLayout();
                return;
            case FocusKind.Ok:
                Close();
                return;
            case FocusKind.Row:
                break;
            default:
                return;
        }
        if (_focusRow < 0 || _focusRow >= _rows.Count) return;
        var lay = _rows[_focusRow];
        var rd = lay.Def;
        if (rd.Kind == Ctl.Toggle)
        {
            if (rd.Get is { } get && rd.Set is { } set) set(!get());
        }
        else if (rd.Kind == Ctl.Chips)
        {
            int idx = _focusChip >= 0 ? _focusChip : (rd.ChipSel?.Invoke() ?? -1);
            if (rd.Pick is not null && idx >= 0 && idx < rd.Chips.Length) rd.Pick(idx);
        }
        else if (rd.Kind == Ctl.Font)
        {
            PickFont();
        }
        else if (rd.Kind == Ctl.Action)
        {
            rd.Act?.Invoke();
        }
        EnsureLayout();
    }

    protected override void OnTimer(int id)
    {
        if (id != 1) return;
        bool need = false;
        if (_fbKind != 0 && Environment.TickCount64 >= _fbUntil)
        {
            ClearFeedback();
            need = true;
        }
        // 预览依赖运行态（任务栏开关 / 有没有数据 / 焦点设备形态）：变了就重画
        bool en = _host.WidgetOn(), has = _host.HasData(), grid = _host.Grid();
        if (en != _lastEnabled || has != _lastHasData || grid != _lastGrid)
        {
            _lastEnabled = en;
            _lastHasData = has;
            _lastGrid = grid;
            need = true;
        }
        if (!need) return;
        EnsureLayout();
        if (IsValid) Invalidate();
    }

    // ==================== 绘制 ====================

    protected override void Paint(Graphics g) => Render(g);

    /// <summary>
    /// 唯一的绘制入口（窗口 WM_PAINT 和 --settings-render 都走这里）。
    /// 开头必须把 CompositingQuality / PixelOffsetMode 压回 Default：WinBase 的双缓冲是 HighQuality，
    /// 那会把所有半透明叠色抬亮 10~15%，α 数值全对不上规范。
    /// </summary>
    private void Render(Graphics g)
    {
        g.CompositingQuality = CompositingQuality.Default;
        g.PixelOffsetMode = PixelOffsetMode.Default;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.Default;

        EnsureLayout();

        // L0：竖向渐变底
        var all = new RectangleF(0, 0, P(_w), P(_h));
        using (var bg = new LinearGradientBrush(new PointF(0, 0), new PointF(0, P(_h)), BgTop, BgBottom))
            g.FillRectangle(bg, all);

        DrawRadialGlow(g);
        DrawDots(g);
        DrawHeader(g);
        DrawTabs(g);
        if (ShowPreview) DrawPreview(g);
        DrawContent(g);
        DrawScrollbar(g);
        DrawFooter(g);
    }

    private void DrawRadialGlow(Graphics g)
    {
        // L1：左上角径向微光（圆心 (0,0) 半径 380dip，rgba(34,211,238,0.10) → 透明），一次
        float r = P(380);
        using var path = new GraphicsPath();
        path.AddEllipse(-r, -r, r * 2, r * 2);
        using var br = new PathGradientBrush(path)
        {
            CenterPoint = new PointF(0, 0),
            CenterColor = Color.FromArgb(26, 34, 211, 238),
            SurroundColors = new[] { Color.FromArgb(0, 34, 211, 238) },
        };
        g.FillPath(br, path);
    }

    private void DrawDots(Graphics g)
    {
        // L2：内容区点阵网格（24dip 间距、1×1dip 点、rgba(140,190,235,0.075)），只画 y=100..524
        using var br = new SolidBrush(Color.FromArgb(19, 140, 190, 235));
        float step = P(24), size = Math.Max(1f, P(1));
        float x0 = P(24), x1 = P(_w - 24);
        float y0 = P(100), y1 = P(Math.Min(524, _h - 76));
        for (float y = y0; y <= y1; y += step)
            for (float x = x0; x <= x1; x += step)
                g.FillRectangle(br, x, y, size, size);
    }

    private void DrawHeader(Graphics g)
    {
        // 强调竖条：x24,y19,3×18,r1.5，渐变 #2ADCF3→#0FB6D4 + 外光
        var bar = R(24, 19, 3, 18);
        FillRound(g, RectangleF.Inflate(bar, P(3), P(2)), P(3.2f), Color.FromArgb(24, 34, 211, 238));
        FillRoundGradV(g, bar, P(1.5f), Color.FromArgb(0x2A, 0xDC, 0xF3), Color.FromArgb(0x0F, 0xB6, 0xD4));

        // 标题
        DrawText(g, "设置", _fTitle, Text1, R(35, 16, 240, 24), StringAlignment.Near);

        // 右上关闭 X：命中区 36×36 @(588,10)，两条 1.6dip 圆头 Pen 画矢量叉
        DrawCloseButton(g);

        // 头部底线 y55.5 + 一段 x24..96 白色到青的渐变下划线
        float hy = P(HeaderH - 0.5f);
        using (var pen = new Pen(LineCol, Math.Max(1f, P(1))))
            g.DrawLine(pen, P(24), hy, P(_w - 24), hy);
        using (var lb = new LinearGradientBrush(new PointF(P(24), 0), new PointF(P(96), 0),
                   Accent, Color.FromArgb(0, 34, 211, 238)))
        using (var pen = new Pen(lb, Math.Max(1f, P(1.5f))))
            g.DrawLine(pen, P(24), hy, P(96), hy);
    }

    private void DrawCloseButton(Graphics g)
    {
        var r = CloseRect;
        bool hov = _hover.Kind == HotKind.Close;
        bool prs = _press.Kind == HotKind.Close;
        if (hov || prs)
            FillRound(g, r, P(8), Color.FromArgb(prs ? 26 : 15, 255, 255, 255));
        Color c = hov || prs ? CloseHover : CloseNormal;
        float cx = r.X + r.Width * 0.5f, cy = r.Y + r.Height * 0.5f, a = P(5.5f);
        using var pen = new Pen(c, Math.Max(1.4f, P(1.6f)))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        g.DrawLine(pen, cx - a, cy - a, cx + a, cy + a);
        g.DrawLine(pen, cx - a, cy + a, cx + a, cy - a);
    }

    private void DrawTabs(Graphics g)
    {
        for (int i = 0; i < 3; i++)
        {
            var r = _tabRects[i];
            bool sel = i == _tab;
            bool hov = _hover.Kind == HotKind.Tab && _hover.A == i;
            var font = sel ? _fTabBold : _fTab;
            Color c = sel ? Color.FromArgb(0xF2, 0xFA, 0xFF) : (hov ? ChipTextHover : Text2);
            DrawText(g, TabTitle(i), font, c, r, StringAlignment.Center);

            float tw = Measure(TabTitle(i), font);
            float y = P(TabY + TabH - 3);
            if (sel)
            {
                float w = tw + P(12);
                float x = r.X + (r.Width - w) * 0.5f;
                // 4dip 柔光 + 2dip 渐变指示条
                using (var glow = new SolidBrush(Color.FromArgb(46, 34, 211, 238)))
                    g.FillRectangle(glow, x - P(2), y - P(4), w + P(4), P(4));
                using (var br = new LinearGradientBrush(new PointF(x, 0), new PointF(x + w, 0),
                           Accent, Color.FromArgb(0x12, 0xB5, 0xD6)))
                using (var pen = new Pen(br, Math.Max(1.6f, P(2))))
                    g.DrawLine(pen, x, y, x + w, y);
            }
            else if (hov)
            {
                float w = tw + P(8);
                float x = r.X + (r.Width - w) * 0.5f;
                using var pen = new Pen(Color.FromArgb(89, 34, 211, 238), Math.Max(1f, P(1)));
                g.DrawLine(pen, x, y, x + w, y);
            }
        }
        // 底发丝线 y99.5
        using var hair = new Pen(LineCol, Math.Max(1f, P(1)));
        g.DrawLine(hair, P(24), P(TabY + TabH - 0.5f), P(_w - 24), P(TabY + TabH - 0.5f));
    }

    // ---- 预览卡 ----

    private void DrawPreview(Graphics g)
    {
        var s = _host.S;
        bool enabled = _host.WidgetOn();
        bool hasData = _host.HasData();
        bool grid = _host.Grid();

        var card = PreviewCardRect;
        float rad = P(12);
        FillRound(g, card, rad, CardBg);
        StrokeIn(g, card, rad, CardStroke, Math.Max(1f, P(1)));
        CardTopHighlight(g, card, rad);
        DrawCardBrackets(g, card);

        // 头部带（卡内上 24dip）：状态点 Ø6 圆心 (39,120)；开 = #22D3EE + 柔光，关 = #4E5D6E 无光
        float dx = P(39), dy = P(120);
        if (enabled)
        {
            using (var b1 = new SolidBrush(Color.FromArgb(20, 34, 211, 238)))
                g.FillEllipse(b1, dx - P(6), dy - P(6), P(12), P(12));
            using (var b2 = new SolidBrush(Color.FromArgb(52, 34, 211, 238)))
                g.FillEllipse(b2, dx - P(4.6f), dy - P(4.6f), P(9.2f), P(9.2f));
            using var dot = new SolidBrush(Accent);
            g.FillEllipse(dot, dx - P(3), dy - P(3), P(6), P(6));
        }
        else
        {
            using var dot = new SolidBrush(StatusOff);
            g.FillEllipse(dot, dx - P(3), dy - P(3), P(6), P(6));
        }

        if (!enabled) DrawNotShownPill(g);

        // 舞台（36,132,560×54,r8）
        var stage = StageRect;
        bool light = TaskbarGrid.ResolveLight(s.TaskbarTheme);
        FillRound(g, stage, P(8), light ? StageLight : StageDark);
        StrokeIn(g, stage, P(8), light ? Color.FromArgb(26, 0, 0, 0) : Color.FromArgb(15, 255, 255, 255),
            Math.Max(1f, P(1)));

        var save = g.Save();
        try
        {
            g.SetClip(stage, CombineMode.Intersect);
            g.TranslateTransform(stage.X, stage.Y);
            g.ScaleTransform(Scale, Scale);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            DrawPreviewContent(g, s, enabled, hasData, grid, light);
        }
        finally
        {
            g.Restore(save);
        }
    }

    private void DrawCardBrackets(Graphics g, RectangleF card)
    {
        using var pen = new Pen(Color.FromArgb(115, 34, 211, 238), Math.Max(1f, P(1.5f)))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        float inset = P(10), len = P(6);
        float l = card.Left + inset, t = card.Top + inset, r = card.Right - inset, b = card.Bottom - inset;
        g.DrawLines(pen, new[] { new PointF(l, t + len), new PointF(l, t), new PointF(l + len, t) });
        g.DrawLines(pen, new[] { new PointF(r - len, b), new PointF(r, b), new PointF(r, b - len) });
    }

    private void CardTopHighlight(Graphics g, RectangleF r, float radius)
    {
        using var path = RoundRect(r, radius);
        var st = g.Save();
        try
        {
            g.SetClip(path, CombineMode.Intersect);
            using var br = new LinearGradientBrush(new PointF(r.Left, 0), new PointF(r.Right, 0),
                Color.Transparent, Color.Transparent)
            {
                InterpolationColors = new ColorBlend
                {
                    Colors = new[] { Color.FromArgb(0, 255, 255, 255), Color.FromArgb(14, 255, 255, 255), Color.FromArgb(0, 255, 255, 255) },
                    Positions = new[] { 0f, 0.5f, 1f },
                },
            };
            using var pen = new Pen(br, Math.Max(1f, P(1)));
            g.DrawLine(pen, r.Left + P(12), r.Top + P(0.6f), r.Right - P(12), r.Top + P(0.6f));
        }
        finally { g.Restore(st); }
    }

    private void DrawNotShownPill(Graphics g)
    {
        string text = "未显示";
        float tw = Measure(text, _fMicro);
        float h = P(18), w = tw + P(16);
        float x = P(_w - 44) - w;                // 右沿 596（= 卡右沿 608 − 12），垂直中心 120
        var r = new RectangleF(x, P(120) - h * 0.5f, w, h);
        FillRound(g, r, h * 0.5f, Color.FromArgb(10, 255, 255, 255));
        StrokeIn(g, r, h * 0.5f, Color.FromArgb(26, 255, 255, 255), Math.Max(1f, P(1)));
        DrawText(g, text, _fMicro, TextHead, r, StringAlignment.Center);
    }

    /// <summary>
    /// 预览内容：在「dip 空间」里画（原点 = 舞台左上，1 单位 = 1 dip；调用方已 Translate + Scale）。
    /// 只画当前那一块（分口 2×2 / 总功率 / 单行），不再画网速 / 开始幽灵块。
    /// 三态：enabled && hasData → 固定样例；enabled && !hasData → 空态（--）；!enabled → 仍画样例但压到 60% 不透明度
    /// （叠舞台底色 α0.40 遮罩）+「未显示」胶囊（由调用方画）。
    /// 样例：四口 C1 65.0 / C2 12.4 / C3 0.0 / A 9.8，总功率 87.2（= 四口之和）。
    /// </summary>
    private void DrawPreviewContent(Graphics g, Settings s, bool enabled, bool hasData, bool grid, bool light)
    {
        float sw = _w - 80f;
        const float sh = 54f;
        var place = TaskbarWindow.ParsePlace(s.TaskbarPlace);
        Color overlay = light ? Color.FromArgb(102, 0xED, 0xF1, 0xF5) : Color.FromArgb(102, 0x1B, 0x1F, 0x24);
        string family = ResolveConfiguredFamily(s.TaskbarFontName);
        const float eps = 0.02f;

        if (grid)
        {
            bool total = TaskbarGrid.IsTotalMode(s.TaskbarShowMode);
            if (total)
            {
                // ---- 总功率形态：单行「87.2 W」，字号自动 16 / 12 / 16 / 20（行高 = RowHDip(em)）----
                int em = TaskbarGrid.TotalEmDip(TaskbarGrid.NormalizeTotalFontSize(s.TaskbarTotalFontSizeDip));
                em = TaskbarGrid.FitTotalEmDip(em, sh);
                using var tfont = new Font(family, em, s.TaskbarBold ? FontStyle.Bold : FontStyle.Regular,
                    GraphicsUnit.Pixel);
                using var tfmtMeasure = MakeFmt(StringAlignment.Near, false);
                string template = TaskbarGrid.ValueTemplate(s.TaskbarDecimals, s.TaskbarShowUnit, s.TaskbarSpaceBeforeUnit);
                float tw = g.MeasureString(template, tfont, new PointF(0, 0), tfmtMeasure).Width;
                float bw = Math.Max(40f, (float)Math.Ceiling(tw) + 16f);
                float bh = TaskbarGrid.RowHDip(em);
                float bxT = PreviewBlockX(place, sw, bw, s.TaskbarLeftDip);
                float byT = (sh - bh) * 0.5f;

                string ttext;
                Color tcolor;
                if (enabled && !hasData)
                {
                    ttext = "--";
                    tcolor = TaskbarGrid.EmptyColor(light, s.TaskbarTotalColorMode);
                }
                else
                {
                    ttext = TaskbarGrid.FormatWatts(87.2, s.TaskbarDecimals, s.TaskbarShowUnit, s.TaskbarSpaceBeforeUnit);
                    tcolor = TaskbarGrid.TotalColor(87.2, light, s.TaskbarTotalColorMode);
                }
                using var brT = new SolidBrush(tcolor);
                using var fmtT = MakeFmt(StringAlignment.Center, false);
                g.DrawString(ttext, tfont, brT, new RectangleF(bxT, byT, bw, bh), fmtT);
                if (place == TaskbarPlace.Custom) DrawCustomTick(g, bxT, byT + bh, sh);
                if (!enabled) FillRound(g, new RectangleF(bxT - 6, byT - 3, bw + 12, bh + 6), 8, overlay);
                return;
            }

            // ---- 分口 2×2 形态 ----
            int emG = TaskbarGrid.FitEmDip(TaskbarGrid.WantedEmDip(s.TaskbarFontSizeDip, 48, 1.0), 48, 1.0);
            var cells = enabled && !hasData
                ? TaskbarGrid.BlankCells(light, s.TaskbarColorMode)
                : TaskbarGrid.BuildCells(SampleSnapshot(), DateTime.UtcNow, s, light);

            using var font = new Font(family, emG, s.TaskbarBold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            using var fmtLabel = MakeFmt(StringAlignment.Far, false);
            using var fmtValue = MakeFmt(StringAlignment.Near, false);
            int valueBox = (int)Math.Ceiling(g.MeasureString(
                TaskbarGrid.ValueTemplate(s.TaskbarDecimals, s.TaskbarShowUnit, s.TaskbarSpaceBeforeUnit),
                font, new PointF(0, 0), fmtValue).Width - eps);
            int labelBox = 0, labelGap = 0;
            if (s.TaskbarShowLabels)
            {
                foreach (var n in Snapshot.PortNames)
                {
                    int nw = (int)Math.Ceiling(g.MeasureString(n + ":", font, new PointF(0, 0), fmtLabel).Width - eps);
                    if (nw > labelBox) labelBox = nw;
                }
                int spaceW = (int)Math.Ceiling(g.MeasureString(" ", font, new PointF(0, 0), fmtValue).Width - eps);
                labelGap = Math.Max(TaskbarGrid.LabelGapDip, spaceW);
                if (labelGap < 1) labelGap = 1;
            }
            if (valueBox < 1) valueBox = emG;
            if (s.TaskbarShowLabels && labelBox < 1) labelBox = emG;

            int rowH = TaskbarGrid.RowHDip(emG);
            int wantGap = TaskbarGrid.NormalizeRowGap(s.TaskbarRowGapDip);
            int rowGap = TaskbarGrid.FitRowGapDip(wantGap, sh, emG, TaskbarGrid.IsManualEm(s.TaskbarFontSizeDip), out _);
            int colGap = TaskbarGrid.NormalizeColGap(s.TaskbarColGapDip);
            int padX = TaskbarGrid.PadXDip;
            int cellW = labelBox + labelGap + valueBox;
            float gridW = 2 * cellW + colGap + 2 * padX;
            float gridH = 2 * rowH + rowGap;

            float bx = PreviewBlockX(place, sw, gridW, s.TaskbarLeftDip);
            float by = (sh - gridH) * 0.5f;

            for (int i = 0; i < TaskbarGrid.CellCount; i++)
            {
                int row = i / 2, col = i % 2;
                float cx = bx + padX + col * (cellW + colGap);
                float cy = by + row * (rowH + rowGap);
                var cell = cells[i];
                using var br = new SolidBrush(cell.Color);
                if (s.TaskbarShowLabels && labelBox > 0 && cell.Label is { Length: > 0 })
                    g.DrawString(cell.Label + ":", font, br, new RectangleF(cx, cy - 1, labelBox, rowH + 2), fmtLabel);
                string value = string.IsNullOrEmpty(cell.Text) ? "--" : cell.Text;
                g.DrawString(value, font, br, new RectangleF(cx + labelBox + labelGap, cy - 1, valueBox, rowH + 2), fmtValue);
            }
            if (place == TaskbarPlace.Custom) DrawCustomTick(g, bx, by + gridH, sh);
            if (!enabled) FillRound(g, new RectangleF(bx - 6, by - 3, gridW + 12, gridH + 6), 8, overlay);
            return;
        }

        // ---- 单行形态（非 AP01）----
        int widthDip = TaskbarWindow.ClampWidth(s.TaskbarWidthDip);
        // 字号走真实现的同一条公式（11.0 × WidthDip / 84 磅），不查「小 / 中 / 大」表
        double fontPt = TaskbarWindow.BaseFontPt * widthDip / TaskbarWindow.BaseWidthDip;
        double emDip = fontPt * 96.0 / 72.0;
        float blockW = widthDip;
        float blockH = (float)Math.Clamp(Math.Round(emDip) + 16, 36, 46);
        float bx1 = PreviewBlockX(place, sw, blockW, s.TaskbarLeftDip);
        float by1 = (sh - blockH) * 0.5f;

        var block = new RectangleF(bx1, by1, blockW, blockH);
        FillRound(g, block, 8, light ? Color.FromArgb(13, 0, 0, 0) : Color.FromArgb(16, 255, 255, 255));
        StrokeRound(g, RectangleF.Inflate(block, -0.5f, -0.5f), 8,
            light ? Color.FromArgb(30, 0, 0, 0) : Color.FromArgb(31, 255, 255, 255), 1f);

        bool blank = enabled && !hasData;
        string text = blank ? "--" : WidgetLabel.Compose(new[] { (true, 65.0) }, out _);
        Color ink = blank ? WattStyle.Dim : WattStyle.Total(65.0);
        using (var font = new Font(family, (float)fontPt, s.TaskbarBold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point))
        using (var br = new SolidBrush(ink))
        using (var fmt = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap,
        })
        {
            g.DrawString(text, font, br, block, fmt);
        }
        if (place == TaskbarPlace.Custom) DrawCustomTick(g, bx1, by1 + blockH, sh);
        if (!enabled) FillRound(g, block, 8, overlay);
    }

    private static void DrawCustomTick(Graphics g, float x, float blockBottom, float stageH)
    {
        // 自定义档：块底下方 1×12dip 的强调刻度线（#22D3EE α0.8）
        float ty = Math.Min(blockBottom + 2f, stageH - 12f - 1f);
        if (ty < blockBottom) ty = Math.Max(0f, stageH - 12f - 1f);
        using var br = new SolidBrush(Color.FromArgb(204, 34, 211, 238));
        g.FillRectangle(br, x, ty, 1f, 12f);
    }

    /// <summary>
    /// 块的横向位置（dip，相对舞台左沿）—— 分口 / 总功率 / 单行共用同一套四档规则：
    /// 自动 x=16；居中 (舞台宽 − 块宽)/2；托盘左 = 舞台宽 − 16 − 块宽；自定义 = clamp(TaskbarLeftDip, 8, 舞台宽 − 块宽 − 8)。
    /// </summary>
    private static float PreviewBlockX(TaskbarPlace place, float stageW, float blockW, double leftDip)
    {
        switch (place)
        {
            case TaskbarPlace.Center:
                return (stageW - blockW) * 0.5f;
            case TaskbarPlace.Right:
                return stageW - 16 - blockW;
            case TaskbarPlace.Custom:
                return Math.Clamp((float)leftDip, 8f, Math.Max(8f, stageW - blockW - 8f));
            default: // Auto
                return 16f;
        }
    }

    private static Snapshot SampleSnapshot()
    {
        var now = DateTime.UtcNow;
        var s = new Snapshot { Connected = true, At = now, Status = "已连接" };
        double[] w = { 65.0, 12.4, 0.0, 9.8 };
        for (int i = 0; i < TaskbarGrid.CellCount; i++)
        {
            var p = s.Ports[i];
            p.HasData = true;
            p.Enabled = true;
            p.Idle = w[i] <= 0.0;
            p.Watts = w[i];
            p.Volts = 20.0;
            p.Amps = w[i] / 20.0;
            p.State = 0x01;
            p.Code = 0;
        }
        return s;
    }

    /// <summary>预览里画字体名称 / 数值用的字体族：跟 TaskbarWindow.CandidateFamilies 同一条回退链。</summary>
    private static string ResolveConfiguredFamily(string? configured)
    {
        var norm = Settings.NormalizeTaskbarFontName(configured);
        if (norm.Length > 0)
        {
            try { using var ff = new FontFamily(norm); return norm; }
            catch { /* 用户选了系统里没有的字体，回退 */ }
        }
        return ResolveFirstFamily("微软雅黑", "Microsoft YaHei", "Segoe UI", "Microsoft YaHei UI");
    }

    // ---- 内容区（卡片 + 行）----

    private void DrawContent(Graphics g)
    {
        var vp = ViewportRect;
        if (vp.Height <= 1) return;
        var st = g.Save();
        try
        {
            g.SetClip(vp, CombineMode.Intersect);
            foreach (var card in _cards)
            {
                if (card.Bottom <= vp.Top || card.Top >= vp.Bottom) continue;
                DrawCard(g, card);
            }
            foreach (var lay in _rows)
            {
                if (lay.Y + lay.H <= vp.Top || lay.Y >= vp.Bottom) continue;
                DrawRow(g, lay);
            }
        }
        finally { g.Restore(st); }
    }

    private void DrawCard(Graphics g, CardLay card)
    {
        var r = new RectangleF(P(CardX), card.Top, P(CardW), card.Bottom - card.Top);
        float rad = P(12);
        FillRound(g, r, rad, CardBg);
        StrokeIn(g, r, rad, CardStroke, Math.Max(1f, P(1)));
        CardTopHighlight(g, r, rad);

        // 分组标题：3×11 强调条 + 10.5 Bold #8FA6BC（不加全大写 / 不加字距）
        float headH = P(GroupHeadH);
        var bar = new RectangleF(P(38), card.Top + (headH - P(11)) * 0.5f, P(3), P(11));
        FillRoundGradV(g, bar, P(1.5f), Color.FromArgb(0x2A, 0xDC, 0xF3), Color.FromArgb(0x0F, 0xB6, 0xD4));
        DrawText(g, card.Title, _fHead, TextHead, new RectangleF(P(48), card.Top, P(240), headH), StringAlignment.Near);
    }

    private void DrawRow(Graphics g, RowLay lay)
    {
        var rd = lay.Def;
        bool rowHover = (rd.Kind == Ctl.Toggle && _hover.Kind == HotKind.Toggle && _hover.A == lay.Index)
                        || (rd.Kind == Ctl.Action && _hover.Kind == HotKind.Action && _hover.A == lay.Index);
        bool rowPress = (rd.Kind == Ctl.Toggle && _press.Kind == HotKind.Toggle && _press.A == lay.Index)
                        || (rd.Kind == Ctl.Action && _press.Kind == HotKind.Action && _press.A == lay.Index);

        if (rowHover || rowPress)
            FillRound(g, new RectangleF(lay.RowRect.X + P(8), lay.Y + P(2), lay.RowRect.Width - P(16), lay.H - P(4)),
                P(8), Color.FromArgb(rowPress ? 10 : 9, 255, 255, 255));

        // 行标签（超长省略）
        float labelRight;
        switch (rd.Kind)
        {
            case Ctl.Chips: labelRight = lay.Chips.Length > 0 ? lay.Chips[0].X : P(CtrlRight); break;
            case Ctl.Font: labelRight = lay.FontRect.X; break;
            case Ctl.Action:
            {
                string val = rd.Val?.Invoke() ?? "";
                labelRight = P(CtrlRight) - P(24) - (val.Length > 0 ? Measure(val, _fSmall) + P(10) : 0);
                break;
            }
            case Ctl.Value: labelRight = P(CtrlRight) - P(130); break;
            default: labelRight = P(CtrlRight) - P(60); break;
        }
        DrawText(g, rd.Label, _fLabel, TextLabel,
            new RectangleF(P(38), lay.Y, Math.Max(P(40), labelRight - P(38) - P(12)), lay.H),
            StringAlignment.Near, true);

        switch (rd.Kind)
        {
            case Ctl.Toggle:
                DrawToggle(g, lay.ToggleRect, rd.Get?.Invoke() ?? false, rowHover, rowPress);
                break;
            case Ctl.Chips:
            {
                int sel = rd.ChipSel?.Invoke() ?? -1;
                for (int i = 0; i < lay.Chips.Length; i++)
                {
                    bool hov = _hover.Kind == HotKind.Chip && _hover.A == lay.Index && _hover.B == i;
                    bool prs = _press.Kind == HotKind.Chip && _press.A == lay.Index && _press.B == i;
                    bool warn = rd.ChipWarn?.Invoke(i) ?? false;
                    DrawChip(g, lay.Chips[i], rd.Chips[i], i == sel, hov, prs, warn);
                }
                break;
            }
            case Ctl.Font:
                DrawFontButton(g, lay);
                break;
            case Ctl.Action:
            {
                string val = rd.Val?.Invoke() ?? "";
                if (val.Length > 0)
                {
                    float vw = Measure(val, _fSmall);
                    DrawText(g, val, _fSmall, Text2,
                        new RectangleF(P(CtrlRight) - P(24) - vw - P(2), lay.Y, vw + P(4), lay.H), StringAlignment.Far);
                }
                float cx = P(CtrlRight) - P(3), cy = lay.Y + lay.H * 0.5f;
                using var pen = new Pen(rowHover ? Accent : Text2, Math.Max(1.2f, P(1.4f)))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round,
                };
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - P(3), cy - P(4.5f)), new PointF(cx + P(1), cy), new PointF(cx - P(3), cy + P(4.5f)),
                });
                break;
            }
            case Ctl.Value:
            {
                string val = rd.Val?.Invoke() ?? "";
                if (val.Length > 0)
                    DrawText(g, val, _fSmall, Text2,
                        new RectangleF(P(CtrlRight) - P(130), lay.Y, P(130), lay.H), StringAlignment.Far);
                break;
            }
        }

        // 同卡行间细分隔线（内缩 14）
        bool lastInCard = true;
        foreach (var card in _cards)
            if (lay.Index >= card.FirstRow && lay.Index < card.LastRow) { lastInCard = false; break; }
        if (!lastInCard)
        {
            using var sep = new Pen(Color.FromArgb(11, 255, 255, 255), Math.Max(1f, P(1)));
            g.DrawLine(sep, P(CardX + 14), lay.Y + lay.H, P(CardRight - 14), lay.Y + lay.H);
        }

        // 焦点环（仅键盘操作后显示）
        if (_keyboard && _focusKind == FocusKind.Row && _focusRow == lay.Index)
        {
            RectangleF fr;
            float rad;
            switch (rd.Kind)
            {
                case Ctl.Chips:
                    fr = _focusChip >= 0 && _focusChip < lay.Chips.Length ? lay.Chips[_focusChip] : lay.ChipsRect;
                    rad = P(8);
                    break;
                case Ctl.Font:
                    fr = lay.FontRect;
                    rad = P(8);
                    break;
                default:
                    fr = new RectangleF(lay.RowRect.X + P(8), lay.Y + P(3), lay.RowRect.Width - P(16), lay.H - P(6));
                    rad = P(10);
                    break;
            }
            FocusRing(g, fr, rad);
        }
    }

    private void DrawToggle(Graphics g, RectangleF r, bool on, bool hov, bool prs)
    {
        float rad = r.Height * 0.5f;
        if (on)
        {
            using var path = RoundRect(r, rad);
            Color a = prs ? Color.FromArgb(0x14, 0xB7, 0xD4) : hov ? Color.FromArgb(0x3F, 0xE6, 0xFA) : ToggleOnA;
            Color b = prs ? Color.FromArgb(0x0E, 0x9D, 0xBA) : hov ? Color.FromArgb(0x1F, 0xC0, 0xDC) : ToggleOnB;
            using var br = new LinearGradientBrush(new PointF(r.Left, 0), new PointF(r.Right, 0), a, b);
            g.FillPath(br, path);
        }
        else
        {
            FillRound(g, r, rad, hov || prs ? Color.FromArgb(0x28, 0x39, 0x4B) : ToggleOffBg);
            StrokeIn(g, r, rad, hov || prs ? CtrlStrokeHover : ToggleOffStroke, Math.Max(1f, P(1)));
        }

        float kd = P(18);
        float kx = on ? r.Right - P(3) - kd : r.Left + P(3);
        var knob = new RectangleF(kx, r.Y + (r.Height - kd) * 0.5f, kd, kd);
        if (on)
        {
            using var glow = new SolidBrush(Color.FromArgb(51, 34, 211, 238));
            g.FillEllipse(glow, RectangleF.Inflate(knob, P(2.4f), P(2.4f)));
        }
        using var kb = new SolidBrush(on ? ToggleOnKnob : ToggleOffKnob);
        g.FillEllipse(kb, knob);
    }

    private void DrawChip(Graphics g, RectangleF r, string text, bool sel, bool hov, bool prs, bool warn = false)
    {
        float rad = P(8);
        if (sel)
        {
            // 选中四重编码：渐变底 + 1dip 描边 + 粗体亮字 + 底边 2dip 亮条（色弱也能判）；
            // 收敛警示（行间距被任务栏高度压小）时描边与亮条换成警示黄，其余不动。
            Color line = warn ? WarnCol : Accent;
            Color bar = warn ? WarnCol : AccentHi;
            StrokeRound(g, RectangleF.Inflate(r, P(2.6f), P(2.6f)), rad + P(2.6f),
                Color.FromArgb(warn ? 36 : 36, line.R, line.G, line.B), Math.Max(1f, P(2.2f)));
            StrokeRound(g, RectangleF.Inflate(r, P(4.6f), P(4.6f)), rad + P(4.6f),
                Color.FromArgb(15, line.R, line.G, line.B), Math.Max(1f, P(2.2f)));
            FillRoundGradH(g, r, rad, SelGradA, SelGradB);
            StrokeIn(g, r, rad, line, Math.Max(1f, P(1)));
            var rb = new RectangleF(r.X + P(6), r.Bottom - P(5), r.Width - P(12), P(2));
            FillRound(g, rb, P(1), bar);
            DrawText(g, text, _fChipBold, ChipTextSel, r, StringAlignment.Center);
            return;
        }
        FillRound(g, r, rad, prs ? CtrlBgPress : hov ? CtrlBgHover : CtrlBg);
        StrokeIn(g, r, rad, prs ? Color.FromArgb(153, 34, 211, 238) : hov ? CtrlStrokeHover : CtrlStroke,
            Math.Max(1f, P(1)));
        DrawText(g, text, _fChip, hov ? ChipTextHover : ChipText, r, StringAlignment.Center);
    }

    private void DrawFontButton(Graphics g, RowLay lay)
    {
        var r = lay.FontRect;
        bool hov = _hover.Kind == HotKind.Font && _hover.A == lay.Index;
        bool prs = _press.Kind == HotKind.Font && _press.A == lay.Index;
        float rad = P(8);
        FillRound(g, r, rad, prs ? CtrlBgPress : hov ? CtrlBgHover : CtrlBg);
        StrokeIn(g, r, rad, prs ? Color.FromArgb(153, 34, 211, 238) : hov ? CtrlStrokeHover : CtrlStroke,
            Math.Max(1f, P(1)));

        // 文字用「该字体族 + 当前加粗」实时画，选中的效果就是真实效果
        string shown = TaskbarGrid.FontDisplayName(_host.S.TaskbarFontName);
        string fam = ResolveConfiguredFamily(_host.S.TaskbarFontName);
        using (var pf = new Font(fam, Math.Max(1f, P(12)), _host.S.TaskbarBold ? FontStyle.Bold : FontStyle.Regular,
                   GraphicsUnit.Pixel))
            DrawText(g, shown, pf, TextLabel,
                new RectangleF(r.X + P(12), r.Y, r.Width - P(12) - P(30), r.Height), StringAlignment.Near, true);

        // 右侧矢量下箭头
        float ax = r.Right - P(18), ay = r.Y + r.Height * 0.5f;
        using var pen = new Pen(hov || prs ? Accent : TextHead, Math.Max(1.2f, P(1.4f)))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        g.DrawLines(pen, new[]
        {
            new PointF(ax - P(4), ay - P(2)), new PointF(ax, ay + P(2.5f)), new PointF(ax + P(4), ay - P(2)),
        });

        if (_keyboard && _focusKind == FocusKind.Row && _focusRow == lay.Index) FocusRing(g, r, P(8));
    }

    private void FocusRing(Graphics g, RectangleF r, float rad)
    {
        // 三层：rect+1 隔离带 → rect+3 主环（2dip 青）→ rect+4.5 柔光
        StrokeRound(g, RectangleF.Inflate(r, P(1), P(1)), rad + P(1), Color.FromArgb(230, 4, 20, 26), Math.Max(1f, P(1)));
        StrokeRound(g, RectangleF.Inflate(r, P(3), P(3)), rad + P(3), Accent, Math.Max(2f, P(2)));
        StrokeRound(g, RectangleF.Inflate(r, P(4.5f), P(4.5f)), rad + P(4.5f),
            Color.FromArgb(64, 34, 211, 238), Math.Max(1f, P(1)));
    }

    private void DrawScrollbar(Graphics g)
    {
        if (_maxScroll <= 0.5f) return;
        var track = TrackRect;
        bool hot = _hover.Kind == HotKind.Scroll || _dragScroll;
        if (hot) FillRound(g, track, P(3), Color.FromArgb(8, 255, 255, 255));
        var thumb = ThumbRect();
        if (thumb.IsEmpty) return;
        Color c = _dragScroll ? Color.FromArgb(140, 34, 211, 238)
            : hot ? Color.FromArgb(97, 34, 211, 238)
            : Color.FromArgb(56, 34, 211, 238);
        FillRound(g, thumb, P(3), c);
    }

    private void DrawFooter(Graphics g)
    {
        using (var pen = new Pen(LineCol, Math.Max(1f, P(1))))
            g.DrawLine(pen, P(24), P(DividerY), P(_w - 24), P(DividerY));

        // 「恢复默认」安静危险态（仅任务栏 / 通用页签）
        if (_tab != TabAbout)
        {
            var r = ResetRect;
            bool hov = _hover.Kind == HotKind.Reset;
            bool prs = _press.Kind == HotKind.Reset;
            float rad = P(10);
            if (hov || prs) FillRound(g, r, rad, Color.FromArgb(prs ? 46 : 26, 251, 191, 36));
            StrokeIn(g, r, rad, prs ? Color.FromArgb(140, 251, 191, 36) : hov ? Color.FromArgb(140, 251, 191, 36) : CardStroke,
                Math.Max(1f, P(1)));
            DrawText(g, "恢复默认", _fBtn, hov || prs ? WarnCol : TextHead, r, StringAlignment.Center);
            if (_keyboard && _focusKind == FocusKind.Reset) FocusRing(g, r, P(10));
        }

        // 「关闭」主按钮
        {
            var r = OkRect;
            bool hov = _hover.Kind == HotKind.Ok;
            bool prs = _press.Kind == HotKind.Ok;
            float rad = P(10);
            StrokeRound(g, RectangleF.Inflate(r, P(2), P(3)), rad + P(3), Color.FromArgb(28, 34, 211, 238), Math.Max(1f, P(2)));
            Color a = prs ? Color.FromArgb(0x14, 0xA9, 0xC6) : hov ? Color.FromArgb(0x55, 0xE6, 0xF8) : Color.FromArgb(0x2A, 0xDC, 0xF3);
            Color b = prs ? Color.FromArgb(0x0E, 0x8C, 0xA8) : hov ? Color.FromArgb(0x1C, 0xC6, 0xE2) : Color.FromArgb(0x12, 0xB7, 0xD6);
            FillRoundGradV(g, r, rad, a, b);
            DrawText(g, "关闭", _fBtnBold, OnAccent, r, StringAlignment.Center);
            if (_keyboard && _focusKind == FocusKind.Ok) FocusRing(g, r, P(10));
        }

        DrawFeedback(g);
    }

    private void DrawFeedback(Graphics g)
    {
        if (!_fbVisible) return;
        bool bad = _fbKind == 2;
        FillRound(g, _fbBar, P(1.5f), bad ? BadCol : OkCol);
        DrawText(g, _feedback, _fSmall, bad ? BadCol : FbOkText, _fbText, StringAlignment.Near);
        if (!_undoVisible) return;

        bool hov = _hover.Kind == HotKind.Undo;
        bool prs = _press.Kind == HotKind.Undo;
        if (hov || prs) FillRound(g, _undoRect, P(6), Color.FromArgb(prs ? 41 : 26, 34, 211, 238));
        Color lc = prs ? AccentPress : hov ? AccentHi : Accent;
        DrawText(g, "撤销", _fUndo, lc, _undoTextRect, StringAlignment.Near);
        float uw = Measure("撤销", _fUndo);
        float uy = _undoTextRect.Y + _undoTextRect.Height * 0.5f + P(8.5f);
        using var pen = new Pen(Color.FromArgb(hov || prs ? 230 : 128, lc.R, lc.G, lc.B), Math.Max(1f, P(1)));
        g.DrawLine(pen, _undoTextRect.X, uy, _undoTextRect.X + uw, uy);
    }

    // ---- 绘制小工具 ----

    private static void StrokeIn(Graphics g, RectangleF r, float radius, Color c, float w)
    {
        var rr = RectangleF.Inflate(r, -w * 0.5f, -w * 0.5f);
        StrokeRound(g, rr, Math.Max(0.5f, radius - w * 0.5f), c, w);
    }

    private static void FillRoundGradV(Graphics g, RectangleF r, float radius, Color top, Color bottom)
    {
        using var path = RoundRect(r, radius);
        using var br = new LinearGradientBrush(new PointF(r.X, r.Top), new PointF(r.X, r.Bottom), top, bottom);
        g.FillPath(br, path);
    }

    private static void FillRoundGradH(Graphics g, RectangleF r, float radius, Color left, Color right)
    {
        using var path = RoundRect(r, radius);
        using var br = new LinearGradientBrush(new PointF(r.Left, r.Y), new PointF(r.Right, r.Y), left, right);
        g.FillPath(br, path);
    }

    // ==================== 离线渲染（--settings-render） ====================

    /// <summary>
    /// --multi-selftest 用：任务栏（分口 13 行 / 总功率 10 行 / 单行 4 行）/ 通用 / 关于 各有多少行。
    /// 不建可见窗口 —— 走 headless 构造 + 同一套 BuildGroups / EnsureLayout。
    /// </summary>
    internal static int[] RowCountsForTest()
    {
        int Count(bool grid, int tab, string mode = "grid", bool enabled = true)
        {
            using var w = new TaskbarSettingsWindow(
                SettingsHost.ForRender(grid, enabled: enabled, hasData: true, showMode: mode), tab, 1f);
            return w.CountRows();
        }
        return new[]
        {
            Count(true, TabTaskbar),             // 分口 13
            Count(true, TabTaskbar, "total"),    // 总功率 10
            Count(false, TabTaskbar),            // 单行 4
            Count(true, TabGeneral),             // 通用 7
            Count(true, TabAbout),               // 关于 6
        };
    }

    private int CountRows()
    {
        int n = 0;
        foreach (var g in _groups) n += g.Rows.Count;
        return n;
    }

    /// <summary>
    /// 离线把几个页签 / 状态画成 PNG 供视觉验收：不建可见窗口、不弹托盘、不读不写 settings.json。
    /// 输出：settings_taskbar.png（分口 13 行）· settings_taskbar_total.png（总功率 10 行）
    /// · settings_taskbar_single.png（单行 4 行）· settings_taskbar_off.png（未显示状态）
    /// · settings_general.png · settings_about.png。Scale = 1.5 → 960×900。
    /// </summary>
    internal static int RenderAll(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            const float scale = 1.5f;
            var list = new List<string>();

            using (var w = new TaskbarSettingsWindow(
                       SettingsHost.ForRender(grid: true, enabled: true, hasData: true), TabTaskbar, scale))
                list.Add(w.RenderToPng(Path.Combine(dir, "settings_taskbar.png")));
            using (var w = new TaskbarSettingsWindow(
                       SettingsHost.ForRender(grid: true, enabled: true, hasData: true, showMode: "total"), TabTaskbar, scale))
                list.Add(w.RenderToPng(Path.Combine(dir, "settings_taskbar_total.png")));
            using (var w = new TaskbarSettingsWindow(
                       SettingsHost.ForRender(grid: false, enabled: true, hasData: true), TabTaskbar, scale))
                list.Add(w.RenderToPng(Path.Combine(dir, "settings_taskbar_single.png")));
            using (var w = new TaskbarSettingsWindow(
                       SettingsHost.ForRender(grid: true, enabled: false, hasData: true), TabTaskbar, scale))
                list.Add(w.RenderToPng(Path.Combine(dir, "settings_taskbar_off.png")));
            using (var w = new TaskbarSettingsWindow(
                       SettingsHost.ForRender(grid: true, enabled: true, hasData: true), TabGeneral, scale))
                list.Add(w.RenderToPng(Path.Combine(dir, "settings_general.png")));
            using (var w = new TaskbarSettingsWindow(
                       SettingsHost.ForRender(grid: true, enabled: true, hasData: true), TabAbout, scale))
                list.Add(w.RenderToPng(Path.Combine(dir, "settings_about.png")));

            foreach (var p in list) LogSink.Write("[settings-render] " + p);
            return 0;
        }
        catch (Exception ex)
        {
            LogSink.Write("[settings-render] 失败: " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
    }

    private string RenderToPng(string path)
    {
        int w = Math.Max(1, (int)Math.Ceiling(P(_w)));
        int h = Math.Max(1, (int)Math.Ceiling(P(_h)));
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            using (var clip = RoundRect(new RectangleF(0, 0, w, h), P(16)))
            {
                g.SetClip(clip);
                Render(g);
            }
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        File.WriteAllBytes(path, ms.ToArray());
        LogSink.Write("[settings-render] " + path + " (" + w + "×" + h + ")");
        return path;
    }
}
