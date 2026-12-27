# Verified Clevo DCHU Command Reference — Acer Aspire A715-59G

> **Phase 0 Hardware Verification Record**
> **Reference Device:** Acer Aspire A715-59G (i5-13420H, Intel UHD + RTX 3050 6GB Optimus)
> **Control Center Reference:** `CLEVOCO.FnhotkeysandOSD` `7.88.1.0` (`CC40.exe`, `FnKey.exe`, `CC30_BG.exe`, `PCC.exe`, `COUWP.exe`)
> **Native DLL:** `C:\Program Files (x86)\ControlCenter\DCHU\InsydeDCHU.dll` (`x64`, `2,503,032` bytes, `FileVersion: 1.0.0.1`)
> **Bridge Service:** `CCDCHUService` (Automatic, Running) — `InsydeDCHU.dll` read queries succeeded **without UAC elevation** (`Elevated: False`).

---

## 1. Verified Native Exports (`InsydeDCHU.dll`, x64)

Signatures extracted from Clevo managed metadata (`PCC.exe`, `COUWP.exe`, `CC40.exe`, `FnKey.exe`). Calling convention is `Winapi` (Microsoft x64 ABI).

```csharp
// Read-only exports (bound by DchuProbe)
int GetDCHU_Data_Integer(int command, ref int data);
int GetDCHU_Data_Buffer(int command, ref byte buffer); // Caller allocates byte[256]
int ReadAppSettings(int page, int offset, int length, ref byte buffer);

// Write exports (NOT bound by DchuProbe; for Phase 2 InsydeDchuBackend only)
int SetDCHU_Data(int command, byte[] buffer, int length);
int SetDCHU_DataEx(int command, byte[] buffer, int length, ref byte outputBuffer); // outputBuffer: byte[256]
int WriteAppSettings(int page, int offset, int length, ref byte buffer);
```

### `SetWMI` Payload Convention (Verified from `CC40.exe 0x0600000E` & `0x0600000F`)
- **2-arg `SetWMI(int cmd, uint data)`:** calls `SetDCHU_Data(cmd, BitConverter.GetBytes(data), 4)` (4-byte little-endian).
- **3-arg `SetWMI(int cmd, int subCmd, uint data)`:** builds `byte[4] buf = BitConverter.GetBytes(data)`, sets `buf[3] = (byte)subCmd`, then calls `SetDCHU_Data(cmd, buf, 4)`.
- **AppSettings flat address helper (`CC40.exe`):** `0xP00 + offset` maps to `(page = addr >> 8, offset = addr & 0xFF)` (e.g., `0x12E` = `page 1, offset 0x2E`).

---

## 2. Verified Read Commands (Live Hardware Confirmed)

### 2.1 Live EC Telemetry — `GetDCHU_Data_Buffer(0x0C)` (WMI12)
Confirmed live via `DchuProbe status` and `CC40.exe 0x060001AD` / `0x06000918`:

| Byte Offset | Field | Encoding / Formula | Verified Sample (`A715-59G`) |
| :--- | :--- | :--- | :--- |
| `0x02..0x03` | CPU Fan RPM raw | Big-endian `uint16`: `(b[2] << 8) \| b[3]` | `0x03D5` (`981`) → **`2198 RPM`** |
| `0x04..0x05` | GPU Fan RPM raw | Big-endian `uint16`: `(b[4] << 8) \| b[5]` | `0x03F9` (`1017`) → **`2120 RPM`** |
| `0x06..0x07` | Fan 2 RPM raw | Unused on A715-59G (`0x0000`) | `0x0000` |
| `0x10` | CPU Fan Duty | `0..255` → `Math.Round(b[0x10] * 100.0 / 255.0)` | `0x47` → **`28%`** |
| `0x12` | CPU Temp | Unsigned byte (°C) | `0x44` → **`68°C`** |
| `0x13` | GPU Fan Duty | `0..255` → `Math.Round(b[0x13] * 100.0 / 255.0)` | `0x47` → **`28%`** |
| `0x15` | GPU Temp | Unsigned byte (°C) | `0x3A` → **`58°C`** |
| `0x16`, `0x18` | Fan 2 Duty / Temp | Unused on A715-59G (`0x00`) | `0x00` |

**Exact RPM Conversion Formula** (verified from `CC40.exe 0x06000918`):
```csharp
int rpm = raw <= 0 ? 0 : (int)Math.Round((60.0 / (5.56521739130435e-5 * raw)) * 2.0);
// Equivalent to Math.Round(2_156_250.0 / raw)
```

### 2.2 EC State & Fan Curve Table — `GetDCHU_Data_Buffer(0x0D)` (WMI13)
Confirmed live via `DchuProbe watch` + `status` while toggling CC 3.0:

| Byte Offset | Field | Verified Values on Aspire A715-59G |
| :--- | :--- | :--- |
| `0x0E` | Active EC Thermal/Fan State Flag | `0x80` = Quiet, `0x04` = Power Saving (also observed on Fan Custom), `0x02` = Entertainment, `0x08` = Performance (Auto Fan), `0x10` = Max Fan |
| `0x0F` | Keyboard LED Type (`CleDef.Kb_Type`) | `0x06` (`RGBFakeWhile` — single-zone RGB) |
| `0x10..0x17` | CPU 4-point Fan Curve `(tempC, duty255) × 4` | `2D 47`, `3C 80`, `50 A8`, `64 FF` → `45°C/28%`, `60°C/50%`, `80°C/66%`, `100°C/100%` |
| `0x18..0x1F` | GPU 4-point Fan Curve `(tempC, duty255) × 4` | `2D 47`, `3C 94`, `50 A8`, `63 FF` → `45°C/28%`, `60°C/58%`, `80°C/66%`, `99°C/100%` |

### 2.3 Other Verified Read-Only Queries
| API & Command | Observed Return on Aspire A715-59G | Notes |
| :--- | :--- | :--- |
| `GetDCHU_Data_Integer(0x06)` | `0` (off) / `1` (on) | `GetPowerStateForCamera` — USB webcam hardware power state (live verified) |
| `GetDCHU_Data_Integer(0x09)` | `0` (off) / `1` (on) | `GetTouchPadState` — EC touchpad state flag |
| `GetDCHU_Data_Integer(0x10)` | `0x00000893` (`2195`) | Feature capability bitmask (WMI16) |
| `GetDCHU_Data_Buffer(0x11)` | `status=17`, `[0xD2]=0x46` | Custom ID / model config package (WMI17) |
| `GetDCHU_Data_Buffer(0x12)` | `status=18`, 44 non-zero bytes | Hardware/power limit feature package (WMI18) |
| `GetDCHU_Data_Integer(0x46)` | `0x00002100` | `GetAP` — **MUST be called on cold boot & S3/Modern Standby resume** so the EC enables ACPI Fn hotkey notify delivery (`OutLog [207]: Fnkey:WMI_Read cmd=70`) |
| `GetDCHU_Data_Integer(0x60)` | `0x0000021C` | Platform/UV capability flags |
| `GetDCHU_Data_Integer(0x7A)` | `0x70020053` | Extended capability bitmask (WMI122) |

### 2.4 Verified `ReadAppSettings` Offsets (Page Size = `4096` bytes)
Confirmed via live `DchuProbe watch` diffs against CC 3.0 clicks:

| Page | Offset | Size | Meaning | Verified Live Values |
| :---: | :---: | :---: | :--- | :--- |
| `0` | `0x08..0x0A` | 3 | Control Center version (`major, minor, build`) | `07 58 01` = `7.88.1` |
| `1` | `0x01` (mirrored at `0x10`) | 1 | Active Power Mode (`ModeType`) | `0x00`=Quiet, `0x01`=Power Saving, `0x02`=Performance, `0x03`=Entertainment |
| `1` | `0x2E` | 1 | FlexiCharger Battery Charge Mode | `0x00`=Maximum (100%), `0x01`=Recommended (70–80%), `0x02`=Custom |
| `2` | `0x08` | 1 | Keyboard LED Sleep/Enable flag | `0x00` / `0x01` |
| `2` | `0x23` | 1 | Keyboard Backlight Brightness Level | `0..4` (observed `04` → `01`) |
| `2` | `0x50` | 1 | Keyboard Backlight State/Mode flag | `0x00` / `0x01` |
| `2` | `0x51..0x53` | 3 | Keyboard Backlight Color `(G, R, B)` | Observed `FF 00 7F` → `00 7F C8` |
| `4` | `0x05` | 1 | Saved Fan Mode (`SetFanMode`) | Written alongside `SetWMI(0x79, 0x01, mode)` |
| `4` | `0x07` | 1 | Saved Fan Duty Offset (%) | Written alongside `SetWMI(0x79, 0x0E, duty255)` |
| `4` | `0x09` | 1 | Saved Fan Max Toggle (`0`/`1`) | Written alongside `SetWMI(0x79, 0x01, 0x08/0x00)` |
| `4` | `0x10..0x2B` | 28 | Saved Custom Fan Curve (% & °C arrays) | Mirrors `buf:0x0D[0x10..0x1F]` in % (`28,50,66,100%` / `45,60,80,100°C`) |

---

## 3. Verified Write Commands (Extracted from CC 3.0; Live Write Testing in Phase 2)

> **Safety Gate:** Phase 0 strictly executes **read-only** queries. The write payloads below were extracted directly from `CC40.exe` and `FnKey.exe` and matched against live readback diffs. Each write command must be live-tested once in **Phase 2** with Control Center 3.0 kept installed as fallback.

### 3.1 EC Power Mode (`FnKey.exe 0x060003BD`)
- **Command:** `SetDCHU_Data(0x79, [modeByte, 0x00, 0x00, 0x19], 4)`
- **AppSettings Sync:** `WriteAppSettings(page: 1, offset: 0x01, length: 1, [modeByte])`
- **Mode Values:**
  - `0x00` — Quiet (EC `buf:0x0D[0x0E]` → `0x80`)
  - `0x01` — Power Saving (EC `buf:0x0D[0x0E]` → `0x04`)
  - `0x02` — Performance (EC `buf:0x0D[0x0E]` → `0x08`)
  - `0x03` — Entertainment (EC `buf:0x0D[0x0E]` → `0x02`)

### 3.2 Fan Control (`CC40.exe 0x06000137`, `0x06000138`, `0x060001B3`, `0x060001B4`, `0x060001AF`)
- **Set Fan Mode:** `SetDCHU_Data(0x79, [fanMode, 0x00, 0x00, 0x01], 4)`
  - `0x00` — Automatic *(MUST be sent on app exit, crash, suspend, and shutdown per `FanSafetyGuard`)*
  - `0x01` — Maximum *(CC 3.0 also uses `0x08` via `0x06000138` for the Max Fan toggle — confirm `0x01` vs `0x08` in Phase 2)*
  - `0x05` — Custom (Offset/Linear)
  - `0x06` — Custom (EC 4-point Fan Table)
- **Set Fan Duty Offset / Increment (`%`):** `SetDCHU_Data(0x79, [duty255, 0x00, 0x00, 0x0E], 4)` where `duty255 = (byte)Math.Round(255.0 * pct / 100.0)` + `WriteAppSettings(4, 0x07, 1, [(byte)pct])` *(live-verified on Aspire A715-59G: `+25%` in Auto mode ramped GPU fan `3423 → 3885 RPM`, `0%` restored)*.
- **Set EC-Native Custom Fan Curve (`0x0E`):** `SetDCHU_Data(0x0E, byte[256], 256)` (`CC40.exe 0x060001AF` & `0x060001B1`).
  - `buf[0x02..0x05]` = CPU `(t1, duty1Byte, t2, duty2Byte)` where `dutyByte = Math.Round(pct * 2.55)`
  - `buf[0x06..0x09]` = GPU `(t1, duty1Byte, t2, duty2Byte)`
  - `buf[0x0E..0x13]` = CPU 3× big-endian `uint16` slopes: `Math.Round(((d[k+1] - d[k]) / (t[k+1] - t[k])) * 2.55 * 16.0)`
  - `buf[0x14..0x19]` = GPU 3× big-endian `uint16` slopes
  - Follow with `SetDCHU_Data(0x79, [0x06, 0x00, 0x00, 0x01], 4)` to activate custom fan table.

### 3.3 Keyboard Backlight (`CC40.exe 0x06000157`, `0x06000159`, `0x06000046`)
- **Supported on Aspire A715-59G:** Yes (`Kb_Type = 0x06`, single-zone RGB, 4 brightness steps + Off).
- **Set Brightness:** `SetDCHU_Data(0x67, [levelByte, 0x00, 0x00, 0xF4], 4)`
  - Level `0` (Off) = `0x00`, Level `1` = `0x2F`, Level `2` = `0x5F`, Level `3` = `0x8F`, Level `4` (Max) = `0xBF`
- **Set RGB Color:** `SetDCHU_Data(0x67, [G, R, B, zonePrefix], 4)`
  - `zonePrefix`: `0xF0` (Zone 1 / All), `0xF1` (Zone 2), `0xF2` (Zone 3), `0xF3` (Touchpad), `0xF6` (Logo)
  - Note: byte order is `[G, R, B, zonePrefix]`, matching `app:2[0x51..0x53]` (`G, R, B`).
- **LED Boot State (On/Off at laptop boot):** `SetDCHU_Data(0x79, [onOff, 0x00, 0x00, 0x1E], 4)` (`0x00` = Disabled, `0x01` = Enabled) + `WriteAppSettings(2, 0x24, 1, [onOff])` *(decoupled from live brightness `0x67/0xF4`)*.
- **LED Idle Sleep Timer (`CC40.exe 0x06000042` / `0x06000043`):**
  - Disable (Never): `SetDCHU_Data(0x79, [0x00, 0x00, 0x00, 0x18], 4)` + `WriteAppSettings(2, 0x08, 1, [0x00])`
  - Enable (`seconds`): `packed = ((uint)seconds << 8) + 0xFF` → `SetDCHU_Data(0x79, [0xFF, secLo, secHi, 0x18], 4)` + `WriteAppSettings(2, 0x08, 1, [0x01])` + `WriteAppSettings(2, 0x27, 2, BitConverter.GetBytes((ushort)seconds))`

### 3.4 FlexiCharger / Battery Charge Limit (`CC40.exe 0x060005F0`, `0x060005F2`, `0x060005F5`)
- **Supported on Aspire A715-59G:** Yes (confirmed live via `app:1[0x2E]`).
- **Command:** `SetDCHU_DataEx(0x04, [0x1F, enable, startPct, stopPct], 4, ref outBuf[0])` (`outBuf = new byte[256]`)
- **AppSettings Sync:** `WriteAppSettings(page: 1, offset: 0x2E, length: 1, [modeByte])`
- **Verified Presets:**
  - **Maximum (100%):** `enable = 0x00`, `stopPct = 100 (0x64)`, `app:1[0x2E] = 0x00`
  - **Recommended (70%–80% Stationary):** `enable = 0x01`, `startPct = 70 (0x46)`, `stopPct = 80 (0x50)`, `app:1[0x2E] = 0x01`
  - **Custom:** `enable = 0x01`, `startPct`, `stopPct`, `app:1[0x2E] = 0x02`

### 3.5 Hardware Camera Power (`DCHUService.exe ExecuteWMI case "34"` & `OutLog`)
- **Command (`SetCamera`):** `SetDCHU_Data(0x22, [onOff, 0x00, 0x00, 0x00], 4)` (`0x00` = Power Off, `0x01` = Power On)
- **Live Verification on Aspire A715-59G (non-elevated):** Calling `SetDCHU_Data(0x22, [1, 0, 0, 0], 4)` returned `34`, flipped `GetDCHU_Data_Integer(0x06)` from `0 → 1`, and immediately reconnected `Chicony USB2.0 Camera` (`USB\VID_04F2&PID_B729&MI_00`) from `Unknown → OK`. Matches `FnKey.exe` `OutLog` trace (`Arg001^247` → `WMI_Write cmd=34 SetData=1`; `Arg001^246` → `WMI_Write cmd=34 SetData=0`).

---

## 4. Verified Hardware Fn Events (`OutLog` & `ACPI\CLV0001` via `acpibridge1`)

Verified via `DCHUService.exe` IL (`DCHU.DoEventWork`), Windows Event Log `OutLog`, and `DchuProbe events` without UAC elevation:
- **Primary Transport (`OutLog` via `wevtapi.dll` `EvtSubscribe`):** Signed `CCDCHUService` (`DCHUService.exe`) opens `\\?\ACPI#CLV0001#1#{86994c74-ad43-4812-b7e7-0c420b5c5fd7}` once after `Explorer.exe` starts (`dchu^110`) and unconditionally logs every EC notify code to Event Log channel **`OutLog`** as `<Data>Arg001^<decimalCode></Data>`. Subscribing to `OutLog` eliminates the cold-boot race condition where `DCHUService.exe` overwrites another process's `IOCTL_ACPIBIOS_WAIT_EVENT` handle.
- **Fallback Transport (`ACPI\CLV0001` direct IOCTL, only if `CCDCHUService` is absent/disabled):**
  - Device Interface: `\\?\ACPI#CLV0001#1#{86994c74-ad43-4812-b7e7-0c420b5c5fd7}`
  - Wait Event IOCTL: `0x00322404` (`inBuf = 8-byte Win32 manual-reset Event HANDLE`)
  - Get Notify Value IOCTL: `0x00322408` (`inBuf = 4 zero bytes`, `outBuf = 8 bytes`, `uint32` code at offset `0`, idle = `0x00`)
- **Cold-Boot Activation Gate:** After a cold boot without `FnKey.exe`, the EC keeps Fn notifications suppressed (`int:0x01 == 0`) until `GetDCHU_Data_Integer(0x46)` (`GetAP`) is called on startup and resume.

| Notify Code | Physical Key | Hardware / OS Action | App Handler in `ProjectCCCAA7P` |
| :---: | :--- | :--- | :--- |
| `0x95` (`149`) | `Fn + Esc` | Event only (previously opened CC 3.0) | Toggle `PopupWindow` |
| `0xFC` (`252`) | `Fn + F1` | EC requests Touchpad **ON** (Precision Touchpad needs OS toggle) | Idempotent `ToggleTouchpad()` if currently disabled + OSD |
| `0xFD` (`253`) | `Fn + F1` | EC requests Touchpad **OFF** (Precision Touchpad needs OS toggle) | Idempotent `ToggleTouchpad()` if currently enabled + OSD |
| `0xF7` (`247`) | `Fn + F10` | EC requests Camera **ON** | Call `SetDCHU_Data(0x22, [1,0,0,0], 4)` (`SetCamera`) + OSD + UI refresh |
| `0xF6` (`246`) | `Fn + F10` | EC requests Camera **OFF** | Call `SetDCHU_Data(0x22, [0,0,0,0], 4)` (`SetCamera`) + OSD + UI refresh |
| `0x8F` (`143`) | `Fn + 1` | EC toggles Max Fan (`buf:0x0D[0x0E]: 0x02 ↔ 0x10`) | Sync `ActiveFanMode` + OSD only (no double-toggle) |
| `0x83` (`131`) | `Fn + /` | Event only | Cycle KB RGB lighting mode (`Static`/`Breathe`/`Rainbow`/`Ambient`) + OSD |
| `0x9F` (`159`) | `Fn + *` | Event only | Toggle KB backlight On/Off (remembers last level) + OSD |
| `0x81` (`129`) | `Fn + -` | Event only | Step KB brightness down (`4→0`) + OSD |
| `0x82` (`130`) | `Fn + +` | Event only | Step KB brightness up (`0→4`) + OSD |

---

## 5. Open Verification Items for Phase 2
1. **Anti-Wake dGPU Check (Battery / DC):** Confirm that polling `GetDCHU_Data_Buffer(0x0C)` on Battery does **not** wake the RTX 3050 from D3cold sleep, and observe what `buf:0x0C[0x15]` (GPU temp) returns when the dGPU is asleep.
2. **Fan Max (`0x01` vs `0x08`) & Custom Curve (`0x0E`):** Confirm exact live behavior of `SetDCHU_Data(0x79, [0x01|0x08, 0, 0, 0x01], 4)` and finish byte-by-byte verification of `SetDCHU_Data(0x0E, ...)` (`0x060001AF`) before wiring Custom Fan Curve writes.
3. **UAC / Elevation for Writes:** Confirm whether `SetDCHU_Data`, `SetDCHU_DataEx`, and `WriteAppSettings` also work without elevation via `CCDCHUService` or require Administrator privileges.
