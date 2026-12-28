using PcmHacking;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace CMDVersion
{
    public class CMD_MainNoForm : ILogger, IPipeCallback, IDisposable
    {
        public string CMD_BUILD_VERSION = "0.1";

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        private const int CMD_HIDE = 0;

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

        public string KernelDirectory { get; set; } = AppDomain.CurrentDomain.BaseDirectory;

        public Dictionary<string, CMD_PipeCommand> pipe_commands = new Dictionary<string, CMD_PipeCommand>();
        private MemoryStream? read_memoryStream;

        private readonly string command_desc_readentire = "path=<file_path>\n-> Reads the PCM to the provided file path,\nexample: read_entire path=C:\\Users\\-USERNAME-\\CMDHammer\\output.bin";
        private readonly string command_desc_readprops = "Reads only the OS ID, VIN...etc";
        private readonly string command_desc_writeentire = "path=<file_path>\n-> Writes a full bin to the PCM from the provided file path,\nexample: write_pcm path=C:\\Users\\-USERNAME-\\CMDHammer\\modded.bin;Full";
        private readonly string command_desc_getdevices = "\n-> Returns a list of device categories, types and com ports available.\nReturns device_list|category0,category1...|type0,type1,type2...|j2534_0,j2534_1...|com0,com1,com2...";
        private readonly string command_desc_setcurrdevice = "<device_cat>,<device_type>,<device_port>\n-> Expects a device category, type and com port, sets and saves it.";
        private readonly string command_desc_testcurrdevice = "\n-> Checks if the current selected device is alive";

        public List<string> DeviceTypeList { get; private set; }
        public string? CURRENT_VALID_DEVICE { get; private set; }

        private Vehicle? vehicle;
        private CancellationTokenSource? cancellationTokenSource;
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
            RegisterPipeCommand("write_pcm", command_desc_writeentire, command_Write_EntireAsync);
            RegisterPipeCommand("get_devices", command_desc_getdevices, command_GetDevicesAsync);
            RegisterPipeCommand("set_current_device", command_desc_setcurrdevice, command_SetCurrentDeviceAsync);
            RegisterPipeCommand("test_current_device", command_desc_testcurrdevice, command_TestCurrentDeviceAsync);

            DeviceTypeList = new List<string>();
            foreach (DeviceDescriptor descriptor in DeviceCatalog.OfferedDevices)
            {
                DeviceTypeList.Add(descriptor.Key);
            }
            if (!DeviceTypeList.Contains(MockDevice.DeviceType))
            {
                DeviceTypeList.Add(MockDevice.DeviceType);
            }

            AppDomain.CurrentDomain.ProcessExit += (s, e) => DisposeVehicle();
        }

        public void Run()
        {
            ListAvailableCommands();

            AddLineBreakMessage("CMD PcmHammer version " + CMD_BUILD_VERSION, ConsoleColor.Cyan, ConsoleColor.Black);

            Task<CMD_PipeServer> task = Task.Run(() => new CMD_PipeServer(this));

            MainNoForm_Init();

            if (HIDE_CONSOLE_WINDOW)
            {
                var handle = GetConsoleWindow();
                if (handle != IntPtr.Zero)
                {
                    ShowWindow(handle, CMD_HIDE);
                }
            }
            else
            {
                DoConsoleInput();

                AddUserMessage("Server is still running, WARNING: forcefully closing this window could cause damages to any PCM's currently being written to.");

                DoConsoleInput();

                AddUserMessage("Requesting graceful exit from server... please wait. WARNING: forcefully closing this window could cause damages to any PCM's currently being written to.");
            }

            // Wait on the pipe server for messages to get processed or a quit message to finish.
            task.Wait();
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

            AddUserMessage("   ", false);
            AddUserMessage("   ", false);
            AddLineBreakMessage("Example Usage: ", ConsoleColor.Black, ConsoleColor.Green);
            AddUserMessage("   ", false);
            AddUserMessage("--dlist (Displays all valid device categories, types and com ports)", false);
            AddUserMessage("   ", false);
            AddUserMessage("Pick the ones that match your setup", false);
            AddUserMessage("   ", false);
            AddUserMessage("example:", false);
            AddUserMessage("   ", false);
            AddUserMessage("--dcat Serial", false);
            AddUserMessage("--dtype ObdLink or AllPro", false);
            AddUserMessage("--dcom COM1", false);
            AddUserMessage("   ", false);
            AddUserMessage("Now you can run any pipe command or have another program send a pipe command.", false);
            AddUserMessage("example:", false);
            AddUserMessage("   ", false);
            AddUserMessage("read_entire path=C:\\Users\\-USERNAME-\\CMDHammer\\output.bin", false);
            AddUserMessage("   ", false);
            AddUserMessage("   ", false);
            AddUserMessage("write_pcm path=C:\\Users\\-USERNAME-\\CMDHammer\\bin-you-want-to-write.bin;None", false);
            AddUserMessage("(Replace 'None' with a valid write type: Full, Calibration, Compare, TestWrite, Parameters, OsPlusCalibrationPlusBoot)", false);
            AddUserMessage("   ", false);
        }

        private void DoConsoleInput()
        {
            bool running = true;
            while (running)
            {
                string? input = Console.ReadLine();
                if (input == null)
                {
                    // Standard input closed (e.g. launched headless without console).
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

        private async Task<string> command_TestCurrentDeviceAsync(string payload, StreamWriter? writer)
        {
            bool result = await ResetDevice();
            return "status_device|" + result;
        }

        public Task<string> command_SetCurrentDeviceAsync(string payload, StreamWriter? writer)
        {
            bool success = false;
            string[] parts = payload.Split(',');
            if (parts.Length >= 3)
            {
                string cat = parts[0].Trim();
                string type = parts[1].Trim();
                string port = parts[2].Trim();

                // Set type and port BEFORE category — OnSettingsChanged fires when DeviceCategory
                // changes and immediately reads SerialPortDeviceType/SerialPort back.
                DeviceConfiguration.Settings.J2534DeviceType = type;
                DeviceConfiguration.Settings.SerialPortDeviceType = type;
                DeviceConfiguration.Settings.SerialPort = port;
                DeviceConfiguration.Settings.DeviceCategory = cat;
                DeviceConfiguration.Save(this);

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

        private async Task<string> command_Read_PropertiesAsync(string payload, StreamWriter? writer)
        {
            if (Interlocked.CompareExchange(ref activeOperation, 1, 0) != 0)
            {
                AddUserMessage("Error: Cannot read properties, Worker already busy with a task.");
                return "error_alreadybusy";
            }

            try
            {
                STATUS_PCM_PROPS = "";
                if (!await ResetDevice() || this.vehicle == null)
                {
                    return "status_read_properties|FAIL";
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
                Interlocked.Exchange(ref activeOperation, 0);
            }
        }

        private async Task ReadPropertiesInternalAsync()
        {
            if (this.vehicle == null)
            {
                return;
            }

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
                    if (calResponse.Status == ResponseStatus.Success)
                    {
                        this.AddUserMessage("Calibration ID: " + calResponse.Value.ToString());
                        STATUS_PCM_PROPS += "|" + calResponse.Value.ToString();
                    }
                    else
                    {
                        this.AddUserMessage("Calibration ID query failed: " + calResponse.Status.ToString());
                        STATUS_PCM_PROPS += "|FAIL";
                    }
                }

                if (pcmInfo != null && pcmInfo.HardwareType != PcmType.P10 && pcmInfo.HardwareType != PcmType.P12 && pcmInfo.HardwareType != PcmType.E54)
                {
                    var hardwareResponse = await this.vehicle.QueryHardwareId();
                    if (hardwareResponse.Status == ResponseStatus.Success)
                    {
                        this.AddUserMessage("Hardware ID: " + hardwareResponse.Value.ToString());
                        STATUS_PCM_PROPS += "|" + hardwareResponse.Value.ToString();
                    }
                    else
                    {
                        this.AddUserMessage("Hardware ID query failed: " + hardwareResponse.Status.ToString());
                        STATUS_PCM_PROPS += "|FAIL";
                    }
                }

                if (pcmInfo != null && pcmInfo.HardwareType != PcmType.BlackBox)
                {
                    var serialResponse = await this.vehicle.QuerySerial();
                    if (serialResponse.Status == ResponseStatus.Success)
                    {
                        this.AddUserMessage("Serial Number: " + serialResponse.Value.ToString());
                        STATUS_PCM_PROPS += "|" + serialResponse.Value.ToString();
                    }
                    else
                    {
                        this.AddUserMessage("Serial Number query failed: " + serialResponse.Status.ToString());
                        STATUS_PCM_PROPS += "|FAIL";
                    }
                }

                if (pcmInfo != null && pcmInfo.HardwareType != PcmType.P04 && pcmInfo.HardwareType != PcmType.P04_Early && pcmInfo.HardwareType != PcmType.P08)
                {
                    var bccResponse = await this.vehicle.QueryBCC();
                    if (bccResponse.Status == ResponseStatus.Success)
                    {
                        this.AddUserMessage("Broad Cast Code: " + bccResponse.Value.ToString());
                        STATUS_PCM_PROPS += "|" + bccResponse.Value.ToString();
                    }
                    else
                    {
                        this.AddUserMessage("BCC query failed: " + bccResponse.Status.ToString());
                        STATUS_PCM_PROPS += "|FAIL";
                    }
                }

                var mecResponse = await this.vehicle.QueryMEC();
                if (mecResponse.Status == ResponseStatus.Success)
                {
                    this.AddUserMessage("MEC: " + mecResponse.Value.ToString());
                    STATUS_PCM_PROPS += "|" + mecResponse.Value.ToString();
                }
                else
                {
                    this.AddUserMessage("MEC query failed: " + mecResponse.Status.ToString());
                    STATUS_PCM_PROPS += "|FAIL";
                }

                var voltageResponse = await this.vehicle.QueryVoltage();
                if (voltageResponse.Status == ResponseStatus.Success)
                {
                    this.AddUserMessage("Voltage: " + voltageResponse.Value.ToString());
                    STATUS_PCM_PROPS += "|" + voltageResponse.Value.ToString();
                }
                else
                {
                    this.AddUserMessage("Voltage query failed: " + voltageResponse.Status.ToString());
                    STATUS_PCM_PROPS += "|FAIL";
                }

                STATUS_PCM_PROPS += "DONE";
            }
            catch (Exception exception)
            {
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

            try
            {
                string path_data = payload;
                string typeData = WriteType.None.ToString().ToLowerInvariant();
                string binVin = string.Empty; // BIN's embedded VIN, 3rd payload segment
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
                }

                if (!path_data.StartsWith("path="))
                {
                    return "status_write_entire|completed_fail";
                }

                string path = path_data.Replace("path=", "");
                PATH_SAVE_PCM_IMAGE = path;
                AddUserMessage("Writing to PCM from file path: " + path);

                if (!await ResetDevice() || this.vehicle == null)
                {
                    return "status_write_entire|completed_fail";
                }

                // ── VIN Guard ────────────────────────────────────────────────────
                // Enforce VIN safety before ANY write reaches the ECU.
                // 1. Always block the template placeholder VIN (1MTPL00S00X000067).
                // 2. Query the live ECU VIN and block if it doesn't match the BIN VIN.
                const string TempVin = "1MTPL00S00X000067";
                if (!string.IsNullOrEmpty(binVin))
                {
                    if (binVin.Equals(TempVin, StringComparison.OrdinalIgnoreCase))
                    {
                        AddUserMessage("[VIN-GUARD] Blocked: BIN contains the template placeholder VIN.");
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

                WriteType wtype = WriteType.None;
                string strres = "Performing a write...";
                switch (typeData)
                {
                    case "ospluscalibrationplusboot":
                        strres = "Executing write os + calibration + boot...";
                        wtype = WriteType.OsPlusCalibrationPlusBoot;
                        break;
                    case "calibration":
                        strres = "Executing write calibration...";
                        wtype = WriteType.Calibration;
                        break;
                    case "parameters":
                        strres = "Executing write parameters...";
                        wtype = WriteType.Parameters;
                        break;
                    case "full":
                        strres = "Executing write entire...";
                        wtype = WriteType.Full;
                        break;
                    case "testwrite":
                        strres = "Executing test write...";
                        wtype = WriteType.TestWrite;
                        break;
                    case "compare":
                        strres = "Executing compare...";
                        wtype = WriteType.Compare;
                        break;
                }
                AddUserMessage(strres);

                if (wtype == WriteType.None)
                {
                    AddUserMessage("Write canceled: invalid or unspecified write type.");
                    return "status_write_entire|completed_fail";
                }

                Task<bool> writeTask = Task.Run(() => ExecuteWriteAsync(wtype, path));
                bool success = await AwaitWithPipeProgressAsync(writeTask, writer, "status_write_entire");
                return success ? "status_write_entire|completed_success" : "status_write_entire|completed_fail";
            }
            finally
            {
                Interlocked.Exchange(ref activeOperation, 0);
            }
        }

        private async Task<bool> ExecuteWriteAsync(WriteType writeType, string path)
        {
            using (new AwayMode())
            {
                this.cancellationTokenSource = new CancellationTokenSource();
                try
                {
                    if (this.vehicle == null)
                    {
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

                    return await writeManager.Write(path);
                }
                catch (Exception exception)
                {
                    AddUserMessage("Write failed: " + exception.Message);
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

        private async Task<string> command_Read_EntireAsync(string payload, StreamWriter? writer)
        {
            if (Interlocked.CompareExchange(ref activeOperation, 1, 0) != 0)
            {
                AddUserMessage("Error: Cannot read entire, Worker already busy with a task.");
                return "error_alreadybusy";
            }

            try
            {
                if (!payload.StartsWith("path="))
                {
                    return "status_read_entire|completed_fail";
                }

                string path = payload.Replace("path=", "");
                PATH_SAVE_PCM_IMAGE = path;
                AddUserMessage("Setting PCM Image Save File Path: " + path);

                if (!await ResetDevice() || this.vehicle == null)
                {
                    return "status_read_entire|completed_fail";
                }

                AddUserMessage("Executing read entire...");

                Task<bool> readTask = Task.Run(() => ExecuteReadAsync(path));
                bool success = await AwaitWithPipeProgressAsync(readTask, writer, "status_read_entire");
                return success ? "status_read_entire|completed_success" : "status_read_entire|completed_fail";
            }
            finally
            {
                Interlocked.Exchange(ref activeOperation, 0);
            }
        }

        private async Task<bool> ExecuteReadAsync(string path)
        {
            using (new AwayMode())
            {
                this.cancellationTokenSource = new CancellationTokenSource();
                try
                {
                    if (this.vehicle == null)
                    {
                        AddUserMessage("Abort: Vehicle IS NULL");
                        return false;
                    }

                    PcmType forcedPcmType = PcmType.Undefined;
                    if (FALLBACK_OPERATING_SYSTEM_ID != 0)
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

                    if (string.Equals(path, "STREAM", StringComparison.OrdinalIgnoreCase))
                    {
                        Stream? stream = await readManager.Read((IProgress<ProgressUpdate>?)null, forcedPcmType);
                        if (stream == null)
                        {
                            return false;
                        }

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
            AddUserMessage($"[{title}] {msg}");
            return Task.CompletedTask;
        }

        private Task<bool> PromptForYesNoAsync(string msg, string title)
        {
            AddUserMessage($"[{title}] {msg}");
            if (BYPASS_INDEV_PCM_SUPPORT)
            {
                AddUserMessage("Auto-proceeding (BYPASS_INDEV_PCM_SUPPORT=true).");
                return Task.FromResult(true);
            }

            AddUserMessage("Auto-proceeding in headless CMD mode.");
            return Task.FromResult(true);
        }

        public void SendPipeMessage(StreamWriter writer, string message)
        {
            writer.WriteLine(message);
            writer.Flush();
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
                payload = message.Split('|');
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

        /// <summary>
        /// Main program initialization: welcome message, resets status, processes command line arguments.
        /// </summary>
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

                if (!string.IsNullOrWhiteSpace(o.KernelDir))
                {
                    KernelDirectory = Path.GetFullPath(o.KernelDir);
                    AddUserMessage("Set kernel directory to " + KernelDirectory);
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
                    DEVICE_COM_PORT = o.deviceCom;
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

        protected async Task<bool> ResetDevice()
        {
            DisposeVehicle();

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
                    this.AddUserMessage("Unable to initialize " + this.vehicle.DeviceDescription);
                    LogMessage_YoSelectADifferentDevice();
                    return false;
                }
            }
            catch (Exception exception)
            {
                this.AddUserMessage("Unable to initialize " + this.vehicle.DeviceDescription);
                this.AddDebugMessage(exception.ToString());
                LogMessage_YoSelectADifferentDevice();
                return false;
            }

            if (!this.vehicle.Supports4X)
            {
                DeviceConfiguration.Settings.Enable4xReadWrite = true;
                DeviceConfiguration.Save(this);
            }
            this.vehicle.Enable4xReadWrite = DeviceConfiguration.Settings.Enable4xReadWrite;

            CURRENT_VALID_DEVICE = this.vehicle.DeviceDescription;
            return true;
        }

        private void DisposeVehicle()
        {
            if (this.vehicle != null)
            {
                this.vehicle.Dispose();
                this.vehicle = null;
            }
        }

        public void Dispose()
        {
            DeviceConfiguration.Settings.PropertyChanged -= OnSettingsChanged;
            DisposeVehicle();
            read_memoryStream?.Dispose();
            read_memoryStream = null;
        }

        public void LogMessage_YoSelectADifferentDevice()
        {
            AddUserMessage("No device selected.");
            AddUserMessage("Select another device.");
        }

        public void StatusUpdateActivity(string activity)
        {
            STATUS_ACTIVITY = activity ?? string.Empty;
        }

        public void StatusUpdateTimeRemaining(string remaining)
        {
            STATUS_TIME_REMAINING = remaining ?? string.Empty;
        }

        public void StatusUpdatePercentDone(string percent)
        {
            STATUS_PERCENT_DONE = percent ?? string.Empty;
        }

        public void StatusUpdateRetryCount(string retries)
        {
            STATUS_RETRIES = retries ?? string.Empty;
        }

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
