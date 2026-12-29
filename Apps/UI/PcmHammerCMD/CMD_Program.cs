using System;
using System.Threading;

namespace CMDVersion
{
    static class CMD_Program
    {
        private const string SingleInstanceMutexName = "Global\\PcmHammerCMD_SingleInstance";

        /// <summary>
        /// The main entry point for the cmd application.
        /// Enforces a single running server instance so multiple clients can share
        /// the existing pipe server without colliding.
        /// </summary>
        [STAThread]
        static void Main()
        {
            using var mutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
            if (!createdNew)
            {
                Console.WriteLine("PcmHammerCMD server is already running. Connect directly to pipe 'cmd_pcmhammer_pipe'.");
                return;
            }

            try
            {
                using var app = new CMD_MainNoForm();
                app.Run();
            }
            finally
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }
    }
}
