namespace CuktechTray;

/// <summary>
/// 一条菜单项。Sub 非空就是子菜单，Click 是点下去要做的事。
/// </summary>
internal sealed class MenuEntry
{
    public string Text = string.Empty;
    public bool IsSeparator;

    /// <summary>true = 多选项（画系统原生对勾）。</summary>
    public bool Checked;

    /// <summary>单选样式：左边画圆点而不是勾。用在一组互斥的选项上（位置档位、大小档位）。</summary>
    public bool Radio;

    /// <summary>行首那颗小红点：表示「这条菜单上有事要你注意」（现在只用在「检查更新」有新版本时）。</summary>
    public bool Dot;
    public bool Enabled = true;
    public bool Bold;
    public Action? Click;
    public MenuEntry[]? Sub;

    public bool HasSub => Sub is { Length: > 0 };

    public static MenuEntry Item(string text, Action? click = null) => new() { Text = text, Click = click };
    public static MenuEntry BoldItem(string text, Action? click = null) => new() { Text = text, Click = click, Bold = true };
    public static MenuEntry CheckItem(string text, bool on, Action? click = null) => new() { Text = text, Checked = on, Click = click };
    public static MenuEntry RadioItem(string text, bool on, Action? click = null) => new() { Text = text, Checked = on, Radio = true, Click = click };
    public static MenuEntry Dim(string text) => new() { Text = text, Enabled = false };
    public static MenuEntry DotItem(string text, Action? click = null) => new() { Text = text, Click = click, Dot = true };
    public static MenuEntry Sep() => new() { IsSeparator = true };
    public static MenuEntry WithSub(string text, params MenuEntry[] items) => new() { Text = text, Sub = items };
}

/// <summary>
/// 托盘右键菜单。0.5.6 起不再自己开窗口画：直接 CreatePopupMenu + TrackPopupMenuEx，
/// 菜单窗口（类名 #32768）由系统创建，子菜单展开/收起、键盘上下与左右、Esc、点击外部关闭、
/// 高 DPI 缩放、无障碍朗读全部归 user32 管。
///
/// 为什么换掉原来的自绘菜单（MenuWindow.cs）：自绘版靠「根菜单 SetCapture 一把抓」来接收子菜单上的
/// 鼠标，而 WinBase 在 WM_LBUTTONUP 里会 ReleaseCapture，于是「点父项打开子菜单 → 松手」这一步之后
/// 捕获就没了；子菜单窗口自己又不处理点击（它只转发），结果子菜单里任何一项都点不动。
/// 系统菜单天然没有这个问题，观感也跟 TranslucentTB 那类原生托盘菜单一致（深色模式自动深色）。
/// </summary>
internal static class NativeMenu
{
    // 菜单项 id → 要做的事。id 只在这一次弹出期间有效，Show 前后都清空。
    private static readonly Dictionary<int, Action?> Actions = new();
    private static int _nextId = 1000;

    // 菜单现在是不是开着（TrackPopupMenuEx 自带模态消息循环，开着的时候它会一直卡在这一句里）
    private static int _open;

    /// <summary>
    /// 在屏幕坐标 (sx, sy) 弹出菜单，用户选完就执行对应动作。
    /// 这个调用会阻塞到菜单关闭（TrackPopupMenuEx 自带消息循环），跟 WinForms 的 TrackPopupMenu 一样。
    /// </summary>
    public static void Show(IntPtr owner, MenuEntry[] items, int sx, int sy)
    {
        if (_open != 0)
        {
            LogSink.Write("[menu] 上一个菜单还开着，忽略这次");
            return;
        }
        _open = 1;
        Actions.Clear();
        IntPtr menu = Build(items);
        if (menu == IntPtr.Zero) { _open = 0; return; }

        IntPtr prev = IntPtr.Zero;
        try
        {
            prev = Native.GetForegroundWindow();
            Native.SetForegroundWindow(owner);
            int cmd = Native.TrackPopupMenuEx(menu,
                Native.TPM_RETURNCMD | Native.TPM_RIGHTBUTTON | Native.TPM_NONOTIFY, sx, sy, owner, IntPtr.Zero);
            // 菜单关闭后补一条空消息，避免「点完之后第一下点击被吞」的老毛病。
            Native.PostMessageW(owner, Native.WM_NULL, IntPtr.Zero, IntPtr.Zero);
            LogSink.Write("[menu] closed cmd=" + cmd);
            if (cmd > 0 && Actions.TryGetValue(cmd, out var act) && act is not null)
            {
                try
                {
                    act();
                }
                catch (Exception ex)
                {
                    LogSink.Write("[menu] 菜单动作异常: " + ex);
                }
            }
        }
        finally
        {
            _open = 0;
            Native.DestroyMenu(menu);
            Actions.Clear();
            // 把前台还给菜单弹出前那个窗口（issue #11 三(c)）。
            // 以前只有「点开又关掉」时才还，选中菜单项之后就不还了 —— owner 是我们自己的隐藏宿主窗口，
            // 它一直占着前台的话，之后键盘输入全落在它身上（输入法也跟着错乱），
            // 用户看到的就是「点完菜单，打字没反应」。所以不管选没选，最后都还。
            if (prev != IntPtr.Zero && prev != owner && Native.IsWindow(prev))
            {
                try { Native.SetForegroundWindow(prev); } catch { /* 还不了就算了，别影响退出 */ }
            }
        }
    }

    public static bool IsOpen => _open != 0;   // 系统菜单自己管生命周期，但「开着没有」得记着

    public static void CloseAll() { }     // 同上：没有需要自己关的窗口了

    /// <summary>菜单项最长多少字。系统菜单不会自动折行/截断，长的一条能把菜单撑到屏幕外。</summary>
    private const int MaxLabelChars = 76;

    /// <summary>
    /// 把菜单项文字整理成能交给 Win32 的样子：
    /// ① Win32 把 &amp; 当助记符前缀（「&amp;」后面那个字母会被画上下划线并吃掉），
    ///    设备名、状态行里任意一个 &amp; 都会让文字少一个字符 —— 要写成 &amp;&amp; 才是字面量；
    /// ② 太长的截断加省略号，否则整条菜单超出屏幕右边被裁掉（issue #11 第三节 2 说的「文字截断」）。
    /// </summary>
    private static string Label(string? text)
    {
        string s = text ?? string.Empty;
        if (s.Length > MaxLabelChars) s = s.Substring(0, MaxLabelChars - 1) + "…";
        return s.Replace("&", "&&");
    }

    private static IntPtr Build(MenuEntry[] items)
    {
        IntPtr menu = Native.CreatePopupMenu();
        if (menu == IntPtr.Zero) return IntPtr.Zero;

        bool radioGroup = false;
        foreach (var e in items) if (e.Radio) radioGroup = true;
        if (radioGroup) Native.SetRadioCheck(menu, true);

        // 默认项的位置按「本层」算：以前把同一个 ref defaultPos 递归传给子菜单，
        // 子菜单里那条加粗项的下标会被当成父菜单的下标，父菜单的默认项就指错了（甚至指到分隔线上）。
        int defaultPos = -1;

        for (int i = 0; i < items.Length; i++)
        {
            var e = items[i];
            if (e.IsSeparator)
            {
                // 开头/结尾的分隔线不画（条件拼菜单时很容易多出来一条，画出来像是个空项）
                if (i == 0 || i == items.Length - 1) continue;
                Native.AppendMenuW(menu, Native.MF_SEPARATOR, UIntPtr.Zero, null);
                continue;
            }

            if (e.HasSub)
            {
                var sub = Build(e.Sub!);
                if (sub == IntPtr.Zero) continue;
                uint flags = Native.MF_POPUP | (e.Enabled ? 0u : Native.MF_GRAYED);
                Native.AppendMenuW(menu, flags, new UIntPtr((ulong)sub.ToInt64()), Label(e.Text));
                continue;
            }

            uint itemFlags = Native.MF_STRING;
            if (e.Checked) itemFlags |= Native.MF_CHECKED;
            if (!e.Enabled) itemFlags |= Native.MF_GRAYED;
            // 加粗用 MF_DEFAULT 直接打在项上：SetMenuDefaultItem 对弹出来的右键菜单不一定生效，
            // 「显示功率面板」本来该像系统默认项那样加粗，之前实测没加粗就是这里的原因。
            if (e.Bold)
            {
                itemFlags |= Native.MF_DEFAULT;
                if (defaultPos < 0) defaultPos = i;
            }

            int id = _nextId++;
            Actions[id] = e.Click;
            string text = Label(e.Dot ? "● " + e.Text : e.Text);
            Native.AppendMenuW(menu, itemFlags, (UIntPtr)(uint)id, text);
        }

        if (defaultPos >= 0) Native.SetMenuDefaultItem(menu, (uint)defaultPos, 1);
        return menu;
    }
}
