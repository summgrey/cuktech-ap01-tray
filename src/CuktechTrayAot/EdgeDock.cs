namespace CuktechTray;

/// <summary>
/// 功率面板贴边 / 收成浮球的纯几何。不碰 Win32，方便 <c>--multi-selftest</c> 直接断言。
///
/// 规则：
/// 松手时窗口离工作区左右边不超过 <see cref="SnapDip"/>（96dpi 像素，调用方按 DPI 放大）就吸过去，
/// 左右优先于上下；已经探出工作区不少于 <see cref="TuckDip"/> 则收成浮球。
/// 浮球是 <see cref="BallDip"/> 的正圆，贴在同一条边上，沿边的位置跟展开后面板的那条自由轴对齐。
/// </summary>
internal enum DockEdge
{
    None = 0,
    Left = 1,
    Right = 2,
    Top = 3,
    Bottom = 4,
}

internal readonly struct WorkArea
{
    public readonly int Left, Top, Right, Bottom;

    public WorkArea(int left, int top, int right, int bottom)
    {
        Left = left;
        Top = top;
        Right = right;
        Bottom = bottom;
    }

    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

internal readonly struct DockLayout
{
    public readonly int X, Y, W, H;

    public DockLayout(int x, int y, int w, int h)
    {
        X = x;
        Y = y;
        W = w;
        H = h;
    }
}

internal static class EdgeDock
{
    /// <summary>离工作区边这么近（含已经压上去）就吸附。96dpi 下的像素。</summary>
    public const int SnapDip = 36;

    /// <summary>窗口探出工作区达到这么多像素，松手就收成浮球，而不是只贴边展开。</summary>
    public const int TuckDip = 48;

    /// <summary>浮球直径（96dpi 像素）。正圆，中间是总功率。</summary>
    public const int BallDip = 56;

    public static string ToKey(DockEdge edge) => edge switch
    {
        DockEdge.Left => "left",
        DockEdge.Right => "right",
        DockEdge.Top => "top",
        DockEdge.Bottom => "bottom",
        _ => "",
    };

    public static DockEdge Parse(string? text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "left" => DockEdge.Left,
        "right" => DockEdge.Right,
        "top" => DockEdge.Top,
        "bottom" => DockEdge.Bottom,
        _ => DockEdge.None,
    };

    public static string SideName(DockEdge edge) => edge switch
    {
        DockEdge.Left => "左边",
        DockEdge.Right => "右边",
        DockEdge.Top => "上边",
        DockEdge.Bottom => "下边",
        _ => "边缘",
    };

    /// <summary>
    /// 松手时该贴哪一边。<paramref name="tuck"/> 为 true 表示该收成浮球。
    /// 左右和上下同时够得着时归左右（产品要求左右优先）。
    /// </summary>
    public static bool TrySnap(int x, int y, int w, int h, WorkArea work, int snapPx, int tuckPx,
        out DockEdge edge, out bool tuck)
    {
        edge = DockEdge.None;
        tuck = false;
        if (w <= 0 || h <= 0 || work.IsEmpty) return false;

        int dL = x - work.Left;
        int dR = work.Right - (x + w);
        int dT = y - work.Top;
        int dB = work.Bottom - (y + h);

        DockEdge? hor = Closer(dL, DockEdge.Left, dR, DockEdge.Right, snapPx);
        DockEdge? ver = Closer(dT, DockEdge.Top, dB, DockEdge.Bottom, snapPx);
        if (hor is { } hEdge) edge = hEdge;
        else if (ver is { } vEdge) edge = vEdge;
        else return false;

        int d = edge switch
        {
            DockEdge.Left => dL,
            DockEdge.Right => dR,
            DockEdge.Top => dT,
            _ => dB,
        };
        tuck = d <= -tuckPx;
        return true;
    }

    /// <summary>还没贴边时，菜单「收成浮球」挑离窗口最近的一边。距离一样时左右优先于上下。</summary>
    public static DockEdge Nearest(int x, int y, int w, int h, WorkArea work)
    {
        if (work.IsEmpty) return DockEdge.Right;
        int dL = Math.Abs(x - work.Left);
        int dR = Math.Abs(work.Right - (x + w));
        int dT = Math.Abs(y - work.Top);
        int dB = Math.Abs(work.Bottom - (y + h));
        int bestH = Math.Min(dL, dR);
        int bestV = Math.Min(dT, dB);
        if (bestH <= bestV) return dL <= dR ? DockEdge.Left : DockEdge.Right;
        return dT <= dB ? DockEdge.Top : DockEdge.Bottom;
    }

    /// <summary>
    /// 贴边之后的窗口矩形。<paramref name="along"/> 是自由轴上的期望起点
    /// （左右贴边 = 顶边 Y，上下贴边 = 左边 X）。<see cref="int.MinValue"/> 表示沿这条边居中。
    /// 展开和浮球各自按自己的尺寸夹进工作区，所以浮球可以比展开后面板更靠尽头。
    /// </summary>
    public static DockLayout Place(DockEdge edge, bool ball, int along, int fullW, int fullH, int ballPx, WorkArea work)
    {
        int w = ball ? ballPx : fullW;
        int h = ball ? ballPx : fullH;
        if (w < 1) w = 1;
        if (h < 1) h = 1;
        switch (edge)
        {
            case DockEdge.Left:
                return new DockLayout(work.Left, FitAlong(along, work.Top, work.Bottom, h), w, h);
            case DockEdge.Right:
                return new DockLayout(work.Right - w, FitAlong(along, work.Top, work.Bottom, h), w, h);
            case DockEdge.Top:
                return new DockLayout(FitAlong(along, work.Left, work.Right, w), work.Top, w, h);
            case DockEdge.Bottom:
                return new DockLayout(FitAlong(along, work.Left, work.Right, w), work.Bottom - h, w, h);
            default:
                return new DockLayout(0, 0, fullW, fullH);
        }
    }

    /// <summary><c>--multi-selftest</c> 用。失败时 <paramref name="report"/> 里是哪一条没对上。</summary>
    public static bool SelfCheck(out string report)
    {
        var sb = new System.Text.StringBuilder();
        int bad = 0;
        void Check(string name, bool ok)
        {
            if (ok) return;
            bad++;
            sb.AppendLine("FAIL " + name);
        }

        var work = new WorkArea(0, 0, 1920, 1040);
        const int fw = 320, fh = 404, ball = BallDip;

        Check("parse empty", Parse("") == DockEdge.None && Parse(null) == DockEdge.None && Parse("middle") == DockEdge.None);
        Check("parse left", Parse("Left") == DockEdge.Left && ToKey(DockEdge.Left) == "left");
        Check("parse roundtrip", Parse(ToKey(DockEdge.Right)) == DockEdge.Right
            && Parse(ToKey(DockEdge.Top)) == DockEdge.Top
            && Parse(ToKey(DockEdge.Bottom)) == DockEdge.Bottom
            && ToKey(DockEdge.None) == "");

        Check("near left", TrySnap(10, 100, fw, fh, work, SnapDip, TuckDip, out var e1, out bool t1)
            && e1 == DockEdge.Left && !t1);
        Check("tuck left", TrySnap(-50, 100, fw, fh, work, SnapDip, TuckDip, out var e2, out bool t2)
            && e2 == DockEdge.Left && t2);
        Check("flush not tuck", TrySnap(-47, 100, fw, fh, work, SnapDip, TuckDip, out var e3, out bool t3)
            && e3 == DockEdge.Left && !t3);
        Check("near top only", TrySnap(100, 8, fw, fh, work, SnapDip, TuckDip, out var e4, out bool t4)
            && e4 == DockEdge.Top && !t4);
        Check("corner prefers left", TrySnap(8, 8, fw, fh, work, SnapDip, TuckDip, out var e5, out _)
            && e5 == DockEdge.Left);
        Check("left wins even if top is closer", TrySnap(20, 5, fw, fh, work, SnapDip, TuckDip, out var e6, out _)
            && e6 == DockEdge.Left);
        Check("near right", TrySnap(1600, 100, fw, fh, work, SnapDip, TuckDip, out var e7, out bool t7)
            && e7 == DockEdge.Right && !t7);
        Check("tuck right", TrySnap(1700, 100, fw, fh, work, SnapDip, TuckDip, out var e8, out bool t8)
            && e8 == DockEdge.Right && t8);
        Check("center none", !TrySnap(800, 300, fw, fh, work, SnapDip, TuckDip, out _, out _));
        Check("empty work", !TrySnap(0, 0, fw, fh, new WorkArea(0, 0, 0, 0), SnapDip, TuckDip, out _, out _));

        var tiny = new WorkArea(0, 0, 200, 200);
        Check("tiny screen picks the deeper edge",
            TrySnap(-10, -10, fw, fh, tiny, SnapDip, TuckDip, out var e9, out bool t9)
            && e9 == DockEdge.Right && t9);

        var left = Place(DockEdge.Left, false, 100, fw, fh, ball, work);
        Check("expanded left", left.X == 0 && left.Y == 100 && left.W == fw && left.H == fh);
        var leftLow = Place(DockEdge.Left, false, 900, fw, fh, ball, work);
        Check("expanded left clamped", leftLow.X == 0 && leftLow.Y == 1040 - fh);
        var ballLow = Place(DockEdge.Left, true, 900, fw, fh, ball, work);
        Check("ball can sit lower than the panel", ballLow.X == 0 && ballLow.Y == 900 && ballLow.W == ball && ballLow.H == ball);
        var ballCenter = Place(DockEdge.Left, true, int.MinValue, fw, fh, ball, work);
        Check("ball centered", ballCenter.Y == (1040 - ball) / 2 && ballCenter.X == 0);
        var rightBall = Place(DockEdge.Right, true, 100, fw, fh, ball, work);
        Check("ball right", rightBall.X == 1920 - ball && rightBall.Y == 100);
        var bottom = Place(DockEdge.Bottom, false, 100, fw, fh, ball, work);
        Check("expanded bottom", bottom.Y == 1040 - fh && bottom.X == 100);
        var bottomBall = Place(DockEdge.Bottom, true, 100, fw, fh, ball, work);
        Check("ball bottom", bottomBall.Y == 1040 - ball && bottomBall.X == 100);
        var topBall = Place(DockEdge.Top, true, int.MinValue, fw, fh, ball, work);
        Check("ball top centered", topBall.Y == 0 && topBall.X == (1920 - ball) / 2);

        var shortWork = new WorkArea(0, 0, 1920, 40);
        var shortBall = Place(DockEdge.Left, true, 10, fw, fh, ball, shortWork);
        Check("ball stays at top when the work area is shorter than the ball", shortBall.Y == 0 && shortBall.X == 0);

        Check("nearest left", Nearest(100, 400, fw, fh, work) == DockEdge.Left);
        Check("nearest right", Nearest(1500, 400, fw, fh, work) == DockEdge.Right);
        Check("nearest top when horizontal is farther", Nearest(700, 0, fw, fh, work) == DockEdge.Top);
        Check("nearest empty", Nearest(0, 0, fw, fh, new WorkArea(0, 0, 0, 0)) == DockEdge.Right);

        // 负坐标屏（PR #12 审查 L1）：左边那块屏的工作区是 (-1920,0,0,1040)，上面那块是 (0,-1080,1920,0)。
        // 代码里全用相对坐标（x - work.Left 之类），本来就该支持；没有断言的话，下一个人加一句
        // Math.Max(0, …) 就会把左边那块屏的浮球粘到主屏左边缘，而且没人发现。
        var leftScreen = new WorkArea(-1920, 0, 0, 1040);
        var leftBall = Place(DockEdge.Left, true, 200, fw, fh, ball, leftScreen);
        Check("negative work area: ball hugs the left screen's own left edge", leftBall.X == -1920 && leftBall.Y == 200);
        var leftSnap = TrySnap(-1910, 300, fw, fh, leftScreen, SnapDip, TuckDip, out var eNeg, out bool tNeg);
        Check("negative work area: snapping works", leftSnap && eNeg == DockEdge.Left && !tNeg);
        var rightScreen = new WorkArea(1920, 0, 3840, 1040);
        var rightScreenBall = Place(DockEdge.Right, true, 100, fw, fh, ball, rightScreen);
        Check("second screen on the right", rightScreenBall.X == 3840 - ball && rightScreenBall.Y == 100);
        var topScreen = new WorkArea(0, -1080, 1920, 0);
        var topScreenBall = Place(DockEdge.Top, true, 300, fw, fh, ball, topScreen);
        Check("screen above the primary", topScreenBall.Y == -1080 && topScreenBall.X == 300);
        Check("nearest picks the closer screen side", Nearest(-1900, 400, fw, fh, leftScreen) == DockEdge.Left);

        if (bad == 0) sb.Append("ok");
        report = sb.ToString().TrimEnd();
        return bad == 0;
    }

    private static DockEdge? Closer(int dA, DockEdge a, int dB, DockEdge b, int snap)
    {
        bool na = dA <= snap;
        bool nb = dB <= snap;
        if (!na && !nb) return null;
        if (na && !nb) return a;
        if (nb && !na) return b;
        return dA <= dB ? a : b;
    }

    private static int FitAlong(int along, int origin, int limit, int size)
    {
        int span = limit - origin;
        int desired = along == int.MinValue ? origin + Math.Max(0, (span - size) / 2) : along;
        int hi = limit - size;
        if (hi < origin) return origin;
        if (desired < origin) return origin;
        if (desired > hi) return hi;
        return desired;
    }
}
