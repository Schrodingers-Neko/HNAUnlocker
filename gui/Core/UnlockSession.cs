using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace HNAUnlocker.Core
{
    /// <summary>
    /// <see cref="Degraded"/>: the session failed or was stopped, restoring did not succeed, and patches
    /// are still inside the running game.  The worker keeps retrying until restored or the game exits.
    /// </summary>
    public enum SessionState { Idle, WaitingForGame, Patching, Active, Failed, GameExited, Degraded }

    /// <summary>One worker owns all target memory and hook changes, including teardown.</summary>
    public sealed class UnlockSession : IUnlockSession, IDisposable
    {
        public UnlockConfig Config { get; }
        public SessionState State { get; private set; } = SessionState.Idle;
        /// <summary>Why the last run failed; <see cref="SessionFailure.None"/> while running or after success.</summary>
        public SessionFailure Failure { get; private set; }
        public SessionError Error { get; private set; }
        public IReadOnlyList<string> Leftovers { get; private set; } = Array.Empty<string>();
        public IReadOnlyList<string> Adopted => _adoptedAntiFade ? new[] { "antiFade" } : Array.Empty<string>();
        public bool RestoreComplete { get; private set; }
        /// <summary>Delays between reopen attempts after the handle lost its rights (18 s in total).</summary>
        internal static readonly int[] ReopenDelaysMs = { 1000, 2000, 5000, 10000 };
        private bool _accessRecoveryTried, _adoptedAntiFade;
        public string LastMessage { get; private set; } = "";
        public ulong CapAddress { get; private set; }
        public ulong CapRva { get; private set; }
        public int OriginalValue { get; private set; }
        public int AppliedValue { get; private set; }
        public int ReapplyCount { get; private set; }
        public uint Pid { get; private set; }
        public FovStatistics FovStatistics { get; private set; }
        public bool FovInstalled { get; private set; }
        public string FovError { get; private set; } = "";
        public bool AntiFadeInstalled { get; private set; }
        public string AntiFadeError { get; private set; } = "";
        internal SessionDiagnostics Diagnostics { get; } = new();
        // A null message refreshes feature snapshots only; LastMessage keeps the last diagnostic.
        public event Action<SessionState, string> Changed;
        private static readonly TimeSpan FeatureRetryInterval = TimeSpan.FromSeconds(5);
        private readonly object _lifecycle = new();
        private readonly HashSet<string> _fovMessages = new(StringComparer.Ordinal);
        private readonly HashSet<string> _antiFadeMessages = new(StringComparer.Ordinal);
        private TargetProcess _proc;
        private ResolvedGameBuild _build;
        private UnlockConfig _launchConfig;
        private CancellationTokenSource _cts;
        private Task _worker;
        private RunningGame _gameIdentity;
        private FovPatcher _fov;
        private AntiFadePatcher _antiFade;
        private int _fovRevision, _antiFadeRevision;
        private int _seenFovRevision = -1, _seenAntiFadeRevision = -1;
        private bool _capWritten, _fovReported;
        private string _capCleanupDiagnostic;
        private float _lastRequestedDelta = float.NaN;
        private bool _lastRequestedAntiFade;
        private DateTime _nextFovRetry, _nextAntiFadeRetry, _nextFovReport;
        private bool _retryFov, _retryAntiFade, _fovNeedsRemoval, _antiFadeNeedsRemoval;

        public UnlockSession(UnlockConfig cfg) { Config = cfg; }
        private void Set(SessionState state, string message)
        {
            State = state; LastMessage = message;
            Changed?.Invoke(state, message);
        }
        private void Log(string message) => Set(State, message);
        private void SafeSet(SessionState state, string message)
        {
            try { Set(state, message); }
            catch { /* Optional feature diagnostics must not interrupt FPS or teardown. */ }
        }
        private void SafeLog(string message) => SafeSet(State, message);
        private bool FeatureLog(HashSet<string> messages, string message)
        {
            if (string.IsNullOrWhiteSpace(message) || !messages.Add(message)) return false;
            SafeLog(message);
            return true;
        }
        private void LogFov(string message) => FeatureLog(_fovMessages, message);
        private void LogAntiFade(string message) => FeatureLog(_antiFadeMessages, message);
        private void FeatureReport(HashSet<string> messages, string message)
        {
            if (FeatureLog(messages, message)) return;
            // Recovery still refreshes snapshots even when its diagnostic was already logged.
            try { Changed?.Invoke(State, null); }
            catch { /* A status subscriber must not interrupt optional features or teardown. */ }
        }
        private void ReportFov(string message) => FeatureReport(_fovMessages, message);
        private void ReportAntiFade(string message) => FeatureReport(_antiFadeMessages, message);
        private static string ErrorOr(string error, string fallback) =>
            string.IsNullOrWhiteSpace(error) ? fallback : error;
        public bool IsRunning => _worker != null && !_worker.IsCompleted;
        internal Task Completion => _worker ?? Task.CompletedTask;

        public void Start(uint pid = 0, bool launchIfMissing = false)
        {
            lock (_lifecycle)
            {
                if (IsRunning) return;
                Failure = SessionFailure.None;
                Error = null;
                Leftovers = Array.Empty<string>();
                RestoreComplete = false;
                _gameIdentity = default;
                _accessRecoveryTried = _adoptedAntiFade = false;
                Diagnostics.Reset();
                _launchConfig = Config.Clone();
                _launchConfig.Normalize();
                _cts?.Dispose();
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _worker = Task.Run(() => Run(pid, launchIfMissing, token));
            }
        }
        public void Stop() { lock (_lifecycle) _cts?.Cancel(); }

        public string EndGame(Action<string> log)
        {
            if (Failure != SessionFailure.None) return LastMessage;
            if (IsRunning || RestoreComplete) return L10n.T("Runtime.Session.StoppedIncomplete");
            return State == SessionState.GameExited ? null : GameProcessExit.End(_gameIdentity, log);
        }
        // UI handlers only queue work. They never race the worker's Install/Remove/Dispose.
        public void ApplyFov() => Interlocked.Increment(ref _fovRevision);
        public void ApplyAntiFade() => Interlocked.Increment(ref _antiFadeRevision);
        private static void Delay(CancellationToken token, int milliseconds)
        {
            if (token.WaitHandle.WaitOne(milliseconds)) token.ThrowIfCancellationRequested();
        }
        private void ResetFeatures()
        {
            FovStatistics = null;
            FovInstalled = AntiFadeInstalled = false;
            FovError = AntiFadeError = "";
            _seenFovRevision = _seenAntiFadeRevision = -1;
            _lastRequestedDelta = float.NaN;
            _lastRequestedAntiFade = false;
            _retryFov = _retryAntiFade = _fovNeedsRemoval = _antiFadeNeedsRemoval = false;
            _fovReported = false;
            _fovMessages.Clear(); _antiFadeMessages.Clear();
        }

        private void Run(uint pid, bool launchIfMissing, CancellationToken token)
        {
            bool failure = false;
            string failureMessage = "";
            var launchConfig = _launchConfig ?? Config;
            ResetFeatures();
            var phase = DiagnosticStep.Session;
            Diagnostics.Add(phase, DiagnosticResult.Started);
            try
            {
                if (pid == 0)
                {
                    phase = DiagnosticStep.WaitForGame;
                    Diagnostics.Add(phase, DiagnosticResult.Started);
                    Set(SessionState.WaitingForGame, L10n.T("Runtime.Session.FindingGame"));
                    bool launchRequested = launchIfMissing || launchConfig.AutoStart;
                    if (launchRequested)
                    {
                        foreach (uint existing in TargetProcess.FindProcessIds("NexusAnima.exe"))
                        {
                            var module = TargetProcess.FindMainModule(existing);
                            if (string.IsNullOrWhiteSpace(module.Path))
                                throw new SessionFailureException(SessionFailure.AttachFailed, L10n.T("Runtime.Session.RunningPathUnknown", existing));
                            if (string.Equals(System.IO.Path.GetFullPath(module.Path), System.IO.Path.GetFullPath(launchConfig.ProcessPath), StringComparison.OrdinalIgnoreCase))
                            { pid = existing; break; }
                        }
                    }
                    else pid = TargetProcess.FindProcessId("NexusAnima.exe");
                    bool launched = false;
                    if (pid == 0 && launchRequested)
                    {
                        pid = GameLauncher.Launch(launchConfig, Log, token);
                        launched = true;
                        Log(L10n.T(launchConfig.UseMobileUI ? "Runtime.Session.GameStartedMobile" : "Runtime.Session.GameStarted", pid));
                    }
                    else if (pid != 0 && launchConfig.UseMobileUI)
                        Log(L10n.T("Runtime.Session.MobileAttachOnly"));
                    // Extra game arguments only reach a game this session starts itself.
                    if (!launched && launchConfig.GameArguments is { Length: > 0 })
                        Log(L10n.T("Runtime.Session.GameArgumentsIgnoredRunning"));
                    var deadline = DateTime.UtcNow.AddMinutes(10);
                    while (pid == 0 && DateTime.UtcNow < deadline)
                    {
                        Delay(token, 500);
                        pid = TargetProcess.FindProcessId("NexusAnima.exe");
                    }
                    if (pid == 0) throw new SessionFailureException(SessionFailure.Timeout, L10n.T("Runtime.Session.GameWaitTimeout"));
                }
                token.ThrowIfCancellationRequested();
                Pid = pid;
                phase = DiagnosticStep.OpenGame;
                _proc = new TargetProcess(pid);
                _gameIdentity = GameProcessExit.Identify(pid, _proc.Handle);
                Diagnostics.Add(phase, DiagnosticResult.Ready);
                phase = DiagnosticStep.WaitForModules;
                Set(SessionState.Patching, L10n.T("Runtime.Session.AttachedWaiting", pid));
                var moduleDeadline = DateTime.UtcNow.AddMinutes(3);
                while (TargetProcess.FindModule(pid, "UnityPlayer.dll").Base == 0
                    || TargetProcess.FindModule(pid, "GameAssembly.dll").Base == 0)
                {
                    if (!_proc.IsAlive) throw new SessionFailureException(SessionFailure.AttachFailed, L10n.T("Runtime.Session.ExitDuringLoad"));
                    if (DateTime.UtcNow >= moduleDeadline) throw new SessionFailureException(SessionFailure.Timeout, L10n.T("Runtime.Session.ModuleWaitTimeout"));
                    Delay(token, 250);
                }
                Diagnostics.Add(phase, DiagnosticResult.Ready);
                phase = DiagnosticStep.ResolveFrameCap;
                _build = GameBuildResolver.Resolve(_proc, Log);
                var cap = FrameCapLocator.Resolve(_proc, _build, Log,
                    transfer => Diagnostics.AddTransfer(DiagnosticStep.ResolveFrameCap, transfer));
                CapRva = cap.Rva; CapAddress = _build.UnityBase + cap.Rva;
                OriginalValue = cap.LiveValue;
                AppliedValue = Math.Clamp(Config.TargetFramerate, UnlockConfig.FpsMin, UnlockConfig.FpsMax);
                phase = DiagnosticStep.InitialWrite;
                _capCleanupDiagnostic = null;
                var initialWrite = _proc.TryWriteInt32(CapAddress, AppliedValue);
                _capWritten = initialWrite.Succeeded || initialWrite.BytesTransferred > 0;
                if (!initialWrite.Succeeded)
                    throw CapIoFailure(phase, "Runtime.Session.WriteCapFailed", initialWrite);
                phase = DiagnosticStep.InitialReadback;
                var initialReadback = _proc.TryReadInt32(CapAddress, out int confirmed);
                if (!initialReadback.Succeeded)
                    throw CapIoFailure(phase, "Runtime.Session.CapInitialReadbackFailed", initialReadback);
                if (confirmed != AppliedValue)
                {
                    Diagnostics.AddValues(phase, DiagnosticResult.Mismatch, AppliedValue, confirmed);
                    throw new InvalidOperationException(L10n.T("Runtime.Session.CapReadbackMismatch", AppliedValue, confirmed));
                }
                Diagnostics.AddTransition(phase, DiagnosticResult.Applied, OriginalValue, AppliedValue);
                Set(SessionState.Active, L10n.T("Runtime.Session.CapApplied", OriginalValue, AppliedValue, CapRva));
                var readFailures = new FrameCapReadFailures();
                bool reportedReadRetry = false;
                while (true)
                {
                    phase = DiagnosticStep.MonitorFrameCap;
                    token.ThrowIfCancellationRequested();
                    if (!_proc.IsAlive) { Set(SessionState.GameExited, L10n.T("Runtime.Session.GameExited")); break; }
                    ProcessFov();
                    ReadFovStatistics();
                    ProcessAntiFade();
                    int desired = Math.Clamp(Config.TargetFramerate, UnlockConfig.FpsMin, UnlockConfig.FpsMax);
                    var monitorRead = _proc.TryReadInt32(CapAddress, out int current);
                    if (!monitorRead.Succeeded)
                    {
                        AccessCause cause = _proc.Diagnose(CapAddress, monitorRead.Win32Error, write: false);
                        if (cause == AccessCause.ProcessExited)
                        {
                            Set(SessionState.GameExited, L10n.T("Runtime.Session.GameExited"));
                            break;
                        }
                        if (cause == AccessCause.HandleAccessLost)
                        {
                            if (RecoverAccess(token, "read", cause, monitorRead.Win32Error))
                            {
                                readFailures.Reset();
                                reportedReadRetry = false;
                                continue;
                            }
                            throw CapAccessFailure(phase, "Runtime.Session.CapUnreadable", "read", monitorRead, cause,
                                SessionFailure.AccessLost);
                        }
                        if (!readFailures.CanRetry(monitorRead))
                            throw CapAccessFailure(phase, "Runtime.Session.CapUnreadable", "read", monitorRead, cause,
                                SessionFailure.PatchFailed);
                        Diagnostics.AddTransfer(phase, monitorRead, retry: true);
                        if (!reportedReadRetry)
                            SafeLog(L10n.T("Runtime.Session.CapMonitorReadRetry", monitorRead.DescribeFailure()));
                        reportedReadRetry = true;
                        Delay(token, 200);
                        continue;
                    }
                    if (reportedReadRetry)
                    {
                        Diagnostics.Add(phase, DiagnosticResult.Recovered);
                        SafeLog(L10n.T("Runtime.Session.CapMonitorReadRecovered"));
                    }
                    readFailures.Reset();
                    reportedReadRetry = false;
                    if (current == int.MinValue)
                    {
                        Diagnostics.AddValues(phase, DiagnosticResult.InvalidValue, null, current);
                        string invalid = L10n.T("Runtime.Session.CapInvalidValue", current);
                        throw new SessionFailureException(SessionFailure.PatchFailed, invalid,
                            new SessionError(ExitCodes.ErrorCodeOf(SessionFailure.PatchFailed), AccessCauses.Name(AccessCause.ValueChanged),
                                null, "read", "frameCap", CapLocation, invalid));
                    }
                    if (desired != AppliedValue || current != desired)
                    {
                        if (current != AppliedValue && current >= -1 && current <= 1000)
                            OriginalValue = current;
                        phase = DiagnosticStep.UpdateFrameCap;
                        var update = _proc.TryWriteInt32(CapAddress, desired);
                        if (!update.Succeeded)
                        {
                            AccessCause cause = _proc.Diagnose(CapAddress, update.Win32Error, write: true);
                            if (cause == AccessCause.ProcessExited)
                            {
                                Set(SessionState.GameExited, L10n.T("Runtime.Session.GameExited"));
                                break;
                            }
                            if (cause == AccessCause.HandleAccessLost && RecoverAccess(token, "write", cause, update.Win32Error))
                                continue;
                            throw CapAccessFailure(phase, "Runtime.Session.UpdateCapFailed", "write", update, cause,
                                cause == AccessCause.HandleAccessLost ? SessionFailure.AccessLost : SessionFailure.PatchFailed);
                        }
                        bool reapplying = desired == AppliedValue;
                        if (reapplying) ReapplyCount++;
                        AppliedValue = desired;
                        Diagnostics.AddTransition(phase, reapplying ? DiagnosticResult.Reapplied : DiagnosticResult.Applied,
                            current, desired);
                        Log(reapplying ? L10n.T("Runtime.Session.CapReapplied", desired, ReapplyCount)
                            : L10n.T("Runtime.Session.CapUpdated", desired));
                    }
                    Delay(token, 200);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Diagnostics.Add(phase, DiagnosticResult.Failed);
                Failure = Classify(ex, phase);
                Error = ex is SessionFailureException { Detail: { } detail } ? detail
                    : new SessionError(ExitCodes.ErrorCodeOf(Failure), null, null, null, null, null, ex.Message);
                failure = true; failureMessage = ex.Message;
                SafeSet(SessionState.Failed, failureMessage);
            }
            finally
            {
                bool restored, exited, degraded = false;
                int attempt = 0;
                while (true)
                {
                    restored = CleanupAntiFade();
                    restored &= CleanupFov();
                    restored &= CleanupFrameCap();
                    // Only a confirmed exit ends restoration; a handle without rights is not an exit.
                    exited = _proc != null && _proc.CheckLiveness() == ProcessLiveness.Exited;
                    if (restored || exited || _proc == null) break;
                    Leftovers = CurrentLeftovers();
                    if (!degraded)
                    {
                        degraded = true;
                        Diagnostics.Add(DiagnosticStep.RestoreSession, DiagnosticResult.Pending);
                        SafeSet(SessionState.Degraded, L10n.T("Runtime.Session.Degraded", string.Join(", ", Leftovers)));
                    }
                    // A restore blocked by a handle that lost its rights gets the one reopen window too.
                    if (!_accessRecoveryTried && RestoreBlockedByAccess())
                        RecoverAccess(CancellationToken.None, "restore", AccessCause.HandleAccessLost, 5);
                    // Cancellation requests restoration; it cannot abandon a published patch.  Retries back
                    // off and continue only while the game runs, so the wait ends with the game at the latest.
                    DateTime next = DateTime.UtcNow + RestoreBackoff(attempt++);
                    while (DateTime.UtcNow < next && _proc.CheckLiveness() != ProcessLiveness.Exited)
                        Delay(CancellationToken.None, 500);
                }
                RestoreComplete = restored && (failure || degraded);
                Leftovers = Array.Empty<string>();
                if (degraded && restored) SafeLog(L10n.T("Runtime.Session.RestoreCompleted"));
                if (exited)
                {
                    _antiFade = null; _fov = null;
                    AntiFadeInstalled = FovInstalled = false;
                    AntiFadeError = FovError = "";
                    FovStatistics = null;
                }
                try { _proc?.Dispose(); }
                catch (Exception ex) { restored = false; SafeLog(L10n.T("Runtime.Session.ProcessCleanupFailed", ex.Message)); }
                finally
                {
                    _proc = null; _build = null; _capWritten = false;
                }
                if (exited)
                {
                    Diagnostics.Add(DiagnosticStep.Session, DiagnosticResult.GameExited);
                    SafeSet(SessionState.GameExited, L10n.T("Runtime.Session.ExitedResourcesReleased"));
                }
                else if (failure) SafeSet(SessionState.Failed, failureMessage);
                else if (State != SessionState.GameExited)
                {
                    Diagnostics.Add(DiagnosticStep.Session, restored ? DiagnosticResult.Stopped : DiagnosticResult.Failed);
                    if (!restored) Failure = SessionFailure.RestoreIncomplete;
                    SafeSet(restored ? SessionState.Idle : SessionState.Failed,
                        L10n.T(restored ? "Runtime.Session.StoppedRestored" : "Runtime.Session.StoppedIncomplete"));
                }
            }
        }

        /// <summary>1, 2, 5 and 10 seconds, then every 30 seconds while the game runs.</summary>
        internal static TimeSpan RestoreBackoff(int attempt) =>
            TimeSpan.FromSeconds(attempt < 4 ? new[] { 1, 2, 5, 10 }[attempt] : 30);

        private string CapLocation => CapRva == 0 ? null : "UnityPlayer.dll+0x" + CapRva.ToString("X");

        private IReadOnlyList<string> CurrentLeftovers()
        {
            var features = new List<string>();
            if (_capWritten) features.Add("frameCap");
            if (_fovNeedsRemoval || FovInstalled) features.Add("fov");
            if (_antiFadeNeedsRemoval || AntiFadeInstalled) features.Add("antiFade");
            return features;
        }

        private bool RestoreBlockedByAccess()
        {
            if (_proc == null || CapAddress == 0) return false;
            var probe = _proc.TryReadInt32(CapAddress, out _);
            return !probe.Succeeded && _proc.Diagnose(CapAddress, probe.Win32Error, write: false) == AccessCause.HandleAccessLost;
        }

        private SessionFailureException CapAccessFailure(DiagnosticStep step, string messageKey, string operation,
            Int32Transfer transfer, AccessCause cause, SessionFailure kind)
        {
            Diagnostics.AddTransfer(step, transfer);
            string message = L10n.T(messageKey, transfer.DescribeFailure());
            if (cause != AccessCause.None && cause != AccessCause.Unknown)
                message = L10n.T("Runtime.Session.FailureCause", message, L10n.T("Runtime.Cause." + AccessCauses.Name(cause)));
            return new SessionFailureException(kind, message, new SessionError(ExitCodes.ErrorCodeOf(kind), AccessCauses.Name(cause),
                transfer.Win32Error == 0 ? null : transfer.Win32Error, operation, "frameCap", CapLocation, message));
        }

        /// <summary>
        /// Once per session: reopen the process with the rights it was first opened with, on a short
        /// backoff (at most about 18 s).  On success, check every patch and re-apply only what is
        /// missing.  No other way in is tried, and nothing after this window.
        /// </summary>
        private bool RecoverAccess(CancellationToken token, string operation, AccessCause cause, int win32)
        {
            if (_accessRecoveryTried || _proc == null) return false;
            _accessRecoveryTried = true;
            SafeLog(L10n.T("Runtime.Session.AccessLost", operation, CapLocation ?? "-", win32));
            var started = DateTime.UtcNow;
            for (int i = 0; i < ReopenDelaysMs.Length; i++)
            {
                Delay(token, ReopenDelaysMs[i]);
                if (_proc.CheckLiveness() == ProcessLiveness.Exited) return false;
                if (_proc.TryReopen(out int error))
                {
                    SafeLog(L10n.T("Runtime.Session.AccessRestored", (int)(DateTime.UtcNow - started).TotalSeconds));
                    if (operation != "restore") VerifyAfterReopen();
                    return true;
                }
                SafeLog(L10n.T("Runtime.Session.ReopenFailed", i + 1, ReopenDelaysMs.Length, error));
            }
            SafeLog(L10n.T("Runtime.Session.AccessNotRestored", (int)(DateTime.UtcNow - started).TotalSeconds));
            return false;
        }

        /// <summary>After a reopen, confirm each patch is still in place; re-apply only what is missing.</summary>
        private void VerifyAfterReopen()
        {
            int desired = Math.Clamp(Config.TargetFramerate, UnlockConfig.FpsMin, UnlockConfig.FpsMax);
            if (_capWritten && _proc.TryReadInt32(CapAddress, out int cap).Succeeded && cap != desired)
            {
                if (_proc.TryWriteInt32(CapAddress, desired).Succeeded)
                    SafeLog(L10n.T("Runtime.Session.ReappliedAfterReopen", L10n.T("Runtime.Feature.frameCap")));
            }
            if (_antiFade != null && AntiFadeInstalled)
            {
                if (!_antiFade.VerifyInstalled(out bool reenabled))
                    RefuseAntiFade(L10n.T("Runtime.Session.PatchMissingAfterReopen"), attemptRemove: false);
                else if (reenabled)
                    SafeLog(L10n.T("Runtime.Session.ReappliedAfterReopen", L10n.T("Runtime.Feature.antiFade")));
            }
            if (_fov != null && FovInstalled)
            {
                if (!_fov.VerifyInstalled(out bool reenabled))
                    RefuseFov(L10n.T("Runtime.Session.PatchMissingAfterReopen"), attemptRemove: false);
                else if (reenabled)
                    SafeLog(L10n.T("Runtime.Session.ReappliedAfterReopen", L10n.T("Runtime.Feature.fov")));
            }
        }

        /// <summary>Failures carry their own kind; otherwise the phase they happened in decides it.</summary>
        internal static SessionFailure Classify(Exception error, DiagnosticStep phase) =>
            error is SessionFailureException known ? known.Kind : phase switch
            {
                DiagnosticStep.WaitForGame => SessionFailure.GameNotFound,
                DiagnosticStep.Session or DiagnosticStep.OpenGame or DiagnosticStep.WaitForModules => SessionFailure.AttachFailed,
                // The frame-rate cap is found structurally; failing to find it means this build is not supported.
                DiagnosticStep.ResolveFrameCap => SessionFailure.UnsupportedGame,
                _ => SessionFailure.PatchFailed
            };

        private void ProcessFov()
        {
            int revision = Volatile.Read(ref _fovRevision);
            float delta = (float)Config.FovDelta;
            bool changed = revision != _seenFovRevision || !delta.Equals(_lastRequestedDelta);
            if (!changed && (!_retryFov || DateTime.UtcNow < _nextFovRetry)) return;
            if (changed)
            {
                _fovMessages.Clear();
                FovStatistics = null; _fovReported = false;
            }
            _seenFovRevision = revision; _lastRequestedDelta = delta; _retryFov = false;
            try
            {
                if (!float.IsFinite(delta) || Math.Abs(delta) > 60)
                    throw new InvalidOperationException(L10n.T("Runtime.Fov.InvalidDelta"));
                if (delta == 0)
                {
                    if (!TryRemoveFov(out var error)) { RefuseFov(L10n.T("Runtime.Session.RestoreFailed", error), false); return; }
                    FovError = ""; FovStatistics = null;
                    ReportFov(L10n.T("Runtime.Session.FovDisabled"));
                    return;
                }
                if (_fovNeedsRemoval && !TryRemoveFov(out var pendingError))
                { RefuseFov(L10n.T("Runtime.Session.PreviousRestorePending", pendingError), false); return; }
                if (!_build.TryResolveCameraSlots(_proc, LogFov))
                {
                    if (!TryRemoveFov(out var error)) { RefuseFov(L10n.T("Runtime.Session.RestoreFailed", error), false); return; }
                    FovError = ""; FovStatistics = null;
                    _retryFov = true; _nextFovRetry = DateTime.UtcNow + FeatureRetryInterval;
                    ReportFov(L10n.T("Runtime.Session.FovWaiting"));
                    return;
                }
                _fov ??= new FovPatcher(_proc, _build);
                bool alreadyInstalled = _fov.IsInstalled;
                // Install only verifies on its first allocation; reused wrappers need this too.
                if (!alreadyInstalled) _build.VerifyCameraAccessors(_proc);
                bool ok = alreadyInstalled ? _fov.WriteDelta(delta) : _fov.Install(delta, LogFov);
                if (!ok || !_fov.IsInstalled)
                { RefuseFov(ErrorOr(_fov.LastError, L10n.T("Runtime.Session.FovInstallUpdateFailed"))); return; }
                FovInstalled = true; FovError = "";
                FovStatistics = null; _fovReported = false; _nextFovReport = DateTime.UtcNow;
                ReportFov(L10n.T("Runtime.Session.FovDeltaApplied", delta));
            }
            catch (Exception ex) { RefuseFov(ex.Message); }
        }

        private void ReadFovStatistics()
        {
            if (_fov == null || !FovInstalled || !string.IsNullOrEmpty(FovError)
                || DateTime.UtcNow < _nextFovReport) return;
            _nextFovReport = DateTime.UtcNow.AddSeconds(1);
            try
            {
                FovStatistics = _fov.ReadStatistics();
                if (FovStatistics.Calls > 0 && !_fovReported)
                {
                    _fovReported = true;
                    LogFov(L10n.T("Runtime.Session.FovEffective", FovStatistics.Input, FovStatistics.Output,
                        FovStatistics.StoredFov.HasValue ? (object)FovStatistics.StoredFov.Value
                            : L10n.T("Runtime.Session.ValueUnreadable"),
                        FovStatistics.Delta, FovStatistics.Calls));
                }
            }
            catch (Exception ex) { RefuseFov(L10n.T("Runtime.Session.FovStatisticsFailed", ex.Message)); }
        }

        private void ProcessAntiFade()
        {
            int revision = Volatile.Read(ref _antiFadeRevision);
            bool desired = Config.DisableCameraFade;
            bool changed = revision != _seenAntiFadeRevision || desired != _lastRequestedAntiFade;
            if (!changed && (!_retryAntiFade || DateTime.UtcNow < _nextAntiFadeRetry)) return;
            if (changed) _antiFadeMessages.Clear();
            _seenAntiFadeRevision = revision; _lastRequestedAntiFade = desired; _retryAntiFade = false;
            try
            {
                if (!desired)
                {
                    if (!TryRemoveAntiFade(out var error)) { RefuseAntiFade(L10n.T("Runtime.Session.RestoreFailed", error), false); return; }
                    AntiFadeError = "";
                    ReportAntiFade(L10n.T("Runtime.Session.AntiFadeDisabled"));
                    return;
                }
                if (_antiFadeNeedsRemoval && !TryRemoveAntiFade(out var pendingError))
                { RefuseAntiFade(L10n.T("Runtime.Session.PreviousRestorePending", pendingError), false); return; }
                // Discovery/constructor failures are optional-feature failures, never FPS failures.
                _antiFade ??= new AntiFadePatcher(_proc, _build);
                bool ok = _antiFade.IsInstalled || _antiFade.Install(LogAntiFade);
                if (!ok || !_antiFade.IsInstalled)
                { RefuseAntiFade(ErrorOr(_antiFade.LastError, L10n.T("Runtime.Session.AntiFadeEnableFailed"))); return; }
                AntiFadeInstalled = true; AntiFadeError = "";
                if (_antiFade.Adopted && !_adoptedAntiFade)
                {
                    _adoptedAntiFade = true;
                    SafeLog(L10n.T("Runtime.Session.AntiFadeAdopted", "0x" + _antiFade.WrapperAddress.ToString("X")));
                }
                ReportAntiFade(L10n.T("Runtime.Session.AntiFadeApplied"));
            }
            catch (Exception ex) { RefuseAntiFade(ex.Message); }
        }

        private void RefuseFov(string error, bool attemptRemove = true)
        {
            string detail = ErrorOr(error, L10n.T("Runtime.Session.FovUnsafe"));
            if (attemptRemove && !TryRemoveFov(out var removalError))
                detail = L10n.T("Runtime.Session.RemovalIncomplete", detail, removalError);
            FovError = detail; FovStatistics = null; _fovReported = false;
            _retryFov = true; _nextFovRetry = DateTime.UtcNow + FeatureRetryInterval;
            ReportFov(L10n.T("Runtime.Session.FovUnavailable", detail));
        }
        private void RefuseAntiFade(string error, bool attemptRemove = true)
        {
            string detail = ErrorOr(error, L10n.T("Runtime.Session.AntiFadeUnsafe"));
            if (attemptRemove && !TryRemoveAntiFade(out var removalError))
                detail = L10n.T("Runtime.Session.RemovalIncomplete", detail, removalError);
            AntiFadeError = detail;
            _retryAntiFade = true; _nextAntiFadeRetry = DateTime.UtcNow + FeatureRetryInterval;
            ReportAntiFade(L10n.T("Runtime.Session.AntiFadeUnavailable", detail));
        }

        private bool TryRemoveFov(out string error)
        {
            error = "";
            if (_fov == null) { FovInstalled = false; _fovNeedsRemoval = false; return true; }
            try
            {
                bool ok = _fov.Remove(LogFov);
                FovInstalled = _fov.IsInstalled;
                if (ok && !FovInstalled) { _fovNeedsRemoval = false; return true; }
                error = ErrorOr(_fov.LastError, L10n.T("Runtime.Session.FovNotRestored"));
            }
            catch (Exception ex) { error = ex.Message; }
            _fovNeedsRemoval = true;
            return false;
        }
        private bool TryRemoveAntiFade(out string error)
        {
            error = "";
            if (_antiFade == null) { AntiFadeInstalled = false; _antiFadeNeedsRemoval = false; return true; }
            try
            {
                bool ok = _antiFade.Remove(LogAntiFade);
                AntiFadeInstalled = _antiFade.IsInstalled;
                if (ok && !AntiFadeInstalled) { _antiFadeNeedsRemoval = false; return true; }
                error = ErrorOr(_antiFade.LastError, L10n.T("Runtime.Session.AntiFadeNotRestored"));
            }
            catch (Exception ex) { error = ex.Message; }
            _antiFadeNeedsRemoval = true;
            return false;
        }

        private bool CleanupAntiFade()
        {
            bool restored = TryRemoveAntiFade(out var error);
            if (!restored)
            {
                AntiFadeError = error; ReportAntiFade(L10n.T("Runtime.Session.AntiFadeRestoreIncomplete", error));
                return false;
            }
            if (_antiFade != null)
            {
                try
                {
                    _antiFade.Dispose(); AntiFadeInstalled = _antiFade.IsInstalled;
                    _antiFade = null;
                }
                catch (Exception ex)
                { restored = false; AntiFadeError = ex.Message; LogAntiFade(L10n.T("Runtime.Session.AntiFadeCleanupFailed", ex.Message)); }
            }
            if (restored) AntiFadeError = "";
            return restored;
        }
        private bool CleanupFov()
        {
            FovStatistics = null;
            bool restored = TryRemoveFov(out var error);
            if (!restored)
            {
                FovError = error; ReportFov(L10n.T("Runtime.Session.FovRestoreIncomplete", error));
                return false;
            }
            if (_fov != null)
            {
                try
                {
                    _fov.Dispose(); FovInstalled = _fov.IsInstalled;
                    _fov = null;
                }
                catch (Exception ex)
                { restored = false; FovError = ex.Message; LogFov(L10n.T("Runtime.Session.FovCleanupFailed", ex.Message)); }
            }
            if (restored) FovError = "";
            return restored;
        }

        private InvalidOperationException CapIoFailure(DiagnosticStep step, string operation, Int32Transfer transfer)
        {
            Diagnostics.AddTransfer(step, transfer);
            return new InvalidOperationException(L10n.T(operation, transfer.DescribeFailure()));
        }

        private bool ReportCapCleanupFailure(string message, DiagnosticStep step, Int32Transfer? transfer = null, int? observed = null)
        {
            if (!string.Equals(_capCleanupDiagnostic, message, StringComparison.Ordinal))
            {
                _capCleanupDiagnostic = message;
                if (transfer is { } io) Diagnostics.AddTransfer(step, io);
                else if (observed is int cap) Diagnostics.AddValues(step, DiagnosticResult.Mismatch, OriginalValue, cap);
                else Diagnostics.Add(step, DiagnosticResult.Failed);
                SafeLog(message);
            }
            return false;
        }

        private bool CleanupFrameCap()
        {
            try
            {
                if (!_capWritten || _proc == null || !_proc.IsAlive) return true;
                var beforeRestore = _proc.TryReadInt32(CapAddress, out int current);
                if (!beforeRestore.Succeeded)
                    return ReportCapCleanupFailure(L10n.T("Runtime.Session.CapRestoreReadFailed", beforeRestore.DescribeFailure()),
                        DiagnosticStep.RestoreRead, beforeRestore);
                if (current != OriginalValue)
                {
                    var restore = _proc.TryWriteInt32(CapAddress, OriginalValue);
                    if (!restore.Succeeded)
                        return ReportCapCleanupFailure(L10n.T("Runtime.Session.CapRestoreWriteFailed", restore.DescribeFailure()),
                            DiagnosticStep.RestoreWrite, restore);
                    var readback = _proc.TryReadInt32(CapAddress, out int restored);
                    if (!readback.Succeeded)
                        return ReportCapCleanupFailure(L10n.T("Runtime.Session.CapRestoreReadbackFailed", readback.DescribeFailure()),
                            DiagnosticStep.RestoreReadback, readback);
                    if (restored != OriginalValue)
                        return ReportCapCleanupFailure(L10n.T("Runtime.Session.CapRestoreMismatch", OriginalValue, restored),
                            DiagnosticStep.RestoreReadback, observed: restored);
                }
                _capWritten = false;
                Diagnostics.Add(DiagnosticStep.RestoreFrameCap, DiagnosticResult.Confirmed);
                if (_capCleanupDiagnostic != null)
                    SafeLog(L10n.T("Runtime.Session.CapRestoreRecovered"));
                _capCleanupDiagnostic = null;
                return true;
            }
            catch (Exception ex)
            {
                return ReportCapCleanupFailure(L10n.T("Runtime.Session.CapRestoreFailed", ex.Message), DiagnosticStep.RestoreFrameCap);
            }
        }

        public void Dispose()
        {
            Stop();
            // Do not dispose token/process state while the worker is performing teardown.
            if (_worker != null && Task.CurrentId != _worker.Id) _worker.GetAwaiter().GetResult();
            _cts?.Dispose(); _cts = null;
        }
    }
}
