# Screenshots

These PNGs are rendered offline by the application itself:

```powershell
CuktechTray.exe --settings-render docs\screenshots
```

They use **fixed sample values** (for example `C1: 65.0 W`, total `87.2 W`) and contain no real account, device identifier or session data.

| File | Content |
|---|---|
| `settings_taskbar.png` | Settings → Taskbar, per-port 2×2 mode (13 rows) |
| `settings_taskbar_total.png` | Settings → Taskbar, total-power mode (10 rows) |
| `settings_taskbar_single.png` | Settings → Taskbar, single-line device mode (4 rows) |
| `settings_taskbar_off.png` | Taskbar widget hidden state ("未显示" capsule, faded preview) |
| `settings_general.png` | Settings → General |
| `settings_about.png` | Settings → About |
| `privacy-consent.png` | First-run privacy notice (`--standalone --render-consent --out docs/screenshots`) |
