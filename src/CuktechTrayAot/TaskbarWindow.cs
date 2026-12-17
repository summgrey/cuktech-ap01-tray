using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;

namespace CuktechTray;

/// <summary>任务栏数字的摆位方式。0.5.4 起由菜单直接选，不再只能靠拖。</summary>
internal enum TaskbarPlace { Auto, Center, Right, Custom }

/// <summary>
/// 任务栏里那一小块功率文字（NativeAOT 版）。
///
/// 窗口是 WS_EX_LAYERED，每帧把一张 32 位 ARGB 位图交给 UpdateLayeredWindow，背景 alpha 全 0 ——
/// 任务栏上只剩一行抗锯齿的数字，没有底色方块，也不会留残影。窗口 IsParent 到 Shell_TrayWnd，
/// 任务栏移到哪它跟到哪。
///
/// 0.5.4（issue #7「无法调到右边显示」）：
///   1. 位置四档：auto（开始按钮左边）/ center（屏幕正中）/ right（靠托盘左边）/ custom（自定义左边距）；
///   2. 大小四档：小 / 中 / 大 / 自定义宽度，字号跟着宽度走；
///   3. 每次重排都把窗口提到兄弟窗口最前 —— 以前挂上去之后再没动过 z 序，
///      拖到托盘区会被 TrayNotifyWnd 整块盖住，看着就是「挪不过去」；
///   4. 捕获被抢走时（WM_CAPTURECHANGED）收尾，不再卡在「拖动中」.
/// </summary>
internal sealed class TaskbarWindow : WinBase
{
    internal const int BaseWidthDip = 84;
    internal const double BaseFontPt = 11.0;
    internal const int MinWidthDip = 56;
    internal const int MaxWidthDip = 160;
    /// <summary>回退到托盘左边 / 任务栏右端 / 自动摆位时与参照物的间距（dip）。</summary>
    private const int GapDip = 8;
    /// <summary>
    /// Right 档命中 TrafficMonitor 时与网速窗的间距（dip）：0 = 窗口左沿直接贴 tmLeft。
    /// 网速窗自带约 9 dip 内边距，块内列距也是 8 dip，贴紧了字距才跟网速窗同节奏。
    /// </summary>
    private const int TmGapDip = 0;

    /// <summary>拖动判定阈值（dip）：4 dip 太容易把单击误判成拖动，网格文字更宽，抬到 6 dip。</summary>
    private const int DragThreshold = 6;
    private const int TickMs = 500;
    private static readonly UIntPtr TimerId = new(1);

    /// <summary>TrafficMonitor 挂在任务栏里的窗口类名（标题就是这个名字）。每次重排现找，不缓存句柄。</summary>
    private const string TrafficMonitorClass = "TrafficMonitorTaskbarWindow";

    private readonly Settings _settings;
    private readonly Action _onOpen;

    /// <summary>主题变成深/浅时通知外面重算四口颜色（TrayApp 传 RefreshShell）；为空就自己重画。</summary>
    private readonly Action? _onThemeChanged;

    /// <summary>右键点了任务栏功率块（AP01 两态均适用）：TrayApp 接过去切 分口 2×2 ↔ 总功率。legacy 单行不触发。</summary>
    private readonly Action? _onRightClick;

    /// <summary>当前显示的那串字（单台是「32.2W」，多台是「20.1/32.2W」）——单行形态用。</summary>
    private string _text = "--";
    private Color _color = WattStyle.Dim;
    private IntPtr _parent = IntPtr.Zero;
    private int _lastDockError;
    private int _failStreak;
    private DateTime _nextRetry = DateTime.MinValue;

    private double _scale = 1.0;
    private bool _dragging;
    private bool _dragMoved;
    private int _dragCursorX;
    private int _dragOriginX;
    private Font? _font;

    // ---- 四口网格形态（AP01）----
    /// <summary>true = 2×2 四口网格；false = 原来那一行总功率。</summary>
    private bool _grid;
    private readonly TaskbarGrid.GridCell[] _cells = new TaskbarGrid.GridCell[TaskbarGrid.CellCount];
    private Font? _valueFont;
    private Font? _labelFont;
    private string _fontKey = "";
    /// <summary>实际解析到的字体族名（用户选的字体缺失时是回退项，供状态行如实显示）。</summary>
    private string _resolvedFamily = "";
    private GridMetrics? _metrics;
    private string _metricsKey = "";

    // ---- 总功率形态（AP01 + TaskbarShowMode = total）----
    /// <summary>当前那串总功率文字与颜色（TrayApp 每秒算好喂进来）。</summary>
    private string _totalText = "--";
    private Color _totalColor = WattStyle.Dim;
    /// <summary>总功率单行的测量缓存（字号 / 行高 / 窗口宽）。</summary>
    private TotalMetrics _totalMetrics;
    private string _totalKey = "";

    /// <summary>布局/设置版本：变了必须重画（哪怕四格文字没变）。</summary>
    private int _layoutRev;

    /// <summary>上一次真正画出去时的布局版本与形态。</summary>
    private int _drawnRev = -1;
    private bool _drawnGrid;
    private bool _drawnTotal;
    private bool _themeLight;
    private bool _tmFound;
    private bool _trayFound;

    // 行间距收敛记录（日志 / 设置窗判定用）
    private int _rowGapWant, _rowGapGot;
    private bool _rowGapClamped;

    /// <summary>「网格默认位置 → Right」这条迁移只在首次进入网格形态时替用户落一次盘；
    /// 之后用户在菜单里主动选「自动」就不该再被掰回 Right。</summary>
    private bool _gridDefaultChecked;

    internal TaskbarWindow(Settings settings, Action onOpen, bool gridMode = false, Action? onThemeChanged = null,
        Action? onRightClick = null)
    {
        _settings = settings;
        _onOpen = onOpen;
        _grid = gridMode;
        _onThemeChanged = onThemeChanged;
        _onRightClick = onRightClick;
        _themeLight = TaskbarGrid.ResolveLight(settings.TaskbarTheme);
        for (int i = 0; i < _cells.Length; i++)
            _cells[i] = new TaskbarGrid.GridCell(Snapshot.PortNames[i], "--",
                TaskbarGrid.EmptyColor(_themeLight, settings.TaskbarColorMode), true);

        // AP01 网格默认贴在 TrafficMonitor 左边（用户拖过 / 自己选过位置就不动）
        ApplyGridDefaultPlace();

        int w = (int)Math.Round(WidthDip * 1.25);
        CreateWin(Math.Max(60, w), 60,
            Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_LAYERED,
            Native.WS_POPUP, IntPtr.Zero, "taskbar");
        if (!IsValid)
        {
            LogSink.Write("[taskbar] 建窗失败 err=" + Marshal.GetLastWin32Error());
            return;
        }

        bool ok = DockToTaskbar();
        LogSink.Write("[taskbar] dock ok=" + ok + " parent=0x" + _parent.ToInt64().ToString("X") +
                      (ok ? "" : " err=" + _lastDockError));

        Native.SetTimer(Hwnd, TimerId, TickMs, IntPtr.Zero);
    }

    // ---------------- 配置视图 ----------------

    internal TaskbarPlace Place => ParsePlace(_settings.TaskbarPlace);

    /// <summary>AP01 形态下现在画的是不是总功率那行（TaskbarShowMode = total）。</summary>
    internal bool UseTotal => _grid && TaskbarGrid.IsTotalMode(_settings.TaskbarShowMode);

    /// <summary>当前实际生效的行间距（dip）与「是否被任务栏高度压小」：设置窗把选中的行间距 chip 描边改黄用。</summary>
    internal int RowGapGotDip => _rowGapGot;
    internal bool RowGapClamped => _rowGapClamped;

    /// <summary>还挂在任务栏上（_rowGapGot 等 metrics 才是真实值）。</summary>
    internal bool DockOk => _parent != IntPtr.Zero && Native.IsWindow(_parent);

    /// <summary>
    /// 按给的请求值问「这次会不会被压小」：任务栏挂上了用实际高度算，
    /// 没挂上 / 关着按 48dip 模拟（预览同一条规则）。
    /// </summary>
    internal bool RowGapWouldClamp(int wantDip)
    {
        if (_parent != IntPtr.Zero && Native.IsWindow(_parent) && Native.GetWindowRect(_parent, out var tb)
            && tb.Bottom > tb.Top && tb.Right > tb.Left)
        {
            double sc = _scale > 0 ? _scale : 1.0;
            int tbH = tb.Bottom - tb.Top;
            int em = TaskbarGrid.FitEmDip(
                TaskbarGrid.WantedEmDip(_settings.TaskbarFontSizeDip, tbH, sc), tbH, sc);
            TaskbarGrid.FitRowGapDip(wantDip, tbH / sc, em, TaskbarGrid.IsManualEm(_settings.TaskbarFontSizeDip),
                out bool clamped);
            return clamped;
        }
        return TaskbarGrid.RowGapClampedAt48(wantDip, _settings.TaskbarFontSizeDip);
    }

    /// <summary>当前宽度（dip），始终落在 56..160 之间。多台那串更长，宽度跟着字撑开。</summary>
    internal int WidthDip => ClampWidth(Math.Max(_settings.TaskbarWidthDip, AutoWidthDip(_text)));

    /// <summary>
    /// 按字数估个够用的宽度：单台「32.2W」6 个字正好是 84，跟 BaseWidthDip 对齐；
    /// 多台「20.1/32.2W」10 个字 → 140，三台顶到上限 160。
    /// </summary>
    private static int AutoWidthDip(string text)
        => text.Length <= 6 ? 0 : (int)Math.Ceiling(text.Length * (double)BaseWidthDip / 6.0);

    /// <summary>字号跟着宽度走：宽 84 时 11 号，宽 160 时约 21 号。</summary>
    internal double FontPt => BaseFontPt * WidthDip / BaseWidthDip;

    internal static TaskbarPlace ParsePlace(string? s) => s?.Trim().ToLowerInvariant() switch
    {
        "center" => TaskbarPlace.Center,
        "right" => TaskbarPlace.Right,
        "custom" => TaskbarPlace.Custom,
        _ => TaskbarPlace.Auto,
    };

    internal static string PlaceKey(TaskbarPlace p) => p switch
    {
        TaskbarPlace.Center => "center",
        TaskbarPlace.Right => "right",
        TaskbarPlace.Custom => "custom",
        _ => "auto",
    };

    internal static int ClampWidth(double dip)
    {
        if (double.IsNaN(dip) || dip <= 0) return BaseWidthDip;
        return (int)Math.Round(Math.Clamp(dip, MinWidthDip, MaxWidthDip));
    }

    /// <summary>
    /// 位置算式（纯函数，--probe-taskbar 与 --multi-selftest 直接调它自检）。
    /// 坐标都是「相对任务栏左沿」，-1 表示这个参照物没找到。
    /// rightClusterLeft = TrafficMonitor 任务栏窗口左沿（没找到 -1）；只有 Right 档用它，缺省保持旧行为。
    /// </summary>
    internal static int PlaceX(TaskbarPlace place, int tbW, int w, int gap,
                               int startLeft, int startRight, int trayLeft,
                               double customDip, double scale, int rightClusterLeft = -1)
    {
        int x = place switch
        {
            TaskbarPlace.Center => (tbW - w) / 2,
            TaskbarPlace.Right => RightX(tbW, w, gap, trayLeft, rightClusterLeft),
            TaskbarPlace.Custom => (int)Math.Round(Math.Max(0, customDip) * scale),
            _ => AutoX(tbW, w, gap, startLeft, startRight),
        };
        if (x < 0) x = 0;
        int hi = Math.Max(0, tbW - w);
        if (x > hi) x = hi;
        return x;
    }

    /// <summary>
    /// Right 档 = 「托盘簇最左」：优先贴 TrafficMonitor 左边（它常驻通知区左侧，
    /// 不躲它就会压在一起），没有 TM 退回托盘通知区左边，连通知区都找不到贴任务栏最右。
    /// </summary>
    private static int RightX(int tbW, int w, int gap, int trayLeft, int rightClusterLeft)
    {
        // 命中 TrafficMonitor：窗口左沿直接贴它的左沿（0 dip 间距，见 TmGapDip）
        if (rightClusterLeft >= 0) return rightClusterLeft - w - TmGapDip;
        if (trayLeft >= 0) return trayLeft - w - gap;
        return tbW - w - gap;
    }

    /// <summary>自动位置：开始按钮左边；左边放不下就它右边；连开始按钮都找不到就贴任务栏最左。</summary>
    private static int AutoX(int tbW, int w, int gap, int startLeft, int startRight)
    {
        int x = gap;
        if (startLeft >= 0)
        {
            int leftOfStart = startLeft - gap - w;
            x = leftOfStart >= gap ? leftOfStart : Math.Min(Math.Max(0, tbW - w), startRight + gap);
        }
        return x;
    }

    /// <summary>菜单里选了一个位置档。</summary>
    internal void SetPlace(TaskbarPlace place)
    {
        if (place == TaskbarPlace.Custom && _settings.TaskbarLeftDip < 0)
        {
            // 第一次切到「自定义」：用当前实际位置当起点，免得数字突然跳到最左
            int x = CurrentX();
            _settings.TaskbarLeftDip = Math.Round(_scale > 0 ? x / _scale : x, 2);
        }
        _settings.TaskbarPlace = PlaceKey(place);
        _settings.Save();
        Reposition(true);
        LogSink.Write("[taskbar] place=" + _settings.TaskbarPlace + " dip=" + _settings.TaskbarLeftDip.ToString("F2"));
    }

    /// <summary>用户输入了一个左边距（dip），直接进自定义档。</summary>
    internal void SetCustomLeft(double dip)
    {
        _settings.TaskbarLeftDip = Math.Round(Math.Max(0, dip), 2);
        _settings.TaskbarPlace = PlaceKey(TaskbarPlace.Custom);
        _settings.Save();
        Reposition(true);
        LogSink.Write("[taskbar] 自定义左边距 dip=" + _settings.TaskbarLeftDip.ToString("F2"));
    }

    /// <summary>用户输入了一个宽度（dip）。字号会自动跟着变。</summary>
    internal void SetWidthDip(double dip)
    {
        _settings.TaskbarWidthDip = ClampWidth(dip);
        _settings.Save();
        _font?.Dispose();
        _font = null;
        Reposition(true);
        LogSink.Write("[taskbar] 宽度 dip=" + _settings.TaskbarWidthDip + " font=" + FontPt.ToString("F1"));
    }

    /// <summary>
    /// 菜单状态行用的一句话。
    /// 单行形态还是老样子（现在贴哪、多宽、实际在第几像素）；网格形态写实际状态：
    /// 位置（Right 档会说明是贴网速窗还是回退了）、总宽（dip）、实际字号 值/标签、着色、深/浅色。
    /// </summary>
    internal string Describe()
    {
        if (_grid) return DescribeGrid();

        string place = Place switch
        {
            TaskbarPlace.Center => "屏幕正中",
            TaskbarPlace.Right => "靠托盘左边",
            TaskbarPlace.Custom => "自定义左边距",
            _ => "贴开始菜单左边",
        };
        string where = "";
        if (_parent != IntPtr.Zero && Native.IsWindow(_parent))
        {
            int x = CurrentX();
            double sc = _scale > 0 ? _scale : 1.0;
            where = " · x=" + x + "px（" + (int)Math.Round(x / sc) + " dip）";
        }
        return "现在：" + place + " · 宽 " + WidthDip + where;
    }

    private string DescribeGrid()
    {
        bool docked = _parent != IntPtr.Zero && Native.IsWindow(_parent);
        string place = Place switch
        {
            TaskbarPlace.Center => "屏幕正中",
            TaskbarPlace.Custom => "自定义左边距",
            TaskbarPlace.Right => !docked
                ? "贴托盘左边"
                : (_tmFound
                    ? "贴网速窗左边"
                    : (_trayFound ? "贴托盘左边（没找到 TrafficMonitor）" : "贴任务栏右边（没找到托盘）")),
            _ => "贴开始菜单左边",
        };

        string where = "";
        if (Place == TaskbarPlace.Custom && _parent != IntPtr.Zero && Native.IsWindow(_parent))
        {
            int x = CurrentX();
            double sc = _scale > 0 ? _scale : 1.0;
            where = "（x=" + x + "px / " + (int)Math.Round(x / sc) + " dip）";
        }

        double scale = _scale > 0 ? _scale : 1.0;
        int em, wDip;
        if (_metrics is { } m)
        {
            em = m.EmDip;
            wDip = (int)Math.Round(m.WindowW / scale);
        }
        else
        {
            em = TaskbarGrid.FitEmDip(TaskbarGrid.WantedEmDip(_settings.TaskbarFontSizeDip, 48, 1.0), 48, 1.0);
            wDip = 0;
        }

        bool light = TaskbarGrid.ResolveLight(_settings.TaskbarTheme);
        string style = string.Equals(_settings.TaskbarStyle, "tm", StringComparison.OrdinalIgnoreCase)
            ? "对齐网速" : "自定义";
        // 样式括号里的参数：字体 实际字号 · 字重 · [隐藏口名] · [隐藏单位] · 着色 · 小数位
        string font = _resolvedFamily.Length > 0 ? _resolvedFamily : TaskbarGrid.FontDisplayName(_settings.TaskbarFontName);
        var parts = new List<string>
        {
            font + " " + em,
            _settings.TaskbarBold ? "加粗" : "常规",
        };
        if (!_settings.TaskbarShowLabels) parts.Add("隐藏口名");
        if (!_settings.TaskbarShowUnit) parts.Add("隐藏单位");
        parts.Add(TaskbarGrid.IsMono(_settings.TaskbarColorMode) ? "单色" : "按口分色");
        parts.Add(_settings.TaskbarDecimals switch
        {
            0 => "0 位小数",
            1 => "1 位小数",
            2 => "2 位小数",
            _ => "小数位自动",
        });
        return "现在：" + place + where +
               (wDip > 0 ? " · 宽 " + wDip + " dip" : "") +
               " · 样式 " + style + "（" + string.Join(" · ", parts) + "）" +
               " · " + (light ? "浅色" : "深色");
    }

    /// <summary>
    /// 自定义左边距的可用范围（dip）：0 到「任务栏宽减数字宽」。
    /// 任务栏还没挂上时给一个宽裕的默认上限，别让输入窗口报错。
    /// </summary>
    internal (int Min, int Max) PlaceLimits()
    {
        if (_parent == IntPtr.Zero || !Native.IsWindow(_parent)) return (0, 1200);
        if (!Native.GetWindowRect(_parent, out var tb)) return (0, 1200);

        int tbW = tb.Right - tb.Left;
        double sc = _scale > 0 ? _scale : 1.0;
        int w;
        if (_grid && UseTotal) w = EnsureTotalMetrics(tb.Bottom - tb.Top).WindowW;
        else if (_grid) w = EnsureMetrics(tb.Bottom - tb.Top).WindowW;
        else w = (int)Math.Round(WidthDip * sc);
        int maxDip = (int)Math.Max(0, Math.Round((tbW - w) / sc));
        return (0, maxDip);
    }

    /// <summary>回到出厂：自动摆位 + 默认宽度（网格形态下自动摆位还会落到默认的 Right 档）。</summary>
    internal void ResetPosition()
    {
        _settings.TaskbarLeftDip = -1;
        _settings.TaskbarPlace = PlaceKey(TaskbarPlace.Auto);
        _settings.TaskbarWidthDip = BaseWidthDip;
        _settings.Save();
        _font?.Dispose();
        _font = null;
        DisposeValueFonts();
        _metricsKey = "";
        _totalKey = "";
        _layoutRev++;
        _gridDefaultChecked = false;   // 回到出厂：网格形态再按默认落到 Right 一次
        Reposition(true);
        LogSink.Write("[taskbar] 位置与大小都已重置（自动 + 宽 84）");
    }

    /// <summary>
    /// 喂一帧数据过来（单行形态）。只在显示内容真的变了才重画，省点 CPU。
    /// 0.6.0 起多台一起显示，所以这里收的是「算好的那串字 + 颜色」，
    /// 由 TrayApp 决定怎么拼（单台 / 用 / 分隔），任务栏这块只管画。
    /// </summary>
    internal void Apply(string text, Color color)
    {
        if (!_drawnGrid && !_drawnTotal && _drawnRev == _layoutRev && text == _text && color == _color) return;
        _grid = false;
        _text = text;
        _color = color;
        Redraw();
    }

    /// <summary>
    /// 喂一帧四口网格数据（AP01 分口形态）。四格文字与颜色都没变、布局/主题也没动就不重画 ——
    /// AP01 5 秒一采，多数拍里 0W 的口和数字都不变，省掉整张 ULW 位图的重绘。
    /// </summary>
    internal void ApplyGrid(TaskbarGrid.GridCell[] cells)
    {
        if (UseTotal) return;     // 总功率形态：数据由 ApplyTotal 喂
        bool changed = !_drawnGrid || _drawnTotal || _drawnRev != _layoutRev;
        for (int i = 0; i < _cells.Length; i++)
        {
            var next = i < cells.Length ? cells[i] : default;
            if (!_cells[i].Equals(next)) changed = true;
            _cells[i] = next;
        }
        if (!changed) return;
        Redraw();
    }

    /// <summary>喂一帧总功率（AP01 总功率形态）：文字或颜色没变且布局没动就不重画。</summary>
    internal void ApplyTotal(string text, Color color)
    {
        if (!UseTotal) return;
        if (_drawnTotal && !_drawnGrid && _drawnRev == _layoutRev && text == _totalText && color == _totalColor) return;
        _totalText = text ?? "--";
        _totalColor = color;
        Redraw();
    }

    /// <summary>右键：只对 AP01（网格 / 总功率两态）生效，单击拖动逻辑不动。</summary>
    protected override void OnRightUp(int x, int y)
    {
        if (!_grid || _onRightClick is null) return;
        _onRightClick();
    }

    /// <summary>形态切换（焦点设备在 AP01 与 Ultra 之间换、或者刚启动）。</summary>
    internal void SetGridMode(bool grid)
    {
        if (_grid == grid) return;
        _grid = grid;
        _layoutRev++;
        ApplyGridDefaultPlace();
        Reposition(true);
    }

    /// <summary>
    /// AP01 网格的默认位置是 Right（贴网速窗 / 托盘左边）：只在「首次进入网格形态」且设置还是
    /// 自动档、也没被拖过（TaskbarLeftDip &lt; 0）时替用户落一次盘，之后不再动（用户选自动就自动）。
    /// </summary>
    private void ApplyGridDefaultPlace()
    {
        if (!_grid || _gridDefaultChecked) return;
        _gridDefaultChecked = true;
        if (ParsePlace(_settings.TaskbarPlace) != TaskbarPlace.Auto) return;
        if (_settings.TaskbarLeftDip >= 0) return;
        _settings.TaskbarPlace = PlaceKey(TaskbarPlace.Right);
        _settings.Save();
        LogSink.Write("[taskbar] AP01 网格默认位置 -> right");
    }

    /// <summary>
    /// 文字类设置改了（字体/字号/粗体/显隐/小数位/着色/主题）：缓存全扔，列宽重算，立即重摆重画。
    /// </summary>
    internal void ReloadSettings()
    {
        _metricsKey = "";
        _totalKey = "";
        DisposeValueFonts();
        _themeLight = TaskbarGrid.ResolveLight(_settings.TaskbarTheme);
        _layoutRev++;
        Reposition(true);   // EnsureMetrics 会按新字体族/字号/字重重新量列宽并整窗重画
    }

    /// <summary>拆掉：先解除父子关系并恢复成普通窗口，再释放。</summary>
    internal void Stop()
    {
        try { if (IsValid) Native.KillTimer(Hwnd, TimerId); } catch { }
        try
        {
            if (IsValid)
            {
                Native.SetParent(Hwnd, IntPtr.Zero);
                int style = Native.GetWindowLongW(Hwnd, Native.GWL_STYLE);
                Native.SetWindowLongW(Hwnd, Native.GWL_STYLE, (style & ~Native.WS_CHILD) | Native.WS_POPUP);
                Native.ShowWindow(Hwnd, Native.SW_HIDE);
            }
        }
        catch (Exception ex)
        {
            LogSink.Write("[taskbar] undock: " + ex.Message);
        }

        _parent = IntPtr.Zero;
        _font?.Dispose();
        _font = null;
        DisposeValueFonts();
        Dispose();
    }

    /// <summary>ULW 窗口的内容由 Redraw 提交，WM_PAINT 不负责绘制。</summary>
    protected override void Paint(Graphics g) { }

    // ---- 鼠标：拖到哪算哪（自动记成自定义档），单击打开面板 ----

    protected override bool WantsHandCursor(int x, int y) => true;

    protected override void OnLeftDown(int x, int y)
    {
        if (!Native.GetCursorPos(out var pt)) return;
        _dragMoved = false;
        _dragging = true;
        _dragCursorX = pt.X;
        _dragOriginX = CurrentX();
    }

    protected override void OnMouseMove(int x, int y, bool entering)
    {
        if (!_dragging) return;
        if (!Native.GetCursorPos(out var pt)) return;
        int dx = pt.X - _dragCursorX;
        if (!_dragMoved && Math.Abs(dx) < DragThreshold) return;
        _dragMoved = true;
        DragTo(_dragOriginX + dx);
    }

    protected override void OnLeftUp(int x, int y)
    {
        if (!_dragging) return;
        _dragging = false;
        if (_dragMoved) SaveManualPosition(CurrentX());
        else _onOpen();
    }

    /// <summary>
    /// 拖动途中捕获被抢走：以前会卡在 _dragging = true，之后 tick 里的自动重排全被挡住、
    /// 松手也存不下位置 —— 表现就是「拖到一半不动了，下次开机又回原位」。
    /// </summary>
    protected override void OnCaptureLost()
    {
        if (!_dragging) return;
        _dragging = false;
        LogSink.Write("[taskbar] 拖动被系统中断，按当前位置收尾 moved=" + _dragMoved);
        if (_dragMoved) SaveManualPosition(CurrentX());
    }

    private int CurrentX()
    {
        if (_parent == IntPtr.Zero || !Native.IsWindow(_parent)) return 0;
        if (!Native.GetWindowRect(_parent, out var tb)) return 0;
        if (!Native.GetWindowRect(Hwnd, out var me)) return 0;
        return me.Left - tb.Left;
    }

    private void DragTo(int x)
    {
        if (_parent == IntPtr.Zero || !Native.IsWindow(_parent)) return;
        if (!Native.GetWindowRect(_parent, out var tb)) return;
        if (!Native.GetWindowRect(Hwnd, out var me)) return;

        int tbW = tb.Right - tb.Left;
        int w = me.Right - me.Left;
        int h = me.Bottom - me.Top;
        int clamped = Math.Max(0, Math.Min(x, tbW - w));
        if (me.Left - tb.Left == clamped) return;

        Native.MoveWindow(Hwnd, clamped, 0, w, h, false);
        RaiseZOrder();
        Redraw();
    }

    private void SaveManualPosition(int x)
    {
        double dip = _scale > 0 ? x / _scale : x;
        _settings.TaskbarLeftDip = Math.Round(dip, 2);
        _settings.TaskbarPlace = PlaceKey(TaskbarPlace.Custom);
        _settings.Save();
        LogSink.Write("[taskbar] 手动位置 x=" + x + " dip=" + _settings.TaskbarLeftDip.ToString("F2"));
    }

    // ---- 绘制 ----

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private Font? Font2()
    {
        float pt = (float)(FontPt * _scale);
        if (_font is not null && Math.Abs(_font.SizeInPoints - pt) < 0.05f) return _font;
        _font?.Dispose();
        _font = new Font("Segoe UI", pt, FontStyle.Bold, GraphicsUnit.Point);
        return _font;
    }

    private void DisposeValueFonts()
    {
        // 标签与数值共用同一 Font（同一族/字号/字重），只释放一次
        _valueFont?.Dispose();
        _valueFont = null;
        _labelFont = null;
        _fontKey = "";
        _resolvedFamily = "";
    }

    /// <summary>字体族：空串 = 微软雅黑（对齐网速窗），其它用用户所选。</summary>
    private string FontFamilyName()
        => TaskbarGrid.FontDisplayName(_settings.TaskbarFontName);

    /// <summary>候选字体族：用户选的（非空时）→ 微软雅黑 → Segoe UI → Microsoft YaHei UI → 通用无衬线，防缺字体。</summary>
    private string[] CandidateFamilies()
    {
        var list = new List<string>();
        var configured = Settings.NormalizeTaskbarFontName(_settings.TaskbarFontName);
        if (configured.Length > 0) list.Add(configured);
        foreach (var f in new[] { "微软雅黑", "Microsoft YaHei", "Segoe UI", "Microsoft YaHei UI" })
            if (!list.Any(x => string.Equals(x, f, StringComparison.OrdinalIgnoreCase))) list.Add(f);
        list.Add(FontFamily.GenericSansSerif.Name);
        return list.ToArray();
    }

    /// <summary>
    /// 网格的两个字体：标签与数值同字号、同族、同字重（默认 12dip Regular；加粗开关对两者同时生效）。
    /// 字体族填了系统里没有的名字时按 Fallback 链退回，别让整块数字消失。
    /// </summary>
    private bool EnsureFonts(float emPx, bool bold)
    {
        if (emPx < 1) emPx = 1;
        var candidates = CandidateFamilies();
        string key = string.Join(",", candidates) + "|" + emPx.ToString("F2", Inv) + "|" + (bold ? "b" : "r");
        if (_valueFont is not null && key == _fontKey) return true;

        DisposeValueFonts();
        foreach (var family in candidates)
        {
            try
            {
                using var probe = new FontFamily(family);   // 系统里没有这个族会抛 ArgumentException
            }
            catch
            {
                continue;
            }
            try
            {
                var style = bold ? FontStyle.Bold : FontStyle.Regular;
                var font = new Font(family, emPx, style, GraphicsUnit.Pixel);
                _valueFont = font;
                _labelFont = font;      // 共用同一 Font
                _fontKey = key;
                _resolvedFamily = family;
                return true;
            }
            catch { /* 试下一个候选族 */ }
        }
        DisposeValueFonts();
        return false;
    }

    /// <summary>
    /// 算（并缓存）网格布局：字号、固定列宽、间距、窗口宽。
    /// 只在任务栏高度 / DPI / 字体 / 文字设置变化时重算；数据变化不碰这里。
    /// 几何对齐 TrafficMonitor 网速窗（48dip 任务栏：12 dip 字、行高 16、上下边距 8、行心 16/32、列距 8、
    /// 标签后空格 4、左右内边距 2，窗口约 150×48 dip）。
    /// </summary>
    private GridMetrics EnsureMetrics(int tbH)
    {
        double scale = _scale > 0 ? _scale : 1.0;
        if (tbH < 1) tbH = 1;
        var s = _settings;
        string key = string.Join("|",
            tbH.ToString(Inv), scale.ToString("F4", Inv), FontFamilyName(), s.TaskbarBold ? "1" : "0",
            s.TaskbarFontSizeDip.ToString(Inv), s.TaskbarShowLabels ? "1" : "0", s.TaskbarShowUnit ? "1" : "0",
            s.TaskbarSpaceBeforeUnit ? "1" : "0", s.TaskbarDecimals.ToString(Inv),
            TaskbarGrid.NormalizeColGap(s.TaskbarColGapDip).ToString(Inv),
            TaskbarGrid.NormalizeRowGap(s.TaskbarRowGapDip).ToString(Inv));
        if (_metrics is { } cached && cached.TbH == tbH && key == _metricsKey) return cached;

        double tbHDip = tbH / scale;
        int wanted = TaskbarGrid.WantedEmDip(s.TaskbarFontSizeDip, tbH, scale);
        int emDip = TaskbarGrid.FitEmDip(wanted, tbH, scale);
        int labelDip = TaskbarGrid.LabelDip(emDip);       // 与数值同字号
        float emPx = (float)(emDip * scale);
        bool fontsOk = EnsureFonts(emPx, s.TaskbarBold);

        int valueBox = 0, labelBox = 0, labelGap = 0;
        if (fontsOk && _valueFont is not null && _labelFont is not null)
        {
            // 量字宽借一张 1×1 的离屏位图。量的是「模板串」而不是当前数字 ——
            // 数据怎么变列宽都不重算（只有设置 / 任务栏高度 / DPI 变了才重进这里）。
            using var bmp = new Bitmap(1, 1);
            using var g = Graphics.FromImage(bmp);
            using var fmt = new StringFormat(StringFormat.GenericTypographic);
            string template = TaskbarGrid.ValueTemplate(s.TaskbarDecimals, s.TaskbarShowUnit, s.TaskbarSpaceBeforeUnit);
            // GDI+ GenericTypographic 量出来常带 0.0001 级毛刺（18.0001），直接 Ceiling 会每个盒子白吃 1px；
            // 减 0.02 再 Ceiling 去掉毛刺（整数结果不受影响），避免 labelBox/valueBox 各被顶大 1px。
            const float eps = 0.02f;
            valueBox = (int)Math.Ceiling(g.MeasureString(template, _valueFont, new PointF(0, 0), fmt).Width - eps);
            if (s.TaskbarShowLabels)
            {
                // 绘制时标签内容是 "C1:"（ASCII 冒号），量宽也按带冒号的模板量
                foreach (var name in Snapshot.PortNames)
                {
                    int nw = (int)Math.Ceiling(g.MeasureString(name + ":", _labelFont, new PointF(0, 0), fmt).Width - eps);
                    if (nw > labelBox) labelBox = nw;
                }
                // 标签后空格：以 4dip 为下限，再按当前字体的实量空格宽取大值 ——
                // 默认微软雅黑常规 12dip 仍是 4dip，但换宋体/粗体等空格更宽的字体时会跟着放大，
                // 不会让「冒号 → 数值左沿」的间距在不同字体下忽正忽偏（随字体/字重/字号进 metrics key 重算）
                int gapFloor = (int)Math.Round(TaskbarGrid.LabelGapDip * scale);
                int spaceW = (int)Math.Ceiling(g.MeasureString(" ", _labelFont, new PointF(0, 0), fmt).Width - eps);
                labelGap = Math.Max(gapFloor, spaceW);
                if (labelGap < 1) labelGap = 1;
            }
        }
        // 隐藏口名：labelBox / labelGap 都是 0（只剩数值，列结构自然收缩）
        if (!s.TaskbarShowLabels)
        {
            labelBox = 0;
            labelGap = 0;
        }
        if (valueBox < 1) valueBox = (int)Math.Ceiling(emPx);
        if (s.TaskbarShowLabels && labelBox < 1) labelBox = (int)Math.Ceiling(emPx);

        int padX = (int)Math.Round(TaskbarGrid.PadXDip * scale);
        int colGapDip = TaskbarGrid.NormalizeColGap(s.TaskbarColGapDip);
        int colGap = (int)Math.Round(colGapDip * scale);
        // 行间距：字号已按「无行距」定死（FitEmDip），这里只把剩余高度里的一截分给两行之间；
        // 任务栏不够高时按 FitRowGapDip 收敛（偶数值、下限 0），多出来的高度继续给上下边距。
        int wantGapDip = TaskbarGrid.NormalizeRowGap(s.TaskbarRowGapDip);
        bool manual = TaskbarGrid.IsManualEm(s.TaskbarFontSizeDip);
        int gapDip = TaskbarGrid.FitRowGapDip(wantGapDip, tbHDip, emDip, manual, out bool gapClamped);
        int rowGap = (int)Math.Round(gapDip * scale);
        // 行高按物理像素取整，剩下的高度（减行间距后）对半分 → 两行整体垂直居中（48dip：行心 16/32）
        int rowH = (int)Math.Round(TaskbarGrid.RowHDip(emDip) * scale, MidpointRounding.AwayFromZero);
        if (rowH < 1) rowH = 1;
        if (2 * rowH > tbH) rowH = Math.Max(1, tbH / 2);
        if (2 * rowH + rowGap > tbH) rowGap = Math.Max(0, tbH - 2 * rowH);
        int marginV = Math.Max(0, (tbH - 2 * rowH - rowGap) / 2);
        int cellW = labelBox + labelGap + valueBox;
        int windowW = 2 * cellW + colGap + 2 * padX;
        if (windowW < 1) windowW = 1;

        _rowGapWant = wantGapDip;
        _rowGapGot = gapDip;
        _rowGapClamped = gapClamped;

        var m = new GridMetrics(tbH, emDip, labelDip, labelBox, valueBox, labelGap, colGap, padX, rowGap, marginV,
                                rowH, cellW, windowW);
        _metrics = m;
        _metricsKey = key;
        LogSink.Write("[taskbar] grid em=" + emDip + "/" + labelDip + " px=" + emPx.ToString("F1", Inv) +
                      " family=" + _resolvedFamily + " labelBox=" + labelBox + " valueBox=" + valueBox +
                      " labelGap=" + labelGap + " cellW=" + cellW + " rowH=" + rowH + " marginV=" + marginV +
                      " colGap=" + colGap + " w=" + windowW + " tbH=" + tbH + " scale=" + scale.ToString("F2", Inv) +
                      " rowgap want=" + wantGapDip + " got=" + gapDip + " clamped=" + (gapClamped ? 1 : 0));
        return m;
    }

    /// <summary>
    /// 算（并缓存）总功率单行的布局：实际字号（自动 16 / 12 / 16 / 20，放不下降到 ≥9）、
    /// 模板量出来的窗口宽（max(40dip, ceil(模板宽) + 16dip)，数字变化不抖）。
    /// 只有任务栏高度 / DPI / 字体 / 字号 / 小数位 / 单位变了才重算。
    /// </summary>
    private TotalMetrics EnsureTotalMetrics(int tbH)
    {
        double scale = _scale > 0 ? _scale : 1.0;
        if (tbH < 1) tbH = 1;
        var s = _settings;
        string key = string.Join("|",
            tbH.ToString(Inv), scale.ToString("F4", Inv), FontFamilyName(), s.TaskbarBold ? "1" : "0",
            TaskbarGrid.NormalizeTotalFontSize(s.TaskbarTotalFontSizeDip).ToString(Inv),
            s.TaskbarShowUnit ? "1" : "0", s.TaskbarSpaceBeforeUnit ? "1" : "0", s.TaskbarDecimals.ToString(Inv));
        if (_totalMetrics.TbH == tbH && key == _totalKey) return _totalMetrics;

        double tbHDip = tbH / scale;
        int wantedDip = TaskbarGrid.TotalEmDip(TaskbarGrid.NormalizeTotalFontSize(s.TaskbarTotalFontSizeDip));
        int emDip = TaskbarGrid.FitTotalEmDip(wantedDip, tbHDip);
        float emPx = (float)Math.Round(emDip * scale);
        if (emPx < 1) emPx = 1;
        bool fontsOk = EnsureFonts(emPx, s.TaskbarBold);

        int windowW = (int)Math.Round(40 * scale);
        if (fontsOk && _valueFont is not null)
        {
            using var bmp = new Bitmap(1, 1);
            using var g = Graphics.FromImage(bmp);
            using var fmt = new StringFormat(StringFormat.GenericTypographic);
            string template = TaskbarGrid.ValueTemplate(s.TaskbarDecimals, s.TaskbarShowUnit, s.TaskbarSpaceBeforeUnit);
            float tw = g.MeasureString(template, _valueFont, new PointF(0, 0), fmt).Width;
            int wDip = Math.Max(40, (int)Math.Ceiling(tw) + 16);
            windowW = (int)Math.Round(wDip * scale);
        }
        if (windowW < 1) windowW = 1;

        _totalMetrics = new TotalMetrics(tbH, emDip, emPx, windowW);
        _totalKey = key;
        LogSink.Write("[taskbar] total em=" + emDip + (emDip != wantedDip ? "(降档原 " + wantedDip + ")" : "")
                      + " px=" + emPx.ToString("F1", Inv) + " family=" + _resolvedFamily
                      + " w=" + windowW + " tbH=" + tbH + " scale=" + scale.ToString("F2", Inv));
        return _totalMetrics;
    }

    private void Redraw()
    {
        if (!IsValid) return;
        if (!Native.GetWindowRect(Hwnd, out var me)) return;

        int w = me.Right - me.Left;
        int h = me.Bottom - me.Top;
        if (w <= 0 || h <= 0) return;

        int parentX = 0, parentY = 0;
        var parent = Native.GetParent(Hwnd);
        if (parent != IntPtr.Zero && Native.GetWindowRect(parent, out var pr))
        {
            parentX = pr.Left;
            parentY = pr.Top;
        }

        bool grid = _grid;
        bool total = UseTotal;
        string text = _text;
        Color color = _color;
        GridMetrics m = default;
        bool gridFonts = false;
        TotalMetrics tm = default;
        if (grid && total)
        {
            tm = EnsureTotalMetrics(h);
        }
        else if (grid)
        {
            m = EnsureMetrics(h);
            gridFonts = _valueFont is not null && _labelFont is not null;
        }
        var font = grid ? null : Font2();
        bool showLabels = _settings.TaskbarShowLabels;

        // 子窗口的 UpdateLayeredWindow 坐标是「父客户区坐标」，不是屏幕坐标
        TaskbarPaint.PaintLayered(Hwnd, w, h, me.Left - parentX, me.Top - parentY, (g, cw, ch) =>
        {
            // 分层窗口按 per-pixel alpha 做鼠标命中测试：alpha=0 的像素会把点击直接穿透给任务栏。
            // 四口网格比单行宽得多、格间空白也多，整窗只给文字上 alpha 的话，点在空白处等于没点。
            // 网格 / 总功率两种 AP01 形态整窗铺一层 alpha=1 的黑（肉眼不可见，深浅任务栏上最多差 1 级），
            // 让整个窗口矩形都能收到单击 / 拖动 / 右键切换；legacy 单行保持原来的全透明。
            g.Clear(grid ? Color.FromArgb(1, 0, 0, 0) : Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            if (!grid)
            {
                if (font is null) return;
                using var brush = new SolidBrush(color);
                using var fmt = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    FormatFlags = StringFormatFlags.NoWrap,
                };
                g.DrawString(text, font, brush, new RectangleF(0, 0, cw, ch), fmt);
                return;
            }

            if (total)
            {
                // 总功率：单行居中（emPx 已在 EnsureTotalMetrics 里按任务栏高度降档过），
                // 左右内边距 8dip 已在窗口宽里算进去；字形垂直居中由 LineAlignment 负责。
                if (_valueFont is null) return;
                using var tfmt = new StringFormat(StringFormat.GenericTypographic)
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    FormatFlags = StringFormatFlags.NoWrap,
                };
                using var tbrush = new SolidBrush(_totalColor);
                g.DrawString(_totalText, _valueFont, tbrush, new RectangleF(0, 0, cw, ch), tfmt);
                return;
            }

            if (!gridFonts || _valueFont is null || _labelFont is null) return;
            // 标签与数值共用同一 Font（同字号、同族、同字重；加粗开关对两者同时生效）
            var gridFont = _valueFont;
            using var fmtLabel = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Far,             // 口名右对齐：冒号贴着后面的固定空格，A: 与 C1: 到数值字距一致
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
            };
            using var fmtValue = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Near,            // 数值左对齐（列起点固定，数字长短只影响右边缘）
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
            };
            for (int i = 0; i < TaskbarGrid.CellCount; i++)
            {
                int row = i / 2, col = i % 2;
                float cx = m.PadXPx + col * (m.CellW + m.ColGapPx);
                int cy = m.MarginVPx + row * (m.RowH + m.RowGapPx);
                var cell = _cells[i];
                // 整格同色：标签/冒号/数值/单位/-- 全用 cell.Color
                // （单色 = 墨色；分色 = 该口色，空态为辅助灰）
                using var brush = new SolidBrush(cell.Color);
                // 绘制矩形上下各放 1px，防行盒底部的 descent 被裁掉
                if (showLabels && m.LabelBoxW > 0 && cell.Label is { Length: > 0 })
                {
                    string label = cell.Label + ":";
                    g.DrawString(label, gridFont, brush,
                        new RectangleF(cx, cy - 1, m.LabelBoxW, m.RowH + 2), fmtLabel);
                }
                string value = string.IsNullOrEmpty(cell.Text) ? "--" : cell.Text;
                float vx = cx + m.LabelBoxW + m.LabelGapW;
                g.DrawString(value, gridFont, brush,
                    new RectangleF(vx, cy - 1, m.ValueBoxW, m.RowH + 2), fmtValue);
            }
        });

        _drawnRev = _layoutRev;
        _drawnGrid = grid && !total;
        _drawnTotal = grid && total;
    }

    // ---- 贴任务栏 ----

    private bool DockToTaskbar()
    {
        var tray = Native.FindWindowW("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero) return false;

        if (Native.GetParent(Hwnd) != tray)
        {
            int style = Native.GetWindowLongW(Hwnd, Native.GWL_STYLE);
            Native.SetWindowLongW(Hwnd, Native.GWL_STYLE, (style & ~Native.WS_POPUP) | Native.WS_CHILD);

            IntPtr before = Native.GetParent(Hwnd);
            bool parented = Native.SetParent(Hwnd, tray);
            int err = Marshal.GetLastWin32Error();
            Native.SetWindowPos(Hwnd, IntPtr.Zero, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER |
                Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
            _lastDockError = err;
            LogSink.Write("[taskbar] setparent tray=0x" + tray.ToInt64().ToString("X") +
                          " before=0x" + before.ToInt64().ToString("X") +
                          " ok=" + parented + " err=" + err +
                          " after=0x" + Native.GetParent(Hwnd).ToInt64().ToString("X"));
        }

        if (Native.GetParent(Hwnd) != tray)
        {
            _parent = IntPtr.Zero;
            return false;
        }

        _parent = tray;
        Native.ShowWindow(Hwnd, Native.SW_SHOWNA);
        return Reposition(true);
    }

    /// <summary>
    /// 把自己提到兄弟窗口最前面。0.5.4 之前一辈子只调一次不带 z 序的 SetWindowPos，
    /// 于是拖到托盘区就被 TrayNotifyWnd 盖住 —— issue #7 的「看不到 / 挪不过去」。
    /// </summary>
    private void RaiseZOrder()
    {
        if (!IsValid) return;
        Native.SetWindowPos(Hwnd, new IntPtr(Native.HWND_TOP), 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
    }

    private bool Reposition(bool force = false)
    {
        if (_parent == IntPtr.Zero || !Native.IsWindow(_parent)) return false;
        if (!Native.GetWindowRect(_parent, out var tb)) return false;

        int tbW = tb.Right - tb.Left;
        int tbH = tb.Bottom - tb.Top;
        if (tbW <= tbH) return false;   // 竖向任务栏：这一版不处理

        uint dpi = Native.GetDpiForWindow(_parent);
        _scale = Math.Max(1.0, (dpi < 48 ? 96u : dpi) / 96.0);

        // 进入网格形态后（含构造/首次重排）把「自动」落到默认的 Right 档（幂等）
        ApplyGridDefaultPlace();

        // AP01 窗口宽：分口 = 2×cellW + colGap + 2×padX（按模板量），总功率 = max(40dip, 模板宽+16dip)，都不跟 TaskbarWidthDip 夹逼
        int w;
        if (_grid && UseTotal)
            w = EnsureTotalMetrics(tbH).WindowW;
        else if (_grid)
            w = EnsureMetrics(tbH).WindowW;
        else
            w = (int)Math.Round(WidthDip * _scale);
        int gap = (int)Math.Round(GapDip * _scale);

        int startLeft = -1, startRight = -1;
        var start = Native.FindWindowExW(_parent, IntPtr.Zero, "Start", null);
        if (start != IntPtr.Zero && Native.GetWindowRect(start, out var sr) && sr.Left >= tb.Left && sr.Left < tb.Right)
        {
            startLeft = sr.Left - tb.Left;
            startRight = sr.Right - tb.Left;
        }

        int trayLeft = -1;
        var tray = Native.FindWindowExW(_parent, IntPtr.Zero, "TrayNotifyWnd", null);
        if (tray != IntPtr.Zero && Native.GetWindowRect(tray, out var tr) && tr.Left > tb.Left && tr.Left < tb.Right)
            trayLeft = tr.Left - tb.Left;
        _trayFound = trayLeft >= 0;

        // TrafficMonitor 的任务栏窗口每次现找（它随时会重建，缓存句柄必踩坑）
        int tmLeft = FindTrafficMonitorLeft(_parent, tb);
        _tmFound = tmLeft >= 0;

        int x = PlaceX(Place, tbW, w, gap, startLeft, startRight, trayLeft,
                       _settings.TaskbarLeftDip, _scale, tmLeft);

        bool same = !force
            && Native.GetWindowRect(Hwnd, out var cur)
            && cur.Left == tb.Left + x && cur.Top == tb.Top
            && cur.Right - cur.Left == w && cur.Bottom - cur.Top == tbH;

        if (!same)
        {
            Native.MoveWindow(Hwnd, x, 0, w, tbH, false);
            Width = w;
            Height = tbH;
            Redraw();
        }

        // 每拍都提一次 z 序：任务栏自己也会插新窗口（托盘展开、通知区更新），早点把位置抢回来
        RaiseZOrder();
        return true;
    }

    /// <summary>
    /// 找 TrafficMonitor 挂在任务栏里的那个窗的几何：要求窗口活着、可见、宽度 &gt; 0，
    /// 且落在任务栏横向范围内。返回它左沿相对任务栏左沿的偏移；没找到返回 -1。
    /// 不缓存句柄 —— 它退出/重建后旧句柄会被系统回收给别的窗口。
    /// </summary>
    private static int FindTrafficMonitorLeft(IntPtr tray, Native.RECT tb)
    {
        var tm = Native.FindWindowExW(tray, IntPtr.Zero, null, TrafficMonitorClass);
        if (tm == IntPtr.Zero) tm = Native.FindWindowW(null, TrafficMonitorClass);
        if (tm == IntPtr.Zero || !Native.IsWindow(tm) || !Native.IsWindowVisible(tm)) return -1;
        if (!Native.GetWindowRect(tm, out var r)) return -1;
        if (r.Width <= 0) return -1;
        if (r.Left < tb.Left || r.Left >= tb.Right) return -1;
        return r.Left - tb.Left;
    }

    // ---- 定时自愈 ----

    protected override void OnTimer(int id)
    {
        if (id != 1) return;
        try
        {
            // 任务栏主题跟着系统深浅色走：ResolveLight 自己把注册表读节流到 5 秒一次；
            // 变了就让外面重算四口颜色（TrayApp 传的是 RefreshShell），没接回调就自己重画。
            bool light = TaskbarGrid.ResolveLight(_settings.TaskbarTheme);
            if (light != _themeLight)
            {
                _themeLight = light;
                _layoutRev++;
                if (_onThemeChanged is not null) _onThemeChanged();
                else Redraw();
            }

            if (_parent == IntPtr.Zero
                || !Native.IsWindow(_parent)
                || Native.GetParent(Hwnd) != _parent)
            {
                _parent = IntPtr.Zero;
                if (DateTime.UtcNow < _nextRetry) return;

                if (DockToTaskbar())
                {
                    if (_failStreak > 0)
                        LogSink.Write("[taskbar] 重新挂上了（之前连续失败 " + _failStreak + " 次）");
                    _failStreak = 0;
                    _nextRetry = DateTime.MinValue;
                }
                else
                {
                    _failStreak++;
                    int delayMs = Math.Min(30_000, 500 * (1 << Math.Min(_failStreak, 6)));
                    _nextRetry = DateTime.UtcNow.AddMilliseconds(delayMs);
                    if (_failStreak == 1)
                        LogSink.Write(_lastDockError == 5
                            ? "[taskbar] 挂不上任务栏：系统拒绝了 SetParent（错误 5 / 拒绝访问）。多半是启动本程序的进程权限比 explorer 低，正常双击启动就好了。"
                            : "[taskbar] 挂不上任务栏（错误 " + _lastDockError + "），" + delayMs + "ms 后再试");
                }

                return;
            }

            if (!_dragging) Reposition();
        }
        catch (Exception ex)
        {
            LogSink.Write("[taskbar] tick: " + ex.Message);
        }
    }
}

/// <summary>UpdateLayeredWindow 画一张 32 位 ARGB 位图贴到窗口上。</summary>
internal static class TaskbarPaint
{
    internal static bool PaintLayered(IntPtr hwnd, int w, int h, int dstX, int dstY, Action<Graphics, int, int> draw)
    {
        IntPtr screenDc = Native.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;

        IntPtr memDc = Native.CreateCompatibleDC(screenDc);
        if (memDc == IntPtr.Zero)
        {
            Native.ReleaseDC(IntPtr.Zero, screenDc);
            return false;
        }

        var bmi = new Native.BITMAPINFO();
        bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>();
        bmi.bmiHeader.biWidth = w;
        bmi.bmiHeader.biHeight = -h;          // 负数 = 自上而下
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = 0;      // BI_RGB

        IntPtr hDib = Native.CreateDIBSection(screenDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (hDib == IntPtr.Zero)
        {
            Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
            return false;
        }

        IntPtr old = Native.SelectObject(memDc, hDib);
        bool ok;
        try
        {
            using (var bmp = new Bitmap(w, h, w * 4, PixelFormat.Format32bppArgb, bits))
            using (var g = Graphics.FromImage(bmp))
            {
                draw(g, w, h);

                var dst = new Native.POINT(dstX, dstY);
                var size = new Native.SIZE { cx = w, cy = h };
                var src = new Native.POINT(0, 0);
                var blend = new Native.BLENDFUNCTION
                {
                    BlendOp = Native.AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = Native.AC_SRC_ALPHA,
                };
                ok = Native.UpdateLayeredWindow(hwnd, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
            }
        }
        finally
        {
            Native.SelectObject(memDc, old);
            Native.DeleteObject(hDib);
            Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }

        return ok;
    }
}