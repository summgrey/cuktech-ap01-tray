# 0.5.10 —— 卸载和更新那三处「看着能用」的地方

> 这份是发 GitHub Release 用的正文草稿（中文），复制粘贴即可。英文见 [release-0.5.10.en.md](release-0.5.10.en.md)。

一句话：**装在默认目录下的副本以前根本卸不掉**（卸载前的安全检查把一整个 `%LOCALAPPDATA%` 当禁区，自己被自己拦住），
**删目录失败还会照样回「成功」**，**自动更新在没写 SHA256 的发布上也照下照装**。三条都修了。
macOS 侧这次没有代码改动，仍是 0.1.9。

## 这次改了什么

### 1. 默认安装目录不再把自己拦在门外

安装到本机时默认落在 `%LOCALAPPDATA%\Programs\CuktechTray`。卸载前有一道安全检查（`Installer.LooksLikeOurs`），
它会遍历一批「不能碰」的系统目录，其中就包括 `LocalAppData` —— 于是默认安装的副本一点卸载，就被自己的安全检查拒绝。

更隐蔽的是：`UserProfile`（`C:\Users\xxx`）本来也在那份名单里，而它**覆盖了** `%LOCALAPPDATA%`，
所以光把 `LocalAppData` 从名单里删掉根本不够 —— 必须让这一支排在前头、直接判。

* `%LOCALAPPDATA%` 下的路径单独走新加的 `AllowedLocation`：必须是**默认安装目录**，或者**卸载信息里记录的那个位置**；
  而且至少在 `%LOCALAPPDATA%` 下两层深（`…\Programs\CuktechTray` 合格，`…\Temp\cuktech` 不合格）
* `ProgramFiles(x86)` 顺带补进禁区（原来只列了 `ProgramFiles`）
* 目录里必须还有 `CuktechTray.exe` 这一层判断没变，所以随便指一个别的程序目录还是会被拒
* 新增 `--install-selftest`：**拿假路径**跑 11 条判定（不碰文件系统，什么权限下都能验），
  输出形如 `[install-selftest] ok 默认安装目录（…）→ 应当能删` … 末尾 `[install-selftest] ok 11 条`

### 2. 删不干净就说删不干净

「卸载」里有一条分支是给装在自定义位置的副本用的。原来那里删目录失败只写一句 error，函数照样 `return true` ——
命令行退出码 0，调用方（安装器、脚本、快捷方式）都会以为删干净了。

现在删不掉就 `return false` 并带上具体原因。端到端验过：用一个独占句柄占住目录里一个文件再卸载，日志是
`[uninstall] 目录没删干净 <安装目录>` → `[uninstall] failed: 目录没删干净：…`，退出码 1。

### 3. 没有 SHA256 就不动那个文件

自动更新的链路上原来有个缺口：`PickAsset` 在发布页没写 `digest` 时返回空哈希，下载器看见空值就**跳过比对**，
只比字节数 —— 那不是校验，只是确认文件大小对得上。

* 资产没有合法的 SHA256（64 位十六进制）就不参与自动更新（`UpdateCheck.IsSha256`）
* `Updater.DownloadAsync` 入口直接拒绝，连网都不连；到比较那一步一律强比对，大小写不敏感
* 托盘那边遇到这种情况只给「打开下载页」，不再走自动替换
* `--check-update` 的日志现在会打印 `asset=CuktechTray-0.5.10-win.exe size=11204608 sha=a7ca9ca751bc…`，缺了写 `(missing)`

### 验证

* `--install-selftest` 11 条全 ok（AOT 版实测）
* `--update-selftest` 输出 `[update-selftest] ok 替换=True 未误伤=True 固定名不动=True 带版本号改名=True 自身版本=0.5.10`
* 下载器三条都试过：不给哈希 → 立刻拒绝（不联网）；给 64 个 0 → `SHA256 不符（下到 a7ca9ca751bc…，发布里是 000…）`；
  给正确的哈希（故意写大写）→ `下载完成 11204608 字节`

## 怎么升级

* **Windows**：托盘右键 →「检查更新」，或者直接把新的 `CuktechTray.exe` 覆盖旧的（名字不用自己改，
  启动时它会把自己改成 `CuktechTray-0.5.10-win.exe`）。`settings.json` 原样接着用
* **macOS**：这次没有 mac 代码改动，0.1.9 可以不动
* 要是手上那份装在本机、又正好**卸不掉**（0.5.9 及更早）：先用新版覆盖安装目录里的 `CuktechTray.exe`，
  再用托盘菜单「从这台电脑卸载…」，或者设置 → 应用里卸载

## 文件

| 文件 | 大小 | 说明 |
| --- | --- | --- |
| `CuktechTray-0.5.10-win.exe` | **10.7 MB**（11,204,608 字节） | Windows：绿色版 + 安装器二合一 |
| `CuktechTray-0.1.9-mac.zip` | **1.7 MB**（1,716,737 字节） | macOS：与 0.5.9 那一版是同一个 zip |

## 校验

```
文件   CuktechTray-0.5.10-win.exe  （本地 build 出来叫 CuktechTray.exe，同一个文件）
大小   11,204,608 字节
版本   0.5.10.0
SHA256 A7CA9CA751BCB8594D5E08953C0D2B7D1CC4B83FDCE42178C4C15F6E7046434D

文件   CuktechTray-0.1.9-mac.zip    （解出来是 CuktechTray.app）
大小   1,716,737 字节
SHA256 A09C85EACFA2BE47C3E115911D4947A89B52AC73D266D15366A09DA5D5541CA3
```

## 系统要求

* Windows 10 2004（内部版本 19041）及以上，x64；不需要装运行时（NativeAOT 单文件）
* macOS 13 或更新，Apple Silicon 与 Intel 都行（universal）
* 硬件还是「酷态科 10 号 Ultra」充电器 + 蓝牙（BLE）

## 已知

* Windows 的 exe **没有代码签名**，首次运行会弹蓝色的「Windows 已保护你的电脑」，点「更多信息 → 仍要运行」即可
* macOS 的 .app 是 ad-hoc 签名，第一次打开要在「隐私与安全性」里点「仍要打开」
* 更新时下载下来的临时文件仍放在 `%TEMP%`（被替换的 exe 正被映射着，同一目录下动不了它）

## 致谢

* 这三条是代码审查里提出来的，谢谢认真读代码的人
* [@kairui1108](https://github.com/kairui1108)：最早把酷态科 10 号 Ultra 的 BLE 协议写下来的两个项目
* [@editwe](https://github.com/editwe)、[@a1287448852](https://github.com/a1287448852) 与所有提 issue、提 PR 的人
