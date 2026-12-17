using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CuktechTray;

namespace CuktechTrayLinux;

/// <summary>四路功率曲线。点从 PowerHistory 读，不写盘。</summary>
internal sealed class ChartView : Control
{
    public string HistoryKey { get; set; } = "";
    public int WindowSeconds { get; set; } = 60;

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width < 8 || size.Height < 8) return;

        var bounds = new Rect(size);
        context.FillRectangle(Ui.Brush(Ui.Track), bounds);

        var pts = PowerHistory.Snapshot(HistoryKey, WindowSeconds);
        const double padL = 36, padR = 12, padT = 14, padB = 22;
        double w = Math.Max(1, size.Width - padL - padR);
        double h = Math.Max(1, size.Height - padT - padB);

        double max = 20;
        foreach (var p in pts)
        {
            for (int i = 0; i < 4; i++)
            {
                double v = p.At(i);
                if (v > max) max = v;
            }
        }
        max = Math.Max(20, Math.Ceiling(max / 10.0) * 10);

        var grid = new Pen(new SolidColorBrush(Color.FromArgb(28, 236, 238, 241)), 1);
        for (int i = 0; i <= 2; i++)
        {
            double y = padT + h * i / 2.0;
            context.DrawLine(grid, new Point(padL, y), new Point(padL + w, y));
            double watts = max * (1 - i / 2.0);
            DrawLabel(context, watts.ToString("0"), 2, y - 6, Ui.Faint, 10);
        }

        if (pts.Count < 2)
        {
            var hint = new FormattedText("还没有曲线", System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface(Ui.Font), 13, Ui.Brush(Ui.Muted));
            context.DrawText(hint, new Point(padL + 8, padT + h / 2 - 8));
            return;
        }

        double t0 = pts[0].T;
        double t1 = pts[^1].T;
        double span = Math.Max(0.001, t1 - t0);
        double baseline = padT + h;

        for (int series = 0; series < 4; series++)
        {
            var color = Ui.PortColors[series];
            var points = new List<Point>();
            double peak = 0;
            foreach (var p in pts)
            {
                double v = p.At(series);
                if (v > peak) peak = v;
            }
            bool shade = peak >= 1;
            foreach (var p in pts)
            {
                double v = p.At(series);
                if (v < 0)
                {
                    Flush(context, points, color, baseline, shade);
                    points.Clear();
                    continue;
                }
                double x = padL + (p.T - t0) / span * w;
                double y = padT + (1 - Math.Clamp(v / max, 0, 1)) * h;
                points.Add(new Point(x, y));
            }
            Flush(context, points, color, baseline, shade);
        }

        DrawLabel(context, "现在", size.Width - padR - 24, size.Height - 16, Ui.Faint, 10);
    }

    private static void Flush(DrawingContext context, List<Point> points, Color color, double baseline, bool shade)
    {
        if (points.Count == 0) return;
        if (points.Count >= 2)
        {
            if (shade)
            {
                var geo = new StreamGeometry();
                using (var g = geo.Open())
                {
                    g.BeginFigure(points[0], true);
                    for (int i = 1; i < points.Count; i++) g.LineTo(points[i]);
                    g.LineTo(new Point(points[^1].X, baseline));
                    g.LineTo(new Point(points[0].X, baseline));
                    g.EndFigure(true);
                }
                context.DrawGeometry(new SolidColorBrush(Color.FromArgb(36, color.R, color.G, color.B)), null, geo);
            }

            var pen = new Pen(Ui.Brush(color), 1.75)
            {
                LineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            for (int i = 1; i < points.Count; i++)
                context.DrawLine(pen, points[i - 1], points[i]);
        }

        var last = points[^1];
        context.DrawEllipse(Ui.Brush(color), null, last, 2.4, 2.4);
    }

    private static void DrawLabel(DrawingContext context, string text, double x, double y, Color color, double size)
    {
        var ft = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, new Typeface(Ui.Font), size, Ui.Brush(color));
        context.DrawText(ft, new Point(x, y));
    }
}
