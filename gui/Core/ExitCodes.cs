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
        NotElevated
    }

    /// <summary>A failure whose cause is known where it is thrown.</summary>
    public sealed class SessionFailureException : InvalidOperationException
    {
        public SessionFailure Kind { get; }
        public SessionFailureException(SessionFailure kind, string message) : base(message) { Kind = kind; }
    }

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
        void Start(uint pid = 0, bool launchIfMissing = false);
        void Stop();
        void ApplyFov();
        void ApplyAntiFade();
    }
}
