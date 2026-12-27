using HNAUnlocker.Core;

internal static class CommandLineVerification
{
    private const string Game = @"C:\Games\Nexus Anima\NexusAnima.exe";

    public static void Run(Action<bool, string> check)
    {
        VerifyParsing(check);
        VerifyRejections(check);
        VerifyRoundTrip(check);
        VerifyLaunchDisplay(check);
        VerifyQuoting(check);
        VerifyMachineOptions(check);
        VerifyLocalization(check);
    }

    private static CommandLineOptions Parse(params string[] args) =>
        CommandLineOptions.TryParse(args, out var options, out _) ? options : null;

    private static string ErrorKey(params string[] args) =>
        CommandLineOptions.TryParse(args, out _, out var error) ? null : error.Key;

    private static void VerifyLaunchDisplay(Action<bool, string> check)
    {
        var full = Parse("--launch", "--WINDOW-MODE=FullScreen", "--resolution", "1920X1080", "--", "-popupwindow");
        check(full?.WindowMode == LaunchWindowMode.Fullscreen && full.Resolution == LaunchResolution.Fixed(1920, 1080)
            && full.GameArguments.SequenceEqual(["-popupwindow"]) && full.IsEquivalentTo(Parse(full.ToArguments().ToArray())),
            "launch display options round-trip with the game's own arguments");
        var window = Parse("--window-mode", "windowed", "--resolution=screen");
        var defaults = Parse("--window-mode=default", "--resolution", "default");
        check(window?.WindowMode == LaunchWindowMode.Windowed && window.Resolution == LaunchResolution.MainScreen
            && defaults?.WindowMode == LaunchWindowMode.Default && defaults.Resolution == LaunchResolution.Follow
            && !defaults.IsEmpty && !defaults.IsValueChangeOnly
            && defaults.ToArguments().SequenceEqual(["--window-mode", "default", "--resolution", "default"]),
            "explicit defaults and screen choices are distinct from absent options");
        check(GameLauncher.WindowArguments(LaunchWindowMode.Default).Count == 0
            && GameLauncher.WindowArguments(LaunchWindowMode.Windowed).SequenceEqual(["-screen-fullscreen", "0"])
            && GameLauncher.WindowArguments(LaunchWindowMode.Fullscreen).SequenceEqual(["-screen-fullscreen", "1"]),
            "desktop launch generates only the selected window-mode arguments");

        foreach (string bad in new[] { "borderless", "1", "" })
            check(ErrorKey("--fps", "144", "--window-mode=" + bad) == "Cli.InvalidWindowMode",
                $"bad window mode '{bad}' rejects the whole command line");
        foreach (string bad in new[] { "follow", "1920", "0x1080", "1920x-1", "1920x1080x1", "2147483648x1080", "1920x 1080", "" })
            check(ErrorKey("--fps", "144", "--resolution=" + bad) == "Cli.InvalidResolution",
                $"bad resolution '{bad}' rejects the whole command line");
    }

    private static void VerifyParsing(Action<bool, string> check)
    {
        check(Parse()?.IsEmpty == true, "an empty command line parses to no options");

        var full = Parse("--launch", "--fps", "144", "--fov", "-3.5", "--anti-fade", "on", "--exit-with-game", "off",
            "--minimized", "--game", Game, "--", "-screen-fullscreen", "0", "--fps");
        check(full != null && full.Action == CommandLineAction.Launch && full.Fps == 144 && full.Fov == -3.5
            && full.AntiFade == true && full.ExitWithGame == false && full.Minimized
            && string.Equals(full.GamePath, Game, StringComparison.OrdinalIgnoreCase)
            && full.GameArguments.SequenceEqual(new[] { "-screen-fullscreen", "0", "--fps" }),
            "every option parses, and everything after -- is kept verbatim as game arguments");

        var inline = Parse("--FPS=60", "--anti-fade=false", "--attach");
        check(inline != null && inline.Fps == 60 && inline.AntiFade == false && inline.Action == CommandLineAction.Attach,
            "option names are case-insensitive and accept --name=value");

        check(Parse("--fov", "1.239")?.Fov == 1.24, "FOV values round to two decimals like the window");
        check(Parse("--fps", "10")?.Fps == 10 && Parse("--fps", "240")?.Fps == 240
            && Parse("--fov", "-60")?.Fov == -60 && Parse("--fov", "60")?.Fov == 60,
            "range limits are inclusive");
        check(Parse("-h")?.ShowHelp == true && Parse("/?")?.ShowHelp == true && Parse("--help")?.ShowHelp == true,
            "help has the usual spellings");
        check(Parse("--anti-fade", "1")?.AntiFade == true && Parse("--anti-fade", "OFF")?.AntiFade == false,
            "switches accept on/off, true/false and 1/0");
    }

    private static void VerifyRejections(Action<bool, string> check)
    {
        foreach (var sample in new (string[] Args, string Key, string Name)[]
        {
            (new[] { "--speed", "2" }, "Cli.UnknownOption", "an unknown option"),
            (new[] { "launch" }, "Cli.UnknownOption", "a positional word"),
            (new[] { "--" + "" + "-launch" }, "Cli.UnknownOption", "a triple-dash option"),
            (new[] { "--fps", "60", "--fps", "90" }, "Cli.DuplicateOption", "a repeated option"),
            (new[] { "--fps" }, "Cli.MissingValue", "a missing value at the end"),
            (new[] { "--fps", "--", "x" }, "Cli.MissingValue", "a value that is really the -- separator"),
            (new[] { "--fps", "9" }, "Cli.InvalidFps", "an FPS below 10"),
            (new[] { "--fps", "241" }, "Cli.InvalidFps", "an FPS above 240"),
            (new[] { "--fps", "1.5" }, "Cli.InvalidFps", "a fractional FPS"),
            (new[] { "--fps", "abc" }, "Cli.InvalidFps", "a non-numeric FPS"),
            (new[] { "--fov", "61" }, "Cli.InvalidFov", "an FOV above 60"),
            (new[] { "--fov", "NaN" }, "Cli.InvalidFov", "a NaN FOV"),
            (new[] { "--fov", "1e5" }, "Cli.InvalidFov", "an exponent FOV out of range"),
            (new[] { "--fov", "1,5" }, "Cli.InvalidFov", "a culture-specific decimal comma"),
            (new[] { "--anti-fade", "maybe" }, "Cli.InvalidSwitch", "an unknown switch value"),
            (new[] { "--launch=yes" }, "Cli.UnexpectedValue", "a value on a flag"),
            (new[] { "--launch", "--attach" }, "Cli.ConflictingActions", "both actions"),
            (new[] { "--attach", "--", "-x" }, "Cli.GameArgumentsNeedLaunch", "game arguments with --attach"),
            (new[] { "--game", @"Games\NexusAnima.exe" }, "Cli.InvalidGamePath", "a relative game path"),
            (new[] { "--game", @"C:\Games\Other.exe" }, "Cli.InvalidGamePath", "a different executable name"),
            (new[] { "--game", "" }, "Cli.InvalidGamePath", "an empty game path"),
            (new[] { "--fps", "6\u00000" }, "Cli.InvalidCharacter", "an embedded NUL"),
            (Enumerable.Repeat("--minimized", 129).ToArray(), "Cli.TooLong", "too many arguments"),
            (new[] { "--launch", "--" }.Concat(Enumerable.Repeat("x", 65)).ToArray(), "Cli.GameArgumentsTooLong", "too many game arguments"),
            (new[] { "--launch", "--", new string('x', 4097) }, "Cli.GameArgumentsTooLong", "overlong game arguments"),
        })
            check(ErrorKey(sample.Args) == sample.Key, $"command line rejects {sample.Name} as a whole");
    }

    private static void VerifyRoundTrip(Action<bool, string> check)
    {
        foreach (var args in new[]
        {
            new[] { "--launch", "--fps", "144", "--fov", "5", "--anti-fade", "on" },
            new[] { "--attach", "--minimized", "--exit-with-game", "on" },
            new[] { "--game", Game, "--fov", "-0.25", "--launch", "--", "-popupwindow", "a b" },
            new[] { "--help" },
        })
        {
            var original = Parse(args);
            var again = Parse(original.ToArguments().ToArray());
            var split = Parse(CommandLineOptions.Split(CommandLineOptions.Join(original.ToArguments())).ToArray());
            check(original.IsEquivalentTo(again) && original.IsEquivalentTo(split)
                && again.ToArguments().SequenceEqual(original.ToArguments()),
                "canonical arguments parse back to the same options: " + string.Join(" ", args));
        }

        check(Parse("--fps", "60", "--launch").IsEquivalentTo(Parse("--launch", "--fps=60")),
            "equivalence ignores option order and spelling");
        check(Parse("--launch", "--game", Game).IsEquivalentTo(Parse("--launch", "--game", Game.ToUpperInvariant())),
            "equivalence compares game paths without case");
        check(!Parse("--launch", "--fps", "60").IsEquivalentTo(Parse("--launch", "--fps", "61"))
            && !Parse("--launch").IsEquivalentTo(Parse("--attach"))
            && !Parse("--launch").IsEquivalentTo(Parse("--launch", "--game", Game)),
            "different values, actions or game paths are not equivalent");

        var preset = CommandLineOptions.ForShortcut(999, -75.555, true);
        check(preset.Action == CommandLineAction.Launch && preset.Fps == 240 && preset.Fov == -60
            && preset.AntiFade == true && preset.GamePath == null && preset.ExitWithGame == null && !preset.Minimized,
            "shortcut presets clamp values and only describe launch, frame rate, FOV and anti-fade");
    }

    private static void VerifyMachineOptions(Action<bool, string> check)
    {
        // The exact command line Nanafey Assistant builds against 0.3.0 must keep parsing.
        var nanafey = Parse("--launch", "--game", Game, "--fps", "120", "--fov", "0", "--anti-fade", "on",
            "--exit-with-game", "on", "--minimized", "--", "-popupwindow");
        check(nanafey != null && nanafey.Action == CommandLineAction.Launch && nanafey.Fps == 120 && nanafey.Fov == 0
            && nanafey.AntiFade == true && nanafey.ExitWithGame == true && nanafey.Minimized && !nanafey.IsMachineMode
            && nanafey.GameArguments.SequenceEqual(new[] { "-popupwindow" }),
            "the 0.3.0 launcher command line still parses into window mode");
        check(Parse("--fov", "1e-05")?.Fov == 0 && Parse("--fov", "-2.5E1")?.Fov == -25,
            "FOV accepts exponent notation that launchers produce for small numbers");

        var headless = Parse("--headless", "--launch", "--game", Game, "--fps", "90", "--status-file", @"C:\Temp\hna status.json",
            "--timeout", "60", "--exit-with-game", "on", "--minimized");
        check(headless != null && headless.Headless && headless.IsMachineMode && headless.StatusFile == @"C:\Temp\hna status.json"
            && headless.TimeoutSeconds == 60 && headless.EffectiveTimeoutSeconds == 60,
            "headless options parse with a status file and timeout");
        check(Parse("--headless", "--attach")?.EffectiveTimeoutSeconds == CommandLineOptions.DefaultTimeoutSeconds,
            "headless uses the default timeout when none is given");
        check(Parse("--version")?.PrintVersion == true && Parse("--capabilities")?.PrintCapabilities == true
            && Parse("--stop")?.Stop == true && Parse("--stop").IsMachineMode,
            "--version, --capabilities and --stop parse on their own");
        var endGame = Parse("--END-GAME");
        check(endGame is { EndGame: true, Stop: false, IsMachineMode: true, IsValueChangeOnly: false }
            && endGame.ToArguments().SequenceEqual(new[] { "--end-game" }),
            "--end-game parses and round-trips as a standalone machine command");
        check(Parse("--fps", "90", "--anti-fade", "off").IsValueChangeOnly && !Parse("--launch", "--fps", "90").IsValueChangeOnly
            && !Parse("--stop").IsValueChangeOnly && !Parse("--fps", "90", "--minimized").IsValueChangeOnly,
            "value-only forwards are recognised");

        foreach (var sample in new (string[] Args, string Key, string Name)[]
        {
            (new[] { "--headless" }, "Cli.HeadlessNeedsAction", "headless without an action"),
            (new[] { "--status-file", @"C:\s.json", "--launch" }, "Cli.NeedsHeadless", "a status file without headless"),
            (new[] { "--timeout", "60", "--launch" }, "Cli.NeedsHeadless", "a timeout without headless"),
            (new[] { "--headless", "--launch", "--timeout", "9" }, "Cli.InvalidTimeout", "a timeout below 10 seconds"),
            (new[] { "--headless", "--launch", "--timeout", "3601" }, "Cli.InvalidTimeout", "a timeout above an hour"),
            (new[] { "--headless", "--launch", "--timeout", "1.5" }, "Cli.InvalidTimeout", "a fractional timeout"),
            (new[] { "--headless", "--launch", "--status-file", "status.json" }, "Cli.InvalidStatusFile", "a relative status file"),
            (new[] { "--headless", "--launch", "--status-file", @"C:\Temp\" }, "Cli.InvalidStatusFile", "a status folder"),
            (new[] { "--headless", "--launch", "--exit-with-game", "off" }, "Cli.HeadlessExitsWithGame", "headless staying after the game"),
            (new[] { "--headless", "--launch", "--help" }, "Cli.OptionMustBeAlone", "help in headless mode"),
            (new[] { "--version", "--fps", "60" }, "Cli.OptionMustBeAlone", "--version with other options"),
            (new[] { "--capabilities", "--", "x" }, "Cli.OptionMustBeAlone", "--capabilities with game arguments"),
            (new[] { "--stop", "--fps", "60" }, "Cli.OptionMustBeAlone", "--stop with values"),
            (new[] { "--end-game", "--stop" }, "Cli.OptionMustBeAlone", "--end-game with --stop"),
            (new[] { "--end-game", "--headless" }, "Cli.OptionMustBeAlone", "--end-game with --headless"),
            (new[] { "--end-game", "--", "x" }, "Cli.OptionMustBeAlone", "--end-game with game arguments"),
            (new[] { "--headless", "--launch", "--headless" }, "Cli.DuplicateOption", "a repeated --headless"),
            (new[] { "--headless", "--launch", "--verbose" }, "Cli.UnknownOption", "an unknown option in headless mode"),
        })
            check(ErrorKey(sample.Args) == sample.Key, $"command line rejects {sample.Name}");

        check(CommandLineOptions.LooksLikeMachineMode(new[] { "--bogus", "--headless" })
            && CommandLineOptions.LooksLikeMachineMode(new[] { "--status-file=x" })
            && CommandLineOptions.LooksLikeMachineMode(new[] { "--VERSION", "x" })
            && CommandLineOptions.LooksLikeMachineMode(new[] { "--END-GAME=on" })
            && !CommandLineOptions.LooksLikeMachineMode(new[] { "--bogus", "--launch" })
            && !CommandLineOptions.LooksLikeMachineMode(new[] { "--launch", "--", "--headless" }),
            "an invalid command line that asks for machine mode is recognised so it fails with exit code 2");

        var again = Parse(headless.ToArguments().ToArray());
        check(again != null && headless.IsEquivalentTo(again), "headless options round-trip through their canonical form");
    }

    private static void VerifyQuoting(Action<bool, string> check)
    {
        string[] samples =
        {
            "plain", "two words", "", "\"quoted\"", "x\\\"y", @"C:\path with space\", @"\\server\share\",
            "trailing\\\\", "tab\there", "a\\b", "ends with quote\"", "--fps", "日本語 パス"
        };
        string joined = CommandLineOptions.Join(samples);
        check(CommandLineOptions.Split(joined).SequenceEqual(samples),
            "quoting round-trips through the Windows command-line splitter");
        check(CommandLineOptions.Split("").Count == 0 && CommandLineOptions.Split("   ").Count == 0,
            "an empty argument string splits to nothing");
        check(CommandLineOptions.Join(new[] { "--fps", "144" }) == "--fps 144",
            "simple arguments are left unquoted");
    }

    private static void VerifyLocalization(Action<bool, string> check)
    {
        string original = L10n.Preference;
        try
        {
            string[] keys =
            {
                "Cli.TooLong", "Cli.InvalidCharacter", "Cli.GameArgumentsTooLong", "Cli.UnknownOption",
                "Cli.DuplicateOption", "Cli.UnexpectedValue", "Cli.MissingValue", "Cli.InvalidFps", "Cli.InvalidFov",
                "Cli.InvalidSwitch", "Cli.InvalidGamePath", "Cli.ConflictingActions", "Cli.GameArgumentsNeedLaunch",
                "Cli.GameNotFound", "Cli.HelpText", "Cli.HelpTitle", "Cli.ErrorTitle", "Cli.SeeHelp",
                "Cli.CreateShortcut", "Cli.CreateShortcutTip", "Cli.ShortcutCreated", "Cli.ShortcutExists",
                "Cli.ShortcutFailed", "Runtime.Session.GameArgumentsIgnoredRunning",
                "Cli.InvalidWindowMode", "Cli.InvalidResolution"
            };
            foreach (string language in new[] { "zh-CN", "en-US", "ja-JP", "ko-KR" })
            {
                L10n.SetLanguage(language);
                check(keys.All(key => L10n.T(key, "x", "y") is string text && text != key && text.Length > 0),
                    $"command-line messages resolve in {language}");
                check(L10n.T("Cli.InvalidFps", "999").Contains("999") && L10n.T("Cli.ShortcutName", 144).Contains("144")
                    && L10n.T("Cli.HelpText").Contains("--fps") && L10n.T("Cli.HelpText").Contains("--end-game")
                    && L10n.T("Cli.HelpText").Contains("--window-mode default|fullscreen|windowed")
                    && L10n.T("Cli.HelpText").Contains("--resolution default|screen|<width>x<height>"),
                    $"command-line messages keep their values and option names in {language}");
            }
        }
        finally { L10n.SetLanguage(original); }
    }
}
