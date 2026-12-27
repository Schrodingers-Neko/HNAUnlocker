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
        public SessionError Error { get; set; }
        public IReadOnlyList<string> Leftovers { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> Adopted { get; set; } = Array.Empty<string>();
        public bool RestoreComplete { get; set; }
        public int Starts, Stops, FovApplies, AntiFadeApplies;
        public uint StartedPid;
        public bool StartedLaunch;
        public Action<FakeSession> OnStart, OnStop;
        public Action<FakeSession> OnEndGame;

        public void Start(uint pid = 0, bool launchIfMissing = false)
        {
            Starts++; StartedPid = pid; StartedLaunch = launchIfMissing;
            Running = true; StateValue = SessionState.WaitingForGame;
            OnStart?.Invoke(this);
        }
        public void Stop() { Stops++; OnStop?.Invoke(this); }
        public string EndGame(Action<string> log)
        {
            OnEndGame?.Invoke(this);
            return null;
        }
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
            VerifyEndGame(check);
            VerifySnapshots(check);
            VerifyDegraded(check);
            VerifyAttachRunning(check);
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

        // Since 0.5.0 several candidates no longer fail: the newest is chosen and logged.
        var several = new Harness(Options("--headless", "--attach"),
            s => { Later(20, () => s.Activate(s.StartedPid)); Later(80, () => s.End(SessionState.GameExited)); },
            running: new[] { new RunningGame(1, Game, DateTime.UtcNow.AddMinutes(-5)), new RunningGame(2, @"D:\Other\NexusAnima.exe", DateTime.UtcNow) });
        check(several.Run().Code == ExitCodes.Ok && several.Session.StartedPid == 2,
            "attach without --game picks the newest of several running games");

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
            refused = h.Runner.Submit(Options("--launch", "--game", @"D:\Other\NexusAnima.exe"));
            stop = h.Runner.Submit(Options("--stop"));
        });
        var (code, elapsed) = h.Run();
        check(values.Result.ExitCode == ExitCodes.Ok && h.Session.Config.TargetFramerate == 90
            && !h.Session.Config.DisableCameraFade && h.Session.Config.FovDelta == -2
            && h.Session.AntiFadeApplies == 1 && h.Session.FovApplies == 1,
            "forwarded --fps, --fov and --anti-fade change the running headless session");
        check(refused.Result.ExitCode == ExitCodes.Refused, "a running headless session refuses a forwarded --launch for another game with exit code 7");
        check(code == ExitCodes.Ok && stop.Result.ExitCode == ExitCodes.Ok && h.Session.Stops == 1
            && h.Final.State == StatusStates.Stopped && h.Saw(StatusStates.Stopping),
            "--stop restores the session, answers 0 and ends the run as stopped");
        check(h.Runner.Submit(Options("--fps", "60")).Result.ExitCode == ExitCodes.Refused,
            "commands after the run ended are refused instead of waiting");
    }

    private static readonly HeadlessTimeouts Long = new()
    {
        Game = TimeSpan.FromSeconds(5), Restore = TimeSpan.FromMilliseconds(300), Poll = TimeSpan.FromMilliseconds(5)
    };

    private static readonly SessionError AccessLost = new("access-lost", "handle-access-lost", 5, "read", "frameCap",
        "UnityPlayer.dll+0x1234", "lost access");

    /// <summary>Puts the fake into the state the session reaches when access is lost and restoring fails.</summary>
    private static void Degrade(FakeSession s, params string[] leftovers)
    {
        s.Failure = SessionFailure.AccessLost;
        s.Error = AccessLost;
        s.LastMessage = "restoring";
        s.Leftovers = leftovers;
        s.StateValue = SessionState.Degraded;
    }

    private static void VerifyDegraded(Action<bool, string> check)
    {
        // Access lost, restore blocked, then the game exits: the run stays (longer than the restore
        // window), answers forwards with 10, and ends with final: true only when the game exits.
        Task<ControlReply> values = null, stop = null;
        StatusSnapshot whileDegraded = null;
        var h = new Harness(Options("--headless", "--launch"), s =>
        {
            Later(20, () => s.Activate(7));
            Later(60, () => Degrade(s, "antiFade"));
        }, timeouts: Long);
        Task.Run(async () =>
        {
            while (h.Session == null || h.Session.State != SessionState.Degraded) await Task.Delay(5);
            await Task.Delay(800); // well past the 300 ms restore window
            lock (h.Published) whileDegraded = h.Published[^1];
            values = h.Runner.Submit(Options("--fps", "90"));
            stop = h.Runner.Submit(Options("--stop"));
            await Task.WhenAll(values, stop);
            h.Session.Leftovers = Array.Empty<string>();
            h.Session.End(SessionState.GameExited);
        });
        var (code, elapsed) = h.Run();
        check(whileDegraded != null && whileDegraded.State == StatusStates.Degraded && !whileDegraded.Final
            && whileDegraded.Leftover == "antiFade" && whileDegraded.ErrorCode == "access-lost"
            && whileDegraded.ErrorCause == "handle-access-lost" && whileDegraded.ErrorWin32 == 5
            && whileDegraded.ErrorOperation == "read" && whileDegraded.ErrorFeature == "frameCap"
            && whileDegraded.ErrorAddress == "UnityPlayer.dll+0x1234",
            "a degraded session stays non-final past the restore window and reports leftovers with a structured error");
        check(values.Result.ExitCode == ExitCodes.SessionDegraded && stop.Result.ExitCode == ExitCodes.SessionDegraded
            && h.Session.Config.TargetFramerate != 90 && h.Session.Stops == 0,
            "forwarded values and --stop are answered at once with exit code 10 while degraded");
        check(code == ExitCodes.PatchFailed && h.Final.Final && h.Final.State == StatusStates.GameExited
            && h.Final.ErrorCode == "access-lost" && h.Final.Leftover == "" && h.Final.RestoreComplete == null
            && elapsed > TimeSpan.FromMilliseconds(800),
            "when the game exits the degraded run ends with final: true, exit 5 and no leftovers");

        // Access lost, then restoring succeeds later: exit 5 with restoreComplete: true.
        var restored = new Harness(Options("--headless", "--launch"), s =>
        {
            Later(20, () => s.Activate(7));
            Later(60, () => Degrade(s, "frameCap", "antiFade"));
            Later(600, () => { s.Leftovers = Array.Empty<string>(); s.RestoreComplete = true; s.End(SessionState.Failed); });
        }, timeouts: Long);
        (code, _) = restored.Run();
        check(code == ExitCodes.PatchFailed && restored.Final.State == StatusStates.Error && restored.Final.RestoreComplete == true
            && restored.Final.Leftover == "" && restored.Final.ErrorCode == "access-lost" && restored.Final.ErrorWin32 == 5,
            "a restore that completes after a failure ends with exit 5 and restoreComplete: true");
        check(restored.Saw(StatusStates.Degraded), "the degraded state was published before the restore completed");

        // Asked to stop, restoring is delayed (degraded), then completes: exit 0.
        Task<ControlReply> askedToStop = null;
        var stopped = new Harness(Options("--headless", "--launch"), s => Later(20, () => s.Activate(7)), s =>
        {
            Later(20, () => { s.Leftovers = new[] { "antiFade" }; s.StateValue = SessionState.Degraded; });
            Later(600, () => { s.Leftovers = Array.Empty<string>(); s.End(SessionState.Idle); });
        }, timeouts: Long);
        Task.Run(async () =>
        {
            while (stopped.Session == null || stopped.Session.State != SessionState.Active) await Task.Delay(5);
            askedToStop = stopped.Runner.Submit(Options("--stop"));
        });
        (code, _) = stopped.Run();
        check(code == ExitCodes.Ok && askedToStop.Result.ExitCode == ExitCodes.SessionDegraded
            && stopped.Final.State == StatusStates.Stopped && stopped.Saw(StatusStates.Degraded),
            "a stop whose restore was delayed answers 10 at once and the run still exits 0 once restored");
    }

    private static void VerifyAttachRunning(Action<bool, string> check)
    {
        var now = DateTime.UtcNow;
        var games = new[]
        {
            new RunningGame(10, Game, now.AddMinutes(-30)),
            new RunningGame(11, Game, now.AddMinutes(-1)),
            new RunningGame(12, Game, null),
        };
        var newest = new Harness(Options("--headless", "--attach", "--game", Game),
            s => { Later(20, () => s.Activate(s.StartedPid)); Later(80, () => s.End(SessionState.GameExited)); }, running: games);
        check(newest.Run().Code == ExitCodes.Ok && newest.Session.StartedPid == 11 && newest.Runner.ChosenPid == 11,
            "attach picks the newest of several matching processes");
        check(HeadlessRunner.Newest(new[] { new RunningGame(5, Game), new RunningGame(9, Game) }).Pid == 9,
            "without start times the highest PID is taken as newest");

        var adopted = new Harness(Options("--headless", "--attach"), s =>
        {
            s.Adopted = new[] { "antiFade" };
            Later(20, () => s.Activate(s.StartedPid));
            Later(80, () => s.End(SessionState.GameExited));
        }, running: new[] { new RunningGame(10, Game) });
        StatusSnapshot appliedWithAdoption = null;
        adopted.Runner.Published += snapshot => { if (snapshot.State == StatusStates.Applied) appliedWithAdoption = snapshot; };
        check(adopted.Run().Code == ExitCodes.Ok && appliedWithAdoption?.Adopted == "antiFade",
            "a taken-over leftover patch is reported in the status file's adopted list");

        Task<ControlReply> same = null, sameNoPath = null, other = null;
        var attached = new Harness(Options("--headless", "--attach", "--game", Game), s => Later(20, () => s.Activate(s.StartedPid)),
            s => Later(20, () => s.End(SessionState.Idle)), running: new[] { new RunningGame(10, Game) }, timeouts: Long);
        Task.Run(async () =>
        {
            while (attached.Session == null || attached.Session.State != SessionState.Active) await Task.Delay(5);
            same = attached.Runner.Submit(Options("--headless", "--attach", "--game", Game, "--fps", "75",
                "--status-file", @"C:\Temp\other.json"));
            await same;
            sameNoPath = attached.Runner.Submit(Options("--headless", "--launch", "--anti-fade", "off"));
            await sameNoPath;
            other = attached.Runner.Submit(Options("--headless", "--attach", "--game", @"D:\Other\NexusAnima.exe", "--fps", "30"));
            await other;
            await attached.Runner.Submit(Options("--stop"));
        });
        int attachedCode = attached.Run().Code;
        check(same.Result.ExitCode == ExitCodes.Ok && attached.Session.Config.TargetFramerate == 75 && attached.Session.Starts == 1,
            "a second headless attach for the attached game forwards its values and exits 0 without a second session");
        check(sameNoPath.Result.ExitCode == ExitCodes.Ok && !attached.Session.Config.DisableCameraFade,
            "a forwarded launch without --game is treated as the same game");
        check(other.Result.ExitCode == ExitCodes.Refused && attached.Session.Config.TargetFramerate == 75 && attachedCode == ExitCodes.Ok,
            "a forwarded attach for a different game is refused with 7 and changes nothing");
    }

    private static void VerifyEndGame(Action<bool, string> check)
    {
        foreach (bool restores in new[] { true, false })
        {
            Task<ControlReply> reply = null;
            List<string> calls = new();
            Harness h = null;
            h = new Harness(Options("--headless", "--launch"), s =>
            {
                s.Activate(42);
                s.OnEndGame = session => calls.Add(session.IsRunning ? "close before restore" : "close");
                reply = h.Runner.Submit(Options("--end-game"));
            }, s =>
            {
                calls.Add("restore");
                if (!restores) s.Failure = SessionFailure.RestoreIncomplete;
                s.End(restores ? SessionState.Idle : SessionState.Failed);
            });
            var (code, _) = h.Run();
            check(restores
                    ? code == ExitCodes.Ok && reply.Result.ExitCode == code && calls.SequenceEqual(new[] { "restore", "close" })
                    : code == ExitCodes.PatchFailed && reply.Result.ExitCode == code && calls.SequenceEqual(new[] { "restore" }),
                restores ? "--end-game closes only after headless restoration" : "--end-game reports failed restoration without closing");
        }

        var expected = new RunningGame(42, Game, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        foreach (var (actual, exits, expectedCalls) in new[]
        {
            (expected with { Path = @"D:\Other\NexusAnima.exe" }, false, Array.Empty<string>()),
            (expected with { StartTime = expected.StartTime.Value.AddSeconds(1) }, false, Array.Empty<string>()),
            (expected with { Path = Game.ToUpperInvariant() }, true, new[] { "close", "wait 15000" }),
            (expected, false, new[] { "close", "wait 15000", "kill", "log" })
        })
        {
            List<string> calls = new();
            string error = GameProcessExit.End(expected, actual, () => calls.Add("close"),
                milliseconds => { calls.Add($"wait {milliseconds}"); return exits; },
                () => calls.Add("kill"), _ => calls.Add("log"));
            check((error != null) == (expectedCalls.Length == 0) && calls.SequenceEqual(expectedCalls),
                $"game close decision for path {actual.Path}, start time {actual.StartTime:O}, graceful exit {exits}");
        }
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
