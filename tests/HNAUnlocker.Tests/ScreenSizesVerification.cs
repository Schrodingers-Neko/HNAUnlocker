using HNAUnlocker.Core;

internal static class ScreenSizesVerification
{
    public static void Run(Action<bool, string> check)
    {
        var screen = new ScreenSizes(new(3840, 2160),
            [new(1920, 1080), new(2560, 1080), new(1280, 720), new(1600, 900), new(1920, 1080), new(1024, 768),
             new(3840, 2160), new(2560, 1440), new(1366, 768), new(1280, 719), new(4096, 2160), new(3840, 2400)]);
        check(screen.All.SequenceEqual(
            [new(4096, 2160), new(3840, 2400), new(3840, 2160), new(2560, 1440), new(2560, 1080),
             new(1920, 1080), new(1600, 900), new(1366, 768), new(1280, 720), new(1280, 719), new(1024, 768)])
            && screen.Smaller.SequenceEqual([new(2560, 1440), new(1920, 1080), new(1600, 900), new(1280, 720)]),
            "display modes are sorted, deduplicated and filtered to usable fixed sizes");

        var wide = new ScreenSizes(new(2560, 1600),
            [new(1920, 1200), new(1920, 1080), new(1366, 768), new(1600, 1000), new(1366, 854), new(1440, 1080)]);
        check(wide.Smaller.SequenceEqual([new(1920, 1200), new(1920, 1080), new(1600, 1000), new(1366, 854)]),
            "fixed sizes allow rounding only when matching the screen shape");

        var smaller = new ScreenSizes(new(2560, 1440), [new(2560, 1080), new(3840, 2160)]);
        var fixedSize = LaunchResolution.Fixed(1920, 1080);
        check(smaller.Resolve(LaunchResolution.Follow) == null
            && smaller.Resolve(LaunchResolution.MainScreen) == smaller.Current
            && smaller.Resolve(fixedSize) == smaller.Current
            && smaller.Resolve(LaunchResolution.Fixed(3840, 2160)) == smaller.Current
            && screen.Resolve(fixedSize) == new ScreenSize(1920, 1080),
            "an unavailable fixed size falls back for this screen only");
    }
}
