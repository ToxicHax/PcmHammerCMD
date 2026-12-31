using PcmHacking;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CMDVersion
{
    public class CMD_MainNoForm : ILogger, IPipeCallback, IDisposable
    {
        public string CMD_BUILD_VERSION = "0.2";

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        private const int SW_HIDE = 0;
        private const int SW_SHOW = 5;

        private static readonly object pipeWriteLock = new object();

        public string? PATH_SAVE_PCM_IMAGE { get; set; }
        public string? DEVICE_TYPE { get; private set; }
        public string? DEVICE_CAT { get; private set; }
        public string? DEVICE_COM_PORT { get; private set; }
        public string STATUS_ACTIVITY { get; private set; } = string.Empty;
        public string STATUS_TIME_REMAINING { get; private set; } = string.Empty;
        public string STATUS_PERCENT_DONE { get; private set; } = string.Empty;
        public string STATUS_RETRIES { get; private set; } = string.Empty;
        public string STATUS_TRANSFER_SPEED { get; private set; } = string.Empty;
        public string STATUS_PCM_PROPS { get; private set; } = string.Empty;

        public string? LAST_CONSOLE_INPUT = null;

        /// <summary>
        /// Set to true to use in-development PCMs that may not be fully supported yet, e.g. P05.
        /// </summary>
        public bool BYPASS_INDEV_PCM_SUPPORT = false;

        /// <summary>
        /// If the OS ID cannot be read from the PCM, fall back to this OS ID.
        /// </summary>
        public uint FALLBACK_OPERATING_SYSTEM_ID = 0;

        public bool SHOW_DEBUG_MESSAGES = false;
        public bool HIDE_CONSOLE_WINDOW = false;
        public bool STREAM_LOGS_OVER_PIPE = false;
        public bool? ENABLE_4X_OVERRIDE = null;

        public string KernelDirectory { get; set; } = AppDomain.CurrentDomain.BaseDirectory;
        public PcmType FORCED_PCM_TYPE { get; set; } = PcmType.Undefined;

        private string lastOperationError = string.Empty;
        private string lastUserMessage = string.Empty;
        private bool bypassChecksumsNextWrite = false;

        public Dictionary<string, CMD_PipeCommand> pipe_commands = new Dictionary<string, CMD_PipeCommand>();
        private MemoryStream? read_memoryStream;

        private readonly string command_desc_readentire = "path=<file_path>[;<pcm_type>]\n-> Reads the PCM to the provided file path (optional PcmType override e.g. P59),\nexample: read_entire path=C:\\Users\\-USERNAME-\\CMDHammer\\output.bin;P59";
        private readonly string command_desc_readprops = "Reads VPW OS ID, VIN, CalID, etc.";
        private readonly string command_desc_identify = "Unified VPW + CAN PCM identification via Vehicle.ReadIdentity.";
        private readonly string command_desc_writeentire = "path=<file_path>;<write_type>[;<bin_vin>[;<pcm_type>[;ignore_checksums]]]\n-> Writes a bin/phz to the PCM (optional VIN guard, PcmType override, and one-shot checksum bypass),\nexample: write_pcm path=C:\\Users\\-USERNAME-\\CMDHammer\\modded.bin;Full;;P59";
        private readonly string command_desc_recoveryread = "path=<file_path>;<pcm_type>\n-> Recovery read for a PCM stuck in boot loader mode.";
        private readonly string command_desc_recoverywrite = "path=<file_path>;<write_type>;<pcm_type>[;ignore_checksums]\n-> Recovery write for a PCM stuck in boot loader mode.";
        private readonly string command_desc_validatefile = "path=<file_path>[;<pcm_type>]\n-> Offline validation of a .bin/.phz file and its checksums (no device required).";
        private readonly string command_desc_bypasschecksum = "Arms a one-shot checksum bypass for the NEXT write only (WARNING: WILL USUALLY BRICK).";
        private readonly string command_desc_getdevices = "\n-> Returns a list of device categories, types and com ports available.\nReturns device_list|category0,category1...|type0,type1,type2...|j2534_0,j2534_1...|com0,com1,com2...";
        private readonly string command_desc_setcurrdevice = "<device_cat>,<device_type>,<device_port>\n-> Expects a device category, type and com port, sets and saves it.";
        private readonly string command_desc_testcurrdevice = "\n-> Checks if the current selected device is alive";
        private readonly string command_desc_setpcmtype = "<pcm_type>\n-> Sets a session-wide forced PCM type (e.g. P59, P01, E38, or Undefined for auto-detect).";
        private readonly string command_desc_getpcmtypes = "\n-> Returns a comma-separated list of all valid PcmType names.";
        private readonly string command_desc_getlasterror = "\n-> Returns the last error or status detail recorded by the server.";
        private readonly string command_desc_set4x = "<True|False>\n-> Enables or disables VPW 4X high-speed mode.";
        private readonly string command_desc_setforcewrite = "<True|False>\n-> Enables or disables ForceWriteAllSectors.";
        private readonly string command_desc_setkerneldir = "<directory_path>\n-> Sets the directory used to load Kernel-*.bin / Loader-*.bin files.";
        private readonly string command_desc_setlogstream = "<True|False>\n-> Enables or disables real-time log|<timestamp>|<msg> streaming over the pipe.";
        private readonly string command_desc_ping = "\n-> Returns pong|<version>|<busy>.";
        private readonly string command_desc_cancel = "\n-> Cancels the currently running read/write operation.";
        private readonly string command_desc_shutdown = "\n-> Stops the PcmHammerCMD server cleanly.";
        private readonly string command_desc_blockvin = "<vin>\n-> Adds a VIN to vinguard.txt so writes containing that VIN are blocked.";

        private const string DefaultBlockedVin = "1MTPL00S00X000067";
        private string VinGuardFilePath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "vinguard.txt");

        public List<string> DeviceTypeList { get; private set; }
        public string? CURRENT_VALID_DEVICE { get; private set; }

        private Vehicle? vehicle;
        private bool deviceConfigDirty = true;
        private CancellationTokenSource? cancellationTokenSource;
        private readonly CancellationTokenSource serverShutdownCts = new CancellationTokenSource();
        private CMD_ControlPipeServer? controlPipeServer;
        private CMD_TrayIcon? trayIcon;
        private StreamWriter? activePipeWriter;
        private int activeOperation = 0;

        private bool IsWorkerBusy => Volatile.Read(ref activeOperation) != 0;

        public CMD_MainNoForm()
        {
            DeviceCatalog.J2534Available = true;
            DeviceCatalog.Use = DeviceUse.Flashing;

            DeviceConfiguration.Settings.PropertyChanged += OnSettingsChanged;
            DeviceConfiguration.Settings.Reload();
            SyncDeviceSettingsFromConfiguration();

            RegisterPipeCommand("read_entire", command_desc_readentire, command_Read_EntireAsync);
            RegisterPipeCommand("read_properties", command_desc_readprops, command_Read_PropertiesAsync);
            RegisterPipeCommand("identify_pcm", command_desc_identify, command_IdentifyPcmAsync);
            RegisterPipeCommand("write_pcm", command_desc_writeentire, command_Write_EntireAsync);
            RegisterPipeCommand("recovery_read", command_desc_recoveryread, command_RecoveryReadAsync);
            RegisterPipeCommand("recovery_write", command_desc_recoverywrite, command_RecoveryWriteAsync);
            RegisterPipeCommand("validate_file", command_desc_validatefile, command_ValidateFileAsync);
            RegisterPipeCommand("bypass_checksums_once", command_desc_bypasschecksum, command_BypassChecksumsOnceAsync);
            RegisterPipeCommand("get_devices", command_desc_getdevices, command_GetDevicesAsync);
            RegisterPipeCommand("set_current_device", command_desc_setcurrdevice, command_SetCurrentDeviceAsync);
            RegisterPipeCommand("test_current_device", command_desc_testcurrdevice, command_TestCurrentDeviceAsync);
            RegisterPipeCommand("set_pcm_type", command_desc_setpcmtype, command_SetPcmTypeAsync);
            RegisterPipeCommand("get_pcm_types", command_desc_getpcmtypes, command_GetPcmTypesAsync);
            RegisterPipeCommand("get_last_error", command_desc_getlasterror, command_GetLastErrorAsync);
            RegisterPipeCommand("set_4x", command_desc_set4x, command_Set4xAsync);
            RegisterPipeCommand("set_force_write", command_desc_setforcewrite, command_SetForceWriteAsync);
            RegisterPipeCommand("set_kernel_dir", command_desc_setkerneldir, command_SetKernelDirAsync);
            RegisterPipeCommand("set_log_stream", command_desc_setlogstream, command_SetLogStreamAsync);
            RegisterPipeCommand("ping", command_desc_ping, command_PingAsync);
            RegisterPipeCommand("cancel", command_desc_cancel, command_CancelAsync);
            RegisterPipeCommand("shutdown", command_desc_shutdown, command_ShutdownAsync);
            RegisterPipeCommand("block_vin", command_desc_blockvin, command_BlockVinAsync);

            EnsureVinGuardFileExists();

            DeviceTypeList = new List<string>();
            foreach (DeviceDescriptor descriptor in DeviceCatalog.OfferedDevices)
            {
                DeviceTypeList.Add(descriptor.Key);
            }
            if (!DeviceTypeList.Contains(MockDevice.DeviceType))
            {
                DeviceTypeList.Add(MockDevice.DeviceType);
            }

            AppDomain.CurrentDomain.ProcessExit += (s, e) =>
            {
                DisposeVehicle();
                trayIcon?.Dispose();
            };
        }

        public static void WritePipeLineSafe(StreamWriter writer, string message)
        {
            lock (pipeWriteLock)
            {
                writer.WriteLine(message);
                writer.Flush();
            }
        }

        public void Run()
        {
            ListAvailableCommands();

            AddLineBreakMessage("CMD PcmHammer version " + CMD_BUILD_VERSION, ConsoleColor.Cyan, ConsoleColor.Black);

            // Start system tray icon so user can always see/stop the background server.
            trayIcon = new CMD_TrayIcon(ToggleConsoleVisibility, RequestServerShutdown, () => IsWorkerBusy);
            trayIcon.Start();

            // Start out-of-band control pipe (ping / cancel / shutdown).
            controlPipeServer = new CMD_ControlPipeServer(HandleControlPipeCommand);
            controlPipeServer.Start();

            // Start main command pipe server.
            Task<CMD_PipeServer> task = Task.Run(() => new CMD_PipeServer(this, serverShutdownCts.Token));

            MainNoForm_Init();

            if (HIDE_CONSOLE_WINDOW)
            {
                SetConsoleVisible(false);
            }
            else
            {
                Task.Run(() =>
                {
                    DoConsoleInput();
                    if (!serverShutdownCts.IsCancellationRequested)
                    {
                        AddUserMessage("Server is still running, WARNING: forcefully closing this window could cause damages to any PCM's currently being written to.");
                        DoConsoleInput();
                    }
                    RequestServerShutdown();
                });
            }

            // Wait until pipe server finishes or shutdown is requested.
            try
            {
                task.Wait(serverShutdownCts.Token);
            }
            catch (OperationCanceledException)
            {
                // Clean shutdown requested via tray icon or control pipe.
            }
        }

        private void SetConsoleVisible(bool visible)
        {
            var handle = GetConsoleWindow();
            if (handle != IntPtr.Zero)
            {
                ShowWindow(handle, visible ? SW_SHOW : SW_HIDE);
            }
        }

        private void ToggleConsoleVisibility()
        {
            var handle = GetConsoleWindow();
            if (handle != IntPtr.Zero)
            {
                bool visible = IsWindowVisible(handle);
                ShowWindow(handle, visible ? SW_HIDE : SW_SHOW);
            }
        }

        private string HandleControlPipeCommand(string commandLine)
        {
            string cmd = commandLine.Trim().ToLowerInvariant();
            switch (cmd)
            {
                case "ping":
                    return $"pong|{CMD_BUILD_VERSION}|{IsWorkerBusy}";
                case "cancel":
                    return RequestCancelActiveOperation();
                case "shutdown":
                    Task.Run(() =>
                    {
                        Thread.Sleep(50);
                        RequestServerShutdown();
                    });
                    return "shutdown|True";
                default:
                    return $"control_error|Unknown control command '{SanitizePipeField(commandLine)}'";
            }
        }

        private string RequestCancelActiveOperation()
        {
            var cts = this.cancellationTokenSource;
            if (cts != null && !cts.IsCancellationRequested)
            {
                try
                {
                    cts.Cancel();
                    AddUserMessage("Cancellation requested.");
                    return "cancel|True";
                }
                catch (ObjectDisposedException)
                {
                }
            }

            return "cancel|False|No active operation";
        }

        private void RequestServerShutdown()
        {
            if (serverShutdownCts.IsCancellationRequested)
            {
                return;
            }

            AddUserMessage("Shutting down PcmHammerCMD server...");
            try { cancellationTokenSource?.Cancel(); } catch { }
            try { serverShutdownCts.Cancel(); } catch { }
            controlPipeServer?.Stop();
            DisposeVehicle();
            trayIcon?.Dispose();
        }

        private void SyncDeviceSettingsFromConfiguration()
        {
            DEVICE_CAT = DeviceConfiguration.Settings.DeviceCategory;

            if (DEVICE_CAT == DeviceConstants.DeviceCategorySerial)
                DEVICE_TYPE = DeviceConfiguration.Settings.SerialPortDeviceType;
            else if (DEVICE_CAT == DeviceConstants.DeviceCategoryJ2534)
                DEVICE_TYPE = DeviceConfiguration.Settings.J2534DeviceType;

            DEVICE_COM_PORT = DeviceConfiguration.Settings.SerialPort;
        }

        private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
        {
            SyncDeviceSettingsFromConfiguration();
        }

        private string GetAppNameAndVersion()
        {
            return $"PCM Hammer CMD {CMD_BUILD_VERSION} ({AppInfo.GetVersionOrBuildLine(Generated.BuildTime)})";
        }

        public void UpdateTitleProgressBar(string state, int progress)
        {
            int prog = Math.Max(0, Math.Min(100, progress));
            string finalTitle = state + " [";
            for (int i = 0; i < 100; i++)
            {
                if (i == 50)
                {
                    finalTitle += "[ ";
                    if (prog < 10) finalTitle += " ";
                    if (prog < 99) finalTitle += " ";
                    finalTitle += prog + "%";
                    if (prog < 10) finalTitle += " ";
                    finalTitle += " ]";
                }
                finalTitle += (prog > i) ? "|" : ".";
            }
            finalTitle += "]";
            try
            {
                Console.Title = " | Status -> " + finalTitle;
            }
            catch
            {
                // Ignore if console handle is redirected or unavailable.
            }
        }

        private void ListAvailableCommands()
        {
            AddLineBreakMessage("CommandLine commands:", ConsoleColor.DarkGreen, ConsoleColor.White);
            CommandLineOptionsExtra.PrintHelp();

            AddLineBreakMessage("CMD PcmHammer Pipe Commands:", ConsoleColor.DarkBlue, ConsoleColor.White);

            foreach (CMD_PipeCommand command in pipe_commands.Values)
            {
                AddUserMessage("  ", false);

                if (command.description.Contains("\n"))
                {
                    bool first = true;
                    foreach (string line in command.description.Split('\n'))
                    {
                        var fline = line;
                        if (first)
                        {
                            fline = command.command + " " + line;
                            AddLineBreakMessage(fline, ConsoleColor.DarkRed, ConsoleColor.Yellow);
                        }
                        else
                        {
                            AddUserMessage(fline, false);
                        }

                        first = false;
                    }
                }
                else
                {
                    AddLineBreakMessage(command.command + " " + command.description, ConsoleColor.DarkRed, ConsoleColor.Yellow);
                }
            }
        }

        private void DoConsoleInput()
        {
            bool running = true;
            while (running && !serverShutdownCts.IsCancellationRequested)
            {
                string? input = Console.ReadLine();
                if (input == null)
                {
                    break;
                }

                LAST_CONSOLE_INPUT = input;
                if (LAST_CONSOLE_INPUT.Length > 0)
                {
                    if (input == "quit" || input == "exit")
                    {
                        running = false;
                    }
                    else
                    {
                        string? replyData = null;
                        Task.Run(async () => { replyData = await ProcessPipeMessage(null, input.Replace(" ", "|")); }).Wait();

                        if (replyData == null)
                        {
                            ProcessCommandLine();
                            if (LAST_CONSOLE_INPUT == null)
                            {
                                LAST_CONSOLE_INPUT = "--" + input;
                                ProcessCommandLine();
                            }

                            if (LAST_CONSOLE_INPUT == null)
                            {
                                LAST_CONSOLE_INPUT = input + " ";
                                ProcessCommandLine();
                            }

                            if (LAST_CONSOLE_INPUT == null)
                            {
                                LAST_CONSOLE_INPUT = "--" + input + " ";
                                ProcessCommandLine();
                            }

                            if (LAST_CONSOLE_INPUT == null)
                            {
                                if (input != "--help" && input != "--version")
                                    AddUserMessage("No valid CMD pipe command or CMD args found for '" + input + "'!");
                            }
                        }
                        else
                        {
                            AddUserMessage("ProcessPipeMessage Result: " + replyData);
                        }
                    }
                }
            }
        }

        private static string SanitizePipeField(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            return text!.Replace("\r\n", " ").Replace("\r", " ").Replace("\n", " ").Replace("|", "/").Trim();
        }

        private void ClearOperationError()
        {
            lastOperationError = string.Empty;
            lastUserMessage = string.Empty;
        }

        private void RecordOperationError(string message)
        {
            lastOperationError = SanitizePipeField(message);
        }

        private string GetEffectiveError(string fallback)
        {
            if (!string.IsNullOrEmpty(lastOperationError))
            {
                return lastOperationError;
            }

            if (!string.IsNullOrEmpty(lastUserMessage))
            {
                return SanitizePipeField(lastUserMessage);
            }

            return SanitizePipeField(fallback);
        }

        private static bool TryParsePcmType(string? value, out PcmType pcmType)
        {
            pcmType = PcmType.Undefined;
            if (string.IsNullOrWhiteSpace(value) ||
                string.Equals(value!.Trim(), "auto", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value.Trim(), "none", StringComparison.OrdinalIgnoreCase))
            {
                pcmType = PcmType.Undefined;
                return true;
            }

            return Enum.TryParse(value.Trim(), ignoreCase: true, out pcmType);
        }

        private static WriteType ParseWriteType(string typeData)
        {
            switch (typeData.Trim().ToLowerInvariant())
            {
                case "ospluscalibrationplusboot": return WriteType.OsPlusCalibrationPlusBoot;
                case "calibration": return WriteType.Calibration;
                case "parameters": return WriteType.Parameters;
                case "full": return WriteType.Full;
                case "testwrite": return WriteType.TestWrite;
                case "compare": return WriteType.Compare;
                default: return WriteType.None;
            }
        }

        private static bool TryParseBool(string? value, out bool result)
        {
            result = false;
            if (string.IsNullOrWhiteSpace(value)) return false;
            string v = value!.Trim().ToLowerInvariant();
            if (v == "true" || v == "1" || v == "on" || v == "yes") { result = true; return true; }
            if (v == "false" || v == "0" || v == "off" || v == "no") { result = false; return true; }
            return false;
        }

        private Task<string> command_PingAsync(string payload, StreamWriter? writer)
        {
            return Task.FromResult($"pong|{CMD_BUILD_VERSION}|{IsWorkerBusy}");
        }

        private Task<string> command_CancelAsync(string payload, StreamWriter? writer)
        {
            return Task.FromResult(RequestCancelActiveOperation());
        }

        private Task<string> command_ShutdownAsync(string payload, StreamWriter? writer)
        {
            Task.Run(() =>
            {
                Thread.Sleep(50);
                RequestServerShutdown();
            });
            return Task.FromResult("shutdown|True");
        }

        private void EnsureVinGuardFileExists()
        {
            try
            {
                if (!File.Exists(VinGuardFilePath))
                {
                    File.WriteAllText(VinGuardFilePath, DefaultBlockedVin + Environment.NewLine);
                }
            }
            catch (Exception ex)
            {
                AddDebugMessage("Unable to create vinguard.txt: " + ex.Message);
            }
        }

        private HashSet<string> LoadBlockedVins()
        {
            EnsureVinGuardFileExists();
            var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                if (File.Exists(VinGuardFilePath))
                {
                    foreach (string rawLine in File.ReadAllLines(VinGuardFilePath))
                    {
                        string line = rawLine.Trim();
                        if (!string.IsNullOrEmpty(line) && !line.StartsWith("#"))
                        {
                            blocked.Add(line);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AddDebugMessage("Unable to read vinguard.txt: " + ex.Message);
            }

            if (blocked.Count == 0)
            {
                blocked.Add(DefaultBlockedVin);
            }

            return blocked;
        }

        private Task<string> command_BlockVinAsync(string payload, StreamWriter? writer)
        {
            string vin = (payload ?? string.Empty).Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(vin))
            {
                string err = "block_vin requires a non-empty VIN.";
                RecordOperationError(err);
                return Task.FromResult($"block_vin|False|{err}");
            }

            try
            {
                var blocked = LoadBlockedVins();
                if (!blocked.Contains(vin))
                {
                    File.AppendAllText(VinGuardFilePath, vin + Environment.NewLine);
                    AddUserMessage($"[VIN-GUARD] Added blocked VIN to vinguard.txt: {vin}");
                }
                else
                {
                    AddUserMessage($"[VIN-GUARD] VIN already present in vinguard.txt: {vin}");
                }

                return Task.FromResult($"block_vin|True|{vin}");
            }
            catch (Exception ex)
            {
                RecordOperationError(ex.Message);
                return Task.FromResult($"block_vin|False|{SanitizePipeField(ex.Message)}");
            }
        }

        private Task<string> command_Set4xAsync(string payload, StreamWriter? writer)
        {
            if (!TryParseBool(payload, out bool enabled))
            {
                return Task.FromResult("set_4x|False|Expected True or False");
            }

            ENABLE_4X_OVERRIDE = enabled;
            DeviceConfiguration.Settings.Enable4xReadWrite = enabled;
            DeviceConfiguration.Save(this);
            if (this.vehicle != null)
            {
                this.vehicle.Enable4xReadWrite = enabled;
            }

            AddUserMessage($"VPW 4X mode set to: {(enabled ? "Enabled" : "Disabled")}");
            return Task.FromResult($"set_4x|True|{(enabled ? "Enabled" : "Disabled")}");
        }

        private Task<string> command_SetForceWriteAsync(string payload, StreamWriter? writer)
        {
            if (!TryParseBool(payload, out bool enabled))
            {
                return Task.FromResult("set_force_write|False|Expected True or False");
            }

            RuntimeSettings.ForceWriteAllSectors = enabled;
            AddUserMessage($"ForceWriteAllSectors set to: {(enabled ? "Enabled" : "Disabled")}");
            return Task.FromResult($"set_force_write|True|{(enabled ? "Enabled" : "Disabled")}");
        }

        private Task<string> command_SetKernelDirAsync(string payload, StreamWriter? writer)
        {
            if (string.IsNullOrWhiteSpace(payload))
            {
                return Task.FromResult($"set_kernel_dir|True|{KernelDirectory}");
            }

            string fullPath = Path.GetFullPath(payload.Trim());
            if (!Directory.Exists(fullPath))
            {
                string err = $"Kernel directory not found: {fullPath}";
                RecordOperationError(err);
                return Task.FromResult($"set_kernel_dir|False|{SanitizePipeField(err)}");
            }

            KernelDirectory = fullPath;
            AddUserMessage("Kernel directory set to: " + KernelDirectory);
            return Task.FromResult($"set_kernel_dir|True|{KernelDirectory}");
        }

        private Task<string> command_SetLogStreamAsync(string payload, StreamWriter? writer)
        {
            if (!TryParseBool(payload, out bool enabled))
            {
                return Task.FromResult("set_log_stream|False|Expected True or False");
            }

            STREAM_LOGS_OVER_PIPE = enabled;
            return Task.FromResult($"set_log_stream|True|{(enabled ? "Enabled" : "Disabled")}");
        }

        private Task<string> command_BypassChecksumsOnceAsync(string payload, StreamWriter? writer)
        {
            bypassChecksumsNextWrite = true;
            AddUserMessage("WARNING: Checksum validation bypass armed for the NEXT write only.");
            return Task.FromResult("bypass_checksums_once|True|Checksum validation will be bypassed for the NEXT write only");
        }

        private Task<string> command_ValidateFileAsync(string payload, StreamWriter? writer)
        {
            ClearOperationError();

            string pathData = payload;
            PcmType forcedPcmType = FORCED_PCM_TYPE;

            if (payload.Contains(";"))
            {
                var parts = payload.Split(';');
                pathData = parts[0];
                if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]))
                {
                    if (!TryParsePcmType(parts[1], out forcedPcmType))
                    {
                        string err = $"Unknown PCM type '{parts[1].Trim()}'.";
                        RecordOperationError(err);
                        return Task.FromResult($"validate_file|False|{SanitizePipeField(err)}");
                    }
                }
            }

            string path = pathData.StartsWith("path=", StringComparison.OrdinalIgnoreCase)
                ? pathData.Substring(5)
                : pathData;

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                string err = $"File not found: {path}";
                RecordOperationError(err);
                return Task.FromResult($"validate_file|False|{SanitizePipeField(err)}");
            }

            // Always run offline validation with IgnoreChecksums = false so the caller gets the truth.
            bool previousIgnore = RuntimeSettings.IgnoreChecksums;
            RuntimeSettings.IgnoreChecksums = false;
            try
            {
                PcmPackage package = PackageStore.Load(path);
                PackageImage? main = package.Controllers.SelectMany(c => c.Images).FirstOrDefault(i => i.Data != null);
                if (main?.Data == null)
                {
                    string err = "File contains no readable PCM image.";
                    RecordOperationError(err);
                    return Task.FromResult($"validate_file|False|{SanitizePipeField(err)}");
                }

                PcmType? forcedArg = forcedPcmType != PcmType.Undefined ? forcedPcmType : (PcmType?)null;
                var validator = new FileValidator(main.Data, this, forcedArg);
                bool valid = validator.IdentifyAndValidate();
                if (valid)
                {
                    PcmType detectedType = validator.GetFileType();
                    uint osid = validator.GetOsidFromImage();
                    return Task.FromResult($"validate_file|True|{detectedType}|{osid}");
                }

                return Task.FromResult($"validate_file|False|{GetEffectiveError("File checksum or format validation failed.")}");
            }
            catch (Exception ex)
            {
                RecordOperationError(ex.Message);
                return Task.FromResult($"validate_file|False|{SanitizePipeField(ex.Message)}");
            }
            finally
            {
                RuntimeSettings.IgnoreChecksums = previousIgnore;
            }
        }

        private Task<string> command_SetPcmTypeAsync(string payload, StreamWriter? writer)
        {
            if (TryParsePcmType(payload, out PcmType parsed))
            {
                FORCED_PCM_TYPE = parsed;
                AddUserMessage($"Forced PCM type set to: {FORCED_PCM_TYPE}");
                return Task.FromResult($"set_pcm_type|True|{FORCED_PCM_TYPE}");
            }

            string err = $"Unknown PCM type '{payload}'. Use get_pcm_types for valid values.";
            RecordOperationError(err);
            AddUserMessage(err);
            return Task.FromResult($"set_pcm_type|False|{SanitizePipeField(err)}");
        }

        private Task<string> command_GetPcmTypesAsync(string payload, StreamWriter? writer)
        {
            var names = Enum.GetNames(typeof(PcmType));
            return Task.FromResult("pcm_types|" + string.Join(",", names));
        }

        private Task<string> command_GetLastErrorAsync(string payload, StreamWriter? writer)
        {
            return Task.FromResult("last_error|" + SanitizePipeField(lastOperationError));
        }

        private async Task<string> command_TestCurrentDeviceAsync(string payload, StreamWriter? writer)
        {
            ClearOperationError();
            bool result = await ResetDevice();
            return result
                ? "status_device|True"
                : "status_device|False|" + GetEffectiveError("Unable to initialize device.");
        }

        private static string NormalizeSerialPortName(string? port)
        {
            if (string.IsNullOrWhiteSpace(port))
            {
                return string.Empty;
            }

            string trimmed = port!.Trim();
            var match = Regex.Match(trimmed, @"\b(COM\d+)\b", RegexOptions.IgnoreCase);
            if (match.Success)
            {
                return match.Groups[1].Value.ToUpperInvariant();
            }

            return trimmed;
        }

        public Task<string> command_SetCurrentDeviceAsync(string payload, StreamWriter? writer)
        {
            bool success = false;
            string[] parts = payload.Split(',');
            if (parts.Length >= 3)
            {
                string cat = parts[0].Trim();
                string type = parts[1].Trim();
                string port = cat == DeviceConstants.DeviceCategorySerial
                    ? NormalizeSerialPortName(parts[2])
                    : parts[2].Trim();

                bool changed =
                    !string.Equals(DEVICE_CAT, cat, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(DEVICE_TYPE, type, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(DEVICE_COM_PORT, port, StringComparison.OrdinalIgnoreCase);

                DeviceConfiguration.Settings.J2534DeviceType = type;
                DeviceConfiguration.Settings.SerialPortDeviceType = type;
                DeviceConfiguration.Settings.SerialPort = port;
                DeviceConfiguration.Settings.DeviceCategory = cat;
                DeviceConfiguration.Save(this);

                if (changed || this.vehicle == null)
                {
                    deviceConfigDirty = true;
                }
                AddUserMessage($"Device set: {cat} / {type} / {port}");
                success = true;
            }
            else
            {
                AddUserMessage("set_current_device: expected payload 'category,type,port'");
            }

            return Task.FromResult("set_current_device|" + success);
        }

        public Task<string> command_GetDevicesAsync(string payload, StreamWriter? writer)
        {
            string message = "device_list|";

            int i = 0;
            foreach (var constant in typeof(DeviceConfiguration.Constants).GetFields())
            {
                if (constant.IsLiteral && !constant.IsInitOnly)
                {
                    var msg = (string?)constant.GetValue(null);
                    if (msg != null)
                    {
                        if (i != 0) message += ",";
                        message += msg;
                        i++;
                    }
                }
            }

            message += "|";
            int c = 0;
            foreach (string dtyp in DeviceTypeList)
            {
                if (c != 0) message += ",";
                message += dtyp;
                c++;
            }

            int a = 0;
            foreach (J2534DotNet.J2534Device device in J2534DeviceFinder.FindInstalledJ2534DLLs(this))
            {
                if (a == 0 && c > 0) message += "|";
                if (a != 0) message += ",";
                message += device.Name;
                a++;
            }

            message += "|";
            int b = 0;
            foreach (object portInfo in PortDiscovery.GetPorts(this))
            {
                if (b != 0) message += ",";
                message += portInfo.ToString();
                b++;
            }

            return Task.FromResult(message);
        }

        private async Task<string> command_IdentifyPcmAsync(string payload, StreamWriter? writer)
        {
            if (Interlocked.CompareExchange(ref activeOperation, 1, 0) != 0)
            {
                return "error_alreadybusy";
            }

            activePipeWriter = writer;
            this.cancellationTokenSource = new CancellationTokenSource();
            try
            {
                ClearOperationError();
                if (!await EnsureDeviceReadyAsync() || this.vehicle == null)
                {
                    return "status_identify_pcm|False|" + GetEffectiveError("Device initialization failed.");
                }

                PcmIdentity? identity = await this.vehicle.ReadIdentity(this.cancellationTokenSource.Token);
                if (identity == null)
                {
                    string err = "No PCM detected on VPW or CAN.";
                    RecordOperationError(err);
                    return "status_identify_pcm|False|" + err;
                }

                var sanitizedLines = identity.Lines.Select(SanitizePipeField).Where(l => !string.IsNullOrEmpty(l));
                return "status_identify_pcm|True|" + string.Join(";;", sanitizedLines);
            }
            catch (Exception ex)
            {
                RecordOperationError(ex.Message);
                return "status_identify_pcm|False|" + SanitizePipeField(ex.Message);
            }
            finally
            {
                this.cancellationTokenSource.Dispose();
                this.cancellationTokenSource = null;
                activePipeWriter = null;
                Interlocked.Exchange(ref activeOperation, 0);
            }
        }

        private async Task<string> command_Read_PropertiesAsync(string payload, StreamWriter? writer)
        {
            if (Interlocked.CompareExchange(ref activeOperation, 1, 0) != 0)
            {
                AddUserMessage("Error: Cannot read properties, Worker already busy with a task.");
                return "error_alreadybusy";
            }

            activePipeWriter = writer;
            try
            {
                ClearOperationError();
                STATUS_PCM_PROPS = "";
                if (!await EnsureDeviceReadyAsync() || this.vehicle == null)
                {
                    return "status_read_properties|FAIL|" + GetEffectiveError("Device initialization failed.");
                }

                Task readPropsTask = ReadPropertiesInternalAsync();
                Task completed = await Task.WhenAny(readPropsTask, Task.Delay(TimeSpan.FromSeconds(20)));
                if (completed != readPropsTask)
                {
                    AddUserMessage("read_properties: timed out waiting for ECU response.");
                    return "status_read_properties|timedout";
                }

                await readPropsTask;

                var result = "status_read_properties" + STATUS_PCM_PROPS.Replace("DONE", "");
                AddUserMessage("read_properties result: " + result);
                return result;
            }
            finally
            {
                activePipeWriter = null;
                Interlocked.Exchange(ref activeOperation, 0);
            }
        }

        private async Task ReadPropertiesInternalAsync()
        {
            if (this.vehicle == null) return;

            try
            {
                OSIDInfo? pcmInfo = null;

                var vinResponse = await this.vehicle.QueryVin();
                if (vinResponse.Status != ResponseStatus.Success)
                {
                    this.AddUserMessage("VIN query failed: " + vinResponse.Status.ToString());
                    await this.vehicle.ExitKernel();
                    STATUS_PCM_PROPS += "|FAILDONE";
                    return;
                }
                this.AddUserMessage("VIN: " + vinResponse.Value);
                STATUS_PCM_PROPS += "|" + vinResponse.Value;

                var osResponse = await this.vehicle.QueryOperatingSystemId(CancellationToken.None);
                if (osResponse.Status == ResponseStatus.Success)
                {
                    this.AddUserMessage("OSID: " + osResponse.Value.ToString());
                    pcmInfo = new OSIDInfo(osResponse.Value);
                    this.AddUserMessage("Description: " + pcmInfo.Description);
                    STATUS_PCM_PROPS += "|" + osResponse.Value.ToString();
                }
                else
                {
                    this.AddUserMessage("OS ID query failed: " + osResponse.Status.ToString());
                    STATUS_PCM_PROPS += "|FAIL";
                }

                if (pcmInfo != null && pcmInfo.HardwareType != PcmType.BlackBox)
                {
                    var calResponse = await this.vehicle.QueryCalibrationId();
                    STATUS_PCM_PROPS += calResponse.Status == ResponseStatus.Success ? "|" + calResponse.Value : "|FAIL";
                }

                if (pcmInfo != null && pcmInfo.HardwareType != PcmType.P10 && pcmInfo.HardwareType != PcmType.P12 && pcmInfo.HardwareType != PcmType.E54)
                {
                    var hardwareResponse = await this.vehicle.QueryHardwareId();
                    STATUS_PCM_PROPS += hardwareResponse.Status == ResponseStatus.Success ? "|" + hardwareResponse.Value : "|FAIL";
                }

                if (pcmInfo != null && pcmInfo.HardwareType != PcmType.BlackBox)
                {
                    var serialResponse = await this.vehicle.QuerySerial();
                    STATUS_PCM_PROPS += serialResponse.Status == ResponseStatus.Success ? "|" + serialResponse.Value : "|FAIL";
                }

                if (pcmInfo != null && pcmInfo.HardwareType != PcmType.P04 && pcmInfo.HardwareType != PcmType.P04_Early && pcmInfo.HardwareType != PcmType.P08)
                {
                    var bccResponse = await this.vehicle.QueryBCC();
                    STATUS_PCM_PROPS += bccResponse.Status == ResponseStatus.Success ? "|" + bccResponse.Value : "|FAIL";
                }

                var mecResponse = await this.vehicle.QueryMEC();
                STATUS_PCM_PROPS += mecResponse.Status == ResponseStatus.Success ? "|" + mecResponse.Value : "|FAIL";

                var voltageResponse = await this.vehicle.QueryVoltage();
                STATUS_PCM_PROPS += voltageResponse.Status == ResponseStatus.Success ? "|" + voltageResponse.Value : "|FAIL";

                STATUS_PCM_PROPS += "DONE";
            }
            catch (Exception exception)
            {
                RecordOperationError(exception.Message);
                this.AddUserMessage(exception.Message);
                this.AddDebugMessage(exception.ToString());
                STATUS_PCM_PROPS += "DONE";
            }
        }

        private async Task<string> command_Write_EntireAsync(string payload, StreamWriter? writer)
        {
            if (Interlocked.CompareExchange(ref activeOperation, 1, 0) != 0)
            {
                AddUserMessage("Error: Cannot write entire, Worker already busy with a task.");
                return "error_alreadybusy";
            }

            activePipeWriter = writer;
            bool ignoreChecksums = bypassChecksumsNextWrite;
            bypassChecksumsNextWrite = false; // consume one-shot immediately

            try
            {
                ClearOperationError();
                string path_data = payload;
                string typeData = WriteType.None.ToString().ToLowerInvariant();
                string binVin = string.Empty;
                PcmType forcedPcmType = FORCED_PCM_TYPE;
                AddUserMessage("Attempting write... Payload: " + payload);

                if (payload.Contains(";"))
                {
                    var splload = payload.Split(';');
                    if (splload.Length > 1)
                    {
                        path_data = splload[0];
                        typeData = splload[1].ToLowerInvariant();
                    }
                    if (splload.Length > 2)
                    {
                        binVin = splload[2].Trim().ToUpperInvariant();
                    }
                    if (splload.Length > 3 && !string.IsNullOrWhiteSpace(splload[3]))
                    {
                        if (!TryParsePcmType(splload[3], out forcedPcmType))
                        {
                            string err = $"Unknown PCM type '{splload[3].Trim()}'.";
                            RecordOperationError(err);
                            AddUserMessage(err);
                            return "status_write_entire|completed_fail|" + SanitizePipeField(err);
                        }
                        AddUserMessage($"Using forced PCM type: {forcedPcmType}");
                    }
                    if (splload.Length > 4 && string.Equals(splload[4].Trim(), "ignore_checksums", StringComparison.OrdinalIgnoreCase))
                    {
                        ignoreChecksums = true;
                    }
                }

                if (!path_data.StartsWith("path="))
                {
                    string err = "Missing 'path=' prefix in write_pcm payload.";
                    RecordOperationError(err);
                    return "status_write_entire|completed_fail|" + SanitizePipeField(err);
                }

                string path = path_data.Replace("path=", "");
                PATH_SAVE_PCM_IMAGE = path;
                AddUserMessage("Writing to PCM from file path: " + path);

                if (!await EnsureDeviceReadyAsync() || this.vehicle == null)
                {
                    return "status_write_entire|completed_fail|" + GetEffectiveError("Device initialization failed.");
                }

                // ── VIN Guard ────────────────────────────────────────────────────
                if (!string.IsNullOrEmpty(binVin))
                {
                    var blockedVins = LoadBlockedVins();
                    if (blockedVins.Contains(binVin))
                    {
                        AddUserMessage($"[VIN-GUARD] Blocked: BIN VIN ({binVin}) is listed in vinguard.txt.");
                        string ecuVinForPopup = "UNKNOWN";
                        try
                        {
                            var vr = await this.vehicle.QueryVin();
                            if (vr.Status == ResponseStatus.Success && !string.IsNullOrWhiteSpace(vr.Value))
                                ecuVinForPopup = vr.Value.Trim();
                        }
                        catch { }
                        return $"status_write_entire|VIN_MISMATCH {ecuVinForPopup}";
                    }

                    try
                    {
                        var vinResp = await this.vehicle.QueryVin();
                        if (vinResp.Status == ResponseStatus.Success && !string.IsNullOrWhiteSpace(vinResp.Value))
                        {
                            var ecuVin = vinResp.Value.Trim();
                            if (!binVin.Equals(ecuVin, StringComparison.OrdinalIgnoreCase))
                            {
                                AddUserMessage($"[VIN-GUARD] Blocked: BIN VIN ({binVin}) != ECU VIN ({ecuVin}).");
                                return $"status_write_entire|VIN_MISMATCH {ecuVin}";
                            }
                            AddUserMessage($"[VIN-GUARD] VIN verified \u2014 BIN={binVin}, ECU={ecuVin}");
                        }
                        else
                        {
                            AddUserMessage("[VIN-GUARD] Warning: VIN query failed \u2014 proceeding with write.");
                        }
                    }
                    catch (Exception ex)
                    {
                        AddUserMessage($"[VIN-GUARD] Warning: VIN query exception ({ex.Message}) \u2014 proceeding with write.");
                    }
                }
                // ── End VIN Guard ────────────────────────────────────────────────

                WriteType wtype = ParseWriteType(typeData);
                if (wtype == WriteType.None)
                {
                    string err = "Write canceled: invalid or unspecified write type.";
                    RecordOperationError(err);
                    AddUserMessage(err);
                    return "status_write_entire|completed_fail|" + SanitizePipeField(err);
                }

                AddUserMessage($"Executing write ({wtype})...");

                Task<bool> writeTask = Task.Run(() => ExecuteWriteAsync(wtype, path, forcedPcmType, isRecovery: false, ignoreChecksums));
                bool success = await AwaitWithPipeProgressAsync(writeTask, writer, "status_write_entire");
                return success
                    ? "status_write_entire|completed_success"
                    : "status_write_entire|completed_fail|" + GetEffectiveError("Write failed.");
            }
            finally
            {
                RuntimeSettings.IgnoreChecksums = false;
                activePipeWriter = null;
                Interlocked.Exchange(ref activeOperation, 0);
            }
        }

        private async Task<string> command_RecoveryWriteAsync(string payload, StreamWriter? writer)
        {
            if (Interlocked.CompareExchange(ref activeOperation, 1, 0) != 0)
            {
                return "error_alreadybusy";
            }

            activePipeWriter = writer;
            bool ignoreChecksums = bypassChecksumsNextWrite;
            bypassChecksumsNextWrite = false;

            try
            {
                ClearOperationError();
                var parts = payload.Split(';');
                if (parts.Length < 3 || !parts[0].StartsWith("path="))
                {
                    string err = "Expected payload 'path=<file>;<writeType>;<PcmType>[;ignore_checksums]'";
                    RecordOperationError(err);
                    return "status_write_entire|completed_fail|" + SanitizePipeField(err);
                }

                string path = parts[0].Replace("path=", "");
                WriteType wtype = ParseWriteType(parts[1]);
                if (wtype == WriteType.None)
                {
                    string err = $"Invalid write type '{parts[1]}'.";
                    RecordOperationError(err);
                    return "status_write_entire|completed_fail|" + SanitizePipeField(err);
                }

                if (!TryParsePcmType(parts[2], out PcmType pcmType) || pcmType == PcmType.Undefined)
                {
                    string err = $"Recovery write requires a valid PcmType, got '{parts[2]}'.";
                    RecordOperationError(err);
                    return "status_write_entire|completed_fail|" + SanitizePipeField(err);
                }

                if (parts.Length > 3 && string.Equals(parts[3].Trim(), "ignore_checksums", StringComparison.OrdinalIgnoreCase))
                {
                    ignoreChecksums = true;
                }

                if (!await EnsureDeviceReadyAsync() || this.vehicle == null)
                {
                    return "status_write_entire|completed_fail|" + GetEffectiveError("Device initialization failed.");
                }

                AddUserMessage($"Executing recovery write ({wtype}, {pcmType})...");

                Task<bool> writeTask = Task.Run(() => ExecuteWriteAsync(wtype, path, pcmType, isRecovery: true, ignoreChecksums));
                bool success = await AwaitWithPipeProgressAsync(writeTask, writer, "status_write_entire");
                return success
                    ? "status_write_entire|completed_success"
                    : "status_write_entire|completed_fail|" + GetEffectiveError("Recovery write failed.");
            }
            finally
            {
                RuntimeSettings.IgnoreChecksums = false;
                activePipeWriter = null;
                Interlocked.Exchange(ref activeOperation, 0);
            }
        }

        private async Task<bool> ExecuteWriteAsync(WriteType writeType, string path, PcmType forcedPcmType, bool isRecovery, bool ignoreChecksums)
        {
            using (new AwayMode())
            {
                this.cancellationTokenSource = new CancellationTokenSource();
                RuntimeSettings.IgnoreChecksums = ignoreChecksums;
                try
                {
                    if (this.vehicle == null)
                    {
                        RecordOperationError("Abort: Vehicle is null.");
                        AddUserMessage("Abort: Vehicle IS NULL");
                        return false;
                    }

                    var writeManager = new WriteManager(
                        this,
                        this.vehicle,
                        writeType,
                        AlertAsync,
                        PromptForYesNoAsync,
                        this.cancellationTokenSource.Token);

                    if (isRecovery)
                    {
                        PcmPackage package = PackageStore.Load(path);
                        return await writeManager.RecoveryWrite(package, forcedPcmType);
                    }

                    return await writeManager.Write(path, forcedPcmType);
                }
                catch (Exception exception)
                {
                    RecordOperationError("Write failed: " + exception.Message);
                    AddUserMessage("Write failed: " + exception.Message);
                    AddDebugMessage(exception.ToString());
                    return false;
                }
                finally
                {
                    RuntimeSettings.IgnoreChecksums = false;
                    this.cancellationTokenSource.Dispose();
                    this.cancellationTokenSource = null;
                }
            }
        }

        private async Task<string> command_Read_EntireAsync(string payload, StreamWriter? writer)
        {
            if (Interlocked.CompareExchange(ref activeOperation, 1, 0) != 0)
            {
                AddUserMessage("Error: Cannot read entire, Worker already busy with a task.");
                return "error_alreadybusy";
            }

            activePipeWriter = writer;
            try
            {
                ClearOperationError();
                string path_data = payload;
                PcmType forcedPcmType = FORCED_PCM_TYPE;

                if (payload.Contains(";"))
                {
                    var parts = payload.Split(';');
                    path_data = parts[0];
                    if (parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]))
                    {
                        if (!TryParsePcmType(parts[1], out forcedPcmType))
                        {
                            string err = $"Unknown PCM type '{parts[1].Trim()}'.";
                            RecordOperationError(err);
                            AddUserMessage(err);
                            return "status_read_entire|completed_fail|" + SanitizePipeField(err);
                        }
                        AddUserMessage($"Using forced PCM type: {forcedPcmType}");
                    }
                }

                if (!path_data.StartsWith("path="))
                {
                    string err = "Missing 'path=' prefix in read_entire payload.";
                    RecordOperationError(err);
                    return "status_read_entire|completed_fail|" + SanitizePipeField(err);
                }

                string path = path_data.Replace("path=", "");
                PATH_SAVE_PCM_IMAGE = path;
                AddUserMessage("Setting PCM Image Save File Path: " + path);

                if (!await EnsureDeviceReadyAsync() || this.vehicle == null)
                {
                    return "status_read_entire|completed_fail|" + GetEffectiveError("Device initialization failed.");
                }

                AddUserMessage("Executing read entire...");

                Task<bool> readTask = Task.Run(() => ExecuteReadAsync(path, forcedPcmType, isRecovery: false));
                bool success = await AwaitWithPipeProgressAsync(readTask, writer, "status_read_entire");
                return success
                    ? "status_read_entire|completed_success"
                    : "status_read_entire|completed_fail|" + GetEffectiveError("Read failed.");
            }
            finally
            {
                activePipeWriter = null;
                Interlocked.Exchange(ref activeOperation, 0);
            }
        }

        private async Task<string> command_RecoveryReadAsync(string payload, StreamWriter? writer)
        {
            if (Interlocked.CompareExchange(ref activeOperation, 1, 0) != 0)
            {
                return "error_alreadybusy";
            }

            activePipeWriter = writer;
            try
            {
                ClearOperationError();
                var parts = payload.Split(';');
                if (parts.Length < 2 || !parts[0].StartsWith("path="))
                {
                    string err = "Expected payload 'path=<file>;<PcmType>'";
                    RecordOperationError(err);
                    return "status_read_entire|completed_fail|" + SanitizePipeField(err);
                }

                string path = parts[0].Replace("path=", "");
                if (!TryParsePcmType(parts[1], out PcmType pcmType) || pcmType == PcmType.Undefined)
                {
                    string err = $"Recovery read requires a valid PcmType, got '{parts[1]}'.";
                    RecordOperationError(err);
                    return "status_read_entire|completed_fail|" + SanitizePipeField(err);
                }

                if (!await EnsureDeviceReadyAsync() || this.vehicle == null)
                {
                    return "status_read_entire|completed_fail|" + GetEffectiveError("Device initialization failed.");
                }

                AddUserMessage($"Executing recovery read ({pcmType})...");

                Task<bool> readTask = Task.Run(() => ExecuteReadAsync(path, pcmType, isRecovery: true));
                bool success = await AwaitWithPipeProgressAsync(readTask, writer, "status_read_entire");
                return success
                    ? "status_read_entire|completed_success"
                    : "status_read_entire|completed_fail|" + GetEffectiveError("Recovery read failed.");
            }
            finally
            {
                activePipeWriter = null;
                Interlocked.Exchange(ref activeOperation, 0);
            }
        }

        private async Task<bool> ExecuteReadAsync(string path, PcmType forcedPcmType, bool isRecovery)
        {
            using (new AwayMode())
            {
                this.cancellationTokenSource = new CancellationTokenSource();
                try
                {
                    if (this.vehicle == null)
                    {
                        RecordOperationError("Abort: Vehicle is null.");
                        AddUserMessage("Abort: Vehicle IS NULL");
                        return false;
                    }

                    if (forcedPcmType == PcmType.Undefined && FALLBACK_OPERATING_SYSTEM_ID != 0)
                    {
                        forcedPcmType = new OSIDInfo(FALLBACK_OPERATING_SYSTEM_ID).HardwareType;
                    }

                    Func<Action, Task> invoke = action => { action(); return Task.CompletedTask; };
                    var readManager = new ReadManager(
                        this,
                        this.vehicle,
                        invoke,
                        () => Task.FromResult<string?>(null),
                        () => Task.FromResult(forcedPcmType),
                        AlertAsync,
                        PromptForYesNoAsync,
                        this.cancellationTokenSource.Token);

                    if (isRecovery)
                    {
                        PcmPackage? package = await readManager.RecoveryRead(forcedPcmType);
                        if (package == null)
                        {
                            return false;
                        }
                        AddUserMessage("Saving recovery contents to " + path);
                        PackageStore.Save(path, package);
                        return true;
                    }

                    if (string.Equals(path, "STREAM", StringComparison.OrdinalIgnoreCase))
                    {
                        Stream? stream = await readManager.Read((IProgress<ProgressUpdate>?)null, forcedPcmType);
                        if (stream == null) return false;

                        read_memoryStream?.Dispose();
                        read_memoryStream = new MemoryStream();
                        stream.Position = 0;
                        await stream.CopyToAsync(read_memoryStream);
                        return true;
                    }

                    return await readManager.Read(path, forcedPcmType);
                }
                catch (Exception exception)
                {
                    RecordOperationError("Read failed: " + exception.Message);
                    AddUserMessage("Read failed: " + exception.Message);
                    AddDebugMessage(exception.ToString());
                    return false;
                }
                finally
                {
                    this.cancellationTokenSource.Dispose();
                    this.cancellationTokenSource = null;
                }
            }
        }

        private async Task<bool> AwaitWithPipeProgressAsync(Task<bool> operationTask, StreamWriter? writer, string statusPrefix)
        {
            if (writer == null)
            {
                return await operationTask;
            }

            while (!operationTask.IsCompleted)
            {
                Task completed = await Task.WhenAny(operationTask, Task.Delay(2000));
                if (completed == operationTask)
                {
                    break;
                }

                string mesg = $"{statusPrefix}|{STATUS_ACTIVITY}|{STATUS_PERCENT_DONE}|{STATUS_RETRIES}|{STATUS_TIME_REMAINING}|{STATUS_TRANSFER_SPEED}";
                SendPipeMessage(writer, mesg);
            }

            return await operationTask;
        }

        private Task AlertAsync(string msg, string title)
        {
            string formatted = $"[{title}] {msg}";
            RecordOperationError(formatted);
            AddUserMessage(formatted);
            return Task.CompletedTask;
        }

        private Task<bool> PromptForYesNoAsync(string msg, string title)
        {
            AddUserMessage($"[{title}] {msg}");
            AddUserMessage("Auto-proceeding in headless CMD mode.");
            return Task.FromResult(true);
        }

        public void SendPipeMessage(StreamWriter writer, string message)
        {
            WritePipeLineSafe(writer, message);
        }

        public void RegisterPipeCommand(string command, string desc, Func<string, StreamWriter?, Task<string>> method)
        {
            pipe_commands.Add(command, new CMD_PipeCommand(command, desc, method));
        }

        public async Task<string?> ProcessPipeMessage(StreamWriter? server, string message)
        {
            string[] payload = new string[] { message };
            string payload_data = "";
            if (message.Contains("|"))
            {
                payload = message.Split(new[] { '|' }, 2);
                if (payload.Length > 1)
                {
                    payload_data = payload[1];
                }
            }

            string command = payload[0].ToLowerInvariant();

            if (pipe_commands.TryGetValue(command, out CMD_PipeCommand? pipeCommand))
            {
                AddUserMessage("Client Pipe Executing Command: " + command);
                return await pipeCommand.funcMethod(payload_data, server);
            }

            return null;
        }

        public void MainNoForm_Init()
        {
            AddUserMessage(GetAppNameAndVersion());

            try
            {
                StatusUpdateReset();
                ProcessCommandLine();
            }
            catch (Exception exception)
            {
                AddUserMessage(exception.Message);
                AddDebugMessage(exception.ToString());
            }
        }

        private void ProcessCommandLine()
        {
            bool success = false;
            string[] args = GetCommandArgs();

            if (CommandLineOptionsExtra.TryParse(args, out CommandLineOptionsExtra o))
            {
                if (o.HideConsole)
                {
                    HIDE_CONSOLE_WINDOW = true;
                    success = true;
                }

                if (o.Debug)
                {
                    SHOW_DEBUG_MESSAGES = true;
                    success = true;
                }

                if (o.Disable4x)
                {
                    ENABLE_4X_OVERRIDE = false;
                    AddUserMessage("VPW 4X disabled via --disable-4x.");
                    success = true;
                }

                if (o.ForceWriteAllSectors)
                {
                    RuntimeSettings.ForceWriteAllSectors = true;
                    AddUserMessage("ForceWriteAllSectors enabled via --force.");
                    success = true;
                }

                if (!string.IsNullOrWhiteSpace(o.KernelDir))
                {
                    KernelDirectory = Path.GetFullPath(o.KernelDir);
                    AddUserMessage("Set kernel directory to " + KernelDirectory);
                    success = true;
                }

                if (o.ForcePcm == "")
                {
                    AddUserMessage("Current forced PCM type is: " + FORCED_PCM_TYPE);
                    success = true;
                }
                else if (o.ForcePcm != null)
                {
                    if (TryParsePcmType(o.ForcePcm, out PcmType parsedPcm))
                    {
                        FORCED_PCM_TYPE = parsedPcm;
                        AddUserMessage("Set forced PCM type to " + FORCED_PCM_TYPE);
                    }
                    else
                    {
                        AddUserMessage($"Unknown PCM type '{o.ForcePcm}'. Valid values: {string.Join(", ", Enum.GetNames(typeof(PcmType)))}");
                    }
                    success = true;
                }

                if (o.ShowHelp)
                {
                    CommandLineOptionsExtra.PrintHelp();
                    success = true;
                }

                if (o.ShowCMDVersion)
                {
                    Console.WriteLine(CMD_BUILD_VERSION);
                    success = true;
                }

                if (o.deviceCat == "")
                {
                    AddUserMessage("Current device category is:");
                    AddUserMessage(string.IsNullOrEmpty(DEVICE_CAT) ? "NONE" : DEVICE_CAT!);
                    success = true;
                }
                else if (o.deviceCat != null)
                {
                    DEVICE_CAT = o.deviceCat;
                    DeviceConfiguration.Settings.DeviceCategory = DEVICE_CAT;
                    DeviceConfiguration.Save(this);
                    AddUserMessage("Set device category to " + DEVICE_CAT);
                    success = true;
                }

                if (o.deviceType == "")
                {
                    AddUserMessage("Current device type is:");
                    AddUserMessage(string.IsNullOrEmpty(DEVICE_TYPE) ? "NONE" : DEVICE_TYPE!);
                    success = true;
                }
                else if (o.deviceType != null)
                {
                    DEVICE_TYPE = o.deviceType;
                    DeviceConfiguration.Settings.J2534DeviceType = DEVICE_TYPE;
                    DeviceConfiguration.Settings.SerialPortDeviceType = DEVICE_TYPE;
                    DeviceConfiguration.Save(this);
                    AddUserMessage("Set device type to " + DEVICE_TYPE);
                    success = true;
                }

                if (o.deviceCom == "")
                {
                    AddUserMessage("Current device COM port is:");
                    AddUserMessage(string.IsNullOrEmpty(DEVICE_COM_PORT) ? "NONE" : DEVICE_COM_PORT!);
                    success = true;
                }
                else if (o.deviceCom != null)
                {
                    DEVICE_COM_PORT = NormalizeSerialPortName(o.deviceCom);
                    DeviceConfiguration.Settings.SerialPort = DEVICE_COM_PORT;
                    DeviceConfiguration.Save(this);
                    AddUserMessage("Set COM port to " + DEVICE_COM_PORT);
                    success = true;
                }

                if (o.devicesList)
                {
                    ListDevices();
                    success = true;
                }
            }

            if (!success)
            {
                LAST_CONSOLE_INPUT = null;
            }
        }

        private void ListDevices()
        {
            AddLineBreakMessage("Device Category:", ConsoleColor.DarkBlue, ConsoleColor.White);

            int i = 0;
            foreach (var constant in typeof(DeviceConfiguration.Constants).GetFields())
            {
                if (constant.IsLiteral && !constant.IsInitOnly)
                {
                    var msg = (string?)constant.GetValue(null);
                    if (msg != null)
                    {
                        Console.ForegroundColor = ConsoleColor.Cyan;
                        AddUserMessage("(" + i + ") " + msg);
                        i++;
                    }
                }
            }

            AddLineBreakMessage("Serial Device Types:", ConsoleColor.DarkBlue, ConsoleColor.White);
            int c = 0;
            foreach (string dtyp in DeviceTypeList)
            {
                Console.ForegroundColor = ConsoleColor.Cyan;
                AddUserMessage("(" + c + ") " + dtyp);
                c++;
            }

            AddLineBreakMessage("J2534 Device Types:", ConsoleColor.DarkBlue, ConsoleColor.White);
            int a = 0;
            foreach (J2534DotNet.J2534Device device in J2534DeviceFinder.FindInstalledJ2534DLLs(this))
            {
                Console.ForegroundColor = ConsoleColor.Cyan;
                AddUserMessage("(" + a + ") " + device.Name);
                a++;
            }
            if (a == 0) AddUserMessage("No J2534 devices found.");

            AddLineBreakMessage("COM Ports:", ConsoleColor.DarkBlue, ConsoleColor.White);
            int b = 0;
            foreach (object portInfo in PortDiscovery.GetPorts(this))
            {
                Console.ForegroundColor = ConsoleColor.Cyan;
                AddUserMessage("(" + b + ") " + portInfo.ToString());
                b++;
            }
            if (b == 0) AddUserMessage("No COM Ports found.");

            AddUserMessage("  ", false);
        }

        private void AddLineBreakMessage(string message, ConsoleColor colorBG, ConsoleColor colorFG)
        {
            Console.BackgroundColor = ConsoleColor.Black;
            Console.ForegroundColor = ConsoleColor.Black;
            string lines = new string('-', message.Length);
            AddUserMessage(lines, false);
            Console.BackgroundColor = colorBG;
            Console.ForegroundColor = colorFG;
            AddUserMessage(lines, false);
            Console.BackgroundColor = colorBG;
            Console.ForegroundColor = colorFG;
            AddUserMessage(message, false);
            Console.BackgroundColor = ConsoleColor.Black;
            Console.ForegroundColor = ConsoleColor.White;
        }

        private string[] GetCommandArgs()
        {
            if (LAST_CONSOLE_INPUT != null)
            {
                var rem = LAST_CONSOLE_INPUT.Split(' ');
                var args = LAST_CONSOLE_INPUT.Replace(rem[0] + " ", rem[0] + "|");
                return args.Split('|');
            }
            else
            {
                return Environment.GetCommandLineArgs();
            }
        }

        protected async Task<bool> EnsureDeviceReadyAsync()
        {
            if (this.vehicle != null && !deviceConfigDirty)
            {
                if (ENABLE_4X_OVERRIDE.HasValue)
                {
                    this.vehicle.Enable4xReadWrite = ENABLE_4X_OVERRIDE.Value;
                }
                return true;
            }

            return await ResetDevice();
        }

        protected async Task<bool> ResetDevice()
        {
            bool hadOpenVehicle = this.vehicle != null;
            DisposeVehicle();
            if (hadOpenVehicle)
            {
                // Give Windows serial/USB drivers a moment to release the COM handle before reopening.
                await Task.Delay(300);
            }

            if (DEVICE_CAT == DeviceConstants.DeviceCategorySerial && !string.IsNullOrWhiteSpace(DEVICE_COM_PORT))
            {
                string normalizedPort = NormalizeSerialPortName(DEVICE_COM_PORT);
                if (!string.Equals(normalizedPort, DEVICE_COM_PORT, StringComparison.Ordinal))
                {
                    DEVICE_COM_PORT = normalizedPort;
                    DeviceConfiguration.Settings.SerialPort = normalizedPort;
                    DeviceConfiguration.Save(this);
                }
            }

            AddUserMessage("Attempting to connect device... " + DEVICE_CAT + " -> " + DEVICE_TYPE);

            Device? device = DeviceFactory.CreateDeviceFromConfigurationSettings(this);

            if (device == null)
            {
                if (DEVICE_CAT == DeviceConstants.DeviceCategorySerial)
                    device = DeviceFactory.CreateSerialDevice(DEVICE_COM_PORT, DEVICE_TYPE, this);

                if (DEVICE_CAT == DeviceConstants.DeviceCategoryJ2534)
                    device = DeviceFactory.CreateJ2534Device(DEVICE_TYPE, this);
            }

            if (device == null)
            {
                RecordOperationError($"No device selected or unable to open device ({DEVICE_CAT} / {DEVICE_TYPE} / {DEVICE_COM_PORT}).");
                LogMessage_YoSelectADifferentDevice();
                return false;
            }

            AddUserMessage("Device connecting, please wait...");

            Protocol protocol = new Protocol();
            this.vehicle = new Vehicle(
                device,
                protocol,
                this,
                new ToolPresentNotifier(device, protocol, this),
                KernelDirectory);

            if (!await InitializeCurrentDevice())
            {
                DisposeVehicle();
                return false;
            }

            deviceConfigDirty = false;
            return true;
        }

        protected async Task<bool> InitializeCurrentDevice()
        {
            if (this.vehicle == null)
            {
                return false;
            }

            this.AddUserMessage(GetAppNameAndVersion());
            this.AddUserMessage(DateTime.Now.ToString("dddd, MMMM dd yyyy @hh:mm:ss:ff"));

            try
            {
                Task<bool> initializationTask = this.vehicle.ResetConnection();
                bool completed = await initializationTask.AwaitWithTimeout(TimeSpan.FromSeconds(10));
                if (!completed)
                {
                    throw new TimeoutException("Vehicle.ResetConnection timed out.");
                }

                if (!initializationTask.Result)
                {
                    string err = "Unable to initialize " + this.vehicle.DeviceDescription;
                    RecordOperationError(err);
                    this.AddUserMessage(err);
                    LogMessage_YoSelectADifferentDevice();
                    return false;
                }
            }
            catch (Exception exception)
            {
                string err = "Unable to initialize " + this.vehicle.DeviceDescription + ": " + exception.Message;
                RecordOperationError(err);
                this.AddUserMessage("Unable to initialize " + this.vehicle.DeviceDescription);
                this.AddDebugMessage(exception.ToString());
                LogMessage_YoSelectADifferentDevice();
                return false;
            }

            if (ENABLE_4X_OVERRIDE.HasValue)
            {
                this.vehicle.Enable4xReadWrite = ENABLE_4X_OVERRIDE.Value;
            }
            else
            {
                if (!this.vehicle.Supports4X)
                {
                    DeviceConfiguration.Settings.Enable4xReadWrite = true;
                    DeviceConfiguration.Save(this);
                }
                this.vehicle.Enable4xReadWrite = DeviceConfiguration.Settings.Enable4xReadWrite;
            }

            CURRENT_VALID_DEVICE = this.vehicle.DeviceDescription;
            return true;
        }

        private void DisposeVehicle()
        {
            deviceConfigDirty = true;
            if (this.vehicle != null)
            {
                this.vehicle.Dispose();
                this.vehicle = null;
            }
        }

        public void Dispose()
        {
            DeviceConfiguration.Settings.PropertyChanged -= OnSettingsChanged;
            controlPipeServer?.Dispose();
            trayIcon?.Dispose();
            DisposeVehicle();
            read_memoryStream?.Dispose();
            read_memoryStream = null;
            serverShutdownCts.Dispose();
        }

        public void LogMessage_YoSelectADifferentDevice()
        {
            AddUserMessage("No device selected.");
            AddUserMessage("Select another device.");
        }

        public void StatusUpdateActivity(string activity) => STATUS_ACTIVITY = activity ?? string.Empty;
        public void StatusUpdateTimeRemaining(string remaining) => STATUS_TIME_REMAINING = remaining ?? string.Empty;
        public void StatusUpdatePercentDone(string percent) => STATUS_PERCENT_DONE = percent ?? string.Empty;
        public void StatusUpdateRetryCount(string retries) => STATUS_RETRIES = retries ?? string.Empty;

        public void StatusUpdateProgressBar(double completed, bool visible)
        {
            string kpbs = "(" + STATUS_TRANSFER_SPEED + ")";
            string remtime = "[ETA " + STATUS_TIME_REMAINING + "]";
            string ret = string.IsNullOrEmpty(STATUS_RETRIES) ? "" : "(attempt " + STATUS_RETRIES.Split(' ')[0] + ")";
            string fin = STATUS_ACTIVITY + ret + " " + kpbs + " " + remtime;
            UpdateTitleProgressBar(fin, (int)completed);

            if (!visible)
            {
                UpdateTitleProgressBar("READY", 100);
            }
        }

        public void StatusUpdateTransferRate(double? kbps)
        {
            STATUS_TRANSFER_SPEED = kbps.HasValue ? $"{kbps.Value:F2} Kbps" : string.Empty;
        }

        public void StatusUpdateReset()
        {
            STATUS_ACTIVITY = string.Empty;
            STATUS_TIME_REMAINING = string.Empty;
            STATUS_PERCENT_DONE = string.Empty;
            STATUS_RETRIES = string.Empty;
            STATUS_TRANSFER_SPEED = string.Empty;
            UpdateTitleProgressBar("READY", 100);
        }

        public void AddUserMessage(string message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                lastUserMessage = message;
            }

            string timestamp = DateTime.Now.ToString("hh:mm:ss:fff");
            var bgCol = Console.BackgroundColor;
            var fgCol = Console.ForegroundColor;

            Console.BackgroundColor = ConsoleColor.Black;
            Console.ForegroundColor = ConsoleColor.White;

            Console.Write("[" + timestamp + "]  ");

            Console.BackgroundColor = bgCol;
            Console.ForegroundColor = fgCol;

            Console.Write(message);
            Console.BackgroundColor = ConsoleColor.Black;
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write(Environment.NewLine);

            // Optional real-time log streaming over active pipe connection
            var writer = activePipeWriter;
            if (STREAM_LOGS_OVER_PIPE && writer != null && !string.IsNullOrWhiteSpace(message))
            {
                try
                {
                    WritePipeLineSafe(writer, $"log|{timestamp}|{SanitizePipeField(message)}");
                }
                catch { }
            }
        }

        public void AddUserMessage(string message, bool showTimeStamp)
        {
            string timestamp = DateTime.Now.ToString("hh:mm:ss:fff");
            var bgCol = Console.BackgroundColor;
            var fgCol = Console.ForegroundColor;

            Console.BackgroundColor = ConsoleColor.Black;
            Console.ForegroundColor = showTimeStamp ? ConsoleColor.White : ConsoleColor.Black;

            Console.Write("[" + timestamp + "]  ");

            Console.BackgroundColor = bgCol;
            Console.ForegroundColor = fgCol;

            Console.Write(message);
            Console.BackgroundColor = ConsoleColor.Black;
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write(Environment.NewLine);
        }

        public void AddDebugMessage(string message)
        {
            if (!SHOW_DEBUG_MESSAGES)
                return;

            string timestamp = DateTime.Now.ToString("hh:mm:ss:fff");

            var bgCol = Console.BackgroundColor;
            var fgCol = Console.ForegroundColor;

            Console.BackgroundColor = ConsoleColor.Black;
            Console.ForegroundColor = ConsoleColor.White;

            Console.Write("[" + timestamp + "] [DEBUG] ");

            Console.BackgroundColor = bgCol;
            Console.ForegroundColor = fgCol;

            Console.Write(message);
            Console.BackgroundColor = ConsoleColor.Black;
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write(Environment.NewLine);
        }
    }
}
