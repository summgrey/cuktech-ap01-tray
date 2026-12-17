using Tmds.DBus.Protocol;

namespace CuktechTrayLinux;

/// <summary>
/// BlueZ 的 D-Bus 客户端。只包这一层用得到的方法：找适配器、发现设备、连上、读写 GATT、订通知。
/// MessageWriter 是 ref struct，不能跨 await，所以组包都放在同步方法里。
/// </summary>
internal sealed class BlueZBus : IDisposable
{
    public const string Service = "org.bluez";
    public const string AdapterIface = "org.bluez.Adapter1";
    public const string DeviceIface = "org.bluez.Device1";
    public const string ServiceIface = "org.bluez.GattService1";
    public const string CharIface = "org.bluez.GattCharacteristic1";

    private readonly Connection _conn;
    private IDisposable? _match;

    public BlueZBus(Connection conn) => _conn = conn;

    public static async Task<BlueZBus> OpenAsync(CancellationToken ct)
    {
        string address;
        try { address = Address.System ?? ""; }
        catch (Exception ex)
        {
            throw new InvalidOperationException("读不到系统 D-Bus 地址。桌面会话里的 system bus 通常是 unix:path=/var/run/dbus/system_bus_socket。", ex);
        }
        if (address.Length == 0)
            throw new InvalidOperationException("没有系统 D-Bus，BlueZ 用不了。");

        var conn = new Connection(address);
        try
        {
            await conn.ConnectAsync().ConfigureAwait(false);
            return new BlueZBus(conn);
        }
        catch (Exception ex)
        {
            conn.Dispose();
            throw new InvalidOperationException("连不上系统 D-Bus：" + ex.Message, ex);
        }
    }

    public void Dispose()
    {
        try { _match?.Dispose(); } catch { }
        _conn.Dispose();
    }

    public async Task<Dictionary<string, Dictionary<string, Dictionary<string, object>>>> GetObjectsAsync(CancellationToken ct)
    {
        var msg = ManagedObjectsMessage();
        return await CallAsync(msg, static (Message m, object? state) => ReadObjects(m), ct).ConfigureAwait(false);
    }

    public async Task CallAsync(string path, string iface, string member, CancellationToken ct)
    {
        try
        {
            await CallAsync(NoArgMessage(path, iface, member), static (Message message, object? state) => true, ct).ConfigureAwait(false);
        }
        catch (DBusException ex) when (IsAlready(ex))
        {
            // Connect 在已经连着的时候会报 AlreadyConnected，接着用就行。
        }
        catch (DBusException ex)
        {
            throw Map(ex);
        }
    }

    public async Task WriteAsync(string charPath, byte[] data, string writeType, CancellationToken ct)
    {
        try
        {
            await CallAsync(WriteMessage(charPath, data, writeType), static (Message message, object? state) => true, ct).ConfigureAwait(false);
        }
        catch (DBusException ex) { throw Map(ex); }
    }

    public async Task<byte[]?> ReadAsync(string charPath, CancellationToken ct)
    {
        try
        {
            return await CallAsync(ReadMessage(charPath), static (Message m, object? state) => m.GetBodyReader().ReadArrayOfByte(), ct)
                .ConfigureAwait(false);
        }
        catch (DBusException ex) { throw Map(ex); }
    }

    public async Task SetPoweredAsync(string adapterPath, bool on, CancellationToken ct)
    {
        try
        {
            await CallAsync(PoweredMessage(adapterPath, on), static (Message message, object? state) => true, ct).ConfigureAwait(false);
        }
        catch (DBusException ex) { throw Map(ex); }
    }

    public async Task ListenAsync(Action<string, string, IReadOnlyDictionary<string, object>> onChanged)
    {
        var rule = new MatchRule
        {
            Type = MessageType.Signal,
            Sender = Service,
            Interface = "org.freedesktop.DBus.Properties",
            Member = "PropertiesChanged",
        };
        _match = await _conn.AddMatchAsync(
            rule,
            static (Message m, object? state) => ReadChanged(m),
            (Exception? ex, Changed value, object? state, object? observer) =>
            {
                if (ex is not null) return;
                try { onChanged(value.Path, value.Iface, value.Props); }
                catch { /* 通知回调不能把总线线程打死 */ }
            },
            ObserverFlags.None,
            this,
            this,
            false).ConfigureAwait(false);
    }

    /// <summary>诊断：打印适配器和设备，不连任何一台。失败把原因写出来，退出码仍由调用方决定。</summary>
    public static async Task<int> DumpAsync()
    {
        try
        {
            using var bus = await OpenAsync(CancellationToken.None).ConfigureAwait(false);
            var objects = await bus.GetObjectsAsync(CancellationToken.None).ConfigureAwait(false);
            int adapters = 0, devices = 0;
            foreach (var (path, ifaces) in objects)
            {
                if (ifaces.ContainsKey(AdapterIface))
                {
                    adapters++;
                    string powered = ifaces[AdapterIface].TryGetValue("Powered", out var p) ? p?.ToString() ?? "?" : "?";
                    string addr = ifaces[AdapterIface].TryGetValue("Address", out var a) ? a?.ToString() ?? "" : "";
                    Console.WriteLine("adapter " + path + " powered=" + powered + " address=" + addr);
                }
                if (ifaces.ContainsKey(DeviceIface))
                {
                    devices++;
                    string addr = ifaces[DeviceIface].TryGetValue("Address", out var a) ? a?.ToString() ?? "" : "";
                    string name = ifaces[DeviceIface].TryGetValue("Name", out var n) ? n?.ToString() ?? "" : "";
                    Console.WriteLine("device " + addr + " " + name + " " + path);
                }
            }
            Console.WriteLine("objects=" + objects.Count + " adapters=" + adapters + " devices=" + devices);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private async Task<T> CallAsync<T>(MessageBuffer message, MessageValueReader<T> reader, CancellationToken ct)
    {
        var call = _conn.CallMethodAsync(message, reader, this);
        if (!ct.CanBeCanceled) return await call.ConfigureAwait(false);
        var done = await Task.WhenAny(call, Task.Delay(Timeout.Infinite, ct)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return await call.ConfigureAwait(false);
    }

    private MessageBuffer NoArgMessage(string path, string iface, string member)
    {
        var writer = _conn.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, path, iface, member, "", MessageFlags.None);
        return writer.CreateMessage();
    }

    private MessageBuffer ManagedObjectsMessage()
    {
        var writer = _conn.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, "/", "org.freedesktop.DBus.ObjectManager", "GetManagedObjects", "", MessageFlags.None);
        return writer.CreateMessage();
    }

    private MessageBuffer WriteMessage(string path, byte[] data, string writeType)
    {
        var writer = _conn.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, path, CharIface, "WriteValue", "aya{sv}", MessageFlags.None);
        writer.WriteArray(data);
        writer.WriteDictionary(new Dictionary<string, VariantValue>
        {
            ["type"] = VariantValue.String(writeType),
        });
        return writer.CreateMessage();
    }

    private MessageBuffer ReadMessage(string path)
    {
        var writer = _conn.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, path, CharIface, "ReadValue", "a{sv}", MessageFlags.None);
        writer.WriteDictionary(new Dictionary<string, VariantValue>());
        return writer.CreateMessage();
    }

    private MessageBuffer PoweredMessage(string adapter, bool on)
    {
        var writer = _conn.GetMessageWriter();
        writer.WriteMethodCallHeader(Service, adapter, "org.freedesktop.DBus.Properties", "Set", "ssv", MessageFlags.None);
        writer.WriteString(AdapterIface);
        writer.WriteString("Powered");
        writer.WriteVariantBool(on);
        return writer.CreateMessage();
    }

    private static Dictionary<string, Dictionary<string, Dictionary<string, object>>> ReadObjects(Message message)
    {
        var reader = message.GetBodyReader();
        var result = new Dictionary<string, Dictionary<string, Dictionary<string, object>>>(StringComparer.Ordinal);
        var objectsEnd = reader.ReadArrayStart(DBusType.DictEntry);
        while (reader.HasNext(objectsEnd))
        {
            string path = reader.ReadObjectPathAsString();
            var ifaces = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            var ifEnd = reader.ReadArrayStart(DBusType.DictEntry);
            while (reader.HasNext(ifEnd))
            {
                string iface = reader.ReadString();
                var props = reader.ReadDictionaryOfStringToVariantValue();
                var plain = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in props)
                    plain[kv.Key] = Plain(kv.Value);
                ifaces[iface] = plain;
            }
            result[path] = ifaces;
        }
        return result;
    }

    private readonly record struct Changed(string Path, string Iface, Dictionary<string, object> Props);

    private static Changed ReadChanged(Message message)
    {
        var reader = message.GetBodyReader();
        string iface = reader.ReadString();
        var props = reader.ReadDictionaryOfStringToVariantValue();
        _ = reader.ReadArrayOfString();
        var plain = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var kv in props)
            plain[kv.Key] = Plain(kv.Value);
        return new Changed(message.PathAsString ?? "", iface, plain);
    }

    internal static object Plain(VariantValue v)
    {
        switch (v.Type)
        {
            case VariantValueType.Bool: return v.GetBool();
            case VariantValueType.Byte: return v.GetByte();
            case VariantValueType.Int16: return v.GetInt16();
            case VariantValueType.UInt16: return v.GetUInt16();
            case VariantValueType.Int32: return v.GetInt32();
            case VariantValueType.UInt32: return v.GetUInt32();
            case VariantValueType.Int64: return v.GetInt64();
            case VariantValueType.UInt64: return v.GetUInt64();
            case VariantValueType.Double: return v.GetDouble();
            case VariantValueType.String: return v.GetString();
            case VariantValueType.ObjectPath: return v.GetObjectPathAsString();
            case VariantValueType.Signature: return v.GetSignature().ToString();
            case VariantValueType.Array when v.ItemType == VariantValueType.Byte:
                return v.GetArray<byte>().ToArray();
            case VariantValueType.Array when v.ItemType == VariantValueType.String:
                return v.GetArray<string>();
            case VariantValueType.Array when v.ItemType == VariantValueType.ObjectPath:
                return v.GetArray<string>();
            default:
                return v.ToString();
        }
    }

    private static bool IsAlready(DBusException ex)
        => ex.ErrorName.EndsWith("AlreadyConnected", StringComparison.Ordinal)
           || ex.ErrorName.EndsWith("InProgress", StringComparison.Ordinal);

    internal static Exception Map(DBusException ex)
    {
        string name = ex.ErrorName ?? "";
        if (name.EndsWith("ServiceUnknown", StringComparison.Ordinal) || name.EndsWith("NameHasNoOwner", StringComparison.Ordinal))
            return new InvalidOperationException("系统蓝牙服务没在跑。请安装 bluez，并确认蓝牙已经打开。", ex);
        if (name.EndsWith("AccessDenied", StringComparison.Ordinal)
            || name.EndsWith("NotAuthorized", StringComparison.Ordinal)
            || name.EndsWith("NotPermitted", StringComparison.Ordinal))
            return new InvalidOperationException("没有权限访问蓝牙。把当前用户加入 bluetooth 组后重新登录。", ex);
        if (name.EndsWith("NotReady", StringComparison.Ordinal))
            return new InvalidOperationException("蓝牙没开 · 请在系统设置里打开蓝牙", ex);
        string text = string.IsNullOrWhiteSpace(ex.ErrorMessage) ? name : ex.ErrorMessage;
        return new InvalidOperationException(text, ex);
    }
}
