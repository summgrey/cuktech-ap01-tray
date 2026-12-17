using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CuktechTray;

namespace CuktechTrayLinux;

/// <summary>
/// 四页签面板：读数 / 控制 / 模式 / 曲线。失焦收起，图钉钉住之后不收。
/// 多台时顶上有一个切换，Windows 是每台一块浮窗，这里合成一块。
/// </summary>
internal sealed class PanelWindow : DarkWindow
{
    private readonly LinuxHost _host;
    private readonly TextBlock _name;
    private readonly Border _dot;
    private readonly TextBlock _status;
    private readonly Button _pin;
    private readonly ComboBox? _devices;
    private readonly Control[] _pages;
    private readonly Button[] _tabs;
    private readonly TextBlock[] _portName = new TextBlock[4];
    private readonly TextBlock[] _volts = new TextBlock[4];
    private readonly TextBlock[] _amps = new TextBlock[4];
    private readonly TextBlock[] _watts = new TextBlock[4];
    private readonly Button[] _caps = new Button[4];
    private readonly Button[] _switches = new Button[4];
    private RadioButton[] _modes = Array.Empty<RadioButton>();
    private Border[] _modeCards = Array.Empty<Border>();
    private readonly TextBlock _total;
    private readonly TextBlock _unit;
    private readonly TextBlock _footer;
    private ChartView _chart = null!;
    private readonly ComboBox _poll;
    private ComboBox _span = null!;
    private int _tab;
    private bool _mute;
    private bool _seenActive;
    private DateTime _shownAt;
    private bool _placing;

    public PanelWindow(LinuxHost host) : base(borderless: true)
    {
        _host = host;
        Width = 404;
        Height = 448;
        Title = "酷态科 10 号 Ultra";
        ShowInTaskbar = false;

        _name = Ui.Text("酷态科", 14, weight: FontWeight.SemiBold);
        _dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Ui.Brush(Ui.Faint), Margin = new Thickness(8, 0, 6, 0) };
        _status = Ui.Text("未连接", 12, Ui.Muted);
        _pin = Ui.Ghost("固定");
        _pin.Width = 58;
        _pin.Height = 26;
        _pin.FontSize = 12;
        _pin.Padding = new Thickness(0);
        _pin.CornerRadius = new CornerRadius(13);
        _pin.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right;
        _pin.Click += (_, _) => _host.SetPinned(!_host.Pinned);

        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(14, 10, 12, 0) };
        var titles = new StackPanel { Spacing = 2 };
        titles.Children.Add(_name);
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal };
        statusRow.Children.Add(_dot);
        statusRow.Children.Add(_status);
        titles.Children.Add(statusRow);
        head.Children.Add(titles);
        _devices = BuildDeviceCombo();
        if (_devices is not null)
        {
            Grid.SetColumn(_devices, 1);
            _devices.Margin = new Thickness(8, 0, 8, 0);
            _devices.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center;
            head.Children.Add(_devices);
        }
        Grid.SetColumn(_pin, 2);
        head.Children.Add(_pin);
        head.PointerPressed += (_, e) =>
        {
            if (e.Source is Button or ComboBox) return;
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };

        _tabs = new[] { Tab("读数"), Tab("控制"), Tab("模式"), Tab("曲线") };
        var tabGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*") };
        for (int i = 0; i < _tabs.Length; i++)
        {
            int n = i;
            _tabs[i].Click += (_, _) => SelectTab(n);
            Grid.SetColumn(_tabs[i], i);
            _tabs[i].Margin = new Thickness(2, 0);
            tabGrid.Children.Add(_tabs[i]);
        }
        var tabTrack = new Border
        {
            Background = Ui.Brush(Ui.Track),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(3),
            Margin = new Thickness(14, 10, 14, 8),
            Child = tabGrid,
        };

        _total = Ui.Text("", 32, Ui.Dim, FontWeight.SemiBold);
        _unit = Ui.Text("", 14, Ui.Dim, FontWeight.Medium);
        _unit.Margin = new Thickness(2, 0, 0, 3);
        _unit.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Bottom;
        _pages = new Control[] { BuildRead(), BuildControl(), BuildMode(), BuildChart(out _chart, out _span) };
        var body = new Grid { Margin = new Thickness(14, 0, 14, 0) };
        foreach (var p in _pages) body.Children.Add(p);

        _footer = Ui.Text("", 12, Ui.Muted);
        _footer.TextWrapping = TextWrapping.Wrap;
        _poll = new ComboBox { Width = 88, FontFamily = Ui.Font };
        foreach (var (ms, label) in new (int, string)[] { (1000, "1 秒"), (2000, "2 秒"), (3000, "3 秒"), (5000, "5 秒"), (10000, "10 秒") })
            _poll.Items.Add(new ComboBoxItem { Content = label, Tag = ms });
        SelectPoll(_host.Settings.PollMs);
        _poll.SelectionChanged += (_, _) =>
        {
            if (_mute) return;
            if (_poll.SelectedItem is ComboBoxItem item && item.Tag is int ms)
            {
                _host.Settings.PollMs = ms;
                _host.SaveSoon();
            }
        };

        var foot = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(14, 6, 14, 10) };
        foot.Children.Add(_footer);
        var reconnect = Ui.Ghost("重连");
        reconnect.Width = 64;
        reconnect.Click += (_, _) => _host.Reconnect();
        Grid.SetColumn(reconnect, 1);
        reconnect.Margin = new Thickness(8, 0, 8, 0);
        foot.Children.Add(reconnect);
        Grid.SetColumn(_poll, 2);
        foot.Children.Add(_poll);

        var root = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(tabTrack, Dock.Top);
        DockPanel.SetDock(foot, Dock.Bottom);
        root.Children.Add(head);
        root.Children.Add(tabTrack);
        root.Children.Add(foot);
        root.Children.Add(body);
        Content = new Border
        {
            Background = Ui.Brush(Ui.Bg),
            BorderBrush = Ui.Brush(Ui.Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Child = root,
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape) { Hide(); e.Handled = true; }
        };
        Activated += (_, _) => _seenActive = true;
        Deactivated += (_, _) =>
        {
            if (!_seenActive || _host.Pinned || _host.SuspendAutoHide || _host.SuppressHide) return;
            if ((DateTime.UtcNow - _shownAt).TotalMilliseconds < 400) return;
            Hide();
            _seenActive = false;
        };
        PositionChanged += (_, _) =>
        {
            if (_placing || !IsVisible) return;
            _host.RememberPanel(Position.X, Position.Y);
        };

        SelectTab(0);
        Apply(_host.View.Last);
        _host.View.Updated += snap => Dispatcher.UIThread.Post(() => Apply(snap));
    }

    public void SelectTab(int index)
    {
        _tab = Math.Clamp(index, 0, _pages.Length - 1);
        for (int i = 0; i < _pages.Length; i++)
        {
            _pages[i].IsVisible = i == _tab;
            _tabs[i].Background = Ui.Brush(i == _tab ? Ui.Ok : Colors.Transparent);
            _tabs[i].Foreground = Ui.Brush(i == _tab ? Ui.Ink : Ui.Muted);
            _tabs[i].FontWeight = i == _tab ? FontWeight.SemiBold : FontWeight.Normal;
        }
        if (_tab == 3) _chart.InvalidateVisual();
    }

    private void SelectPoll(int ms)
    {
        _mute = true;
        foreach (var item in _poll.Items)
        {
            if (item is ComboBoxItem c && c.Tag is int v && v == ms)
            {
                _poll.SelectedItem = c;
                _mute = false;
                return;
            }
        }
        if (_poll.Items.Count > 0) _poll.SelectedIndex = 0;
        _mute = false;
    }

    public void SetFooter(string text) => _footer.Text = text;

    public void Present()
    {
        _shownAt = DateTime.UtcNow;
        _seenActive = false;
        _placing = true;
        var (x, y) = _host.PanelPosition();
        if (x != int.MinValue) Position = new PixelPoint(x, y);
        _placing = false;
        Show();
        Activate();
    }

    public void Apply(Snapshot snap)
    {
        _name.Text = _host.ProfileName;
        bool on = snap.Connected;
        _dot.Background = Ui.Brush(on ? Ui.Ok : snap.Status.Contains('…') || snap.Status.Contains("正在") ? Ui.Warn : Ui.Bad);
        _status.Text = on ? "已连接" + (snap.Firmware.Length > 0 ? " · " + snap.Firmware : "") : (snap.Error ?? snap.Status);
        _pin.Content = _host.Pinned ? "已固定" : "固定";
        if (_host.Pinned)
        {
            _pin.Background = Ui.Brush(Ui.Ok);
            _pin.Foreground = Ui.Brush(Ui.Ink);
            _pin.BorderThickness = new Thickness(0);
        }
        else
        {
            _pin.Background = Brushes.Transparent;
            _pin.Foreground = Ui.Brush(Ui.Muted);
            _pin.BorderBrush = Ui.Brush(Ui.Line);
            _pin.BorderThickness = new Thickness(1);
        }
        Topmost = _host.AlwaysOnTop;

        _total.Text = "";
        _total.Inlines!.Clear();
        if (on)
        {
            var band = Ui.Brush(Ui.FromDrawing(WattStyle.Total(snap.TotalWatts)));
            _total.Inlines.Add(new Avalonia.Controls.Documents.Run(WattStyle.Format(snap.TotalWatts))
            {
                FontSize = 32,
                FontWeight = FontWeight.SemiBold,
                Foreground = band,
            });
            _total.Inlines.Add(new Avalonia.Controls.Documents.Run(" W")
            {
                FontSize = 15,
                FontWeight = FontWeight.Medium,
                Foreground = band,
            });
        }
        else
        {
            _total.Inlines.Add(new Avalonia.Controls.Documents.Run("--")
            {
                FontSize = 32,
                FontWeight = FontWeight.SemiBold,
                Foreground = Ui.Brush(Ui.Dim),
            });
        }
        _unit.IsVisible = false;

        for (int i = 0; i < 4; i++)
        {
            var p = snap.Ports[i];
            if (snap.IsMergedOwner(i)) _portName[i].Text = Snapshot.MergedName;
            else _portName[i].Text = p.Name;
            _portName[i].Foreground = Ui.Brush(snap.IsMergedFollower(i) ? Ui.Faint : Ui.PortColors[i]);
            if (snap.IsMergedFollower(i))
            {
                _volts[i].Text = "并入 " + Snapshot.MergedName;
                _amps[i].Text = "";
                _watts[i].Text = "";
                _volts[i].Foreground = Ui.Brush(Ui.Faint);
            }
            else if (!p.Working)
            {
                _volts[i].Text = "—";
                _amps[i].Text = "—";
                _watts[i].Text = "—";
                _volts[i].Foreground = _amps[i].Foreground = _watts[i].Foreground = Ui.Brush(Ui.Faint);
            }
            else
            {
                _volts[i].Text = p.Volts.ToString("0.00") + " V";
                _amps[i].Text = p.Amps.ToString("0.00") + " A";
                _watts[i].Text = WattStyle.Format(p.Watts) + " W";
                var c = Ui.Brush(Ui.FromDrawing(WattStyle.Port(p.Watts)));
                _volts[i].Foreground = _amps[i].Foreground = Ui.Brush(Ui.Fg);
                _watts[i].Foreground = c;
            }

            bool enabled = (snap.PortSwitch & (1 << i)) != 0;
            PaintSwitch(_switches[i], enabled, _host.View.IsReady);
        }

        _mute = true;
        int mode = snap.SceneMode;
        for (int i = 0; i < _modes.Length; i++)
        {
            bool selected = DeviceClient.SceneModes[i].Value == mode;
            _modes[i].IsChecked = selected;
            if (i < _modeCards.Length)
            {
                _modeCards[i].BorderBrush = Ui.Brush(selected ? Ui.Ok : Ui.Line);
                _modeCards[i].Background = Ui.Brush(selected
                    ? Color.FromArgb(32, Ui.Ok.R, Ui.Ok.G, Ui.Ok.B)
                    : Ui.Card);
            }
        }
        _mute = false;

        if (!string.IsNullOrEmpty(snap.Error) && !on) _footer.Text = snap.Error;
        else if (_host.Demo) _footer.Text = DemoDevice.Note;
        else _footer.Text = on ? "读数 " + (_host.Settings.PollMs / 1000.0).ToString("0.#") + " 秒" : "";

        if (_tab == 3)
        {
            _chart.HistoryKey = _host.HistoryKey;
            _chart.WindowSeconds = _host.ChartSeconds;
            _chart.InvalidateVisual();
        }
    }

    private Button Tab(string text)
    {
        var b = new Button
        {
            Content = text,
            Height = 28,
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Ui.Brush(Ui.Muted),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            FontFamily = Ui.Font,
            FontSize = 13,
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
        };
        return b;
    }

    private Control BuildRead()
    {
        var stack = new StackPanel { Spacing = 8 };
        var figure = new StackPanel
        {
            Orientation = global::Avalonia.Layout.Orientation.Horizontal,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Bottom,
        };
        figure.Children.Add(_total);
        figure.Children.Add(_unit);
        var hero = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(2, 0, 2, 0) };
        hero.Children.Add(figure);
        var caption = Ui.Text("四口合计", 12, Ui.Muted);
        caption.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Bottom;
        caption.Margin = new Thickness(0, 0, 0, 6);
        Grid.SetColumn(caption, 1);
        hero.Children.Add(caption);
        stack.Children.Add(hero);

        var rows = new StackPanel { Spacing = 0 };
        rows.Children.Add(ReadHead());
        for (int i = 0; i < 4; i++)
        {
            int n = i;
            _portName[i] = Ui.Text(Snapshot.PortNames[i], 13, Ui.PortColors[i], FontWeight.SemiBold);
            _volts[i] = Ui.Text("—", 13, Ui.Faint);
            _amps[i] = Ui.Text("—", 13, Ui.Faint);
            _watts[i] = Ui.Text("—", 13, Ui.Faint);
            _volts[i].TextAlignment = TextAlignment.Right;
            _amps[i].TextAlignment = TextAlignment.Right;
            _watts[i].TextAlignment = TextAlignment.Right;
            _volts[i].HorizontalAlignment = _amps[i].HorizontalAlignment = _watts[i].HorizontalAlignment =
                global::Avalonia.Layout.HorizontalAlignment.Stretch;
            _caps[i] = new Button
            {
                Content = "采",
                Width = 28,
                Height = 24,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = Ui.Brush(Ui.Ok),
                BorderBrush = new SolidColorBrush(Color.FromArgb(90, Ui.Ok.R, Ui.Ok.G, Ui.Ok.B)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                FontFamily = Ui.Font,
                FontSize = 12,
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right,
                HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
            };
            _caps[i].Click += async (_, _) => await _host.ShowCapture(n);
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("56,78,78,*,32"),
                Height = 36,
            };
            Add(grid, _portName[i], 0);
            Add(grid, _volts[i], 1);
            Add(grid, _amps[i], 2);
            Add(grid, _watts[i], 3);
            Add(grid, _caps[i], 4);
            rows.Children.Add(grid);
            if (i < 3)
                rows.Children.Add(new Border { Height = 1, Background = Ui.Brush(Ui.Line), Opacity = 0.7 });
        }
        stack.Children.Add(Card(rows, new Thickness(0)));
        return stack;
    }

    private static Grid ReadHead()
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("56,78,78,*,32"),
            Margin = new Thickness(0, 0, 0, 2),
        };
        var v = Ui.Text("电压", 11, Ui.Faint);
        var a = Ui.Text("电流", 11, Ui.Faint);
        var w = Ui.Text("功率", 11, Ui.Faint);
        v.TextAlignment = a.TextAlignment = w.TextAlignment = TextAlignment.Right;
        v.HorizontalAlignment = a.HorizontalAlignment = w.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch;
        Add(grid, v, 1);
        Add(grid, a, 2);
        Add(grid, w, 3);
        return grid;
    }

    private Control BuildControl()
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(Ui.Text("点一下断电或恢复。没连上时开关是灰的，不会往设备里写。", 12, Ui.Muted));
        var rows = new StackPanel();
        for (int i = 0; i < 4; i++)
        {
            int n = i;
            var label = Ui.Text(Snapshot.PortNames[i], 14, Ui.PortColors[i], FontWeight.SemiBold);
            _switches[i] = new Button
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right,
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
            };
            _switches[i].Click += async (_, _) =>
            {
                bool want = (_host.View.PortSwitch & (1 << n)) == 0;
                var r = await _host.View.SetPortEnabledAsync(n, want);
                if (!r.Ok) _footer.Text = r.Error;
                else Apply(_host.View.Last);
            };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Height = 40 };
            Add(grid, label, 0);
            Add(grid, _switches[i], 1);
            rows.Children.Add(grid);
            if (i < 3)
                rows.Children.Add(new Border { Height = 1, Background = Ui.Brush(Ui.Line), Opacity = 0.7 });
        }
        stack.Children.Add(Card(rows, new Thickness(0)));
        return stack;
    }

    private static void PaintSwitch(Button button, bool on, bool ready)
    {
        var knob = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(7),
            Background = Ui.Brush(on ? Ui.Ink : Color.FromRgb(196, 204, 214)),
            HorizontalAlignment = on
                ? global::Avalonia.Layout.HorizontalAlignment.Right
                : global::Avalonia.Layout.HorizontalAlignment.Left,
            Margin = new Thickness(3, 0),
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
        };
        var track = new Border
        {
            Width = 36,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            Background = Ui.Brush(on ? Ui.Ok : Color.FromRgb(58, 66, 76)),
            Child = knob,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
        };
        var row = new StackPanel
        {
            Orientation = global::Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
        };
        row.Children.Add(track);
        row.Children.Add(Ui.Text(on ? "通电" : "断电", 12, on ? Ui.Ok : Ui.Muted, FontWeight.Medium));
        button.Content = row;
        button.IsEnabled = ready;
        button.Opacity = ready ? 1 : 0.4;
    }

    private Control BuildMode()
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(Ui.Text("写入后会再读一次。没连上时点不动。", 12, Ui.Muted));
        _modes = new RadioButton[DeviceClient.SceneModes.Length];
        _modeCards = new Border[DeviceClient.SceneModes.Length];
        for (int i = 0; i < DeviceClient.SceneModes.Length; i++)
        {
            var (value, name, hint) = DeviceClient.SceneModes[i];
            var title = Ui.Text(name, 14, weight: FontWeight.SemiBold);
            var sub = Ui.Text(hint, 12, Ui.Muted);
            sub.TextWrapping = TextWrapping.NoWrap;
            var lines = new StackPanel { Spacing = 1, Margin = new Thickness(4, 0, 0, 0) };
            lines.Children.Add(title);
            lines.Children.Add(sub);
            var radio = new RadioButton
            {
                Content = lines,
                GroupName = "scene",
                FontFamily = Ui.Font,
                Foreground = Ui.Brush(Ui.Fg),
                IsEnabled = true,
                Padding = new Thickness(0),
            };
            int mode = value;
            radio.PropertyChanged += async (_, e) =>
            {
                if (e.Property != RadioButton.IsCheckedProperty) return;
                if (_mute || radio.IsChecked != true) return;
                var r = await _host.View.SetSceneModeAsync(mode);
                if (!r.Ok) _footer.Text = r.Error;
            };
            _modes[i] = radio;
            var card = Card(radio, new Thickness(0, 0, 0, i == DeviceClient.SceneModes.Length - 1 ? 0 : 6));
            card.Padding = new Thickness(10, 8);
            _modeCards[i] = card;
            stack.Children.Add(card);
        }
        return stack;
    }

    private Control BuildChart(out ChartView chart, out ComboBox span)
    {
        chart = new ChartView
        {
            MinHeight = 168,
            Height = 196,
            HistoryKey = _host.HistoryKey,
            WindowSeconds = _host.ChartSeconds,
            ClipToBounds = true,
        };
        span = new ComboBox { Width = 92, Height = 28, FontFamily = Ui.Font, FontSize = 12, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Right };
        foreach (var sec in new[] { 60, 300, 900, 1800 })
            span.Items.Add(new ComboBoxItem { Content = sec < 60 ? sec + " 秒" : (sec / 60) + " 分钟", Tag = sec });
        _mute = true;
        foreach (var item in span.Items)
        {
            if (item is ComboBoxItem c && c.Tag is int s && s == _host.ChartSeconds)
                span.SelectedItem = c;
        }
        if (span.SelectedItem is null && span.Items.Count > 0) span.SelectedIndex = 0;
        _mute = false;
        var box = span;
        var view = chart;
        span.SelectionChanged += (_, _) =>
        {
            if (_mute) return;
            if (box.SelectedItem is ComboBoxItem item && item.Tag is int sec)
            {
                _host.SetChartSeconds(sec);
                view.WindowSeconds = sec;
                view.InvalidateVisual();
            }
        };
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(2, 8, 0, 0) };
        for (int i = 0; i < 4; i++)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            row.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), Background = Ui.Brush(Ui.PortColors[i]), VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center });
            row.Children.Add(Ui.Text(Snapshot.PortNames[i], 12, Ui.Dim));
            legend.Children.Add(row);
        }
        var stack = new StackPanel();
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var note = Ui.Text("只留在内存里，退出就没了", 12, Ui.Muted);
        note.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center;
        top.Children.Add(note);
        Grid.SetColumn(span, 1);
        top.Children.Add(span);
        stack.Children.Add(top);
        var frame = new Border
        {
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            Margin = new Thickness(0, 8, 0, 0),
            BorderBrush = Ui.Brush(Ui.Line),
            BorderThickness = new Thickness(1),
            Child = chart,
        };
        stack.Children.Add(frame);
        stack.Children.Add(legend);
        return stack;
    }

    private ComboBox? BuildDeviceCombo()
    {
        var list = _host.Devices;
        if (list.Count < 2) return null;
        var box = new ComboBox { Width = 120, FontFamily = Ui.Font };
        foreach (var (profile, _) in list)
            box.Items.Add(new ComboBoxItem { Content = profile.DisplayName, Tag = profile.Id });
        box.SelectedIndex = 0;
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ComboBoxItem item && item.Tag is string id)
                _host.SelectDevice(id);
        };
        return box;
    }

    private static void Add(Grid grid, Control child, int column)
    {
        Grid.SetColumn(child, column);
        child.VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center;
        grid.Children.Add(child);
    }
}
