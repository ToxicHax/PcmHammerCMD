# PcmHammerCMD — CLI & Named Pipe API Reference (v0.2)

This document specifies how external applications (such as tuning software) launch, detect, connect to, and control **PcmHammerCMD** over Windows Named Pipes to discover interfaces, validate files, identify ECUs, and read/write `.bin` or `.phz` tunes without opening a GUI.

---

## 1. Architecture, Single-Instance Lifecycle & System Tray

### Single-Instance Server (Connect-If-Alive)
- `PcmHammerCMD.exe` enforces a **single running instance** via a named mutex (`Global\PcmHammerCMD_SingleInstance`).
- If a server is **already running** (e.g., left alive after a tuning app crash or kept running between sessions), launching a second `PcmHammerCMD.exe` exits immediately with code `0` without disrupting the active server.
- **Recommended client startup flow:**
  1. Probe `cmd_pcmhammer_control_pipe` with `ping` using a short timeout (e.g., `300–500 ms`).
  2. If it replies `pong|<version>|<busy>`, **connect directly to the existing server**—do not launch a new process.
  3. If the probe times out, launch `PcmHammerCMD.exe --hideconsole --kernel-dir "<path>"`, wait briefly, and connect.
- **Recommended "Restart Server" flow (for recovery from errors or dead pipes):**
  1. Send `shutdown` on `cmd_pcmhammer_control_pipe` (with a short timeout).
  2. Wait up to ~2 seconds for `PcmHammerCMD.exe` to exit (or kill the process if unresponsive).
  3. Relaunch `PcmHammerCMD.exe --hideconsole --kernel-dir "<path>"` and reconnect.

### System Tray Icon
- Even when launched with `--hideconsole`, `PcmHammerCMD.exe` remains visible in the **Windows system tray** (bottom-right notification area) with the PcmHammer icon (`PcmHammerCMD Pipe Server`).
- Right-clicking the tray icon provides:
  - **Show / Hide Console** (also triggered by double-clicking the icon) — lets users inspect live console logs if needed.
  - **Stop CMD PCM Hammer Server** — warns if a read/write is actively in progress, then shuts down the server cleanly.

### Two Named Pipes
| Pipe Name | Full Path | Purpose |
|---|---|---|
| `cmd_pcmhammer_pipe` | `\\.\pipe\cmd_pcmhammer_pipe` | **Main Command Pipe** — sequential commands, progress streaming, live log streaming, and results. Sends `server_handshake` immediately on connect. Auto-restarts on disconnect (up to 64 times). |
| `cmd_pcmhammer_control_pipe` | `\\.\pipe\cmd_pcmhammer_control_pipe` | **Out-of-Band Control Pipe** — always responsive even while a flash read/write is running on the main pipe. Handles single-line `ping`, `cancel`, and `shutdown` requests (no handshake required). |

> **Kernel files requirement:** `Kernel-*.bin` and `Loader-*.bin` must be in the same directory as `PcmHammerCMD.exe`, passed via `--kernel-dir <path>`, or configured at runtime via `set_kernel_dir|<path>`.

---

## 2. Command-Line Arguments (Startup)

```text
PcmHammerCMD.exe [options]
```

| Flag | Argument | Description |
|---|---|---|
| `--hideconsole` | *(none)* | Hides the console window at startup (system tray icon remains visible). |
| `--kernel-dir` | `<path>` | Directory containing `Kernel-*.bin` / `Loader-*.bin` files. Defaults to the executable's directory. |
| `--force-pcm` | `<PcmType>` | Sets a session-wide forced PCM type (e.g. `P59`, `P01`, `E38`) instead of auto-detecting from OSID. |
| `--disable-4x` | *(none)* | Keeps VPW at standard (1X) speed instead of switching to 4X. |
| `--force` | *(none)* | Enables `ForceWriteAllSectors` (erases & rewrites all in-scope sectors even if CRCs match). |
| `--dcat` | `<category>` | Sets and saves device category (`Serial`, `J2534`, `Bluetooth`, `None`). |
| `--dtype` | `<type>` | Sets and saves device type (e.g. `OBDX Pro`, `ObdLink or AllPro`, or J2534 DLL name). |
| `--dcom` | `<port>` | Sets and saves serial COM port (e.g. `COM3`). |
| `--dlist` | *(none)* | Prints all available device categories, serial device types, J2534 DLLs, and COM ports. |
| `--cmdversion` | *(none)* | Prints the `PcmHammerCMD` build version. |
| `--debug` | *(none)* | Enables verbose debug logging to console output. |
| `--help` | *(none)* | Prints CLI help. |

---

## 3. Out-of-Band Control Pipe (`cmd_pcmhammer_control_pipe`)

Connect with `NamedPipeClientStream(".", "cmd_pcmhammer_control_pipe", PipeDirection.InOut)`, write one line, read one line, and close. **No handshake is sent on the control pipe.**

| Request | Response | Description |
|---|---|---|
| `ping` | `pong\|<version>\|<busy>` | Checks if a server is alive and whether an ECU operation is currently running (`True`/`False`). |
| `cancel` | `cancel\|True` or `cancel\|False\|No active operation` | Requests immediate cooperative cancellation of the currently running read/write/identify operation. |
| `shutdown` | `shutdown\|True` | Cancels any active operation, removes the tray icon, and exits `PcmHammerCMD.exe` cleanly. |

---

## 4. Main Pipe Protocol (`cmd_pcmhammer_pipe`)

1. Connect to `cmd_pcmhammer_pipe` (`PipeDirection.InOut`).
2. Read the first line and verify it equals `server_handshake`.
3. Send `<command>` or `<command>|<payload>`.
4. Read response lines until the final completion/result line arrives.
   - All error strings are sanitized (newlines → spaces, `|` → `/`) so single-line framing never breaks.
   - If another operation is already running, commands return `error_alreadybusy`.
   - If live log streaming is enabled (`set_log_stream|True`), `log|<timestamp>|<message>` lines may arrive before the final result line.

---

## 5. Main Pipe Command Reference

### 5.1 Device Discovery & Selection

#### `get_devices`
- **Request:** `get_devices`
- **Response:** `device_list|<categories>|<serial_types>|<j2534_devices>|<com_ports>`
  *(If no J2534 DLLs are installed, the J2534 segment is omitted.)*

#### `set_current_device`
- **Request:** `set_current_device|<category>,<type>,<port>`
  - Serial example: `set_current_device|Serial,OBDX Pro,COM5`
  - J2534 example: `set_current_device|J2534,MongoosePro GM II,`
- **Response:** `set_current_device|True` or `set_current_device|False`

#### `test_current_device`
- **Request:** `test_current_device`
- **Response:**
  - `status_device|True`
  - `status_device|False|<error_detail>`

---

### 5.2 PCM Type, Configuration & Diagnostics

#### `get_pcm_types`
- **Request:** `get_pcm_types`
- **Response:** `pcm_types|Undefined,P01,P59,P04_Early,P04,P05,P05b,P05c,P08,P10,P11,P12,P12b,E38,E39,E39a,E78,E92,E98,E54,E60,BlackBox`

#### `set_pcm_type`
Sets a session-wide forced `PcmType` (essential for custom OS `.bin` files that aren't auto-detected by OSID). Pass `Undefined` / `auto` / `none` to re-enable auto-detection.
- **Request:** `set_pcm_type|<PcmType>` (e.g. `set_pcm_type|P59`)
- **Response:** `set_pcm_type|True|P59` or `set_pcm_type|False|<error_detail>`

#### `set_4x`
Enables or disables VPW 4X high-speed transfer mode.
- **Request:** `set_4x|True` or `set_4x|False`
- **Response:** `set_4x|True|Enabled` or `set_4x|True|Disabled`

#### `set_force_write`
Enables or disables `RuntimeSettings.ForceWriteAllSectors` (forces rewriting all sectors even if CRCs already match).
- **Request:** `set_force_write|True` or `set_force_write|False`
- **Response:** `set_force_write|True|Enabled` or `set_force_write|True|Disabled`

#### `set_kernel_dir`
Sets (or queries, if empty) the directory containing `Kernel-*.bin` / `Loader-*.bin`.
- **Request:** `set_kernel_dir|<directory_path>`
- **Response:** `set_kernel_dir|True|<full_path>` or `set_kernel_dir|False|<error_detail>`

#### `set_log_stream`
Opt-in real-time log streaming over the main pipe during active operations. Default is `False`.
- **Request:** `set_log_stream|True` or `set_log_stream|False`
- **Response:** `set_log_stream|True|Enabled` or `set_log_stream|True|Disabled`
- **Streamed frames (when enabled):**
  ```text
  log|<hh:mm:ss:fff>|<sanitized_message>
  ```

#### `get_last_error`
- **Request:** `get_last_error`
- **Response:** `last_error|<error_detail>`

---

### 5.3 ECU Identification

#### `identify_pcm` *(Recommended — Unified VPW + CAN)*
Uses upstream `Vehicle.ReadIdentity` to auto-detect VPW or CAN and return full identification lines.
- **Request:** `identify_pcm`
- **Response:**
  - `status_identify_pcm|True|<line1>;;<line2>;;<line3>...`
  - `status_identify_pcm|False|<error_detail>`

#### `read_properties` *(Legacy VPW structured query, 20s timeout)*
- **Request:** `read_properties`
- **Response:**
  - `status_read_properties|<VIN>|<OSID>|<CalID>|<HwID>|<Serial>|<BCC>|<MEC>|<Voltage>`
  - `status_read_properties|FAIL|<error_detail>`
  - `status_read_properties|timedout`

---

### 5.4 Offline File Validation & Checksum Bypass

#### `validate_file`
Validates a `.bin` or `.phz` file's structure and checksums **offline** (no hardware device required). Always enforces strict checksum verification regardless of any bypass flags.
- **Request:**
  ```text
  validate_file|path=<file_path>
  validate_file|path=<file_path>;<PcmType>
  ```
- **Response:**
  - `validate_file|True|<DetectedPcmType>|<OSID>`
  - `validate_file|False|<error_detail>`

#### `bypass_checksums_once`
Arms a **one-shot** checksum bypass for the **next write only** (`write_pcm` or `recovery_write`). Automatically resets to `False` immediately after that write completes or fails so it can never remain armed across writes.
- **Request:** `bypass_checksums_once`
- **Response:** `bypass_checksums_once|True|Checksum validation will be bypassed for the NEXT write only`

> **Recommended Tuning App Checksum-Bypass UX Flow:**
> 1. Before writing, call `validate_file|path=<file>;<PcmType>`.
> 2. If it returns `validate_file|True|...`, proceed normally with `write_pcm`.
> 3. If it returns `validate_file|False|<reason>`:
>    - If the user has **"Ignore Checksum (WARNING: WILL USUALLY BRICK)"** disabled, show `<reason>` and abort.
>    - If enabled, prompt the user to confirm they want to bypass checksums for this write.
>    - If confirmed, send `write_pcm|path=<file>;<WriteType>;<BinVIN>;<PcmType>;ignore_checksums` (or call `bypass_checksums_once` right before `write_pcm`).

---

### 5.5 Reading & Writing Flash Memory

#### `read_entire`
- **Request:**
  ```text
  read_entire|path=<file_path>
  read_entire|path=<file_path>;<PcmType>
  ```
- **Progress frames (every ~2s):**
  ```text
  status_read_entire|<activity>|<percent>|<retries>|<time_remaining>|<transfer_speed>
  ```
- **Completion frame:**
  ```text
  status_read_entire|completed_success
  status_read_entire|completed_fail|<error_detail>
  ```

#### `write_pcm`
- **Request:**
  ```text
  write_pcm|path=<file_path>;<WriteType>[;<BinVIN>[;<PcmType>[;ignore_checksums]]]
  ```
  - **`<WriteType>`** (case-insensitive): `Full`, `Calibration`, `Parameters`, `OsPlusCalibrationPlusBoot`, `TestWrite`, `Compare`.
  - **`<BinVIN>`** *(optional)*: Enables VIN Guard. Checks `<BinVIN>` against every VIN listed in `vinguard.txt` (next to `PcmHammerCMD.exe`, auto-created with `1MTPL00S00X000067` if missing) and against the live ECU VIN, returning `status_write_entire|VIN_MISMATCH <ecuVin>` if blocked or mismatched. Leave empty (`;;P59`) to skip VIN Guard.
  - **`<PcmType>`** *(optional)*: Forces PCM type for this write (e.g. `P59` for custom OS `.bin`s).
  - **`ignore_checksums`** *(optional 5th segment)*: Temporarily disables checksum validation for **this write only** (auto-resets to `False` in `finally`).
- **Examples:**
  ```text
  write_pcm|path=C:\Tunes\custom_p59.bin;Calibration;1G1YY22G965100001;P59
  write_pcm|path=C:\Tunes\custom_p59.bin;Full;;P59;ignore_checksums
  ```
- **Progress frames (every ~2s):**
  ```text
  status_write_entire|<activity>|<percent>|<retries>|<time_remaining>|<transfer_speed>
  ```
- **Completion frame:**
  ```text
  status_write_entire|completed_success
  status_write_entire|completed_fail|<error_detail>
  status_write_entire|VIN_MISMATCH <ecuVin>
  ```

#### `recovery_read`
Reads a PCM stuck in boot loader / recovery mode (`ReadManager.RecoveryRead`). Requires an explicit `<PcmType>`.
- **Request:** `recovery_read|path=<file_path>;<PcmType>`
- **Progress & Completion:** Same `status_read_entire|...` frames as `read_entire`.

#### `recovery_write`
Writes a PCM stuck in boot loader / recovery mode (`WriteManager.RecoveryWrite`). Requires an explicit `<PcmType>`.
- **Request:** `recovery_write|path=<file_path>;<WriteType>;<PcmType>[;ignore_checksums]`
- **Progress & Completion:** Same `status_write_entire|...` frames as `write_pcm`.

#### `block_vin`
Registers a VIN in `vinguard.txt` (located next to `PcmHammerCMD.exe`, one VIN per line; auto-created with `1MTPL00S00X000067` if missing) so any `write_pcm` carrying that `<BinVIN>` is blocked.
- **Request:** `block_vin|<VIN>`
- **Response:** `block_vin|True|<VIN>` or `block_vin|False|<error_detail>`

#### `ping`, `cancel`, `shutdown`, `quit`
- `ping` → `pong|<version>|<busy>`
- `cancel` → `cancel|True` / `cancel|False|No active operation`
- `shutdown` → `shutdown|True` (stops the server process)
- `quit` → disconnects the current client session (server stays alive and waits for next connection)

---

## 6. C# Client Integration Example (Connect-If-Alive + Cancel + Checksum Bypass)

```csharp
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading.Tasks;

public class PcmHammerClient : IDisposable
{
    private const string MainPipe = "cmd_pcmhammer_pipe";
    private const string ControlPipe = "cmd_pcmhammer_control_pipe";

    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;

    /// <summary>
    /// Checks if a server is already alive via the control pipe before launching a new one.
    /// </summary>
    public async Task ConnectOrStartAsync(string exePath, string kernelDir)
    {
        if (!await IsServerAliveAsync())
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--hideconsole --kernel-dir \"{kernelDir}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }

        _pipe = new NamedPipeClientStream(".", MainPipe, PipeDirection.InOut);
        await _pipe.ConnectAsync(10000);

        _reader = new StreamReader(_pipe);
        _writer = new StreamWriter(_pipe) { AutoFlush = true };

        string? handshake = await _reader.ReadLineAsync();
        if (handshake != "server_handshake")
            throw new InvalidOperationException($"Unexpected handshake: {handshake}");
    }

    public static async Task<string?> SendControlCommandAsync(string command, int timeoutMs = 500)
    {
        try
        {
            using var ctrl = new NamedPipeClientStream(".", ControlPipe, PipeDirection.InOut);
            await ctrl.ConnectAsync(timeoutMs);
            using var writer = new StreamWriter(ctrl) { AutoFlush = true };
            using var reader = new StreamReader(ctrl);
            await writer.WriteLineAsync(command);
            return await reader.ReadLineAsync();
        }
        catch
        {
            return null;
        }
    }

    public static async Task<bool> IsServerAliveAsync()
    {
        string? reply = await SendControlCommandAsync("ping", timeoutMs: 400);
        return reply != null && reply.StartsWith("pong|");
    }

    /// <summary>Cancels an in-progress read or write immediately via the control pipe.</summary>
    public static Task<string?> CancelActiveOperationAsync() =>
        SendControlCommandAsync("cancel", timeoutMs: 1000);

    /// <summary>Cleanly shuts down the server (useful for a "Restart Server" button).</summary>
    public static Task<string?> ShutdownServerAsync() =>
        SendControlCommandAsync("shutdown", timeoutMs: 1000);

    public async Task<string> SendCommandAsync(
        string command,
        Action<string>? onProgress = null,
        Action<string>? onLog = null)
    {
        await _writer!.WriteLineAsync(command);

        while (true)
        {
            string? line = await _reader!.ReadLineAsync();
            if (line == null)
                throw new IOException("Pipe closed unexpectedly.");

            if (line.StartsWith("log|"))
            {
                onLog?.Invoke(line);
                continue;
            }

            if ((line.StartsWith("status_write_entire|") || line.StartsWith("status_read_entire|"))
                && !line.Contains("|completed_success")
                && !line.Contains("|completed_fail")
                && !line.Contains("|VIN_MISMATCH"))
            {
                onProgress?.Invoke(line);
                continue;
            }

            return line;
        }
    }

    public void Dispose()
    {
        try { _writer?.WriteLine("quit"); } catch { }
        _writer?.Dispose();
        _reader?.Dispose();
        _pipe?.Dispose();
    }
}
```
