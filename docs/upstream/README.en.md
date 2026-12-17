<p align="center">
  <a href="assets/intro-en.png"><img src="assets/intro-en.png" alt="CUKTECH 10 Ultra — read total power right in the tray" width="100%"></a>
</p>

<p align="center">
  <a href="README.md">简体中文</a> · <b>English</b>
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-blue.svg" alt="License: MIT"></a>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0078D6.svg" alt="Platform: Windows 10 / 11">
  <img src="https://img.shields.io/badge/Platform-Linux%20x64-FCC624.svg" alt="Platform: Linux x64">
  <img src="https://img.shields.io/badge/.NET-8-512BD4.svg" alt=".NET 8">
  <a href="https://github.com/Blank2007/cuktech-ultra-tray/releases/latest"><img src="https://img.shields.io/github/v/release/Blank2007/cuktech-ultra-tray" alt="Latest release"></a>
</p>

# CUKTECH 10 Ultra Tray Power Gauge — Total Power, Right on the Taskbar

A tiny app with no main window: **total power sits in digits on the taskbar**, next to the Start button, updated once per second.
Click the tray icon (or the digits) and the panel opens with voltage / current / power for all four ports, plus a direct way to cut the power.

* Talks to the charger over **direct Bluetooth BLE** (our own implementation of Xiaomi MIoT encrypted authentication) — no gateway, no Mi Home app running in the background, and no network traffic once connected
* The whole program is **one exe, 10.7 MB**, and the target machine needs no .NET — that same file is the portable build, the installer and the updater
* Updating does not mean downloading another installer: one click on "Check for updates" and it replaces itself,
  version number in the file name included (`CuktechTray-0.5.8-win.exe` becomes `CuktechTray-0.5.9-win.exe`);
  and if you would rather overwrite the old file by hand, you do not have to rename it — since 0.5.9 the program
  corrects its own name to match the build on startup
* Tens of MB resident, sits quietly in the tray — no popups, no desktop clutter

> 🍎 **The macOS build lives in [`mac/`](mac/README.md)**: same protocol, same colour rules, except the number goes into the
> menu bar (a system `NSStatusItem`, not a hand-drawn overlay), in pure Swift — the .app is about 1 MB. Feature parity:
> menu-bar total power, the four-port panel with per-port switches, the four charging modes, **single-port capture**
> (one sample a second, so you know how many Wh went into that port — results can be **exported to CSV**), **device
> settings** (screen timeout, fast-charge protocol switches, timed cut-off, screen language), a panel you can pin,
> the QR pairing wizard, C3+A shown as one merged port, **a quiet update check on launch with a red dot in the menu bar**,
> **scheduled shutdown** (a per-port countdown written into the charger keeps working with the Mac off; clock times,
> daily repeats and "all ports" are executed locally), and the **privacy notice you must accept on first launch**
> (same as Windows).
> The Bluetooth code is fully independent of the UI and its tests run on Linux. macOS has its own version line starting at
> **0.1.0** instead of following Windows 0.5.x — it is **0.2.2** right now.
>
> 🐧 **The Linux build lives in [`linux/`](linux/README.md)**. It runs the same protocol and the same polling loop as
> Windows (`DeviceClient`); Bluetooth goes through BlueZ. The watt digits sit on a small draggable desktop pill
> (Linux trays are square and cannot hold `65.0W`), and the tray icon is a bolt whose colour follows the power band.
> Its version line starts at **0.1.0**. Unpack `CuktechTray-<version>-linux-x64.tar.gz` and run it; no .NET install.

![macOS pairing wizard](docs/mac-wizard.png)

![The four macOS panel tabs: readings, control, modes, chart](docs/mac-panel-tabs.png)

---

> ### 🤖 The code in this repository was written by AI
>
> **Every line of source code was written by an AI coding agent** — inside **DeepSeek Harness**, using the **deepseek-v4.1-flash** model,
> from scratch across a few sessions on 2026-11-17 (protocol research → authentication working → tray app → panel → taskbar widget → control page → installer).
> The human ([@Blank2007](https://github.com/Blank2007)) filed the requirements, plugged in the charger, scanned the QR code with the Mi Home app, and did the acceptance testing.
>
> Every dead end along the way is recorded in **[开发日志.md](开发日志.md)**, and a few of them are worth a read:
> a z-order bug where the panel came back from the lock screen sitting on top of every other window, a ghosting mess where the taskbar digits stacked themselves into two layers,
> and a fake bug that fooled us for half a day — **the screenshot tool's DPI virtualization made the window look like a corner had been clipped, while the program had been right all along**.

**What makes it different**

| | |
|---|---|
| ⚡ **Total power at a glance** | A small digit strip at the far left of the taskbar shows the total output of all four ports, refreshed every second. The tray icon itself is just an on / off badge (green when connected, grey when not) |
| 🖥️ **Four ports on one screen** | The panel opens straight onto C1 / C2 / C3 / A with voltage, current, power and total output, refreshed every second |
| 🔵 **Bluetooth direct** | Full Xiaomi MIoT BLE authentication implemented from scratch (HKDF + HMAC + AES-CCM), measured at 3.7–4.6 s to authenticate; no Mi Home app in the loop, no gateway |
| 📊 **Taskbar too** | A small strip on the taskbar shows total power live — digits only, no icon and no background plate. **Four positions** (left of Start / screen centre / right next to the tray / custom left offset) and **four widths** (small / medium / large / custom), and it still drags too |
| 🎛️ **It can control** | One switch per port on the panel's Control tab to cut or restore power directly; every write is read back and verified, and failures explain themselves at the bottom |
| ⚡ **Charge mode** | Third panel tab, four profiles: AI / Digital ecosystem / Single port / Balanced. One click applies it and reads the device back; also in the tray right-click menu |
| 🎚️ **Device settings** | Tray menu -> "Device settings": screen timeout, idle screen-off, orientation lock, screen language, per-port countdown shutoff, USB-A low-current mode and per-port fast-charge protocols. Anything that cannot be read is dimmed and unclickable - "not read" is never shown as "off" |
| 📈 **Power chart** | Fourth panel tab: one line per port, 1 / 5 / 15 / 30 minute window of your choice; memory only (30 minutes ≈ 72 KB), nothing written to disk |
| ⏱️ **Per-port capture** | Tray menu -> "Per-port capture": sample one port every second and, on stop, get Wh, average / peak voltage, current and power, the voltage range and how many tier changes there were; averages divide by the seconds that actually delivered power. The result exports to **CSV** (one row per second) |
| 📌 **Panel that stays on top** | Tray menu -> "Always on top": the panel stays above other windows. Different from "Pin panel to desktop", which only stops it auto-hiding; both can be on |
| 💬 **About** | Tray menu -> "About": version, project page and who helped with this release. Opening it sends no request at all; only "Check for updates" touches the network (the automatic check at startup can be switched off in the menu) |
| 🔌 **Self-healing** | Unplug it, walk out of Bluetooth range, switch system Bluetooth off — it reconnects on its own |
| 📦 **Just one file** | A 10.7 MB self-contained exe: copy it to any writable folder and double-click. The same exe can also install itself — Start menu shortcut, uninstall entry, optional start with Windows — without a UAC prompt |
| 🔄 **Updates itself** | **It checks 8 seconds after every launch** (so Bluetooth connects first; switchable in the menu): a new version puts a small red dot on the tray icon's top-right corner and turns the menu entry into "检查更新…（有 0.5.5）". One click on that entry downloads the new version, verifies its SHA256 against the release metadata and swaps the exe in place after a restart. The automatic check asks for a version number only and sends nothing about this machine |
| 🪟 **The menu is the system menu** | The right-click menu is a real Windows menu (`TrackPopupMenuEx`): light/dark colours, font, corner radius, hover highlight, which side submenus open on, Esc and the arrow keys, click-outside-to-close — all handed to the system; toggles get the system check mark and the radio rows get a dot. Before 0.5.6 it was a self-drawn menu whose submenu items could not be clicked, so the whole thing went native |
| 🧹 **Clean** | No drivers, no runtime to install, no background service; the config is a single JSON file and logs rotate themselves |

> **Want one ready-made?**
> * Windows: `CuktechTray-<version>-win.exe` from the **[latest release](https://github.com/Blank2007/cuktech-ultra-tray/releases/latest)** — 10.7 MB, that single file is all you need
> * macOS: `CuktechTray-<mac version>-mac.zip` from the same release — about 0.9 MB, unpack to a .app (universal, runs on Intel and Apple Silicon). macOS has its own version line, starting at `0.1.0`
>
> This repo holds source only; the exe is not checked in, so please download it from the [Releases](https://github.com/Blank2007/cuktech-ultra-tray/releases) page.
> It is **not code-signed**, so the first run may show the blue "Windows protected your PC" box — click **More info → Run anyway**.

## What changed in each version

Each release gets its own section in **[开发日志.md](开发日志.md)**, along with the measurements and the dead ends of the time (English version: [CHANGELOG.en.md](CHANGELOG.en.md)).
This document only covers how to use it.

---

## 0. Installation

There is no separate installer file any more. `CuktechTray.exe` is one 10.7 MB file that plays both roles: portable build and installer.

**Just run it**: copy it to any writable folder and double-click. `settings.json` and `logs/` are created next to it; the tray icon appears and the taskbar digits start flowing.

**Or let it install itself**: tray menu → **Install on this PC…** (command line: `CuktechTray.exe --install [--dir=<path>] [--autostart] [--desktop] [--silent]`). It

* copies the running exe into `%LOCALAPPDATA%\Programs\CuktechTray` (or the folder you pick)
* creates a Start menu shortcut ("CUKTECH Tray Power Gauge" under the CuktechTray group) and, with `--desktop`, a desktop shortcut
* writes the per-user uninstall entry (Settings → Apps → Installed apps) and, with `--autostart`, the start-with-Windows entry
* takes `settings.json` along if it sits next to the exe, so the device credentials you already set up keep working

**No UAC prompt at any point**: everything is written under the current user (HKCU, `%LOCALAPPDATA%`).

Uninstall: Settings → Apps → "CUKTECH Tray Power Gauge" → Uninstall, or tray menu → **Uninstall from this PC…** (shortcuts, registry keys and the install folder all go away).
`CuktechTray.exe --uninstall` does the same from the command line.

Upgrade: tray menu → **Check for updates**. The menu entry reads "Install on this PC…" or "Uninstall from this PC…" depending on whether the running exe is the installed copy.

The release asset must carry a SHA256 for the app to replace itself automatically — without a hash it cannot know that what it downloaded is the file that was published, so it just opens the download page instead (0.5.10 and later).

---

## 1. Quick start

**Prerequisites**: the charger is already bound in the Mi Home app on your phone; the PC has a working Bluetooth adapter and Bluetooth is switched on (on Win11: Settings → Bluetooth & devices).

**The first run pops up the QR-code wizard by itself** (since 0.4.1 the wizard lives in the native shell too, so the old build is no longer needed).
Click "Scan the QR code with the Mi Home app" → **+** in the top right of the Mi Home app → Scan → pick your charger → "Use this one",
and the credentials land in `settings.json`. Later runs need no scanning; to pair again, tray menu → "Reconfigure device…", or just `CuktechTray.exe --setup`.

![The pairing wizard: scan once with Mi Home and the token lands on this PC](docs/shot-wizard.png)

If you would rather not: run `tools/token-fetch` (the original Python QR login), then hand-edit `settings.json` as shown in section 8.

That's it — later runs need no scanning, and authentication takes about 4 seconds before numbers start appearing.

> Scanning only pulls the device token of a device **in your own account** down to this machine. Your account password never passes through this program, and the token is written only to the local
> `settings.json`; once the charger is connected everything runs over local Bluetooth and no internet access is needed.

---

## 2. The interface

### Power panel

![Power panel: four-port readings and total output](docs/aot-demo-read.png)

A 320×404 borderless dark window with four tabs: **Read** (the default), **Control**, **Mode** and **Chart**. Drag it by any blank area, close it with `Esc`, and it tucks itself away when it loses focus.

* The top row holds the device name, a status dot plus its label (green = connected, amber = connecting, red = offline, no fill) and the pin
* **Read tab**: the large total output plus four rows of voltage, current and power for C1 / C2 / C3 / A, refreshed every second; ports with nothing plugged in read "Idle"
* **When C3 and A are merged, they count once**: the two ports share one power meter, and the firmware reports state `0x11` on it when it merges them.
  The row that carries the numbers is then labelled **C3+A**, the other one no longer pretends to be "Idle" but says "merged into C3+A" in grey, and the total is not double counted
* **It is just an ordinary window**: click the pin in the top right (or right-click the panel → Pin to desktop) and it stays on the desktop and remembers its position; click again to unpin.
  It is **not always-on-top and does not steal focus** — other windows cover it normally, it comes forward when clicked, and after a lock screen or user switch it never inexplicably ends up on top of everything

### Power on the taskbar

![On the taskbar: left of the Start button, digits only](docs/shot-taskbar.png)

The small strip at the far left of the taskbar, right next to the Start button, shows total power live — **digits only, no icon and no background block**
(the whole window is drawn per-pixel alpha: only the glyphs are solid, everything else is fully transparent), and one click opens the panel.

The colour follows the wattage, so you can tell the charger's gear without opening anything:

| Digit colour | Total power | Meaning |
| --- | --- | --- |
| grey | ≈0 W | all four ports idle |
| light blue | 0–20 W | trickle charging |
| green | 20–60 W | normal fast charge |
| amber | 60–100 W | high, nearly full |
| red | above 100 W | at the ceiling |

The `6.0W` in the picture above is light blue (a phone charging at idle): the digits are rendered by the program
with the same font and colour rules it uses at runtime, over this machine's real Windows taskbar — that is exactly where it sits, left of the Start button.

* It hangs off the taskbar window, so it takes no desktop space, stays out of Alt+Tab, and does not interfere with the taskbar's centering or auto-hide
* **Pick the position instead of dragging** (0.5.4): tray menu → "Taskbar digits" offers **auto** (left of Start) / **centre** / **right** (left of the tray) /
  **custom left offset**. Dragging it into the tray area used to look like it refused to move: after docking, the z-order was never touched again, so the
  tray window covered it whole. Every re-layout now raises it to the front of its siblings
* **Size too**: small / medium / large / custom width (56..160) in the same menu; **the font follows the width**, so widening never clips the digits
* **Dragging still works**: hold the digits and drag, and the position is remembered as a custom left offset
* Toggle it from the tray context menu → "Show power on taskbar"; → "Reset taskbar digits position" puts it back to the left of the Start button

### Control page

![Control page: readings and switches for the four ports](docs/aot-demo-control.png)

The panel's second tab (right-click the tray icon → "Show control page", or add `--control` at launch to flip straight to it).

* One switch per port, so you can cut or restore power directly (C1 / C2 / C3 / A are controlled independently, and every write is read back and verified; failures explain themselves at the bottom)
* When the charger is not connected the switches are **dimmed into gray sliders** — they don't respond, and they shouldn't: if we can't read the device state we don't write anything into the device

### Charge mode

![Mode tab: four charge profiles, current one marked](docs/aot-demo-mode.png)

The panel's third tab, the same thing as "charge mode" in the Mi Home app (scene mode in the protocol, SIID 2 / PIID 5). Four profiles:

| Profile | Value | Meaning |
|---|---|---|
| AI | 1 | gives whatever the device asks for, allocates power automatically |
| Digital ecosystem | 2 | favours Mi devices, factory default |
| Single port | 3 | one port fast-charges, the others give way |
| Balanced | 4 | splits evenly, nobody left out |

* Click a card to apply it, there is no save button; afterwards it reads the device back once to confirm it really changed, and the footer says "switched to X (device reads N)"
* The card for the current profile gets a green border, a green bar on its left and a small "current" tag; when the charger is not connected the whole page dims
* The tab reads the real value from the device every time you open it — no cached value pretending
* The tray right-click menu has a matching "Charge mode" submenu, with the check mark following the current profile

### Power chart

![Chart tab: one line per port, the span pill on the right](docs/aot-demo-chart.png)

The panel's fourth tab answers "what did the last few minutes look like":

* One line per port, in the same colours as the bars on the Read tab: **C1 blue / C2 green / C3 amber (C3+A when merged) / A violet**
* **Which port is actually delivering is obvious at a glance**: the subtitle names them ("delivering: C3"), the
  ports that never showed up are dimmed in the legend, and each line is labelled with its port name right at
  its end — with a single port you never have to match a colour back to the legend
* The pill in the top right cycles the span: **1 minute → 5 → 15 → 30 → back to 1**; also under the right-click
  menu entry "Chart span", stored as `ChartSeconds` in `settings.json`
* The vertical axis picks a round top in 20 W steps (a 65 W laptop does not flatten the phone's line onto the
  floor), with a scale on the left and the window's **peak / average** at the bottom
* **Memory only**: one point per second, capped at 1800 points for 30 minutes (about 72 KB); closing the app
  loses it and no file is written. To keep the numbers, use "Per-port capture → Export CSV"
* An unplugged port, an idle one, and the one that got folded into C3+A all read "no value", so the line
  **breaks** there instead of drawing straight across; a port with no output at all in the window is not drawn
  (its legend entry is dimmed), which stops an all-zero port from adding a line that looks like an axis
* Samples closer than 0.4 s apart are skipped: the device sometimes pushes twice in a row and that would only
  add duplicate points

![Chart tab with only C3 delivering](docs/shot-chart-solo.png)

### Device settings

![Device settings: screen, ports and fast-charge protocols, with the unreadable ones dimmed](docs/shot-settings.png)

Tray menu -> "Device settings". This page changes **the charger's own settings**, not the config file this program keeps (that is still `settings.json`).

| Group | What you can change | Protocol |
|---|---|---|
| Screen | Screen timeout (1 / 5 / 10 / 30 min or always on), idle screen-off, orientation lock, screen language (Chinese / English) | SIID 2, PIID 6 / 19 / 20 / 13 |
| Ports | Countdown shutoff per port (off / 15 min / 30 min / 1 h / 2 h / 4 h, click to cycle) and USB-A low-current mode | PIID 9-12 / 15 |
| Fast charge | Which handshakes each port may use: PD / PPS / UFCS on C1 and C2, UFCS / SCP on C3 and A | PIID 21 bitmask |

* Every write is read back; a mismatch says "the device only accepted 0x..." instead of pretending it worked
* Two bits of the protocol mask are reserved and hard-wired by firmware, so the value is read first and only the target bits change. If that baseline cannot be read the write is refused
* When the settings cannot be read (unsupported firmware, just disconnected) every control is dimmed and the status line says the charger is not connected
* The port rows also show what that port is negotiating right now (`PD 65W`), because that belongs on the same screen as its countdown

### Per-port capture

![Per-port capture: pick a port, it samples once a second and reports Wh](docs/shot-capture.png)

Tray menu -> "Per-port capture". Pick C1 / C2 / C3 / A, press "Start capture", it samples that port once a second, and "Stop" gives you the result:

* **Wh**, **average power** (divided by the seconds that actually delivered power, not by total time), **peak**, **voltage range** and **voltage changes**
* Voltage, current and power each get an **average / peak** pair of columns. Peak current only counts loaded samples, so an idle port's 5 V standby does not inflate it, and empty readings show "-" instead of `0.00`
* Average voltage and current share the power integration rule (across a tier change the pre-jump value is used), so average voltage x average current agrees with average power. The voltage range only covers loaded samples, so the 0 V after unplugging stays out of min/max
* The integration is conservative: trapezoidal inside one voltage tier; on a tier change (5 V -> 20 V) that second uses the pre-jump power, because averaging would invent a 12.5 V state that never existed and roughly double the energy
* Gaps longer than 4 s are skipped rather than filled in, so the total cannot grow out of nowhere
* 30 s with no output, or 30 s without readings, ends the capture on its own and tells you which one it was
* "Copy summary" puts the whole result on the clipboard, ready to paste into a chat window
* "**Export CSV**" writes the per-second data into the program's own `captures\` directory — installed copies use
  `%LOCALAPPDATA%\Programs\CuktechTray\captures\`, the portable build writes next to the exe; only when that directory
  is not writable does it fall back to `Documents\CuktechTray\`. The file name looks like
  `cuktech-capture-C1-20261127-214012.csv`, UTF-8 with BOM, ready to open in Excel.
  Capture itself writes nothing — a file only appears when you press that button

### Scheduled shutdown

Tray menu -> "Scheduled shutdown". Let the charger cut power by itself instead of waiting around to unplug.

![Scheduled shutdown: pick the device, the port, a duration or a clock time](docs/shot-timer.png)

Two paths; the only difference is who acts when the moment comes:

| How you set it | Who does it | Works with the PC off? |
|---|---|---|
| One port, N minutes from now (15 / 30 / 60 / 120 min) | **The charger itself** (on-device countdown, PIID 9-12) | **Yes** |
| A clock time (today 22:30, or every day 23:00), or all ports | This PC (the tray program sends the command) | The PC must be on and the program running |

* Three ways in: tray menu -> "Scheduled shutdown" (30 min / 1 hour / 2 hours / Custom... / cancel a rule);
  **click a port name on the panel's control page** (C1 / C3+A ...) for that port's little menu; "Custom..." opens a
  window where you pick the device, the port, a duration or a clock time, and whether it repeats daily
* "All ports" flips the four switches off together (`port_switch=0x00`) — it is not a power cut; turn them back on
  with the switches on the control page
* Oversleeping is handled: if the PC was asleep past the moment, it runs once within **2 hours** of waking and logs it;
  beyond 2 hours a one-shot rule is dropped instead of firing the next day out of nowhere
* Not being connected at that moment is not a failure: the rule waits and retries every second for up to **5 minutes**,
  then gives up and shows a balloon saying it did not run
* It only ever turns things off; nothing turns a port back on by itself
* The on-device countdown was verified on real hardware: after writing "1 minute" the read-back counts down to 0 and the
  charger cuts that port itself, with no Bluetooth connection needed at the moment it fires
* The "turn off after" row in "Device settings" uses the same PIID — both places change the same thing

### About

![About: version, project page and credits; only the update check goes online](docs/shot-about.png)

Tray menu -> "About". It shows the version, the project page, the tested firmware and who helped with this release.

* Opening this window sends **no network request**; only "Check for updates" asks GitHub (the automatic check at startup is a separate thing and can be switched off in the menu)
* "Open download page" just opens the Releases page in your browser - for people who would rather not let the exe replace itself

### Tray menu

Right-clicking the tray icon gets you this menu; a left-click just shows or hides the panel.

![The tray menu: a native Windows menu with submenu arrows, checks on the enabled items and the current total on the status line](docs/shot-menu-aot.png)

> 0.4.0 removed the "Icon style" entry (the icon only has one look now, see "Tray icon" below); every other entry is unchanged.
> This menu is the **system's own menu** (a real screen capture, shown in the light theme), not something the program draws; the three panel screenshots above are drawn by the program (`--render --render-demo`), not old screen captures.
> Before 0.5.6 the menu was self-drawn and its submenu items did nothing when clicked (the menu just closed), which is why it went back to the system menu.

* **It behaves exactly like every other tray app you use**: colours, font, row height, corner radius, hover highlight, which way submenus open, Esc and the arrow keys, click-outside-to-close — all handled by Windows, nothing new to learn
* **Submenus actually work**: charging mode / taskbar number / chart duration all expand and take effect as soon as you pick a row
* **On or off, visible at a glance**: toggles carry the system check mark, and the one-of-many rows ("taskbar number") carry a dot
  — the old "Start with Windows" tick used to take a click to find out; now you just look
* The "Connected · 36.8 W total" line is live numbers, and it reads "Not connected" when the charger is not attached
* Theme changes don't matter: the background follows the system's light / dark setting, and the menu itself is drawn by the program

### Tray icon

![Tray icon: connected on the left, disconnected on the right](docs/shot-tray-icons.png)

The icon is a status badge, not a gauge: a rounded square with a white lightning bolt, green while connected and grey while disconnected.
0.4.0 dropped the icon styles and the power digits (five styles became one) — the wattage lives on the taskbar digit strip, and hovering the tray icon shows the total plus the four-port breakdown in the tooltip.

### Several chargers

With two or more (up to four), each charger gets a panel of its own, titled with the name you gave it:

![Two devices, two panels](docs/shot-two-panels.png)

* Pair the next one through the tray menu: "re-pair device…" runs the same wizard, and it does **not** overwrite the
  first one (the same MAC just refreshes that device's token)
* To rename: tray menu → "Devices (N)" → a device → "Rename…". That input box is self-drawn and has **no IME** —
  copy a Chinese name beforehand and paste it with Ctrl+V; leave it empty to keep the automatic name
  (e.g. "10 号 Ultra · 4455")
* Each panel remembers its own position, pinned state, always-on-top state, current tab and chart span
* The tray icon shows or hides all of them together; every pinned panel comes back where it was left
* The taskbar number uses `/` with more than one device (`20.1/32.2W`); an offline device shows `--`, and the tray
  tooltip starts with the total plus one line per device
* The "Devices (N)" submenu can also **disable** a device (stop connecting, hide its panel) or **forget** it
  (delete its config; asks once)
* One failing device does not disturb the others: they start one after another (next one after the previous is ready,
  or 6 s), each with a phase offset

![Rename window](docs/shot-rename.png)

### Day-to-day use

* The program has no main window; it just lives in the tray. On startup it pops the panel once in the bottom right corner (numbers start flowing after about 4 s of authentication) and tucks it away if nobody touches it for 12 s
* **Left-click** the tray icon: show / hide the panel; **right-click** it: the menu
* Double-clicking the exe while the program is already running does not start a second process — it brings up the panel instead
* The full context menu: Show power panel / Show control page / Devices (N) / Device settings / Per-port capture / Scheduled shutdown /
  Charge mode / Pin panel to desktop / Always on top / Taskbar digits (position and size) / Chart span /
  Reset this panel's position (back to the bottom-right corner) / Reset every panel position /
  Reconnect / Start with Windows / Install on this PC (Uninstall from this PC) / Re-pair device / Check for updates / About /
  Open log / Settings file / Quit
* In that menu, "Pin panel to desktop", "Always on top" and "Start with Windows" each show **a check in front while they are on** — no clicking in to guess
* "Pin panel to desktop" only stops the panel **auto-hiding**; switching to another app still pushes it behind. Tick "Always on top" when you want it to stay visible
* The panel position lives in `PanelX` / `PanelY`; if it ever ends up off-screen (monitor swapped, scaling changed) the next start pulls it back into the monitor, and the menu has "Reset panel position" as a manual way out

> On Win11, newly appeared tray icons are tucked into the "hidden icons" overflow area by default. If you can't see it, click the `^` on the taskbar and drag it onto the taskbar,
> or turn it on in Settings → Personalization → Taskbar → Other system tray icons.

---

## 3. Command-line arguments

| Argument | Effect |
| --- | --- |
| (none) | Normal start: tray resident + the panel popped once in the bottom right corner |
| `--tray-only` | Tray only, no panel (this is what start-with-Windows uses) |
| `--pin` | Pin the panel to the desktop at startup |
| `--panel` | Show the panel centered on screen without auto-hiding (for checking layout in screenshots) |
| `--control` | Flip the panel straight to the control page as it appears (with `--tray-only --control` only the control page opens) |
| `--setup` | Force the QR-code wizard open (`--wizard-demo` is the same thing, used for self-checks) |
| `--selftest` | Run the "connect → authenticate → read four ports" regression once, write the result to the log, exit code 0/1 |
| `--check-update` | Ask GitHub once for the latest release; when a newer one is on offer the normal tray flow downloads it, verifies the SHA256 and restarts into it |
| `--install [--dir=<path>] [--autostart] [--desktop] [--silent]` | Copy the running exe into `%LOCALAPPDATA%\Programs\CuktechTray`, create shortcuts, write the HKCU uninstall entry (same as the tray menu item) |
| `--uninstall [--silent]` | Remove the shortcuts, the registry keys and the install folder |
| `--render [--render-demo]` | Draw the three panel pages into 400x450 PNGs under `docs/` without a visible screen; `--render-demo` fills in a fake connected snapshot and **must be given together with `--render`** |
| `--shortcut-test <lnk path>` | Only check that a `.lnk` gets created and read back correctly |
| `--update-selftest` | Exercise the updater's file replacement on temp files only; never touches the running exe |
| `--update-download-test --url= --sha= --size=` | Download one asset for real and verify size + SHA256 |

---

## 4. Repository layout

| Path | Description |
| --- | --- |
| `src/CuktechMible/` | Protocol core library: authentication, encrypted frames, MiOT TLV codec (UI-free, reusable on its own) |
| `src/CuktechLogin/` | Xiaomi cloud QR-code login library: QR code → serviceToken → device list → 12-byte BLE token |
| `src/CuktechTrayAot/` | The 0.4.0 NativeAOT build: Win32 + GDI+ self-drawn panel / taskbar strip / tray icon, the native context menu, plus the installer and the updater |
| `src/CuktechTray/` | The 0.3.3 WinForms shell, kept as an archive (first-run wizard, panel, taskbar widget); the AOT build shares its protocol, data, settings and self-test sources |
| `setup/` | The old installer source (a WinForms wizard wrapping the main program) — history since 0.4.0 |
| `src/probe-cs/` | Command-line probe: `scan` / `diag` / `info` / `probe`, for protocol debugging |
| `src/probe-rs/` | Rust feasibility check (btleplug scan + tray spike) |
| `src/aot-*-probe/` | Throwaway probes from the AOT migration (raw BLE link, pure Win32 drawing, WinRT toasts), kept as evidence |
| `tools/token-fetch/` | The earliest Python QR-code login (kept for reference; the C# version is built in) |
| `tools/` | A pile of PowerShell forensics scripts: screenshots, window lookup, z-order checks, taskbar prototypes, banner generation, and the UI self-check in `tools/check-ui.ps1` (baselines in `tools/baseline/`) |
| `assets/` | The README banner (generated by `tools/make-banner.py`) |
| `docs/` | Design notes, protocol research, the Rust validation report, z-order fix records, UI screenshots |
| `dist/` | Local build output (published exe and installer, **not checked in**) |

---

## 5. How it works

1. **Authentication**: Xiaomi MIoT Bluetooth devices require a "MIoT BLE authentication" handshake first — each side contributes a nonce, HKDF derives the keys,
   HMAC verifies and AES-CCM encrypts. The implementation and the pitfalls are in [docs/protocol-research.md](docs/protocol-research.md)
2. **Polling**: after authentication, one MiOT TLV read request is sent per second (SIID=2), returning voltage, current and power for C1 / C2 / C3 / A,
   summed for display. The full PIID table and the power byte layout are in that same document
3. **Control**: the port switch is a bit mask, and the value is read back and verified after every write ([docs/control-protocol.md](docs/control-protocol.md))
4. **Login**: scanning follows the Mi Home app's QR-code login flow; once a serviceToken is obtained, the device-list API is called to fetch the token
5. **Windows**: since 0.4.0 the panel (all four tabs) is plain Win32 + GDI+, drawn by hand with no UI framework at all, while the context menu is the system menu; the taskbar strip is a window `SetParent`-ed under the taskbar's child window
   (the same trick as AF-Media-Bar), with details and the risk list in [docs/taskbar-component.md](docs/taskbar-component.md)

---

## 6. FAQ

**Can't find the icon in the tray?** Win11 puts new icons in the overflow area by default; click `^` and drag it out, or enable it in Settings → Personalization → Taskbar → Other system tray icons.

**Blue "Windows protected your PC" box on first run?** It isn't signed; click "More info → Run anyway".

**The digits on the taskbar don't appear?** A normal double-click start shows them. If the process was started from a lower-integrity context (some sandboxes, services, scheduled tasks),
Windows refuses to parent the window to the taskbar — in that case the program writes the reason to the log, so just start it by double-clicking normally.
After an Explorer restart it re-attaches itself within a second.

**Can't connect / authentication fails?** First check that the charger has power, is close to the PC and that Bluetooth is on. Restarting the program too quickly leaves the Bluetooth connection no time to be released;
if the log shows `AccessDenied` or `未收到 RCV_RDY` ("RCV_RDY not received"), close the program, wait 20 seconds and start it again.

**New PC / new charger?** Context menu → "Reconfigure device" and scan again; the config lives in `settings.json`, and deleting it gives you a fresh state.

---

## 7. Building it yourself

You need the .NET 8 SDK. Double-click **build.cmd** to build, **run.cmd** to launch.

If your execution policy blocks the `.ps1` scripts, start them with `powershell -ExecutionPolicy Bypass -File build.ps1`.

```powershell
.\build.ps1 -Aot             # NativeAOT build (0.4.0) -> src\CuktechTrayAot\out\CuktechTray.exe (about 10.7 MB)
.\build.ps1 -Aot -Publish    # also copy it over dist\CuktechTray.exe
.\run.ps1 -Aot -Panel        # launch the AOT build and pop the panel
.\run.ps1                    # launch whatever was built last

.\build.ps1                  # the old WinForms build (0.3.3) - archive only
```

### UI self-check

After touching the UI, run the self-check: it builds once, renders every window to a PNG, dumps the clickable
area of every button and switch, and compares all of it against the baselines in `tools/baseline/` — a row that
answers the wrong click, or an unexpected layout shift, fails the run. CI runs the very same script:

```powershell
.\tools\check-ui.ps1                  # hit rectangles + image sizes (font independent; this is what CI runs)
.\tools\check-ui.ps1 -StrictHash      # also compare pixel hashes (only stable with Microsoft YaHei UI installed)
.\tools\check-ui.ps1 -UpdateBaseline  # after a deliberate layout change, re-record the baselines and commit them
```

---

## 8. Config and logs

`<exe folder>\settings.json` (context menu → Settings file opens it directly). If the exe sits in a non-writable location such as Program Files,
the config automatically falls back to `%LOCALAPPDATA%\CuktechTray\settings.json`. Example:

```json
{
  "Mac": "AA:BB:CC:DD:EE:FF",
  "TokenHex": "00112233445566778899aabb",
  "PollMs": 1000,
  "AutoStart": false,
  "PanelPinned": false,
  "TaskbarWidget": true,
  "ConfigVersion": 2
}
```

The `Mac` / `TokenHex` values above are placeholders; the real ones are written by the wizard (the archived WinForms build) or by `tools/token-fetch`, and normally need no hand-editing.
They are device credentials, so delete them before pasting this anywhere (`.gitignore` already excludes `settings.json`).

Logs: `<exe folder>\logs\app.log` (rotated to `app.old.log` above 512 KB); check it first when troubleshooting.

---

## 9. Privacy

This program touches exactly two things: **the credentials of this one charger inside your own account**, and **its four-port readings**. Details:

| When | What the program does | Where the data goes |
| --- | --- | --- |
| First QR pairing | Asks Xiaomi Cloud for a login QR code; you scan it and confirm in the Mi Home app | Account, password and verification code stay on the phone — the program never sees them |
| The moment pairing finishes | Xiaomi Cloud returns this charger's MAC and a 12-byte token | Written only to the local `settings.json` (installed builds: `%LOCALAPPDATA%\CuktechTray\settings.json`) |
| Everyday use | Connects to the charger over Bluetooth and reads voltage / current / power for four ports once per second; the port switches ride the same link | Shown in memory only — nothing written, no network |
| When you click "Check for updates" | One request to GitHub for the latest version number and download URL | No local information is sent |

- `session.json` keeps a login session (serviceToken) only so "reconfigure device" does not need another scan; it stays local, and deleting it breaks nothing
- **What it never does**: upload readings, collect statistics, install a background service, or touch any other device in your account
- **To wipe it clean**: delete `settings.json` and `session.json` (or uninstall from the tray menu); nothing is left behind
- The Bluetooth side leaves no trace either — the charger does not record which computer connected to it

**On first launch you read this screen and agree before anything else happens**:

![Privacy notice: first launch requires agreement](docs/shot-consent.png)

- The four sections are exactly the text above: what the QR login does / where the data lives / what this program never does / how to clean up
- "Agree and continue" writes `PrivacyAccepted: true` into `settings.json` so it never asks again
- "Disagree, quit", `Esc`, or just closing the window exits the process — **nothing is written and Bluetooth is not touched**
- Installations from before 0.4.7 will see it once on upgrade (the field did not exist yet); macOS behaves the same from 0.1.2 on

---
## 10. Credits, contact and license

### Third-party components

| Component | Purpose | License |
| --- | --- | --- |
| .NET 8 / NativeAOT (ILCompiler) | Ahead-of-time compilation, and the tiny footprint | MIT |
| System.Drawing.Common | GDI+ drawing of the panel / taskbar strip / tray icon | MIT |
| System.Text.Json (BCL) | Config file and API parsing | MIT |
| .NET 8 / Windows Forms | The archived 0.3.3 build only | MIT |
| Apart from that: none — no third-party installer framework any more | — | — |

See [第三方组件许可.txt](第三方组件许可.txt) and [NOTICE](NOTICE) for details.

### Implementations we referenced

* [kairui1108/cuktech-ble-ha](https://github.com/kairui1108/cuktech-ble-ha) — Python BLE server + Home Assistant integration (MIT)
* [kairui1108/cuktech-ble-esp32](https://github.com/kairui1108/cuktech-ble-esp32) — standalone ESP32 firmware

This project is an **independent** C# implementation of the protocol spec reverse-engineered from them, with no code reused directly;
should any be used later, the MIT license and copyright notice will be preserved.

### Projects derived from this one

* [a1287448852/CuktechMac10Ultra](https://github.com/a1287448852/CuktechMac10Ultra) — a macOS derivative (MIT) that went much further
  on that platform: Liquid Glass, fully event-driven updates, a fixed-width menu bar item. The macOS side of this project
  borrowed back a few of those ideas (reimplemented here, not copied) — see [NOTICE](NOTICE).

### Known limitations

* **Firmware updates are not supported**: that would need the vendor's own upgrade path, this tool only reads power and changes everyday settings
* Power accuracy is capped by the device: only 0.1 V / 0.1 A resolution
* One-click updating only works from 0.4.0 onwards: anything older has to be replaced by hand once
* The Rust version is still just a spike, with no complete protocol implementation

### Contact me

Open an [issue](https://github.com/Blank2007/cuktech-ultra-tray/issues) if anything is wrong.

### One last thing

This project has no affiliation with Xiaomi or CUKTECH; it is a small third-party tool written from public information and hands-on protocol experimentation.
The protocol may change after a firmware update, and there is no warranty if something breaks.

Licensed under [MIT](LICENSE).