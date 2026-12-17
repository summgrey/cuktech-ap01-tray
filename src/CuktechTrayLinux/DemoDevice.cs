using CuktechTray;

namespace CuktechTrayLinux;

/// <summary>
/// 没有充电器时把界面跑起来用的假设备。读数是固定的，开关和模式只改内存，
/// 底部会说明「没有写入充电器」。采集必须有真机，这里直接拒绝。
/// </summary>
internal sealed class DemoDevice : IDeviceView
{
    public const string Note = "演示模式，没有写入充电器";

    public event Action<Snapshot>? Updated;
    public event Action<DeviceSettingsState>? SettingsUpdated;
#pragma warning disable CS0067 // 接口要求这两个事件；演示模式不采样，所以不会触发
    public event Action<CaptureAccumulator>? CaptureUpdated;
    public event Action<CaptureResult>? CaptureFinished;
#pragma warning restore CS0067

    public Snapshot Last { get; private set; }
    public int PortSwitch { get; private set; } = 0x0F;
    public int SceneMode { get; private set; } = 2;
    public bool IsReady => true;
    public DeviceSettingsState DeviceSettings { get; private set; }
    public bool Capturing => false;
    public int CapturePort => -1;
    public CaptureAccumulator? CaptureStats => null;
    public CaptureResult? LastCapture => null;

    public DemoDevice()
    {
        DeviceSettings = SeedSettings();
        Last = SeedSnap();
    }

    public Task<DeviceClient.ControlResult> SetPortEnabledAsync(int portIndex, bool enabled, CancellationToken ct = default)
    {
        if (portIndex is < 0 or > 3) return Task.FromResult(DeviceClient.ControlResult.Fail("端口序号只能是 0~3（C1/C2/C3/A）"));
        if (enabled) PortSwitch |= 1 << portIndex;
        else PortSwitch &= ~(1 << portIndex);
        Publish();
        return Task.FromResult(DeviceClient.ControlResult.Success());
    }

    public Task<DeviceClient.ControlResult> SetPortSwitchAsync(int mask, CancellationToken ct = default)
    {
        PortSwitch = mask & 0x0F;
        Publish();
        return Task.FromResult(DeviceClient.ControlResult.Success());
    }

    public Task<DeviceClient.ControlResult> SetSceneModeAsync(int mode, CancellationToken ct = default)
    {
        SceneMode = mode;
        Publish();
        return Task.FromResult(DeviceClient.ControlResult.Success());
    }

    public Task<DeviceClient.ControlResult> RefreshSceneModeAsync(CancellationToken ct = default)
        => Task.FromResult(DeviceClient.ControlResult.Success());

    public Task<DeviceClient.ControlResult> RefreshAsync(CancellationToken ct = default)
    {
        Publish();
        return Task.FromResult(DeviceClient.ControlResult.Success());
    }

    public Task<DeviceSettingsState> ReadDeviceSettingsAsync(CancellationToken ct = default)
        => Task.FromResult(DeviceSettings.Clone());

    public Task<DeviceClient.ControlResult> SetScreenTimeoutAsync(int value, CancellationToken ct = default)
    {
        DeviceSettings.ScreenTimeout = value;
        SettingsUpdated?.Invoke(DeviceSettings.Clone());
        return Task.FromResult(DeviceClient.ControlResult.Success());
    }

    public Task<DeviceClient.ControlResult> SetIdleScreenOffAsync(bool on, CancellationToken ct = default)
    {
        DeviceSettings.IdleScreenOff = on;
        SettingsUpdated?.Invoke(DeviceSettings.Clone());
        return Task.FromResult(DeviceClient.ControlResult.Success());
    }

    public Task<DeviceClient.ControlResult> SetScreenLockAsync(bool on, CancellationToken ct = default)
    {
        DeviceSettings.ScreenLock = on;
        SettingsUpdated?.Invoke(DeviceSettings.Clone());
        return Task.FromResult(DeviceClient.ControlResult.Success());
    }

    public Task<DeviceClient.ControlResult> SetUsbLowCurrentAsync(bool on, CancellationToken ct = default)
    {
        DeviceSettings.UsbLowCurrent = on;
        SettingsUpdated?.Invoke(DeviceSettings.Clone());
        return Task.FromResult(DeviceClient.ControlResult.Success());
    }

    public Task<DeviceClient.ControlResult> SetLanguageAsync(int value, CancellationToken ct = default)
    {
        DeviceSettings.Language = value;
        SettingsUpdated?.Invoke(DeviceSettings.Clone());
        return Task.FromResult(DeviceClient.ControlResult.Success());
    }

    public Task<DeviceClient.ControlResult> SetProtocolAsync(int portIndex, ProtocolCap cap, bool on, CancellationToken ct = default)
    {
        if (DeviceSettings.ProtocolFlags is not uint flags) return Task.FromResult(DeviceClient.ControlResult.Fail("还没读到协议开关"));
        if (cap.Bit(portIndex) is not uint bit) return Task.FromResult(DeviceClient.ControlResult.Fail("这个口没有这种协议"));
        if (on) flags |= 1u << (int)bit;
        else flags &= ~(1u << (int)bit);
        DeviceSettings.ProtocolFlags = flags;
        SettingsUpdated?.Invoke(DeviceSettings.Clone());
        return Task.FromResult(DeviceClient.ControlResult.Success());
    }

    public Task<DeviceClient.ControlResult> SetCountdownAsync(int portIndex, int minutes, CancellationToken ct = default)
    {
        if (portIndex is < 0 or > 3) return Task.FromResult(DeviceClient.ControlResult.Fail("端口序号只能是 0~3（C1/C2/C3/A）"));
        DeviceSettings.Countdowns[portIndex] = minutes;
        SettingsUpdated?.Invoke(DeviceSettings.Clone());
        return Task.FromResult(DeviceClient.ControlResult.Success());
    }

    public DeviceClient.ControlResult StartCapture(int portIndex) => DeviceClient.ControlResult.Fail(Note);
    public void StopCapture() { }

    private void Publish()
    {
        var snap = SeedSnap();
        snap.PortSwitch = PortSwitch;
        snap.SceneMode = SceneMode;
        for (int i = 0; i < 4; i++) snap.Ports[i].Enabled = (PortSwitch & (1 << i)) != 0;
        Last = snap;
        Updated?.Invoke(snap);
    }

    private static Snapshot SeedSnap()
    {
        var s = new Snapshot
        {
            Connected = true,
            Status = "已连接",
            Firmware = "demo",
            PortSwitch = 0x0F,
            SceneMode = 2,
            At = DateTime.Now,
        };
        Fill(s.Ports[0], volts: 9.02, amps: 2.22, watts: 20.0, state: 0x01, idle: false);
        Fill(s.Ports[1], volts: 0, amps: 0, watts: 0, state: 0x00, idle: true);
        Fill(s.Ports[2], volts: 11.10, amps: 4.05, watts: 45.0, state: 0x11, idle: false);
        Fill(s.Ports[3], volts: 0, amps: 0, watts: 0, state: 0x00, idle: true);
        return s;
    }

    private static void Fill(PortReading p, double volts, double amps, double watts, byte state, bool idle)
    {
        p.HasData = true;
        p.Idle = idle;
        p.Enabled = true;
        p.Volts = volts;
        p.Amps = amps;
        p.Watts = watts;
        p.State = state;
    }

    private static DeviceSettingsState SeedSettings()
    {
        uint flags = 0;
        foreach (var bit in new[] { 0, 1, 2, 3, 8, 9, 10, 11, 16, 17, 24, 25 })
            flags |= 1u << bit;
        var s = new DeviceSettingsState
        {
            ScreenTimeout = 1,
            IdleScreenOff = true,
            ScreenLock = false,
            UsbLowCurrent = false,
            Language = 1,
            ProtocolFlags = flags,
            At = DateTime.Now,
        };
        for (int i = 0; i < 4; i++) s.Countdowns[i] = 0;
        s.Negotiations[0] = new Negotiation(7, 20);
        s.Negotiations[2] = new Negotiation(10, 45);
        return s;
    }
}
