using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CuktechLogin;

namespace CuktechTrayLinux;

/// <summary>
/// 扫码配对。账号密码只在手机米家 App 里，这里只拿充电器的 MAC 和 12 字节 token。
/// 云端没给 MAC 时可以手填，Windows 的 settings.json 那两个字段也能直接贴过来。
/// </summary>
internal sealed class WizardWindow : DarkWindow
{
    private readonly LinuxHost _host;
    private readonly StackPanel _body;
    private readonly TextBlock _status;
    private XiaomiClient? _client;
    private CancellationTokenSource? _poll;

    public WizardWindow(LinuxHost host) : base(borderless: true)
    {
        _host = host;
        Width = 460;
        _status = Ui.Text("", 12, Ui.Dim);
        _status.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        _body = new StackPanel { Margin = new Thickness(16), Spacing = 8 };
        var root = new StackPanel();
        root.Children.Add(TitleBar("配对充电器"));
        root.Children.Add(_body);
        root.Children.Add(new Border { Margin = new Thickness(16, 0, 16, 12), Child = _status });
        Content = root;
        Closed += (_, _) =>
        {
            try { _poll?.Cancel(); } catch { }
            _client?.Dispose();
        };
        ShowIntro();
    }

    private void ShowIntro()
    {
        _body.Children.Clear();
        _body.Children.Add(Ui.Text("用手机米家 App 扫一下，把这台充电器的 token 取回本机。", 13, Ui.Dim));
        _body.Children.Add(Ui.Text("扫码只读你账号里的设备清单。连上之后走蓝牙，不再上网。", 12, Ui.Faint));
        var scan = Ui.Primary("用米家 App 扫码");
        var manual = Ui.Ghost("我已经有 MAC 和 token");
        scan.Click += async (_, _) => await StartQr();
        manual.Click += (_, _) => ShowManual();
        _body.Children.Add(scan);
        _body.Children.Add(manual);
        _ = TryResume();
    }

    private async Task TryResume()
    {
        string path = SessionPath();
        if (!File.Exists(path)) return;
        _client = new XiaomiClient("cn");
        _client.Log += Line;
        try
        {
            _client.LoadSession(path);
            if (!_client.IsLoggedIn) return;
            Line("上次的登录还在，正在拉设备列表…");
            var devices = await _client.GetDevicesAsync();
            if (devices.Count > 0) ShowDevices(devices);
        }
        catch (Exception ex)
        {
            Line("没能用上次的登录：" + ex.Message);
        }
    }

    private async Task StartQr()
    {
        _body.Children.Clear();
        _body.Children.Add(Ui.Text("用米家 App 右上角 + → 扫一扫", 13));
        _client ??= new XiaomiClient("cn");
        _client.Log += Line;
        try
        {
            var qr = await _client.RequestQrAsync();
            var png = await _client.DownloadQrAsync(qr);
            await using var ms = new MemoryStream(png);
            var image = new Image { Source = new Bitmap(ms), Width = 220, Height = 220, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
            _body.Children.Add(image);
            _poll = new CancellationTokenSource();
            bool ok = await _client.PollUntilScannedAsync(qr, _poll.Token);
            if (!ok)
            {
                Line(_client.LastError ?? "二维码过期了，请再试一次");
                var again = Ui.Ghost("重新出码");
                again.Click += async (_, _) => await StartQr();
                _body.Children.Add(again);
                return;
            }
            _client.SaveSession(SessionPath());
            var devices = await _client.GetDevicesAsync();
            ShowDevices(devices);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Line(ex.Message);
        }
    }

    private void ShowDevices(IReadOnlyList<MiDevice> devices)
    {
        _body.Children.Clear();
        var ordered = devices.OrderByDescending(d => d.IsCuktech).ThenBy(d => d.Name).ToList();
        if (ordered.Count == 0)
        {
            _body.Children.Add(Ui.Text("这个账号下没有设备。", 13, Ui.Dim));
        }
        foreach (var dev in ordered)
        {
            var captured = dev;
            string token = dev.TokenHex.Length == 24 ? "有 token" : "没有 token";
            var b = Ui.Ghost(dev.Name + "\n" + (dev.Mac.Length > 0 ? dev.Mac : "没有 MAC") + " · " + token);
            b.HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            b.Height = 52;
            b.IsEnabled = dev.TokenHex.Length == 24 && dev.Mac.Length > 0;
            b.Click += (_, _) => Pick(captured);
            _body.Children.Add(b);
        }
        var manual = Ui.Ghost("手动填 MAC 和 token");
        manual.Click += (_, _) => ShowManual();
        _body.Children.Add(manual);
    }

    private void ShowManual()
    {
        _body.Children.Clear();
        var mac = new TextBox { Watermark = "AA:BB:CC:DD:EE:FF", FontFamily = Ui.Font };
        var token = new TextBox { Watermark = "24 位十六进制 token", FontFamily = Ui.Font };
        var name = new TextBox { Watermark = "名字，可空", FontFamily = Ui.Font };
        var save = Ui.Primary("就用这台");
        save.Click += (_, _) =>
        {
            string m = (mac.Text ?? "").Trim();
            string t = (token.Text ?? "").Trim().ToLowerInvariant();
            try { _ = DeviceClient.ParseMac(m); }
            catch
            {
                Line("MAC 格式应为 AA:BB:CC:DD:EE:FF");
                return;
            }
            if (t.Length != 24 || !t.All(Uri.IsHexDigit))
            {
                Line("token 必须是 24 位十六进制");
                return;
            }
            _host.AcceptDevice(m, t, name.Text ?? "");
            Close();
        };
        _body.Children.Add(mac);
        _body.Children.Add(token);
        _body.Children.Add(name);
        _body.Children.Add(save);
    }

    private void Pick(MiDevice dev)
    {
        _host.AcceptDevice(dev.Mac, dev.TokenHex, dev.Name);
        Close();
    }

    private void Line(string text) => Dispatcher.UIThread.Post(() => _status.Text = text);

    private static string SessionPath()
    {
        var dir = Path.GetDirectoryName(Settings.FilePath);
        if (string.IsNullOrEmpty(dir)) dir = AppContext.BaseDirectory;
        return Path.Combine(dir, "session.json");
    }
}
