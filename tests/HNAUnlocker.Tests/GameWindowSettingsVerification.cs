using System.Text;
using HNAUnlocker.Core;

internal static class GameWindowSettingsVerification
{
    private const string Client = @"C:\Example\NexusAnima.exe";
    private const string InfoPath = @"C:\Example\NexusAnima_Data\app.info";
    private const string LocalLow = @"C:\TestProfile\AppData\LocalLow";
    private const string Preferences = LocalLow + @"\Example Company\例子\ABCRuntimePref.bin";
    private const string OtherEntry = """{"entryType":2, "typed":[1, null, "中文", "\u0078"]}""";
    private static readonly ScreenSize Main = new(3840, 2160);
    private static readonly ScreenSize Small = new(1920, 1080);

    public static void Run(Action<bool, string> check)
    {
        var defaults = new Storage();
        defaults.Apply(LaunchWindowMode.Default, null);
        check(defaults.Reads.Count == 0 && defaults.Writes.Count == 0 && defaults.Warnings.Count == 0,
            "following the game for both settings never reads or writes preferences");

        (LaunchWindowMode Mode, ScreenSize? Size, bool? OldFullscreen, ScreenSize? Expected, bool? Fullscreen, bool Writes)[] cases =
        [
            (LaunchWindowMode.Windowed, null, null, null, null, false),
            (LaunchWindowMode.Fullscreen, Main, null, null, null, false),
            (LaunchWindowMode.Default, Main, null, null, null, false),
            (LaunchWindowMode.Windowed, Main, null, Main, false, true),
            (LaunchWindowMode.Default, Small, null, Small, true, true),
            (LaunchWindowMode.Fullscreen, Small, null, Small, true, true),
            (LaunchWindowMode.Windowed, Small, null, Small, false, true),
            (LaunchWindowMode.Windowed, null, true, Main, false, true),
            (LaunchWindowMode.Fullscreen, null, false, Main, true, true),
            (LaunchWindowMode.Fullscreen, null, true, Main, true, false),
            (LaunchWindowMode.Fullscreen, Main, false, null, null, true),
            (LaunchWindowMode.Default, Main, true, null, null, true),
            (LaunchWindowMode.Default, Main, false, Main, false, false),
            (LaunchWindowMode.Windowed, Main, true, Main, false, true),
            (LaunchWindowMode.Default, Small, false, Small, false, true),
            (LaunchWindowMode.Default, Small, true, Small, true, true),
        ];
        foreach (var sample in cases)
        {
            var storage = new Storage
            {
                Input = Hna(sample.OldFullscreen is { } old ? Resolution(Main, old, existing: true) : null),
            };
            storage.Apply(sample.Mode, sample.Size);
            var expected = Hna(sample.Expected is { } size
                ? Resolution(size, sample.Fullscreen.Value, existing: sample.OldFullscreen.HasValue) : null,
                added: sample.OldFullscreen is null);
            check(storage.Reads.SequenceEqual([InfoPath, Preferences]) && storage.Warnings.Count == 0
                && (sample.Writes ? storage.Writes.Count == 1 && storage.Writes[0].Path == Preferences
                    && storage.Writes[0].Bytes.SequenceEqual(expected) : storage.Writes.Count == 0),
                $"HNA edits only Resolution ({sample.Mode}, {sample.Size}, existing fullscreen: {sample.OldFullscreen})");
        }

        foreach (var sample in new (string Field, byte[] Bytes)[]
        {
            ("ABCRuntimePref.bin", null),
            ("ABCRuntimePref.bin", [.. Hna(null), 0]),
            ("ABCRuntimePref.bin", Hna(null)[..^1]),
            ("header", Hna(null, version: 2)),
            ("entry count", Hna(null, count: -1)),
            ("ABCRuntimePref.bin", Hna(null, invalidUtf8: true)),
            ("Resolution", Hna("private value")),
            ("Resolution.entryType", Hna("""{"entryType":2,"resolution":{"width":1,"height":2,"isFullScreen":true}}""")),
            ("Resolution", Hna("""{"entryType":1,"entryType":1,"resolution":{"width":1,"height":2,"isFullScreen":true}}""")),
            ("duplicate Resolution", Hna(Resolution(Main, true, existing: true), duplicate: true)),
        })
        {
            var storage = new Storage { Input = sample.Bytes };
            storage.Apply(LaunchWindowMode.Windowed, Small);
            check(storage.Reads.SequenceEqual([InfoPath, Preferences]) && storage.Writes.Count == 0
                && storage.Warned(sample.Field), $"HNA skips unfamiliar preferences and reports only the field ({sample.Field})");
        }

        foreach (string identity in new[] { "private value", "company\nproduct\nprivate value", "company\n ", "\nproduct", "..\nproduct" })
        {
            var storage = new Storage { Identity = Encoding.UTF8.GetBytes(identity) };
            storage.Apply(LaunchWindowMode.Fullscreen, null);
            check(storage.Reads.SequenceEqual([InfoPath]) && storage.Writes.Count == 0 && storage.Warned("app.info"),
                "HNA skips unfamiliar app.info before reading preferences and does not log its contents");
        }

        var denied = new Storage { Input = Hna(null), WriteError = new UnauthorizedAccessException("private value") };
        denied.Apply(LaunchWindowMode.Windowed, Small);
        check(denied.Reads.SequenceEqual([InfoPath, Preferences]) && denied.Writes.Count == 1
            && denied.Warned("ABCRuntimePref.bin"), "HNA reports a failed write once without retrying or logging its contents");
    }

    private static string Resolution(ScreenSize size, bool fullScreen, bool existing)
    {
        var flag = fullScreen ? "true" : "false";
        return existing
            ? $$$"""{"entryType":1, "resolution":{"width":{{{size.Width}}},"height":{{{size.Height}}},"isFullScreen":{{{flag}}}}, "other": "\u0078"}"""
            : $$$"""{"entryType":1,"resolution":{"width":{{{size.Width}}},"height":{{{size.Height}}},"isFullScreen":{{{flag}}}}}""";
    }

    private static byte[] Hna(string resolution, bool added = false, int version = 1, int? count = null,
        bool invalidUtf8 = false, bool duplicate = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write("PCBA"u8);
        writer.Write(version);
        writer.Write(count ?? (resolution == null ? 2 : duplicate ? 4 : 3));
        writer.Write("Graphics");
        writer.Write(OtherEntry);
        if (resolution != null && !added) WriteResolution();
        writer.Write("Seen");
        if (invalidUtf8) writer.Write(new byte[] { 1, 0xE4 });
        else writer.Write(new string('字', 64));
        if (resolution != null && (added || duplicate)) WriteResolution();
        return stream.ToArray();

        void WriteResolution()
        {
            writer.Write("Resolution");
            writer.Write(resolution);
        }
    }

    private sealed class Storage
    {
        public byte[] Identity { get; init; } = Encoding.UTF8.GetBytes("Example Company\r\n例子");
        public byte[] Input { get; init; }
        public Exception WriteError { get; init; }
        public List<string> Reads { get; } = [];
        public List<(string Path, byte[] Bytes)> Writes { get; } = [];
        public List<string> Warnings { get; } = [];

        public void Apply(LaunchWindowMode mode, ScreenSize? size) =>
            new GameWindowSettings(Read, Write, LocalLow).Apply(Client, mode, size, Main, Warnings.Add);

        public bool Warned(string field) => Warnings.Count == 1 && Warnings[0].Contains(field)
            && !Warnings[0].Contains("private value");

        private byte[] Read(string path)
        {
            Reads.Add(path);
            return path == InfoPath ? Identity : Input ?? throw new FileNotFoundException("private value");
        }

        private void Write(string path, byte[] bytes)
        {
            Writes.Add((path, bytes));
            if (WriteError != null) throw WriteError;
        }
    }
}
