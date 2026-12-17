using System.Text.Json;
using CuktechTray;

namespace CuktechTrayLinux;

internal static class OfflineTests
{
    public static int Run()
    {
        int bad = 0;
        void Check(string what, bool ok)
        {
            if (ok) return;
            bad++;
            Console.Error.WriteLine("FAIL " + what);
            LogSink.Write("[selftest] FAIL " + what);
        }

        string dir = Path.Combine(Path.GetTempPath(), "cuktech-selftest-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        Settings.FilePathOverride = Path.Combine(dir, "settings.json");
        try
        {
            bad += MultiDeviceSelfTest.Run();
            bad += TimerService.SelfTest.Run();

            Check("uuid 0x0010", BleUuid.Short("00000010-0000-1000-8000-00805f9b34fb") == 0x0010);
            Check("uuid fe95", BleUuid.IsFe95("0000fe95-0000-1000-8000-00805f9b34fb"));
            Check("uuid 拒绝别的尾巴", BleUuid.Short("00000010-0000-1000-8000-00805f9b34fc") is null);
            var mac = BlueZMibleLink.FormatMac(DeviceClient.ParseMac("AA:BB:CC:DD:EE:FF"));
            Check("MAC 往返", mac == "AA:BB:CC:DD:EE:FF");

            var snap = new Snapshot { Connected = true };
            snap.Ports[0].HasData = true;
            snap.Ports[0].Idle = false;
            snap.Ports[0].Watts = 20;
            snap.Ports[0].State = 0x01;
            snap.Ports[2].HasData = true;
            snap.Ports[2].Idle = false;
            snap.Ports[2].Watts = 45;
            snap.Ports[2].State = 0x11;
            snap.Ports[3].HasData = true;
            snap.Ports[3].Idle = true;
            Check("C3+A 合并", snap.C3AMerged && snap.IsMergedOwner(2) && snap.IsMergedFollower(3));
            Check("合并不重复累加", Math.Abs(snap.TotalWatts - 65) < 0.001);

            Check("100W 不带小数", WattStyle.Format(120) == "120");
            Check("65W 一位小数", WattStyle.Format(65) == "65.0");
            Check("空载灰", WattStyle.Total(0).ToArgb() == WattStyle.Dim.ToArgb());
            Check("10W 淡蓝", WattStyle.Total(10).ToArgb() == WattStyle.Cool.ToArgb());
            Check("30W 绿", WattStyle.Total(30).ToArgb() == WattStyle.Ok.ToArgb());
            Check("70W 黄", WattStyle.Total(70).ToArgb() == WattStyle.Warn.ToArgb());
            Check("110W 红", WattStyle.Total(110).ToArgb() == WattStyle.Bad.ToArgb());

            const string sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
            const string winSha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            using var doc = JsonDocument.Parse("""
            {"assets":[
              {"name":"CuktechTray-0.6.2-win.exe","browser_download_url":"https://example/win","size":10,"digest":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},
              {"name":"CuktechTray-0.9.0-linux-x64.tar.gz","browser_download_url":"https://example/bad","size":1,"digest":"sha256:nope"},
              {"name":"CuktechTray-0.2.0-linux-x64.tar.gz","browser_download_url":"https://example/linux","size":20,"digest":"sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"},
              {"name":"CuktechTray-0.2.1-mac.zip","browser_download_url":"https://example/mac","size":3,"digest":"sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"}
            ]}
            """);
            var picked = LinuxUpdate.Pick(doc.RootElement);
            Check("挑 Linux 包而不是 exe", picked?.Name == "CuktechTray-0.2.0-linux-x64.tar.gz");
            Check("带上 SHA256", picked?.Sha256 == sha);
            Check("没把 Windows 哈希当成 Linux", picked?.Sha256 != winSha);
            Check("版本号从文件名来", picked?.Version == new Version(0, 2, 0));

            string desktop = LinuxInstall.DesktopText("/opt/Cuktech Tray/CuktechTray", "/opt/icon.png");
            Check("桌面项给带空格的路径加引号", desktop.Contains("Exec=\"/opt/Cuktech Tray/CuktechTray\""));
            Check("桌面项有中文名", desktop.Contains("Name=酷态科托盘功率表"));
            Check("不弹终端", desktop.Contains("Terminal=false"));

            var names = typeof(OfflineTests).Assembly.GetManifestResourceNames();
            Check("内嵌图标", names.Contains("CuktechTrayLinux.Assets.tray-icon.png"));
        }
        finally
        {
            Settings.FilePathOverride = null;
            try { Directory.Delete(dir, true); } catch { }
        }

        LogSink.Write("[selftest] " + (bad == 0 ? "ok" : "failed " + bad));
        Console.WriteLine(bad == 0 ? "selftest ok" : "selftest failed " + bad);
        return bad == 0 ? 0 : 1;
    }
}
