# 0.6.3 — reviewed, with the edge ball included

> Release-body draft (English). Chinese original: [release-0.6.3.md](release-0.6.3.md).

In one sentence: **Windows and macOS were fixed against the two review reports on GitHub (Windows #11, macOS #10), the edge-docking
panel ball from PR #12 ships after review fixes, and Linux 0.1.0 is released alongside them.** Versions stay separate per platform:
Windows 0.6.3, macOS 0.2.2, Linux 0.1.0.

## What changed

### 1. A scheduled shut-off could re-open ports you had closed (high)

The timer used to compute `mask & ~bit` from the cached port mask (default `0x0F`) and write the whole mask back, so a stale cache
turned "close C1 at 23:00" into **C1 off and C2/C3/A back on**. Single-port rules now use the device's read-modify-write
(`SetPortEnabledAsync`), "all ports off" writes `0x00`, and the timer no longer reads the cache.

### 2. A failed write counted as done (high)

`TimerService.Fire` recorded `LastFireUnix`, deleted one-shot rules and saved *before* writing, so a single BLE hiccup lost the rule
for good. It now retries up to 3 times (3 s apart) and **only book-keeps after a successful write**; one-shot rules stay in place on
failure (30 s backoff), repeating rules are marked as fired for today, and only a rule that cannot reach the device for 5 minutes is
dropped. Every step is logged.

### 3. Credentials left the logs and the exe folder (medium)

- `dev_key` is gone from the log on both Windows and macOS — only key length and the HMAC result remain
- `session.json` (user_id / ssecurity / service_token) moved to `%LOCALAPPDATA%\CuktechTray\`; the old copy is migrated automatically
- `settings.json`, `session.json` and `logs\` are now readable by the current user only; settings are saved atomically and the ACL is
  tightened right after each save
- Net effect: `logs/app.log` is safe to share when reporting a problem

### 4. Three edge cases of the 0.6.2 self-heal (medium)

- The 700 ms look-back only asked "is any panel visible"; a panel the user had just collapsed was treated as "never appeared" and
  forced open again. It now separates a dead window (rebuild, max 2 attempts) from live-but-hidden windows (no forced re-show)
- A second instance started between taking the single-instance mutex and creating the wake-up event used to exit silently; the event
  is created first now, the hand-off retries for 2 s, and when nothing answers the process starts as an independent instance and logs it
- After choosing a menu item the foreground goes back to the previous window (keyboard input used to land nowhere)

### 5. Tray menu: left click opens it too, display and interaction fixed (medium)

- **The left button now opens the menu** (right-only before). The first, bold item is "Show power panel", followed by
  "Show control page" and "Collapse panels (edge ones shrink to the ball)"
- Left, right and repeated clicks only ever open one menu; repeats within 250 ms are ignored, so it never flashes open and shut
- `&` is escaped (otherwise "C1 & C2" is read as a mnemonic and `&C` disappears), long labels are truncated, leading/trailing
  separators are skipped, and every submenu computes its own default item (they shared the outer variable, so the bold mark moved to
  the wrong row)
- The menu owner is the 1x1 host window; a window that was never `ShowWindow`'d makes `SetForegroundWindow` a no-op, one of the
  causes behind 0.6.2's "menu stays open". The host now lives off-screen in a visible state (`WS_EX_TOOLWINDOW`, no taskbar button)

### 6. New: the power panel docks into an edge ball (PR #12)

Drag the panel to any screen edge and it tucks into a 70x70 logical-pixel ball; click to expand. All four edges work and multi-monitor
setups use each monitor's work area. The review fixed four high-severity bugs: a panel leaving its edge after a DPI change, a ball
that could not be dragged and never switched edges, the tray "collapse" hiding an expanded edge panel outright (no ball, no panel),
and a pinned panel being tucked into a ball (pinned means pinned).

### 7. macOS 0.2.2: seven items (one high, six medium)

- **(High) after a device had been paired, the app could adopt a different FE95 nearby**: when a saved `peripheralId` was absent from
  the connected list and exactly one FE95 was connected, it adopted that one *and* wrote its UUID into the config. Now a saved id is
  the only candidate, otherwise the app scans and matches by MAC, and **the identity is persisted only after authentication succeeds**
- Timer rules follow the device after re-pairing (they kept the old MAC and never fired)
- The wizard awaits the old session shutting down (5 s cap) before booting the new one, so two `CBCentralManager`s no longer fight
- All CoreBluetooth calls go through the serial queue that owns the central
- Update checks skip pre-releases and only accept https URLs on GitHub domains
- Re-opening the app brings the settings/timers/about window forward instead of stacking a panel on top of it
- `config.json` is created with mode 0600

### 8. Linux 0.1.0 ships for the first time

Tray lightning icon + draggable desktop power bar + a four-tab panel (readings / control / mode / chart) + QR pairing + scheduled
shut-off + per-port CSV capture. Protocol, polling, settings and scheduling are shared with the Windows build; Bluetooth goes through
BlueZ. The updater only accepts `-linux-x64.tar.gz`.

### Verification

- `CuktechTray.exe --standalone --selftest` with a real charger: `[ok] 认证完成 4387ms 固件=2.1.2_0073`, `[cfg] port_switch=0x0f`, `[cfg] scene_mode=3`, `[selftest] ok`
- `--standalone --timer-selftest`: `ok 时间算子/挂起/补执行/作废/重试/单口 全过` (four new assertions: retry succeeds and only then deletes the rule, three failures keep the rule, no repeat the same day, single-port path never writes a whole mask)
- `--standalone --multi-selftest`: `ok 迁移/唯一键/名字/Primary/AddOrUpdate/任务栏串/贴边 全过`
- `tools\check-ui.ps1 -StrictHash`: `UI CHECKS OK (27 hit rects, 121 placement rows, 23 shots, pixel hashes compared)`
- macOS: CI ran `swift test` (including 4 + 5 new unit tests), the universal build, `selftest`, screenshots and packing — all green

## Upgrading

- **Windows**: tray menu → "Check for updates", or just replace `CuktechTray.exe`. Settings are untouched (panel position, taskbar
  number position, timer rules and dock preference all survive)
- **macOS**: `CuktechTray-0.2.2-mac.zip` from this release; unzip over the old .app, the pairing and `config.json` stay
- **Linux**: unpack `CuktechTray-0.1.0-linux-x64.tar.gz` over the old folder and keep your `settings.json` (first-time users: see the
  `README.md` inside the tarball)

## Files

| File | Size | Notes |
| --- | --- | --- |
| `CuktechTray-0.6.3-win.exe` | **11.2 MB** (11,728,896 bytes) | Windows: portable build and installer in one file |
| `CuktechTray-0.2.2-mac.zip` | **1.88 MB** (1,968,611 bytes) | macOS: the 0.2.2 .app (universal, Apple Silicon and Intel) |
| `CuktechTray-0.1.0-linux-x64.tar.gz` | **39.3 MB** (41,256,012 bytes) | Linux: self-contained 0.1.0 x64 bundle (no .NET needed) |

## Checksums

```
File   CuktechTray-0.6.3-win.exe  (the local build is called CuktechTray.exe, same file)
Size   11,728,896 bytes
Version 0.6.3.0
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

All three checksums were measured by downloading the assets back from this release page.

## Requirements

- Windows 10 2004 (build 19041) or newer, x64; no .NET runtime required (NativeAOT single file)
- macOS 13 or newer, Apple Silicon and Intel (universal)
- Linux x64 with glibc 2.31+ (Ubuntu 20.04 / Debian 11 or newer), BlueZ and a tray implementation
- Hardware is still the CUKTECH 10 GaN Charger Ultra over BLE; up to four devices

## Known

- The destroyer of that vanishing panel is **still unknown** (the old log has neither a rebuild line nor a dispose line). What this
  release adds is "it heals by itself, and next time the log tells"; if you see `[panel] 自愈` or `[panel] dispose`, please send that line
- "The menu closes when you click elsewhere" can only be confirmed on a real machine: the local debug process runs at Low IL and
  cannot take the foreground
- The edge ball does not apply to pinned panels (pinned means pinned); the menu's "Collapse panels" only hides pinned ones
- The Windows exe is **not code-signed**; the first run shows the blue SmartScreen prompt — "More info" → "Run anyway"
- The macOS .app is ad-hoc signed; on first launch use "Open Anyway" in Privacy & Security

## Thanks

- [@kairui1108](https://github.com/kairui1108) for the two earliest write-ups of the charger's BLE protocol
- [@editwe](https://github.com/editwe) for PR #12 (edge ball) and the mac-side work in PR #4/#5
- [@linglu114](https://github.com/linglu114), [@a1287448852](https://github.com/a1287448852) and everyone who filed issues or PRs
