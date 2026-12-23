# Product Requirements Document (PRD) — Project CCCAA7P

> **Working Name:** Project CCCAA7P *(renameable before public release)*
> **Status:** v1.3.0 Implemented & Ready for Live Verification on Aspire A715-59G (CC 3.0 UWP Cutover Complete)
> **Target Repository Language:** English (UI, code, documentation)

---

## 1. Problem & Goal

Clevo **Control Center 3.0** (`CLEVOCO.FnhotkeysandOSD`) bundled with Clevo-chassis laptops such as the **Acer Aspire A715-59G** is bloated (~150+ MB of bundled WPF/SQLite/Azure/PowerShell assemblies), clunky to navigate, and does not unify Windows CPU Boost or display refresh-rate switching with EC power modes.

**Goal:** Provide a lightweight, open-source, **G-Helper-inspired** Windows system-tray application (**C# / .NET 8 / WPF, x64**) that cleanly replaces Control Center 3.0's UI and background hotkey daemon (`FnKey.exe`) while unifying:
1. EC Power Mode + Windows CPU Power/Boost + Display Refresh Rate in 1-click profiles (with AC/DC auto-switching).
2. EC-native Fan Control (`Auto` / `Max` / `Custom` 4-point curve + Fan Increment/Offset `%`) with strict thermal fail-safes and anti-wake telemetry.
3. Full Keyboard Backlight control (brightness, custom RGB, idle sleep timer, boot state) and Battery Charge Limit (FlexiCharger presets + custom `%`).
4. Preference quick toggles (`Win Lock`, `Touchpad`, `Caps`, `Num`, `Scr Lock`) and native zero-polling hardware `Fn` hotkey handling via `ACPI\CLV0001`.

**Primary Validation Target:** Acer Aspire A715-59G (Clevo DCHU chassis), structured modularly (`DeviceCommandMap.cs`) so GitHub contributors can add command maps for other Clevo DCHU laptops (e.g., Axioo Pongo, Gigabyte G5, XMG/Schenker).

---

## 2. Verified Reference Environment & Hardware Constraints

| Component | Verified Value |
| :--- | :--- |
| **Model / Chassis** | Acer Aspire A715-59G (Aspire 7) — Clevo DCHU ODM |
| **CPU** | 13th Gen Intel Core i5-13420H (4P + 4E, 12T, 2.1 GHz base; undervolt-locked) |
| **GPU (Optimus)** | Intel UHD Graphics + NVIDIA RTX 3050 6GB Laptop |
| **Display** | `1920x1080` — supported refresh rates: **`144Hz`** and **`60Hz`** |
| **OS** | Windows 11 IoT Enterprise LTSC 24H2 (Build 26100), S3 Standby, VBS Off, HAGS On |
| **Signed Bridge Drivers** | `acpibridge1` (`CCDCHUService`, `ACPI\CLV0001`) + `HKKbdFltr.sys` (`HKFltrLib.dll`) — **MUST remain installed** |
| **Native Userspace DLLs** | `InsydeDCHU.dll` (`x64`, with `DriverStore\FileRepository\acpibridge1.inf_*` fallback) + `HKFltrLib.dll` (`x64`) |
| **Elevation Requirement** | All EC read/write, `ACPI\CLV0001`, `HKFltrLib`, battery IOCTL, and Win32 APIs verified working **non-elevated** |
| **CC 3.0 Cutover Status** | `CLEVOCO.FnhotkeysandOSD` UWP uninstalled; signed bridge drivers preserved and verified |
| **Security Co-existence** | **Windows Defender** + **Riot Vanguard (Valorant)** live-tested — **ZERO custom/unsigned or MSR kernel drivers** |
| **Toolchain** | `.NET 8 SDK 8.0.428`, `.NET 8 Desktop Runtime`, `git`, `gh` CLI |

---

## 3. Scope

### 3.1 Implemented & Verified — v1.0 / v1.1

#### Pillar 1: Unified Profiles & AC/DC Auto-Switching
Four profiles mapped 1:1 to Clevo EC power modes (`0x79/0x19` + `app:1[0x01,0x10]`), each with user-editable Windows overrides:

| Profile | EC Mode Byte | Default CPU Boost (`PERFBOOSTMODE`) | Default CPU Min / Max | Default Refresh Rate | Default Fan |
| :--- | :---: | :--- | :--- | :--- | :--- |
| **Power Saving** *(DC default)* | `0x01` | `0` (Disabled) | `5%` / `75%` | `60 Hz` | Auto |
| **Quiet** *(AC daily default)* | `0x00` | `0` (Disabled) | `5%` / `100%` | `144 Hz` | Auto |
| **Entertainment** | `0x03` | `3` (Efficient Enabled) | `5%` / `100%` | `144 Hz` | Auto |
| **Performance** *(Gaming)* | `0x02` | `1` (Enabled) *(editable)* | `5%` / `100%` | `144 Hz` | Auto |

* **Windows Power Integration:** Applies `PROCTHROTTLEMIN`, `PROCTHROTTLEMAX`, and `PERFBOOSTMODE` to the active Windows Power Scheme via Win32 `powrprof.dll` (`PowerWriteACValueIndex` / `PowerWriteDCValueIndex` + `PowerSetActiveScheme`).
* **Display Refresh Rate:** Switches between supported panel rates (`60Hz` / `144Hz`) via `ChangeDisplaySettingsEx`.
* **AC/DC Auto-Switch:** Listens to `SystemEvents.PowerModeChanged` (`WM_POWERBROADCAST`) and restores the last profile remembered for **AC** or **Battery (DC)**.

#### Pillar 2: Fan Control, Safety Guardrails & Anti-Wake Telemetry
* **Modes:** EC-native `Auto` (`0x00`), `Max` (`0x01`), and `Custom` (`0x06` + `SetDCHU_Data(0x0E)` 4-point CPU/GPU tables with 8.4 fixed-point slopes edited via an interactive WPF `FanCurveCanvas`), plus **Fan Increment / Offset `%`** (`0x79/0x0E` + `app:4[0x07]`).
* **Non-Negotiable Safety Guardrails (`FanSafetyGuard`):**
  1. **Thermal Override:** If CPU or GPU temp ≥ **88°C**, force `FanMode.Max` immediately (3°C hysteresis back to <85°C before restoring custom curve).
  2. **Minimum Duty Floor:** At ≥ **60°C**, enforce a non-zero minimum duty floor (≥30% on custom curve points).
  3. **Auto-Revert on Exit / Sleep / Crash:** On normal exit, unhandled exception (`AppDomain.UnhandledException` / `DispatcherUnhandledException`), system suspend, or shutdown (`SessionEnding`), always reset Fan Offset to **`0%`** and EC fan mode to **`Auto`**.
* **Live Telemetry (Lazy + Anti-Wake dGPU):**
  * CPU/GPU temp, CPU/GPU fan RPM & duty % (`buf:0x0C`), CPU usage % (`GetSystemTimes`), battery charge/discharge wattage & ETA (`CallNtPowerInformation(5)`), battery health % (`SetupAPI` + `IOCTL_BATTERY_QUERY_INFORMATION`), active power source, and refresh rate.
  * **Lazy Polling:** 2-second timer runs **only** while the popup is visible or `FanMode.Custom` thermal watchdog is active.
  * **Anti-Wake dGPU Rule:** Never calls NVAPI; reads dGPU D-state via Windows PnP `cfgmgr32.dll` (`DEVPKEY_Device_PowerData`) so RTX 3050 remains in **D3 asleep** on battery.

#### Pillar 3: Keyboard Backlight & Battery Charge Limit (FlexiCharger)
* **Keyboard Backlight (`Kb_Type = 0x06`, single-zone RGB):**
  * 4 brightness levels + Off (`0x67/0xF4`), native WPF `ColorSpectrumPicker` (Hue/Saturation box + brightness bar), editable Hex `#RRGGBB`, 12 curated presets, and 6 user-saved **My Colors** slots (`config.json`).
  * 4 RGB modes (`KeyboardLightingEngine`): **Static** (0% CPU), **Breathe**, **Rainbow** (HSV color cycle), and **Ambient** (anti-wake GDI `32×18` screen sync with saturation boost & EMA smoothing, zero cursor capture), with `Slow`/`Medium`/`Fast` speed and automatic pause on backlight Off, `SessionLock`, `Suspend`, and Battery (configurable, default ON).
  * Idle sleep timer (`0x79/0x18`: Never / 15s / 30s / 1m / 5m) and **enable/disable backlight on laptop boot** (`0x79/0x1E`, decoupled from live brightness).
* **Battery Charge Limit (FlexiCharger, `SetDCHU_DataEx(0x04, [0x1F, ...])`):**
  * **Maximum (100%)**, **Recommended (70–80%)**, and **Custom (%)** with enforced ≥5% start/stop hysteresis gap.

#### Pillar 4: Preference Bar & Native Hardware `Fn` Hotkeys
* **Preference Bar (`3 × 2` grid, 6 verified tiles):**
  * `Win Lock` via existing WHQL-signed `HKFltrLib.dll` / `HKKbdFltr.sys` (auto-unlocks on exit, crash, and shutdown).
  * `Touchpad` via Win11 `SPI_GETTOUCHPADPARAMETERS (0x00AE)` (with registry fallback) + OS-native `Ctrl+Win+F24`.
  * `Camera` via `cfgmgr32.dll` USB Camera hardware state detection + non-elevated Windows Camera Privacy toggle (`ConsentStore\webcam` `Allow ↔ Deny`), synced with hardware `Fn+F10`.
  * `Caps Lock`, `Num Lock`, `Scr Lock` via Win32 `user32.dll` (`GetKeyState` + `SendInput`).
* **Native `ACPI\CLV0001` Hardware `Fn` Listener (`AcpiEventListener`):**
  * Zero-polling Win32 `WaitForMultipleObjects` on `IOCTL_ACPIBIOS_WAIT_EVENT (0x00322404)` + `IOCTL_ACPIBIOS_GET_NOTIFY_VALUE (0x00322408)` with automatic `Rearm()` on resume.
  * Handles `Fn+Esc` (`0x95` → toggle popup), `Fn+*` (`0x9F` → KB toggle), `Fn+-` (`0x81` → KB dim), `Fn++` (`0x82` → KB brighten), `Fn+/` (`0x83` → cycle RGB mode `Static → Breathe → Rainbow → Ambient`), plus UI/OSD sync (no double-toggle) for hardware-handled `Fn+1` (`0x8F` Fan Max), `Fn+F1` (`0xFD` Touchpad), and `Fn+F10` (`0xF6` Camera with live PnP On/Off status).

#### UX, Settings & System Integration
* **G-Helper Compact Popup + Left Side Drawer:** Dark native WPF popup (`Fans`, `Power`, `Keyboard`, `Settings` drawer tabs) with dynamic Header Fan Pill (`Fan Max` / `Custom` / `+Offset%`, hidden when Auto + 0%), zero-polling rich tray tooltip (`<= 63` chars), single-instance guard with informative notice, and idle RAM trim via `EmptyWorkingSet` (~15 MB idle RAM, ~0% idle CPU).
* **Custom Global Hotkey & Click-Through OSD:** User-configurable profile cycle shortcut (default `Ctrl+Alt+P`) + non-activating, click-through `OsdWindow` (`WS_EX_NOACTIVATE | WS_EX_TRANSPARENT`) that never steals game focus.
* **Persistence, Auto-Start & Permanent Install:** JSON config at `%APPDATA%\ProjectCCCAA7P\config.json`, optional Task Scheduler logon task (`/RL HIGHEST --minimized`), and `install.ps1` installing cleanly to `%LOCALAPPDATA%\ProjectCCCAA7P\`.

---

### 3.2 Out of Scope (Permanent Non-Goals & Deferred)
* **Permanent Non-Goals:**
  * **NO custom/unsigned kernel drivers, `WinRing0`, MSR writes, or direct port I/O** (must remain 100% compatible with Riot Vanguard and Windows Defender).
  * **NO ThrottleStop integration or CPU undervolt/TPL controls.**
  * **NO WebView2 / Electron / web-rendered UI** (native WPF XAML only).
  * **NO guessing unverified `SetDCHU_Data` command IDs** (every EC write must be hardware-verified and logged in `docs/dchu-commands.md`).
* **Deferred / Candidate v1.2+ Roadmap (to be prioritized with user):**
  * Permanent install flow (`%LOCALAPPDATA%\ProjectCCCAA7P\`) + Auto-Start path sync + MIT `LICENSE` + GitHub Release `v1.0.0` / `v1.1.0`.
  * Additional UX, per-profile/per-app automation, tray/telemetry refinements, or verified Preference/hotkey additions decided via design review.
  * Direct `AcpiBridge.sys` IOCTL write backend (v2, removing `InsydeDCHU.dll` dependency if ever desired).

---

## 4. Architecture & Project Structure

```text
Project-CCCAA7P/
├── PRD.md
├── AGENTS.md
├── README.md
├── ProjectCCCAA7P.sln
├── docs/
│   └── dchu-commands.md              # Verified Aspire A715-59G DCHU commands & ACPI\CLV0001 events
├── src/
│   ├── ClevoCore/                    # Shared net8.0-windows x64 class library
│   │   ├── Dchu/
│   │   │   ├── IDchuBackend.cs       # Swappable hardware abstraction (DLL now, IOCTL v2)
│   │   │   ├── InsydeDchuBackend.cs  # Thread-safe x64 P/Invoke wrapper + DriverStore fallback
│   │   │   ├── DeviceCommandMap.cs   # Model-specific command IDs, codecs, and Fn event map
│   │   │   └── AcpiEventListener.cs  # Zero-polling ACPI\CLV0001 hardware Fn event listener
│   │   ├── System/
│   │   │   ├── PowerManager.cs       # powrprof.dll (Boost, Min/Max CPU, AC/DC)
│   │   │   ├── DisplayManager.cs     # user32.dll (60Hz / 144Hz refresh rate)
│   │   │   ├── GpuTelemetry.cs       # Anti-wake cfgmgr32.dll dGPU D-state reader
│   │   │   ├── SystemTelemetry.cs    # CPU usage %, battery wattage/ETA, SetupAPI battery health
│   │   │   ├── PreferenceManager.cs  # Win Lock (HKFltrLib), Touchpad (SPI/Ctrl+Win+F24), Locks
│   │   │   └── StartupManager.cs     # Task Scheduler logon auto-start helper
│   │   ├── Models/
│   │   │   └── AppConfig.cs          # Profiles, fan/KB/Flexi/hotkey settings (%APPDATA% JSON)
│   │   └── Safety/
│   │       └── FanSafetyGuard.cs     # >=88°C override, >=60°C floor, Auto + 0% offset revert
│   ├── DchuProbe/                    # Strictly read-only CLI (test, status, int, buf, app, watch, events)
│   └── App/                          # WPF (.NET 8 x64) Tray App UI
│       ├── Tray/
│       │   ├── TrayIconService.cs    # System tray icon & context menu
│       │   └── GlobalHotkeyService.cs# Configurable RegisterHotKey profile switcher
│       ├── Views/
│       │   ├── PopupWindow.xaml/.cs  # Compact dark popup + 4-tab G-Helper side drawer
│       │   ├── FanCurveCanvas.cs     # Interactive 4-point WPF fan curve editor
│       │   └── OsdWindow.xaml/.cs    # Click-through non-activating OSD pill
│       └── App.xaml.cs
└── tests/
    └── ClevoCore.Tests/              # 40 xUnit tests (Safety, Config, CommandMap, ACPI, Windows APIs)
```

### Build & Packaging
* Target Framework: `net8.0-windows`, `<PlatformTarget>x64</PlatformTarget>` (mandatory for `InsydeDCHU.dll` and `HKFltrLib.dll`).
* Default Release Artifact: **Framework-dependent single-file `.exe`** (`<PublishSingleFile>true</PublishSingleFile>`, ~325 KB, requires .NET 8 Desktop Runtime).

---

## 5. Phase Status & Roadmap

* **Phase 0 — Hardware Discovery & Safety Gate:** **Completed** (`a5007b1`). `DchuProbe` read-only CLI + `docs/dchu-commands.md`.
* **Phase 1 — Core Windows Controls + Tray MVP:** **Completed** (`0bf45fe`). `PowerManager`, `DisplayManager`, `AppConfig`, AC/DC auto-switch, tray popup.
* **Phase 2 — Verified EC Hardware Integration:** **Completed** (`9045649`). `InsydeDchuBackend`, `FanSafetyGuard`, anti-wake `GpuTelemetry`, FlexiCharger, KB Backlight.
* **Phase 3 — Hardening & CC 3.0 UWP Cutover:** **Completed** (`d671e4d`). Auto-start, global hotkey, click-through OSD, idle RAM trim (~15.4 MB), DriverStore fallback, CC 3.0 UWP uninstalled & Valorant live-tested.
* **v1.1 — UX Overhaul, Preference Bar & Native `Fn` Hotkeys:** **Completed** (`b4488e1`). G-Helper side drawer, interactive `FanCurveCanvas`, Fan Increment `%`, Custom FlexiCharger `%`, full RGB/sleep/boot backlight, CPU/battery telemetry, custom hotkey recorder, Preference bar, and zero-polling `ACPI\CLV0001` `Fn` listener.
* **v1.2 — Daily Polish & Permanent Install:** **Completed** (`0425895`, Release `v1.2.0`). `3 × 2` Preference grid with hardware-aware `Camera` privacy toggle + accurate `Fn+F10` OSD, dynamic Header Fan Pill, zero-polling rich Tray Tooltip, `install.ps1`, `README.md`, and MIT `LICENSE`.
* **v1.3 — RGB Effects, Spectrum Picker, Fan Presets, Tray Fan Submenu & Graceful Quit:** **Completed** (`fda535e`..`66f3303`). Graceful shutdown (`--quit` / `Local\ProjectCCCAA7P_QuitEvent`), tray `Fan` submenu (`Auto`/`Max`/`Custom`), 1-click `Silent`/`Balanced`/`Cool` fan curve presets, `KeyboardLightingEngine` (`Static`/`Breathe`/`Rainbow`/`Ambient` + speed + battery/lock auto-pause + `Fn+/` mode cycle), and native WPF `ColorSpectrumPicker` + Hex + 12 presets + 6 My Colors slots.

---

## 6. Key Risks & Mitigations

| Risk | Mitigation |
| :--- | :--- |
| Wrong `SetDCHU_Data` byte freezes EC fan until reboot | Strict `DchuProbe` read-only verification + `docs/dchu-commands.md` gate before any new write command. |
| Custom fan curve or high offset causes overheating | Hardcoded `FanSafetyGuard`: ≥88°C forces `Max`, ≥60°C ≥30% floor, guaranteed `0%` offset + `Auto` revert on exit/crash/sleep/shutdown. |
| Win Key Lock left stuck after crash or exit | Guaranteed `SetWinKeyLock(false)` in `Dispose`, `SessionEnding`, `UnhandledException`, and `DispatcherUnhandledException`. |
| Telemetry polling wakes RTX 3050 on battery | Lazy polling (popup-open or Custom watchdog only) + `cfgmgr32.dll` D-state check + EC `buf:0x0C` (zero NVAPI). |
| Double-toggling hardware-handled `Fn` keys | `AcpiEventListener` only writes EC commands for event-only keys (`0x95`, `0x81`, `0x82`, `0x83`, `0x9F`); sync/OSD-only for `0x8F`, `0xFD`, `0xF6`. |
| Anti-cheat (Riot Vanguard) or Defender flags the app | Zero custom/unsigned kernel drivers; exclusively official Win32 APIs and Acer/Clevo's existing WHQL-signed `acpibridge1` & `HKKbdFltr`. |
