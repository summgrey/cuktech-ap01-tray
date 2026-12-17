using System;

namespace CuktechTray;

/// <summary>一拍采样：时间（单调时钟，秒）+ 四路瓦数。瓦数 &lt; 0 表示这一拍那一路没有数据（断线 / 合并时被并进去的那一路）。</summary>
internal readonly struct PowerPoint
{
    public readonly double T;
    public readonly double W0, W1, W2, W3;

    public PowerPoint(double t, double w0, double w1, double w2, double w3)
    {
        T = t;
        W0 = w0;
        W1 = w1;
        W2 = w2;
        W3 = w3;
    }

    public double At(int i) => i switch { 0 => W0, 1 => W1, 2 => W2, _ => W3 };
}

/// <summary>
/// 内存里的功率历史，面板第四个页签（曲线）用它画四条线。
///
/// 为什么**不写盘**：用户要的是「看一眼刚才的走势」，不是长期记录；真要留数据请用
/// 「单口采集」——那条路每秒一行、结束能导出 CSV。写盘还会带来清理、隐私、权限三堆事，
/// 而这块只是给面板看一眼的。
///
/// 容量：1 Hz × 30 分钟 = 1800 点，到顶丢最老的。每点 5 个 double ≈ 40 B，合计约 72 KB。
/// 时间戳用 Environment.TickCount64（单调时钟），不用 DateTime：改系统时间、夏令时都不会让曲线打结。
/// </summary>
internal static class PowerHistory
{
    /// <summary>最多留多少个点（1 Hz 下 30 分钟）。</summary>
    public const int Capacity = 1800;

    /// <summary>两拍之间太近就不记：设备推送偶尔会连着来两次，记下来只是让曲线多几个重复点。</summary>
    public const double MinStepSeconds = 0.4;

    private static readonly object Gate = new();

    /// <summary>一条曲线（一台设备一份）。key 是 DeviceProfile.Id；空串给「只有一台 / 演示」用。</summary>
    private sealed class Series
    {
        public readonly List<PowerPoint> Pts = new(Capacity + 16);
        public double LastT = double.MinValue;
    }

    private static readonly Dictionary<string, Series> All = new();

    private static Series Of(string key)
    {
        if (!All.TryGetValue(key, out var s))
        {
            s = new Series();
            All[key] = s;
        }
        return s;
    }

    /// <summary>当前单调时钟（秒）。</summary>
    public static double Now => Environment.TickCount64 / 1000.0;

    /// <summary>记一拍（单台 / 演示用）。四路各自的瓦数按下面的规矩取：</summary>
    public static void Add(Snapshot snap) => Add(string.Empty, snap);

    /// <summary>
    /// 记某一台的一拍。多台各自一条曲线 —— 以前只有一份全局的，
    /// 两台一起连的时候曲线会混成一根鬼画符。
    /// </summary>
    public static void Add(string key, Snapshot snap)
    {
        if (snap is null) return;
        double t = Now;
        lock (Gate)
        {
            var s = Of(key);
            if (s.LastT > double.MinValue && t - s.LastT < MinStepSeconds) return;
            if (t < s.LastT) { s.Pts.Clear(); s.LastT = double.MinValue; }   // 时钟回退（极端情况）就当重来
            s.Pts.Add(new PowerPoint(t, Value(snap, 0), Value(snap, 1), Value(snap, 2), Value(snap, 3)));
            if (s.Pts.Count > Capacity) s.Pts.RemoveRange(0, s.Pts.Count - Capacity);
            s.LastT = t;
        }
    }

    /// <summary>
    /// 某一拍这一路的瓦数。返回 -1 = 这一拍画不出点（没连上 / 没有读数 / C3+A 合并时被并进去的那一路），
    /// 曲线在那里断开而不是连一条直线过去 —— 连过去会让「拔了线」看着像「功率平滑下降」。
    /// </summary>
    private static double Value(Snapshot snap, int i)
    {
        if (!snap.Connected) return -1;
        var p = snap.Ports[i];
        if (!p.HasData) return -1;
        if (snap.IsMergedFollower(i)) return -1;
        return Math.Max(0, p.Watts);
    }

    /// <summary>清掉某台（不给 key 就全清）。</summary>
    public static void Clear(string? key = null)
    {
        lock (Gate)
        {
            if (key is null) All.Clear();
            else All.Remove(key);
        }
    }

    /// <summary>取某台最近 windowSeconds 秒内的点（拷贝一份，调用方随便读）。</summary>
    public static List<PowerPoint> Snapshot(string key, double windowSeconds)
    {
        if (windowSeconds < 1) windowSeconds = 1;
        double from = Now - windowSeconds;
        var list = new List<PowerPoint>();
        lock (Gate)
        {
            if (!All.TryGetValue(key, out var s)) return list;
            // 点最多 1800 个，直接扫一遍就够快，不用二分
            for (int i = 0; i < s.Pts.Count; i++)
            {
                if (s.Pts[i].T >= from) list.Add(s.Pts[i]);
            }
        }
        return list;
    }

    public static List<PowerPoint> Snapshot(double windowSeconds) => Snapshot(string.Empty, windowSeconds);

    /// <summary>
    /// --render-demo 用：造一段固定形状的假数据（同一条曲线每次渲染都一样，基线才能比）。
    /// c3Only = true 时只有 C3 带载、另外三路插着但 0 瓦，用来看「单口输出」时曲线页认不认得出来。
    /// </summary>
    public static void SeedDemo(bool c3Only = false)
    {
        lock (Gate)
        {
            var store = Of(string.Empty);
            var Pts = store.Pts;
            Pts.Clear();
            double now = Now;
            var rnd = new Random(20261127);
            for (int i = 180; i >= 0; i--)
            {
                double phase = (180 - i) / 180.0;
                if (c3Only)
                {
                    double solo = 9 + 5 * Math.Sin(phase * 9.0) + rnd.NextDouble() * 0.6;
                    Pts.Add(new PowerPoint(now - i, 0, 0, Math.Round(Math.Max(0.6, solo), 1), 0));
                    continue;
                }
                double baseW = 42 + 28 * Math.Sin(phase * Math.PI * 2.1);
                double w0 = Math.Max(0, Math.Round(baseW + rnd.NextDouble() * 4 - 2, 1));
                double w2 = phase > 0.35 && phase < 0.82 ? Math.Round(16 + 7 * Math.Sin(phase * 11), 1) : 0;
                Pts.Add(new PowerPoint(now - i, w0, 0, w2, -1));
            }
            store.LastT = now;
        }
    }}
