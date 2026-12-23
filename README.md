# Project CCCAA7P

Lightweight, open-source, **G-Helper-inspired** Windows system-tray control center for **Clevo DCHU** laptops (built and live-verified on **Acer Aspire A715-59G**).

Replaces Clevo Control Center 3.0 (`CLEVOCO.FnhotkeysandOSD`) and its background hotkey daemon (`FnKey.exe`) with a single **~334 KB** native WPF (.NET 8, `x64`) executable (~15 MB idle RAM, ~0% idle CPU) that unifies **EC power modes**, **Windows CPU boost & throttling**, **display refresh-rate switching**, **interactive fan curves & fan increment**, **keyboard RGB/sleep/boot backlight**, **FlexiCharger battery limits**, **Preference quick toggles**, and **native `ACPI\CLV0001` `Fn` hotkeys**.

> **Disclaimer:** This is an independent open-source project, not affiliated with Acer, Clevo, or Insyde. EC hardware commands and ACPI events are verified on the Acer Aspire A715-59G (see [`docs/dchu-commands.md`](docs/dchu-commands.md)). Use on other Clevo models only after verifying read-only responses with `DchuProbe`.

---

## Verified Hardware & Anti-Cheat Safety

| Component | Verified Reference |
| :--- | :--- |
| **Laptop** | Acer Aspire A715-59G (Clevo DCHU ODM chassis) |
| **CPU / GPU** | Intel Core i5-13420H • Intel UHD + NVIDIA RTX 3050 6GB (Optimus) |
| **Display** | 1920×1080 (`60 Hz` / `144 Hz`) |
| **OS** | Windows 11 24H2 (x64) — all controls work **non-elevated** |
| **Signed Bridge Drivers** | Existing WHQL-signed `acpibridge1` (`CCDCHUService`, `ACPI\CLV0001`, `InsydeDCHU.dll`) + `HKKbdFltr.sys` (`HKFltrLib.dll`) |
| **Anti-Cheat** | **Live-tested with Riot Vanguard (Valorant) & Windows Defender** — **ZERO custom/unsigned kernel drivers**, zero `WinRing0`, zero MSR/port I/O, zero ThrottleStop hooks |

---

## Features

- **Compact G-Helper Popup + Collapsible Left Side Drawer (`Fans`, `Power`, `Keyboard`, `Settings`):**
  - Anchored near the bottom-right taskbar, hides on focus loss, displays dynamic Header Fan Pill (`Fan Max` / `Custom` / `Fan +XX%`) only when non-Auto, includes a tray right-click `Fan` submenu (`Auto` / `Max` / `Custom`), and updates a zero-polling rich tray tooltip (`<= 63` chars).
- **1-Click Unified Profiles (EC + Windows) & AC/DC Auto-Switching:**
  | Profile | EC Mode | Default CPU Boost (`PERFBOOSTMODE`) | CPU Min / Max | Refresh Rate |
  | :--- | :--- | :--- | :---: | :---: |
  | **Power Saving** *(DC default)* | Power Saving (`0x01`) | `0` (Disabled) | `5%` / `75%` | `60 Hz` |
  | **Quiet** *(AC default)* | Quiet (`0x00`) | `0` (Disabled) | `5%` / `100%` | `144 Hz` |
  | **Entertainment** | Entertainment (`0x03`) | `3` (Efficient Enabled) | `5%` / `100%` | `144 Hz` |
  | **Performance** | Performance (`0x02`) | `1` (Enabled) | `5%` / `100%` | `144 Hz` |
  - Automatically restores your last-used AC vs. Battery profile on plug/unplug and wake from sleep (`WM_POWERBROADCAST`).
- **Fan Control, Interactive Curve Editor & Hardcoded Safety Guardrails (`FanSafetyGuard`):**
  - Modes: EC-native **Auto**, **Max**, and **Custom** (4-point independent CPU & GPU curve via `0x0E` edited on a native WPF `FanCurveCanvas` with 1-click **Silent / Balanced / Cool** presets) + **Fan Increment / Offset `%`** (`0x79/0x0E`).
  - **≥ 88°C Override:** Forces `FanMode.Max` immediately (3°C hysteresis down to `< 85°C`).
  - **≥ 60°C Floor:** Disallows `0%` fan duty (enforces ≥ 30%).
  - **Guaranteed Auto Revert:** App exit, crash (`UnhandledException` / `DispatcherUnhandledException`), sleep/suspend, and Windows shutdown always reset Fan Offset to **`0%`** and revert EC fan control to **`Auto`**.
- **Anti-Wake Telemetry (Lazy Polling):**
  - CPU/GPU temperature, fan RPM & duty % (`buf:0x0C`), CPU usage % (`GetSystemTimes`), battery charge/discharge wattage & ETA (`CallNtPowerInformation`), and battery health % (`SetupAPI` battery IOCTL).
  - Reads RTX 3050 `D0`/`D3` power state via `cfgmgr32.dll` (`DEVPKEY_Device_PowerData`) — **never calls NVAPI** and never wakes the discrete GPU on battery.
- **FlexiCharger Battery Limit (`0x04/0x1F`):**
  - **Recommended (70–80%)**, **Maximum (100%)**, and **Custom `%`** with enforced ≥ 5% start/stop hysteresis gap.
- **Full Keyboard Backlight (`Kb_Type = 0x06`, Single-Zone RGB):**
  - Brightness levels (`Off`, `1–4`), **4 RGB modes** (`Static` 0% CPU, `Breathe`, `Rainbow`, `Ambient` screen sync with saturation boost & EMA smoothing), `Slow`/`Medium`/`Fast` speed, auto-pause on battery/lock/sleep, native WPF `ColorSpectrumPicker` + Hex `#RRGGBB` + 12 curated presets + 6 saved **My Colors** slots, idle sleep timer (`0x79/0x18`), and **enable/disable backlight on laptop boot** (`0x79/0x1E`).
- **Preference Bar (`3 × 2` Quick Toggles):**
  - **Win Lock** (signed `HKFltrLib.dll` / `HKKbdFltr.sys`; guaranteed auto-unlock on exit/crash/shutdown), **Touchpad** (`SPI_GETTOUCHPADPARAMETERS` + OS-native `Ctrl+Win+F24`), **Camera** (`cfgmgr32.dll` hardware status + Windows Camera Privacy toggle), **Caps Lock**, **Num Lock**, and **Scr Lock**.
- **Native Zero-Polling Hardware `Fn` Hotkeys (`ACPI\CLV0001`):**
  - `Fn + Esc` (`0x95`) toggles popup; `Fn + *` (`0x9F`), `Fn + -` (`0x81`), `Fn + +` (`0x82`) control KB backlight on/off and brightness; `Fn + /` (`0x83`) cycles RGB lighting mode (`Static → Breathe → Rainbow → Ambient`).
  - Syncs UI & shows click-through OSD without double-toggling hardware-handled `Fn + 1` (Fan Max), `Fn + F1` (Touchpad), and `Fn + F10` (Camera).
- **Custom Profile Hotkey, Game-Safe OSD & Optional Auto-Start:**
  - Configurable global profile cycle shortcut (default `Ctrl+Alt+P`), click-through non-activating (`WS_EX_NOACTIVATE`) OSD pill, optional Task Scheduler logon auto-start (`--minimized`), and human-readable config at `%APPDATA%\ProjectCCCAA7P\config.json`.

---

## Requirements, Install & Build

- Windows 10/11 **x64**
- **[.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)** (to run) / **.NET 8 SDK** (to build from source)
- Existing signed Clevo/Acer **`acpibridge1` (`CCDCHUService`)** driver installed *(plus `HKKbdFltr` for Win Key Lock)*

### Option A: Download Release Binary
Download `ProjectCCCAA7P-v1.2.0-win-x64.exe` from [GitHub Releases](https://github.com/hilalglitchly/Project-CCCAA7P/releases), place it in a permanent folder (e.g., `%LOCALAPPDATA%\ProjectCCCAA7P\ProjectCCCAA7P.exe`), and run it.

### Option B: Build & Install from Source
```powershell
# Build & install permanently to %LOCALAPPDATA%\ProjectCCCAA7P\ (and launch)
powershell -ExecutionPolicy Bypass -File .\install.ps1

# Or pass -EnableAutoStart in an Administrator PowerShell to register logon auto-start too
powershell -ExecutionPolicy Bypass -File .\install.ps1 -EnableAutoStart

# Run unit tests (43 xUnit tests)
dotnet test tests/ClevoCore.Tests/ClevoCore.Tests.csproj -c Debug
```

---

## Safe Control Center 3.0 Cutover Guide

Only remove the Control Center 3.0 UWP app **after** testing profiles, fan modes, sleep/resume, and thermals on your laptop:

1. **Verify `CCDCHUService` and DriverStore `InsydeDCHU.dll` survival** (the app automatically falls back to `DriverStore\FileRepository\acpibridge1.inf_*\InsydeDCHU.dll` if `C:\Program Files (x86)\ControlCenter\DCHU\InsydeDCHU.dll` is removed):
   ```powershell
   Get-Service CCDCHUService
   Get-ChildItem "C:\Windows\System32\DriverStore\FileRepository\acpibridge1.inf_*\InsydeDCHU.dll"
   ```
2. **Do NOT uninstall `acpibridge1` / `CCDCHUService` or `HKKbdFltr` in Device Manager.**
3. **Remove only the Control Center 3.0 UWP package** (reversible via Microsoft Store / Acer Drivers):
   ```powershell
   Get-AppxPackage *CLEVOCO.FnhotkeysandOSD* | Remove-AppxPackage
   ```
4. Launch `ProjectCCCAA7P.exe` and verify profiles, fan modes, `Fn + Esc`, `Fn + /, *, -, +`, `Fn + F1`, `Fn + F10`, `Fn + 1`, and sleep/resume.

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

# 4. Capture ACPI\CLV0001 hardware Fn notify codes (stop ProjectCCCAA7P first)
dotnet run --project src/DchuProbe -- events
```

Open a PR or issue with:
1. Your exact laptop model & BIOS/EC version,
2. Output of `DchuProbe test` and `DchuProbe status`,
3. Annotated `DchuProbe watch` diffs and `DchuProbe events` logs.

Model-specific command IDs, offsets, and ACPI notify codes live in [`src/ClevoCore/Dchu/DeviceCommandMap.cs`](src/ClevoCore/Dchu/DeviceCommandMap.cs).

---

## License

Licensed under the [MIT License](LICENSE).
