using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using CuktechTray;

namespace CuktechTrayLinux;

/// <summary>
/// 桌面上那一小条功率数字，对应 Windows 嵌在任务栏里的那块。
/// Linux 托盘图标大多是方的，装不下「65.0W」，所以数字放在这条可以拖走的小窗上。
/// </summary>
internal sealed class PillWindow : DarkWindow
{
    private readonly LinuxHost _host;
    private readonly TextBlock _text;
    private readonly Border _body;
    private readonly Border _accent;
    private bool _dragged;
    private PixelPoint _originPos;
    private PixelPoint _originPtr;

    public PillWindow(LinuxHost host) : base(borderless: true)
    {
        _host = host;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Brushes.Transparent;

        _text = new TextBlock
        {
            Text = "--",
            FontFamily = Ui.Font,
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = Ui.Brush(Ui.Fg),
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
        };
        var accent = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(2),
            Background = Ui.Brush(Ui.Ok),
            Margin = new Thickness(0, 2, 8, 2),
        };
        _accent = accent;
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            MinHeight = 18,
        };
        row.Children.Add(accent);
        Grid.SetColumn(_text, 1);
        row.Children.Add(_text);
        _body = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(235, 22, 25, 30)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(180, 52, 211, 153)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(10, 5, 12, 5),
            Child = row,
        };
        Content = _body;
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
        Opened += (_, _) => PlaceIfNeeded();
    }

    public void Apply(string text, System.Drawing.Color color)
    {
        var band = Ui.FromDrawing(color);
        _accent.Background = Ui.Brush(band);
        _text.Inlines?.Clear();
        if (text.EndsWith('W') && text.Length > 1)
        {
            _text.Inlines!.Add(new Avalonia.Controls.Documents.Run(text[..^1])
            {
                Foreground = Ui.Brush(band),
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
            });
            _text.Inlines.Add(new Avalonia.Controls.Documents.Run("W")
            {
                Foreground = Ui.Brush(Ui.Muted),
                FontSize = 11,
                FontWeight = FontWeight.Medium,
            });
            return;
        }
        _text.Text = text;
        _text.Foreground = Ui.Brush(text == "--" ? Ui.Muted : band);
    }

    private void PlaceIfNeeded()
    {
        if (_host.Settings.LinuxPillX != int.MinValue)
        {
            Position = new PixelPoint(_host.Settings.LinuxPillX, _host.Settings.LinuxPillY);
            return;
        }
        var area = Screens.ScreenFromWindow(this)?.WorkingArea ?? Screens.Primary?.WorkingArea;
        if (area is null) return;
        int w = Math.Max(72, (int)Bounds.Width);
        Position = new PixelPoint(area.Value.Right - w - 16, area.Value.Y + 12);
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragged = false;
        _originPos = Position;
        _originPtr = this.PointToScreen(e.GetPosition(this));
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Pointer.Captured != this) return;
        var now = this.PointToScreen(e.GetPosition(this));
        int dx = now.X - _originPtr.X;
        int dy = now.Y - _originPtr.Y;
        if (Math.Abs(dx) + Math.Abs(dy) > 4) _dragged = true;
        if (!_dragged) return;
        Position = new PixelPoint(_originPos.X + dx, _originPos.Y + dy);
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        if (_dragged)
        {
            _host.Settings.LinuxPillX = Position.X;
            _host.Settings.LinuxPillY = Position.Y;
            _host.SaveSoon();
            return;
        }
        _host.TogglePanel();
    }
}
