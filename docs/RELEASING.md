# 发布流程（Maintainer）

面向本衍生版 Windows 客户端（`CuktechTrayAot`）。目标：推送到 `main` 后发布一个 GitHub Release，使已装 0.6.4+ 的用户在「设置 → 关于 → 检查更新」或启动检查里能一键更新。

## 版本与资产约定

- 程序集版本在 `src/CuktechTrayAot/CuktechTrayAot.csproj` 的 `<Version>`，三段数字（如 `0.6.4`）；**每次发版必须递增**。
- Git 标签：`v<版本>`（如 `v0.6.4`），**必须能被 `Version.TryParse` 解析**（不要用 `v0.6.4-ap01.1` 这类后缀标签作为稳定版；`releases/latest` 只看最新非预发布版）。
- Release 资产名：`CuktechTray-<版本>.exe`（必须以 `CuktechTray-` 开头、`.exe` 结尾，不能含 `Setup`）。`UpdateCheck.PickAsset` 只会选这种资产，并要求 GitHub API 返回的 `digest` 为 `sha256:<64位>`（GitHub 会自动为上传的资产计算）。
- 只发布自包含单文件构建；不要把 `settings.json`、`session.json`、日志或任何真实设备/账号信息打进仓库或资产。

## 步骤

1. 修改代码与文档：
   - `src/CuktechTrayAot/CuktechTrayAot.csproj`：`<Version>` 递增。
   - `CHANGELOG-AP01.md`：新增该版本条目。
   - README / README.en / 截图（若界面有变，运行 `--settings-render docs/screenshots` 重新生成）。
2. 构建与自测（仓库根目录）：

   ```powershell
   dotnet build src/CuktechTrayAot/CuktechTrayAot.csproj -c Release
   dotnet publish src/CuktechTrayAot/CuktechTrayAot.csproj -c Release -r win-x64 `
     --self-contained true -p:PublishSingleFile=true -p:PublishAot=false -p:DebugType=none -o dist
   dist\CuktechTray.exe --multi-selftest        # 退出码 0；不要跑 --selftest（会覆盖 settings.json）
   dist\CuktechTray.exe --settings-render docs\screenshots
   ```
3. 提交并推送 `main`（确认 `git status` 干净、无运行数据/截图草稿）。
4. 创建 Release 并上传资产：
   - 标签 `v<版本>`，目标 `main`，正文写主要改动与注意事项；
   - 资产命名为 `CuktechTray-<版本>.exe`（本地 `dist\CuktechTray.exe` 上传时通过 `?name=CuktechTray-<版本>.exe` 指定）；
   - 若新版本尚未验证，可先勾选「预发布（pre-release）」，验证后再取消（`releases/latest` 会忽略预发布版）。
5. 验证：
   - `GET /repos/summgrey/cuktech-ap01-tray/releases/latest` 的 `tag_name` 为新版、`assets[]` 含 `CuktechTray-<版本>.exe` 与 `digest`。
   - 运行 `dist\CuktechTray.exe --check-update`，确认日志出现 `current=... latest=... asset=CuktechTray-<版本>.exe size=... sha=...` 且退出码 0。
   - 用上一版 exe 实测：设置 → 关于 → 检查更新 → 确认 → 自动下载 → 校验 → 替换 → 重启后版本号为新版、`settings.json` 和登录会话保留。
6. 发布后将 GitHub 仓库的 Releases 页链接按需写入 README；不要在同一标签上反复替换资产来承载不同代码（新建补丁版本）。

## 兼容性注意

- `UpdateCheck` 读 `releases/latest`（忽略 draft / prerelease）；旧版应用里内置的仓库地址不会随仓库迁移自动变化，因此改变仓库/资产规则时必须一次性手动升级到新地址的首个版本。
- 安装版（`%LOCALAPPDATA%\Programs\CuktechTray\CuktechTray.exe`）自动更新后文件名不变；绿色版若文件名带版本号（`CuktechTray-0.6.4.exe`）会同步改成新版版本号并更新快捷方式/自启/卸载项指向。
- 自动更新要求程序所在目录可写（`%LOCALAPPDATA%` 下的安装目录或绿色目录均可）；不可写时会改为打开下载页。
