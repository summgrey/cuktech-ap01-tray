using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;

namespace CuktechTray;

/// <summary>
/// 给一台充电器改名的单行输入窗（0.6.0 多设备要用）。
///
/// 为什么自己画：这个程序一个原生控件都没有（全自绘 + 无 WinForms），
/// 拉一个 EDIT 进来要为它单独处理字体、DPI、主题、消息，反而更乱。
/// 代价是没有输入法支持 —— 所以「Ctrl+V 粘贴」是主要输入途径（复制好「书房」再粘进来），
/// 键盘直接敲只覆盖 ASCII。这一点在窗口里明写了，不留悬念。
/// </summary>
internal sealed class RenameWindow : WinBase
{
    private const int DesignW = 460;
    private const int DesignH = 200;
    private const int PadX = 24;
    private const int InputY = 90;
    private const int InputH = 40;
    private const int BtnY = 152;
    private const int BtnH = 34;
    private const int MaxChars = 16;

    private const int HitNone = -1;
    private const int HitOk = 1;
    private const int HitCancel = 2;
    private const int HitAuto = 3;
    private const int HitInput = 4;

    private static readonly Color BgTop = Color.FromArgb(34, 38, 45);
    private static readonly Color BgBottom = Color.FromArgb(20, 23, 28);
    private static readonly Color BorderColor = Color.FromArgb(58, 64, 74);
    private static readonly Color Fg = Color.FromArgb(232, 234, 237);
    private static readonly Color Dim = Color.FromArgb(178, 186, 196);
    private static readonly Color Faint = Color.FromArgb(110, 117, 126);
    private static readonly Color InputBg = Color.FromArgb(26, 30, 36);
    private static readonly Color Ok = WattStyle.Ok;

    private readonly string _mac;
    private readonly StringBuilder _text;

    private int _hover = HitNone;
    private int _press = HitNone;
    private bool _answered;
    private bool _accepted;
    private string _result = string.Empty;

    private GdiFont _fTitle = null!, _fSub = null!, _fInput = null!, _fBtn = null!, _fFoot = null!;
    private float _fontBase;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetKeyState(int vk);

    public RenameWindow(string current, string mac)
    {
        _mac = mac ?? string.Empty;
        _text = new StringBuilder((current ?? string.Empty).Trim());

        CreateWin(DesignW, DesignH, Native.WS_EX_TOOLWINDOW, Native.WS_POPUP, IntPtr.Zero, "rename");
        if (Hwnd == IntPtr.Zero)
        {
            LogSink.Write("[rename] CreateWin 失败 err=" + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            return;
        }
        ApplyScale();
        SetRoundedRegion(S(14));
        LogSink.Write("[rename] 建立 ok 当前名字=「" + _text + "」");
    }

    private int S(float v) => (int)(v * Scale);

    private void DisposeFonts()
    {
        _fTitle?.Dispose(); _fSub?.Dispose(); _fInput?.Dispose(); _fBtn?.Dispose(); _fFoot?.Dispose();
    }

    private void ApplyScale()
    {
        DisposeFonts();
        float s = Scale;
        float fb = _fontBase > 0f ? _fontBase : s;
        _fTitle = GdiFont.Create("Microsoft YaHei UI", 13, s, bold: true, fontBase: fb);
        _fSub = GdiFont.Create("Microsoft YaHei UI", 10, s, fontBase: fb);
        _fInput = GdiFont.Create("Microsoft YaHei UI", 12, s, fontBase: fb);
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

    /// <summary>
    /// 弹出来并挡住，返回用户定下的名字：
    /// null = 取消（什么都没改）；"" = 用自动名（清空）；其它 = 用户自己起的名字。
    /// </summary>
    public string? Ask()
    {
        if (!IsValid) return null;
        ShowCentered();
        LogSink.Write("[rename] 显示改名窗口");

        while (!_answered && IsValid)
        {
            int r = Native.GetMessageW(out var msg, IntPtr.Zero, 0, 0);
            if (r == 0 || r == -1) break;
            Native.TranslateMessage(ref msg);
            Native.DispatchMessageW(ref msg);
        }

        if (IsValid) Native.DestroyWindow(Hwnd);
        LogSink.Write("[rename] 结果=" + (_accepted ? "「" + _result + "」" : "取消"));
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

    private Rectangle InputRect() => new Rectangle(S(PadX), S(InputY), S(DesignW - PadX * 2), S(InputH));
    private Rectangle OkRect() => new Rectangle(S(DesignW - PadX - 100), S(BtnY), S(100), S(BtnH));
    private Rectangle CancelRect() => new Rectangle(S(DesignW - PadX - 100 - 8 - 88), S(BtnY), S(88), S(BtnH));
    private Rectangle AutoRect() => new Rectangle(S(PadX), S(BtnY), S(112), S(BtnH));

    private int HitTest(int x, int y)
    {
        if (OkRect().Contains(x, y)) return HitOk;
        if (CancelRect().Contains(x, y)) return HitCancel;
        if (AutoRect().Contains(x, y)) return HitAuto;
        if (InputRect().Contains(x, y)) return HitInput;
        return HitNone;
    }

    protected override bool WantsHandCursor(int x, int y) => HitTest(x, y) is HitOk or HitCancel or HitAuto;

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
        switch (p)
        {
            case HitOk: Confirm(); break;
            case HitCancel: Cancel(); break;
            case HitAuto: _text.Clear(); Invalidate(); break;   // 只清空，还得点「确定」才生效
        }
    }

    protected override void OnChar(char c)
    {
        if (c < 32 || c == 127) return;              // 控制字符交给 OnKeyDown
        if (_text.Length >= MaxChars) return;
        _text.Append(c);
        Invalidate();
    }

    protected override void OnKeyDown(int vk)
    {
        switch (vk)
        {
            case 27: Cancel(); break;               // Esc
            case 13: Confirm(); break;              // Enter
            case 8:                                 // 退格
                if (_text.Length > 0) { _text.Length--; Invalidate(); }
                break;
            case 86:                                // Ctrl+V：中文只能这样进来（没有 IME）
                if ((GetKeyState(0x11) & 0x8000) != 0) Paste();
                break;
        }
    }

    protected override bool OnClose()
    {
        Cancel();
        return false;
    }

    private void Paste()
    {
        string? t = ReadClipboardText();
        if (string.IsNullOrEmpty(t)) return;
        foreach (char c in t)
        {
            if (c < 32) continue;                   // 换行、制表符一律不要
            if (_text.Length >= MaxChars) break;
            _text.Append(c);
        }
        Invalidate();
    }

    private static string? ReadClipboardText()
    {
        const uint CF_UNICODETEXT = 13;
        if (!Native.IsClipboardFormatAvailable(CF_UNICODETEXT)) return null;
        if (Native.OpenClipboard(IntPtr.Zero) == IntPtr.Zero) return null;
        try
        {
            IntPtr h = Native.GetClipboardData(CF_UNICODETEXT);
            if (h == IntPtr.Zero) return null;
            return System.Runtime.InteropServices.Marshal.PtrToStringUni(h);
        }
        catch (Exception ex)
        {
            LogSink.Write("[rename] 读剪贴板失败: " + ex.Message);
            return null;
        }
        finally { Native.CloseClipboard(); }
    }

    private void Confirm()
    {
        if (_answered) return;
        _result = _text.ToString().Trim();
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

    // ==================== 诊断渲染 ====================

    internal void ForceScale(float scale, float fontBase = 1.25f)
    {
        if (scale < 0.5f || scale > 4f) return;
        Scale = scale;
        _fontBase = fontBase > 0f ? fontBase : scale;
        ApplyScale();
    }

    /// <summary>把当前一帧画进 PNG（会话内自检用，不依赖截图工具）。</summary>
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
            LogSink.Write("[rename] rendered " + path + " (" + w + "x" + h + ")");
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

    private void TextR(Graphics g, string? text, GdiFont font, Color color, int x, int y, int w, int h)
    {
        if (string.IsNullOrEmpty(text)) return;
        Color c = color.A < 255 ? GdiText.Blend(color, Backdrop(y + h / 2)) : color;
        GdiText.Draw(g, text, font, c, new Rectangle(x, y, w, h), TextAnchor.Right, ellipsis: true);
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

    protected override void Paint(Graphics g)
    {
        int w = Math.Max(1, Width), h = Math.Max(1, Height);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var lg = new LinearGradientBrush(new Rectangle(0, 0, w, h), BgTop, BgBottom, 90f))
            g.FillRectangle(lg, 0, 0, w, h);
        using (var pen = new Pen(BorderColor))
            g.DrawRectangle(pen, 0, 0, w - 1, h - 1);

        Text(g, "给这台充电器起个名字", _fTitle, Fg, S(PadX), S(18), w - S(PadX * 2), S(26));
        // 这句原来写成一行，跑到 412 dip 装不下、被省略号切掉了 —— 拆两行更稳
        Text(g, "面板顶栏和托盘菜单里显示的就是这个名字。", _fSub, Dim, S(PadX), S(50), w - S(PadX * 2), S(16));
        Text(g, "想用中文：先在外面复制好，再回来按 Ctrl+V 粘贴。", _fSub, Faint, S(PadX), S(68), w - S(PadX * 2), S(16));

        // 输入框
        var box = InputRect();
        bool focus = _hover == HitInput;
        using (var path = RoundRect(new RectangleF(box.X, box.Y, box.Width, box.Height), S(8)))
        {
            using var back = new SolidBrush(InputBg);
            g.FillPath(back, path);
            using var pen = new Pen(focus ? Color.FromArgb(86, 96, 110) : BorderColor, 1f);
            g.DrawPath(pen, path);
        }

        string shown = _text.ToString();
        int tx = box.X + S(12);
        int tw = box.Width - S(24);
        Text(g, shown.Length == 0 ? "" : shown, _fInput, Fg, tx, box.Y, tw, box.Height);
        if (shown.Length == 0)
            Text(g, "（留空就用自动名，例如「10 号 Ultra · 4455」）", _fInput, Faint, tx, box.Y, tw, box.Height);

        // 光标：固定在文字末尾（这个窗口不支持左右移动光标，够用）
        int caretX = tx + Measure(g, shown, _fInput) + S(1);
        int capTop = box.Y + S(9);
        using (var pen = new Pen(Ok, Math.Max(1f, S(1.4f))))
            g.DrawLine(pen, caretX, capTop, caretX, box.Y + box.Height - S(9));

        int left = MaxChars - _text.Length;
        Text(g, "最多 " + MaxChars + " 个字" + (left > 0 ? "，还能写 " + left + " 个" : ""), _fFoot, Faint,
             S(PadX), S(134), S(260), S(16));
        if (_mac.Length >= 5)
            TextR(g, "MAC 尾号 " + _mac[^5..], _fFoot, Faint, w - S(PadX) - S(200), S(134), S(200), S(16));

        // 按钮
        var auto = AutoRect();
        FillRound(g, new RectangleF(auto.X, auto.Y, auto.Width, auto.Height), S(7),
            _hover == HitAuto ? Color.FromArgb(46, 52, 62) : Color.FromArgb(38, 43, 51));
        StrokeRound(g, new RectangleF(auto.X, auto.Y, auto.Width, auto.Height), S(7), BorderColor, 1f);
        TextC(g, "用自动名", _fBtn, Dim, auto.X, auto.Y, auto.Width, auto.Height);

        var cancel = CancelRect();
        FillRound(g, new RectangleF(cancel.X, cancel.Y, cancel.Width, cancel.Height), S(7),
            _hover == HitCancel ? Color.FromArgb(46, 52, 62) : Color.FromArgb(38, 43, 51));
        StrokeRound(g, new RectangleF(cancel.X, cancel.Y, cancel.Width, cancel.Height), S(7), BorderColor, 1f);
        TextC(g, "取消", _fBtn, Dim, cancel.X, cancel.Y, cancel.Width, cancel.Height);

        var ok = OkRect();
        Color okFill = _hover == HitOk ? Color.FromArgb(74, 226, 172) : Ok;
        FillRound(g, new RectangleF(ok.X, ok.Y, ok.Width, ok.Height), S(7), okFill);
        TextC(g, "确定", _fBtn, Color.FromArgb(14, 20, 18), ok.X, ok.Y, ok.Width, ok.Height);
    }
}
