using System;

namespace CMDVersion
{
    /// <summary>
    /// Options for commandline parameters (self-contained, no external parser package required).
    /// </summary>
    public class CommandLineOptionsExtra
    {
        public string? deviceCat { get; set; }
        public string? deviceType { get; set; }
        public string? deviceCom { get; set; }
        public bool devicesList { get; set; }
        public bool ShowCMDVersion { get; set; }
        public bool HideConsole { get; set; }
        public string? KernelDir { get; set; }
        public string? ForcePcm { get; set; }
        public bool Disable4x { get; set; }
        public bool ForceWriteAllSectors { get; set; }
        public bool Debug { get; set; }
        public bool ShowHelp { get; set; }

        public static bool TryParse(string[] args, out CommandLineOptionsExtra options)
        {
            options = new CommandLineOptionsExtra();
            bool anyMatched = false;

            for (int i = 0; i < args.Length; i++)
            {
                string raw = args[i];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                string arg = raw.Trim();
                string lower = arg.ToLowerInvariant();

                switch (lower)
                {
                    case "--dcat":
                        options.deviceCat = TakeOptionalValue(args, ref i);
                        anyMatched = true;
                        break;

                    case "--dtype":
                        options.deviceType = TakeOptionalValue(args, ref i);
                        anyMatched = true;
                        break;

                    case "--dcom":
                        options.deviceCom = TakeOptionalValue(args, ref i);
                        anyMatched = true;
                        break;

                    case "--dlist":
                        options.devicesList = true;
                        anyMatched = true;
                        break;

                    case "--cmdversion":
                        options.ShowCMDVersion = true;
                        anyMatched = true;
                        break;

                    case "--hideconsole":
                        options.HideConsole = true;
                        anyMatched = true;
                        break;

                    case "--kernel-dir":
                        options.KernelDir = TakeOptionalValue(args, ref i);
                        anyMatched = true;
                        break;

                    case "--force-pcm":
                        options.ForcePcm = TakeOptionalValue(args, ref i);
                        anyMatched = true;
                        break;

                    case "--disable-4x":
                        options.Disable4x = true;
                        anyMatched = true;
                        break;

                    case "--force":
                        options.ForceWriteAllSectors = true;
                        anyMatched = true;
                        break;

                    case "--debug":
                        options.Debug = true;
                        anyMatched = true;
                        break;

                    case "--help":
                    case "-h":
                    case "/?":
                        options.ShowHelp = true;
                        anyMatched = true;
                        break;
                }
            }

            return anyMatched;
        }

        private static string TakeOptionalValue(string[] args, ref int index)
        {
            if (index + 1 < args.Length && !string.IsNullOrEmpty(args[index + 1]) && !args[index + 1].StartsWith("--"))
            {
                return args[++index];
            }

            return string.Empty;
        }

        public static void PrintHelp()
        {
            Console.WriteLine("  --dcat          Device category (string), use '--dlist' to get a list of valid device categories");
            Console.WriteLine("  --dtype         Device type (string), use '--dlist' to get a list of valid device types");
            Console.WriteLine("  --dcom          Device Serial Com Port (string), use '--dlist' to get a list of valid COM ports");
            Console.WriteLine("  --dlist         Returns a list of valid devices");
            Console.WriteLine("  --cmdversion    Display version of CMD build (not PcmHammer version)");
            Console.WriteLine("  --hideconsole   Hides the console window (runs in background until 'quit' is sent via pipe)");
            Console.WriteLine("  --kernel-dir    Directory containing Kernel-*.bin / Loader-*.bin files (defaults to app directory)");
            Console.WriteLine("  --force-pcm     Force a specific PCM type (e.g. P59, P01, E38) instead of auto-detecting by OSID");
            Console.WriteLine("  --disable-4x    Keep VPW at standard (1X) speed instead of switching to 4X");
            Console.WriteLine("  --force         Force writing all in-scope flash sectors even if CRCs already match");
            Console.WriteLine("  --debug         Enable verbose debug logging");
            Console.WriteLine("  --help          Display this help screen");
        }
    }
}
