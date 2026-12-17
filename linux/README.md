# 酷态科 10 号 Ultra · Linux 托盘功率表

Linux 版跟 Windows 0.6.2 用同一套协议和同一份轮询代码（`DeviceClient`），蓝牙走 BlueZ（系统 D-Bus），界面是 Avalonia。
版本号自己算，从 **0.1.0** 起，不跟 Windows 的 0.6.x 绑在一起。macOS 也是这样分开编号的。

## 怎么跑

解压 `CuktechTray-<版本>-linux-x64.tar.gz`，进目录：

```bash
./CuktechTray
```

目标机不用装 .NET。桌面环境需要这些系统库（Ubuntu / Debian）：

```bash
sudo apt install libx11-6 libice6 libsm6 libfontconfig1 libfreetype6 fonts-noto-cjk bluez
```

`fonts-noto-cjk` 是为了中文。没有它界面里的汉字会变成方框，数字还在。

蓝牙：当前用户要能访问系统总线上的 `org.bluez`。多数桌面发行版登录后就能用。如果报「没有权限访问蓝牙」，把用户加进 `bluetooth` 组后重新登录。

## 第一次

和 Windows 一样，先点同意隐私说明，再用手机米家 App 扫码。token 写进程序旁边的 `settings.json`（和 Windows 同一份格式：`Mac`、`TokenHex`，0.6.0 起还有 `Devices`）。把 Windows 那份 `settings.json` 拷到程序旁边也能直接连，不用再扫。

连上之后只走蓝牙。扫码和「检查更新」才会上网。

## 日常

- 桌面右上角那条 **65.0W** 就是总功率，颜色跟 Windows 一样：灰 ≈0W、淡蓝 0–20W、绿 20–60W、黄 60–100W、红 ≥100W。可以拖走，位置记在 `settings.json` 的 `LinuxPillX` / `LinuxPillY`。
- 点这条数字，或者点托盘图标，打开面板。四个页签：读数 / 控制 / 模式 / 曲线。Esc 收起。点「固定」之后失焦不收。
- 右键托盘：设备设置、定时关闭、重新连接、重新配对、开机自启、检查更新、安装到本机、退出。
- 第二个进程不会再连一次蓝牙，只会请已经在跑的那个把面板打开。

安装到本机（菜单或 `./CuktechTray --install`）复制到 `~/.local/share/CuktechTray/app`，写一条用户级的应用程序菜单。不写 `/usr`，不需要 root。`--install --autostart` 同时写 `~/.config/autostart`。

## 和 Windows 不一样的地方

- 没有任务栏嵌入。Windows 把数字画进任务栏，Linux 托盘图标大多是小方块，装不下「65.0W」，所以数字放在可以拖的桌面条上，托盘图标是一枚跟着功率变色的闪电，悬停能看到各口。
- GNOME 默认没有托盘。装 AppIndicator / Tray Icons 扩展之后图标会出现。没有扩展时，桌面条照样显示功率。KDE、XFCE、带 AppIndicator 的 Ubuntu 能直接看到托盘图标。
- 多台充电器在 Windows 上是每台一块面板。Linux 是一块面板，两台以上时顶上可以切换。读数、定时、曲线按当前这台走，功率条上多台会拼成 `20.1/32.2W`。
- 「检查更新」只认发行版里的 `CuktechTray-<版本>-linux-x64.tar.gz`。现在的 GitHub Release 还没有这份资产，菜单会说明，**不会**把 Windows 的 exe 当成更新去下。以后挂上了，并且资产带 SHA256，才会下载到程序旁边，不会覆盖正在运行的文件。
- 这一版是自包含目录，不是 Windows 那种 10 MB 的 NativeAOT 单文件。解压大约几十 MB。
- 只打了 linux-x64。arm64 还没有。
- 蓝牙这条链路在没有酷态科实机的环境里没跑过认证。协议和轮询是 Windows 正在用的那份；BlueZ 的连接、通知、write-without-response 需要在真机上对一次。`--bluez-dump` 可以先确认本机适配器看不看得见。

## 命令

```bash
./CuktechTray --selftest      # 不连蓝牙：配置迁移、定时、取色、更新包挑选
./CuktechTray --demo --panel  # 假读数，看界面
./CuktechTray --bluez-dump    # 列出适配器和已经见过的设备
./CuktechTray --setup         # 重新扫码
./CuktechTray --install [--autostart]
./CuktechTray --uninstall
./CuktechTray --version
```

从源码构建（需要 .NET 8 SDK）：

```bash
linux/build.sh
```

产物在 `dist/CuktechTray-<版本>-linux-x64.tar.gz`。
