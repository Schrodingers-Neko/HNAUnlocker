using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using HNAUnlocker.Core;

/// <summary>Exit codes, --capabilities JSON, the status file and the control channel.</summary>
internal static class MachineInterfaceVerification
{
    public static void Run(Action<bool, string> check)
    {
        VerifyExitCodes(check);
        VerifyCapabilities(check);
        VerifyStatusFile(check);
        VerifyControlChannel(check);
    }

    private static void VerifyExitCodes(Action<bool, string> check)
    {
        check(ExitCodes.Ok == 0 && ExitCodes.InternalError == 1 && ExitCodes.BadArguments == 2 && ExitCodes.GameNotFound == 3
            && ExitCodes.Timeout == 4 && ExitCodes.PatchFailed == 5 && ExitCodes.UnsupportedGame == 6 && ExitCodes.Refused == 7
            && ExitCodes.NotElevated == 8 && ExitCodes.NotRunning == 9,
            "exit code values match the documented table");
        check(ExitCodes.Names.Count == 10 && ExitCodes.Names.Keys.SequenceEqual(Enumerable.Range(0, 10))
            && ExitCodes.Names.Values.Distinct().Count() == 10 && ExitCodes.NameOf(77) == "internal-error",
            "every exit code has one unique machine name");
        foreach (var sample in new (SessionFailure Failure, int Code, string Error)[]
        {
            (SessionFailure.None, 0, "ok"), (SessionFailure.GameNotFound, 3, "game-not-found"), (SessionFailure.Timeout, 4, "timeout"),
            (SessionFailure.AttachFailed, 5, "attach-failed"), (SessionFailure.PatchFailed, 5, "patch-failed"),
            (SessionFailure.RestoreIncomplete, 5, "restore-incomplete"), (SessionFailure.UnsupportedGame, 6, "unsupported-game"),
            (SessionFailure.NotElevated, 8, "not-elevated"),
        })
            check(ExitCodes.FromFailure(sample.Failure) == sample.Code && ExitCodes.ErrorCodeOf(sample.Failure) == sample.Error,
                $"session failure {sample.Failure} maps to exit code {sample.Code} and error {sample.Error}");

        check(UnlockSession.Classify(new SessionFailureException(SessionFailure.Timeout, "x"), DiagnosticStep.ResolveFrameCap) == SessionFailure.Timeout
            && UnlockSession.Classify(new InvalidOperationException(), DiagnosticStep.ResolveFrameCap) == SessionFailure.UnsupportedGame
            && UnlockSession.Classify(new InvalidOperationException(), DiagnosticStep.OpenGame) == SessionFailure.AttachFailed
            && UnlockSession.Classify(new InvalidOperationException(), DiagnosticStep.WaitForGame) == SessionFailure.GameNotFound
            && UnlockSession.Classify(new InvalidOperationException(), DiagnosticStep.InitialReadback) == SessionFailure.PatchFailed,
            "session failures are classified by their own kind first, then by the phase they happened in");
    }

    private static void VerifyCapabilities(Action<bool, string> check)
    {
        using JsonDocument document = JsonDocument.Parse(Capabilities.ToJson("9.8.7"));
        JsonElement root = document.RootElement;
        string[] names = root.GetProperty("options").EnumerateArray().Select(o => o.GetProperty("name").GetString()).ToArray();
        check(root.GetProperty("app").GetString() == "HNAUnlocker" && root.GetProperty("version").GetString() == "9.8.7"
            && root.GetProperty("capabilitiesFormat").GetInt32() == Capabilities.FormatVersion
            && root.GetProperty("statusFormat").GetInt32() == StatusFile.FormatVersion,
            "capabilities report the app, version and both format versions");
        check(names.SequenceEqual(CommandLineOptions.Options.Select(o => o.Name)),
            "capabilities list exactly the options the parser accepts");
        string[] contract = { "--launch", "--attach", "--fps", "--fov", "--anti-fade", "--exit-with-game", "--game", "--minimized", "--help" };
        check(contract.All(name => root.GetProperty("options").EnumerateArray()
                .Any(o => o.GetProperty("name").GetString() == name && o.GetProperty("since").GetString() == "0.3.0")),
            "every 0.3.0 option is still offered");
        JsonElement fps = root.GetProperty("options").EnumerateArray().First(o => o.GetProperty("name").GetString() == "--fps");
        check(fps.GetProperty("value").GetString() == "integer" && fps.GetProperty("min").GetDouble() == 10 && fps.GetProperty("max").GetDouble() == 480,
            "value options carry their kind and range");
        check(root.GetProperty("exitCodes").EnumerateObject().Select(p => (int.Parse(p.Name), p.Value.GetString()))
                .SequenceEqual(ExitCodes.Names.Select(p => (p.Key, p.Value)))
            && root.GetProperty("statusStates").EnumerateArray().Select(e => e.GetString()).SequenceEqual(StatusStates.All)
            && root.GetProperty("defaults").GetProperty("timeoutSeconds").GetInt32() == CommandLineOptions.DefaultTimeoutSeconds,
            "capabilities include the exit-code table, the status states and the default timeout");
        foreach (OptionInfo option in CommandLineOptions.Options)
        {
            string[] args = option.Name switch
            {
                "--fps" => new[] { "--fps", "60" },
                "--fov" => new[] { "--fov", "1" },
                "--anti-fade" or "--exit-with-game" => new[] { option.Name, "on" },
                "--game" => new[] { "--game", @"C:\G\NexusAnima.exe" },
                "--status-file" => new[] { "--headless", "--launch", "--status-file", @"C:\T\s.json" },
                "--timeout" => new[] { "--headless", "--launch", "--timeout", "60" },
                "--headless" => new[] { "--headless", "--launch" },
                _ => new[] { option.Name }
            };
            check(CommandLineOptions.TryParse(args, out _, out _), $"advertised option {option.Name} is accepted by the parser");
        }
    }

    private static void VerifyStatusFile(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "HNAUnlocker-status-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(root, "nested", "status.json");
        try
        {
            var file = new StatusFile(path, "0.4.0", 1234);
            var snapshot = new StatusSnapshot
            {
                State = StatusStates.Applied, GamePid = 42, RequestedFps = 144, AppliedFps = 144, RequestedFov = 5, AppliedFov = 5,
                FovStatus = FeatureStates.Active, RequestedAntiFade = true, AppliedAntiFade = null,
                AntiFadeStatus = FeatureStates.Pending, Message = "ok 日本語"
            };
            check(file.Write(snapshot, DateTimeOffset.UnixEpoch), "the status file is written, creating its folder");
            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path)))
            {
                JsonElement r = doc.RootElement;
                check(r.GetProperty("format").GetInt32() == 1 && r.GetProperty("version").GetString() == "0.4.0"
                    && r.GetProperty("pid").GetInt32() == 1234 && r.GetProperty("state").GetString() == "applied"
                    && !r.GetProperty("final").GetBoolean() && r.GetProperty("exitCode").ValueKind == JsonValueKind.Null
                    && r.GetProperty("gamePid").GetInt32() == 42
                    && r.GetProperty("fps").GetProperty("requested").GetInt32() == 144 && r.GetProperty("fps").GetProperty("applied").GetInt32() == 144
                    && r.GetProperty("fov").GetProperty("applied").GetDouble() == 5 && r.GetProperty("fov").GetProperty("status").GetString() == "active"
                    && r.GetProperty("antiFade").GetProperty("requested").GetBoolean()
                    && r.GetProperty("antiFade").GetProperty("applied").ValueKind == JsonValueKind.Null
                    && r.GetProperty("error").ValueKind == JsonValueKind.Null
                    && r.GetProperty("message").GetString() == "ok 日本語"
                    && r.GetProperty("updated").GetString() == "1970-01-01T00:00:00.000Z"
                    && r.GetProperty("sequence").GetInt64() == 1,
                    "the status JSON carries every documented field");
            }

            var final = snapshot with { State = StatusStates.Error, Final = true, ExitCode = 4, ErrorCode = "timeout", ErrorMessage = "late" };
            check(file.Write(final, DateTimeOffset.UnixEpoch), "a later snapshot replaces the earlier one");
            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path)))
            {
                JsonElement r = doc.RootElement;
                check(r.GetProperty("final").GetBoolean() && r.GetProperty("exitCode").GetInt32() == 4
                    && r.GetProperty("error").GetProperty("code").GetString() == "timeout"
                    && r.GetProperty("error").GetProperty("message").GetString() == "late" && r.GetProperty("sequence").GetInt64() == 2,
                    "the final snapshot is marked final with its exit code and error");
            }
            check(Directory.GetFiles(Path.GetDirectoryName(path)!).Length == 1, "no temporary file is left behind");

            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool written;
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                written = file.Write(snapshot, DateTimeOffset.UnixEpoch);
            check(!written && clock.Elapsed < TimeSpan.FromSeconds(2) && Directory.GetFiles(Path.GetDirectoryName(path)!).Length == 1,
                "a file locked by a reader makes the write give up after bounded retries without leaving a temporary file");
            check(file.Write(snapshot, DateTimeOffset.UnixEpoch), "writing works again once the reader closes the file");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static void VerifyControlChannel(Action<bool, string> check)
    {
        string name = "HNAUnlocker.Test." + Guid.NewGuid().ToString("N");
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        string[] received = null;
        using var server = new ControlServer(name, async args =>
        {
            received = args;
            if (args.Contains("--slow")) await Task.Delay(2000);
            return new ControlReply(args.Contains("--stop") ? 0 : 7, "reply to " + string.Join(" ", args), ShowWindow: true);
        }, security);
        server.Start();

        ControlReply reply = ControlChannel.Send(name, new[] { "--fps", "90", "日本語 path" }, TimeSpan.FromSeconds(5));
        check(reply != null && reply.ExitCode == 7 && reply.Message == "reply to --fps 90 日本語 path" && reply.ShowWindow
            && received.SequenceEqual(new[] { "--fps", "90", "日本語 path" }),
            "a forwarded command line arrives intact and its reply returns to the caller");
        check(ControlChannel.Send(name, new[] { "--stop" }, TimeSpan.FromSeconds(5))?.ExitCode == 0,
            "the server keeps serving later connections");
        var burst = System.Diagnostics.Stopwatch.StartNew();
        int answered = Enumerable.Range(0, 20).Count(i =>
            ControlChannel.Send(name, new[] { "--stop", i.ToString() }, TimeSpan.FromSeconds(5),
                connectTimeout: TimeSpan.FromSeconds(1))?.ExitCode == 0);
        check(answered == 20 && burst.Elapsed < TimeSpan.FromSeconds(5),
            "twenty back-to-back forwards are all answered without waiting on the previous connection");
        check(ControlChannel.Send(name, new[] { "--fps", "1" }, TimeSpan.FromSeconds(5), _ => false)?.ExitCode == ExitCodes.Refused,
            "a server that fails the identity check is never sent the command");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        ControlReply slow = ControlChannel.Send(name, new[] { "--slow" }, TimeSpan.FromMilliseconds(300));
        check(slow?.ExitCode == ExitCodes.Refused && clock.Elapsed < TimeSpan.FromSeconds(2),
            "a reply that does not arrive in time is reported as refused instead of waiting");
        check(ControlChannel.Send("HNAUnlocker.Test.none." + Guid.NewGuid().ToString("N"), new[] { "--stop" },
                TimeSpan.FromSeconds(1), connectTimeout: TimeSpan.FromMilliseconds(200)) == null,
            "with no instance listening the caller learns that within the connect timeout");

        Thread.Sleep(2000); // let the slow handler finish before checking raw input handling
        using (var raw = new NamedPipeClientStream(".", name, PipeDirection.InOut))
        {
            raw.Connect(2000);
            byte[] bad = Encoding.UTF8.GetBytes("{\"args\":[1,2]}\n");
            raw.Write(bad, 0, bad.Length);
            raw.Flush();
            string line = new StreamReader(raw, Encoding.UTF8).ReadLine();
            check(line != null && JsonDocument.Parse(line).RootElement.GetProperty("exitCode").GetInt32() == ExitCodes.BadArguments,
                "a malformed forwarded command is answered with exit code 2");
        }
        server.Stop(TimeSpan.FromSeconds(1));
        check(ControlChannel.Send(name, new[] { "--stop" }, TimeSpan.FromSeconds(1), connectTimeout: TimeSpan.FromMilliseconds(200)) == null,
            "a stopped server no longer accepts commands");
    }
}
