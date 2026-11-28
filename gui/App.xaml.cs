using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using HNAUnlocker.Core;

namespace HNAUnlocker
{
    /// <summary>
    /// Window mode only.  <see cref="Program.Main"/> has already handled elevation, the single-instance
    /// mutex and forwarding to a running instance before this class is created.
    /// </summary>
    public partial class App : Application
    {
        private Window _window;
        private InstallerRunningGuard _installerRunningGuard;

        public App()
        {
            UnhandledException += (_, e) =>
            {
                WriteLog("Application.UnhandledException", e.Exception);
                e.Handled = false;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                WriteLog("AppDomain.UnhandledException", e.ExceptionObject as Exception);
            InitializeComponent();
        }

        protected override void OnLaunched(LaunchActivatedEventArgs args)
        {
            try
            {
                if (_window != null) { _window.Activate(); return; }
                try { _installerRunningGuard = new InstallerRunningGuard(); }
                catch (Exception)
                {
                    MessageBoxW(IntPtr.Zero,
                        L10n.T("Updates.InstallGuardFailed"),
                        "HNAUnlocker", 0x10);
                    throw;
                }
                AppDomain.CurrentDomain.ProcessExit += (_, __) => _installerRunningGuard.Dispose();
                var window = new MainWindow(Program.StartupArguments);
                window.Closed += (_, __) => Program.ReleaseInstance();
                _window = window;
                window.Activate();
                window.OnOpened();
            }
            catch (Exception ex)
            {
                WriteLog("OnLaunched / MainWindow", ex);
                throw;
            }
        }

        internal static void WriteLog(string stage, string message)
        {
            UnlockConfig.AppendLog(stage, message);
        }

        internal static void WriteLog(string stage, Exception ex)
        {
            UnlockConfig.AppendLog(stage, ex?.Message ?? "(none)", ex);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int MessageBoxW(IntPtr window, string text, string caption, uint type);
    }
}
