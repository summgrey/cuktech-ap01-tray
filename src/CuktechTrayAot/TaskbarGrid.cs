using System.Drawing;
using Microsoft.Win32;

namespace CuktechTray;

/// <summary>
/// 任务栏四口网格（AP01）的纯函数：配色、主题、文本格式化、字号与间距常量。
/// 这里不碰任何窗口句柄，--multi-selftest 能在不建窗口的情况下逐条断言；
/// 真正量字宽（要 Graphics + Font）的那步放在 <see cref="TaskbarWindow"/> 里。
///
/// 0.6.4 起几何/配色对齐旁边的 TrafficMonitor 网速窗（微软雅黑 9pt Regular = 12 dip、
/// 单色墨字、两行各 16 dip 行高、窗口高 48 dip 时上下边距 8 dip、行心 16/32 dip）。
/// </summary>
internal static class TaskbarGrid
{
    /// <summary>格子顺序跟 Snapshot.Ports 一致：0=C1 1=C2 2=C3 3=A；排成 2×2 是上行 C1/C2、下行 C3/A。</summary>
    internal const int CellCount = 4;

    /// <summary>网格左右内边距（dip）。</summary>
    internal const int PadXDip = 2;

    /// <summary>两行之间的间距（dip）：网速窗两行紧贴（行高已含行距），不再另加。</summary>
    internal const int RowGapDip = 0;

    /// <summary>对齐网速窗的固定字号（dip）：9pt Regular = 12 dip（96dpi 下 9pt × 96/72 = 12px）。</summary>
    internal const int AlignEmDip = 12;

    /// <summary>标签后的空格（dip）：`C1: 65.0 W` 冒号后固定一个空格，实量约 4 dip，不再逐次量空格。</summary>
    internal const int LabelGapDip = 4;

    /// <summary>列间距默认值（dip）：两列之间恒 8 dip（可由 TaskbarColGapDip 改成 4/12/16）。</summary>
    internal const int ColGapDip = 8;

    /// <summary>总功率形态的自动字号（dip）：0 = 自动取 16，手动档 12 / 16 / 20。</summary>
    internal const int TotalAutoEmDip = 16;

    /// <summary>两行排不下时字号最多往下压到这里（dip）。</summary>
    internal const int MinEmDip = 9;

    /// <summary>手动字号档（dip）：只有这三档会覆盖自动，自动档固定 12。</summary>
    internal static bool IsManualEm(int dip) => dip is 11 or 14 or 16;

    /// <summary>显示形态是不是总功率（"total"）；空 / 其它一律分口 2×2（"grid"）。</summary>
    internal static bool IsTotalMode(string? mode)
        => string.Equals((mode ?? "").Trim(), "total", StringComparison.OrdinalIgnoreCase);

    /// <summary>列间距合法档位：4 / 8 / 12 / 16，其它值回默认 8。</summary>
    internal static int NormalizeColGap(int dip) => dip is 4 or 8 or 12 or 16 ? dip : ColGapDip;

    /// <summary>行间距合法档位：0 / 2 / 4 / 6，其它值回默认 0。</summary>
    internal static int NormalizeRowGap(int dip) => dip is 0 or 2 or 4 or 6 ? dip : RowGapDip;

    /// <summary>总功率字号合法档位：0（自动 = 16）/ 12 / 16 / 20，其它值回自动。</summary>
    internal static int NormalizeTotalFontSize(int dip) => dip is 12 or 16 or 20 ? dip : 0;

    /// <summary>总功率字号实际值（dip）：自动档 = 16。</summary>
    internal static int TotalEmDip(int configuredDip)
        => configuredDip is 12 or 16 or 20 ? configuredDip : TotalAutoEmDip;

    /// <summary>总功率单行放不下时把字号逐 dip 降到 ≥9（判据 RowHDip(em) ≤ 任务栏高）。</summary>
    internal static int FitTotalEmDip(int wantedDip, double tbHDip)
    {
        int em = Math.Max(MinEmDip, wantedDip);
        while (em > MinEmDip && RowHDip(em) > tbHDip) em--;
        return em;
    }

    /// <summary>多久没更新算陈旧：AP01 是 5 秒一采，15 秒能容忍连丢两拍。</summary>
    internal const int StaleSeconds = 15;

    // 深色任务栏上的四口配色：C1 蓝 / C2 绿 / C3 黄 / A 紫（与浅色同色系提亮）
    private static readonly Color[] PortDark =
    {
        Color.FromArgb(0x60, 0xA5, 0xFA),
        Color.FromArgb(0x4A, 0xDE, 0x80),
        Color.FromArgb(0xFB, 0xBF, 0x24),
        Color.FromArgb(0xC4, 0xB5, 0xFD),
    };

    // 浅色任务栏上的四口配色（同色系压深）：C2 #166534 / C3 #92400E 保证浅底对比度过 AA（≥4.5:1）
    private static readonly Color[] PortLight =
    {
        Color.FromArgb(0x1D, 0x4E, 0xD8),
        Color.FromArgb(0x16, 0x65, 0x34),
        Color.FromArgb(0x92, 0x40, 0x0E),
        Color.FromArgb(0x6D, 0x28, 0xD9),
    };

    // 单色模式的墨色（对齐网速窗：深底纯白 / 浅底纯黑）与按口分色的空态辅助灰
    private static readonly Color InkDark = Color.FromArgb(0xFF, 0xFF, 0xFF);
    private static readonly Color InkLight = Color.FromArgb(0x00, 0x00, 0x00);
    private static readonly Color DimDark = Color.FromArgb(0x9A, 0xA0, 0xA6);
    // 浅色空态灰 #4A5560：原 #5A6470 只有 4.0:1 不过 AA，这个约 5.1:1
    private static readonly Color DimLight = Color.FromArgb(0x4A, 0x55, 0x60);

    // ---------------- 主题 ----------------

    private static long _themeReadAt = -1;
    private static bool _systemLight;

    /// <summary>
    /// 任务栏现在是浅色还是深色。"auto" 读注册表 SystemUsesLightTheme（DWORD 1 = 浅色；读不到按深色），
    /// 5 秒内只读一次注册表；"dark" / "light" 直接指定，不读表。
    /// </summary>
    internal static bool ResolveLight(string? theme, bool force = false)
    {
        var t = (theme ?? "").Trim().ToLowerInvariant();
        if (t == "light") return true;
        if (t == "dark") return false;
        return SystemLight(force);
    }

    internal static bool SystemLight(bool force = false)
    {
        long now = Environment.TickCount64;
        if (!force && _themeReadAt >= 0 && now - _themeReadAt < 5000) return _systemLight;
        _themeReadAt = now;
        _systemLight = ReadSystemLightTheme();
        return _systemLight;
    }

    internal static bool ReadSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("SystemUsesLightTheme") is { } v)
            {
                if (v is int i) return i == 1;
                if (v is long l) return l == 1;
                if (v is uint u) return u == 1;
            }
        }
        catch { /* 读不到就按深色，别让任务栏数字跟着消失 */ }
        return false;
    }

    // ---------------- 配色 ----------------

    internal static bool IsMono(string? colorMode)
        => string.Equals((colorMode ?? "").Trim(), "mono", StringComparison.OrdinalIgnoreCase);

    internal static Color Ink(bool light) => light ? InkLight : InkDark;

    internal static Color Dim(bool light) => light ? DimLight : DimDark;

    /// <summary>
    /// 空态（未连接 / 陈旧 / 禁用 / 合并从属）整格颜色：
    /// 单色模式跟墨色一致（整块一个色，对齐网速窗）；按口分色模式用辅助灰。
    /// </summary>
    internal static Color EmptyColor(bool light, string? colorMode)
        => IsMono(colorMode) ? Ink(light) : Dim(light);

    /// <summary>某一格的颜色：单色模式一律用墨色，分色模式按口取色。</summary>
    internal static Color PortColor(int index, bool light, string? colorMode)
    {
        if (IsMono(colorMode)) return Ink(light);
        var table = light ? PortLight : PortDark;
        return table[((index % table.Length) + table.Length) % table.Length];
    }

    /// <summary>字体显示名（菜单/状态行用）：空串或微软雅黑 → 「微软雅黑」。</summary>
    internal static string FontDisplayName(string? configured)
    {
        var n = Settings.NormalizeTaskbarFontName(configured);
        return n.Length > 0 ? n : Settings.TaskbarAlignFont;
    }

    // ---------------- 文本 ----------------

    /// <summary>
    /// 功率数字串：decimals &lt; 0 用现有自动规则（≥100 取整、其余一位小数，同 WattStyle.Format）；
    /// 0/1/2 固定小数位。showUnit 关掉就不带 W；spaceBeforeUnit 在 W 前加一个空格（默认 true → "65.0 W"）。
    /// </summary>
    internal static string FormatWatts(double watts, int decimals, bool showUnit, bool spaceBeforeUnit)
    {
        if (double.IsNaN(watts) || double.IsInfinity(watts)) return "--";
        if (watts < 0) watts = 0;
        string num = decimals is 0 or 1 or 2
            ? watts.ToString("F" + decimals)
            : WattStyle.Format(watts);
        if (!showUnit) return num;
        return num + (spaceBeforeUnit ? " " : "") + "W";
    }

    /// <summary>
    /// 竖列固定宽度用的模板串：自动挡量 "188.8"（三位整数 + 一位小数，覆盖 ≥100 取整的情况），
    /// 固定 0/1/2 位分别量 "188" / "188.8" / "188.88"；带不带 W 跟当前设置一致（默认 "188.8 W"）。
    /// 模板与数据无关，所以数字怎么变列宽都不动。
    /// </summary>
    internal static string ValueTemplate(int decimals, bool showUnit, bool spaceBeforeUnit)
    {
        string num = decimals switch
        {
            0 => "188",
            1 => "188.8",
            2 => "188.88",
            _ => "188.8",
        };
        if (!showUnit) return num;
        return num + (spaceBeforeUnit ? " " : "") + "W";
    }

    // ---------------- 字号 / 间距（dip） ----------------

    /// <summary>自动档字号固定 12 dip（与任务栏高度无关；矮任务栏由 <see cref="FitEmDip"/> 兜底降档）。</summary>
    internal static int EmDipForHeight(double tbHDip) => AlignEmDip;

    /// <summary>标签与数值同字号（对齐网速窗：口名和数字一样大）。</summary>
    internal static int LabelDip(int emDip) => emDip > 0 ? emDip : AlignEmDip;

    /// <summary>一行占的高度（dip）= ceil(字号 × 4/3)：12→16、14→19、16→22（旧 1.34 系数会把 12 算成 16.08 误降档）。</summary>
    internal static int RowHDip(int emDip) => Math.Max(1, (int)Math.Ceiling(emDip * 4.0 / 3.0));

    /// <summary>
    /// 上下边距（dip）：两行排完剩下的高度对半分。
    /// 默认（自动档 / 手动档）：max(0, floor((tbHDip - 2×RowHDip)/2)) → 48dip 下 12 号得 8，40dip 得 4。
    /// 手动档（11/14/16）保字号优先：边距至少留 1 dip（48dip：14→5、16→2；40dip：14→1）。
    /// </summary>
    internal static int MarginVDip(double tbHDip, int emDip, bool manual = false)
    {
        int rest = (int)Math.Floor((tbHDip - 2.0 * RowHDip(emDip)) / 2.0);
        return manual ? Math.Max(1, rest) : Math.Max(0, rest);
    }

    /// <summary>
    /// 想要的字号（dip）：手动档（11/14/16）直接用，否则自动档恒 12。
    /// tbH 是任务栏物理像素，scale = DPI / 96。
    /// </summary>
    internal static int WantedEmDip(int manualDip, int tbH, double scale)
    {
        if (IsManualEm(manualDip)) return manualDip;
        return AlignEmDip;
    }

    /// <summary>
    /// 两行放得下才保留字号，放不下逐 dip 往下降，最小 9：
    ///   自动档：判据 2×RowHDip(em) ≤ tbH_dip（48/40 dip 下 12 号都不降，tbH&lt;32 dip 才降）；
    ///   手动档：优先保字号，允许上下边距收到 1 dip（判据 2×RowHDip(em)+2 ≤ tbH_dip），
    ///           只有收到 1 dip 仍放不下才降字号（如 40dip 上选 16 → 实际 14，30dip 上选 16 → 10）。
    /// 返回实际用的字号（dip，整数）；Describe() 写的是这个实际值。
    /// </summary>
    internal static int FitEmDip(int wantedDip, int tbH, double scale)
    {
        if (scale <= 0) scale = 1;
        double tbHDip = tbH / scale;
        bool manual = IsManualEm(wantedDip);
        int em = Math.Max(MinEmDip, wantedDip);
        int extra = manual ? 2 : 0;            // 手动档保字号：允许上下各留 1 dip 边距
        while (em > MinEmDip && 2 * RowHDip(em) + extra > tbHDip) em--;
        return em;
    }

    /// <summary>
    /// 行间距收敛（dip）：字号先按无行距定死（<see cref="FitEmDip"/>），行间距只是把剩余高度里的一截给两行之间。
    ///   gapMax = tbH_dip − 2×RowHDip(em) − (手动档 ? 2 : 0)；
    ///   实际 gap = 2 × floor(max(0, min(请求, gapMax)) / 2)（取偶数，下限 0）。
    /// 例：48dip/em12 请求 6 → 6；em16（手动 16）请求 6 → 2；40dip/em12 请求 6 → 6；
    /// <paramref name="clamped"/> = 实际值是不是被压小了（设置窗据此把选中 chip 的描边改成警示黄）。
    /// </summary>
    internal static int FitRowGapDip(int wantDip, double tbHDip, int emDip, bool manual, out bool clamped)
    {
        if (wantDip < 0) wantDip = 0;
        double gapMax = tbHDip - 2.0 * RowHDip(emDip) - (manual ? 2 : 0);
        double capped = Math.Min(wantDip, Math.Max(0, gapMax));
        int actual = 2 * (int)Math.Floor(capped / 2.0);
        if (actual < 0) actual = 0;
        clamped = actual != wantDip;
        return actual;
    }

    /// <summary>
    /// 预览 / 没挂上任务栏时用的收敛判定：按 48dip（标准任务栏）算 em 与实际 gap。
    /// 真机上以 <see cref="TaskbarWindow"/> 实际算出来的为准（设置窗走 host.RowGapClamped）。
    /// </summary>
    internal static bool RowGapClampedAt48(int wantDip, int manualFontDip)
    {
        int em = FitEmDip(WantedEmDip(manualFontDip, 48, 1.0), 48, 1.0);
        FitRowGapDip(wantDip, 48, em, IsManualEm(manualFontDip), out bool clamped);
        return clamped;
    }

    // ---------------- 总功率形态（TaskbarShowMode = total） ----------------

    /// <summary>
    /// 总功率着色：单色 → 墨色（深底白 / 浅底黑）；按档分色 → 深色沿用 <see cref="WattStyle.Total"/> 的档色，
    /// 浅色用压深表（#4A5560 / #075985 / #166534 / #92400E / #B91C1C）保证浅底对比度。
    /// 阈值跟 WattStyle.Total 一致：≥100 红、≥60 黄、≥20 绿、&gt;0.05 淡蓝、否则灰。
    /// </summary>
    internal static Color TotalColor(double watts, bool light, string? colorMode)
    {
        if (IsMono(colorMode)) return Ink(light);
        if (double.IsNaN(watts) || double.IsInfinity(watts) || watts <= 0.05) return Dim(light);
        if (!light) return WattStyle.Total(watts);
        if (watts >= 100) return Color.FromArgb(0xB9, 0x1C, 0x1C);
        if (watts >= 60) return Color.FromArgb(0x92, 0x40, 0x0E);
        if (watts >= 20) return Color.FromArgb(0x16, 0x65, 0x34);
        return Color.FromArgb(0x07, 0x59, 0x85);
    }

    /// <summary>
    /// 总功率那一格的文字与颜色：
    ///   未连接 / 陈旧（&gt;15 秒）/ 一个口都没在工作（无读数）→ "--" + 空态色（单色墨色 / 按档分色辅助灰）；
    ///   有读数（含 0W）→ 与分口同一套格式化（"87.2 W"，小数位 / 单位 / 单位前空格共用 TaskbarDecimals 等）+
    ///   <see cref="TotalColor"/>。不写「总」前缀。
    /// </summary>
    internal static (string Text, Color Color) TotalCell(Snapshot snap, DateTime now, Settings s, bool light)
    {
        bool stale = !snap.Connected || snap.At == DateTime.MinValue
                     || (now - snap.At).TotalSeconds > StaleSeconds;
        bool any = false;
        if (!stale)
        {
            for (int i = 0; i < snap.Ports.Length; i++)
            {
                var p = snap.Ports[i];
                if (p is null || !p.Working || !p.Enabled) continue;
                if (snap.C3AMerged && snap.IsMergedFollower(i)) continue;
                any = true;
                break;
            }
        }
        if (stale || !any)
            return ("--", EmptyColor(light, s.TaskbarTotalColorMode));
        double total = snap.TotalWatts;
        string text = FormatWatts(total, s.TaskbarDecimals, s.TaskbarShowUnit, s.TaskbarSpaceBeforeUnit);
        return (text, TotalColor(total, light, s.TaskbarTotalColorMode));
    }

    // ---------------- 格子数据 ----------------

    /// <summary>一格的显示内容：标签（C1/C2/C3/A）、数值串（含单位；无效时 "--"）、颜色、是否占位。</summary>
    internal readonly record struct GridCell(string Label, string Text, Color Color, bool Dim);

    internal static GridCell[] BlankCells(bool light, string? colorMode)
    {
        var cells = new GridCell[CellCount];
        for (int i = 0; i < CellCount; i++)
            cells[i] = new GridCell(Snapshot.PortNames[i], "--", EmptyColor(light, colorMode), true);
        return cells;
    }

    /// <summary>按当前设置拼出四格。数据取这一台设备的 Snapshot（不是所有设备之和）。</summary>
    internal static GridCell[] BuildCells(Snapshot snap, DateTime now, Settings s, bool light)
    {
        var cells = new GridCell[CellCount];
        for (int i = 0; i < CellCount; i++)
            cells[i] = MakeCell(snap, i, now, s.TaskbarDecimals, s.TaskbarShowUnit, s.TaskbarSpaceBeforeUnit,
                                s.TaskbarColorMode, light);
        return cells;
    }

    /// <summary>
    /// 单格内容与颜色（整格同色）：
    ///   未连接 / 数据超过 15 秒没更新 / 这口没读数 / 这口被禁用 → "--"（不带单位）；
    ///   C3+A 合并时从属那一路（A）→ "--"（固件对它报空闲，不能画成 0.0W）；
    ///   空态颜色：单色模式用墨色，按口分色模式用辅助灰（浅 #4A5560 / 深 #9AA0A6）；
    ///   有读数（含 0W）→ 格式化串（默认 "65.0 W"）+ 单色墨色或该口色。
    ///   Dim=true 只表示「这一格是空态」。
    /// </summary>
    internal static GridCell MakeCell(Snapshot snap, int index, DateTime now, int decimals, bool showUnit,
                                     bool spaceBeforeUnit, string? colorMode, bool light)
    {
        string label = Snapshot.PortNames[index];
        var p = index >= 0 && index < snap.Ports.Length ? snap.Ports[index] : null;
        bool stale = !snap.Connected || snap.At == DateTime.MinValue
                     || (now - snap.At).TotalSeconds > StaleSeconds;
        bool blank = stale || p is null || !p.HasData || !p.Enabled
                     || (snap.C3AMerged && snap.IsMergedFollower(index));
        if (blank) return new GridCell(label, "--", EmptyColor(light, colorMode), true);

        string text = FormatWatts(p!.Watts, decimals, showUnit, spaceBeforeUnit);
        return new GridCell(label, text, PortColor(index, light, colorMode), false);
    }
}

/// <summary>
/// 网格的一次测量结果（物理像素）。列宽/行高都在这里定死，数据变化时只换文字不重算 ——
/// 只有任务栏高度、DPI、字体或文字设置变了才重算。
/// </summary>
internal readonly record struct GridMetrics(
    int TbH,
    int EmDip,
    int LabelDip,
    int LabelBoxW,
    int ValueBoxW,
    int LabelGapW,
    int ColGapPx,
    int PadXPx,
    int RowGapPx,
    int MarginVPx,
    int RowH,
    int CellW,
    int WindowW);

/// <summary>总功率单行的一次测量结果（物理像素）：字号、行高、窗口宽。</summary>
internal readonly record struct TotalMetrics(int TbH, int EmDip, float EmPx, int WindowW);
