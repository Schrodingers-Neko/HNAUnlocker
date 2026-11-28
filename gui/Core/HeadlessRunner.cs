using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HNAUnlocker.Core
{
    public readonly record struct RunningGame(uint Pid, string Path);

    /// <summary>The answer to a command forwarded from another HNAUnlocker invocation.</summary>
    public sealed record ControlReply(int ExitCode, string Message = null, bool ShowWindow = false);

    public sealed class HeadlessTimeouts
    {
        /// <summary>From start until the frame-rate cap is applied.</summary>
        public TimeSpan Game { get; init; } = TimeSpan.FromSeconds(CommandLineOptions.DefaultTimeoutSeconds);
        /// <summary>For restoration after a stop, a timeout or a failure.</summary>
        public TimeSpan Restore { get; init; } = TimeSpan.FromSeconds(30);
        public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(100);
    }

    /// <summary>
    /// Runs one session without any UI: launch or attach, apply, then end when the game exits,
    /// when <c>--stop</c> arrives, or with an error.  Every wait has a deadline, the status file
    /// always gets a final snapshot, and success is reported only after the frame-rate cap was applied.
    /// Settings are never saved in this mode.
    /// </summary>
    public sealed class HeadlessRunner
    {
        private sealed class Request
        {
            public CommandLineOptions Options { get; init; }
            public TaskCompletionSource<ControlReply> Reply { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private readonly UnlockConfig _config;
        private readonly CommandLineOptions _options;
        private readonly Func<UnlockConfig, IUnlockSession> _createSession;
        private readonly Func<IReadOnlyList<RunningGame>> _findRunningGames;
        private readonly Func<string, bool> _gameExists;
        private readonly StatusFile _status;
        private readonly HeadlessTimeouts _timeouts;
        private readonly Action<string> _log;
        private readonly ConcurrentQueue<Request> _requests = new();
        private readonly List<Request> _stopRequests = new();
        private StatusSnapshot _lastPublished;
        private volatile bool _finished;

        public string FinalMessage { get; private set; }
        public string FinalErrorCode { get; private set; }

        public HeadlessRunner(UnlockConfig config, CommandLineOptions options,
            Func<UnlockConfig, IUnlockSession> createSession, Func<IReadOnlyList<RunningGame>> findRunningGames,
            Func<string, bool> gameExists, StatusFile status, HeadlessTimeouts timeouts, Action<string> log = null)
        {
            _config = (config ?? throw new ArgumentNullException(nameof(config))).Clone();
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _createSession = createSession ?? throw new ArgumentNullException(nameof(createSession));
            _findRunningGames = findRunningGames ?? throw new ArgumentNullException(nameof(findRunningGames));
            _gameExists = gameExists ?? throw new ArgumentNullException(nameof(gameExists));
            _status = status;
            _timeouts = timeouts ?? new HeadlessTimeouts();
            _log = log;
        }

        /// <summary>Thread-safe entry for commands forwarded by a second invocation.</summary>
        public Task<ControlReply> Submit(CommandLineOptions options)
        {
            if (_finished) return Task.FromResult(new ControlReply(ExitCodes.Refused, L10n.T("Cli.Headless.Ended")));
            if (options == null || !(options.Stop || options.IsValueChangeOnly))
                return Task.FromResult(new ControlReply(ExitCodes.Refused, L10n.T("Cli.Headless.RefusedForwarded")));
            var request = new Request { Options = options };
            _requests.Enqueue(request);
            // A request queued just as the run finished must still be answered.
            if (_finished) RejectQueued();
            return request.Reply.Task;
        }

        public int Run()
        {
            DateTime started = DateTime.UtcNow;
            Publish(new StatusSnapshot { State = StatusStates.Starting, RequestedFps = _config.TargetFramerate });
            ApplyValues(_options, session: null);
            _config.UseMobileUI = false;

            string game = _options.GamePath ?? _config.ProcessPath;
            if (!_gameExists(game))
                return Finish(ExitCodes.GameNotFound, "game-not-found", L10n.T("Cli.Headless.GameNotFound", game ?? string.Empty),
                    StatusStates.Error, null);
            _config.ProcessPath = game;

            uint pid = 0;
            if (_options.Action == CommandLineAction.Attach)
            {
                IEnumerable<RunningGame> running = _findRunningGames() ?? Array.Empty<RunningGame>();
                if (_options.GamePath != null)
                    running = running.Where(candidate => string.Equals(candidate.Path, _options.GamePath, StringComparison.OrdinalIgnoreCase));
                RunningGame[] matches = running.ToArray();
                if (matches.Length == 0)
                    return Finish(ExitCodes.GameNotFound, "game-not-found", L10n.T("Cli.Headless.NoRunningGame"), StatusStates.Error, null);
                if (matches.Length > 1)
                    return Finish(ExitCodes.GameNotFound, "game-not-found", L10n.T("Cli.Headless.SeveralRunningGames"), StatusStates.Error, null);
                pid = matches[0].Pid;
            }

            IUnlockSession session;
            try
            {
                session = _createSession(_config);
                session.Start(pid, launchIfMissing: _options.Action == CommandLineAction.Launch);
            }
            catch (Exception ex)
            {
                return Finish(ExitCodes.PatchFailed, "attach-failed", ex.Message, StatusStates.Error, null);
            }

            DateTime gameDeadline = started + _timeouts.Game;
            DateTime? restoreDeadline = null, failedSince = null;
            bool applied = false, timedOut = false;
            while (true)
            {
                DateTime now = DateTime.UtcNow;
                DrainRequests(session, ref restoreDeadline);
                SessionState state = session.State;
                if (state == SessionState.Active) applied = true;
                bool stopping = restoreDeadline != null;
                Publish(Snapshot(session, stopping ? StatusStates.Stopping : MapState(state)));

                if (!session.IsRunning)
                {
                    if (timedOut)
                        return Finish(ExitCodes.Timeout, "timeout", L10n.T("Cli.Headless.Timeout", (int)_timeouts.Game.TotalSeconds),
                            StatusStates.Error, session);
                    if (_stopRequests.Count > 0)
                    {
                        bool restored = state == SessionState.Idle || state == SessionState.GameExited;
                        return restored
                            ? Finish(ExitCodes.Ok, null, L10n.T("Cli.Headless.Stopped"), StatusStates.Stopped, session)
                            : Finish(ExitCodes.PatchFailed, "restore-incomplete", session.LastMessage, StatusStates.Error, session);
                    }
                    switch (state)
                    {
                        case SessionState.GameExited when applied:
                            return Finish(ExitCodes.Ok, null, L10n.T("Cli.Headless.GameExited"), StatusStates.GameExited, session);
                        case SessionState.GameExited:
                            return Finish(ExitCodes.PatchFailed, "attach-failed", L10n.T("Cli.Headless.ExitedBeforeApplied"),
                                StatusStates.Error, session);
                        case SessionState.Failed:
                        {
                            SessionFailure failure = session.Failure == SessionFailure.None ? SessionFailure.PatchFailed : session.Failure;
                            return Finish(ExitCodes.FromFailure(failure), ExitCodes.ErrorCodeOf(failure), session.LastMessage,
                                StatusStates.Error, session);
                        }
                        default:
                            return applied
                                ? Finish(ExitCodes.Ok, null, L10n.T("Cli.Headless.Stopped"), StatusStates.Stopped, session)
                                : Finish(ExitCodes.PatchFailed, "attach-failed", session.LastMessage, StatusStates.Error, session);
                    }
                }

                // Restoration is bounded: the worker keeps retrying, but this process stops waiting.
                if (restoreDeadline is DateTime deadline && now >= deadline)
                    return Finish(ExitCodes.PatchFailed, "restore-incomplete", L10n.T("Cli.Headless.RestoreIncomplete"),
                        StatusStates.Error, session);
                if (state == SessionState.Failed)
                {
                    failedSince ??= now;
                    if (now - failedSince.Value >= _timeouts.Restore)
                        return Finish(ExitCodes.PatchFailed, "restore-incomplete", session.LastMessage, StatusStates.Error, session);
                }
                if (!applied && !stopping && now >= gameDeadline)
                {
                    timedOut = true;
                    _log?.Invoke(L10n.T("Cli.Headless.Timeout", (int)_timeouts.Game.TotalSeconds));
                    session.Stop();
                    restoreDeadline = now + _timeouts.Restore;
                }
                Thread.Sleep(_timeouts.Poll);
            }
        }

        private void DrainRequests(IUnlockSession session, ref DateTime? restoreDeadline)
        {
            while (_requests.TryDequeue(out Request request))
            {
                if (request.Options.Stop)
                {
                    _stopRequests.Add(request);
                    if (restoreDeadline == null)
                    {
                        _log?.Invoke(L10n.T("Cli.Headless.StopRequested"));
                        session.Stop();
                        restoreDeadline = DateTime.UtcNow + _timeouts.Restore;
                    }
                    continue;
                }
                if (restoreDeadline != null)
                {
                    request.Reply.TrySetResult(new ControlReply(ExitCodes.Refused, L10n.T("Cli.Headless.Stopping")));
                    continue;
                }
                ApplyValues(request.Options, session);
                request.Reply.TrySetResult(new ControlReply(ExitCodes.Ok, L10n.T("Cli.Headless.ValuesApplied")));
            }
        }

        private void ApplyValues(CommandLineOptions options, IUnlockSession session)
        {
            if (options.Fps is int fps) _config.TargetFramerate = fps;
            if (options.Fov is double fov)
            {
                _config.FovDelta = fov;
                session?.ApplyFov();
            }
            if (options.AntiFade is bool antiFade)
            {
                _config.DisableCameraFade = antiFade;
                session?.ApplyAntiFade();
            }
            if (options.GameArguments.Count > 0) _config.GameArguments = options.GameArguments.ToArray();
            // A running session reads the live config object it was created with.
            if (session != null && !ReferenceEquals(session.Config, _config))
            {
                if (options.Fps is int f) session.Config.TargetFramerate = f;
                if (options.Fov is double d) session.Config.FovDelta = d;
                if (options.AntiFade is bool a) session.Config.DisableCameraFade = a;
            }
        }

        internal static string MapState(SessionState state) => state switch
        {
            SessionState.WaitingForGame => StatusStates.WaitingForGame,
            SessionState.Patching => StatusStates.Attached,
            SessionState.Active => StatusStates.Applied,
            SessionState.GameExited => StatusStates.GameExited,
            SessionState.Failed => StatusStates.Error,
            _ => StatusStates.Starting
        };

        internal StatusSnapshot Snapshot(IUnlockSession session, string state)
        {
            UnlockConfig config = session?.Config ?? _config;
            bool active = session?.State == SessionState.Active;
            double fov = config.FovDelta;
            bool antiFade = config.DisableCameraFade;
            string fovStatus, antiFadeStatus;
            if (!string.IsNullOrEmpty(session?.FovError)) fovStatus = FeatureStates.Unavailable;
            else if (fov == 0 && session?.FovInstalled != true) fovStatus = FeatureStates.Off;
            else if (active && fov != 0 && session.FovInstalled) fovStatus = FeatureStates.Active;
            else fovStatus = FeatureStates.Pending;
            if (!string.IsNullOrEmpty(session?.AntiFadeError)) antiFadeStatus = FeatureStates.Unavailable;
            else if (!antiFade && session?.AntiFadeInstalled != true) antiFadeStatus = FeatureStates.Off;
            else if (active && antiFade && session.AntiFadeInstalled) antiFadeStatus = FeatureStates.Active;
            else antiFadeStatus = FeatureStates.Pending;
            return new StatusSnapshot
            {
                State = state,
                GamePid = session != null && session.Pid != 0 ? session.Pid : null,
                RequestedFps = config.TargetFramerate,
                AppliedFps = active ? session.AppliedValue : null,
                RequestedFov = fov,
                AppliedFov = fovStatus == FeatureStates.Active ? fov : fovStatus == FeatureStates.Off ? 0 : null,
                FovStatus = fovStatus,
                FovError = string.IsNullOrEmpty(session?.FovError) ? null : session.FovError,
                RequestedAntiFade = antiFade,
                AppliedAntiFade = antiFadeStatus == FeatureStates.Active ? true : antiFadeStatus == FeatureStates.Off ? false : null,
                AntiFadeStatus = antiFadeStatus,
                AntiFadeError = string.IsNullOrEmpty(session?.AntiFadeError) ? null : session.AntiFadeError,
                Message = string.IsNullOrEmpty(session?.LastMessage) ? null : session.LastMessage,
            };
        }

        /// <summary>Every distinct snapshot, final one included; for tests and diagnostics.</summary>
        internal Action<StatusSnapshot> Published { get; set; }

        private void Publish(StatusSnapshot snapshot)
        {
            if (snapshot == _lastPublished) return;
            Published?.Invoke(snapshot);
            if (_status == null) { _lastPublished = snapshot; return; }
            if (_status.Write(snapshot, DateTimeOffset.UtcNow)) _lastPublished = snapshot;
        }

        private int Finish(int exitCode, string errorCode, string message, string state, IUnlockSession session)
        {
            _finished = true;
            FinalMessage = message;
            FinalErrorCode = errorCode;
            StatusSnapshot snapshot = Snapshot(session, state) with
            {
                Final = true,
                ExitCode = exitCode,
                ErrorCode = errorCode,
                ErrorMessage = errorCode == null ? null : message,
                Message = message,
            };
            Published?.Invoke(snapshot);
            // The final snapshot matters most: allow a few extra attempts.
            if (_status != null)
                for (int attempt = 0; attempt < 3 && !_status.Write(snapshot, DateTimeOffset.UtcNow); attempt++)
                    Thread.Sleep(50);
            _log?.Invoke(L10n.T("Cli.Headless.Finished", exitCode, ExitCodes.NameOf(exitCode), message ?? string.Empty));
            foreach (Request stop in _stopRequests)
                stop.Reply.TrySetResult(new ControlReply(exitCode, message));
            RejectQueued();
            return exitCode;
        }

        private void RejectQueued()
        {
            while (_requests.TryDequeue(out Request request))
                request.Reply.TrySetResult(request.Options.Stop
                    ? new ControlReply(ExitCodes.Ok, L10n.T("Cli.Headless.Ended"))
                    : new ControlReply(ExitCodes.Refused, L10n.T("Cli.Headless.Ended")));
        }

        /// <summary>Running NexusAnima.exe processes whose executable path can be read.</summary>
        public static IReadOnlyList<RunningGame> FindRunningGames()
        {
            var games = new List<RunningGame>();
            foreach (uint pid in TargetProcess.FindProcessIds("NexusAnima.exe"))
            {
                try
                {
                    var module = TargetProcess.FindMainModule(pid);
                    if (!string.IsNullOrWhiteSpace(module.Path)) games.Add(new RunningGame(pid, Path.GetFullPath(module.Path)));
                }
                catch (Exception) { /* An inaccessible process is not a candidate. */ }
            }
            return games;
        }

        /// <summary>Default check for the configured game: an existing NexusAnima.exe.</summary>
        public static bool IsGameFile(string path) =>
            !string.IsNullOrWhiteSpace(path) && File.Exists(path)
            && string.Equals(Path.GetFileName(path), "NexusAnima.exe", StringComparison.OrdinalIgnoreCase);
    }
}
