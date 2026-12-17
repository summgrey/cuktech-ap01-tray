# 发布流程（Maintainer）

面向本衍生版 Windows 客户端（`CuktechTrayAot`）。目标：在准备发版的时机推送到 `main` 并发布一个 GitHub Release，使已装 0.6.4+ 的用户在「设置 → 关于 → 检查更新」或启动检查里能一键更新。

## 发版节奏（按批次，不是每次改动都发）

- **日常更新不发布**：平时改代码、修样式、做测试只留在本地（编译到 `build/bin` / `dist` 仅用于自测与验收）。**不递增 `<Version>`、不提交 CHANGELOG、不创建 GitHub Release、不上传 exe**；客户端也就不会频繁弹更新。
- **攒批后再发**：累计若干项改动（或明确需要给用户更新）时，再一次性做「升版本号 → 写 CHANGELOG/文档/截图 → 自测 → 发布 Release + 资产」。两次 Release 之间客户端停留在上一个已发布版本属于正常。
- 中间状态也可以随时 commit 到 `main`（源码公开即可），但**主分支提交不等于发布**；只有 `vX.Y.Z` 稳定 Release 才会被应用内更新看到。
- 发版批次里如果累积了较多的内部重构，Release 说明只列用户可感知的变化；未真机验证的项照旧在文档/说明里如实标注。
- 发版通常由维护者决定时机；如需紧急修复可单独发一个补丁版本（第三位 +1）。

## 版本与资产约定

- 程序集版本在 `src/CuktechTrayAot/CuktechTrayAot.csproj` 的 `<Version>`，三段数字（如 `0.6.5`）；**只在发版批次里递增**（日常改动保持上次发布版本号）。
- Git 标签：`v<版本>`（如 `v0.6.4`），**必须能被 `Version.TryParse` 解析**（不要用 `v0.6.4-ap01.1` 这类后缀标签作为稳定版；`releases/latest` 只看最新非预发布版）。
- Release 资产名：`CuktechTray-<版本>.exe`（必须以 `CuktechTray-` 开头、`.exe` 结尾，不能含 `Setup`）。`UpdateCheck.PickAsset` 只会选这种资产，并要求 GitHub API 返回的 `digest` 为 `sha256:<64位>`（GitHub 会自动为上传的资产计算）。
- 只发布自包含单文件构建；不要把 `settings.json`、`session.json`、日志或任何真实设备/账号信息打进仓库或资产。

## 发版步骤（一个批次收尾时做一次）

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
