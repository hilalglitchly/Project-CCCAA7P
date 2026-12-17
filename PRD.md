# Product Requirements Document (PRD) — Project CCCAA7P

> **Working Name:** Project CCCAA7P *(renameable before public release)*
> **Status:** Design Settled — Ready for Phase 0 (Hardware Verification)
> **Target Repository Language:** English (UI, code, documentation)

---

## 1. Problem & Goal

Clevo **Control Center 3.0** (`CLEVOCO.FnhotkeysandOSD`) bundled with Clevo-chassis laptops such as the **Acer Aspire A715-59G** is bloated (~150+ MB of bundled WPF/SQLite/Azure/PowerShell assemblies), clunky to navigate, and does not unify Windows CPU Boost or display refresh-rate switching with EC power modes. Users end up toggling Windows Processor Boost Mode manually before launching CPU-heavy games and manually switching settings between AC and battery.

**Goal:** Build a lightweight, open-source, **G-Helper-inspired** Windows system-tray application (**C# / .NET 8 / WPF, x64**) that cleanly replaces Control Center 3.0's UI and unifies:
1. EC Power Mode + Windows CPU Power/Boost + Display Refresh Rate in 1-click profiles (with AC/DC auto-switching).
2. Fan Control (`Auto` / `Max` / `Custom`) with strict thermal fail-safes and live telemetry.
3. Keyboard Backlight & Battery Charge Limit (*feature-flagged pending Phase 0 EC verification*).

**Primary Validation Target:** Acer Aspire A715-59G (Clevo DCHU chassis), structured modularly so GitHub contributors can add command maps for other Clevo DCHU laptops (e.g., Axioo Pongo, Gigabyte G5, XMG/Schenker).

---

## 2. Verified Reference Environment & Hardware Constraints

| Component | Verified Value |
| :--- | :--- |
| **Model / Chassis** | Acer Aspire A715-59G (Aspire 7) — Clevo DCHU ODM |
| **CPU** | 13th Gen Intel Core i5-13420H (4P + 4E, 12T, 2.1 GHz base; undervolt-locked) |
| **GPU (Optimus)** | Intel UHD Graphics (`32.0.101.7095`) + NVIDIA RTX 3050 6GB Laptop (`32.0.16.2140`) |
| **Display** | `1920x1080` — supported refresh rates: **`144Hz`** and **`60Hz`** |
| **OS** | Windows 11 IoT Enterprise LTSC 24H2 (Build 26100), S3 Standby, VBS Off, HAGS On |
| **Signed Bridge Driver** | `acpibridge1` (`CCDCHUService` / `DCHUService.exe`) — **MUST remain installed** |
| **Native Userspace DLL** | `C:\Program Files (x86)\ControlCenter\DCHU\InsydeDCHU.dll` (**x64**) |
| **Verified DLL Exports** | `GetDCHU_Data_Buffer`, `GetDCHU_Data_Integer`, `SetDCHU_Data`, `SetDCHU_DataEx`, `ReadAppSettings`, `WriteAppSettings` |
| **Security Co-existence** | **Windows Defender** + **Riot Vanguard (Valorant)** active — **ZERO unsigned / MSR kernel drivers** |
| **Dev Prerequisites** | `.NET 8 Runtime`, `git`, `gh` CLI installed; **install `.NET 8 SDK`** (`winget install Microsoft.DotNet.SDK.8`) before building |

---

## 3. Scope

### 3.1 In Scope — v1.0 (MVP)

#### Pillar 1: Unified Profiles & AC/DC Auto-Switching
Four profiles mapped 1:1 to Clevo EC power modes, each with user-editable Windows overrides:

| Profile | EC Mode | Default CPU Boost (`PERFBOOSTMODE`) | Default CPU Min / Max | Default Refresh Rate | Default Fan |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Power Saving** *(DC default)* | Power Saving | `0` (Disabled) | `5%` / `75%` | `60 Hz` | Auto |
| **Quiet** *(AC daily default)* | Quiet | `0` (Disabled) | `5%` / `100%` | `144 Hz` | Auto |
| **Entertainment** | Entertainment | `3` (Efficient Enabled) | `5%` / `100%` | `144 Hz` | Auto |
| **Performance** *(Gaming)* | Performance | `1` (Enabled) *(editable to `3`)* | `5%` / `100%` | `144 Hz` | Auto |

* **Windows Power Integration:** Applies `PROCTHROTTLEMIN`, `PROCTHROTTLEMAX`, and `PERFBOOSTMODE` to the active Windows Power Scheme via Win32 `powrprof.dll` (`PowerWriteACValueIndex` / `PowerWriteDCValueIndex` + `PowerSetActiveScheme`), matching the current power source without fighting Windows Speed Shift EPP.
* **Display Refresh Rate:** Switches between `60Hz` and `144Hz` via `ChangeDisplaySettingsEx` (gracefully detects available modes so other monitors/panels work too).
* **AC/DC Auto-Switch:** Listens to `SystemEvents.PowerModeChanged` (`WM_POWERBROADCAST`) and automatically restores the last profile selected on **AC** or **Battery (DC)**.

#### Pillar 2: Fan Control & Live Telemetry
* **Modes:** `Auto`, `Max`, and `Custom` (independent CPU & GPU fan curves if supported by EC).
* **Implementation Strategy:**
  * Prefer **EC-native** fan mode / custom fan table if verified in Phase 0.
  * If EC-native custom curve payload is unsupported or unverified, fallback to a **software fan loop** (~2s polling interval + temperature hysteresis of ≥3°C to prevent rapid oscillation).
* **Non-Negotiable Safety Guardrails:**
  1. **Thermal Override:** If CPU or GPU temp ≥ **88°C**, force fan duty to **85–100%** immediately regardless of user curve.
  2. **Minimum Duty Floor:** At ≥ **60°C**, disallow `0%` fan duty (enforce safe floor, e.g. ≥30%).
  3. **Auto-Revert on Exit / Sleep / Crash:** On normal exit, unhandled exception (`AppDomain.UnhandledException`), system suspend, or shutdown (`SessionEnding`), always reset EC fan control to **`Auto`**.
* **Live Telemetry (Lazy + Anti-Wake dGPU):**
  * Display CPU/GPU temperature, CPU/GPU fan RPM & duty %, active power source/battery %, and current refresh rate.
  * **Lazy Polling:** Telemetry timers run **only** when the popup window is visible (or when software fan loop is active).
  * **Anti-Wake dGPU Rule (Critical for Battery Life):** Never blindly poll NVAPI when on Battery (DC) or when the RTX 3050 is suspended in D3cold sleep. Check device/GPU power state first (or read GPU temp from EC telemetry buffer if available) so polling never wakes the dGPU and drains battery.

#### Pillar 3: Keyboard Backlight & Battery Charge Limit *(Feature-Flagged)*
* **Keyboard Backlight:** Brightness levels / on-off / color (depending on hardware capability verified in Phase 0).
* **Battery Charge Limit (FlexiCharger):** Standard / Conservation (e.g., 80% cap) if exposed via `InsydeDCHU.dll` (or safely verified companion interface).
* **Feature-Flag Policy:** Each sub-feature is enabled in the UI **only** if Phase 0 confirms its exact command ID and behavior on the Aspire A715-59G. Unsupported features hide cleanly instead of showing broken controls.

#### UX, Settings & System Integration
* **Tray-First Compact Popup:** System tray icon (`NotifyIcon`) opens a compact, fluent dark-mode WPF popup anchored above the bottom-right taskbar; hides automatically when focus is lost; zero taskbar clutter.
* **Global Hotkeys & Minimal OSD:** Optional lightweight hotkey (e.g., `Ctrl+Alt+P` to cycle profiles) + brief unobtrusive toast/OSD showing active profile.
* **Persistence:** Human-readable JSON config at `%APPDATA%\ProjectCCCAA7P\config.json` (profiles, AC/DC last-used profile, custom fan points, feature flags, hotkey settings).
* **Privileges & Auto-Start:** Supports elevated execution via Windows Task Scheduler (`HighestPrivileges`) so there is no UAC prompt on login. Auto-start toggle lives in Settings and defaults to **OFF** during development.
* **Lightweight Footprint Targets:** Idle RAM **< 30 MB**, idle CPU **~0%** when popup is closed.

---

### 3.2 Out of Scope — v1.0 (Explicit Non-Goals)
* **NO MSR / TPL / Undervolting / Custom Kernel Drivers (`WinRing0`):** Excluded permanently to stay 100% compatible with **Riot Vanguard** and **Windows Defender**. User manages PL1/PL2 independently via ThrottleStop.
* **NO ThrottleStop Launcher / Integration:** Keep tools decoupled.
* **NO `HKFltrLib.dll` Keyboard Filter Hooking:** Deferred to v1.1 (revisit only if uninstalling Control Center 3.0 breaks critical hardware `Fn` keys).
* **NO FlexiKey Macros, Blue Light Filter, or Minor Lock Toggles** (Caps/Num/Scr Lock, Camera/Airplane UI): Deferred to v1.1+.
* **NO Direct `AcpiBridge.sys` IOCTL Backend:** Deferred to v2; v1.0 uses `InsydeDCHU.dll` behind `IDchuBackend`.

---

## 4. Architecture & Project Structure

Keep the codebase flat, minimal, and modular (one solution, two tiny projects: the probe CLI for Phase 0 and the WPF app):

```text
Project-CCCAA7P/
├── PRD.md
├── AGENTS.md
├── docs/
│   └── dchu-commands.md            # Verified Aspire A715-59G command IDs & byte layouts
├── src/
│   ├── ClevoCore/                  # Shared net8.0-windows x64 class library
│   │   ├── Dchu/
│   │   │   ├── IDchuBackend.cs     # Swappable hardware abstraction (DLL now, IOCTL v2)
│   │   │   ├── InsydeDchuBackend.cs# P/Invoke wrapper for InsydeDCHU.dll (x64)
│   │   │   └── DeviceCommandMap.cs # Model-specific command IDs (Aspire A715-59G default)
│   │   ├── System/
│   │   │   ├── PowerManager.cs     # powrprof.dll (Boost, Min/Max CPU, AC/DC)
│   │   │   ├── DisplayManager.cs   # user32.dll (60Hz / 144Hz refresh rate)
│   │   │   └── GpuTelemetry.cs     # Anti-wake safe dGPU status/temp reader
│   │   ├── Models/
│   │   │   └── AppConfig.cs        # Profile definitions & %APPDATA% JSON persistence
│   │   └── Safety/
│   │       └── FanSafetyGuard.cs   # Thermal override (>=88°C), min floor, auto-revert
│   ├── DchuProbe/                  # Phase 0 read-only CLI for verifying EC command IDs
│   └── App/                        # WPF (.NET 8 x64) Tray App UI
│       ├── Tray/
│       ├── Views/                  # Compact dark popup, Fan Curve panel, Settings
│       └── App.xaml.cs
└── tests/
    └── ClevoCore.Tests/            # Unit tests for FanSafetyGuard, Config, CommandMap parsing
```

### Build & Packaging
* Target Framework: `net8.0-windows`, `<PlatformTarget>x64</PlatformTarget>` (mandatory to match `InsydeDCHU.dll` x64).
* Default GitHub Release Artifact: **Framework-dependent single-file `.exe`** (`<PublishSingleFile>true</PublishSingleFile>`, ~1–2 MB, requires .NET 8 Desktop Runtime). Optional self-contained build added later in release workflow.

---

## 5. Phased Execution Plan (Mandatory Gate Order)

### Phase 0 — Hardware Discovery & Safety Gate *(MUST finish before any EC write or UI)*
1. Install `.NET 8 SDK` (`winget install Microsoft.DotNet.SDK.8`) and initialize git repo.
2. Build `DchuProbe` (**read-only only**): load `C:\Program Files (x86)\ControlCenter\DCHU\InsydeDCHU.dll` and query telemetry/status blocks (`GetDCHU_Data_Buffer` / `GetDCHU_Data_Integer`).
3. Keep **Control Center 3.0 installed** as the ground-truth oracle: switch Power Modes, Fan Modes, Keyboard Backlight, and FlexiCharger in CC 3.0 while logging byte diffs with `DchuProbe` (supplemented by static inspection of CC 3.0 assemblies if needed).
4. Record all verified command IDs, byte offsets, and unsupported features in `docs/dchu-commands.md`.
5. **Exit Criterion:** Every read/write command intended for v1.0 is verified against real hardware output on Aspire A715-59G, with zero guesswork.

### Phase 1 — Core Windows Controls + Tray MVP (Zero EC Risk)
1. Implement `PowerManager`, `DisplayManager`, `AppConfig`, and AC/DC auto-switch.
2. Build compact dark WPF tray popup (clean G-Helper layout, no clutter) with the 4 profiles.
3. Verify profile switching immediately updates Windows `PERFBOOSTMODE`, `PROCTHROTTLEMIN/MAX`, and `60Hz/144Hz`, and auto-switches reliably when plugging/unplugging charger.

### Phase 2 — Verified EC Hardware Integration
1. Wire `InsydeDchuBackend` using `docs/dchu-commands.md` for EC Power Modes, live CPU/GPU temp & fan RPM, and Fan Control (`Auto` / `Max` / `Custom`) protected by `FanSafetyGuard`.
2. Add unit tests for `FanSafetyGuard` (88°C override, ≥60°C floor, exit/sleep revert) and `AppConfig` serialization.
3. Add feature-flagged **Keyboard Backlight** and **Battery Charge Limit** if verified in Phase 0.
4. Implement anti-wake dGPU check and verify RTX 3050 stays asleep on battery while app runs.

### Phase 3 — Hardening, CC 3.0 Cutover & GitHub Release
1. Add optional Task Scheduler elevated auto-start toggle and global profile hotkey + minimal OSD.
2. Verify idle footprint (<30 MB RAM, ~0% CPU), test sleep/resume and gaming thermals.
3. Disable/uninstall **only** the Control Center 3.0 UWP app (`CLEVOCO.FnhotkeysandOSD`) while preserving `acpibridge1` (`CCDCHUService`) and `InsydeDCHU.dll`. Verify core laptop operation & `Fn` keys.
4. Write clean English `README.md` (with clear disclaimer, supported hardware, safety notes, and instructions for contributors to submit `DchuProbe` dumps for other Clevo models) and push to GitHub.

---

## 6. Key Risks & Mitigations

| Risk | Mitigation |
| :--- | :--- |
| Wrong `SetDCHU_Data` byte freezes EC fan until reboot | Enforce Phase 0 read-only verification + `docs/dchu-commands.md` before any write; keep CC 3.0 as fallback during dev. |
| Custom fan curve causes overheating during gaming | Hardcoded `FanSafetyGuard`: ≥88°C forces 85–100%, ≥60°C non-zero floor, guaranteed revert to `Auto` on exit/crash/sleep. |
| Telemetry polling wakes RTX 3050 on battery (kills battery life) | Lazy polling (popup-open only) + check dGPU D-state / use EC temp buffer instead of waking NVAPI on DC. |
| Anti-cheat (Riot Vanguard) or Defender flags the app | Strict zero-kernel-driver policy; exclusively call Windows user-mode APIs and Acer/Clevo's existing signed `acpibridge1` bridge. |
| Uninstalling CC 3.0 removes `InsydeDCHU.dll` or breaks `Fn` keys | Verify DLL survival before uninstalling CC 3.0 UWP; keep `acpibridge1` intact; test `Fn` keys before final cutover (v1.1 fallback: `HKFltrLib`). |
