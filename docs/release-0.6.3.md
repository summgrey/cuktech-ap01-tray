# 0.6.3 —— 审了一圈，顺手把浮球发了

> 这份是发 GitHub Release 用的正文草稿（中文），复制粘贴即可。英文见 [release-0.6.3.en.md](release-0.6.3.en.md)。

一句话：**按 GitHub 上两份审查报告（Windows #11、macOS #10）把高危与中危问题修了一遍，同时把 PR #12 的
「功率面板贴边收成浮球」修完发出来，Linux 0.1.0 也第一次跟着一起发。** 三个平台各自编号：Windows 0.6.3、macOS 0.2.2、Linux 0.1.0。

## 这次改了什么

### 1. 定时关闭会把已经关掉的其它口重新打开（高）

定时器原来拿缓存的端口掩码算 `mask & ~bit` 再整块写回，缓存默认是 `0x0F`——缓存一过期，用户「到点关 C1」的结果就是
**C1 关了、C2/C3/A 全被打开**。现在单口规则走设备端的读-改-写（`SetPortEnabledAsync`），「关全部口」直接写 `0x00`，
定时器不再读缓存。

### 2. 写失败也算执行成功（高）

`TimerService.Fire` 原来在写蓝牙之前就记下「已执行」、删掉一次性规则并保存配置，蓝牙一抖这条规则就永久消失了，
用户以为设了定时，实际什么都没发生。现在最多试 3 次（间隔 3 秒），**只有写成功才记账**；三次全失败时一次性规则留着重试
（30 秒退避），重复规则记「今天已轮过」，5 分钟都连不上才作废，每一步都写日志。

### 3. 凭据不再进日志、不再明文躺在 exe 旁边（中）

- `dev_key` 从日志里删掉了，Windows 与 macOS 都只剩「密钥长度 + HMAC 校验通过」
- `session.json`（user_id / ssecurity / service_token）搬到 `%LOCALAPPDATA%\CuktechTray\`，旧的自动迁移
- `settings.json`、`session.json`、`logs\` 的权限收紧到「只有当前用户」；保存配置改成原子写，写完自动收紧权限
- 结果：`logs/app.log` 可以放心发给别人看问题，里面没有密钥

### 4. 0.6.2 的自愈补三个边角（中）

- 700 ms 回看原来只看「有没有一块可见面板」，用户自己把面板收起会被当成没弹出来、再硬弹一次；现在区分
  「窗口死了（重建，最多 2 次）」和「窗口都在、只是没显示（不再硬弹）」
- 第二个实例在「互斥体拿到、唤醒事件还没建」的那一小段窗口里启动会静默退出；现在先建事件再拿互斥体，
  让位时对事件重试 2 秒，等不到就按独立实例照常启动并写日志
- 菜单里选完一项之后，把前台还给原来的窗口（原来键盘输入会落空）

### 5. 托盘菜单：左键也能开，显示与交互一起修（中）

- **左键现在也出菜单**（原来只有右键）。第一项加粗是「显示功率面板」，后面是「显示控制页（四路开关）」「收起面板（贴边的缩回浮球）」
- 左键、右键、连点都只会开一个菜单；250 ms 内的重复消息直接忽略，不会「闪一下就关」
- `&` 在文案里转义（否则「C1 & C2」会被当成快捷键，`&C` 被吃掉）、超长文本截断、首尾分隔线跳过、
  子菜单各自算默认项（原来共用外层变量，加粗跑到别的项上）
- 菜单的 owner 是那个 1x1 宿主窗口，从没 `ShowWindow` 过时 `SetForegroundWindow` 是空操作，这正是 0.6.2 里
  「菜单挂着不收起」的成因之一；现在挪到屏外并显示（`WS_EX_TOOLWINDOW`，不出任务栏按钮）

### 6. 新功能：功率面板可以贴边收成浮球（PR #12）

把面板拖到屏幕任意一边松手，就收成一颗小球（70x70 逻辑像素），点一下展开；四边都行，多显示器按各自的 work area 算。
这一轮按审查修了四处高危：DPI 变化后贴边面板脱离贴边、浮球拖不动也永不换边、托盘「收起」把贴边展开面板直接隐藏成
「无球无面板」、固定面板被收成浮球（固定就是固定）。

### 7. macOS 0.2.2：七项（高 + 六个中）

- **（高）配过设备之后再开，可能接管隔壁另一台 FE95**：原来「保存过 peripheralId 但它不在已连接列表」且系统里恰好只有
  一台 FE95 时，就把它接管过来，还把它的 UUID 写进配置。现在保存过就只认它，不在就扫描按 MAC 核对，**只有认证成功才存盘**
- 重新配对换了设备，定时规则跟着迁到新 MAC（原来还绑旧 MAC，到点不生效）
- 向导完成后先等旧会话停干净（5 秒上限）再起新的，不再两套 CBCentralManager 抢同一台
- CoreBluetooth 调用全部回到创建 central 的串行队列
- 检查更新跳过 prerelease，下载地址只认 https + GitHub 域名
- 再点一次 app 时，设置/定时/关于窗口开着就只把那个窗口提到前面，不再叠一个面板上去
- `config.json` 权限 0600

### 8. Linux 0.1.0 第一次跟着发

托盘闪电 + 桌面功率条 + 四页签面板（读数 / 控制 / 模式 / 曲线）+ 扫码配对 + 定时关闭 + 单口采集导出 CSV。
协议、轮询、配置、定时与 Windows 共用，蓝牙走 BlueZ。更新检查只挑 `-linux-x64.tar.gz`。

### 验证

- `CuktechTray.exe --standalone --selftest`（真机充电器在场）：`[ok] 认证完成 4387ms 固件=2.1.2_0073`、`[cfg] port_switch=0x0f`、`[cfg] scene_mode=3`、`[selftest] ok`
- `--standalone --timer-selftest`：`ok 时间算子/挂起/补执行/作废/重试/单口 全过`（新增 4 组断言：失败一次后重试成功且成功才删规则、三次全失败规则留下、当天不重复写、单口只调读-改-写不写整块掩码）
- `--standalone --multi-selftest`：`ok 迁移/唯一键/名字/Primary/AddOrUpdate/任务栏串/贴边 全过`
- `tools\check-ui.ps1 -StrictHash`：`UI CHECKS OK (27 hit rects, 121 placement rows, 23 shots, pixel hashes compared)`
- macOS：CI 跑 `swift test`（含新增 4 + 5 个单测）、universal 构建、`selftest`、截图与打包全绿

## 怎么升级

- **Windows**：托盘右键 →「检查更新」，或直接覆盖 `CuktechTray.exe`。配置不动（面板位置、任务栏数字位置、定时规则、浮球偏好都保留）
- **macOS**：同一份 Release 里的 `CuktechTray-0.2.2-mac.zip`；解压替换旧 .app，配对信息与 `config.json` 保留
- **Linux**：`CuktechTray-0.1.0-linux-x64.tar.gz` 解开覆盖旧目录，`settings.json` 原地不动（第一次装的看 tar 里的 `README.md`）

## 文件

| 文件 | 大小 | 说明 |
| --- | --- | --- |
| `CuktechTray-0.6.3-win.exe` | **11.2 MB**（11,728,896 字节） | Windows：绿色版 + 安装器二合一 |
| `CuktechTray-0.2.2-mac.zip` | **1.88 MB**（1,968,611 字节） | macOS：0.2.2 的 .app（universal，Apple Silicon 与 Intel 都跑） |
| `CuktechTray-0.1.0-linux-x64.tar.gz` | **39.3 MB**（41,256,012 字节） | Linux：0.1.0 自包含 x64 包（不用装 .NET） |

## 校验

```
文件   CuktechTray-0.6.3-win.exe  （本地 build 出来叫 CuktechTray.exe，同一个文件）
大小   11,728,896 字节
版本   0.6.3.0
SHA256 0D1DA3A635840075188F1BDBDA0B3FB18CA6F2C335ABFD2B5960555879DEA66E
```

```
File   CuktechTray-0.2.2-mac.zip
Size   1,968,611 bytes
SHA256 CAF0E2AEFC62AB766E1AF27D94C9EC9619A5023C9ED266BB89F0DC218C70ACD9

File   CuktechTray-0.1.0-linux-x64.tar.gz
Size   41,256,012 bytes
SHA256 264EEAB0DA97D3AF314DBEBAC36535F423B483DBEC8F50257DAE3004272F8A19
```

三份产物的哈希都是从 Release 页面下载回来实测的。

## 系统要求

- Windows 10 2004（内部版本 19041）及以上，x64；不需要装运行时（NativeAOT 单文件）
- macOS 13 或更新，Apple Silicon 与 Intel 都行（universal）
- Linux x64，glibc 2.31+（Ubuntu 20.04 / Debian 11 及更新），需要 BlueZ 与一个托盘实现
- 硬件还是「酷态科 10 号 Ultra」充电器 + 蓝牙（BLE），最多四台

## 已知

- 那次「面板凭空消失」到底是谁销毁的窗口**还没查出来**（旧日志里既没有重建行、也没有 dispose 行）。这一版补的是
  「坏了能自己回来 + 下次能查」；如果日志里出现 `[panel] 自愈` 或 `[panel] dispose`，把那一行发我
- 「菜单点别处自动收起」这条只能在实机上确认：本机的调试进程是低权限（Low IL），抢不到前台，没法自动验证
- 贴边浮球在「固定面板」上不生效（固定就是固定），菜单里的「收起面板」对固定面板也只收起不缩球
- Windows 的 exe **没有代码签名**，首次运行会弹蓝色的「Windows 已保护你的电脑」，点「更多信息 → 仍要运行」即可
- macOS 的 .app 是 ad-hoc 签名，第一次打开要在「隐私与安全性」里点「仍要打开」

## 致谢

- [@kairui1108](https://github.com/kairui1108)：最早把酷态科 10 号 Ultra 的 BLE 协议写下来的两个项目
- [@editwe](https://github.com/editwe)：PR #12（贴边浮球）与 PR #4/#5 的 mac 侧改动
- [@linglu114](https://github.com/linglu114)、[@a1287448852](https://github.com/a1287448852) 与所有提 issue、提 PR 的人
