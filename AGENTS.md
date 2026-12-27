# Project CCCAA7P — Agent Rules

Follow these rules strictly on every task in this repository.

## 1. Platform & Stack
- Language & Framework: **C# / .NET 8 (`net8.0-windows`, WPF)**, strictly **`x64`** (`<PlatformTarget>x64</PlatformTarget>`) to match `InsydeDCHU.dll` and `HKFltrLib.dll` (x64).
- Primary reference hardware: **Acer Aspire A715-59G** (Clevo DCHU chassis, i5-13420H, Intel UHD + RTX 3050 6GB Optimus, 144Hz/60Hz, `CLEVOCO.FnhotkeysandOSD` UWP removed).
- UI, code, comments, and docs must be in **English**.
- Keep the codebase minimal, flat, and idiomatic — no unnecessary DI frameworks, multi-layer abstractions, or unused config.

## 2. Hard Security & Anti-Cheat Boundaries
- **NEVER** add custom/unsigned kernel drivers or `WinRing0` / MSR / direct port I/O libraries. The user runs **Riot Vanguard (Valorant)** and **Windows Defender**; all hardware control must go exclusively through:
  - Official Win32 APIs (`powrprof.dll`, `user32.dll`, `cfgmgr32.dll`, `setupapi.dll`, `psapi.dll`),
  - Existing WHQL-signed `acpibridge1` via `InsydeDCHU.dll` (behind `IDchuBackend`) and `ACPI\CLV0001` (`AcpiEventListener`),
  - Existing WHQL-signed `HKKbdFltr.sys` via `HKFltrLib.dll` (`PreferenceManager`).
- **NEVER** add ThrottleStop integration or CPU TPL/undervolt controls.

## 3. EC / `InsydeDCHU.dll` & ACPI Safety Gate
- **NEVER** guess or hardcode unverified `SetDCHU_Data` command IDs, byte payloads, or `ACPI\CLV0001` event codes.
- Every new EC command or ACPI notify event MUST be verified read-only first with `DchuProbe` (`watch`, `events`, `int`, `buf`, `app`) and documented in `docs/dchu-commands.md` before being wired into the app.
- Keep model-specific command IDs, payload codecs, and ACPI event codes isolated in `DeviceCommandMap.cs` so other Clevo DCHU models can be added cleanly.
- Call `GetDCHU_Data_Integer(0x46)` (`GetAP`) on startup/resume so the EC emits Fn notify events after cold boot, and watch `OutLog` (`dchu^110` / `Arg001^`) alongside direct `ACPI\CLV0001` so `AcpiEventListener` auto-rearms if `DCHUService.exe` starts after us. Never open live `ACPI\CLV0001` from unit tests (doing so overwrites the running tray app's wait handle).
- Never double-toggle EC-handled `Fn` events (`0x8F` Fan Max — sync/OSD only); handle `0xFC`/`0xFD` (Touchpad ON/OFF) idempotently against current Precision Touchpad state, and `0xF7`/`0xF6` (Camera ON/OFF) via verified `SetDCHU_Data(0x22, ...)` (`SetCamera`).

## 4. Fan, Keyboard Lock & Battery Safety Rules
- **Fan Fail-Safes (Non-Negotiable):**
  - CPU or GPU temp ≥ 88°C MUST force fan duty to `Max` (with hysteresis before returning to custom curve).
  - Temp ≥ 60°C MUST enforce a non-zero minimum fan duty floor (≥30%).
  - App exit, crash (`UnhandledException` / `DispatcherUnhandledException`), sleep/suspend, and shutdown (`SessionEnding`) MUST reset Fan Offset to `0%` and restore EC fan mode to `Auto`.
- **Win Key Lock Fail-Safe:** App exit, crash, and shutdown MUST unlock Win Key (`SetWinKeyLock(false)`) so the Windows key is never left blocked.
- **Anti-Wake dGPU Rule:** Never poll NVAPI blindly when the popup is closed or while on Battery (DC) when the RTX 3050 is asleep. Polling must be lazy (popup-open or active `FanMode.Custom` thermal watchdog only) and check dGPU D-state via `cfgmgr32.dll` + EC `buf:0x0C`.

## 5. WPF UI & Quality Rules
- Maintain a compact, tray-first dark popup (G-Helper style with collapsible side drawer) anchored near the bottom-right taskbar; hide on focus loss; stay under ~30 MB idle RAM (`EmptyWorkingSet`) and ~0% idle CPU (zero-polling `AcpiEventListener`).
- Keep `OsdWindow` strictly click-through and non-activating (`WS_EX_NOACTIVATE | WS_EX_TRANSPARENT`) so hotkeys never steal focus from fullscreen/borderless games.
- Translate any UI/visual improvements cleanly into native **WPF XAML** — never introduce web/WebView2 dependencies.
- Keep unit tests (`ClevoCore.Tests`) covering `FanSafetyGuard`, `AppConfig`, `DeviceCommandMap` (including `StepKeyboardBacklight` and `AcpiEventListener`), `PreferenceManager`, `SystemTelemetry`, and `DisplayManager`.

## 6. Git Workflow
- **Commit and push each feature individually to GitHub (`origin/main`)** as soon as its build and unit tests pass — do not batch multiple unrelated features into a single commit.
