using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace CuktechTrayLinux;

internal static class TrayArt
{
    public static WindowIcon Bolt(Color color)
    {
        var shape = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M18,2 L8,18 H15 L11,30 L26,14 H18 Z"),
            Fill = new SolidColorBrush(color),
            Stretch = Stretch.Uniform,
            Width = 22,
            Height = 22,
            Margin = new Thickness(5),
        };
        var host = new Border
        {
            Width = 32,
            Height = 32,
            Background = Brushes.Transparent,
            Child = shape,
        };
        host.Measure(new Size(32, 32));
        host.Arrange(new Rect(0, 0, 32, 32));
        var bitmap = new RenderTargetBitmap(new PixelSize(32, 32), new Vector(96, 96));
        bitmap.Render(host);
        var ms = new MemoryStream();
        bitmap.Save(ms);
        ms.Position = 0;
        return new WindowIcon(ms);
    }
}
