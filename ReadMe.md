# PcmHammerCMD

**A headless Command-Line & Named Pipe API wrapper for [PcmHammer](https://github.com/PcmHammer/PcmHammer).**

`PcmHammerCMD` lets tuning software, automation scripts, and custom tools read, identify, validate, and flash GM PCMs/ECMs **behind the scenes** over a Windows Named Pipe—without ever opening a GUI window.

> **Note:** Built as a standalone console project (`Apps/UI/PcmHammerCMD`) on top of upstream `PcmLibrary` & `PcmLibraryWindowsApi`, supporting GM VPW & CAN PCMs (P01, P04, P05, P08, P10, P12, P59, BlackBox, E38, E39, E54, E60, E78, E92, E98, etc.).

---

## Key Features

- **Background Named Pipe Server** — Communicates over `\\.\pipe\cmd_pcmhammer_pipe` with line-delimited commands, 2-second progress frames, and detailed error reporting.
- **Out-of-Band Control Pipe** — Separate `\\.\pipe\cmd_pcmhammer_control_pipe` stays responsive during active flashes for instant `ping`, `cancel`, and `shutdown`.
- **Single-Instance & System Tray Icon** — Enforces one running server instance and stays accessible in the Windows system tray (**Show / Hide Console** & **Stop CMD PCM Hammer Server**) even when launched with `--hideconsole`.
- **Custom OS / Forced PCM Type** — Override auto-detection (`--force-pcm P59`, `set_pcm_type|P59`, or per-command) for custom OS `.bin` files.
- **VIN Guard (`vinguard.txt`)** — Pre-flash safety check against a customizable blocklist (`vinguard.txt` next to the `.exe`, auto-seeded with `1MTPL00S00X000067`) plus live ECU VIN mismatch protection (`VIN_MISMATCH <ecuVin>`).
- **Offline File Validation & One-Shot Checksum Bypass** — Pre-validate `.bin`/`.phz` files offline via `validate_file`, with an explicit opt-in, auto-resetting bypass (`ignore_checksums` / `bypass_checksums_once`) for advanced users.
- **Recovery Mode & Live Log Streaming** — Supports `recovery_read`, `recovery_write`, unified VPW+CAN `identify_pcm`, and optional real-time `log|...` streaming.

---

## Quick Start

### 1. Launch in Background (for Tuning Software)
```powershell
PcmHammerCMD.exe --hideconsole --kernel-dir "C:\Path\To\Kernels"
```
`PcmHammerCMD` starts the pipe servers and places an icon in the Windows system tray. If a server is already running, your app can `ping` the control pipe and connect directly without launching a new instance.

### 2. Interactive CLI Example
```powershell
# List available device categories, serial types, J2534 DLLs, and COM ports
PcmHammerCMD.exe --dlist

# Configure your interface
PcmHammerCMD.exe --dcat Serial --dtype "OBDX Pro" --dcom COM5
```

![PcmHammerCMD Console Preview](screenshots/screenshot_0.png)

### 3. Pipe Session Showcase
```text
<-- server_handshake
--> set_current_device|Serial,OBDX Pro,COM5
<-- set_current_device|True

--> test_current_device
<-- status_device|True

--> validate_file|path=C:\Tunes\custom_p59.bin;P59
<-- validate_file|True|P59|12587603

--> write_pcm|path=C:\Tunes\custom_p59.bin;Calibration;1G1YY22G965100001;P59
<-- status_write_entire|Writing 0x010000|24%|0|00:00:38|14.20 Kbps
<-- status_write_entire|Writing 0x020000|61%|0|00:00:19|14.50 Kbps
<-- status_write_entire|completed_success

--> quit
```

---

## Command Reference

### CLI Startup Flags
| Flag | Description |
|---|---|
| `--hideconsole` | Hides the console window at startup (system tray icon remains visible). |
| `--kernel-dir <path>` | Directory containing `Kernel-*.bin` / `Loader-*.bin` files. |
| `--force-pcm <PcmType>` | Forces a PCM profile (e.g. `P59`, `P01`, `E38`) instead of OSID auto-detection. |
| `--disable-4x` | Keeps VPW at standard 1X speed. |
| `--force` | Rewrites all in-scope flash sectors even if CRCs already match. |
| `--dcat <category>` | Sets device category (`Serial`, `J2534`, `Bluetooth`, `None`). |
| `--dtype <type>` | Sets device type (e.g. `OBDX Pro`, `ObdLink or AllPro`, or J2534 DLL name). |
| `--dcom <port>` | Sets serial COM port (e.g. `COM3`). |
| `--dlist` | Lists all available device categories, types, J2534 DLLs, and COM ports. |
| `--cmdversion` | Displays the `PcmHammerCMD` build version. |
| `--debug` | Enables verbose debug logging. |

### Main Pipe Commands (`\\.\pipe\cmd_pcmhammer_pipe`)
| Command | Payload Format | Description |
|---|---|---|
| `get_devices` | *(none)* | Lists categories, serial types, J2534 DLLs, and COM ports. |
| `set_current_device` | `<cat>,<type>,<port>` | Selects and saves the active hardware interface. |
| `test_current_device` | *(none)* | Opens and initializes the selected interface (`status_device\|True/False`). |
| `get_pcm_types` | *(none)* | Returns all supported `PcmType` enum names. |
| `set_pcm_type` | `<PcmType>` | Sets session-wide forced `PcmType` (`Undefined` for auto-detect). |
| `identify_pcm` | *(none)* | Unified VPW + CAN ECU identification (`Vehicle.ReadIdentity`). |
| `read_properties` | *(none)* | Legacy VPW property query (VIN, OSID, CalID, HwID, Serial, BCC, MEC, Voltage). |
| `validate_file` | `path=<file>[;<PcmType>]` | Offline `.bin`/`.phz` structure & checksum validation. |
| `bypass_checksums_once` | *(none)* | Arms a one-shot checksum bypass for the **next write only**. |
| `read_entire` | `path=<file>[;<PcmType>]` | Reads full flash to `.bin`/`.phz` with live progress frames. |
| `write_pcm` | `path=<file>;<WriteType>[;<BinVIN>[;<PcmType>[;ignore_checksums]]]` | Flashes a `.bin`/`.phz` (`Full`, `Calibration`, `Parameters`, `OsPlusCalibrationPlusBoot`, `TestWrite`, `Compare`). |
| `recovery_read` | `path=<file>;<PcmType>` | Recovery read for a PCM in boot loader mode. |
| `recovery_write` | `path=<file>;<WriteType>;<PcmType>[;ignore_checksums]` | Recovery write for a PCM in boot loader mode. |
| `set_4x` | `True` \| `False` | Toggles VPW 4X high-speed mode. |
| `set_force_write` | `True` \| `False` | Toggles `ForceWriteAllSectors`. |
| `set_kernel_dir` | `<directory_path>` | Sets the kernel `.bin` directory at runtime. |
| `set_log_stream` | `True` \| `False` | Enables real-time `log\|<timestamp>\|<msg>` frames over the pipe. |
| `block_vin` | `<VIN>` | Adds a VIN to `vinguard.txt` so writes with that VIN are blocked. |
| `get_last_error` | *(none)* | Returns the last recorded error detail. |
| `quit` | *(none)* | Disconnects the client session (server stays alive). |

### Control Pipe Commands (`\\.\pipe\cmd_pcmhammer_control_pipe`)
| Command | Response | Description |
|---|---|---|
| `ping` | `pong\|<version>\|<busy>` | Checks if a server is already alive and whether an operation is running. |
| `cancel` | `cancel\|True` / `cancel\|False\|...` | Immediately cancels an active read/write/identify operation. |
| `shutdown` | `shutdown\|True` | Cleanly stops the background server and removes the tray icon. |

---

## Full Integration Documentation & Links

- **Complete API & C# Client Integration Guide:** [Docs/PcmHammerCMD-API.md](Docs/PcmHammerCMD-API.md)
- **Releases:** [PcmHammerCMD Releases](https://github.com/ToxicHax/PcmHammerCMD/releases)
- **Wiki:** [PcmHammerCMD Wiki](https://github.com/ToxicHax/PcmHammerCMD/wiki)
- **Upstream Project:** [PcmHammer on GitHub](https://github.com/PcmHammer/PcmHammer)
