# 代码审查修复记录（2026-12-08）

- 基准提交：`a222550`（v0.6.2 / macOS 0.2.1）
- 修复分支：`fix/review-20261208`；`ff89f91` 为 PR #12 的 head `3f728f1` 的 cherry-pick，本次修复提交 `f21940c`
- 范围：`src/**`（Windows AOT / 共享核心）+ `mac/**`；Linux 代码未改（只是把它合了进来）
- 后续（2026-12-08 晚）：按用户指示合入 PR #9、把三平台一起发成 **v0.6.3**（Windows 0.6.3 / macOS 0.2.2 / Linux 0.1.0），本节末尾记了两处合并时才暴露的问题
- 审查来源：[issue #10](https://github.com/Blank2007/cuktech-ultra-tray/issues/10)（macOS 0.2.1）、[issue #11](https://github.com/Blank2007/cuktech-ultra-tray/issues/11)（Windows 0.6.2 + 托盘菜单、PR #12）

## 验证结论

| 项目 | 命令 | 结果 |
| --- | --- | --- |
| Windows AOT 构建 | `build.ps1 -Aot` | 通过（仅 lld-link LNK4099 调试信息警告） |
| 真机连通自测 | `CuktechTray.exe --standalone --selftest` | `rc=0`，认证 2.1.2_0073，C1 8.0 W / C3 2.6 W / 合计 10.6 W |
| 定时器自测 | `--standalone --timer-selftest` | `rc=0`，`ok 时间算子/挂起/补执行/作废/重试/单口 全过` |
| 多设备/贴边自测 | `--standalone --multi-selftest` | `rc=0`，`ok 迁移/唯一键/名字/Primary/AddOrUpdate/任务栏串/贴边 全过` |
| 界面回归 | `tools\check-ui.ps1 -StrictHash` | `UI CHECKS OK (27 hit rects, 121 placement rows, 23 shots, pixel hashes compared)` |
| Windows CI | run `48086254077` | `ui checks` success |
| macOS CI | run `48086254169` | `core tests (linux)`、`build (universal)`（含 `swift test`、selftest、截图、pack）全 success |

> 说明：新增的 `--render-dock` 已进 `tools/check-ui.ps1` 与 `tools/baseline/renders.tsv`（5 张 dock 图）；曲线两张图的哈希本来就列在 `$hashExempt` 里不参与比较，这次随基线刷新一并更新。

## 一、Windows（issue #11）

### ①（高）定时关闭用缓存掩码整块写回，会把用户已关的口重新打开

- 定位：`src\CuktechTrayAot\TimerService.cs` 的 `HubTimerSink.ApplyAsync`（旧代码读 `PortSwitch` 缓存默认 0x0F，`mask & ~bit` 后整块写）。
- 修改：
  - `HubTimerSink` 改为持有 `Func<string, IDeviceView?>`（`public HubTimerSink(DeviceHub hub) : this(hub.ViewOf)`），不再读缓存掩码。
  - 单口规则（`Port` 0..3）走 `view.SetPortEnabledAsync(port, false)` —— 设备端「读-改-写」，不碰其它口；`Port` 越界（含 -1）时 `view.SetPortSwitchAsync(0)` 直接写 0x00。
  - `Fire` 改为最多 3 次尝试（`RetryDelay` 3 秒），只有成功才 `MarkDone`：记 `LastFireUnix`、删一次性规则、`Save()`；三次全失败走 `MarkFailed`：重复规则记当日已轮过（当天不再响），一次性规则留在原地按 `RetryBackoff`（30 秒）再补，等满 5 分钟仍连不上由 `Consider` 作废。
  - `Consider` 增加 `_running`（防同一规则并发）、`_retryAt`（退避），`PendingCount` 改锁 `_gate`。
  - 自测新增 4 组：失败一次后重试成功且成功才删规则、三次全失败时规则留下且 `LastFireUnix` 仍为 0、每天重复失败当天不重复写、`HubTimerSink` 单口只调用 `SetPortEnabledAsync` 且整块掩码写 0 次。

### ②（中）dev_key 进 `logs/app.log`

- 定位：`src\CuktechMible\MibleSession.cs` 认证成功那行 `t(... dev_key=...)`。
- 修改：日志改成「密钥派生完成（dev_key 16 字节、app_key 16 字节、IV 各 4 字节），设备 HMAC 校验通过」。全仓库 grep 确认日志侧只剩 `tokenLen=` 之类长度信息。

### ③（中）云会话与蓝牙 token 明文落盘

- 定位：`WizardWindow.SessionPath()`（exe 旁 `session.json`：user_id / ssecurity / service_token）、`settings.json` 每台 12 字节 token、`logs/` 目录。
- 修改（新增 `src\CuktechTrayAot\SecretFile.cs`）：
  - `session.json` 移到 `%LOCALAPPDATA%\CuktechTray\session.json`；旧的 exe 旁 `session.json` 按修改时间迁移（新位置更新则保留新的），迁移后删旧。
  - `Harden()`：`FileSecurity` + `SetAccessRuleProtection(true,false)`，只留当前用户 FullControl；`HardenDirectory()` 对 `logs\` 递归收紧。
  - `Program.cs` 启动时调用 `MigrateLegacySession()`、把 `Settings.Written = SecretFile.Harden` 挂上，并对 `settings.json`、`session.json`、`logs\` 各收紧一次（兼容老用户已有文件）。
  - `src\CuktechTray\Settings.cs` 的 `Save()` 改成原子写（写 `.tmp` 再 `File.Move` 覆盖）并在写完调用 `Settings.Written` —— 以后每次落盘都自动 0600。
- 说明：`settings.json` **位置不变**（AGENTS.md 明确便携版配置在 exe 旁），只收紧 ACL；日志包里没有 token（本来只打长度），分享 `logs/app.log` 不再带凭据。

### ④（中）0.6.2 自愈的三个边角

- (a) 700 ms 回看只看「有没有一块可见面板」，用户自己收起会被误判成「没弹出来」再硬弹一次。
  - 改成统计 `alive`/`deadPanels`：有可见面板 → 重置计数；窗口都在但都不可见（`deadPanels == 0 && alive > 0`）→ 记 `[panel] 回看：窗口都在（n），只是没显示，不再硬弹` 并放弃；只有确实有死窗口才 `RebuildPanels()` 重试（最多 2 次）。
- (b) 第二实例：互斥体拿到之后、`Local\CuktechTray.ShowPanel` 事件创建之前再启动会静默退出。
  - `Program.cs` 调换顺序：**先建唤醒事件**（失败写日志），再拿互斥体；`!isNew` 时对 `OpenExisting+Set` 重试 20×100 ms（共 2 秒），成功写 `已请求它把面板弹出来` 后退出；2 秒内等不到本程序的唤醒事件则记 `互斥体被占，但 2 秒内没等到本程序的唤醒事件（…）：按独立实例照常启动` 并继续启动（不再静默退出）。
- (c) 菜单选中后不把前台还给原窗口：`NativeMenu.Show` 记住 `prev = GetForegroundWindow()`，菜单关闭后（无论有没有选中）若 `prev` 有效且不是 owner 就 `SetForegroundWindow(prev)`。同时 `IsOpen` 改成真实状态（`_open`），新增重入保护与 `[menu] closed cmd=` 日志。

### ⑤ 托盘菜单（issue #11 第三节）

1. **左键也出菜单**：`TrayApp.OnAppMessage` 里 `WM_LBUTTONUP` / `NIN_SELECT` / `NIN_KEYSELECT` 与右键一样走 `ShowTrayMenu()`。
   - 最终交互：左键 = 右键 = 菜单；菜单第一项（加粗默认项）是「显示功率面板」，其后是「显示控制页（四路开关）」「收起面板（贴边的缩回浮球）」，与各设备项、设置、退出。原来「左键直接开关面板」的动作保留在菜单里（显示/收起两项）。
   - 连点不会闪一下就关：`ShowTrayMenu` 用 `NativeMenu.IsOpen` 挡重入 + 250 ms 关闭去抖（`_menuClosedAt`），两条消息（`WM_RBUTTONUP` 与 `WM_CONTEXTMENU`）只会开一个菜单。
2. **菜单文字/状态**：`NativeMenu` 里 `&` 一律转义成 `&&`（否则「C1 & C2」这类文案会把 `&C` 当快捷键），超过 76 字符截断加 `…`；分隔线在首尾自动跳过；每层子菜单各自算 `defaultPos`（原来共用外层变量，子菜单里加粗会错位）；加粗用 `MF_DEFAULT` + `SetMenuDefaultItem(defaultPos, 1)`；`MF_CHECKED`/`MF_GRAYED` 保持原语义。
3. **屏幕外 1×1 宿主**：`TrayApp` 构造时把 shell 窗口挪到 `-32000,-32000` 并以 `SW_SHOWNOACTIVATE` 显示 —— 从没 `ShowWindow` 过的窗口 `SetForegroundWindow` 是空操作，菜单会因为「owner 不在前台」不收起（这也是 0.6.1「菜单挂着不走」的成因之一）。

## 二、PR #12 审查（issue #11 第四节）

PR #12 的 diff 已 cherry-pick 进本分支（`ff89f91`），审查发现的 4 高 8 中按下面处理；悬浮球整套设计未重做。结论：**可合**（修完这轮后）。

| 编号 | 严重度 | 处理 | 修改点 |
| --- | --- | --- | --- |
| H1 DPI 变化后贴边面板脱离贴边 | 高 | 已修 | `ApplyScale()` 只保留一个判断：`_dock != None` 一律 `ApplyDockLayout(show: Visible, activate: false)`；未贴边才按 suggested/默认尺寸 `SetWindowPos` |
| H2 浮球拖不动、永不换边 | 高 | 已修 | `FinishDrag()` 删掉 ball 的提前 return，统一 `TryWorkAt + EdgeDock.TrySnap`，未命中用 `EdgeDock.Nearest` 吸到最近的边，并写 `[panel] drag-ball ->` |
| H3 托盘「收起」对贴边展开面板 = 彻底隐藏 | 高 | 已修 | `PanelWindow.HideNow` 贴边一律 `TuckToBall`（不再 `SW_HIDE`）；`HideAllPanels` 按 `ShowingBall / Pinned / Dock != None` 分派 |
| H4 固定面板被 tuck 成浮球 | 高 | 已修 | `TrySnap` 的 `tuckNow = tuck && !Pinned`；`HideNow` 首行 `if (Pinned && !force) return;`；固定时贴边但展开并提示「已固定，不收成浮球」 |
| M1 重入导致浮球 region 用旧尺寸 | 中 | 已修 | `ApplyDockLayout` 在 `SetWindowPos` 之后重读 `Width/Height` 再算 `SetRoundedRegion` |
| M2 菜单文案/配置与事实相反 | 中 | 已修 | 新增 `PanelWindow.ExpandedNow`，`ToggleEdgeBall` 与菜单文案都用它 |
| M3 回看用 `Any(Visible)` 失效 | 中 | 已修（另一种实现） | 回看改成 `IsValid && Visible` + alive/dead 区分，见 ④(a)；未引入 `_verifyTargets` 集合（多设备下要弹的目标就是全部面板，代价更大） |
| M4 贴边展开面板启动弹出后 12 秒消失 | 中 | 已修 | `StartupShow` / `RebuildPanels`：`Dock != None && !Pinned` 一律 `ShowBall(slot)`，只有固定面板才 `ShowPanelOne` |
| M5 浮球无回归、`--render-dock` 无视 `--render-demo` | 中 | 已修 | `Program.cs` 改成 `if (Has(args, "--render-demo")) dock.SetDemoSnapshot(...)`；`check-ui.ps1` 增加 `render-dock` 并刷新基线 |
| M6 `OnDpiChanged` 丢 suggested | 中 | 已修 | `WinBase` 从 `lParam` 解出 `Native.RECT` 传给 `OnDpiChanged`；未贴边面板用 suggested 左上角 |
| M7 贴边失败路径静默 | 中 | 已修 | `LogDockSkip()`（同因 1 秒一条）+ `[panel] unpeek` / `[panel] undock` 日志 |
| M8 与左键弹菜单的耦合 | 中 | 已核，无冲突 | 菜单动作走 `ShowPanel(true)`（不去抖），300 ms 去抖只服务旧的 toggle 路径；左侧菜单项「显示功率面板」在浮球态会 `OpenDocked` 展开 |
| L1 无负坐标用例 | 低 | 已修 | `EdgeDock.SelfCheck` 补 5 条负坐标断言（左屏左贴边、左屏 snap、右屏右边、上屏顶边、`Nearest`） |
| L2 多球 slot 被夹成重叠 | 低 | 已修 | `ShowBall` 按 slot 奇偶向两侧错开 |
| L3 收起箭头无命中区基线 | 低 | 未修 | 需要 `--probe-hits` 增加「贴边展开」档并刷新 `hits.txt`，属独立小任务，留给下个 PR |
| L4 `PaintBall` 文本无测量 | 低 | 已修 | 先量宽度，溢出时临时小字号绘制并 Dispose |
| L5 浮球常驻 TOPMOST 压全屏应用 | 低 | 未修 | 属设计取舍（P2），需要「全屏检测」新功能 |
| L6 `ClearEdge` 无日志 | 低 | 已修 | 见 M7 |
| L7 `ConfigVersion` 是否要 bump | 低 | 不需要 | 新字段有默认值 + Migrate 幂等，旧配置直接可用 |

## 三、macOS（issue #10）

1. **（高）保存过 identifier 时误接管别的 FE95 设备**：`CBMibleLink.adoptableConnected()` 抽成 `async` + 纯函数 `static pickAdoptable(preferred:connected:)` —— 有 `preferred` 只认它，不在已连接列表就返回 nil 去扫描按 MAC 核对；只有「没保存过 identifier」且已连接 FE95 恰好一台才接管。`finishConnect()` 不再通知上层存盘，新增 `public func confirmPeripheralIdentity()`，由 `DeviceSession.connectOnce()` 在 `authenticate()` 成功之后调用；重新配对换了 MAC 时 `TrayController.adoptPairedSettings` 会清掉旧 `peripheralId` 并保存。
2. **（中）dev_key 进 tray.log**：`mac/Sources/CuktechCore/MibleSession.swift` 的那行日志改成只说明密钥长度与校验结果。
3. **（中）重新配对后定时规则仍绑旧 MAC**：`TimerRule.rebind(_:to:)`（纯函数，返回迁移条数）+ `TimerService.rebind(to:)` 更新 `deviceMac`、写回规则并 `step()`；`TrayController.adoptPairedSettings` 里调用并写 `[timer] 重新配对（旧 → 新），N 条定时规则已迁到新设备`。
4. **（中）旧会话没停干净就起新会话**：向导完成回调先 `session = nil`，再 `await stopSession(old, timeout: 5)`（用 `StopFlag` 轮询，超时只记日志后继续），最后 `adoptPairedSettings` → `bootSession()`。
5. **（中）CoreBluetooth 调用不在创建 central 的串行队列**：`CBMibleLink` 全部 CB 调用（scan/stopScan/connect/cancel/retrieve/discover/setNotify/read/write）改走 `onCentralQueue {}`；`BleScanner` 的 `scanForPeripherals`/`stopScan` 走 `queue.async`。`finishConnect` 里装 delegate 与发起连接也回到 `queue`。
6. **（中）更新检查不跳 prerelease、下载地址无白名单**：`latestMacRelease()` 跳过 `prerelease`（写 `[update] 跳过预发布 <tag>`）；新增 `safeDownloadURL()` 只接受 `https` + `github.com` / `api.github.com` / `uploads.github.com` / `objects.githubusercontent.com` / `*.githubusercontent.com`，不合规就当没有更新。
7. **（中）reopen 只处理主窗口**：`TrayController.handleReopen() -> Bool`，向导/设置/定时/关于任一可见时只 `bringToFront()` 并返回 false（不再叠功率面板）；`main.swift` 的 `applicationShouldHandleReopen` 原样返回该值，controller 未就绪时返回 true。
8. **附加（审查提及的凭据落盘）**：`AppSettings.save()/load()` 后把 `config.json` 权限收紧到 `0600`（`restrictPermissions`，失败忽略）。

新增测试：`mac/Tests/CuktechBleTests/AdoptableDeviceTests.swift`（4 例，覆盖 pickAdoptable 的四种组合）、`mac/Tests/CuktechCoreTests/TimerRuleRebindTests.swift`（5 例，覆盖迁移/空 MAC/大小写/已匹配/多条）。

## 四、对 Linux 版（PR #9）的影响

- 未修改任何 Linux 代码，也未合并 `main`。
- 两个被 Linux 可能复用的共享文件有改动，但不改行为语义：`src\CuktechMible\MibleSession.cs`（只改一行日志文案）、`src\CuktechTray\Settings.cs`（`Save()` 变原子写 + 新增 `public static Action<string>? Written`，默认 null 不产生任何副作用）。PR #9 rebase 时这两处可能有文本冲突，逻辑上不需要改。
- `SecretFile.cs` 只在 `src\CuktechTrayAot\` 下，Windows 专用。

## 五、汇总表

| issue | 编号 | 严重度 | 状态 | 备注 |
| --- | --- | --- | --- | --- |
| #10 macOS | 1 误接管并写入错误 identifier | 高 | 已修复 | 新增单测 4 例 |
| #10 macOS | 2 dev_key 进日志 | 中 | 已修复 | |
| #10 macOS | 3 定时规则绑旧 MAC | 中 | 已修复 | 无单测改动外的迁移测试 5 例 |
| #10 macOS | 4 旧会话未 await | 中 | 已修复 | 5 秒上限，超时只记日志 |
| #10 macOS | 5 CB 调用不在串行队列 | 中 | 已修复 | CI 编译通过 |
| #10 macOS | 6 prerelease / 下载 URL | 中 | 已修复 | 新增 `safeDownloadURL` |
| #10 macOS | 7 reopen 只处理主窗口 | 中 | 已修复 | 返回值改为 Bool |
| #10 macOS | （附加）config.json 权限 | 低 | 已修复 | 0600 + 读取时顺手收紧 |
| #11 Windows | ① 定时整掩码写回 | 高 | 已修复 | 单口读-改-写、关全部口写 0x00、成功才记账 |
| #11 Windows | ② dev_key 进日志 | 中 | 已修复 | |
| #11 Windows | ③ 会话/token 明文落盘 | 中 | 已修复 | session.json 移 `%LOCALAPPDATA%`；settings.json 位置不变、ACL 0600；logs 目录收紧 |
| #11 Windows | ④a 回看误判 | 中 | 已修复 | alive/dead 区分 |
| #11 Windows | ④b 事件/互斥体顺序 | 中 | 已修复 | 先建事件、2 秒重试、失败按独立实例启动 |
| #11 Windows | ④c 菜单不还前台 | 中 | 已修复 | 记录 prev 并恢复 |
| #11 Windows | 三-1 左键也出菜单 | 中 | 已修复 | 左=右=菜单，菜单内保留「显示功率面板/收起面板」 |
| #11 Windows | 三-2 NativeMenu 显示/交互 | 中 | 已修复 | `&` 转义、76 字符截断、分隔线、子菜单默认项、归还前台 |
| #11 Windows | 三-3 屏幕外 1×1 宿主 | 中 | 已修复 | 宿主移到 -32000 并 ShowWindow |
| #11 Windows | 四 PR #12 H1-H4 | 高 | 已修复 | 见 PR #12 表 |
| #11 Windows | 四 PR #12 M1-M7 | 中 | 已修复 | M8 已核对无冲突 |
| #11 Windows | 四 PR #12 L1/L2/L4/L6 | 低 | 已修复 | L3/L5 未修（见下）；L7 不需要 |

## 六、未修项与理由

- **L3（收起箭头命中区基线）**：要给 `--probe-hits` 增加「贴边展开」档并刷新 `hits.txt`，与本次修复无耦合，建议单独 PR。
- **L5（浮球在全屏应用上方常驻）**：需要新增「检测全屏窗口并临时隐藏」的功能，属于产品取舍，不是缺陷修复。
- **把 `_verifyTargets` 精确记录**（审查 M3 的建议写法）：当前实现按「有没有死窗口」判断，已覆盖用户场景；多设备下要弹的目标就是全部面板，精确记录收益小于复杂度。

## 六点五、合并 PR #9 之后才暴露的两处

1. **Linux 构建挂掉**：`src/CuktechTrayAot/DeviceHub.cs` 被 `src/CuktechTrayLinux/CuktechTrayLinux.csproj` 用 `Compile Include` 链接，而 PR #12 在它的 `MultiSelfTest` 里加了 `EdgeDock.SelfCheck(...)`；`EdgeDock.cs` 只在 AOT 工程里，Linux 的 `net8.0` 没有 `WINDOWS` 符号所以直接 `error CS0103`。改为 `#if WINDOWS` 圈住那段断言（Linux 侧自测文案也不再提「贴边」）。教训：**共享源码里不能直接引用只属于某一端的类型**。
2. **`linux.yml` 的 `release-asset` job 传不上资产**：这个 job 只 `download-artifact`、没有 `checkout`，`gh release upload <tag>` 靠 git remote 推断仓库，于是报 `failed to run git: fatal: not a git repository` 退出 1。命令里补 `--repo "${GITHUB_REPOSITORY}"` 后通过。

## 七、复现/验证命令

```powershell
# Windows 构建 + 自测（--selftest 必须配 --standalone，且目录里要有真机 settings.json）
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Aot
\\.\src\CuktechTrayAot\out\CuktechTray.exe --standalone --selftest
\\.\src\CuktechTrayAot\out\CuktechTray.exe --standalone --timer-selftest
\\.\src\CuktechTrayAot\out\CuktechTray.exe --standalone --multi-selftest
tools\check-ui.ps1 -StrictHash
```
