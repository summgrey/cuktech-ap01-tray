namespace CuktechTray;

/// <summary>
/// 一台设备客户端的完整门面：界面只用 <see cref="IDeviceView"/>，多设备车队（DeviceHub）
/// 还需要生命周期和「我是哪台」。目前有两套实现：
/// · <see cref="DeviceClient"/>     —— 10 号 Ultra 充电器，BLE 直连（原有路径）
/// · Ap01DeviceClient               —— 电能基站万象屏 AP01，米家云 RPC（方案 B）
/// </summary>
internal interface IDeviceClient : IDeviceView
{
    /// <summary>这台设备在 settings.json 里的档案。</summary>
    DeviceProfile Profile { get; }

    /// <summary>开始后台连接 / 轮询。</summary>
    void Start();

    /// <summary>断开当前会话并重连（云端后端忽略即可，下一轮轮询自己会重试）。</summary>
    void Restart();

    /// <summary>停掉后台循环。</summary>
    Task StopAsync();
}
