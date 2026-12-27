using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace HNAUnlocker.Core
{
    public enum CommandLineAction { None, Launch, Attach }

    /// <summary>A rejected command line: a localization key plus the offending text.</summary>
    public sealed class CommandLineError
    {
        public string Key { get; }
        public string Value { get; }
        internal CommandLineError(string key, string value = null) { Key = key; Value = value ?? string.Empty; }
        public string Message => L10n.T(Key, Value);
    }

    /// <summary>One documented option; the parser and <c>--capabilities</c> both read this table.</summary>
    public sealed class OptionInfo
    {
        public string Name { get; }
        /// <summary>null for a flag, otherwise the kind of value it takes.</summary>
        public string ValueKind { get; }
        public double? Min { get; }
        public double? Max { get; }
        /// <summary>The option must be the only one on the command line.</summary>
        public bool Alone { get; }
        public bool HeadlessOnly { get; }
        public string Since { get; }

        internal OptionInfo(string name, string valueKind = null, double? min = null, double? max = null,
            bool alone = false, bool headlessOnly = false, string since = "0.3.0")
        {
            Name = name; ValueKind = valueKind; Min = min; Max = max; Alone = alone; HeadlessOnly = headlessOnly; Since = since;
        }

        public bool TakesValue => ValueKind != null;
    }

    /// <summary>
    /// Options accepted on the HNAUnlocker command line.  Parsing is all-or-nothing: any invalid
    /// option rejects the whole command line so a typo never applies half of a shortcut.
    /// Values only describe one run; the caller decides how they interact with saved settings.
    /// </summary>
    public sealed class CommandLineOptions
    {
        public const int FpsMin = UnlockConfig.FpsMin, FpsMax = UnlockConfig.FpsMax;
        public const double FovMin = -60, FovMax = 60;
        public const int TimeoutMin = 10, TimeoutMax = 3600, DefaultTimeoutSeconds = 180;
        internal const int MaxArguments = 128;
        internal const int MaxGameArguments = 64;
        internal const int MaxGameArgumentCharacters = 4096;
        internal const int MaxCommandLineCharacters = 16384;
        internal const int MaxStatusPathCharacters = 1024;

        /// <summary>Every public option, in documentation order.  New options are only ever appended.</summary>
        public static readonly IReadOnlyList<OptionInfo> Options = new[]
        {
            new OptionInfo("--launch"),
            new OptionInfo("--attach"),
            new OptionInfo("--fps", "integer", FpsMin, FpsMax),
            new OptionInfo("--fov", "number", FovMin, FovMax),
            new OptionInfo("--anti-fade", "switch"),
            new OptionInfo("--exit-with-game", "switch"),
            new OptionInfo("--game", "path"),
            new OptionInfo("--minimized"),
            new OptionInfo("--help"),
            new OptionInfo("--version", alone: true, since: "0.4.0"),
            new OptionInfo("--capabilities", alone: true, since: "0.4.0"),
            new OptionInfo("--headless", since: "0.4.0"),
            new OptionInfo("--status-file", "path", headlessOnly: true, since: "0.4.0"),
            new OptionInfo("--timeout", "integer", TimeoutMin, TimeoutMax, headlessOnly: true, since: "0.4.0"),
            new OptionInfo("--stop", alone: true, since: "0.4.0"),
            new OptionInfo("--window-mode", "default|fullscreen|windowed", since: "0.6.0"),
            new OptionInfo("--resolution", "default|screen|<width>x<height>", since: "0.6.0"),
            new OptionInfo("--end-game", alone: true, since: "0.6.0"),
        };

        private static readonly Dictionary<string, OptionInfo> ByName =
            Options.ToDictionary(option => option.Name, StringComparer.Ordinal);

        public CommandLineAction Action { get; private set; }
        public int? Fps { get; private set; }
        public double? Fov { get; private set; }
        public bool? AntiFade { get; private set; }
        public bool? ExitWithGame { get; private set; }
        public LaunchWindowMode? WindowMode { get; private set; }
        public LaunchResolution? Resolution { get; private set; }
        public string GamePath { get; private set; }
        public bool Minimized { get; private set; }
        public bool ShowHelp { get; private set; }
        public bool PrintVersion { get; private set; }
        public bool PrintCapabilities { get; private set; }
        public bool Headless { get; private set; }
        public string StatusFile { get; private set; }
        public int? TimeoutSeconds { get; private set; }
        public bool Stop { get; private set; }
        public bool EndGame { get; private set; }
        internal bool StopsSession => Stop || EndGame;
        public IReadOnlyList<string> GameArguments { get; private set; } = Array.Empty<string>();

        public bool IsEmpty => Action == CommandLineAction.None && Fps == null && Fov == null && AntiFade == null
            && ExitWithGame == null && GamePath == null && !Minimized && !ShowHelp && GameArguments.Count == 0
            && !PrintVersion && !PrintCapabilities && !Headless && StatusFile == null && TimeoutSeconds == null && !StopsSession
            && WindowMode == null && Resolution == null;

        /// <summary>Run without a window: answers on stdout/exit code and never shows UI.</summary>
        public bool IsMachineMode => Headless || StopsSession || PrintVersion || PrintCapabilities;

        /// <summary>Only --fps, --fov and --anti-fade: what a running headless session accepts.</summary>
        public bool IsValueChangeOnly => !IsEmpty && Action == CommandLineAction.None && GamePath == null && !Minimized
            && !ShowHelp && GameArguments.Count == 0 && ExitWithGame == null && !IsMachineMode
            && StatusFile == null && TimeoutSeconds == null && WindowMode == null && Resolution == null;

        public int EffectiveTimeoutSeconds => TimeoutSeconds ?? DefaultTimeoutSeconds;

        public CommandLineOptions() { }

        /// <summary>Options for a preset shortcut built from the current window values.</summary>
        public static CommandLineOptions ForShortcut(int fps, double fov, bool antiFade, string gamePath = null,
            LaunchWindowMode? windowMode = null, LaunchResolution? resolution = null) =>
            new CommandLineOptions
            {
                Action = CommandLineAction.Launch,
                Fps = Math.Clamp(fps, FpsMin, FpsMax),
                Fov = Math.Round(Math.Clamp(fov, FovMin, FovMax), 2),
                AntiFade = antiFade,
                WindowMode = windowMode,
                Resolution = resolution,
                GamePath = string.IsNullOrWhiteSpace(gamePath) ? null : gamePath
            };

        /// <summary>
        /// For a command line that failed to parse: does it ask for machine mode?  Then the error
        /// is reported on stderr with exit code 2 instead of in a window.
        /// </summary>
        public static bool LooksLikeMachineMode(IReadOnlyList<string> args)
        {
            if (args == null) return false;
            foreach (string raw in args)
            {
                if (raw == "--") break;
                string arg = (raw ?? string.Empty).ToLowerInvariant();
                int equals = arg.IndexOf('=');
                if (equals > 2) arg = arg.Substring(0, equals);
                if (arg is "--headless" or "--stop" or "--end-game" or "--version" or "--capabilities" or "--status-file" or "--timeout")
                    return true;
            }
            return false;
        }

        public static bool TryParse(IReadOnlyList<string> args, out CommandLineOptions options, out CommandLineError error)
        {
            options = null;
            error = null;
            args ??= Array.Empty<string>();
            if (args.Count > MaxArguments || args.Sum(arg => (arg?.Length ?? 0) + 1) > MaxCommandLineCharacters)
            {
                error = new CommandLineError("Cli.TooLong");
                return false;
            }

            var result = new CommandLineOptions();
            var seen = new List<string>();
            for (int i = 0; i < args.Count; i++)
            {
                string arg = args[i] ?? string.Empty;
                if (arg.IndexOf('\0') >= 0) { error = new CommandLineError("Cli.InvalidCharacter"); return false; }
                if (arg == "--")
                {
                    var rest = args.Skip(i + 1).ToArray();
                    if (rest.Length > MaxGameArguments || rest.Sum(a => a.Length) > MaxGameArgumentCharacters)
                    { error = new CommandLineError("Cli.GameArgumentsTooLong"); return false; }
                    result.GameArguments = rest;
                    break;
                }
                if (arg is "-h" or "/?") arg = "--help";
                if (!arg.StartsWith("--", StringComparison.Ordinal) || arg.Length == 2)
                { error = new CommandLineError("Cli.UnknownOption", arg); return false; }

                string name = arg, inline = null;
                int equals = arg.IndexOf('=');
                if (equals > 2) { name = arg.Substring(0, equals); inline = arg.Substring(equals + 1); }
                name = name.ToLowerInvariant();
                if (!ByName.TryGetValue(name, out OptionInfo info))
                { error = new CommandLineError("Cli.UnknownOption", name); return false; }
                if (seen.Contains(name)) { error = new CommandLineError("Cli.DuplicateOption", name); return false; }
                seen.Add(name);
                if (!info.TakesValue && inline != null) { error = new CommandLineError("Cli.UnexpectedValue", name); return false; }

                string value = inline;
                if (info.TakesValue && value == null)
                {
                    if (i + 1 >= args.Count || args[i + 1] == "--")
                    { error = new CommandLineError("Cli.MissingValue", name); return false; }
                    value = args[++i] ?? string.Empty;
                    if (value.IndexOf('\0') >= 0) { error = new CommandLineError("Cli.InvalidCharacter"); return false; }
                }

                switch (name)
                {
                    case "--launch": result.Action = CommandLineAction.Launch; break;
                    case "--attach": result.Action = CommandLineAction.Attach; break;
                    case "--minimized": result.Minimized = true; break;
                    case "--help": result.ShowHelp = true; break;
                    case "--version": result.PrintVersion = true; break;
                    case "--capabilities": result.PrintCapabilities = true; break;
                    case "--headless": result.Headless = true; break;
                    case "--stop": result.Stop = true; break;
                    case "--end-game": result.EndGame = true; break;
                    case "--fps":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fps)
                            || fps < FpsMin || fps > FpsMax)
                        { error = new CommandLineError("Cli.InvalidFps", value); return false; }
                        result.Fps = fps;
                        break;
                    case "--fov":
                        // Exponents are accepted because launchers often format small numbers that way (1e-05).
                        if (!double.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint
                                    | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out double fov)
                            || !double.IsFinite(fov) || fov < FovMin || fov > FovMax)
                        { error = new CommandLineError("Cli.InvalidFov", value); return false; }
                        result.Fov = Math.Round(fov, 2) + 0.0;
                        break;
                    case "--anti-fade":
                        if (!TryParseSwitch(value, out bool antiFade))
                        { error = new CommandLineError("Cli.InvalidSwitch", name); return false; }
                        result.AntiFade = antiFade;
                        break;
                    case "--exit-with-game":
                        if (!TryParseSwitch(value, out bool exitWithGame))
                        { error = new CommandLineError("Cli.InvalidSwitch", name); return false; }
                        result.ExitWithGame = exitWithGame;
                        break;
                    case "--window-mode":
                        result.WindowMode = value.ToLowerInvariant() switch
                        {
                            "default" => LaunchWindowMode.Default,
                            "fullscreen" => LaunchWindowMode.Fullscreen,
                            "windowed" => LaunchWindowMode.Windowed,
                            _ => null,
                        };
                        if (result.WindowMode == null)
                        { error = new CommandLineError("Cli.InvalidWindowMode", value); return false; }
                        break;
                    case "--resolution":
                        if (value.Equals("default", StringComparison.OrdinalIgnoreCase)) result.Resolution = LaunchResolution.Follow;
                        else if (value.Equals("screen", StringComparison.OrdinalIgnoreCase)) result.Resolution = LaunchResolution.MainScreen;
                        else if (LaunchResolution.TryParseSize(value.ToLowerInvariant(), out var resolution)) result.Resolution = resolution;
                        else { error = new CommandLineError("Cli.InvalidResolution", value); return false; }
                        break;
                    case "--game":
                        if (!IsGamePathShape(value)) { error = new CommandLineError("Cli.InvalidGamePath", value); return false; }
                        result.GamePath = Path.GetFullPath(value);
                        break;
                    case "--status-file":
                        if (!IsStatusPathShape(value)) { error = new CommandLineError("Cli.InvalidStatusFile", value); return false; }
                        result.StatusFile = Path.GetFullPath(value);
                        break;
                    case "--timeout":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int timeout)
                            || timeout < TimeoutMin || timeout > TimeoutMax)
                        { error = new CommandLineError("Cli.InvalidTimeout", value); return false; }
                        result.TimeoutSeconds = timeout;
                        break;
                }
            }

            foreach (string name in seen)
            {
                OptionInfo info = ByName[name];
                if (info.Alone && (seen.Count > 1 || result.GameArguments.Count > 0))
                { error = new CommandLineError("Cli.OptionMustBeAlone", name); return false; }
                if (info.HeadlessOnly && !result.Headless)
                { error = new CommandLineError("Cli.NeedsHeadless", name); return false; }
            }
            if (seen.Contains("--launch") && seen.Contains("--attach"))
            { error = new CommandLineError("Cli.ConflictingActions"); return false; }
            if (result.Action == CommandLineAction.Attach && result.GameArguments.Count > 0)
            { error = new CommandLineError("Cli.GameArgumentsNeedLaunch"); return false; }
            if (result.Headless && result.Action == CommandLineAction.None)
            { error = new CommandLineError("Cli.HeadlessNeedsAction"); return false; }
            if (result.Headless && result.ExitWithGame == false)
            { error = new CommandLineError("Cli.HeadlessExitsWithGame"); return false; }
            if (result.Headless && result.ShowHelp)
            { error = new CommandLineError("Cli.OptionMustBeAlone", "--help"); return false; }
            options = result;
            return true;
        }

        private static bool TryParseSwitch(string value, out bool result)
        {
            switch ((value ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "on": case "true": case "1": result = true; return true;
                case "off": case "false": case "0": result = false; return true;
                default: result = false; return false;
            }
        }

        /// <summary>Shape only; whether the file exists is checked when the options are applied.</summary>
        internal static bool IsGamePathShape(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
            try
            {
                return Path.IsPathFullyQualified(path)
                    && string.Equals(Path.GetFileName(Path.GetFullPath(path)), "NexusAnima.exe", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        }

        internal static bool IsStatusPathShape(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length > MaxStatusPathCharacters
                || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0
                || path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar))
                return false;
            try
            {
                if (!Path.IsPathFullyQualified(path)) return false;
                string name = Path.GetFileName(Path.GetFullPath(path));
                return name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        }

        /// <summary>Canonical argument list; parsing it yields equal options.</summary>
        public IReadOnlyList<string> ToArguments()
        {
            var args = new List<string>();
            if (PrintVersion) args.Add("--version");
            if (PrintCapabilities) args.Add("--capabilities");
            if (Stop) args.Add("--stop");
            if (EndGame) args.Add("--end-game");
            if (ShowHelp) args.Add("--help");
            if (Headless) args.Add("--headless");
            if (Action == CommandLineAction.Launch) args.Add("--launch");
            if (Action == CommandLineAction.Attach) args.Add("--attach");
            if (GamePath != null) { args.Add("--game"); args.Add(GamePath); }
            if (Fps != null) { args.Add("--fps"); args.Add(Fps.Value.ToString(CultureInfo.InvariantCulture)); }
            if (Fov != null) { args.Add("--fov"); args.Add(Fov.Value.ToString("0.##", CultureInfo.InvariantCulture)); }
            if (AntiFade != null) { args.Add("--anti-fade"); args.Add(AntiFade.Value ? "on" : "off"); }
            if (ExitWithGame != null) { args.Add("--exit-with-game"); args.Add(ExitWithGame.Value ? "on" : "off"); }
            if (Minimized) args.Add("--minimized");
            if (StatusFile != null) { args.Add("--status-file"); args.Add(StatusFile); }
            if (TimeoutSeconds != null) { args.Add("--timeout"); args.Add(TimeoutSeconds.Value.ToString(CultureInfo.InvariantCulture)); }
            if (WindowMode is { } mode) { args.Add("--window-mode"); args.Add(mode.ToString().ToLowerInvariant()); }
            if (Resolution is { } resolution)
            {
                args.Add("--resolution");
                args.Add(resolution == LaunchResolution.Follow ? "default" : resolution.ToString());
            }
            if (GameArguments.Count > 0) { args.Add("--"); args.AddRange(GameArguments); }
            return args;
        }

        /// <summary>True when both describe the same run, ignoring argument order and spelling.</summary>
        public bool IsEquivalentTo(CommandLineOptions other) =>
            other != null
            && string.Equals(GamePath, other.GamePath, StringComparison.OrdinalIgnoreCase)
            && WithoutGame().ToArguments().SequenceEqual(other.WithoutGame().ToArguments(), StringComparer.Ordinal);

        private CommandLineOptions WithoutGame()
        {
            var copy = (CommandLineOptions)MemberwiseClone();
            copy.GamePath = null;
            return copy;
        }

        // ------------------------------------------------------------------ quoting
        /// <summary>Joins arguments so that CommandLineToArgvW returns them unchanged.</summary>
        public static string Join(IEnumerable<string> args) => string.Join(" ", args.Select(Quote));

        internal static string Quote(string arg)
        {
            arg ??= string.Empty;
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return arg;
            var sb = new StringBuilder(arg.Length + 2).Append('"');
            for (int i = 0; i < arg.Length; i++)
            {
                int backslashes = 0;
                while (i < arg.Length && arg[i] == '\\') { backslashes++; i++; }
                if (i == arg.Length) { sb.Append('\\', backslashes * 2); break; }
                if (arg[i] == '"') sb.Append('\\', backslashes * 2 + 1).Append('"');
                else sb.Append('\\', backslashes).Append(arg[i]);
            }
            return sb.Append('"').ToString();
        }

        /// <summary>Splits an argument string (no program name) exactly as Windows does.</summary>
        public static IReadOnlyList<string> Split(string arguments)
        {
            if (string.IsNullOrWhiteSpace(arguments)) return Array.Empty<string>();
            // CommandLineToArgvW applies program-name rules to the first token; give it a dummy one.
            IntPtr argv = CommandLineToArgvW("x " + arguments, out int count);
            if (argv == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var result = new string[Math.Max(0, count - 1)];
                for (int i = 1; i < count; i++)
                    result[i - 1] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                return result;
            }
            finally { LocalFree(argv); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
    }
}
