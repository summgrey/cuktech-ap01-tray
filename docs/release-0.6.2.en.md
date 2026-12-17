# 0.6.2 — it heals itself

> Draft body for the GitHub Release (English). Chinese original: [release-0.6.2.md](release-0.6.2.md).

In one line: **no new features — this release is all about states that looked like "the app is dead"**. After a few days of real-machine use three of them showed up: the panel vanished and would not come back no matter how many times you clicked, double-clicking the exe did nothing, and the right-click menu either did nothing or popped up and stayed. All three now recover on their own, and the next time one happens the log says who did it.

## What changed

### 1. The panel vanished -> it is back within 5 s

The worst one: the process is alive, the message loop is fine and the log keeps writing, but enumerating its windows leaves only the 1x1 host window `CuktechAot.shell.1` — every `CuktechAot.panel.*` is gone (the panel hwnd from the startup log is `IsWindow == false` too).

The only code that destroys a panel is `Dispose` (rebuild or exit), yet the log has no rebuild line, so `_panels` holds a zombie: a dead window behind a live object. `TogglePanel` stayed silent because a pinned panel is never hidden (`HideNow` returns early without logging) and `ActivePanel` never rebuilt because `_focus` was still set, so the whole app quietly died. Now:

- `EnsurePanelsAlive(why)` runs before anything touches the panels (tray click, show request, timer tick): entries whose `IsValid` is false are dropped and rebuilt, a dangling `_focus` is refilled — log line `[panel] 自愈(why)：车队 n=… 死=… -> 重建`
- the timer sweeps every 5 s (`watchdog`), so **the panel comes back without the user doing anything** (measured 4.1 s)
- `ShowPanelOne` is now a guard shell: a dead window only logs `[panel] 窗口已经没了，跳过这块` instead of positioning a dead handle
- `PanelWindow.Dispose` logs `[panel] dispose hwnd=… 线程=… 栈=…` (no stack frames under AOT, but the thread id tells the UI thread from a background one) — so the next "it vanished" leaves a trace

### 2. Double-clicking the exe did nothing -> both sides now talk

The second instance's hand-off branch used to be completely silent (`catch {}` → `return 0`), failure included. Now:

- success logs `[start] 已有实例在跑：已请求它把面板弹出来`, failure logs `[start] 已有实例在跑，但通知它失败: …` (a low-integrity process opening a high-integrity instance's event gets exactly that `UnauthorizedAccessException`)
- the receiving side verifies too: `ShowPanel(verify: true)` looks again after 700 ms, rebuilds and retries once, and only then gives up with a log line

### 3. The right-click menu did nothing / popped up and never closed

The menu owner is the 1x1 `CuktechAot.shell.1` host window, which had never been shown — and **`SetForegroundWindow` on a never-shown window is a no-op**, so the menu got no foreground and went "sticky" (on the real machine it hung for a minute and a half). Now:

- the host window moves to `-32000,-32000` and calls `ShowWindow(SW_SHOWNOACTIVATE)` (`WS_EX_TOOLWINDOW`, so no taskbar button), and the previous foreground window is restored after the menu closes
- `NativeMenu` gained a "one menu at a time" gate (`IsOpen` is real now) and ignores duplicate right-clicks within 250 ms of closing, so `WM_RBUTTONUP` and `WM_CONTEXTMENU` can no longer each open a menu

### 4. Two diagnostic switches (only when started with them; normal use is unaffected)

- `--panel-zombie`: destroys the panel window after 6 s and then simulates "the user double-clicked the exe again", to exercise the healing chain
- `--instance-tag=xx`: uses another pair of single-instance mutex / wake event, so the hand-off chain can be rehearsed while the real instance keeps running

### 5. The mac build gets the same class of fix: macOS 0.2.1

macOS never starts a second process for the same app. When the user clicks it again from Finder / Launchpad / the Dock, the system only sends a reopen event to the running instance — and 0.2.0 and earlier had no `applicationShouldHandleReopen`, so the event was dropped. Whenever the panel was closed or buried under other windows, "click it again" looked like a dead app. It now forwards to `TrayController.handleReopen()`, which shows the panel relative to the status item and activates the app; if the pairing wizard is open it just brings that window forward instead of stacking a panel on top.

### Verification

- `dist\CuktechTray.exe --selftest` against the real charger: `[ok] 认证完成 3718ms 固件=2.1.2_0073`, `[cfg] port_switch=0x0f`, `[selftest] ok`
- zombie healing (`--panel-zombie`): 4.1 s after the destroy, `[panel] 自愈(watchdog)：车队 n=1 死=1 -> 重建` → `restore … visible=True`
- after the destroy, simulating a double-click: `[panel] 自愈(show)` → rebuild → `[panel] show n=1 anchor=False verify` → the 700 ms look-back passes, no retry
- cross-instance hand-off (`--instance-tag`): the second process logs `[start] 已有实例在跑：已请求它把面板弹出来` → the old instance logs `[panel] show … verify` → `restore visible=True`
- menu: sending both `WM_RBUTTONUP` and `WM_CONTEXTMENU` opens exactly one menu, and ESC closes it
- `tools\check-ui.ps1 -StrictHash`: click regions, taskbar placements and every render compare pixel-for-pixel, all green

## How to upgrade

- **Windows**: tray right-click → "Check for updates", or just overwrite `CuktechTray.exe`. Settings are untouched (panel position, taskbar number position and timer rules are kept)
- **macOS**: `CuktechTray-0.2.1-mac.zip` in the same Release is **0.2.1**; unzip and replace the old .app, your pairing info and `config.json` are kept

## Files

| File | Size | Notes |
| --- | --- | --- |
| `CuktechTray-0.6.2-win.exe` | **11.0 MB** (11,576,320 bytes) | Windows: portable + installer in one file |
| `CuktechTray-0.2.1-mac.zip` | **1.9 MB** (1,944,963 bytes) | macOS: the 0.2.1 .app (universal, Apple Silicon and Intel) |

## Checksums

```
file   CuktechTray-0.6.2-win.exe  (built locally as CuktechTray.exe, same file)
size   11,576,320 bytes
ver    0.6.2.0
SHA256 A880F8AEF2CBA900C9EEEEFAEB7E8231DE6960035D9877E78781EAA1C95D2ABD

file   CuktechTray-0.2.1-mac.zip    (unzips to CuktechTray.app, CFBundleShortVersionString = 0.2.1)
size   1,944,963 bytes
SHA256 CB58D76E1186CE55D0EB8A557DA1AB95BA7635F18BF391F570DD8103614336F6
```

## Requirements

- Windows 10 2004 (build 19041) or newer, x64; no runtime install needed (NativeAOT single file)
- macOS 13 or newer, Apple Silicon and Intel (universal)
- The hardware is still a CUKTECH 10 GaN Charger Ultra over BLE, up to four of them

## Known

- **Who destroyed that window is still unknown** (the old log has neither a rebuild line nor a dispose line). This release adds "it heals itself" and "next time there's a trace" — it is not a caught culprit. If the new log shows `[panel] 自愈` or `[panel] dispose`, please send me that line
- "the menu closes when you click elsewhere" can only be confirmed on a real desktop: debug processes here run at low integrity and cannot take the foreground, so that part is not automated
- the Windows exe is **not code-signed**, so the first run shows the blue SmartScreen prompt — click "More info → Run anyway"
- the macOS .app is ad-hoc signed; the first launch needs "Open Anyway" under Privacy & Security

## Thanks

- [@kairui1108](https://github.com/kairui1108): the two projects that first documented the CUKTECH 10 Ultra BLE protocol
- [@editwe](https://github.com/editwe), [@linglu114](https://github.com/linglu114), [@a1287448852](https://github.com/a1287448852) and everyone who filed issues or sent PRs
