using Avalonia.Controls;
using Avalonia.Layout;
using CuktechTray;

namespace CuktechTrayLinux;

internal sealed class DeviceSettingsWindow : DarkWindow
{
    private readonly LinuxHost _host;
    private readonly TextBlock _hint;
    private readonly StackPanel _body;
    private bool _mute;

    public DeviceSettingsWindow(LinuxHost host) : base(borderless: true)
    {
        _host = host;
        Width = 480;
        _hint = Ui.Text(host.Demo ? DemoDevice.Note : "正在读设备…", 12, Ui.Faint);
        _hint.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        _body = new StackPanel { Spacing = 8 };
        var stack = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        stack.Children.Add(_hint);
        stack.Children.Add(_body);
        var scroll = new ScrollViewer { Content = stack, MaxHeight = 640 };
        Content = new StackPanel { Children = { TitleBar("设备设置"), scroll } };
        host.View.SettingsUpdated += s => Avalonia.Threading.Dispatcher.UIThread.Post(() => Render(s));
        _ = Load();
    }

    private async Task Load()
    {
        if (!_host.View.IsReady && !_host.Demo)
        {
            _hint.Text = "还没连上充电器，读不到设备设置。";
            return;
        }
        var state = await _host.View.ReadDeviceSettingsAsync();
        Render(state);
    }

    private void Render(DeviceSettingsState state)
    {
        _mute = true;
        _body.Children.Clear();
        _hint.Text = (_host.Demo ? DemoDevice.Note + "。" : "") + "读到 " + state.LoadedCount + " 项"
            + (state.At == DateTime.MinValue ? "" : " · " + state.At.ToString("HH:mm:ss"));

        _body.Children.Add(Ui.Text("屏幕", 13, Ui.Fg, Avalonia.Media.FontWeight.SemiBold));
        _body.Children.Add(TimeoutRow(state));
        _body.Children.Add(Check("空闲息屏", state.IdleScreenOff, v => _host.View.SetIdleScreenOffAsync(v)));
        _body.Children.Add(Check("屏幕方向锁", state.ScreenLock, v => _host.View.SetScreenLockAsync(v)));
        _body.Children.Add(LanguageRow(state));

        _body.Children.Add(Ui.Text("供电", 13, Ui.Fg, Avalonia.Media.FontWeight.SemiBold));
        _body.Children.Add(Check("USB-A 小电流", state.UsbLowCurrent, v => _host.View.SetUsbLowCurrentAsync(v)));

        for (int i = 0; i < 4; i++)
        {
            int port = i;
            var neg = state.Negotiations[port];
            string nego = neg is { } n && !n.IsEmpty ? n.Text : "—";
            _body.Children.Add(Ui.Text(Snapshot.PortNames[port] + "  ·  现在 " + nego, 13, Ui.PortColors[port]));
            var caps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            foreach (var cap in ProtocolCaps.Available(port))
            {
                bool? on = state.ProtocolOn(port, cap);
                var box = new CheckBox
                {
                    Content = cap.Label(),
                    IsChecked = on == true,
                    IsEnabled = on is not null,
                    FontFamily = Ui.Font,
                    Foreground = Ui.Brush(on is null ? Ui.Faint : Ui.Fg),
                };
                var captured = cap;
                box.IsCheckedChanged += async (_, _) =>
                {
                    if (_mute || on is null) return;
                    var r = await _host.View.SetProtocolAsync(port, captured, box.IsChecked == true);
                    if (!r.Ok) _hint.Text = r.Error;
                };
                caps.Children.Add(box);
            }
            _body.Children.Add(caps);
            _body.Children.Add(CountdownRow(port, state.Countdowns[port]));
        }
        _mute = false;
    }

    private Control TimeoutRow(DeviceSettingsState state)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(Ui.Text("息屏", 13, Ui.Dim));
        foreach (var value in ScreenTimeouts.Values)
        {
            int v = value;
            var b = Ui.Ghost(ScreenTimeouts.Label(v));
            b.Width = 64;
            b.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
            bool known = state.ScreenTimeout is not null;
            bool selected = state.ScreenTimeout == v;
            b.IsEnabled = known;
            if (selected) { b.Background = Ui.Brush(Ui.Ok); b.Foreground = Ui.Brush(Ui.Ink); }
            b.Click += async (_, _) =>
            {
                var r = await _host.View.SetScreenTimeoutAsync(v);
                if (!r.Ok) _hint.Text = r.Error;
            };
            row.Children.Add(b);
        }
        if (state.ScreenTimeout is null) row.Children.Add(Ui.Text("设备没答这一项", 12, Ui.Faint));
        return row;
    }

    private Control LanguageRow(DeviceSettingsState state)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(Ui.Text("语言", 13, Ui.Dim));
        foreach (var (value, label) in new[] { (0, "English"), (1, "中文") })
        {
            int v = value;
            var b = Ui.Ghost(label);
            b.Width = 88;
            b.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
            b.IsEnabled = state.Language is not null;
            if (state.Language == v) { b.Background = Ui.Brush(Ui.Ok); b.Foreground = Ui.Brush(Ui.Ink); }
            b.Click += async (_, _) =>
            {
                var r = await _host.View.SetLanguageAsync(v);
                if (!r.Ok) _hint.Text = r.Error;
            };
            row.Children.Add(b);
        }
        if (state.Language is null) row.Children.Add(Ui.Text("设备没答这一项", 12, Ui.Faint));
        return row;
    }

    private Control Check(string label, bool? value, Func<bool, Task<DeviceClient.ControlResult>> write)
    {
        var box = new CheckBox
        {
            Content = value is null ? label + "（设备没答这一项）" : label,
            IsChecked = value == true,
            IsEnabled = value is not null,
            FontFamily = Ui.Font,
            Foreground = Ui.Brush(value is null ? Ui.Faint : Ui.Fg),
        };
        box.IsCheckedChanged += async (_, _) =>
        {
            if (_mute || value is null) return;
            var r = await write(box.IsChecked == true);
            if (!r.Ok) _hint.Text = r.Error;
        };
        return box;
    }

    private Control CountdownRow(int port, int? current)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(Ui.Text("定时断电", 12, Ui.Dim));
        foreach (var m in CountdownOptions.All)
        {
            int mins = m;
            var b = Ui.Ghost(CountdownOptions.Label(mins));
            b.Width = 64;
            b.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
            b.IsEnabled = current is not null;
            if (current == mins) { b.Background = Ui.Brush(Ui.Ok); b.Foreground = Ui.Brush(Ui.Ink); }
            b.Click += async (_, _) =>
            {
                var r = await _host.View.SetCountdownAsync(port, mins);
                if (!r.Ok) _hint.Text = r.Error;
            };
            row.Children.Add(b);
        }
        return row;
    }
}
