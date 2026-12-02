using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

[assembly: AssemblyTitle("DeskHub")]
[assembly: AssemblyDescription("Ultra-lightweight Windows App Hub, Subscription & Auto-Updater")]
[assembly: AssemblyProduct("DeskHub")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace DeskHub
{
    public static class Program
    {
        public const string AppVersion = "1.0.0";
        private const string BaseMutexName = @"Local\DeskHub_SingleInstance_Mutex_v1_";
        private const string BroadcastMessageName = "DeskHub_ActivateExistingInstance_Msg_v1";

        [STAThread]
        public static int Main(string[] args)
        {
            bool startMinimized = false;
            bool selfTestPipe = false;
            if (args != null)
            {
                foreach (string arg in args)
                {
                    if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(arg, "-m", StringComparison.OrdinalIgnoreCase))
                    {
                        startMinimized = true;
                    }
                    else if (string.Equals(arg, "--self-test-pipe", StringComparison.OrdinalIgnoreCase))
                    {
                        selfTestPipe = true;
                    }
                }
            }

            if (selfTestPipe)
            {
                string reportPath = Path.Combine(Path.GetTempPath(), "deskhub-pipe-test.txt");
                try
                {
                    File.WriteAllText(reportPath, BrowserExtensionLoader.SelfTest(), System.Text.Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    File.WriteAllText(reportPath, "FAIL " + ex, System.Text.Encoding.UTF8);
                }
                return 0;
            }

            uint activateMsg = NativeMethods.RegisterWindowMessage(BroadcastMessageName);
            string desktopName = NativeMethods.GetCurrentDesktopName();
            string safeDesktop = desktopName.Replace('\\', '_').Replace('/', '_');
            string mutexName = BaseMutexName + safeDesktop;

            bool createdNew = false;
            Mutex instanceMutex = null;
            try
            {
                instanceMutex = new Mutex(true, mutexName, out createdNew);
            }
            catch
            {
                createdNew = true;
            }

            if (!createdNew)
            {
                if (activateMsg != 0)
                {
                    NativeMethods.PostMessage(NativeMethods.HWND_BROADCAST, activateMsg, IntPtr.Zero, IntPtr.Zero);
                }
                if (instanceMutex != null)
                {
                    instanceMutex.Dispose();
                }
                return 0;
            }

            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

            Application app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            AppController controller = new AppController(app, activateMsg, startMinimized);

            app.DispatcherUnhandledException += delegate(object sender, DispatcherUnhandledExceptionEventArgs e)
            {
                e.Handled = true;
            };

            AppDomain.CurrentDomain.UnhandledException += delegate
            {
                try { controller.Dispose(); } catch { }
            };

            try
            {
                controller.Initialize();
                return app.Run();
            }
            finally
            {
                controller.Dispose();
                if (instanceMutex != null)
                {
                    try { instanceMutex.ReleaseMutex(); } catch { }
                    instanceMutex.Dispose();
                }
            }
        }
    }
}
