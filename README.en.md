# CUKTECH 15 Power Base · Windows Taskbar Power Meter (Cuktech AP01 Tray)

<p align="center">
  <img src="docs/screenshots/settings_taskbar.png" alt="Settings · Taskbar (2×2 per-port)" width="720">
</p>

A small Windows tray utility for the **CUKTECH 15 Power Base / Charger Station** (TA1408 base + AP01 smart display, MIoT model `njcuk.enstor.ap01`).
It shows real-time power of the four USB ports (C1 / C2 / C3 / A) directly in the Windows taskbar as a 2×2 grid, or as a single total-power readout, styled to sit next to TrafficMonitor's network-speed widget. A dark, tech-flavoured settings window (draggable, live preview, three tabs) exposes all appearance and behaviour options.

> Based on [Blank2007/cuktech-ultra-tray](https://github.com/Blank2007/cuktech-ultra-tray) (MIT, 0.6.3). The upstream CUKTECH 10 Ultra BLE path is kept; this fork adds **AP01 (15 Power Base) support over the Mi Home cloud RPC**, the taskbar 2×2 / total-power widget, and the settings window. Upstream READMEs are archived in [docs/upstream/](docs/upstream/).

## Highlights

- **Taskbar 2×2 grid**: top row `C1`, `C2`; bottom row `C3`, `A`; format `C1: 0.0 W`. Sits to the left of TrafficMonitor when found, otherwise falls back next to the tray / right end of the taskbar.
- **Right-click toggle**: right-click the taskbar power block to switch silently between per-port 2×2 and single-line total power (also available in Settings → Taskbar → Display mode). Saved across restarts.
- **Total-power style**: auto 16 dip / 12 / 16 / 20 dip, mono ink or watt-tier colour ramp, bold, unit, decimals. Width is measured from a template so it never jitters.
- **Aligned with the net-speed widget**: Microsoft YaHei 9 pt (12 dip) regular, single ink colour (black on light / white on dark), `C1: 0.0 W`, 1 fixed decimal, 16 dip rows, 8 dip vertical margin. Column gap (4/8/12/16) and row gap (0/2/4/6) are configurable; when space is tight the row gap converges automatically and the selected chip gets an amber outline.
- **Settings window**: 640×600 custom-drawn dark UI with dot grid and cyan accent; tabs `Taskbar / General / About`; draggable header; live preview strip with fixed sample values; instant apply; "Restore defaults" with an 8-second undo.
- **Main panel**: read / control / mode / chart tabs; per-port switches, scene modes, timers, pin / always-on-top / edge ball. Drag the edge ball more than 48 dip into the screen to detach it into a normal panel; the tray menu offers **Close ball** when only the ball is left.
- **Fixed popup position**: non-pinned panels always open at the bottom-right of the current monitor's work area (right 16, bottom 12 dip), fully clamped inside the work area — no more cursor-following or taskbar clipping.
- **Strict scope & privacy**: only the AP01 device (`model = njcuk.enstor.ap01`) is read or called. Other devices in the account are only counted locally and never queried. No self-hosted servers, no telemetry.
- **Single self-contained exe** (~94 MB, no .NET runtime needed). Optional "Install on this PC" copies it to `%LOCALAPPDATA%\Programs\CuktechTray\`, creates a Start Menu shortcut and registers an uninstall entry (no admin required).

More screenshots are in [docs/screenshots/](docs/screenshots/) (offline renders with sample values). Technical notes: [docs/AP01.md](docs/AP01.md). Fork changes: [CHANGELOG-AP01.md](CHANGELOG-AP01.md).

## Install & first run

1. Download `CuktechTray.exe` from Releases (or build from source below) and run it.
2. Scan the QR code with Mi Home / Xiaomi account login. Only `model = njcuk.enstor.ap01` devices are listed.
3. The login session is stored in `%LOCALAPPDATA%\CuktechTray\session.json` with restricted ACL; never share this file.
4. Tray icon + taskbar power block appear. Right-click tray → **设置… (Settings…)** to adjust.
5. Optional: Settings → About → **Install on this PC** copies the exe and `settings.json` to `%LOCALAPPDATA%\Programs\CuktechTray\` and creates shortcuts/registry entries.

### Updating

- **From 0.6.4, in-app updates work**: Settings → About → **Check for updates** (or keep "Check for updates on start" enabled). The app downloads `CuktechTray-<version>.exe` from this repository's Releases, verifies the SHA256 digest supplied by GitHub, replaces the running exe and restarts; `settings.json` and the login session are kept.
- **Older builds must be upgraded manually once**: `v0.6.3-ap01.1` and earlier still point the update check to the upstream repository (which has no AP01 support). Exit the tray app, replace the exe with 0.6.4 (or run 0.6.4 → Settings → About → "Install on this PC"), then start it again — subsequent updates can be done in-app.
- Manual update: exit the tray app, overwrite `CuktechTray.exe` with the new build, keep `settings.json`, restart. The login session lives in `%LOCALAPPDATA%\CuktechTray\`, so a new QR scan is usually unnecessary.
- Maintainer release steps: [docs/RELEASING.md](docs/RELEASING.md).

## Build & test

Requirements: Windows 10 19041+ / Windows 11 x64, .NET 8 SDK.

```powershell
dotnet build src/CuktechTrayAot/CuktechTrayAot.csproj -c Release
dotnet publish src/CuktechTrayAot/CuktechTrayAot.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true -p:PublishAot=false -p:DebugType=none -o dist
```

Useful CLI flags: `--multi-selftest` (offline assertions, does not touch settings), `--settings-render <dir>` (render the six settings-page PNGs), `--ap01-live` (read-only cloud probe; needs an existing session), `--tray-only`. Avoid `--selftest` (it overwrites `settings.json`).

## Known limitations

- The four AC sockets expose no MIoT properties: they cannot be read or controlled. `0.0 W` may simply mean an idle port.
- Cloud polling every 5 s via Mi Home RPC; latency ~1–5 s; requires network and a valid Xiaomi session.
- Control writes (port switches, scene modes via `set_properties`) are wired but were not individually verified on a 15 Power Base before release; use at your own risk.
- On a dark taskbar TrafficMonitor itself may still render black text (its own config); this app uses white ink there.
- No UI Automation screen-reader provider yet (keyboard navigation, focus rings and contrast are supported in the settings window).
- Third-party unofficial project; not affiliated with or endorsed by CUKTECH or Xiaomi. See [LICENSE](LICENSE) and [NOTICE](NOTICE).

## Credits & references

- **[Blank2007/cuktech-ultra-tray](https://github.com/Blank2007/cuktech-ultra-tray)** (MIT, 0.6.3) — upstream project and base for this fork.
- **[zhongyang219/TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor)** (GPLv3) — visual and settings interaction reference only; no source code copied.
- AP01 protocol references: [interli3/cuktech-ap01-workbench](https://github.com/interli3/cuktech-ap01-workbench), [wqytommy666/cuktech-screen-controller](https://github.com/wqytommy666/cuktech-screen-controller), [MIoT Spec · njcuk.enstor.ap01](https://home.miot-spec.com/spec/njcuk.enstor.ap01), plus items listed in [NOTICE](NOTICE).
- Source, tests and docs were produced with the assistance of AI coding agents; the maintainer owns requirements, verification and releases. Screenshots use sample data only; the repository contains no real account, device identifier or credential.

## License

[MIT](LICENSE) © 2026 Blank2007, CuktechTray contributors.
