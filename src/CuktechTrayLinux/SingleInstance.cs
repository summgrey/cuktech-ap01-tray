using System.Net.Sockets;
using System.Text;

namespace CuktechTrayLinux;

/// <summary>
/// 第二个进程不抢蓝牙：锁文件加上一个 unix socket，后来的那个写一行 show 就退出。
/// 跟 Windows「已有实例在跑，请它把面板弹出来」是同一件事。
/// </summary>
internal static class SingleInstance
{
    private static FileStream? _lock;
    private static Socket? _server;

    public static bool Acquire(Action onShow)
    {
        string dir = RuntimeDir();
        Directory.CreateDirectory(dir);
        string lockPath = Path.Combine(dir, "cuktech-tray.lock");
        string sockPath = Path.Combine(dir, "cuktech-tray.sock");
        try
        {
            _lock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            _lock.Lock(0, 1);
        }
        catch (IOException)
        {
            bool ok = Signal(sockPath);
            Console.Error.WriteLine(ok
                ? "已有实例在跑：已请求它把面板打开"
                : "已有实例在跑，但通知它失败");
            return false;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("单实例锁打不开：" + ex.Message);
            return true;
        }

        try
        {
            if (File.Exists(sockPath)) File.Delete(sockPath);
            _server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _server.Bind(new UnixDomainSocketEndPoint(sockPath));
            _server.Listen(4);
            _ = AcceptLoop(onShow);
        }
        catch (Exception ex)
        {
            CuktechTray.LogSink.Write("[start] 唤醒通道没建起来：" + ex.Message);
        }
        return true;
    }

    private static async Task AcceptLoop(Action onShow)
    {
        while (_server is not null)
        {
            Socket client;
            try { client = await _server.AcceptAsync().ConfigureAwait(false); }
            catch { break; }
            using (client)
            {
                var buf = new byte[16];
                try { await client.ReceiveAsync(buf).ConfigureAwait(false); } catch { }
                try { onShow(); } catch { }
            }
        }
    }

    private static bool Signal(string path)
    {
        for (int i = 0; i < 8; i++)
        {
            try
            {
                using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                socket.Connect(new UnixDomainSocketEndPoint(path));
                socket.Send(Encoding.ASCII.GetBytes("show\n"));
                return true;
            }
            catch
            {
                Thread.Sleep(50);
            }
        }
        return false;
    }

    private static string RuntimeDir()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrEmpty(xdg)) return xdg;
        return Path.Combine(Path.GetTempPath(), "cuktech-tray-" + Environment.UserName);
    }
}
