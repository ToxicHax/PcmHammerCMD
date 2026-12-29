using System;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace CMDVersion
{
    /// <summary>
    /// Hosts a Windows system tray icon on a dedicated STA thread so the user can always
    /// see that the background PcmHammerCMD server is running, toggle the console window,
    /// or stop the server cleanly even if a client app crashes.
    /// </summary>
    public class CMD_TrayIcon : IDisposable
    {
        private readonly Action onToggleConsole;
        private readonly Action onStopServer;
        private readonly Func<bool> isBusyCheck;
        private Thread? trayThread;
        private NotifyIcon? notifyIcon;
        private ApplicationContext? appContext;
        private bool disposed;

        public CMD_TrayIcon(Action onToggleConsole, Action onStopServer, Func<bool> isBusyCheck)
        {
            this.onToggleConsole = onToggleConsole;
            this.onStopServer = onStopServer;
            this.isBusyCheck = isBusyCheck;
        }

        public void Start()
        {
            trayThread = new Thread(RunTrayThread)
            {
                IsBackground = true,
                Name = "PcmHammerCMD_TrayIcon"
            };
            trayThread.SetApartmentState(ApartmentState.STA);
            trayThread.Start();
        }

        private void RunTrayThread()
        {
            try
            {
                Application.EnableVisualStyles();

                Icon? appIcon = null;
                try
                {
                    string exePath = Assembly.GetExecutingAssembly().Location;
                    if (!string.IsNullOrEmpty(exePath))
                    {
                        appIcon = Icon.ExtractAssociatedIcon(exePath);
                    }
                }
                catch { }

                var menu = new ContextMenuStrip();

                var toggleItem = new ToolStripMenuItem("Show / Hide Console");
                toggleItem.Click += (s, e) => onToggleConsole();

                var stopItem = new ToolStripMenuItem("Stop CMD PCM Hammer Server");
                stopItem.Click += (s, e) =>
                {
                    if (isBusyCheck())
                    {
                        var confirm = MessageBox.Show(
                            "A PCM read or write operation is currently in progress!\n\nStopping the server now could damage or brick the connected PCM.\nAre you sure you want to stop the server?",
                            "PcmHammerCMD - Operation In Progress",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Warning,
                            MessageBoxDefaultButton.Button2);

                        if (confirm != DialogResult.Yes)
                        {
                            return;
                        }
                    }

                    onStopServer();
                };

                menu.Items.Add(toggleItem);
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(stopItem);

                notifyIcon = new NotifyIcon
                {
                    Icon = appIcon ?? SystemIcons.Application,
                    Text = "PcmHammerCMD Pipe Server",
                    ContextMenuStrip = menu,
                    Visible = true
                };

                notifyIcon.DoubleClick += (s, e) => onToggleConsole();

                appContext = new ApplicationContext();
                Application.Run(appContext);
            }
            catch
            {
                // Ignore tray UI errors on non-interactive sessions.
            }
            finally
            {
                CleanupIcon();
            }
        }

        private void CleanupIcon()
        {
            try
            {
                if (notifyIcon != null)
                {
                    notifyIcon.Visible = false;
                    notifyIcon.Dispose();
                    notifyIcon = null;
                }
            }
            catch { }
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;

            try
            {
                appContext?.ExitThread();
            }
            catch { }

            CleanupIcon();
        }
    }
}
