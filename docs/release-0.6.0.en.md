# 0.6.0 — one charger becomes several, one panel each

> Draft body for the GitHub Release (English). Chinese version: [release-0.6.0.md](release-0.6.0.md).

In one sentence: **several chargers can be connected at once**. Each one gets its own little panel titled with the
name you gave it, the taskbar number splits devices with `/`, and the tray menu grows a "Devices (N)" submenu for
renaming, disabling and forgetting them. Built for issue #8 and shipped **as a beta first**: I only own one charger, so
"two devices reading at the same time" needs someone who actually has two.

## What changed

### 1. Config went from "one device" to a device list

* `settings.json` now carries `Devices` (`ConfigVersion` 2 → 3); each entry keeps its MAC, token, name, enabled flag,
  panel position, pinned / always-on-top state and chart span
* Old configs migrate: the single device becomes the first entry, and the top-level `Mac` / `TokenHex` keep mirroring
  it, so going back to 0.5.x still connects the first device
* The pairing wizard upserts: pairing the same MAC again just refreshes that token

### 2. One panel per charger

* Each panel shows its own name (the product name when there is only one), and readings / controls / modes / charts stay
  separate — chart history is stored per device
* The tray icon shows or hides all panels together; pinned panels come back where they were left
* New panels fan out to the left one panel-width + 12 px at a time instead of stacking into one
* Devices start one after another (next one after the previous is ready, or 6 s) with a phase offset, and one device
  failing leaves the others alone

### 3. Taskbar number: `/` between devices

`20.1/32.2W` — one `W` at the end; an offline device shows `--` (`20.1/--W`); past three devices it appends `…`;
the widget widens with the text. No total there — the total lives in the tray tooltip ("total X W", then one line per
device).

### 4. A "Devices" submenu in the tray menu

One line per device with its name and current wattage; picking one brings that panel to the front. From there you can:

* **Rename…** (new window; the input box is self-drawn and has no IME, so copy a Chinese name and paste with Ctrl+V;
  leave it empty for the automatic name)
* **Disable / enable** (disabled devices are not connected and their panels are hidden)
* **Forget…** (delete it with its config; asks once)

### 5. Two real-machine bugs found and fixed

* **Pinned panels did not come back on an auto-start launch**: auto-start passes `--tray-only`, and startup only looked
  at the "show the panel on start" switch, so pinned panels never appeared. Now any pinned panel takes the restore path
* **A hidden panel saved its position as (0,0)**: the position loop reads the window rect every 100 ms, and a hidden
  window reports (0,0), wiping the spot the user had dragged the panel to. Hidden panels are now skipped

### Verification

* `--multi-selftest`: migration, unique keys, automatic names, primary mirroring, upsert and seven taskbar string cases
* `tools\check-ui.ps1 -StrictHash`: 27 hit rects, 121 placement rows and **17 rendered shots** (the rename window is new),
  all pixel-compared and green
* Real machine: one real charger ("书房") plus a made-up MAC ("客厅") running together — each panel shows its own data, the
  failing device only reports the error on its own panel, and the working one is unaffected

## How to upgrade

* **Windows**: tray menu → "check for updates", or just overwrite the old `CuktechTray.exe` with the new one (no need to
  rename it; it renames itself on launch). The config migrates to v3 automatically — the first device is your old one,
  with its position and chart span kept
* **macOS**: Windows-only release this time; macOS stays at **0.1.9**

## Files

| File | Size | Notes |
| --- | --- | --- |
| `CuktechTray-0.6.0-win.exe` | **10.8 MB** (11,373,056 bytes) | Windows: portable build + installer in one |
| `CuktechTray-0.1.9-mac.zip` | **1.7 MB** (1,716,742 bytes) | macOS: the 0.1.9 app (CI re-zips on every tag, so the hash differs from 0.5.9 / 0.5.10) |

## Checksums

```
file   CuktechTray-0.6.0-win.exe  (the local build is called CuktechTray.exe, same file)
size   11,373,056 bytes
ver    0.6.0.0
SHA256 705C84E41B7E62677DE2AFE2A7C519F71004A2294BFACF326B378AF795848B54

file   CuktechTray-0.1.9-mac.zip    (unzips to CuktechTray.app)
size   1,716,742 bytes
SHA256 E74D6B6D9956482B3F11EFC0963BBCD67F9FD90D343C3FE50ADB3AF98AA16D8F
```

## Requirements

* Windows 10 2004 (build 19041) or newer, x64; no runtime needed (NativeAOT single file)
* macOS 13 or newer, Apple Silicon and Intel (universal)
* The "CUKTECH 10 GaN Charger Ultra" itself plus Bluetooth LE — up to four units

## Known

* **Simultaneous real-device readings are still unverified**: I own one charger. That is why this ships as a beta; please
  report back if you have two
* The Windows exe is **not code-signed**; the first run shows the blue "Windows protected your PC" box — click
  "More info → Run anyway"
* The macOS .app is ad-hoc signed; the first launch needs "Open Anyway" in Privacy & Security
* The rename box is self-drawn and has no IME: copy a Chinese name and paste it; the caret stays at the end

## Credits

* [@linglu114](https://github.com/linglu114): issue #8, the multi-device request this release implements
* [@kairui1108](https://github.com/kairui1108): the two projects that first documented the charger's BLE protocol
* [@editwe](https://github.com/editwe), [@a1287448852](https://github.com/a1287448852) and everyone who filed issues and PRs
