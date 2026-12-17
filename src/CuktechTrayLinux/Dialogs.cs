using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CuktechLogin;
using CuktechTray;

namespace CuktechTrayLinux;

internal sealed class AskWindow : DarkWindow
{
    public bool Yes { get; private set; }

    public AskWindow(string title, string body, string yes, string no) : base(borderless: true)
    {
        Width = 440;
        Title = title;
        var text = Ui.Text(body, 13, Ui.Dim);
        text.TextWrapping = TextWrapping.Wrap;
        var ok = Ui.Primary(yes);
        var cancel = Ui.Ghost(no);
        ok.Click += (_, _) => { Yes = true; Close(); };
        cancel.Click += (_, _) => Close();
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Margin = new Thickness(0, 12, 0, 0) };
        Grid.SetColumn(cancel, 0);
        cancel.Margin = new Thickness(0, 0, 6, 0);
        Grid.SetColumn(ok, 1);
        ok.Margin = new Thickness(6, 0, 0, 0);
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(text);
        stack.Children.Add(buttons);
        Content = new StackPanel { Children = { TitleBar(title), stack } };
    }
}

internal sealed class ConsentWindow : DarkWindow
{
    public bool Agreed { get; private set; }

    public ConsentWindow() : base(borderless: true)
    {
        Width = 520;
        Title = "隐私说明";
        var stack = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        stack.Children.Add(Ui.Text("第一次打开需要你点一下同意。不同意就退出，什么都不写。", 13, Ui.Dim));
        stack.Children.Add(Section("一、扫码登录时会做什么",
            "只跟小米云要一张登录二维码，你在手机米家 App 里扫码、确认。",
            "账号、密码、验证码都在你手机上，本程序看不见，也拿不到。",
            "小米云只返回这台充电器的 Mac 和 12 字节 token。"));
        stack.Children.Add(Section("二、数据留在哪里",
            "只写进本机的 settings.json：便携版在程序同目录，安装版在 ~/.local/share/CuktechTray/app。",
            "登录会话 session.json 也留在同一目录，只是为了下次重新配置时少扫一次码。"));
        stack.Children.Add(Section("三、不会做的事",
            "不上传任何数据。日常读功率走电脑和充电器之间的蓝牙，不经过网络。",
            "启动时会在后台查一次更新（默认开，菜单里能关），只拉公开的发布列表。"));
        stack.Children.Add(Section("四、想清干净",
            "删掉 settings.json 和 session.json，或者在菜单里卸载，本机这份就什么都不剩。",
            "蓝牙那一侧不留任何东西，充电器自身也不存电脑的信息。"));
        var ok = Ui.Primary("同意并继续");
        var no = Ui.Ghost("不同意，退出");
        ok.Click += (_, _) => { Agreed = true; Close(); };
        no.Click += (_, _) => Close();
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        no.Margin = new Thickness(0, 0, 6, 0);
        ok.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(ok, 1);
        buttons.Children.Add(no);
        buttons.Children.Add(ok);
        stack.Children.Add(buttons);
        var scroll = new ScrollViewer { Content = stack, MaxHeight = 560 };
        Content = new StackPanel { Children = { TitleBar("隐私说明"), scroll } };
    }

    private static Control Section(string head, params string[] lines)
    {
        var s = new StackPanel { Spacing = 2 };
        s.Children.Add(Ui.Text(head, 13, Ui.Fg, FontWeight.SemiBold));
        foreach (var line in lines) s.Children.Add(Ui.Text(line, 12, Ui.Dim));
        return s;
    }
}

internal sealed class AboutWindow : DarkWindow
{
    public AboutWindow(LinuxHost host) : base(borderless: true)
    {
        Width = 420;
        var stack = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        stack.Children.Add(Ui.Text("酷态科托盘功率表", 18, weight: FontWeight.SemiBold));
        stack.Children.Add(Ui.Text("Linux " + LinuxVersion.Current, 14, Ui.Ok));
        stack.Children.Add(Ui.Text("协议和取色跟 Windows 0.6.2 是同一套。这一版自己编号，从 0.1.0 起算。", 12, Ui.Dim));
        var open = Ui.Ghost("打开项目页面");
        open.Click += (_, _) => LinuxLaunch.Open(LinuxVersion.Repo);
        var check = Ui.Primary("检查更新");
        check.Click += async (_, _) => await host.CheckUpdate(manual: true);
        stack.Children.Add(open);
        stack.Children.Add(check);
        Content = new StackPanel { Children = { TitleBar("关于"), stack } };
    }
}

internal sealed class CaptureWindow : DarkWindow
{
    private readonly TextBlock _body;

    public CaptureWindow(LinuxHost host, int port) : base(borderless: true)
    {
        Width = 420;
        Title = "单口采集";
        _body = Ui.Text("", 13, Ui.Dim);
        _body.TextWrapping = TextWrapping.Wrap;
        var stop = Ui.Ghost("停止");
        var export = Ui.Primary("导出 CSV");
        export.IsEnabled = false;
        stop.Click += (_, _) => host.View.StopCapture();
        export.Click += async (_, _) =>
        {
            var result = host.View.LastCapture;
            if (result is null) return;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = result.DefaultFileName,
                DefaultExtension = "csv",
                FileTypeChoices = new[] { new FilePickerFileType("CSV") { Patterns = new[] { "*.csv" } } },
            });
            if (file is null) return;
            await using var stream = await file.OpenWriteAsync();
            using var writer = new StreamWriter(stream);
            await writer.WriteAsync(result.CsvText());
            _body.Text = "已写入 " + file.Name;
        };
        host.View.CaptureUpdated += stats => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _body.Text = stats.SampleCount + " 次采样，" + stats.EnergyWh.ToString("0.00") + " Wh，峰值 "
                + stats.PeakPower.ToString("0.0") + " W";
        });
        host.View.CaptureFinished += result => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _body.Text = result.SummaryText;
            export.IsEnabled = true;
            stop.IsEnabled = false;
        });
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        stop.Margin = new Thickness(0, 8, 6, 0);
        export.Margin = new Thickness(6, 8, 0, 0);
        Grid.SetColumn(export, 1);
        buttons.Children.Add(stop);
        buttons.Children.Add(export);
        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(_body);
        stack.Children.Add(buttons);
        Content = new StackPanel { Children = { TitleBar("单口采集 · " + Snapshot.PortNames[port]), stack } };

        var started = host.View.StartCapture(port);
        if (!started.Ok)
        {
            _body.Text = started.Error;
            stop.IsEnabled = false;
        }
        else _body.Text = "正在采 " + Snapshot.PortNames[port] + "，每秒一次。停下来才能导出。";
    }
}

internal sealed class TimerWindow : DarkWindow
{
    public TimerWindow(LinuxHost host) : base(borderless: true)
    {
        Width = 460;
        var profile = host.Profile;
        var stack = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        if (profile is null)
        {
            stack.Children.Add(Ui.Text("还没有配对的充电器。", 13, Ui.Dim));
            Content = new StackPanel { Children = { TitleBar("定时关闭"), stack } };
            return;
        }

        stack.Children.Add(Ui.Text(profile.DisplayName, 14, weight: FontWeight.SemiBold));
        stack.Children.Add(Ui.Text("设备倒计时写进充电器，电脑关了也算。钟点由这台电脑到点执行。", 12, Ui.Faint));

        var port = new ComboBox { FontFamily = Ui.Font, HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch };
        for (int i = 0; i < 4; i++) port.Items.Add(new ComboBoxItem { Content = Snapshot.PortNames[i], Tag = i });
        port.Items.Add(new ComboBoxItem { Content = "全部口", Tag = -1 });
        port.SelectedIndex = 0;
        stack.Children.Add(port);

        var minutes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var m in CountdownOptions.All)
        {
            int mins = m;
            var b = Ui.Ghost(CountdownOptions.Label(mins));
            b.Width = 64;
            b.HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
            b.Click += async (_, _) =>
            {
                if (port.SelectedItem is not ComboBoxItem item || item.Tag is not int p || p < 0)
                {
                    host.SetFooter("设备倒计时要选具体的某一口");
                    return;
                }
                var r = await host.View.SetCountdownAsync(p, mins);
                host.SetFooter(r.Ok ? Snapshot.PortNames[p] + " 倒计时 " + CountdownOptions.Label(mins) : r.Error);
            };
            minutes.Children.Add(b);
        }
        stack.Children.Add(Ui.Text("充电器自己执行", 12, Ui.Dim));
        stack.Children.Add(minutes);

        var hour = new ComboBox { Width = 70, FontFamily = Ui.Font };
        var minute = new ComboBox { Width = 70, FontFamily = Ui.Font };
        for (int h = 0; h < 24; h++) hour.Items.Add(new ComboBoxItem { Content = h.ToString("00"), Tag = h });
        for (int m = 0; m < 60; m++) minute.Items.Add(new ComboBoxItem { Content = m.ToString("00"), Tag = m });
        hour.SelectedIndex = 22;
        minute.SelectedIndex = 30;
        var daily = new CheckBox { Content = "每天", FontFamily = Ui.Font, Foreground = Ui.Brush(Ui.Fg) };
        var add = Ui.Primary("添加钟点");
        add.Click += (_, _) =>
        {
            if (hour.SelectedItem is not ComboBoxItem hh || minute.SelectedItem is not ComboBoxItem mm) return;
            int p = port.SelectedItem is ComboBoxItem item && item.Tag is int n ? n : -1;
            var rule = new TimerRule
            {
                Kind = "clock",
                AtLocal = $"{(int)hh.Tag!:00}:{(int)mm.Tag!:00}",
                Daily = daily.IsChecked == true,
                Port = p,
                CreatedUnix = DateTimeOffset.Now.ToUnixTimeSeconds(),
            };
            profile.Timers.Add(rule);
            host.SaveSoon();
            host.SetFooter("已添加 " + rule.WhenLabel + " " + rule.WhatLabel);
            Close();
        };
        var clock = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        clock.Children.Add(hour);
        clock.Children.Add(minute);
        clock.Children.Add(daily);
        stack.Children.Add(Ui.Text("这台电脑到点执行", 12, Ui.Dim));
        stack.Children.Add(clock);
        stack.Children.Add(add);

        if (profile.Timers.Count > 0)
        {
            stack.Children.Add(Ui.Text("已有的规则", 12, Ui.Faint));
            foreach (var rule in profile.Timers.ToArray())
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                row.Children.Add(Ui.Text(rule.WhenLabel + " · " + rule.WhatLabel, 13));
                var del = Ui.Ghost("删除");
                del.Width = 64;
                var captured = rule;
                del.Click += (_, _) =>
                {
                    profile.Timers.Remove(captured);
                    host.SaveSoon();
                    Close();
                };
                Grid.SetColumn(del, 1);
                row.Children.Add(del);
                stack.Children.Add(row);
            }
        }

        var scroll = new ScrollViewer { Content = stack, MaxHeight = 560 };
        Content = new StackPanel { Children = { TitleBar("定时关闭"), scroll } };
    }
}
