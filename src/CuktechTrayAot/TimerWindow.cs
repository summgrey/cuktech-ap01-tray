using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;

namespace CuktechTray;

/// <summary>
/// 用户点「加进定时」之后要干的事情（0.6.1）。
///
/// 为什么不在窗口里直接干：单口 + 「N 分钟后」这一种是**写进充电器**的（PIID 9~12，
/// 设备自己到点断电，电脑关着也有效），其它组合得存进 settings 由 TimerService 守着。
/// 前者要连设备、要等回执，属于 TrayApp 的活；窗口只负责问清楚「关哪里 + 什么时候」。
/// </summary>
internal sealed class TimerEditResult
{
    /// <summary>-1 = 关全部口；0..3 = C1 / C2 / C3 / A。</summary>
    public int Port { get; init; } = -1;

    /// <summary>「N 分钟后」的分钟数（只有 DeviceCountdown 或 Kind=after 时有效）。</summary>
    public int Minutes { get; init; } = 30;

    /// <summary>"after" 或 "clock"。</summary>
    public string Kind { get; init; } = "after";

    /// <summary>Kind=clock 时的钟点，例如 "22:30"。</summary>
    public string AtLocal { get; init; } = "";

    public bool Daily { get; init; }

    /// <summary>true = 走设备端倒计时（单口 + N 分钟后）；false = 存进本机由 TimerService 执行。</summary>
    public bool DeviceCountdown { get; init; }

    public DeviceProfile? Profile { get; init; }
}

/// <summary>
/// 「定时关闭」设置窗（0.6.1）。三件事：关哪台、关哪里、什么时候。
///
/// 全自绘的理由跟别的几个窗一样：这程序没有原生控件，也不需要输入法 ——
/// 钟点那格只吃数字和冒号，键盘直接敲就行。
/// </summary>
internal sealed class TimerWindow : WinBase
{
    private const int DesignW = 460;
    private const int PadX = 24;

    private const int TitleY = 18;
    private const int Sub1Y = 50;
    private const int Sub2Y = 68;

    private const int DevLabelY = 98;
    private const int DevChipY = 118;
    private const int DevChipW = 98;

    private const int ActLabelY = 166;
    private const int ActChipY = 186;
    private const int ActChipW = 76;

    private const int WhenLabelY = 234;
    private const int WhenChipY = 254;
    private const int WhenChipW = 97;

    private const int ClockY = 296;
    private const int ClockH = 36;
    private const int ClockBoxW = 110;
    private const int DailyChipW = 96;

    private const int ListLabelY = 352;
    private const int ListY = 372;
    private const int ListRowH = 32;
    private const int ListStep = 34;
    private const int ListMax = 4;
    private const int ListCancelW = 60;

    private const int BtnH = 40;

    // 窗高按「有定时的行数」长出来：列表里只有 1 条就别留 4 条的空位（那种大片空白很难看）
    private int RowsUsed => Math.Max(1, Math.Min(Current?.Timers.Count ?? 0, ListMax));
    private int Note1Y => ListY + ListStep * RowsUsed + 4;
    private int Note2Y => Note1Y + 18;
    private int BtnY => Note2Y + 26;
    private int DesignH => BtnY + BtnH + 24;

    private const int HitNone = -1;
    private const int HitCancel = 1;
    private const int HitOk = 2;
    private const int HitDev = 10;      // 10..13
    private const int HitAct = 20;      // 20..24
    private const int HitWhen = 30;     // 30..33
    private const int HitClock = 40;
    private const int HitDaily = 41;
    private const int HitRowCancel = 50; // 50..53

    private static readonly Color BgTop = Color.FromArgb(34, 38, 45);
    private static readonly Color BgBottom = Color.FromArgb(20, 23, 28);
    private static readonly Color BorderColor = Color.FromArgb(58, 64, 74);
    private static readonly Color Fg = Color.FromArgb(232, 234, 237);
    private static readonly Color Dim = Color.FromArgb(178, 186, 196);
    private static readonly Color Faint = Color.FromArgb(110, 117, 126);
    private static readonly Color InputBg = Color.FromArgb(26, 30, 36);
    private static readonly Color Ok = WattStyle.Ok;

    /// <summary>「什么时候」的四档：前三个是「N 分钟后」，第四个是钟点。</summary>
    private static readonly (string Label, int Minutes)[] AfterChoices =
    {
        ("30 分钟后", 30),
        ("1 小时后", 60),
        ("2 小时后", 120),
    };

    private static readonly int[] PortValues = { -1, 0, 1, 2, 3 };
    private static readonly string[] PortLabels = { "全部口", "C1", "C2", "C3", "A" };

    private readonly Settings _settings;
    private readonly List<DeviceProfile> _devices = new();

    private int _devIndex;
    private int _actIndex;          // 0..4 -> PortValues
    private int _whenIndex;         // 0..2 = AfterChoices；3 = 钟点
    private readonly StringBuilder _clock = new("22:00");
    private bool _daily;

    private int _hover = HitNone;
    private int _press = HitNone;
    private bool _answered;
    private bool _accepted;
    private TimerEditResult? _result;

    private GdiFont _fTitle = null!, _fSub = null!, _fLabel = null!, _fChip = null!,
                    _fRow = null!, _fBtn = null!, _fFoot = null!, _fClock = null!;
    private float _fontBase;

    public TimerWindow(Settings settings, DeviceProfile? focus)
    {
        _settings = settings;
        foreach (var d in settings.Devices)
            if (d.Enabled && d.IsComplete) _devices.Add(d);
        if (focus is not null)
        {
            int i = _devices.IndexOf(focus);
            if (i >= 0) _devIndex = i;
        }

        // 默认「关全部口」——最常用的就是整台断电
        _actIndex = 0;

        CreateWin(DesignW, DesignH, Native.WS_EX_TOOLWINDOW, Native.WS_POPUP, IntPtr.Zero, "timer");
        if (Hwnd == IntPtr.Zero)
        {
            LogSink.Write("[timer] CreateWin 失败 err=" + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            return;
        }
        ApplyScale();
        SetRoundedRegion(S(14));
        LogSink.Write("[timer] 建立 ok 设备数=" + _devices.Count);
    }

    private int S(float v) => (int)(v * Scale);

    private DeviceProfile? Current => _devIndex >= 0 && _devIndex < _devices.Count ? _devices[_devIndex] : null;
    private int Port => PortValues[Math.Clamp(_actIndex, 0, PortValues.Length - 1)];
    private bool IsClock => _whenIndex == 3;
    private bool IsDeviceCountdown => !IsClock && Port >= 0;

    private void DisposeFonts()
    {
        _fTitle?.Dispose(); _fSub?.Dispose(); _fLabel?.Dispose(); _fChip?.Dispose();
        _fRow?.Dispose(); _fBtn?.Dispose(); _fFoot?.Dispose(); _fClock?.Dispose();
    }

    private void ApplyScale()
    {
        DisposeFonts();
        float s = Scale;
        float fb = _fontBase > 0f ? _fontBase : s;
        _fTitle = GdiFont.Create("Microsoft YaHei UI", 13, s, bold: true, fontBase: fb);
        _fSub = GdiFont.Create("Microsoft YaHei UI", 9.5f, s, fontBase: fb);
        _fLabel = GdiFont.Create("Microsoft YaHei UI", 9.5f, s, bold: true, fontBase: fb);
        _fChip = GdiFont.Create("Microsoft YaHei UI", 10, s, fontBase: fb);
        _fRow = GdiFont.Create("Microsoft YaHei UI", 10, s, fontBase: fb);
        _fClock = GdiFont.Create("Consolas", 12, s, fontBase: fb);
        _fBtn = GdiFont.Create("Microsoft YaHei UI", 10.5f, s, bold: true, fontBase: fb);
        _fFoot = GdiFont.Create("Microsoft YaHei UI", 9, s, fontBase: fb);
        Native.SetWindowPos(Hwnd, IntPtr.Zero, 0, 0, S(DesignW), S(DesignH),
            Native.SWP_NOMOVE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        Invalidate();
    }

    protected override void OnDpiChanged(float scale, Native.RECT suggested)
    {
        ApplyScale();
        SetRoundedRegion(S(14));
    }

    // ==================== 模态流程 ====================

    /// <summary>弹出来等用户定：null = 取消。</summary>
    public TimerEditResult? Ask()
    {
        if (!IsValid) return null;
        ShowCentered();
        LogSink.Write("[timer] 显示定时关闭窗口");

        while (!_answered && IsValid)
        {
            int r = Native.GetMessageW(out var msg, IntPtr.Zero, 0, 0);
            if (r == 0 || r == -1) break;
            Native.TranslateMessage(ref msg);
            Native.DispatchMessageW(ref msg);
        }

        if (IsValid) Native.DestroyWindow(Hwnd);
        LogSink.Write("[timer] 结果=" + (_accepted && _result is not null ? Describe(_result) : "取消"));
        return _accepted ? _result : null;
    }

    private void ShowCentered()
    {
        int w = S(DesignW), h = S(DesignH);
        int x = 200, y = 200;
        if (Native.GetCursorPos(out var pt))
        {
            IntPtr mon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
            var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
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

    // ==================== 命中区 ====================

    private static Rectangle ChipRow(int y, int w, int i, int gap = 6) =>
        new Rectangle(0, y, w, 32);   // 占位，实际由 ChipRect 算

    private Rectangle ChipRect(int x, int y, int w, int h) => new(x, y, w, h);

    private Rectangle DevChip(int i) => new(S(PadX) + S(DevChipW + 6) * i, S(DevChipY), S(DevChipW), S(32));
    private Rectangle ActChip(int i) => new(S(PadX) + S(ActChipW + 6) * i, S(ActChipY), S(ActChipW), S(32));
    private Rectangle WhenChip(int i) => new(S(PadX) + S(WhenChipW + 6) * i, S(WhenChipY), S(WhenChipW), S(32));
    private Rectangle ClockBox() => new(S(PadX), S(ClockY), S(ClockBoxW), S(ClockH));
    private Rectangle DailyChip() => new(S(PadX + ClockBoxW + 12), S(ClockY), S(DailyChipW), S(ClockH));
    private Rectangle RowRect(int i) => new(S(PadX), S(ListY + ListStep * i), S(DesignW - PadX * 2), S(ListRowH));
    private Rectangle RowCancel(int i) =>
        new(S(DesignW - PadX - ListCancelW), S(ListY + ListStep * i + 4), S(ListCancelW), S(ListRowH - 8));
    private Rectangle CancelRect() => new(S(DesignW - PadX - 100), S(BtnY), S(100), S(BtnH));
    private Rectangle OkRect() => new(S(DesignW - PadX - 100 - 8 - 124), S(BtnY), S(124), S(BtnH));

    private int HitTest(int x, int y)
    {
        if (OkRect().Contains(x, y)) return HitOk;
        if (CancelRect().Contains(x, y)) return HitCancel;

        int dn = Math.Min(_devices.Count, 4);
        for (int i = 0; i < dn; i++) if (DevChip(i).Contains(x, y)) return HitDev + i;
        for (int i = 0; i < PortValues.Length; i++) if (ActChip(i).Contains(x, y)) return HitAct + i;
        for (int i = 0; i < 4; i++) if (WhenChip(i).Contains(x, y)) return HitWhen + i;

        if (IsClock)
        {
            if (ClockBox().Contains(x, y)) return HitClock;
            if (DailyChip().Contains(x, y)) return HitDaily;
        }

        var timers = Current?.Timers;
        int rn = timers is null ? 0 : Math.Min(timers.Count, ListMax);
        for (int i = 0; i < rn; i++) if (RowCancel(i).Contains(x, y)) return HitRowCancel + i;

        return HitNone;
    }

    protected override bool WantsHandCursor(int x, int y) => HitTest(x, y) != HitNone;

    protected override void OnMouseMove(int x, int y, bool entering)
    {
        int h = HitTest(x, y);
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave()
    {
        if (_hover != HitNone) { _hover = HitNone; Invalidate(); }
    }

    protected override void OnLeftDown(int x, int y) => _press = HitTest(x, y);

    protected override void OnLeftUp(int x, int y)
    {
        int h = HitTest(x, y);
        int p = _press;
        _press = HitNone;
        if (p == HitNone || h != p) return;

        if (p == HitOk) { Confirm(); return; }
        if (p == HitCancel) { Cancel(); return; }

        if (p >= HitDev && p < HitDev + 4) { _devIndex = p - HitDev; Invalidate(); return; }
        if (p >= HitAct && p < HitAct + PortValues.Length) { _actIndex = p - HitAct; Invalidate(); return; }
        if (p >= HitWhen && p < HitWhen + 4) { _whenIndex = p - HitWhen; Invalidate(); return; }
        if (p == HitDaily) { _daily = !_daily; Invalidate(); return; }

        if (p >= HitRowCancel && p < HitRowCancel + ListMax)
        {
            int i = p - HitRowCancel;
            var timers = Current?.Timers;
            if (timers is not null && i < timers.Count)
            {
                var gone = timers[i];
                timers.RemoveAt(i);
                _settings.Save();
                LogSink.Write("[timer] 取消一条 " + gone.WhenLabel + " " + gone.WhatLabel);
                ApplyScale();       // 行数少了，窗口跟着变矮
            }
            Invalidate();
        }
    }

    protected override void OnChar(char c)
    {
        if (!IsClock) return;
        if (c is >= '0' and <= '9' || c == ':')
        {
            if (_clock.Length >= 5) return;
            // 冒号只允许在第 3 个位置（22:30 这种）
            if (c == ':' && _clock.Length != 2) return;
            _clock.Append(c);
            Invalidate();
        }
        else if (c == 8)                                 // 退格
        {
            if (_clock.Length > 0) { _clock.Length--; Invalidate(); }
        }
    }

    protected override void OnKeyDown(int vk)
    {
        switch (vk)
        {
            case 27: Cancel(); break;
            case 13: Confirm(); break;
            case 8:
                if (IsClock && _clock.Length > 0) { _clock.Length--; Invalidate(); }
                break;
        }
    }

    protected override bool OnClose()
    {
        Cancel();
        return false;
    }

    private void Confirm()
    {
        if (_answered) return;
        if (IsClock && !TryParseClock(_clock.ToString(), out _, out _)) return;   // 钟点没填对就不放行

        string at = IsClock ? NormalizeClock(_clock.ToString()) : "";
        _result = new TimerEditResult
        {
            Port = Port,
            Minutes = IsClock ? 0 : AfterChoices[Math.Clamp(_whenIndex, 0, 2)].Minutes,
            Kind = IsClock ? "clock" : "after",
            AtLocal = at,
            Daily = IsClock && _daily,
            DeviceCountdown = IsDeviceCountdown,
            Profile = Current,
        };
        _accepted = true;
        _answered = true;
        if (IsValid) Native.DestroyWindow(Hwnd);
    }

    private void Cancel()
    {
        if (_answered) return;
        _accepted = false;
        _answered = true;
        if (IsValid) Native.DestroyWindow(Hwnd);
    }

    public override void Dispose()
    {
        DisposeFonts();
        base.Dispose();
    }

    // ==================== 文案 ====================

    private static bool TryParseClock(string text, out int hh, out int mm)
    {
        hh = 0; mm = 0;
        var parts = (text ?? "").Trim().Split(':');
        if (parts.Length != 2) return false;
        return int.TryParse(parts[0], out hh) && int.TryParse(parts[1], out mm)
               && hh is >= 0 and <= 23 && mm is >= 0 and <= 59;
    }

    private static string NormalizeClock(string text)
    {
        if (!TryParseClock(text, out int hh, out int mm)) return "22:00";
        return hh.ToString("00") + ":" + mm.ToString("00");
    }

    private static string Describe(TimerEditResult r)
    {
        string what = r.Port < 0 || r.Port > 3 ? "关全部口" : "关 " + Snapshot.PortNames[r.Port];
        string when = r.Kind == "after"
            ? r.Minutes + " 分钟后"
            : (r.Daily ? "每天 " : "今天 ") + r.AtLocal;
        return when + " " + what;
    }

    // ==================== 诊断渲染 ====================

    /// <summary>诊断渲染用：把「钟点」那一档选上、填个像样的时间，好让整屏都被画到。</summary>
    internal void UseDemoData()
    {
        _whenIndex = 3;
        _daily = true;
        _clock.Clear();
        _clock.Append("22:30");
        Invalidate();
    }

    internal void ForceScale(float scale, float fontBase = 1.25f)
    {
        if (scale < 0.5f || scale > 4f) return;
        Scale = scale;
        _fontBase = fontBase > 0f ? fontBase : scale;
        ApplyScale();
    }

    public void SaveRender(string path)
    {
        int w = Math.Max(1, S(DesignW)), h = Math.Max(1, S(DesignH));
        int ow = Width, oh = Height;
        Width = w;
        Height = h;
        try
        {
            using var surf = Surface.Create(w, h);
            if (surf is null) return;
            surf.G.Clear(BgBottom);
            Paint(surf.G);
            using var bmp = surf.ToBitmap();
            using var shot = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g2 = Graphics.FromImage(shot))
            {
                g2.Clear(Color.Transparent);
                using var clip = RoundRect(new RectangleF(0, 0, w, h), 14 * Scale);
                g2.SetClip(clip);
                g2.DrawImage(bmp, 0, 0, w, h);
            }
            using var ms = new MemoryStream();
            shot.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            File.WriteAllBytes(path, ms.ToArray());
            LogSink.Write("[timer] rendered " + path + " (" + w + "x" + h + ")");
        }
        finally
        {
            try { Native.SetWindowPos(Hwnd, IntPtr.Zero, 0, 0, ow, oh, Native.SWP_NOMOVE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE); }
            catch { }
        }
    }

    // ==================== 绘制 ====================

    private Color Backdrop(int y)
    {
        int h = Math.Max(1, Height);
        float t = Math.Clamp(y / (float)h, 0f, 1f);
        return Color.FromArgb(
            (int)Math.Round(BgTop.R + (BgBottom.R - BgTop.R) * t),
            (int)Math.Round(BgTop.G + (BgBottom.G - BgTop.G) * t),
            (int)Math.Round(BgTop.B + (BgBottom.B - BgTop.B) * t));
    }

    private void Text(Graphics g, string? text, GdiFont font, Color color, int x, int y, int w, int h)
    {
        if (string.IsNullOrEmpty(text)) return;
        Color c = color.A < 255 ? GdiText.Blend(color, Backdrop(y + h / 2)) : color;
        GdiText.Draw(g, text, font, c, new Rectangle(x, y, w, h), TextAnchor.Left, ellipsis: true);
    }

    private void TextC(Graphics g, string? text, GdiFont font, Color color, int x, int y, int w, int h)
    {
        if (string.IsNullOrEmpty(text)) return;
        Color c = color.A < 255 ? GdiText.Blend(color, Backdrop(y + h / 2)) : color;
        GdiText.Draw(g, text, font, c, new Rectangle(x, y, w, h), TextAnchor.Center, ellipsis: true);
    }

    private int Measure(Graphics g, string? text, GdiFont font)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        IntPtr hdc = g.GetHdc();
        try { return font.Measure(text, hdc); }
        finally { g.ReleaseHdc(hdc); }
    }

    private void Chip(Graphics g, Rectangle r, string text, bool selected, bool hover)
    {
        Color fill = selected ? Color.FromArgb(38, 62, 54) : hover ? Color.FromArgb(46, 52, 62) : Color.FromArgb(38, 43, 51);
        Color edge = selected ? Ok : BorderColor;
        Color fg = selected ? Ok : Dim;
        FillRound(g, new RectangleF(r.X, r.Y, r.Width, r.Height), S(7), fill);
        StrokeRound(g, new RectangleF(r.X, r.Y, r.Width, r.Height), S(7), edge, 1f);
        TextC(g, text, _fChip, fg, r.X, r.Y, r.Width, r.Height);
    }

    protected override void Paint(Graphics g)
    {
        int w = Math.Max(1, Width), h = Math.Max(1, Height);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var lg = new LinearGradientBrush(new Rectangle(0, 0, w, h), BgTop, BgBottom, 90f))
            g.FillRectangle(lg, 0, 0, w, h);
        using (var pen = new Pen(BorderColor))
            g.DrawRectangle(pen, 0, 0, w - 1, h - 1);

        int innerW = w - S(PadX * 2);

        Text(g, "定时关闭", _fTitle, Fg, S(PadX), S(TitleY), innerW, S(26));
        Text(g, "到点把输出关掉。只关某口 + 「N 分钟后」会写进充电器，它自己执行，", _fSub, Dim, S(PadX), S(Sub1Y), innerW, S(16));
        Text(g, "电脑关着也有效；其它组合由本机的托盘程序守着，电脑得开着。", _fSub, Faint, S(PadX), S(Sub2Y), innerW, S(16));

        // 哪台
        Text(g, "哪台", _fLabel, Dim, S(PadX), S(DevLabelY), innerW, S(16));
        int dn = Math.Min(_devices.Count, 4);
        for (int i = 0; i < dn; i++)
        {
            string name = _devices[i].DisplayName;
            Chip(g, DevChip(i), name, _devIndex == i, _hover == HitDev + i);
        }
        if (dn == 0)
            Text(g, "还没有配对任何设备 —— 先扫码配对再来定时。", _fSub, Faint, S(PadX), S(DevChipY), innerW, S(32));

        // 关哪里
        Text(g, "关哪里", _fLabel, Dim, S(PadX), S(ActLabelY), innerW, S(16));
        for (int i = 0; i < PortValues.Length; i++)
            Chip(g, ActChip(i), PortLabels[i], _actIndex == i, _hover == HitAct + i);

        // 什么时候
        Text(g, "什么时候", _fLabel, Dim, S(PadX), S(WhenLabelY), innerW, S(16));
        for (int i = 0; i < 3; i++)
            Chip(g, WhenChip(i), AfterChoices[i].Label, _whenIndex == i, _hover == HitWhen + i);
        Chip(g, WhenChip(3), "钟点…", _whenIndex == 3, _hover == HitWhen + 3);

        // 钟点行
        if (IsClock)
        {
            var box = ClockBox();
            bool focus = _hover == HitClock;
            using (var path = RoundRect(new RectangleF(box.X, box.Y, box.Width, box.Height), S(8)))
            {
                using var back = new SolidBrush(InputBg);
                g.FillPath(back, path);
                using var pen = new Pen(focus ? Color.FromArgb(86, 96, 110) : BorderColor, 1f);
                g.DrawPath(pen, path);
            }
            string shown = _clock.ToString();
            Text(g, shown, _fClock, Fg, box.X + S(12), box.Y, box.Width - S(24), box.Height);
            int caretX = box.X + S(12) + Measure(g, shown, _fClock) + S(1);
            using (var pen = new Pen(Ok, Math.Max(1f, S(1.4f))))
                g.DrawLine(pen, caretX, box.Y + S(9), caretX, box.Y + box.Height - S(9));

            Chip(g, DailyChip(), _daily ? "每天这个点" : "只这一次", _daily, _hover == HitDaily);
            Text(g, "24 小时制，点一下框直接改", _fFoot, Faint,
                 S(PadX + ClockBoxW + 12 + DailyChipW + 12), S(ClockY), S(120), S(ClockH));
        }

        // 已经定下的
        Text(g, "已经定下的", _fLabel, Dim, S(PadX), S(ListLabelY), innerW, S(16));
        var timers = Current?.Timers;
        int shown2 = timers is null ? 0 : Math.Min(timers.Count, ListMax);
        if (shown2 == 0)
        {
            Text(g, "还没有。上面选好之后点右边的「加进定时」。", _fSub, Faint, S(PadX), S(ListY), innerW, S(ListRowH));
        }
        else
        {
            for (int i = 0; i < shown2; i++)
            {
                var t = timers![i];
                var row = RowRect(i);
                FillRound(g, new RectangleF(row.X, row.Y, row.Width, row.Height), S(7), Color.FromArgb(30, 34, 41));
                StrokeRound(g, new RectangleF(row.X, row.Y, row.Width, row.Height), S(7), BorderColor, 1f);
                Text(g, t.WhenLabel + " · " + t.WhatLabel, _fRow, Fg,
                     row.X + S(12), row.Y, row.Width - S(ListCancelW) - S(28), row.Height);
                var cb = RowCancel(i);
                bool hover = _hover == HitRowCancel + i;
                FillRound(g, new RectangleF(cb.X, cb.Y, cb.Width, cb.Height), S(6),
                    hover ? Color.FromArgb(58, 46, 46) : Color.FromArgb(40, 44, 52));
                TextC(g, "取消", _fFoot, hover ? Color.FromArgb(240, 160, 150) : Faint, cb.X, cb.Y, cb.Width, cb.Height);
            }
            if (timers!.Count > ListMax)
                Text(g, "还有 " + (timers.Count - ListMax) + " 条没列出来（这条最多只显示 4 条）", _fFoot, Faint,
                     S(PadX), S(ListY + ListStep * ListMax), innerW, S(16));
        }

        // 结果预演：说清楚这条到底谁会执行
        string p1, p2;
        if (IsDeviceCountdown)
        {
            string port = PortLabels[_actIndex];
            p1 = "会写进充电器：" + AfterChoices[Math.Clamp(_whenIndex, 0, 2)].Minutes + " 分钟后关 " + port
                 + "（设备自己执行，电脑关了也有效）。";
        }
        else
        {
            string what = Port < 0 ? "关全部口" : "关 " + PortLabels[_actIndex];
            string when = IsClock
                ? (_daily ? "每天 " : "今天 ") + NormalizeClock(_clock.ToString())
                : AfterChoices[Math.Clamp(_whenIndex, 0, 2)].Minutes + " 分钟后";
            p1 = "由本机执行：" + when + " " + what + "（电脑得开着、托盘程序得在跑）。";
        }
        p2 = Port < 0 ? "关掉之后要恢复，点面板控制页那排开关就行。" : "关掉之后要恢复，点面板控制页对应的开关就行。";
        Text(g, p1, _fSub, Faint, S(PadX), S(Note1Y), innerW, S(16));
        Text(g, p2, _fSub, Faint, S(PadX), S(Note2Y), innerW, S(16));

        // 按钮
        var cancel = CancelRect();
        FillRound(g, new RectangleF(cancel.X, cancel.Y, cancel.Width, cancel.Height), S(7),
            _hover == HitCancel ? Color.FromArgb(46, 52, 62) : Color.FromArgb(38, 43, 51));
        StrokeRound(g, new RectangleF(cancel.X, cancel.Y, cancel.Width, cancel.Height), S(7), BorderColor, 1f);
        TextC(g, "关闭", _fBtn, Dim, cancel.X, cancel.Y, cancel.Width, cancel.Height);

        var ok = OkRect();
        bool allow = !IsClock || TryParseClock(_clock.ToString(), out _, out _);
        Color okFill = !allow ? Color.FromArgb(60, 68, 76)
                              : _hover == HitOk ? Color.FromArgb(74, 226, 172) : Ok;
        FillRound(g, new RectangleF(ok.X, ok.Y, ok.Width, ok.Height), S(7), okFill);
        TextC(g, "加进定时", _fBtn, Color.FromArgb(14, 20, 18), ok.X, ok.Y, ok.Width, ok.Height);
    }
}
