# 多台充电器同时连 —— 方案（讨论稿）

> 状态：**只讨论，未开工**。日期 2026-11-29。
> 起因：issue #8「建议：多设备」—— @linglu114：「如题 我有两个 想同时连接」。
> 依据：本轮挨着把相关文件读了一遍（下面每个结论后面都带行号），加上 WinRT BLE 的并发限制。

---

## 0. 三句话

1. **能做。** 蓝牙这一层本来就是「一台设备一个连接对象」，是我们在上层写死了「只有一辆车」。把它拆成「车队」就行，协议、加密、认证一行都不用改。形态上我建议**每台充电器一块自己的小面板**（见 4.0），而不是一块面板切来切去。
2. **单台用户零感知。** 只有一台设备时，界面要和现在的 0.5.10 逐像素一致；多出来的东西全部藏在「有第二台」之后。
3. **真正的风险不在协议，在 Windows 蓝牙栈能同时扛几条连接。** 这个我本机验不了（只有一台充电器），方案里给了降级路线和「先发 beta 给 issue 作者试」的路。

---

## 1. 先回答「能不能」

### 1.1 协议层没有任何障碍（证据）

- 连接对象本身是每实例独立的：`WinRtMibleLink` 每个实例自己持 `BluetoothLEDevice` + `GattDeviceService`（`src/probe-cs/WinRtMibleLink.cs:24-28`），没有全局单例状态；唯一的静态只有日志回调 `Diag`（`:35`）。
- 认证是「每条连接各握手一次」：`DeviceClient.cs:686-694` 每轮 session 新建 `MibleSession(link, _settings.TokenBytes)`。token 本来就是每台设备各自的，天然不共享。
- 轮询是「每条连接各读四口」：`DeviceClient.cs:744-761`。

结论：**多开 N 个 `DeviceClient` 就是 N 条独立连接**，米家那套 MIoT TLV / AES-CCM / HKDF 完全不用动。这是这件事能做的最硬的依据。

### 1.2 真正的限制（这几条得说在前面）

| 限制 | 实际情况 | 对我们的影响 |
|---|---|---|
| 适配器并发连接数 | Win10/11 一般能挂 7 条左右 LE 连接，取决于适配器与驱动；便宜的 USB dongle（CSR4.0 那类）常常 3~4 条就开始掉 | 2 台没问题，3~4 台要看机器。所以方案里上限先按 4 台，并且「连不上」不能影响已经连上的那台 |
| 同一台设备只能挂一个中心 | 手机米家 App 连着时电脑连不上（**这是现在的既有现象，不是新问题**） | 多台之后提示要更具体：「客厅那台被手机占着」 |
| 采样带宽 | 每台每秒 4 条 GATT 往返（`:744-761`）。两台 = 8 条/秒 | 采样节拍必须**错开**，否则两台的命令在适配器里互相排队，超时率上升 |
| 认证耗时 | 单台握手实测 3.7～4.0 秒（日志 `[ok] 认证完成 3721ms`） | N 台串行启动：第二台要等第一台连上之后才开始，多花 4 秒。可接受 |

### 1.3 我这边验不了的部分（先说清楚）

- 本机只有一台 10 号 Ultra。**「两台真机同时出功率」这件事我验不了**，只能：
  a) 用「1 台真机 + 1 个格式合法但不在范围内的 MAC」验证隔离性（一台连不上不影响另一台、两台的退避不打架、UI 显示正确）；
  b) 真机双设备验证请 issue 作者 @linglu114（他有两台）或你帮忙试一台。
- 所以我建议：P1~P3 做完先在 issue 里发一个 beta，他试过再打正式版。

---

## 2. 现在为什么只能连一台（事实清单）

| 位置 | 现在是什么 | 后果 |
|---|---|---|
| `src/CuktechTray/Settings.cs:24-25` | `Mac` / `TokenHex` 各一份 | 配置只能描述一台设备 |
| `Settings.cs:168-170` | `IsComplete` = Mac 非空 且 TokenHex 24 位合法 | 全程序「配好没配好」只有一个答案 |
| `src/CuktechTray/DeviceClient.cs:22` | 构造只收 `Settings`，自己读 Mac/Token | 一个 client 绑死一份设置 |
| `DeviceClient.cs:672` / `:686` | `ParseMac(_settings.Mac)` / `_settings.TokenBytes` | 同上，两处硬读 |
| `DeviceClient.cs:26` | `WinRtMibleLink.Diag = s => Log(s)` 静态赋值 | 多实例会互相覆盖，日志串台 |
| `src/CuktechTrayAot/TrayApp.cs:25` `:35` | 单 `_client` / 单 `_snap` | 全程序只有一个「当前设备」 |
| `TrayApp.cs:305-341` | `UpdateTray` 只看一份 snap | 图标、tooltip 只能表达一台 |
| `src/CuktechTrayAot/PanelWindow.cs:53` `:56` `:223` | 单 `_client` / `_snap`；标题**硬编码**「酷态科 10 号 Ultra」 | 顶栏没有位置显示「这是哪台」 |
| `src/CuktechTrayAot/TaskbarWindow.cs:340` | `Label` 直接取 `snap.TotalWatts` | 任务栏数字只能是这一台 |
| `src/CuktechTrayAot/PowerHistory.cs:41-43` | `static readonly List<PowerPoint> Pts` | 曲线全程序共一份，两台会画成一条乱线 |
| `src/CuktechTrayAot/WizardWindow.cs:295-297` | 配对完成直接覆盖 `_settings.Mac = d.Mac` | 配第二台会把第一台挤掉 |
| `src/CuktechTray/Capture.cs:323` | `DefaultFileName` 里只有端口与时间 | 两台各采一次会撞文件名 |

这些加起来就是工作量的全部来源：**没有一处是「做不了」，都是「写死了一」**。

---

## 3. 数据层：从「一份设置一个设备」变成「一串设备」

### 3.1 新增 `DeviceProfile`

```csharp
/// <summary>一台充电器的身份与凭据。Mac 就是它的稳定 id，换机器、改名字都不变。</summary>
internal sealed class DeviceProfile
{
    public string Mac { get; set; } = "";          // "02:11:22:33:44:55"，小写冒号形式
    public string Name { get; set; } = "";         // 用户起的名，空 = 自动（10 号 Ultra · 4455）
    public string TokenHex { get; set; } = "";     // 24 位十六进制
    public bool Enabled { get; set; } = true;      // 暂时不想连的那台（比如收起来了）

    [JsonIgnore] public string Id => Mac.ToLowerInvariant();
    [JsonIgnore] public byte[] TokenBytes => Convert.FromHexString(TokenHex);
    [JsonIgnore] public bool IsComplete => Mac.Length > 0 && TokenHex.Length == 24;
    [JsonIgnore] public string DisplayName => Name.Length > 0 ? Name : "10 号 Ultra · " + Tail;
    private string Tail => Mac.Length >= 2 ? Mac[^2..].ToUpperInvariant() : "??";
}
```

名字为什么默认带 MAC 后两位：两台同型号放一起，用户第一眼必须能分清「这是哪个」。改成「书房」「客厅」是他自己的事（P2 给一个改名入口）。

### 3.2 `Settings` 加列表，并迁移老配置

- `ConfigVersion` 从 `2` 升到 `3`。
- 新增 `public List<DeviceProfile> Devices { get; set; } = new();`
- `Load()` 里迁移（对齐现有的 v1/v2 迁移写法，`Settings.cs:148-155`）：有 `Devices` 就用它；没有就把顶层 `Mac/TokenHex` 搬成一台，`Name` 留空走自动名。
- **镜像字段**：`Save()` 时把 `Devices[0]` 的 Mac/TokenHex 写回顶层 `Mac`/`TokenHex`，`IsComplete` 改成「`Devices` 里有任何一台完整」。这样：
  - 万一用户退回 0.5.x，旧版读顶层字段还能连第一台，不会「一降级就废」；
  - 老的单台代码路径（`--render` 演示、`AotChecks` 的自检）不用全改。

### 3.3 `DeviceClient` 泛化（改动很小）

- 构造签名：`DeviceClient(DeviceProfile profile, Settings settings, SynchronizationContext? ui)`；
- 体内三处：`_settings.Mac` → `_profile.Mac`（`:672`）、`_settings.TokenBytes` → `_profile.TokenBytes`（`:686`）、加一个 `_tag`；
- `Log()`（`:853`）前面统一加 `[dev 61a0] `，两台日志混在一个文件里也能分清；
- `WinRtMibleLink.ConnectAsync` 加可选参数 `Action<string>? diag = null`，每个 link 用自己那条，静态 `Diag` 只留给 probe 程序用 —— 这样 `:26` 那行静态赋值就不用抢了。

### 3.4 新增 `DeviceHub`（新文件，约 260 行）

职责：持有 N 个 client、负责**串行启动 / 相位错开 / 失败隔离 / 当前设备切换**，并对外假装成一个 client。

```csharp
internal sealed class DeviceHub : IDeviceView
{
    private readonly Settings _settings;
    private readonly SynchronizationContext? _ui;
    private readonly List<Entry> _all = new();      // Entry = profile + client + 状态
    private string _currentId = "";

    public event Action<DeviceProfile, Snapshot>? AnyUpdated;   // 任意一台更新（TrayApp 用）
    public event Action<Snapshot>? Updated;                     // 只有「当前那台」更新（面板用，兼容老签名）

    public void Start()
    {
        // 串行启动：第 i 台等前一台 IsReady 或 6 秒超时再起，别让 N 个握手同时打适配器
        // 相位错开：第 i 台首次采样往后推 i * PollMs / N
        // 节拍下限：实际周期 = max(settings.PollMs, 400 * N)，两台时 800ms 起
    }

    public IDeviceView Current { get; }        // 面板/采集/设置窗口都走这个门面
}
```

**门面是这次改造的关键技巧**：定义 `interface IDeviceView`，把 `DeviceClient` 现有的那套对外成员（`Last` / `IsReady` / `PortSwitch` / `SceneMode` / `Capturing` / `CaptureStats` / `LastCapture` / `DeviceSettings` / `Updated` / `CaptureUpdated` / `CaptureFinished` / `SettingsUpdated` / `SetPortEnabledAsync` / `SetPortSwitchAsync` / `SetSceneModeAsync` / `RefreshSceneModeAsync` / `StartCapture` / `StopCapture` / 设备设置的各个 `SetXxxAsync`）抽成接口。`DeviceClient` 直接实现它，`DeviceHub` 也实现它（转发给当前那台）。然后 `PanelWindow` / `CaptureWindow` / `DeviceSettingsWindow` 的字段类型从 `DeviceClient` 换成 `IDeviceView`，**方法体一行都不用改**。

---

## 4. UI：多出来的那一台放哪

前提：面板还是 **320×404**，**不加高**（加了所有截图和文案都得重做，用户也不一定想要一块更大的浮窗）。

### 4.0 形态：一台一块面板（推荐，替代原来的「一块面板切设备」）

你问的「两台两个面板」——**可以，而且我认为就该这么做。** 理由：

- `PanelWindow` 的固定状态、自动隐藏、当前页签、位置**全都是实例内状态**（`PanelWindow.cs:80-82`、`:941-952`、`:961-995`），多开几块天然互不干扰，不用额外写同步。
- 自动隐藏判定按**进程 pid** 看前景窗口（`PanelWindow.cs:948` `IsOwnWindow(GetForegroundWindow())`），所以焦点落在 A 面板上时 B 面板不会误收 —— 这正是多面板要的行为，白捡的。
- 每块顶栏写自己的设备名，「哪块是哪台」一眼看清，比切换菜单直观。
- 反而**省掉**「顶栏点开设备切换菜单」和「合计布局改造」这两块工作量。

要改的只有两处「全局唯一」：

1. `TrayApp._panel` 单个字段（`TrayApp.cs:67-69` 等约 30 处引用）→ `Dictionary<string, PanelWindow>`（键 = 设备 Mac）。
2. 面板的 4 个持久化字段从全局 `settings` 下沉到 `DeviceProfile`：`PanelPinned`、`PanelX`/`PanelY`、`PanelAlwaysOnTop`、`ChartSeconds`。迁移时把这几个值写给第一台，用户原来固定的那块位置不会丢。（当前页签 `Tab` 本来就不持久化，各实例独立，不用管。）

衍生规则（先写死，做的时候不用再纠结）：

| 场景 | 规则 |
|---|---|
| 托盘左键 | 一起弹出 / 一起收起（所有「启用」的设备） |
| 首次多台默认位置 | 自动错开：第一块放右下（沿用 `TrayApp.cs:402` 的 `ShowNear(wa.Right, wa.Bottom)`），第二块往左挪一个面板宽 + 12；一行排不下就换到上一行 |
| 菜单里的「固定面板到桌面」「面板始终在最前」「重置面板位置」 | 只作用于**当前焦点那块**（最后交互 / 鼠标下那块）；「重置」另加一项「全部重置」 |
| 台数多、屏幕小 | 不阻止，但只有用户「固定」的那几块常驻；其余点托盘才弹 |
| 退出 | 遍历 Dispose（`TrayApp.cs:1192` 改成循环） |
| 自动隐藏 | 每块各自计时，互不影响 |

代价：比「切换」方案多约 0.5 轮（位置记忆按设备存、默认位置要错开、菜单要认焦点面板），但省掉切换菜单与合计布局，**总体上不亏**。

示意图：`docs/plan-two-panels.png`（两块面板顶栏分别写着「书房」「客厅」，各自停在不同页签）。

### 4.1 面板（每台一块）

- **顶栏标题**：写这台设备的名字（用户起的名字；没起就用「10 号 Ultra · 4455」；只有一台时仍显示产品名「酷态科 10 号 Ultra」，与 0.5.10 保持一致）。宽度现在是死的 `150 * s`（`PanelWindow.cs:223`），改成 `MeasureText` 自适应 + 省略号，长名字不压状态文字。
- **状态文字**：每块写自己的（`已连接` / `正在连接…`），不写合计 —— 合计交给托盘 tooltip 和任务栏。
- **四个页签各自独立**（读数 / 控制 / 模式 / 曲线），这块看读数、那块看曲线，互不干扰。
- 不做「一格四台」的拼版 —— 有了多块面板之后，P4 那个合计视图大概率为零需求。

### 4.2 任务栏那块数字

- **多台用 `/` 隔开，一排各台的数**（已拍板）：`20.1/32.2W`，单位 `W` 只写一次、挂在最后。单台时和现在一模一样（`20.1W`），不做额外前缀。
- 顺序 = 配置里「启用」的顺序（和面板建立的顺序一致），不是按功率大小排 —— 位置不能自己跳，看着会乱。
- 还没连上 / 掉线的那台显示 `--`（沿用现在 `TaskbarWindow.cs:340` 的规则），所以两台都在时会看到 `20.1/--W`，一眼知道哪台掉了。
- 宽度：`TaskbarWidthDip` 默认 84 → 按台数放大（n 台 = 84 × n，上限 160；字号仍按 `11 × 宽/84` 跟着走，不会被切）。超过 3 台就只显示前 3 台 + `…`（4 台的时候 160 dip 也塞不下）。
- 右键菜单**不再**需要「任务栏显示合计/各台」这一项 —— 不做合计，也就没有选择。

### 4.3 托盘图标与 tooltip

- 图标语义不变：**任意一台在线 = 绿**（`TrayApp.cs:308`）。
- tooltip 从 2 行变多行（仍截 120 字符）：

```
合计 52.3 W
书房 20.1 W · C1 20.0W
客厅 32.2 W · C2 32.0W
```

任务栏那串数字不合计（一排各台的数），tooltip 第一行仍然给合计 —— 想一眼看总量就看 tooltip，日常扫一眼任务栏看的是「每台各多少」。

### 4.4 右键菜单

- 新增「设备」子菜单：每台一行，勾 = 当前焦点那台；右侧灰字显示状态（`已连接 · 20.1 W` / `未连接 · 正在连接…`）；点一行 = 把那块面板弹到最前（还没建就建一块）；底部「再多连一台…」和「管理设备…」。
- 「固定面板到桌面」「面板始终在最前」「重置面板位置」作用于当前焦点那块；「重置面板位置」多一项「全部重置」。
- 现有「重新配置设备…」保留，作用于当前焦点那台。

### 4.5 采集窗口 / 设备设置窗口

- 两者都拿 `DeviceHub`（即 `Current`），跟着当前设备走；多台时在窗口顶部写一行「正在看：客厅」，避免采错机器。
- CSV 文件名加设备后缀：`CuktechTray-C1-61a0-20261129-1530.csv`（`Capture.cs:323` 的 `DefaultFileName` 加一段），两台同一天采也不会撞。

### 4.6 配对向导

- 保存逻辑从「覆盖」改成 **upsert**：同 MAC 更新 token，新 MAC 追加到 `Devices` 并设为当前。
- 首次使用（`Devices` 为空）流程和现在一模一样。
- 配对成功后弹「配对好了」的托盘气泡 → 面板自动切到这新的一台。

---

## 5. 文件级改动清单

| 文件 | 改什么 | 量级 |
|---|---|---|
| `src/CuktechTray/Settings.cs` | 新增 `DeviceProfile`、`Devices`、迁移、镜像字段、`IsComplete` | 中（+120 行） |
| `src/CuktechTray/DeviceClient.cs` | 构造收 profile、三处取值、日志 tag、`IDeviceView` 实现 | 中（+60 行） |
| `src/CuktechTray/Models.cs` | `Snapshot` 加 `DeviceId` / `DeviceName`（渲染与日志用） | 小 |
| **新** `src/CuktechTrayAot/DeviceHub.cs` | 车队调度 + 门面 | 大（约 300 行） |
| **新** `src/CuktechTray/IDeviceView.cs` | 门面接口 | 小（约 40 行） |
| `src/CuktechTrayAot/TrayApp.cs` | `_client` → `_hub`；`_panel` → `Dictionary<string, PanelWindow>`（约 30 处引用要跟）；菜单设备子菜单、任务栏选择、tooltip、向导 upsert | 大（+300 行） |
| `src/CuktechTrayAot/PanelWindow.cs` | 顶栏标题走本实例绑定的设备名（`MeasureText` 自适应）、状态文字只写自己、面板状态读写走 `DeviceProfile` | 中（+120 行） |
| `src/CuktechTray/Settings.cs`（面板状态） | `PanelPinned`/`PanelX`/`PanelY`/`PanelAlwaysOnTop`/`ChartSeconds` 下沉到 `DeviceProfile`，迁移时写给第一台 | 小 |
| `src/CuktechTrayAot/TaskbarWindow.cs` | `Label` 按选择取合计或某台 | 小 |
| `src/CuktechTrayAot/PowerHistory.cs` | `static` 改成实例（每台一份） | 中（结构改动，约 30 行） |
| `src/CuktechTrayAot/CaptureWindow.cs` / `DeviceSettingsWindow.cs` | 字段类型换接口 + 标题显示设备名 | 小 |
| `src/CuktechTrayAot/WizardWindow.cs` | 保存改 upsert | 小 |
| **新** `src/CuktechTrayAot/DeviceManagerWindow.cs` | 「管理设备」：改名、启停、删掉一台 | 中（约 300 行，可放到 P2 末） |
| `src/CuktechTray/Capture.cs` | 文件名加设备后缀 | 小 |
| `src/CuktechTray/UpdateCheck.cs` / `Installer.cs` / `Updater.cs` | **不动** | — |

---

## 6. 分阶段（每一阶段都能单独发布，随时能停）

| 阶段 | 内容 | 用户能感知到什么 | 量级 |
|---|---|---|---|
| **P1 数据层** | `DeviceProfile` + 迁移 + `DeviceClient` 泛化 + `DeviceHub` + 日志前缀 + `--multi-selftest` | **什么都感觉不到**（单台必须和 0.5.10 逐像素一致，这是硬验收） | 1 轮 |
| **P2 UI** | 每台一块面板（`_panel` → 字典、默认位置错开、面板状态按设备存）、设备子菜单、任务栏合计/选择、tooltip 多行、向导 upsert、管理设备窗口 | 两台以上时每台各一块面板，各看各的 | 1.5 轮 |
| **P3 跟随** | 曲线每台一份、采集文件名、设置窗口跟随 | 曲线不再串台，采集分得清 | 0.5 轮 |
| **P4 合计视图**（可选） | 读数页四行 = 每台一行（最多 4 台），点一行钻进去；合计曲线 | 一眼看全部 | 1 轮 |
| **P5 mac 同步** | `AppSettings` 加 `devices`、`TrayController` 多个 `DeviceSession`、面板顶栏切换 → mac 0.2.0 | 两边对齐 | 1~1.5 轮 |
| **P6 文档发版** | README / CHANGELOG / release 稿 / 截图 → Windows 0.6.0 | — | 0.5 轮 |

**P1 的验收标准写死**：单台设备下，面板四个页签 + 任务栏数字 + 托盘 tooltip 与 0.5.10 **逐像素/逐字**一致（我会用现有截图对比脚本过一遍）。不一致就不许往 P2 走。

---

## 7. 风险与降级

| 风险 | 会看到什么 | 怎么兜 |
|---|---|---|
| 适配器扛不住第二条连接 | 第二台永远「正在连接…」 | 单台连上 10 秒后第二台仍失败 → 日志写 `[multi] 这台可能超出适配器并发能力`，界面上它显示「连不上」，**已经连上的那台不受影响** |
| 两台采样互相排队 | 数字跳、偶尔读超时 | 节拍错开 + 周期下限 `400 * N`；连续超时就把周期放慢一档（×1.5，最多 3 秒） |
| 两台同时重连打架 | 掉线风暴、认证失败刷屏 | 第 i 台重连延迟 `i × 1.5s` 起手；认证失败的退避已存在（5s→120s，`DeviceClient.cs:654-656`） |
| 迁移把手里的配置搞坏 | 单台用户一启动变「未配置」 | 迁移写断言进 `--selftest`；`Devices` 空但有顶层 Mac = 当成老配置再迁一次；配置写盘前先备份一份 `settings.json.bak` |
| 用户想退回旧版 | 旧版读不到设备 | 顶层 `Mac`/`TokenHex` 持续镜像 `Devices[0]`，0.5.x 仍能连第一台 |
| 名字太长挤坏顶栏 | 顶栏文字压到状态点 | 名字输入限 12 字；绘制时 `MeasureText` 截断加省略号 |
| mac 侧不同步 | 两个平台行为不一致 | P5 单列，不阻塞 Windows 发版 |

---

## 8. 已经定下来的 6 件事（2026-11-29 拍板）

原话：「都按你说的做吧 任务栏数字用/分隔就行」。

| # | 事 | 结论 |
|---|---|---|
| 1 | 上限几台 | **4 台**（对上读数页四行） |
| 2 | 面板形态 | **一台一块面板**（4.0 节） |
| 3 | 开机默认开几块 | **启用的全部开** |
| 4 | 任务栏数字 | **用 `/` 隔开各台的数，不做合计**（4.2 节） |
| 5 | 先发 beta 还是正式版 | **先发 beta 给 issue #8 那位试**（他有两台真机） |
| 6 | 版本号 | Windows **0.6.0**、macOS **0.2.0** |

---

## 9. 工作量

| 部分 | 量级 | 说明 |
|---|---|---|
| P1 数据层 | 1 轮 | 改动集中、可自检，风险最低 |
| P2 UI | 1.5 轮 | 每台一块面板（字典化 + 位置错开 + 状态下沉）+ 菜单 + 任务栏 + 管理设备窗口，截图要重做 |
| P3 跟随 | 0.5 轮 | 曲线实例化是结构改动，但不难 |
| P4 合计视图 | 1 轮（可选） | 我没放进主线，看你需不需要 |
| P5 mac | 1~1.5 轮 | `DeviceSession` 要按设备建多份，CI 里还要能截到多设备图 |
| P6 文档发版 | 0.5 轮 | |
| **合计（不含 P4）** | **约 5~5.5 轮** | 每一阶段结束都能发一个版本出去 |

---

## 10. 我的建议

**先做 P1 + P2，再问一句 issue 作者。** 理由是：P1 对单台用户零风险，P2 之后他就能自己试「两台同时连」行不行 —— 真机验证拿到结果，再决定要不要花 P4 那 1 轮去做合计视图、要不要花 P5 那 1.5 轮把 mac 也跟上。

P1 已经开工并跑完验收：`tools\check-ui.ps1 -StrictHash` 全绿（16 张渲染图、27 个点击区、121 行任务栏摆位），唯一变的一行是「关于」页上的版本号文字（0.5.10 → 0.6.0），单台行为与 0.5.10 逐像素一致。

---

## 11. P1 / P2 实际做了什么（2026-11-30 回填）

计划里的「P2 一台一块面板 + 菜单 + 任务栏」一条没少，落地时还多出几件计划里没写细的事，记在这里备查。

| 计划项 | 实际落点 |
|---|---|
| 数据层 `DeviceProfile` / v3 迁移 | `src\CuktechTray\Settings.cs`（`Devices`、`ConfigVersion`、`AddOrUpdate`、`SyncPrimary`、`Migrate`） |
| `IDeviceView` 门面 | `src\CuktechTray\IDeviceView.cs`；`DeviceClient` 与 `DeviceHub` 都实现它，所以面板 / 设置窗 / 采集窗的方法体一行没动 |
| 串行启动 + 相位错开 + 失败隔离 | `src\CuktechTrayAot\DeviceHub.cs` 的 `BootAsync`（前一台上线或等 6 秒、`stagger = Clamp(PollMs*(i+1)/n, 0, 2000)`） |
| 每台一块面板 | `TrayApp._panels` + `ActivePanel` + `AddPanel` / `RebuildPanels`；面板状态（位置 / 固定 / 置顶 / 曲线时长）下沉到 `DeviceProfile` |
| 任务栏 `/` 分隔 | `TrayApp.ComposeWidgetLabel`（纯函数，配 7 条 `--multi-selftest` 断言） |
| 设备子菜单 | `TrayApp.DeviceItems`：每台一行 + 名字加粗标出焦点那块，子项「弹出来 / 改名为… / 停用·启用 / 忘记这台」 |
| 计划外的第一件：改名窗口 | `src\CuktechTrayAot\RenameWindow.cs`（自绘，无输入法，中文靠 Ctrl+V）+ `--render-rename` 自查入口 |
| 计划外的第二件：曲线分桶 | `PowerHistory` 从单例列表改成 `Dictionary<string, Series>`，按设备 id 存 |
| 计划外的第三件：向导 upsert | `WizardWindow.Accept` 改调 `Settings.AddOrUpdate`，同一个 MAC 不再产生第二台 |

真机上抓出来并修掉的两个 bug（都不在计划里，但都会让多设备形态根本不可用）：

1. **固定面板在开机自启后不恢复**：开机自启写的是 `--tray-only`，而启动时「要不要弹面板」只看 `ShowOnStart`，于是固定到桌面的那几块永远不出现。现在只要有任意一块是固定状态就直接走恢复路径。
2. **没显示出来的面板会把位置存成 (0,0)**：存盘循环每 100 ms 读一次 `GetWindowRect`，面板隐藏时它给的是 (0,0)，于是把用户拖好的坐标写坏。现在隐藏的面板跳过不记。

验收：`--multi-selftest` 全过；`check-ui.ps1 -StrictHash` 全绿（17 张渲染图，含新增的改名窗）；一台真机（书房，已连接）+ 一台虚构 MAC（客厅，扫不到）同时跑，两块面板各显各的、第一台读数完全不受第二台失败影响。

