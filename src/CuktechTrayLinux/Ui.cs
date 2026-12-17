using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace CuktechTrayLinux;

internal static class Ui
{
    public static readonly FontFamily Font = new("Noto Sans CJK SC, Noto Sans CJK JP, sans-serif");
    public static readonly Color Bg = Color.FromRgb(22, 25, 30);
    public static readonly Color Card = Color.FromRgb(32, 37, 45);
    public static readonly Color Track = Color.FromRgb(16, 19, 23);
    public static readonly Color Line = Color.FromRgb(48, 55, 64);
    public static readonly Color Fg = Color.FromRgb(236, 238, 241);
    public static readonly Color Dim = Color.FromRgb(176, 184, 194);
    public static readonly Color Faint = Color.FromRgb(154, 163, 175);
    public static readonly Color Muted = Color.FromRgb(164, 173, 184);
    public static readonly Color Ok = Color.FromRgb(52, 211, 153);
    public static readonly Color Warn = Color.FromRgb(251, 191, 36);
    public static readonly Color Bad = Color.FromRgb(248, 113, 113);
    public static readonly Color Cool = Color.FromRgb(125, 211, 252);
    public static readonly Color Ink = Color.FromRgb(16, 38, 30);

    public static readonly Color C1 = Color.FromRgb(91, 168, 255);
    public static readonly Color C2 = Color.FromRgb(61, 220, 151);
    public static readonly Color C3 = Color.FromRgb(255, 159, 67);
    public static readonly Color A = Color.FromRgb(192, 132, 252);
    public static readonly Color[] PortColors = { C1, C2, C3, A };

    public static SolidColorBrush Brush(Color c) => new(c);

    public static Color FromDrawing(System.Drawing.Color c) => Color.FromRgb(c.R, c.G, c.B);

    public static WindowIcon? AppIcon()
    {
        var stream = typeof(Ui).Assembly.GetManifestResourceStream("CuktechTrayLinux.Assets.tray-icon.png");
        return stream is null ? null : new WindowIcon(stream);
    }

    public static Button Primary(string text) => Btn(text, Ok, Ink);
    public static Button Ghost(string text) => Btn(text, Card, Fg);

    public static Button Btn(string text, Color bg, Color fg)
    {
        return new Button
        {
            Content = text,
            Background = Brush(bg),
            Foreground = Brush(fg),
            Height = 30,
            Padding = new Thickness(12, 0),
            HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0),
            FontFamily = Font,
            FontSize = 13,
        };
    }

    public static TextBlock Text(string text, double size = 13, Color? color = null, FontWeight weight = FontWeight.Normal)
        => new()
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            Foreground = Brush(color ?? Fg),
            FontFamily = Font,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
        };
}

internal class DarkWindow : Window
{
    protected DarkWindow(bool borderless = false)
    {
        FontFamily = Ui.Font;
        FontSize = 13;
        Background = Ui.Brush(Ui.Bg);
        Foreground = Ui.Brush(Ui.Fg);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        CanResize = false;
        if (borderless) SystemDecorations = SystemDecorations.None;
        var icon = Ui.AppIcon();
        if (icon is not null) Icon = icon;
    }

    protected Control TitleBar(string title)
    {
        var bar = new Grid
        {
            Height = 44,
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Background = Ui.Brush(Ui.Bg),
        };
        var label = Ui.Text(title, 13, weight: FontWeight.SemiBold);
        label.Margin = new Thickness(16, 0, 0, 0);
        bar.Children.Add(label);
        var close = new Button
        {
            Content = "关闭",
            Width = 52,
            Height = 26,
            Margin = new Thickness(0, 0, 10, 0),
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Ui.Brush(Ui.Muted),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            FontFamily = Ui.Font,
            FontSize = 12,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right,
            HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
        };
        close.Click += (_, _) => Close();
        Grid.SetColumn(close, 1);
        bar.Children.Add(close);
        bar.PointerPressed += (_, e) =>
        {
            if (e.Source is Button) return;
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        var rule = new Border { Height = 1, Background = Ui.Brush(Ui.Line) };
        var wrap = new StackPanel();
        wrap.Children.Add(bar);
        wrap.Children.Add(rule);
        return wrap;
    }

    protected static Border Card(Control child, Thickness? margin = null) => new()
    {
        Background = Ui.Brush(Ui.Card),
        BorderBrush = Ui.Brush(Ui.Line),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12),
        Padding = new Thickness(12, 10),
        Margin = margin ?? new Thickness(0, 0, 0, 8),
        Child = child,
    };
}
