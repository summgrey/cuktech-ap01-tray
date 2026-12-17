# 酷态科 15 号电能基站 · 任务栏功率表（Cuktech AP01 Tray）

<p align="center">
  <img src="docs/screenshots/settings_taskbar.png" alt="设置页 · 任务栏（分口 2×2）" width="720">
</p>

一个给 **酷态科 15 号电能基站**（底座 TA1408 + 万象屏 AP01，型号 `njcuk.enstor.ap01`）做的 Windows 托盘小工具：
在任务栏直接看四个 USB 口（C1 / C2 / C3 / A）的实时功率，也可以切成单行总功率；点开托盘面板还能看电压 / 电流、切场景模式、开关单口、定时关闭等。
界面按旁边 TrafficMonitor 网速窗的字号与句式对齐，并带一个可拖动的科技感设置窗口。

> 本项目基于 [Blank2007/cuktech-ultra-tray](https://github.com/Blank2007/cuktech-ultra-tray)（MIT，0.6.3）修改而来，保留了上游对酷态科 10 号 Ultra 的蓝牙路径；**新增 15 号电能基站（AP01）的米家云读取与一体化的任务栏四口功率 / 设置页**。原文见 [docs/upstream/](docs/upstream/)。

---

## 功能一览

- **任务栏 2×2 四口功率**：上行 `C1` `C2`，下行 `C3` `A`；格式 `C1: 0.0 W`；贴 TrafficMonitor 左侧，找不到网速窗时自动回退托盘左侧 / 任务栏右端。
- **总功率 ↔ 分口一键切换**：在任务栏功率块上 **右键** 即切换（静默、落盘）；暂停跟随也可在设置页「显示模式」里改。
- **总功率样式可配**：字号（自动 16dip / 12 / 16 / 20）、着色（单色墨 / 按功率档分色）、加粗、单位、小数位；总功率宽度按模板固定，不随读数跳动。
- **对齐网速窗**：微软雅黑 9pt（12dip）常规、单色墨（浅底纯黑 / 深底纯白）、两行各 16dip、与网速窗边挨边；列间距 `4/8/12/16`、行间距 `0/2/4/6` 可调，空间不够时行间距自动收敛（设置页 chip 描边变琥珀色提示）。
- **科技感设置窗口**（640×600，深空蓝黑 + 点阵网格 + 电光青）：`任务栏 / 通用 / 关于` 三页签，标题栏可拖动；顶部「实时预览条」用固定样例随设置即时变化；底部「恢复默认」可 8 秒内撤销。
- **主面板**（托盘 / 任务栏块左键打开）：读数 / 控制 / 模式 / 曲线 四页；单口开关、场景模式、定时关闭、面板固定 / 置顶 / 贴边浮球（浮球可拖离边缘变成普通面板，托盘右键可「关闭浮球」）。
- **多屏 / DPI**：按显示器工作区摆放，非固定面板固定弹出在工作区右下（右 16、底 12dip），不再跟随鼠标或被任务栏截断。
- **只读优先与严格范围**：配对后只向 AP01 的 `did` 发请求；账号下其它设备只本地计数、不打印、不读取属性、不调用蓝牙取密钥。没有任何自建服务器或遥测。
- **单文件绿色版**：`CuktechTray.exe` 自包含（约 94MB，免装 .NET）；支持「安装到本机」写入用户目录、开始菜单快捷方式与设置 → 应用卸载入口，不需要管理员权限。

### 界面截图

以下图片均由程序 `--settings-render` 离线渲染（示例数值，仅用于展示界面；实际运行时显示你的设备读数）：

| 设置 · 任务栏（分口 2×2，13 行） | 设置 · 任务栏（总功率，10 行） |
|---|---|
| ![分口设置页](docs/screenshots/settings_taskbar.png) | ![总功率设置页](docs/screenshots/settings_taskbar_total.png) |

| 单行形态（非 AP01，4 行） | 任务栏未显示（降显 + 未显示胶囊） |
|---|---|
| ![单行设置页](docs/screenshots/settings_taskbar_single.png) | ![未显示状态](docs/screenshots/settings_taskbar_off.png) |

| 通用（启动 / 面板 / 设备） | 关于（版本 / 文件 / 安装） |
|---|---|
| ![通用设置页](docs/screenshots/settings_general.png) | ![关于页](docs/screenshots/settings_about.png) |

更多技术说明见 [docs/AP01.md](docs/AP01.md)，本轮改动记录见 [CHANGELOG-AP01.md](CHANGELOG-AP01.md)。

---

## 安装与首次使用

1. 从 [Releases](https://github.com/summgrey/cuktech-ap01-tray/releases) 下载最新 `CuktechTray-<版本>.exe`（0.6.4 起；首个版本 v0.6.3-ap01.1 的资产名为 `CuktechTray.exe`），或自行构建（见下），放到任意可写目录双击运行。
2. 首次启动按向导扫码登录小米账号（米家云）。程序**只列出 `njcuk.enstor.ap01`**，不会读取其它米家设备。
3. 登录会话保存在 `%LOCALAPPDATA%\CuktechTray\session.json`（含 token，程序会收紧文件权限；不要分享此文件）。
4. 托盘出现图标、任务栏出现四口功率块即成功；右键托盘图标 →「设置…」可改外观与交互。
5. 需要安装版：在「设置 → 关于」点「安装到本机…」——复制程序到 `%LOCALAPPDATA%\Programs\CuktechTray\`，创建开始菜单快捷方式并登记卸载入口；「设置 → 应用」可卸载。安装时会一并复制 `settings.json`（设备配对与样式偏好）。

### 如何更新

- **0.6.4 起支持应用内一键更新**：到「设置 → 关于 → 检查更新」，或保持「设置 → 通用 → 启动时检查更新」开启（默认）。发现新版并确认后，程序会从本仓库 Releases 下载 `CuktechTray-<新版本>.exe`、校验 GitHub 提供的 SHA256、替换当前 exe 并自动重启；绿色版文件名里的版本号会跟着变，安装版保持 `CuktechTray.exe` 不变；`settings.json` 与登录会话保留。
- **旧版需手动升级一次**：`v0.6.3-ap01.1` 及更早构建里的更新检查还指向上游仓库，看不到本仓库的 0.6.4。请先退出托盘程序，手动下载 0.6.4 的 exe 覆盖旧 exe（或运行新版后到「设置 → 关于 → 安装到本机…」），重新打开一次即可。
- 手动更新：托盘右键「退出」→ 用新版 `CuktechTray-<版本>.exe` 覆盖安装目录（或绿色版目录）的 `CuktechTray.exe`，保留 `settings.json` → 从开始菜单/快捷方式重新打开。登录会话在 `%LOCALAPPDATA%\CuktechTray\`，通常无需重新扫码。
- 更新完成后程序会重新连接云端设备（约 4 秒）；会话过期时需重新扫码。
- 卸载：Windows「设置 → 应用 → CuktechTray → 卸载」，或在托盘菜单点「从这台电脑卸载…」。卸载删除安装目录及其中 `settings.json`，不删除 `%LOCALAPPDATA%\CuktechTray\`（会话 / 日志）。
- 维护者发版流程见 [docs/RELEASING.md](docs/RELEASING.md)：**按批次发布**，不是每次小改都发版；平时改动不会打扰你更新，攒够改动后统一升版本号并发布一次 Release。

---

## 操作说明

- **左键** 托盘图标或任务栏功率块：打开/收起主面板。
- **右键任务栏功率块**：分口 2×2 ↔ 总功率，静默切换并保存（仅 AP01 形态；10 号 Ultra 不带此项）。
- **右键托盘图标**：精简后的主菜单（AP01 单台约 12 项）：显示功率面板 / 显示控制页 / 收起面板或关闭浮球 / 定时关闭 / 充电模式 / 固定面板到桌面 / 面板始终在最前 / 贴边收成浮球 / 任务栏数字（显示开关、切到总功率或分口、任务栏数字设置…）/ 状态行 / 设置… / 退出。
- **设置 → 任务栏**：
  - 分口模式（13 行）：显示开关、显示模式、位置（自动/居中/托盘左/自定义）、列间距、行间距、字体、字号（自动/11/14/16）、加粗、口名、单位、小数位（自动/0/1/2）、着色（单色/按口分色）、主题（跟随系统/深色/浅色）。
  - 总功率模式（10 行）：显示开关、显示模式、位置、字体、字号（自动=16dip/12/16/20）、加粗、单位、小数位、着色（单色/按档分色）、主题。
  - 单行设备（非 AP01，4 行）：显示开关、位置、大小（小 72 / 中 84 / 大 104 / 自定义）、主题。
  - 改动即时生效；「恢复默认」重置任务栏页全部样式与位置（不动显示开关和面板），8 秒内可撤销。
- **面板与浮球**：贴边后按住浮球拖向屏内超过约 48dip 松手，即脱离贴边成为普通面板；只留浮球时右键菜单第 3 项为「关闭浮球」（同时清除贴边偏好）。
- **设置窗口**：拖动顶部标题栏可移动窗口；`Esc`、右上 `×`、「关闭」都只关窗不丢设置；支持 Tab / 方向键 / 空格 / 回车 / PageUp / PageDown 键盘操作；点窗口外不会关窗。

---

## 隐私说明（首启确认）

首次启动（或从 0.6.4 及更早版本升级到 0.6.5 后首次启动）会先显示一页「隐私说明」，点「同意并继续」才会往下走；点「不同意，退出」/ 关窗直接退出，不保存设置或登录信息。说明要点：

- 只与小米云（扫码登录、`home/rpc` 读取/下发）和 GitHub 更新接口通信；不埋点、不向自建服务器或第三方上传数据。
- 扫码后仅在本地筛出型号 `njcuk.enstor.ap01` 的 15 号电能基站；其它米家设备只计数跳过，不读属性、不显示名称、不调用蓝牙密钥。
- `settings.json`（设备标识、界面设置）在便携版 exe 同目录 / 安装版 `%LOCALAPPDATA%\Programs\CuktechTray\`；`session.json` 与 `logs/` 在 `%LOCALAPPDATA%\CuktechTray\`，仅留在本机。
- 15 号电能基站不用蓝牙：每 5 秒经小米云读取四口功率/开关/总功率/模式，面板上的开关与模式操作也经云端下发；旧版 10 号 Ultra 路径才使用电脑与充电器间的蓝牙。

<p align="center">
  <img src="docs/screenshots/privacy-consent.png" alt="隐私说明（首启确认）" width="520">
</p>

---

## 已知限制与说明

- **仅支持 AP01 的 4 个 USB 口**：设备的 4 个 AC 插口在米家 MIoT 协议中没有属性（规范未定义），因此无法读取功率也无法单独开关。读数为 0 可能只是该口空载，不代表断电。
- **云端 5 秒轮询**：数据经米家云 `home/rpc`，延迟约 1–5 秒；依赖网络与小米账号登录态；会话过期需重新扫码。
- **控制类写操作**（单口开关、场景模式 `set_properties`）已接入协议，但发布前未在 15 号电能基站上逐项真机验证；请自行确认所接设备可安全断电后再使用。
- **10 号 Ultra 路径**保留自上游（蓝牙直连）；本项目的主要真机验证都在 15 号电能基站（AP01）上完成。
- 深色任务栏下 TrafficMonitor 自身文字颜色由其自己的配置决定（默认纯黑），与本程序无关；本程序深色下使用白字墨色。
- 设置窗口全部为 Win32 自绘，暂不支持 UIA 读屏（键盘可达、焦点可见、对比度达标）。
- 首次升级到 0.6.4 之前，旧构建的更新检查仍指向上游，需要手动覆盖一次 exe；0.6.4 起才走本仓库的自动更新。
- Linux / macOS 目录为上游原样保留，其更新检查与发布脚本不在本衍生版维护范围内。
- 本项目是第三方非官方工具，与小米、酷态科无隶属或背书关系；因云端接口变化、固件更新或使用本工具导致的设备 / 数据风险由使用者自行承担。详见 [LICENSE](LICENSE) 与 [NOTICE](NOTICE)。

---

## 构建与开发

要求：Windows 10 19041+ / Windows 11 x64，[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（含 Windows 目标包）。

```powershell
# 调试构建（输出到 src/CuktechTrayAot/bin/Release/net8.0-windows10.0.19041.0/win-x64/）
dotnet build src/CuktechTrayAot/CuktechTrayAot.csproj -c Release

# 单文件自包含发布（免 .NET 运行时；不依赖 MSVC / NativeAOT）
dotnet publish src/CuktechTrayAot/CuktechTrayAot.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true -p:PublishAot=false -p:DebugType=none -o dist
```

常用命令行（发布版 `CuktechTray.exe`）：

| 参数 | 用途 |
|---|---|
| `--multi-selftest` | 离线自测（迁移、命名、任务栏网格 / 间距 / 总功率 / 浮球菜单分支等断言），不修改配置 |
| `--settings-render <目录>` | 离线渲染 6 张设置页 PNG（960×900，示例数据），不启动托盘 |
| `--ap01-live` | 只读云端实测（需要已有登录会话与 settings.json） |
| `--tray-only` | 只驻留托盘 / 任务栏，不主动弹面板 |
| `--standalone` / `--render` / `--render-dock` | 诊断与界面渲染（同上，见源码） |

> ⚠️ `--selftest` 会用测试配置覆盖 exe 旁的 `settings.json`，日常请**不要**直接运行；调试请用 `--multi-selftest`。

项目结构：`src/CuktechTray`（共享协议 / 设置 / 数据模型 / WinForms 版）、`src/CuktechTrayAot`（Windows 托盘与任务栏自绘宿主、设置窗、AP01 客户端）、`src/CuktechLogin`（小米云登录与 RPC）、`mac/` 与 `linux/`（上游的 macOS / Linux 版本）、`docs/`（文档与截图）。主要新增代码在：

- `src/CuktechLogin/XiaomiClient.cs` —— 小米云登录后增加 `home/rpc` 调用与 AP01 设备过滤；
- `src/CuktechTrayAot/Ap01DeviceClient.cs` —— 5 秒轮询、快照 / 端口数据映射；
- `src/CuktechTray/Settings.cs` —— AP01 档案、任务栏 / 总功率 / 间距等配置与迁移；
- `src/CuktechTrayAot/TaskbarGrid.cs`、`TaskbarWindow.cs` —— 2×2 / 总功率渲染、对齐样式、位置与主题；
- `src/CuktechTrayAot/TaskbarSettingsWindow.cs` —— 640×600 自绘设置窗口；
- `src/CuktechTrayAot/PanelWindow.cs`、`TrayApp.cs` —— 浮球拖离/关闭、固定落点、右键切换与菜单。

---

## 致谢与引用

- **[Blank2007/cuktech-ultra-tray](https://github.com/Blank2007/cuktech-ultra-tray)**（MIT，0.6.3）—— 本仓库的上游：托盘 / 面板、小米登录、10 号 Ultra 蓝牙协议与整套 Windows AOT 骨架。
- **[zhongyang219/TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor)**（GPLv3）—— 仅作为任务栏网速显示的视觉样式与文字设置交互的参考；**未复制其代码**，本仓库不包含其源码。
- **AP01 / 万象屏协议资料**：
  - [interli3/cuktech-ap01-workbench](https://github.com/interli3/cuktech-ap01-workbench)（端口字节解码与云端 RPC 思路）
  - [wqytommy666/cuktech-screen-controller](https://github.com/wqytommy666/cuktech-screen-controller)
  - [MIoT Spec · njcuk.enstor.ap01](https://home.miot-spec.com/spec/njcuk.enstor.ap01)
- 上游 NOTICE 中列出的参考项目（`kairui1108/cuktech-ble-ha`、`kairui1108/cuktech-ble-esp32` 等）见 [NOTICE](NOTICE)。
- 本项目的代码、测试与文档在 AI 编程助手的协助下完成；维护者负责需求、真机验证与发布。截图均为离线渲染的示例数据，仓库不包含任何真实账号、设备标识或登录凭据。

## 许可

[MIT](LICENSE) © 2026 Blank2007、CuktechTray contributors。使用前请同时阅读 [NOTICE](NOTICE) 与 [第三方组件许可.txt](第三方组件许可.txt)。
