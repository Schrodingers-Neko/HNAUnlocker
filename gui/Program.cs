using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using HNAUnlocker.Core;

namespace HNAUnlocker
{
    /// <summary>
    /// Entry point.  Everything a launcher can ask without a window is handled here before WinUI
    /// starts: --version and --capabilities answer without elevation, headless sessions never
    /// create a window, and a second invocation hands its command line to the running instance.
    /// </summary>
    public static class Program
    {
        /// <summary>Marks the copy relaunched through the UAC prompt, so it never relaunches again.</summary>
        private const string ElevatedRelaunch = "--elevated-relaunch";
        internal const string InstanceMutexName = "HNAUnlocker";

        private static Mutex _instance;
        private static bool _ownsInstance;

        /// <summary>The command line the window starts with (window mode only).</summary>
        internal static string[] StartupArguments { get; private set; } = Array.Empty<string>();

        internal static string AppVersion
        {
            get
            {
                var assembly = System.Reflection.Assembly.GetExecutingAssembly();
                string value = null;
                object[] attributes = assembly.GetCustomAttributes(
                    typeof(System.Reflection.AssemblyInformationalVersionAttribute), inherit: false);
                if (attributes.Length > 0)
                    value = ((System.Reflection.AssemblyInformationalVersionAttribute)attributes[0]).InformationalVersion;
                if (string.IsNullOrWhiteSpace(value))
                    value = assembly.GetName().Version?.ToString() ?? L10n.T("Ui.UnknownVersion");
                int build = value.IndexOf('+');
                return build > 0 ? value[..build] : value;
            }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            try { return Run(args ?? Array.Empty<string>()); }
            catch (Exception ex)
            {
                App.WriteLog("Program.Main", ex);
                ConsoleOutput.Error(ex.Message);
                return ExitCodes.InternalError;
            }
            finally { ReleaseInstance(); }
        }

        private static int Run(string[] raw)
        {
            // A launcher reading our redirected output must see end-of-file when this process exits,
            // not when the game exits: never let the game inherit our stdin/stdout/stderr.
            ConsoleOutput.KeepFromChildProcesses();
            bool relaunched = raw.Length > 0 && raw[0] == ElevatedRelaunch;
            string[] args = relaunched ? raw.Skip(1).ToArray() : raw;
            bool parsed = CommandLineOptions.TryParse(args, out var options, out var error);
            bool machine = parsed ? options.IsMachineMode : CommandLineOptions.LooksLikeMachineMode(args);

            // Read-only answers: no elevation, no instance mutex, no settings, no game access.
            if (parsed && options.PrintVersion)
            {
                ConsoleOutput.Out(AppVersion + Environment.NewLine);
                return ExitCodes.Ok;
            }
            if (parsed && options.PrintCapabilities)
            {
                ConsoleOutput.Out(Capabilities.ToJson(AppVersion) + Environment.NewLine);
                return ExitCodes.Ok;
            }

            LoadLanguage();
            if (!parsed && machine)
            {
                ConsoleOutput.Error(error.Message + Environment.NewLine);
                return ExitCodes.BadArguments;
            }

            if (!IsElevated())
            {
                if (machine)
                {
                    // Machine mode never raises a UAC prompt; the caller must already be elevated.
                    ConsoleOutput.Error(L10n.T("Cli.NotElevated") + Environment.NewLine);
                    return ExitCodes.NotElevated;
                }
                if (relaunched)
                {
                    MessageBoxW(IntPtr.Zero, L10n.T("Cli.ElevationFailed"), "HNAUnlocker", 0x10);
                    return ExitCodes.NotElevated;
                }
                return RelaunchElevated(args);
            }

            _instance = new Mutex(true, InstanceMutexName, out _ownsInstance);
            if (!_ownsInstance)
            {
                _instance.Dispose();
                _instance = null;
                return ForwardToRunningInstance(args, parsed ? options : null, machine);
            }

            if (parsed && options.StopsSession)
            {
                ConsoleOutput.Error(L10n.T("Cli.NothingToStop") + Environment.NewLine);
                return ExitCodes.NotRunning;
            }
            if (parsed && options.Headless) return RunHeadless(options, args);

            // Window mode: an invalid command line is shown in the window, as in 0.3.0.
            StartupArguments = args;
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Microsoft.UI.Xaml.Application.Start(_ =>
            {
                var context = new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                    Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                new App();
            });
            return ExitCodes.Ok;
        }

        /// <summary>Released on the thread that took it: the main thread, which also runs the window.</summary>
        internal static void ReleaseInstance()
        {
            if (_instance == null) return;
            try { if (_ownsInstance) _instance.ReleaseMutex(); }
            catch (ApplicationException) { }
            _ownsInstance = false;
            _instance.Dispose();
            _instance = null;
        }

        private static void LoadLanguage()
        {
            try { L10n.SetLanguage(UnlockConfig.Load().Language); }
            catch (Exception) { /* Fall back to the system language. */ }
        }

        internal static bool IsElevated()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        private static int RelaunchElevated(string[] args)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath ?? System.IO.Path.Combine(AppContext.BaseDirectory, "HNAUnlocker.exe"))
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = CommandLineOptions.Join(new[] { ElevatedRelaunch }.Concat(args)),
                WorkingDirectory = Environment.CurrentDirectory,
            };
            try
            {
                Process.Start(start)?.Dispose();
                return ExitCodes.Ok;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: UAC declined
            {
                return ExitCodes.NotElevated;
            }
        }

        // ------------------------------------------------------------------ second invocation
        private static int ForwardToRunningInstance(string[] args, CommandLineOptions options, bool machine)
        {
            TimeSpan replyTimeout = options?.StopsSession == true
                ? ControlChannel.HandlerTimeout + TimeSpan.FromSeconds(15) : TimeSpan.FromSeconds(20);
            string self = Environment.ProcessPath;
            ControlReply reply = ControlChannel.Send(ControlChannel.DefaultPipeName, args, replyTimeout,
                serverPid => ControlChannel.IsSameExecutable(serverPid, self));
            if (reply == null)
            {
                if (machine)
                {
                    ConsoleOutput.Error(L10n.T("Cli.Forward.Unavailable") + Environment.NewLine);
                    return ExitCodes.Refused;
                }
                // An instance without the control channel: the 0.3.0 hand-off, best effort.
                TrayIcon.RestoreExisting(args);
                return ExitCodes.Ok;
            }
            if (reply.ShowWindow && options?.Minimized != true) TrayIcon.RestoreExisting();
            if (reply.ExitCode != ExitCodes.Ok)
            {
                ConsoleOutput.Error((reply.Message ?? ExitCodes.NameOf(reply.ExitCode)) + Environment.NewLine);
                // A person double-clicking the app while a launcher's headless session runs gets an
                // explanation.  Anything with arguments may come from a launcher, which must never block.
                if (args.Length == 0 && !reply.ShowWindow && !string.IsNullOrEmpty(reply.Message))
                    MessageBoxW(IntPtr.Zero, reply.Message, "HNAUnlocker", 0x40);
            }
            return reply.ExitCode;
        }

        // ------------------------------------------------------------------ headless
        private static int RunHeadless(CommandLineOptions options, string[] args)
        {
            InstallerRunningGuard installerGuard = null;
            try { installerGuard = new InstallerRunningGuard(); }
            catch (Exception ex) { App.WriteLog("Headless installer guard", ex); }
            try
            {
                UnlockConfig config = UnlockConfig.Load();
                config.Normalize();
                App.WriteLog("Headless", L10n.T("Cli.LogHeadlessStart", AppVersion, CommandLineOptions.Join(args)));
                StatusFile status = options.StatusFile == null ? null
                    : new StatusFile(options.StatusFile, AppVersion, Environment.ProcessId);
                var runner = new HeadlessRunner(config, options, CreateSession, HeadlessRunner.FindRunningGames,
                    HeadlessRunner.IsGameFile, status,
                    new HeadlessTimeouts { Game = TimeSpan.FromSeconds(options.EffectiveTimeoutSeconds) },
                    message => App.WriteLog("Headless", message));
                using var server = new ControlServer(ControlChannel.DefaultPipeName, forwarded =>
                {
                    if (!CommandLineOptions.TryParse(forwarded, out var request, out var requestError))
                        return System.Threading.Tasks.Task.FromResult(new ControlReply(ExitCodes.BadArguments, requestError.Message));
                    return runner.Submit(request);
                });
                server.Start();
                int code = runner.Run();
                server.Stop(TimeSpan.FromSeconds(3));
                if (code != ExitCodes.Ok && !string.IsNullOrEmpty(runner.FinalMessage))
                    ConsoleOutput.Error(runner.FinalMessage + Environment.NewLine);
                return code;
            }
            finally { installerGuard?.Dispose(); }
        }

        private static IUnlockSession CreateSession(UnlockConfig config)
        {
            var session = new UnlockSession(config);
            session.Changed += (state, message) =>
            {
                if (message != null) App.WriteLog("Session", state + ": " + message);
            };
            return session;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int MessageBoxW(IntPtr window, string text, string caption, uint type);
    }

    /// <summary>
    /// Writes to the caller's stdout/stderr.  A GUI-subsystem process has no console of its own:
    /// redirected handles (pipes, files) are used as they are; otherwise the parent's console, if any.
    /// </summary>
    internal static class ConsoleOutput
    {
        private const int StdOutput = -11, StdError = -12;
        private static IntPtr _console = IntPtr.Zero;
        private static bool _triedAttach;

        public static void Out(string text) => Write(StdOutput, text);
        public static void Error(string text) => Write(StdError, text);

        /// <summary>Clears the inherit flag on the standard handles; this process keeps using them.</summary>
        public static void KeepFromChildProcesses()
        {
            foreach (int which in new[] { -10 /* STD_INPUT_HANDLE */, StdOutput, StdError })
            {
                IntPtr handle = GetStdHandle(which);
                if (handle != IntPtr.Zero && handle != new IntPtr(-1))
                    SetHandleInformation(handle, 1 /* HANDLE_FLAG_INHERIT */, 0);
            }
        }

        private static void Write(int which, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                IntPtr handle = GetStdHandle(which);
                if (handle == IntPtr.Zero || handle == new IntPtr(-1)) handle = ParentConsole();
                if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return;
                if (GetFileType(handle) == 2 /* FILE_TYPE_CHAR */ && GetConsoleMode(handle, out _))
                {
                    WriteConsoleW(handle, text, (uint)text.Length, out _, IntPtr.Zero);
                    return;
                }
                byte[] bytes = new UTF8Encoding(false).GetBytes(text);
                WriteFile(handle, bytes, (uint)bytes.Length, out _, IntPtr.Zero);
            }
            catch (Exception) { /* Output is best effort; the exit code is the contract. */ }
        }

        private static IntPtr ParentConsole()
        {
            if (_triedAttach) return _console;
            _triedAttach = true;
            if (!AttachConsole(-1 /* ATTACH_PARENT_PROCESS */)) return IntPtr.Zero;
            _console = CreateFileW("CONOUT$", 0x40000000 /* GENERIC_WRITE */, 2 /* FILE_SHARE_WRITE */,
                IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero);
            return _console;
        }

        [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int which);
        [DllImport("kernel32.dll")] private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
        [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern bool GetConsoleMode(IntPtr handle, out uint mode);
        [DllImport("kernel32.dll")] private static extern bool AttachConsole(int processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool WriteConsoleW(IntPtr handle, string text, uint length, out uint written, IntPtr reserved);
        [DllImport("kernel32.dll")]
        private static extern bool WriteFile(IntPtr handle, byte[] buffer, uint length, out uint written, IntPtr overlapped);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition,
            uint flags, IntPtr template);
    }
}
