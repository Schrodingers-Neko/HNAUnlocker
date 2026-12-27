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
        VerifyProcessAccess(check);
        VerifyLeftoverRecognition(check);
    }

    private static void VerifyExitCodes(Action<bool, string> check)
    {
        check(ExitCodes.Ok == 0 && ExitCodes.InternalError == 1 && ExitCodes.BadArguments == 2 && ExitCodes.GameNotFound == 3
            && ExitCodes.Timeout == 4 && ExitCodes.PatchFailed == 5 && ExitCodes.UnsupportedGame == 6 && ExitCodes.Refused == 7
            && ExitCodes.NotElevated == 8 && ExitCodes.NotRunning == 9 && ExitCodes.SessionDegraded == 10,
            "exit code values match the documented table");
        check(ExitCodes.Names.Count == 11 && ExitCodes.Names.Keys.SequenceEqual(Enumerable.Range(0, 11))
            && ExitCodes.Names.Values.Distinct().Count() == 11 && ExitCodes.NameOf(77) == "internal-error"
            && ExitCodes.NameOf(10) == "session-degraded",
            "every exit code has one unique machine name");
        foreach (var sample in new (SessionFailure Failure, int Code, string Error)[]
        {
            (SessionFailure.None, 0, "ok"), (SessionFailure.GameNotFound, 3, "game-not-found"), (SessionFailure.Timeout, 4, "timeout"),
            (SessionFailure.AttachFailed, 5, "attach-failed"), (SessionFailure.PatchFailed, 5, "patch-failed"),
            (SessionFailure.RestoreIncomplete, 5, "restore-incomplete"), (SessionFailure.UnsupportedGame, 6, "unsupported-game"),
            (SessionFailure.NotElevated, 8, "not-elevated"),
            (SessionFailure.AccessLost, 5, "access-lost"),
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
        VerifyFeatures(check, root);
        check(root.GetProperty("app").GetString() == "HNAUnlocker" && root.GetProperty("version").GetString() == "9.8.7"
            && root.GetProperty("capabilitiesFormat").GetInt32() == Capabilities.FormatVersion
            && root.GetProperty("statusFormat").GetInt32() == StatusFile.FormatVersion,
            "capabilities report the app, version and both format versions");
        check(names.SequenceEqual(CommandLineOptions.Options.Select(o => o.Name))
            && names.Contains("--window-mode") && names.Contains("--resolution"),
            "capabilities list exactly the options the parser accepts");
        string[] contract = { "--launch", "--attach", "--fps", "--fov", "--anti-fade", "--exit-with-game", "--game", "--minimized", "--help" };
        check(contract.All(name => root.GetProperty("options").EnumerateArray()
                .Any(o => o.GetProperty("name").GetString() == name && o.GetProperty("since").GetString() == "0.3.0")),
            "every 0.3.0 option is still offered");
        JsonElement fps = root.GetProperty("options").EnumerateArray().First(o => o.GetProperty("name").GetString() == "--fps");
        check(fps.GetProperty("value").GetString() == "integer" && fps.GetProperty("min").GetDouble() == 10 && fps.GetProperty("max").GetDouble() == 240,
            "value options carry their kind and range");
        JsonElement endGame = root.GetProperty("options").EnumerateArray().First(o => o.GetProperty("name").GetString() == "--end-game");
        check(endGame.GetProperty("alone").GetBoolean() && !endGame.GetProperty("headlessOnly").GetBoolean()
            && endGame.GetProperty("since").GetString() == "0.6.0"
            && root.GetProperty("forwardedToRunningInstance").EnumerateArray().Any(o => o.GetString() == "--end-game"),
            "capabilities advertise --end-game as a standalone forwarded command since 0.6.0");
        check(root.GetProperty("exitCodes").EnumerateObject().Select(p => (int.Parse(p.Name), p.Value.GetString()))
                .SequenceEqual(ExitCodes.Names.Select(p => (p.Key, p.Value)))
            && root.GetProperty("statusStates").EnumerateArray().Select(e => e.GetString()).SequenceEqual(StatusStates.All)
            && root.GetProperty("defaults").GetProperty("timeoutSeconds").GetInt32() == CommandLineOptions.DefaultTimeoutSeconds
            && root.GetProperty("statusFormat").GetInt32() == 2,
            "capabilities include the exit-code table, the status states and the default timeout");
        foreach (OptionInfo option in CommandLineOptions.Options)
        {
            string[] args = option.Name switch
            {
                "--fps" => new[] { "--fps", "60" },
                "--fov" => new[] { "--fov", "1" },
                "--anti-fade" or "--exit-with-game" => new[] { option.Name, "on" },
                "--game" => new[] { "--game", @"C:\G\NexusAnima.exe" },
                "--window-mode" => new[] { "--window-mode", "fullscreen" },
                "--resolution" => new[] { "--resolution", "screen" },
                "--status-file" => new[] { "--headless", "--launch", "--status-file", @"C:\T\s.json" },
                "--timeout" => new[] { "--headless", "--launch", "--timeout", "60" },
                "--headless" => new[] { "--headless", "--launch" },
                _ => new[] { option.Name }
            };
            check(CommandLineOptions.TryParse(args, out _, out _), $"advertised option {option.Name} is accepted by the parser");
        }
    }

    private static void VerifyFeatures(Action<bool, string> check, JsonElement root)
    {
        var features = root.GetProperty("features").EnumerateArray()
            .ToDictionary(f => f.GetProperty("name").GetString(), f => f.GetProperty("since").GetString());
        check(features.TryGetValue("attach-running-game", out string attach) && attach == "0.5.0"
            && features.TryGetValue("adopt-leftover-patches", out string adopt) && adopt == "0.5.0"
            && features.TryGetValue("degraded-state", out string degraded) && degraded == "0.5.0"
            && features.TryGetValue("reopen-on-access-lost", out string reopen) && reopen == "0.5.0"
            && features.TryGetValue("forward-to-attached-session", out string forward) && forward == "0.5.0"
            && features.TryGetValue("end-game", out string endGame) && endGame == "0.6.0"
            && features.TryGetValue("headless", out string headless) && headless == "0.4.0",
            "capabilities advertise attaching, taking over leftovers and degraded mode with their since versions");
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
                check(r.GetProperty("format").GetInt32() == 2 && r.GetProperty("version").GetString() == "0.4.0"
                    && r.GetProperty("leftover").GetArrayLength() == 0 && r.GetProperty("adopted").GetArrayLength() == 0
                    && r.GetProperty("restoreComplete").ValueKind == JsonValueKind.Null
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

            var degraded = snapshot with
            {
                State = StatusStates.Degraded, Leftover = "frameCap,antiFade", Adopted = "antiFade", ErrorCode = "access-lost",
                ErrorCause = "handle-access-lost", ErrorWin32 = 5, ErrorOperation = "read", ErrorFeature = "frameCap",
                ErrorAddress = "UnityPlayer.dll+0x1234", ErrorMessage = "lost"
            };
            check(file.Write(degraded, DateTimeOffset.UnixEpoch), "a degraded snapshot is written");
            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path)))
            {
                JsonElement r = doc.RootElement, e = r.GetProperty("error");
                check(r.GetProperty("state").GetString() == "degraded" && !r.GetProperty("final").GetBoolean()
                    && r.GetProperty("leftover").EnumerateArray().Select(x => x.GetString()).SequenceEqual(new[] { "frameCap", "antiFade" })
                    && r.GetProperty("adopted").EnumerateArray().Select(x => x.GetString()).SequenceEqual(new[] { "antiFade" })
                    && e.GetProperty("code").GetString() == "access-lost" && e.GetProperty("cause").GetString() == "handle-access-lost"
                    && e.GetProperty("win32").GetInt32() == 5 && e.GetProperty("operation").GetString() == "read"
                    && e.GetProperty("feature").GetString() == "frameCap" && e.GetProperty("address").GetString() == "UnityPlayer.dll+0x1234"
                    && e.GetProperty("message").GetString() == "lost",
                    "format 2 carries the degraded state, leftover and adopted lists and the structured error");
            }

            var final = snapshot with { State = StatusStates.Error, Final = true, ExitCode = 4, ErrorCode = "timeout", ErrorMessage = "late", RestoreComplete = true };
            check(file.Write(final, DateTimeOffset.UnixEpoch), "a later snapshot replaces the earlier one");
            using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(path)))
            {
                JsonElement r = doc.RootElement;
                check(r.GetProperty("final").GetBoolean() && r.GetProperty("exitCode").GetInt32() == 4
                    && r.GetProperty("error").GetProperty("code").GetString() == "timeout"
                    && r.GetProperty("error").GetProperty("message").GetString() == "late" && r.GetProperty("sequence").GetInt64() == 3
                    && r.GetProperty("error").GetProperty("cause").ValueKind == JsonValueKind.Null
                    && r.GetProperty("restoreComplete").GetBoolean(),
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

    // ------------------------------------------------------------------ process access (own process, real handles)
    private static void VerifyProcessAccess(Action<bool, string> check)
    {
        foreach (var sample in new (uint State, uint Protect, int Win32, bool Write, AccessCause Want)[]
        {
            (Native.MEM_COMMIT, 0x04, 5, false, AccessCause.HandleAccessLost),
            (Native.MEM_COMMIT, 0x04, 299, false, AccessCause.Unknown),
            (Native.MEM_COMMIT, 0x01, 299, false, AccessCause.PageProtectionChanged),
            (Native.MEM_COMMIT, 0x104, 5, false, AccessCause.PageProtectionChanged),
            (Native.MEM_COMMIT, 0x02, 5, true, AccessCause.PageProtectionChanged),
            (Native.MEM_COMMIT, 0x20, 5, false, AccessCause.HandleAccessLost),
            (0x10000u, 0x01, 5, false, AccessCause.PageReleased),
        })
            check(TargetProcess.ClassifyPage(sample.State, sample.Protect, sample.Win32, sample.Write) == sample.Want,
                $"page state 0x{sample.State:X}/0x{sample.Protect:X} with error {sample.Win32} is {sample.Want}");
        check(AccessCauses.Name(AccessCause.HandleAccessLost) == "handle-access-lost"
            && AccessCauses.Name(AccessCause.PageProtectionChanged) == "page-protection-changed"
            && AccessCauses.Name(AccessCause.ValueChanged) == "value-changed" && AccessCauses.Name(AccessCause.None) == null,
            "access causes have stable names");
        check(UnlockSession.RestoreBackoff(0) == TimeSpan.FromSeconds(1) && UnlockSession.RestoreBackoff(3) == TimeSpan.FromSeconds(10)
            && UnlockSession.RestoreBackoff(4) == TimeSpan.FromSeconds(30) && UnlockSession.RestoreBackoff(40) == TimeSpan.FromSeconds(30)
            && UnlockSession.ReopenDelaysMs.Sum() <= 30000 && UnlockSession.ReopenDelaysMs.Length == 4,
            "restore retries back off 1, 2, 5, 10 then 30 s, and the reopen window stays under 30 s");

        uint self = (uint)Environment.ProcessId;
        uint full = Native.PROCESS_QUERY_INFORMATION | Native.PROCESS_VM_READ;
        IntPtr memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(16);
        try
        {
            System.Runtime.InteropServices.Marshal.WriteInt32(memory, 0x5EED);
            ulong address = (ulong)memory.ToInt64();
            // A handle that lost its read right, like the 2026-11-30 incident: query works, reads are denied.
            using (var reduced = new TargetProcess(self, Native.PROCESS_QUERY_INFORMATION, full))
            {
                var denied = reduced.TryReadInt32(address, out _);
                AccessCause cause = reduced.Diagnose(address, denied.Win32Error, write: false);
                check(!denied.Succeeded && denied.Win32Error == 5 && cause == AccessCause.HandleAccessLost,
                    "a read denied on an existing handle over a readable page is diagnosed as a lost handle");
                check(reduced.CheckLiveness() == ProcessLiveness.Alive && reduced.IsAlive,
                    "the process is still known to be alive while reads are denied");
                bool reopened = reduced.TryReopen(out int error);
                var after = reduced.TryReadInt32(address, out int value);
                check(reopened && error == 0 && reduced.Reopens == 1 && after.Succeeded && value == 0x5EED,
                    "reopening with the original rights restores reads on the same process");
            }
            // A handle without even the query right must not be mistaken for an exited process.
            using (var blind = new TargetProcess(self, Native.PROCESS_VM_READ, full))
                check(blind.CheckLiveness() == ProcessLiveness.Alive && blind.IsAlive && !blind.HasConfirmedExit,
                    "without query rights the separate liveness handle still reports the process alive");
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(memory); }

        using (var proc = new TargetProcess(self))
        {
            IntPtr page = Native.VirtualAllocEx(proc.Handle, IntPtr.Zero, (IntPtr)4096, Native.MEM_COMMIT | Native.MEM_RESERVE, 0x01);
            try
            {
                var read = proc.TryReadInt32((ulong)page.ToInt64(), out _);
                check(page != IntPtr.Zero && !read.Succeeded
                    && proc.Diagnose((ulong)page.ToInt64(), read.Win32Error, write: false) == AccessCause.PageProtectionChanged,
                    "a read from a no-access page is diagnosed as a page protection change, not a lost handle");
            }
            finally { Native.VirtualFreeEx(proc.Handle, page, IntPtr.Zero, Native.MEM_RELEASE); }
        }

        using var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c exit 0") { UseShellExecute = false, CreateNoWindow = true })!;
        TargetProcess target = null;
        try
        {
            try { target = new TargetProcess((uint)child.Id, readOnly: true); }
            catch (InvalidOperationException) { }
            child.WaitForExit(10000);
            if (target != null)
                check(target.CheckLiveness() == ProcessLiveness.Exited && !target.IsAlive && target.HasConfirmedExit
                    && !target.TryReopen(out _),
                    "an exited process is confirmed as exited and is never reopened");
        }
        finally { target?.Dispose(); }
    }

    // ------------------------------------------------------------------ leftover anti-fade wrapper
    private static void VerifyLeftoverRecognition(Action<bool, string> check)
    {
        const ulong entry = 0x7FF6_1234_5678;          // 8-byte aligned helper entry
        const ulong region = 0x7FF6_1200_0000;         // allocation granularity aligned, as AllocateNear returns
        ulong wrapper = region + 0x1000, gateway = region + 0x1100;
        byte[] prologue = { 0x56, 0x57, 0x53, 0x48, 0x83, 0xEC, 0x60, 0x0F, 0x29, 0x74, 0x24, 0x50 };
        byte[] word = ExecutableEntryPatch.BuildEntryWord(entry, wrapper);
        byte[] live = word.Concat(prologue.Skip(8)).ToArray();

        check(AntiFadePatcher.ParseOwnEntry(entry, live) == wrapper, "this version's entry jump is recognised with its wrapper address");
        check(AntiFadePatcher.ParseOwnEntry(entry, prologue) == null, "the original instructions are not a leftover");
        byte[] otherHook = (byte[])live.Clone(); otherHook[5] = 0x90;
        byte[] callNotJump = (byte[])live.Clone(); callNotJump[0] = 0xE8;
        byte[] changedSuffix = (byte[])live.Clone(); changedSuffix[^1] ^= 0xFF;
        byte[] misaligned = ExecutableEntryPatch.BuildEntryWord(entry, wrapper + 0x10).Concat(prologue.Skip(8)).ToArray();
        check(AntiFadePatcher.ParseOwnEntry(entry, otherHook) == null && AntiFadePatcher.ParseOwnEntry(entry, callNotJump) == null
            && AntiFadePatcher.ParseOwnEntry(entry, changedSuffix) == null && AntiFadePatcher.ParseOwnEntry(entry, misaligned) == null,
            "another hook, a call, a changed suffix or an unaligned target is never taken for our wrapper");

        var guards = new List<(ulong Address, byte Mask)> { (0x7FF6_2000_0000, 0x01) };
        byte[] expectedWrapper = AntiFadePatcher.BuildWrapper(wrapper, region, guards);
        byte[] expectedGateway = AntiFadePatcher.BuildGateway(gateway, entry, prologue);
        byte[] state = new byte[56];
        BitConverter.GetBytes(1.0f).CopyTo(state, AntiFadePatcher.OneOffset);
        BitConverter.GetBytes(gateway).CopyTo(state, AntiFadePatcher.GatewayPointerOffset);
        state[AntiFadePatcher.EnabledOffset] = 1;
        check(AntiFadePatcher.LeftoverMatches(region, state, expectedWrapper, expectedGateway, expectedWrapper, expectedGateway),
            "an exact leftover state page, wrapper and gateway are accepted for takeover");
        byte[] wrongWrapper = (byte[])expectedWrapper.Clone(); wrongWrapper[10] ^= 0x01;
        byte[] wrongGateway = (byte[])expectedGateway.Clone(); wrongGateway[^1] ^= 0x01;
        byte[] wrongOne = (byte[])state.Clone(); BitConverter.GetBytes(0.5f).CopyTo(wrongOne, AntiFadePatcher.OneOffset);
        byte[] wrongPointer = (byte[])state.Clone(); BitConverter.GetBytes(gateway + 8).CopyTo(wrongPointer, AntiFadePatcher.GatewayPointerOffset);
        byte[] otherGuards = AntiFadePatcher.BuildWrapper(wrapper, region, new List<(ulong, byte)>());
        check(!AntiFadePatcher.LeftoverMatches(region, state, wrongWrapper, expectedGateway, expectedWrapper, expectedGateway)
            && !AntiFadePatcher.LeftoverMatches(region, state, expectedWrapper, wrongGateway, expectedWrapper, expectedGateway)
            && !AntiFadePatcher.LeftoverMatches(region, wrongOne, expectedWrapper, expectedGateway, expectedWrapper, expectedGateway)
            && !AntiFadePatcher.LeftoverMatches(region, wrongPointer, expectedWrapper, expectedGateway, expectedWrapper, expectedGateway)
            && !AntiFadePatcher.LeftoverMatches(region, state, otherGuards, expectedGateway, expectedWrapper, expectedGateway)
            && !AntiFadePatcher.LeftoverMatches(region, null, expectedWrapper, expectedGateway, expectedWrapper, expectedGateway),
            "a single differing byte, wrong constants, other hotfix guards or an unreadable page refuse the takeover");
    }
}
