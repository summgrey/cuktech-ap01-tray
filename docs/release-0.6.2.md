# 0.6.2 —— 坏了能自己回来

> 这份是发 GitHub Release 用的正文草稿（中文），复制粘贴即可。英文见 [release-0.6.2.en.md](release-0.6.2.en.md)。

一句话：**这一版没有新功能，全在修「看起来像死了」**。真机连着跑了几天，出过三种状态——面板凭空消失之后再怎么点都出不来、
双击 exe 毫无反应、右键菜单点了没反应或者弹出来不收起。现在这三种都能自己恢复，而且下次再出问题，日志里能看出是谁动的手。

## 这次改了什么

### 1. 面板凭空消失 → 5 秒内自己回来

最难受的一种：进程还在、消息循环还活着、日志也照常写，但枚举它的窗口只剩 `CuktechAot.shell.1` 那个 1x1 的宿主窗口，
`CuktechAot.panel.*` 一个都没有（启动日志里那个 panel hwnd 也已经 `IsWindow` 为假）。

代码里能销毁面板的只有 `Dispose`（重建 / 退出两条路），可日志里没有任何重建行——也就是说`_panels` 里躺着一个
「窗口没了、对象还在」的僵尸，而 `TogglePanel` 因为固定面板不收（`HideNow` 早退且不记日志）、
`ActivePanel` 因为 `_focus` 非空而不补建，于是整个程序安静地死掉。现在：

- `EnsurePanelsAlive(why)`：每次要动面板（点托盘 / 请求拉起 / 定时器点名）先点名一遍，`!_panels.IsValid` 的踢掉重建，
  `_focus` 指空了就补一块，日志 `[panel] 自愈(why)：车队 n=… 死=… -> 重建`
- 定时器里每 5 秒点名（`watchdog`），死一块就自己重建，**用户什么都不用做**（实测 4.1 秒回来）
- `ShowPanelOne` 成了守卫壳：窗口已经没了就记一行 `[panel] 窗口已经没了，跳过这块`，不再往死句柄上摆位置
- `PanelWindow.Dispose` 记一行 `[panel] dispose hwnd=… 线程=… 栈=…`（AOT 里取不到栈帧，但线程号能区分
  UI 线程还是后台线程）——下次再「凭空消失」就能看出是谁动的手

### 2. 双击 exe 没反应 → 两个进程都留话

第二个实例走「让位」分支时原来全静默（`catch {}` → `return 0`），失败也不说。现在：

- 让位成功写 `[start] 已有实例在跑：已请求它把面板弹出来`，失败写 `[start] 已有实例在跑，但通知它失败: …`
  （低权限进程打不开高权限实例的事件，就是这条 `UnauthorizedAccessException`）
- 收到请求的那一侧也核对结果：`ShowPanel(verify: true)` 700ms 后回看，没看见面板就重建再弹一次，两次还不行才放弃并留日志

### 3. 右键菜单点了没反应 / 弹出来不收起

菜单的 owner 是那个 1x1 的 `CuktechAot.shell.1` 宿主窗口，它从来没 `ShowWindow` 过——**没显示过的窗口 `SetForegroundWindow`
是空操作**，菜单拿不到前台就会「挂着不走」（实测真机上那个菜单挂了一分半）。现在：

- 宿主窗口挪到 `-32000,-32000` 后 `ShowWindow(SW_SHOWNOACTIVATE)`（`WS_EX_TOOLWINDOW`，不出任务栏按钮），
  菜单关掉后再把前台还给原来的窗口
- `NativeMenu` 加了「同一个时间只开一个菜单」的闸（`IsOpen` 是真的了）与「刚关掉 250ms 内的重复右键忽略」，
  避免 `WM_RBUTTONUP` 与 `WM_CONTEXTMENU` 各开一个

### 4. 两个诊断开关（只在带参数启动时生效，不影响正常使用）

- `--panel-zombie`：6 秒后把面板窗口悄悄销毁，再模拟「用户又双击了一次 exe」，用来看自愈链条
- `--instance-tag=xx`：换成另一套单实例互斥体与唤醒事件，真机那份正跑着也能演练「第二个实例让位 → 第一个实例弹出面板」

### 5. mac 版也补了一处同类的「拉不起来」：macOS 0.2.1

macOS 不会给同一个 app 起第二个进程。用户从访达 / 启动台 / Dock 再点一次时，系统只往已经运行的实例发一个 reopen 事件，
而 0.2.0 及以前没实现 `applicationShouldHandleReopen`，这个事件被直接丢掉——面板已经收起、或者被别的窗口压着时，
「再点一下」看起来就是完全没反应。现在转给 `TrayController.handleReopen()`：按状态栏图标的位置把面板摆出来并激活 app；
配对向导正开着的话只把向导提到前面，不叠面板。

### 验证

- `dist\CuktechTray.exe --selftest`（真机充电器在场）：`[ok] 认证完成 3718ms 固件=2.1.2_0073`、`[cfg] port_switch=0x0f`、`[selftest] ok`
- 僵尸态自愈（`--panel-zombie`）：销毁面板后 4.1 秒 `[panel] 自愈(watchdog)：车队 n=1 死=1 -> 重建` → `restore … visible=True`
- 销毁后模拟双击 exe： `[panel] 自愈(show)` → 重建 → `[panel] show n=1 anchor=False verify` → 700ms 回看通过、不重试
- 跨实例让位（`--instance-tag`）：第二个进程 `[start] 已有实例在跑：已请求它把面板弹出来` → 老实例 `[panel] show … verify` → `restore visible=True`
- 菜单：连发 `WM_RBUTTONUP` 与 `WM_CONTEXTMENU` 只开一个菜单，ESC 能收起
- `tools\check-ui.ps1 -StrictHash`：点击区、任务栏摆位、渲染图逐像素比对全绿

## 怎么升级

- **Windows**：托盘右键 →「检查更新」，或直接覆盖 `CuktechTray.exe`。配置不动（面板位置、任务栏数字位置、定时规则都保留）
- **macOS**：同一份 Release 里的 `CuktechTray-0.2.1-mac.zip` 是 **0.2.1**；解压替换掉旧的 .app，配对信息和 `config.json` 都保留

## 文件

| 文件 | 大小 | 说明 |
| --- | --- | --- |
| `CuktechTray-0.6.2-win.exe` | **11.0 MB**（11,576,320 字节） | Windows：绿色版 + 安装器二合一 |
| `CuktechTray-0.2.1-mac.zip` | **1.9 MB**（1,944,963 字节） | macOS：0.2.1 的 .app（universal，Apple Silicon 与 Intel 都跑） |

## 校验

```
文件   CuktechTray-0.6.2-win.exe  （本地 build 出来叫 CuktechTray.exe，同一个文件）
大小   11,576,320 字节
版本   0.6.2.0
SHA256 A880F8AEF2CBA900C9EEEEFAEB7E8231DE6960035D9877E78781EAA1C95D2ABD

文件   CuktechTray-0.2.1-mac.zip    （解出来是 CuktechTray.app，Info.plist 里 CFBundleShortVersionString = 0.2.1）
大小   1,944,963 字节
SHA256 CB58D76E1186CE55D0EB8A557DA1AB95BA7635F18BF391F570DD8103614336F6
```

## 系统要求

- Windows 10 2004（内部版本 19041）及以上，x64；不需要装运行时（NativeAOT 单文件）
- macOS 13 或更新，Apple Silicon 与 Intel 都行（universal）
- 硬件还是「酷态科 10 号 Ultra」充电器 + 蓝牙（BLE），最多四台

## 已知

- 那次「面板凭空消失」到底是谁销毁的窗口**还没查出来**（旧日志里既没有重建行、也没有 dispose 行）。这一版补的是
  「坏了能自己回来 + 下次能查」，不是找到了真凶——如果新版本日志里出现 `[panel] 自愈` 或 `[panel] dispose`，把那一行发我
- 「菜单点别处自动收起」这条只能在实机上确认：本机的调试进程是低权限（Low IL），抢不到前台，没法自动验证
- Windows 的 exe **没有代码签名**，首次运行会弹蓝色的「Windows 已保护你的电脑」，点「更多信息 → 仍要运行」即可
- macOS 的 .app 是 ad-hoc 签名，第一次打开要在「隐私与安全性」里点「仍要打开」

## 致谢

- [@kairui1108](https://github.com/kairui1108)：最早把酷态科 10 号 Ultra 的 BLE 协议写下来的两个项目
- [@editwe](https://github.com/editwe)、[@linglu114](https://github.com/linglu114)、[@a1287448852](https://github.com/a1287448852) 与所有提 issue、提 PR 的人
