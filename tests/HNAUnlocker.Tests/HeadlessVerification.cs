using System.Diagnostics;
using HNAUnlocker.Core;

/// <summary>Headless runner behaviour against a scripted session; no game or process access.</summary>
internal static class HeadlessVerification
{
    private const string Game = @"C:\Games\Nexus Anima\NexusAnima.exe";

    private sealed class FakeSession : IUnlockSession
    {
        public FakeSession(UnlockConfig config) { Config = config; }
        public UnlockConfig Config { get; }
        public volatile SessionState StateValue = SessionState.Idle;
        public SessionState State => StateValue;
        public SessionFailure Failure { get; set; }
        public string LastMessage { get; set; } = "";
        public volatile bool Running;
        public bool IsRunning => Running;
        public uint Pid { get; set; }
        public int AppliedValue { get; set; }
        public bool FovInstalled { get; set; }
        public string FovError { get; set; } = "";
        public bool AntiFadeInstalled { get; set; }
        public string AntiFadeError { get; set; } = "";
        public int Starts, Stops, FovApplies, AntiFadeApplies;
        public uint StartedPid;
        public bool StartedLaunch;
        public Action<FakeSession> OnStart, OnStop;

        public void Start(uint pid = 0, bool launchIfMissing = false)
        {
            Starts++; StartedPid = pid; StartedLaunch = launchIfMissing;
            Running = true; StateValue = SessionState.WaitingForGame;
            OnStart?.Invoke(this);
        }
        public void Stop() { Stops++; OnStop?.Invoke(this); }
        public void ApplyFov() => FovApplies++;
        public void ApplyAntiFade() => AntiFadeApplies++;

        public void Activate(uint pid)
        {
            Pid = pid;
            AppliedValue = Config.TargetFramerate;
            FovInstalled = Config.FovDelta != 0;
            AntiFadeInstalled = Config.DisableCameraFade;
            StateValue = SessionState.Active;
        }
        public void End(SessionState state) { StateValue = state; Running = false; }
    }

    private static readonly HeadlessTimeouts Fast = new()
    {
        Game = TimeSpan.FromMilliseconds(300),
        Restore = TimeSpan.FromMilliseconds(300),
        Poll = TimeSpan.FromMilliseconds(5)
    };

    private static CommandLineOptions Options(params string[] args) =>
        CommandLineOptions.TryParse(args, out var options, out var error) ? options
            : throw new InvalidOperationException(error.Message);

    private sealed class Harness
    {
        public FakeSession Session;
        public readonly List<StatusSnapshot> Published = new();
        public HeadlessRunner Runner;
        public int Created;

        public Harness(CommandLineOptions options, Action<FakeSession> onStart, Action<FakeSession> onStop = null,
            bool gameExists = true, IReadOnlyList<RunningGame> running = null, HeadlessTimeouts timeouts = null)
        {
            var config = new UnlockConfig { ProcessPath = Game, TargetFramerate = 60 };
            Runner = new HeadlessRunner(config, options, cfg =>
                {
                    Created++;
                    return Session = new FakeSession(cfg) { OnStart = onStart, OnStop = onStop };
                },
                () => running ?? Array.Empty<RunningGame>(), _ => gameExists, null, timeouts ?? Fast);
            Runner.Published = snapshot => { lock (Published) Published.Add(snapshot); };
        }

        public (int Code, TimeSpan Elapsed) Run()
        {
            var clock = Stopwatch.StartNew();
            int code = Runner.Run();
            return (code, clock.Elapsed);
        }

        public StatusSnapshot Final { get { lock (Published) return Published[^1]; } }
        public bool Saw(string state) { lock (Published) return Published.Any(s => s.State == state); }
    }

    private static void Later(int milliseconds, Action action) =>
        Task.Run(async () => { await Task.Delay(milliseconds); action(); });

    public static void Run(Action<bool, string> check)
    {
        L10n.SetLanguage("en-US");
        try
        {
            VerifySuccess(check);
            VerifyTimeouts(check);
            VerifyFailures(check);
            VerifyAttach(check);
            VerifyForwarded(check);
            VerifySnapshots(check);
        }
        finally { L10n.SetLanguage("auto"); }
    }

    private static void VerifySuccess(Action<bool, string> check)
    {
        var h = new Harness(Options("--headless", "--launch", "--fps", "144", "--fov", "5", "--anti-fade", "on"), s =>
        {
            Later(20, () => { s.Pid = 42; s.StateValue = SessionState.Patching; });
            Later(60, () => s.Activate(42));
            Later(150, () => s.End(SessionState.GameExited));
        }, timeouts: new HeadlessTimeouts { Game = TimeSpan.FromSeconds(5), Restore = TimeSpan.FromSeconds(5), Poll = TimeSpan.FromMilliseconds(5) });
        var (code, _) = h.Run();
        StatusSnapshot final = h.Final;
        check(code == ExitCodes.Ok && h.Session.StartedLaunch && h.Session.StartedPid == 0 && h.Session.Config.TargetFramerate == 144,
            "headless launch applies the command-line values and exits 0 when the game exits after patching");
        check(h.Saw(StatusStates.Starting) && h.Saw(StatusStates.WaitingForGame) && h.Saw(StatusStates.Attached) && h.Saw(StatusStates.Applied),
            "the status passes through starting, waiting-for-game, attached and applied");
        check(final.Final && final.ExitCode == 0 && final.State == StatusStates.GameExited && final.ErrorCode == null
            && final.GamePid == 42 && final.RequestedFps == 144,
            "the final status is marked final with exit code 0 and the game pid");
        StatusSnapshot applied;
        lock (h.Published) applied = h.Published.First(s => s.State == StatusStates.Applied);
        check(applied.AppliedFps == 144 && applied.FovStatus == FeatureStates.Active && applied.AppliedFov == 5
            && applied.AntiFadeStatus == FeatureStates.Active && applied.AppliedAntiFade == true,
            "the applied status reports the applied frame rate, FOV and anti-fade");
    }

    private static void VerifyTimeouts(Action<bool, string> check)
    {
        var waiting = new Harness(Options("--headless", "--launch"), _ => { }, s => Later(10, () => s.End(SessionState.Idle)));
        var (code, elapsed) = waiting.Run();
        check(code == ExitCodes.Timeout && waiting.Session.Stops == 1 && waiting.Final.ErrorCode == "timeout"
            && waiting.Final.Final && elapsed < TimeSpan.FromSeconds(3),
            "a game that never appears times out with exit code 4 after stopping the session");

        var stuck = new Harness(Options("--headless", "--launch"), _ => { }, _ => { });
        (code, elapsed) = stuck.Run();
        check(code == ExitCodes.PatchFailed && stuck.Final.ErrorCode == "restore-incomplete" && elapsed < TimeSpan.FromSeconds(3),
            "a session that does not finish restoring is abandoned after the restore timeout with exit code 5");

        var pending = new Harness(Options("--headless", "--launch"), s => Later(20, () =>
        {
            s.LastMessage = "restoring"; s.Failure = SessionFailure.PatchFailed; s.StateValue = SessionState.Failed;
        }));
        (code, elapsed) = pending.Run();
        check(code == ExitCodes.PatchFailed && pending.Final.ErrorCode == "restore-incomplete" && elapsed < TimeSpan.FromSeconds(3),
            "a failed session stuck restoring still ends within the restore timeout");
    }

    private static void VerifyFailures(Action<bool, string> check)
    {
        foreach (var sample in new (SessionFailure Failure, int Code, string Error)[]
        {
            (SessionFailure.UnsupportedGame, ExitCodes.UnsupportedGame, "unsupported-game"),
            (SessionFailure.AttachFailed, ExitCodes.PatchFailed, "attach-failed"),
            (SessionFailure.PatchFailed, ExitCodes.PatchFailed, "patch-failed"),
            (SessionFailure.GameNotFound, ExitCodes.GameNotFound, "game-not-found"),
            (SessionFailure.NotElevated, ExitCodes.NotElevated, "not-elevated"),
            (SessionFailure.Timeout, ExitCodes.Timeout, "timeout"),
        })
        {
            var h = new Harness(Options("--headless", "--launch"), s => Later(20, () =>
            {
                s.Failure = sample.Failure; s.LastMessage = "fixture failure"; s.End(SessionState.Failed);
            }));
            var (code, _) = h.Run();
            check(code == sample.Code && h.Final.ErrorCode == sample.Error && h.Final.ErrorMessage == "fixture failure"
                && h.Final.State == StatusStates.Error,
                $"a {sample.Failure} session failure exits {sample.Code} and reports {sample.Error}");
        }

        var early = new Harness(Options("--headless", "--launch"), s => Later(20, () => s.End(SessionState.GameExited)));
        check(early.Run().Code == ExitCodes.PatchFailed && early.Final.ErrorCode == "attach-failed",
            "a game exiting before the patches were applied is never reported as success");

        var missing = new Harness(Options("--headless", "--launch"), _ => { }, gameExists: false);
        check(missing.Run().Code == ExitCodes.GameNotFound && missing.Created == 0 && missing.Final.Final,
            "a missing game exits 3 without starting a session");
    }

    private static void VerifyAttach(Action<bool, string> check)
    {
        var none = new Harness(Options("--headless", "--attach"), _ => { });
        check(none.Run().Code == ExitCodes.GameNotFound && none.Created == 0, "attach with no running game exits 3 at once");

        var several = new Harness(Options("--headless", "--attach"), _ => { },
            running: new[] { new RunningGame(1, Game), new RunningGame(2, @"D:\Other\NexusAnima.exe") });
        check(several.Run().Code == ExitCodes.GameNotFound && several.Created == 0,
            "attach refuses to guess between several running games");

        var chosen = new Harness(Options("--headless", "--attach", "--game", @"D:\Other\NexusAnima.exe"),
            s => { Later(20, () => s.Activate(s.StartedPid)); Later(80, () => s.End(SessionState.GameExited)); },
            running: new[] { new RunningGame(1, Game), new RunningGame(2, @"D:\Other\NexusAnima.exe") });
        check(chosen.Run().Code == ExitCodes.Ok && chosen.Session.StartedPid == 2 && !chosen.Session.StartedLaunch,
            "attach with --game connects to that running client without launching");
    }

    private static void VerifyForwarded(Action<bool, string> check)
    {
        Task<ControlReply> values = null, refused = null, stop = null;
        var h = new Harness(Options("--headless", "--launch"), s => Later(20, () => s.Activate(7)),
            s => Later(20, () => s.End(SessionState.Idle)),
            timeouts: new HeadlessTimeouts { Game = TimeSpan.FromSeconds(5), Restore = TimeSpan.FromSeconds(5), Poll = TimeSpan.FromMilliseconds(5) });
        Task.Run(async () =>
        {
            while (h.Session == null || h.Session.State != SessionState.Active) await Task.Delay(5);
            values = h.Runner.Submit(Options("--fps", "90", "--anti-fade", "off", "--fov", "-2"));
            await values;
            refused = h.Runner.Submit(Options("--launch"));
            stop = h.Runner.Submit(Options("--stop"));
        });
        var (code, elapsed) = h.Run();
        check(values.Result.ExitCode == ExitCodes.Ok && h.Session.Config.TargetFramerate == 90
            && !h.Session.Config.DisableCameraFade && h.Session.Config.FovDelta == -2
            && h.Session.AntiFadeApplies == 1 && h.Session.FovApplies == 1,
            "forwarded --fps, --fov and --anti-fade change the running headless session");
        check(refused.Result.ExitCode == ExitCodes.Refused, "a running headless session refuses a forwarded --launch with exit code 7");
        check(code == ExitCodes.Ok && stop.Result.ExitCode == ExitCodes.Ok && h.Session.Stops == 1
            && h.Final.State == StatusStates.Stopped && h.Saw(StatusStates.Stopping),
            "--stop restores the session, answers 0 and ends the run as stopped");
        check(h.Runner.Submit(Options("--fps", "60")).Result.ExitCode == ExitCodes.Refused,
            "commands after the run ended are refused instead of waiting");
    }

    private static void VerifySnapshots(Action<bool, string> check)
    {
        var config = new UnlockConfig { ProcessPath = Game, TargetFramerate = 120, FovDelta = 3, DisableCameraFade = true };
        var runner = new HeadlessRunner(config, Options("--headless", "--launch"), c => new FakeSession(c),
            () => Array.Empty<RunningGame>(), _ => true, null, Fast);
        var session = new FakeSession(config) { StateValue = SessionState.Active, Pid = 9, AppliedValue = 120,
            FovError = "no camera", AntiFadeInstalled = false };
        StatusSnapshot snapshot = runner.Snapshot(session, StatusStates.Applied);
        check(snapshot.FovStatus == FeatureStates.Unavailable && snapshot.FovError == "no camera" && snapshot.AppliedFov == null
            && snapshot.AntiFadeStatus == FeatureStates.Pending && snapshot.AppliedAntiFade == null,
            "an unavailable FOV and a pending anti-fade are reported instead of being shown as applied");
        check(HeadlessRunner.MapState(SessionState.WaitingForGame) == StatusStates.WaitingForGame
            && HeadlessRunner.MapState(SessionState.Patching) == StatusStates.Attached
            && HeadlessRunner.MapState(SessionState.Active) == StatusStates.Applied
            && HeadlessRunner.MapState(SessionState.GameExited) == StatusStates.GameExited
            && HeadlessRunner.MapState(SessionState.Failed) == StatusStates.Error,
            "session states map to the documented status states");
    }
}
