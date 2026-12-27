using System;
using System.Collections.Generic;

namespace HNAUnlocker.Core
{
    /// <summary>Why a session ended without success; mapped to a stable exit code.</summary>
    public enum SessionFailure
    {
        None,
        GameNotFound,
        Timeout,
        AttachFailed,
        PatchFailed,
        UnsupportedGame,
        RestoreIncomplete,
        NotElevated,
        /// <summary>The process handle lost its rights and could not be reopened.</summary>
        AccessLost
    }

    /// <summary>A failure whose cause is known where it is thrown.</summary>
    public sealed class SessionFailureException : InvalidOperationException
    {
        public SessionFailure Kind { get; }
        public SessionError Detail { get; }
        public SessionFailureException(SessionFailure kind, string message, SessionError detail = null) : base(message)
        {
            Kind = kind;
            Detail = detail;
        }
    }

    /// <summary>
    /// A structured failure for launchers: <see cref="Code"/> is a stable error code, <see cref="Cause"/>
    /// says why a read or write failed (see <see cref="AccessCauses"/>), and the rest locate it.
    /// </summary>
    public sealed record SessionError(string Code, string Cause, int? Win32, string Operation, string Feature,
        string Address, string Message);

    /// <summary>
    /// Process exit codes for scripts and launchers.  These values are a public contract:
    /// never renumber them, only add new ones.
    /// </summary>
    public static class ExitCodes
    {
        public const int Ok = 0;
        public const int InternalError = 1;
        public const int BadArguments = 2;
        public const int GameNotFound = 3;
        public const int Timeout = 4;
        public const int PatchFailed = 5;
        public const int UnsupportedGame = 6;
        public const int Refused = 7;
        public const int NotElevated = 8;
        public const int NotRunning = 9;
        /// <summary>Answer to a forwarded command while patches wait for restoration (since 0.5.0).</summary>
        public const int SessionDegraded = 10;

        /// <summary>Stable machine names, also used as the status file's error codes.</summary>
        public static readonly IReadOnlyDictionary<int, string> Names = new SortedDictionary<int, string>
        {
            [Ok] = "ok",
            [InternalError] = "internal-error",
            [BadArguments] = "bad-arguments",
            [GameNotFound] = "game-not-found",
            [Timeout] = "timeout",
            [PatchFailed] = "patch-failed",
            [UnsupportedGame] = "unsupported-game",
            [Refused] = "refused",
            [NotElevated] = "not-elevated",
            [NotRunning] = "not-running",
            [SessionDegraded] = "session-degraded",
        };

        public static string NameOf(int code) => Names.TryGetValue(code, out string name) ? name : "internal-error";

        public static int FromFailure(SessionFailure failure) => failure switch
        {
            SessionFailure.None => Ok,
            SessionFailure.GameNotFound => GameNotFound,
            SessionFailure.Timeout => Timeout,
            SessionFailure.UnsupportedGame => UnsupportedGame,
            SessionFailure.NotElevated => NotElevated,
            // Attach, patch and incomplete restoration all mean the patches could not be trusted.
            _ => PatchFailed
        };

        /// <summary>The status file's error code: finer than the exit code where it helps.</summary>
        public static string ErrorCodeOf(SessionFailure failure) => failure switch
        {
            SessionFailure.AttachFailed => "attach-failed",
            SessionFailure.RestoreIncomplete => "restore-incomplete",
            SessionFailure.AccessLost => "access-lost",
            _ => NameOf(FromFailure(failure))
        };
    }

    /// <summary>What the headless runner needs from a session; implemented by <see cref="UnlockSession"/>.</summary>
    public interface IUnlockSession
    {
        UnlockConfig Config { get; }
        SessionState State { get; }
        SessionFailure Failure { get; }
        string LastMessage { get; }
        bool IsRunning { get; }
        uint Pid { get; }
        int AppliedValue { get; }
        bool FovInstalled { get; }
        string FovError { get; }
        bool AntiFadeInstalled { get; }
        string AntiFadeError { get; }
        /// <summary>The structured failure, or null.</summary>
        SessionError Error { get; }
        /// <summary>Features whose patches are still in the game because restoring them failed.</summary>
        IReadOnlyList<string> Leftovers { get; }
        /// <summary>Features whose leftover patches from an earlier session were taken over.</summary>
        IReadOnlyList<string> Adopted { get; }
        /// <summary>True once everything was restored after a failure.</summary>
        bool RestoreComplete { get; }
        void Start(uint pid = 0, bool launchIfMissing = false);
        void Stop();
        string EndGame(Action<string> log);
        void ApplyFov();
        void ApplyAntiFade();
    }
}
