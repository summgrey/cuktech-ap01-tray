namespace CuktechTray;

/// <summary>
/// 面板 / 采集窗口 / 设备设置窗口眼里的「那台设备」。
///
/// 0.6.0 起程序能同时连多台：这些窗口不该关心自己拿到的是真的 <see cref="DeviceClient"/>，
/// 还是负责转发的 <see cref="CuktechTray.DeviceHub"/>。所以把 DeviceClient 的对外成员抽成这个接口，
/// 窗口里的字段类型从 DeviceClient 换成本接口，方法体一行都不用改 —— 这是多设备改造里最省事的一步。
///
/// 特意不包含 Start / Restart / StopAsync / Profile：生命周期和「我是哪台」由上层（TrayApp / DeviceHub）管，
/// 窗口没有资格去启动或停掉一条连接。
/// </summary>
internal interface IDeviceView
{
    event Action<Snapshot>? Updated;

    Snapshot Last { get; }

    /// <summary>当前端口开关位掩码（bit0=C1 … bit3=A），1=该口通电。</summary>
    int PortSwitch { get; }

    /// <summary>当前充电模式（1=AI 2=数码生态 3=单口 4=均衡），-1 = 还没读到。</summary>
    int SceneMode { get; }

    bool IsReady { get; }

    DeviceSettingsState DeviceSettings { get; }

    event Action<DeviceSettingsState>? SettingsUpdated;

    bool Capturing { get; }
    int CapturePort { get; }
    CaptureAccumulator? CaptureStats { get; }
    CaptureResult? LastCapture { get; }

    event Action<CaptureAccumulator>? CaptureUpdated;
    event Action<CaptureResult>? CaptureFinished;

    Task<DeviceClient.ControlResult> SetPortEnabledAsync(int portIndex, bool enabled, CancellationToken ct = default);
    Task<DeviceClient.ControlResult> SetPortSwitchAsync(int mask, CancellationToken ct = default);
    Task<DeviceClient.ControlResult> SetSceneModeAsync(int mode, CancellationToken ct = default);
    Task<DeviceClient.ControlResult> RefreshSceneModeAsync(CancellationToken ct = default);
    Task<DeviceClient.ControlResult> RefreshAsync(CancellationToken ct = default);

    Task<DeviceSettingsState> ReadDeviceSettingsAsync(CancellationToken ct = default);
    Task<DeviceClient.ControlResult> SetScreenTimeoutAsync(int value, CancellationToken ct = default);
    Task<DeviceClient.ControlResult> SetIdleScreenOffAsync(bool on, CancellationToken ct = default);
    Task<DeviceClient.ControlResult> SetScreenLockAsync(bool on, CancellationToken ct = default);
    Task<DeviceClient.ControlResult> SetUsbLowCurrentAsync(bool on, CancellationToken ct = default);
    Task<DeviceClient.ControlResult> SetLanguageAsync(int value, CancellationToken ct = default);
    Task<DeviceClient.ControlResult> SetProtocolAsync(int portIndex, ProtocolCap cap, bool on, CancellationToken ct = default);
    Task<DeviceClient.ControlResult> SetCountdownAsync(int portIndex, int minutes, CancellationToken ct = default);

    DeviceClient.ControlResult StartCapture(int portIndex);
    void StopCapture();
}
