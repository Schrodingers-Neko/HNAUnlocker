using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32.SafeHandles;

namespace HNAUnlocker.Core
{
    internal static class GameProcessExit
    {
        internal static RunningGame Identify(uint pid, IntPtr handle) =>
            new(pid, ControlChannel.GetExecutablePath(handle),
                Native.GetProcessTimes(handle, out long created, out _, out _, out _) ? DateTime.FromFileTimeUtc(created) : null);

        internal static string End(RunningGame expected, Action<string> log)
        {
            if (expected.Pid == 0) return null;
            // Keep the process object alive in Windows so its PID cannot be reused during the close and wait.
            using var handle = new SafeProcessHandle(Native.OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */,
                false, expected.Pid), ownsHandle: true);
            Process game;
            try { game = Process.GetProcessById(checked((int)expected.Pid)); }
            catch (ArgumentException) { return null; } // Already exited.
            using var process = game;
            try
            {
                if (process.HasExited) return null;
                if (handle.IsInvalid) return L10n.T("Runtime.EndGame.IdentityChanged");
                return End(expected, Identify(expected.Pid, handle.DangerousGetHandle()),
                    () => process.CloseMainWindow(), process.WaitForExit, process.Kill, log);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                if (!handle.IsInvalid && Native.GetExitCodeProcess(handle.DangerousGetHandle(), out uint code) != 0 && code != 259)
                    return null;
                return L10n.T("Runtime.EndGame.Failed", ex.Message);
            }
        }

        internal static string End(RunningGame expected, RunningGame actual, Action closeWindow,
            Func<int, bool> waitForExit, Action kill, Action<string> log)
        {
            if (expected.Pid != actual.Pid || expected.StartTime == null || expected.StartTime != actual.StartTime
                || !string.Equals(Path.GetFileName(expected.Path), "NexusAnima.exe", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(expected.Path, actual.Path, StringComparison.OrdinalIgnoreCase))
                return L10n.T("Runtime.EndGame.IdentityChanged");

            closeWindow();
            if (!waitForExit(15000))
            {
                kill();
                log?.Invoke(L10n.T("Runtime.EndGame.Forced", expected.Pid));
            }
            return null;
        }
    }
}
