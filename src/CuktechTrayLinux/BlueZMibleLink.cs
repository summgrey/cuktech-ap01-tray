using CuktechMible;

namespace CuktechTrayLinux;

/// <summary>
/// BlueZ GATT 传输。短 UUID 跟 Windows 的 WinRtMibleLink 对齐（服务 0xFE95）：
/// 0x001C 设备信息、0x0010 认证控制、0x0019 认证数据、0x001A 命令发送、0x001B 命令接收。
/// 写入优先走 write-without-response（BlueZ 的 type=command），和 WinRT 的 WriteWithoutResponse 一致。
/// </summary>
internal sealed class BlueZMibleLink : IMibleTransport
{
    private static readonly Dictionary<MibleChannel, ushort> ShortUuids = new()
    {
        [MibleChannel.DeviceInfo] = 0x001C,
        [MibleChannel.AuthCtrl] = 0x0010,
        [MibleChannel.AuthData] = 0x0019,
        [MibleChannel.CmdSend] = 0x001A,
        [MibleChannel.CmdRecv] = 0x001B,
    };

    public static Action<string>? Diag;
    private static void Log(string s) => Diag?.Invoke(s);

    private readonly BlueZBus _bus;
    private readonly string _devicePath;
    private readonly Dictionary<MibleChannel, string> _chars = new();
    private readonly Dictionary<string, MibleChannel> _byPath = new(StringComparer.Ordinal);
    private readonly Dictionary<ushort, string> _byShort = new();
    private readonly Dictionary<MibleChannel, string> _writeType = new();
    private readonly HashSet<MibleChannel> _subscribed = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _disposed;

    public event Action<MibleChannel, byte[]>? BytesReceived;
    public event Action? Disconnected;

    private BlueZMibleLink(BlueZBus bus, string devicePath)
    {
        _bus = bus;
        _devicePath = devicePath;
    }

    public static async Task<BlueZMibleLink> ConnectAsync(ulong address, CancellationToken ct = default)
    {
        var mac = FormatMac(address);
        var bus = await BlueZBus.OpenAsync(ct).ConfigureAwait(false);
        try
        {
            var objects = await bus.GetObjectsAsync(ct).ConfigureAwait(false);
            string adapter = PickAdapter(objects)
                ?? throw new InvalidOperationException("没有蓝牙适配器。确认机器有蓝牙，并且蓝牙已经打开。");
            if (!IsPowered(objects, adapter))
            {
                Log("[link] 适配器没开，尝试打开");
                await bus.SetPoweredAsync(adapter, true, ct).ConfigureAwait(false);
            }

            string? device = FindDevice(objects, adapter, mac);
            if (device is null)
            {
                Log("[link] 系统缓存里没有 " + mac + "，开始扫广播（最多 12 秒）…");
                device = await DiscoverAsync(bus, adapter, mac, ct).ConfigureAwait(false);
                if (device is null)
                    throw new InvalidOperationException("没找到充电器 · 确认它已通电、在蓝牙范围内，手机上也没占着它的连接");
                Log("[link] 扫到设备广播，继续连接");
            }

            Log("[link] 连接 " + mac);
            await bus.CallAsync(device, BlueZBus.DeviceIface, "Connect", ct).ConfigureAwait(false);
            await WaitServicesAsync(bus, device, ct).ConfigureAwait(false);
            objects = await bus.GetObjectsAsync(ct).ConfigureAwait(false);

            var link = new BlueZMibleLink(bus, device);
            link.Map(objects, device);
            await bus.ListenAsync(link.OnProperties).ConfigureAwait(false);
            return link;
        }
        catch
        {
            bus.Dispose();
            throw;
        }
    }

    public async Task SubscribeAsync(MibleChannel channel, CancellationToken ct = default)
    {
        if (_subscribed.Contains(channel)) return;
        var path = PathOf(channel);
        await _bus.CallAsync(path, BlueZBus.CharIface, "StartNotify", ct).ConfigureAwait(false);
        _subscribed.Add(channel);
        Log("[link] 订阅 " + channel);
    }

    public async Task UnsubscribeAsync(MibleChannel channel, CancellationToken ct = default)
    {
        if (!_subscribed.Remove(channel)) return;
        try
        {
            await _bus.CallAsync(PathOf(channel), BlueZBus.CharIface, "StopNotify", ct).ConfigureAwait(false);
        }
        catch { /* 断开之后 StopNotify 会失败，忽略 */ }
    }

    public async Task WriteAsync(MibleChannel channel, byte[] data, CancellationToken ct = default)
    {
        var path = PathOf(channel);
        string kind = _writeType.TryGetValue(channel, out var t) ? t : "command";
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _bus.WriteAsync(path, data, kind, ct).ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }

    public async Task<byte[]?> ReadShortAsync(ushort shortUuid, CancellationToken ct = default)
    {
        if (!_byShort.TryGetValue(shortUuid, out var path)) return null;
        return await _bus.ReadAsync(path, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (var ch in _subscribed.ToArray())
        {
            try { await UnsubscribeAsync(ch).ConfigureAwait(false); } catch { }
        }
        try { await _bus.CallAsync(_devicePath, BlueZBus.DeviceIface, "Disconnect", CancellationToken.None).ConfigureAwait(false); }
        catch { /* 已经断了 */ }
        _bus.Dispose();
        _writeLock.Dispose();
    }

    private void OnProperties(string path, string iface, IReadOnlyDictionary<string, object> props)
    {
        if (path == _devicePath && iface == BlueZBus.DeviceIface
            && props.TryGetValue("Connected", out var connected) && connected is false)
        {
            Log("[link] BlueZ Connected=false");
            Disconnected?.Invoke();
            return;
        }
        if (iface != BlueZBus.CharIface) return;
        if (!_byPath.TryGetValue(path, out var channel)) return;
        if (!props.TryGetValue("Value", out var value) || value is not byte[] bytes) return;
        BytesReceived?.Invoke(channel, bytes);
    }

    private string PathOf(MibleChannel ch) =>
        _chars.TryGetValue(ch, out var p) ? p : throw new InvalidOperationException("未映射通道 " + ch);

    private void Map(Dictionary<string, Dictionary<string, Dictionary<string, object>>> objects, string devicePath)
    {
        var fe95 = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, ifaces) in objects)
        {
            if (!path.StartsWith(devicePath, StringComparison.Ordinal)) continue;
            if (!ifaces.TryGetValue(BlueZBus.ServiceIface, out var svc)) continue;
            if (svc.TryGetValue("UUID", out var uuid) && BleUuid.IsFe95(uuid as string))
                fe95.Add(path);
        }
        if (fe95.Count == 0)
            throw new InvalidOperationException("找不到小米服务 0xFE95");

        foreach (var (path, ifaces) in objects)
        {
            if (!ifaces.TryGetValue(BlueZBus.CharIface, out var ch)) continue;
            string parent = Parent(path);
            if (!fe95.Contains(parent)) continue;
            if (ch.TryGetValue("UUID", out var uuid) && BleUuid.Short(uuid as string) is ushort id)
                _byShort[id] = path;
        }

        foreach (var kv in ShortUuids)
        {
            if (!_byShort.TryGetValue(kv.Value, out var path))
                throw new InvalidOperationException($"缺少特征 0x{kv.Value:x4} ({kv.Key})");
            _chars[kv.Key] = path;
            _byPath[path] = kv.Key;
            _writeType[kv.Key] = WriteKind(objects, path);
            Log($"[link] {kv.Key} <- 0x{kv.Value:x4} write={_writeType[kv.Key]}");
        }
    }

    private static string WriteKind(Dictionary<string, Dictionary<string, Dictionary<string, object>>> objects, string path)
    {
        if (objects.TryGetValue(path, out var ifaces)
            && ifaces.TryGetValue(BlueZBus.CharIface, out var props)
            && props.TryGetValue("Flags", out var flags) && flags is string[] list)
        {
            if (list.Any(f => f.Contains("write-without-response", StringComparison.OrdinalIgnoreCase)))
                return "command";
            if (list.Any(f => string.Equals(f, "write", StringComparison.OrdinalIgnoreCase)))
                return "request";
        }
        return "command";
    }

    private static async Task<string?> DiscoverAsync(BlueZBus bus, string adapter, string mac, CancellationToken ct)
    {
        await bus.CallAsync(adapter, BlueZBus.AdapterIface, "StartDiscovery", ct).ConfigureAwait(false);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(12);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                var objects = await bus.GetObjectsAsync(ct).ConfigureAwait(false);
                var found = FindDevice(objects, adapter, mac);
                if (found is not null) return found;
                await Task.Delay(400, ct).ConfigureAwait(false);
            }
            Log("[link] 12 秒内没扫到设备广播");
            return null;
        }
        finally
        {
            try { await bus.CallAsync(adapter, BlueZBus.AdapterIface, "StopDiscovery", CancellationToken.None).ConfigureAwait(false); }
            catch { /* 没在扫也没关系 */ }
        }
    }

    private static async Task WaitServicesAsync(BlueZBus bus, string device, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var objects = await bus.GetObjectsAsync(ct).ConfigureAwait(false);
            if (objects.TryGetValue(device, out var ifaces)
                && ifaces.TryGetValue(BlueZBus.DeviceIface, out var props)
                && props.TryGetValue("ServicesResolved", out var resolved) && resolved is true)
                return;
            await Task.Delay(250, ct).ConfigureAwait(false);
        }
        throw new TimeoutException("连上了充电器，但 15 秒内没有枚举出 GATT 服务");
    }

    internal static string? PickAdapter(Dictionary<string, Dictionary<string, Dictionary<string, object>>> objects)
    {
        string? any = null;
        foreach (var (path, ifaces) in objects)
        {
            if (!ifaces.ContainsKey(BlueZBus.AdapterIface)) continue;
            any ??= path;
            if (IsPowered(objects, path)) return path;
        }
        return any;
    }

    private static bool IsPowered(Dictionary<string, Dictionary<string, Dictionary<string, object>>> objects, string adapter)
        => objects.TryGetValue(adapter, out var ifaces)
           && ifaces.TryGetValue(BlueZBus.AdapterIface, out var props)
           && props.TryGetValue("Powered", out var on) && on is true;

    internal static string? FindDevice(Dictionary<string, Dictionary<string, Dictionary<string, object>>> objects, string adapter, string mac)
    {
        foreach (var (path, ifaces) in objects)
        {
            if (!path.StartsWith(adapter, StringComparison.Ordinal)) continue;
            if (!ifaces.TryGetValue(BlueZBus.DeviceIface, out var props)) continue;
            if (props.TryGetValue("Address", out var addr) && addr is string text
                && string.Equals(text.Trim(), mac, StringComparison.OrdinalIgnoreCase))
                return path;
        }
        return null;
    }

    internal static string FormatMac(ulong address)
    {
        var parts = new string[6];
        for (int i = 5; i >= 0; i--)
        {
            parts[i] = (address & 0xFF).ToString("X2");
            address >>= 8;
        }
        return string.Join(":", parts);
    }

    private static string Parent(string path)
    {
        int i = path.LastIndexOf('/');
        return i > 0 ? path[..i] : path;
    }
}
