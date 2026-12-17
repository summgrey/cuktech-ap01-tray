# 0.5.10 — the three places in uninstall and update that only looked fine

> Draft body for the GitHub Release (English). Chinese: [release-0.5.10.md](release-0.5.10.md).

One line: a copy installed to the **default** folder could not uninstall itself (the pre-uninstall safety check treats all of
`%LOCALAPPDATA%` as off-limits, so the app blocked itself), a **failed directory delete still reported success**, and
**auto-update would install a release that carried no SHA256**. All three fixed.
macOS has no code change this time; it stays at 0.1.9.

## What changed

### 1. The default install folder no longer locks itself out

Installing on this PC defaults to `%LOCALAPPDATA%\Programs\CuktechTray`. Before deleting anything, uninstall runs a safety
check (`Installer.LooksLikeOurs`) that walks a list of system folders that must never be removed — and `LocalAppData` is on
that list, so a default install was refused by its own guard.

The subtler half: `UserProfile` (`C:\Users\xxx`) is on that list too and it **covers** `%LOCALAPPDATA%`, so simply dropping
`LocalAppData` from the list would not help — that branch has to be decided first and return early.

* Paths under `%LOCALAPPDATA%` now go through the new `AllowedLocation`: the path must be the **default install folder** or the
  location **recorded in the uninstall entry**, and at least two levels below `%LOCALAPPDATA%`
  (`…\Programs\CuktechTray` passes, `…\Temp\cuktech` does not)
* `ProgramFiles(x86)` was added to the off-limits list (only `ProgramFiles` was there before)
* The folder must still contain `CuktechTray.exe`, so pointing at some other program's folder is still refused
* New `--install-selftest`: runs 11 cases on **fake paths** (no file system access, so it works under any token level),
  printing `[install-selftest] ok …` lines and finally `[install-selftest] ok 11 条`

### 2. A delete that fails now says so

One uninstall branch handles copies installed to a custom location. There, a failed directory delete only recorded an error and
the function still returned true — the command line exited 0 and every caller (installer, script, shortcut) believed the folder
was gone.

It now returns false with the concrete reason. Verified end to end by holding an exclusive handle on a file inside the folder:
`[uninstall] 目录没删干净 …` followed by `[uninstall] failed: 目录没删干净：…` and exit code 1.

### 3. No SHA256, no replacement

The update path had a gap: when a release carries no `digest`, `PickAsset` returned an empty hash and the downloader
**skipped the comparison**, checking only the byte count — which is not a check, just a size match.

* An asset without a valid SHA256 (64 hex digits) no longer takes part in auto-update (`UpdateCheck.IsSha256`)
* `Updater.DownloadAsync` refuses before touching the network, and the comparison itself is a strict case-insensitive match
* The tray falls back to "open the download page" instead of replacing anything
* `--check-update` now logs `asset=CuktechTray-0.5.10-win.exe size=11204608 sha=a7ca9ca751bc…`, or `(missing)` when there is none

### Verification

* `--install-selftest`: 11 cases, all ok on the AOT build
* `--update-selftest`: `[update-selftest] ok 替换=True 未误伤=True 固定名不动=True 带版本号改名=True 自身版本=0.5.10`
* Downloader, three ways: no hash → refused instantly (no network); 64 zeros → `SHA256 不符`;
  the correct hash written in **uppercase** → 11,204,608 bytes downloaded

## How to upgrade

* **Windows**: tray menu → “Check for updates”, or simply overwrite the old `CuktechTray.exe` with the new one (no need to rename
  it — on first launch it renames itself to `CuktechTray-0.5.10-win.exe`). Your `settings.json` keeps working
* **macOS**: no mac code change, 0.1.9 can stay
* If your copy is installed on this PC and **cannot** uninstall (0.5.9 or older): overwrite `CuktechTray.exe` in the install
  folder with the new build first, then use the tray menu or Settings → Apps

## Files

| File | Size | Notes |
| --- | --- | --- |
| `CuktechTray-0.5.10-win.exe` | **10.7 MB** (11,204,608 bytes) | Windows: portable + installer in one |
| `CuktechTray-0.1.9-mac.zip` | **1.7 MB** (1,716,737 bytes) | macOS: the same zip as in 0.5.9 |

## Checksums

```
file   CuktechTray-0.5.10-win.exe  (built locally as CuktechTray.exe, same file)
size   11,204,608 bytes
ver    0.5.10.0
SHA256 A7CA9CA751BCB8594D5E08953C0D2B7D1CC4B83FDCE42178C4C15F6E7046434D

file   CuktechTray-0.1.9-mac.zip    (contains CuktechTray.app)
size   1,716,737 bytes
SHA256 A09C85EACFA2BE47C3E115911D4947A89B52AC73D266D15366A09DA5D5541CA3
```

## Requirements

* Windows 10 2004 (build 19041) or newer, x64; no runtime needed (NativeAOT single file)
* macOS 13 or newer, Apple Silicon and Intel both fine (universal)
* Still the CUKTECH 10 GaN Charger Ultra plus Bluetooth LE

## Known

* The Windows exe is **not code signed**; the first run shows the blue “Windows protected your PC” dialog — click More info → Run anyway
* The macOS .app is ad-hoc signed; the first open needs “Open Anyway” under Privacy & Security
* Update downloads still use `%TEMP%` (the exe being replaced is mapped, so it cannot be worked on in the same folder)

## Thanks

* These three came out of a code review — thanks to whoever read the code closely
* [@kairui1108](https://github.com/kairui1108) for the two projects that first documented the CUKTECH 10 Ultra BLE protocol
* [@editwe](https://github.com/editwe), [@a1287448852](https://github.com/a1287448852) and everyone who filed issues or PRs
