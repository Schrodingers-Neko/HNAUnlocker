using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace HNAUnlocker.Core;

/// <summary>A snapshot of the main display's current and supported sizes, in physical pixels.</summary>
internal sealed class ScreenSizes(ScreenSize current, IEnumerable<ScreenSize> sizes)
{
    public ScreenSize Current { get; } = current;
    public IReadOnlyList<ScreenSize> All { get; } =
        [.. sizes.Distinct().OrderByDescending(size => size.Width).ThenByDescending(size => size.Height)];

    public IEnumerable<ScreenSize> Smaller => All.Where(size =>
        size.Width >= 1280 && size.Width <= Current.Width && size.Height >= 720 && size.Height <= Current.Height
        && size != Current && (Is16By9(size) || (!Is16By9(Current) && SameShape(size, Current))));

    public ScreenSize? Resolve(LaunchResolution resolution)
    {
        if (resolution == LaunchResolution.Follow) return null;
        return resolution.FixedSize is { } size && Smaller.Contains(size) ? size : Current;
    }

    private static bool Is16By9(ScreenSize size) => (long)size.Width * 9 == (long)size.Height * 16;

    private static bool SameShape(ScreenSize size, ScreenSize aspect) =>
        Math.Abs((long)size.Width * aspect.Height - (long)size.Height * aspect.Width)
        <= Math.Max(aspect.Width, aspect.Height);

    public static ScreenSizes ReadMain()
    {
        const uint primaryDevice = 4;
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (var index = 0; EnumDisplayDevices(null, index, ref device, 0); index++)
        {
            if ((device.StateFlags & primaryDevice) == 0) continue;
            var mode = new DisplayMode { Size = (short)Marshal.SizeOf<DisplayMode>() };
            if (!EnumDisplaySettings(device.Name, -1, ref mode)) return null; // ENUM_CURRENT_SETTINGS
            var current = new ScreenSize(mode.Width, mode.Height);
            var supported = new List<ScreenSize>();
            for (var number = 0; EnumDisplaySettings(device.Name, number, ref mode); number++)
            {
                supported.Add(new ScreenSize(mode.Width, mode.Height));
            }
            return new ScreenSizes(current, supported);
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    // DEVMODEW, with only the fields this query uses.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DisplayMode
    {
        [FieldOffset(68)] public short Size;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string device, int index, ref DisplayDevice info, uint flags);

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string device, int index, ref DisplayMode mode);
}
