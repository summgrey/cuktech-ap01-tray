using Avalonia;
using CuktechTray;

namespace CuktechTrayLinux;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogSink.Write("[fatal] " + e.ExceptionObject);

        if (Has(args, "--help") || Has(args, "-h"))
        {
            Console.WriteLine(Help());
            return 0;
        }
        if (Has(args, "--version"))
        {
            Console.WriteLine("CuktechTray Linux " + LinuxVersion.Current);
            return 0;
        }
        if (Has(args, "--selftest"))
            return OfflineTests.Run();
        if (Has(args, "--bluez-dump"))
            return BlueZBus.DumpAsync().GetAwaiter().GetResult();
        if (Has(args, "--install"))
        {
            try
            {
                string dir = LinuxInstall.Install(Has(args, "--autostart"));
                Console.WriteLine("已安装到 " + dir);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }
        if (Has(args, "--uninstall"))
        {
            try
            {
                LinuxInstall.Uninstall();
                Console.WriteLine("已卸载");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        LinuxOptions.Demo = Has(args, "--demo") || Has(args, "--screenshot");
        LinuxOptions.ShowPanel = Has(args, "--panel") || Has(args, "--screenshot");
        LinuxOptions.Setup = Has(args, "--setup");
        LinuxOptions.ScreenshotDir = Value(args, "--screenshot");
        if (Has(args, "--screenshot") && LinuxOptions.ScreenshotDir is null)
            LinuxOptions.ScreenshotDir = Path.Combine(Path.GetTempPath(), "cuktech-shots");

        if (LinuxOptions.Demo)
        {
            var settings = new Settings { ConfigVersion = 3, PrivacyAccepted = true, PollMs = 1000, TaskbarWidget = true };
            settings.Devices.Add(new DeviceProfile
            {
                Mac = "AA:BB:CC:DD:EE:FF",
                TokenHex = "00112233445566778899aabb",
                Name = "演示",
            });
            LinuxOptions.Settings = settings;
        }
        else
        {
            LinuxOptions.Settings = Settings.Load();
        }

        if (!SingleInstance.Acquire(LinuxHost.RequestShow))
            return 0;

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return 0;
        }
        catch (Exception ex)
        {
            LogSink.Write("[fatal] " + ex);
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    private static bool Has(string[] args, string name)
        => args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase)
            || a.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase));

    private static string? Value(string[] args, string name)
    {
        foreach (var a in args)
        {
            if (a.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                return a[(name.Length + 1)..];
        }
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static string Help() => """
        酷态科 10 号 Ultra · Linux 托盘功率表

          CuktechTray                  正常启动（托盘 + 桌面功率条）
          CuktechTray --panel          启动并打开面板
          CuktechTray --setup          重新走扫码配对
          CuktechTray --demo --panel   不连蓝牙，用一份假读数把界面打开
          CuktechTray --selftest       不连蓝牙的自测，退出码 0 才算过
          CuktechTray --bluez-dump     列出本机蓝牙适配器和已经见过的设备
          CuktechTray --install [--autostart]
          CuktechTray --uninstall
          CuktechTray --version
        """;
}
