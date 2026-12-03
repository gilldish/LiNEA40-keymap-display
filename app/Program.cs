using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace LiNEA40KeymapDisplay
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            // Per-monitor v2 DPI awareness. On .NET Framework there is no
            // Application.SetHighDpiMode; the app.manifest declares it, and
            // this call (before any window exists) is the belt-and-braces
            // equivalent — if the manifest already applied it, the call
            // simply fails and is ignored.
            TrySetPerMonitorDpiAwareness();

            // Single instance: a second launch simply exits.
            using (var mutex = new Mutex(true, "LiNEA40KeymapDisplay.SingleInstance", out bool createdNew))
            {
                if (!createdNew)
                {
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
        }

        // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (HANDLE)-4
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        private static void TrySetPerMonitorDpiAwareness()
        {
            try
            {
                SetProcessDpiAwarenessContext(new IntPtr(-4));
            }
            catch
            {
                // Older Windows without the API: the manifest still applies.
            }
        }
    }
}
