# Project CCCAA7P — Agent Rules

Follow these rules strictly on every task in this repository.

## 1. Platform & Stack
- Language & Framework: **C# / .NET 8 (`net8.0-windows`, WPF)**, strictly **`x64`** (`<PlatformTarget>x64</PlatformTarget>`) to match `InsydeDCHU.dll` (x64).
- Primary reference hardware: **Acer Aspire A715-59G** (Clevo DCHU chassis, i5-13420H, Intel UHD + RTX 3050 6GB Optimus, 144Hz/60Hz).
- UI, code, comments, and docs must be in **English**.
- Keep the codebase minimal, flat, and idiomatic — no unnecessary DI frameworks, multi-layer abstractions, or unused config.

## 2. Hard Security & Anti-Cheat Boundaries
- **NEVER** add custom/unsigned kernel drivers or `WinRing0` / MSR / direct port I/O libraries. The user runs **Riot Vanguard (Valorant)** and **Windows Defender**; all hardware control must go through official Windows APIs (`powrprof.dll`, `user32.dll`) or the already-signed `acpibridge1` driver via `InsydeDCHU.dll` behind `IDchuBackend`.
- **NEVER** add ThrottleStop integration or TPL/undervolt controls.

## 3. EC / `InsydeDCHU.dll` Safety Gate
- **NEVER** guess or hardcode unverified `SetDCHU_Data` command IDs or byte payloads.
- Every EC write command MUST be verified first in **Phase 0 (`DchuProbe` read-only + comparison with Control Center 3.0)** and documented in `docs/dchu-commands.md` before being wired into the app.
- Keep model-specific command IDs isolated in `DeviceCommandMap.cs` so other Clevo DCHU models can be added cleanly.

## 4. Fan Control & Battery Safety Rules
- **Fan Fail-Safes (Non-Negotiable):**
  - CPU or GPU temp ≥ 88°C MUST force fan duty to 85–100%.
  - Temp ≥ 60°C MUST enforce a non-zero minimum fan duty floor.
  - App exit, crash (`UnhandledException`), sleep/suspend, and shutdown MUST restore EC fan mode to `Auto`.
- **Anti-Wake dGPU Rule:** Never poll NVAPI blindly when the popup is closed or while on Battery (DC) when the RTX 3050 is asleep. Polling must be lazy (popup-open or active software fan loop only) and respect dGPU sleep state.

## 5. WPF UI & Quality Rules
- Design a compact, tray-first dark popup (G-Helper style) anchored near the bottom-right taskbar; hide on focus loss; stay under ~30 MB idle RAM.
- If applying visual design skills (e.g., `impeccable`), translate principles cleanly into native **WPF XAML** — never introduce web/WebView2 dependencies.
- Keep unit tests (`ClevoCore.Tests`) covering `FanSafetyGuard`, `AppConfig`, and command payload encoding/decoding.
