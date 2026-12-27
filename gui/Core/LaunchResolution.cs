using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HNAUnlocker.Core;

public enum LaunchWindowMode { Default, Fullscreen, Windowed }

public readonly record struct ScreenSize(int Width, int Height);

/// <summary>The default follows the game. A fixed size is resolved against the screen at launch.</summary>
[JsonConverter(typeof(LaunchResolutionConverter))]
public readonly record struct LaunchResolution
{
    private LaunchResolution(bool useMainScreen, ScreenSize? fixedSize) =>
        (UseMainScreen, FixedSize) = (useMainScreen, fixedSize);

    public static LaunchResolution Follow => default;
    public static LaunchResolution MainScreen => new(true, null);

    public bool UseMainScreen { get; }
    public ScreenSize? FixedSize { get; }

    public static LaunchResolution Fixed(int width, int height) =>
        width > 0 && height > 0 ? new(false, new ScreenSize(width, height)) : Follow;

    internal static bool TryParseSize(string text, out LaunchResolution resolution)
    {
        resolution = Follow;
        int separator = text.IndexOf('x');
        if (separator <= 0
            || !int.TryParse(text.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out int width)
            || !int.TryParse(text.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int height))
            return false;
        resolution = Fixed(width, height);
        return resolution != Follow;
    }

    public override string ToString() => FixedSize is { } size
        ? FormattableString.Invariant($"{size.Width}x{size.Height}")
        : UseMainScreen ? "screen" : "follow";
}

internal sealed class LaunchResolutionConverter : JsonConverter<LaunchResolution>
{
    public override LaunchResolution Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return LaunchResolution.Follow;
        }

        string text = reader.GetString();
        if (text == "screen") return LaunchResolution.MainScreen;
        return LaunchResolution.TryParseSize(text, out var resolution) ? resolution : LaunchResolution.Follow;
    }

    public override void Write(Utf8JsonWriter writer, LaunchResolution value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
