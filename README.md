# Project CCCAA7P

Lightweight, open-source, **G-Helper-inspired** Windows system-tray control center for **Clevo DCHU** laptops (built and verified on **Acer Aspire A715-59G**).

Replaces the bloated Clevo Control Center 3.0 (`CLEVOCO.FnhotkeysandOSD`) UI with a compact native WPF (.NET 8, `x64`) popup that unifies **EC power modes**, **Windows CPU boost & throttling**, **display refresh-rate switching**, **fan control with thermal fail-safes**, **keyboard backlight**, and **FlexiCharger battery charge limiting**.

> **Disclaimer:** This is an independent open-source project, not affiliated with Acer, Clevo, or Insyde. EC hardware control is verified on the Acer Aspire A715-59G (see [`docs/dchu-commands.md`](docs/dchu-commands.md)). Use on other Clevo models only after verifying read-only responses with `DchuProbe`.

---

## Verified Hardware & Anti-Cheat Safety

| Component | Verified Reference |
| :--- | :--- |
| **Laptop** | Acer Aspire A715-59G (Clevo DCHU ODM chassis) |
| **CPU / GPU** | Intel Core i5-13420H • Intel UHD + NVIDIA RTX 3050 6GB (Optimus) |
| **Display** | 1920×1080 (`60 Hz` / `144 Hz`) |
| **OS** | Windows 11 24H2 (x64) |
| **Bridge Driver** | Existing signed `acpibridge1` (`CCDCHUService`) + `InsydeDCHU.dll` (x64) |
| **Anti-Cheat** | **100% compatible with Riot Vanguard (Valorant) & Windows Defender** — **ZERO custom/unsigned kernel drivers**, zero `WinRing0`, zero MSR/port I/O |

---

## Features

- **1-Click Unified Profiles (EC + Windows):**
  | Profile | EC Mode | Default CPU Boost (`PERFBOOSTMODE`) | CPU Min / Max | Refresh Rate |
  | :--- | :--- | :--- | :---: | :---: |
  | **Power Saving** *(DC default)* | Power Saving (`0x01`) | `0` (Disabled) | `5%` / `75%` | `60 Hz` |
  | **Quiet** *(AC default)* | Quiet (`0x00`) | `0` (Disabled) | `5%` / `100%` | `144 Hz` |
  | **Entertainment** | Entertainment (`0x03`) | `3` (Efficient Enabled) | `5%` / `100%` | `144 Hz` |
  | **Performance** | Performance (`0x02`) | `1` (Enabled) | `5%` / `100%` | `144 Hz` |
- **AC / Battery Auto-Switching:** Listens to `SystemEvents.PowerModeChanged` (`WM_POWERBROADCAST`) and automatically restores your last-used profile for AC vs. Battery (and syncs on wake from sleep).
- **Live EC Telemetry & Anti-Wake dGPU:**
  - Reads CPU/GPU temperature, fan RPM, and fan duty directly from EC buffer `0x0C` only while the popup is open (or while Custom fan watchdog is active).
  - Detects RTX 3050 `D0`/`D3` power state via Windows PnP `cfgmgr32.dll` (`DEVPKEY_Device_PowerData`) — **never calls NVAPI** and never wakes the discrete GPU on battery.
- **Fan Control & Hardcoded Thermal Fail-Safes (`FanSafetyGuard`):**
  - Modes: **Auto**, **Max**, and **Custom** (EC-native 4-point CPU & GPU curve via `0x0E`).
  - **≥ 88°C Override:** Forces 100% fan duty immediately (3°C hysteresis down to `< 85°C`).
  - **≥ 60°C Floor:** Disallows `0%` fan duty (enforces ≥ 30%).
  - **Guaranteed Auto Revert:** App exit, crash (`UnhandledException`), sleep/suspend, and Windows shutdown always revert EC fan control to **Auto**.
- **FlexiCharger Battery Limit:** Toggle between **Recommended (70–80% cap)** and **Maximum (100%)**.
- **Keyboard Backlight:** Brightness levels (`Off`, `1–4`) + quick RGB color presets (single-zone RGB `Kb_Type = 0x06`).
- **Global Profile Hotkey + Game-Safe OSD:** `Ctrl+Alt+P` cycles profiles with a minimal, click-through, non-activating (`WS_EX_NOACTIVATE`) OSD pill that never steals focus from games.
- **Optional Auto-Start:** Task Scheduler logon toggle (`--minimized`, defaults **OFF**).
- **Human-Readable Config:** Stored at `%APPDATA%\ProjectCCCAA7P\config.json`.

---

## Requirements & Build

- Windows 10/11 **x64**
- **.NET 8 Desktop Runtime (x64)** (to run) / **.NET 8 SDK** (to build)
- Signed Clevo/Acer **`acpibridge1` (`CCDCHUService`)** driver installed

```powershell
# Build entire solution (ClevoCore, DchuProbe, App, ClevoCore.Tests)
dotnet build ProjectCCCAA7P.sln -c Release

# Run unit tests
dotnet test tests/ClevoCore.Tests/ClevoCore.Tests.csproj -c Release

# Run the tray app
dotnet run --project src/App -c Release

# Publish lightweight framework-dependent single-file .exe (~1-2 MB)
dotnet publish src/App/App.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o publish
```

---

## Safe Control Center 3.0 Cutover Guide

Only remove the Control Center 3.0 UWP app **after** testing all profiles, fan modes, sleep/resume, and thermals on your laptop:

1. **Verify `CCDCHUService` and DriverStore `InsydeDCHU.dll` survival** (our app automatically falls back to `DriverStore\FileRepository\acpibridge1.inf_*\InsydeDCHU.dll` if `C:\Program Files (x86)\ControlCenter\DCHU\InsydeDCHU.dll` is removed):
   ```powershell
   Get-Service CCDCHUService
   Get-ChildItem "C:\Windows\System32\DriverStore\FileRepository\acpibridge1.inf_*\InsydeDCHU.dll"
   ```
2. **Do NOT uninstall `acpibridge1` / `CCDCHUService` in Device Manager.**
3. **Remove only the Control Center 3.0 UWP package** (reversible via Microsoft Store / Acer Drivers):
   ```powershell
   Get-AppxPackage *CLEVOCO.FnhotkeysandOSD* | Remove-AppxPackage
   ```
4. Test `ProjectCCCAA7P.exe` profiles, fan Auto/Max/Custom, hardware `Fn` keys (volume, brightness), and sleep/resume.

---

## Contributing Support for Other Clevo DCHU Laptops

`DchuProbe` is a **strictly read-only** CLI tool (`SetDCHU_Data` / `WriteAppSettings` are intentionally omitted) for safely mapping other Clevo DCHU laptops (Axioo Pongo, Gigabyte G5, XMG/Schenker, etc.):

```powershell
# 1. Verify InsydeDCHU.dll connectivity and read exports
dotnet run --project src/DchuProbe -- test

# 2. Print decoded live telemetry, curves, and state
dotnet run --project src/DchuProbe -- status

# 3. Log live byte diffs while toggling modes in your OEM Control Center
dotnet run --project src/DchuProbe -- watch
```

Open a PR or issue with:
1. Your exact laptop model & BIOS/EC version,
2. Output of `DchuProbe test` and `DchuProbe status`,
3. Annotated `DchuProbe watch` diffs for Power Mode, Fan Mode, Keyboard Backlight, and FlexiCharger.

Model-specific IDs and offsets live in [`src/ClevoCore/Dchu/DeviceCommandMap.cs`](src/ClevoCore/Dchu/DeviceCommandMap.cs).
