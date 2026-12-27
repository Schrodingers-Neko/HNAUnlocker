using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;

namespace HNAUnlocker.Core;

/// <summary>Updates only the requested fields in the closed game's preferences.</summary>
internal sealed class GameWindowSettings(Func<string, byte[]> readFile, Action<string, byte[]> replaceFile, string localLow)
{
    private const string ResolutionEntry = "Resolution";
    private const string PreferencesFile = "ABCRuntimePref.bin";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static void ApplyToGame(string clientPath, LaunchWindowMode mode, ScreenSize? size, ScreenSize? current,
        Action<string> log)
    {
        var localLow = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
        new GameWindowSettings(File.ReadAllBytes, ReplaceFile, localLow).Apply(clientPath, mode, size, current, log);
    }

    internal void Apply(string clientPath, LaunchWindowMode mode, ScreenSize? size, ScreenSize? current, Action<string> log)
    {
        bool? fullScreen = mode switch
        {
            LaunchWindowMode.Fullscreen => true,
            LaunchWindowMode.Windowed => false,
            _ => null,
        };
        if (size is null && fullScreen is null) return;

        string field = "app.info";
        try
        {
            var (company, product) = ReadIdentity(clientPath);
            field = PreferencesFile;
            var path = Path.Combine(localLow, company, product, PreferencesFile);
            var changed = EditNexusAnima(readFile(path), size, fullScreen, current);
            if (changed is not null) replaceFile(path, changed);
        }
        catch (InvalidDataException error)
        {
            // These messages contain only field names and format details.
            log?.Invoke(L10n.T("Runtime.Launcher.WindowSettingsSkipped", error.Message));
        }
        catch (JsonException)
        {
            log?.Invoke(L10n.T("Runtime.Launcher.WindowSettingsSkipped", ResolutionEntry));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException
            or ArgumentException or FormatException)
        {
            log?.Invoke(L10n.T("Runtime.Launcher.WindowSettingsSkipped", field));
        }
    }

    private (string Company, string Product) ReadIdentity(string clientPath)
    {
        var path = Path.Combine(Path.GetDirectoryName(clientPath), Path.GetFileNameWithoutExtension(clientPath) + "_Data", "app.info");
        using var lines = new StringReader(Utf8.GetString(readFile(path)).TrimStart('\uFEFF'));
        var company = ReadName("company");
        var product = ReadName("product");
        if (lines.ReadLine() is not null) throw new InvalidDataException("app.info");
        return (company, product);

        string ReadName(string name)
        {
            string line = lines.ReadLine();
            if (string.IsNullOrWhiteSpace(line) || line.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || line.EndsWith('.') || line.EndsWith(' '))
                throw new InvalidDataException($"app.info {name}");
            return line;
        }
    }

    private static byte[] EditNexusAnima(byte[] bytes, ScreenSize? size, bool? fullScreen, ScreenSize? current)
    {
        using var input = new MemoryStream(bytes);
        using var reader = new BinaryReader(input, Utf8);
        if (!reader.ReadBytes(4).AsSpan().SequenceEqual("PCBA"u8) || reader.ReadInt32() != 1)
            throw new InvalidDataException("ABCRuntimePref.bin header");

        var count = reader.ReadInt32();
        if (count < 0 || count > (input.Length - input.Position) / 2)
            throw new InvalidDataException("ABCRuntimePref.bin entry count");
        string resolution = null;
        var start = bytes.Length;
        var end = bytes.Length;
        for (var index = 0; index < count; index++)
        {
            var position = (int)input.Position;
            var name = Utf8.GetString(ReadStringBytes());
            var value = ReadStringBytes();
            Utf8.GetCharCount(value);
            if (name != ResolutionEntry) continue;
            if (resolution is not null) throw new InvalidDataException("duplicate Resolution entry");
            resolution = Utf8.GetString(value);
            start = position;
            end = (int)input.Position;
        }
        if (input.Position != input.Length) throw new InvalidDataException("ABCRuntimePref.bin trailing bytes");

        string updated = null;
        var effectiveFullScreen = fullScreen ?? true;
        if (resolution is not null)
        {
            var jsonBytes = Utf8.GetBytes(resolution);
            using var json = JsonDocument.Parse(jsonBytes, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (Integer(json.RootElement, "entryType") != 1) throw new InvalidDataException("Resolution.entryType");
            var edits = new List<JsonEdit>();
            effectiveFullScreen = UpdateResolution(jsonBytes, Property(json.RootElement, "resolution", JsonValueKind.Object),
                size, fullScreen, edits);
            if (ApplyEdits(jsonBytes, edits) is { } changed) updated = Utf8.GetString(changed);
        }

        var remove = size is not null && size == current && effectiveFullScreen;
        if (resolution is null)
        {
            if (size is not { } chosen || remove) return null;
            var flag = effectiveFullScreen ? "true" : "false";
            updated = FormattableString.Invariant(
                $"{{\"entryType\":1,\"resolution\":{{\"width\":{chosen.Width},\"height\":{chosen.Height},\"isFullScreen\":{flag}}}}}");
        }
        else if (!remove && updated is null)
        {
            return null;
        }

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Utf8);
        writer.Write(bytes.AsSpan(0, start));
        if (!remove)
        {
            writer.Write(ResolutionEntry);
            writer.Write(updated);
        }
        writer.Write(bytes.AsSpan(end));
        var result = output.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8), count + (remove ? -1 : resolution is null ? 1 : 0));
        return result;

        ReadOnlySpan<byte> ReadStringBytes()
        {
            var length = reader.Read7BitEncodedInt();
            var position = (int)input.Position;
            if (length < 0 || length > bytes.Length - position)
                throw new InvalidDataException("ABCRuntimePref.bin string length");
            input.Position += length;
            return bytes.AsSpan(position, length);
        }
    }

    private static bool UpdateResolution(byte[] bytes, JsonElement resolution, ScreenSize? size, bool? fullScreen, List<JsonEdit> edits)
    {
        var width = Property(resolution, "width", JsonValueKind.Number);
        var height = Property(resolution, "height", JsonValueKind.Number);
        if (Number(width) <= 0 || Number(height) <= 0) throw new InvalidDataException("Resolution dimensions");
        if (!resolution.TryGetProperty("isFullScreen", out var flag) || flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("Resolution.isFullScreen");
        if (size is { } chosen)
        {
            UpdateNumber(bytes, width, chosen.Width, edits);
            UpdateNumber(bytes, height, chosen.Height, edits);
        }
        var wasFullScreen = flag.GetBoolean();
        if (fullScreen is { } requested && wasFullScreen != requested)
            edits.Add(new JsonEdit(Offset(bytes, flag), JsonMarshal.GetRawUtf8Value(flag).Length, requested ? "true" : "false"));
        return fullScreen ?? wasFullScreen;
    }

    private static JsonElement Property(JsonElement parent, string name, JsonValueKind kind) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == kind
            ? value : throw new InvalidDataException($"Resolution.{name}");

    private static int Integer(JsonElement parent, string name) => Number(Property(parent, name, JsonValueKind.Number));

    private static int Number(JsonElement token) =>
        token.ValueKind == JsonValueKind.Number && token.TryGetInt32(out var value) ? value
            : throw new InvalidDataException("Resolution integer");

    private static int Offset(byte[] bytes, JsonElement token)
    {
        // JsonDocument parses the supplied memory, so the raw token is a slice of the original bytes.
        ((ReadOnlySpan<byte>)bytes).Overlaps(JsonMarshal.GetRawUtf8Value(token), out var offset);
        return offset;
    }

    private static void UpdateNumber(byte[] bytes, JsonElement token, int requested, List<JsonEdit> edits)
    {
        if (Number(token) != requested)
            edits.Add(new JsonEdit(Offset(bytes, token), JsonMarshal.GetRawUtf8Value(token).Length,
                requested.ToString(CultureInfo.InvariantCulture)));
    }

    private readonly record struct JsonEdit(int Offset, int Length, string Text);

    private static byte[] ApplyEdits(byte[] bytes, List<JsonEdit> edits)
    {
        if (edits.Count == 0) return null;
        using var output = new MemoryStream();
        var start = 0;
        foreach (var edit in edits.OrderBy(edit => edit.Offset))
        {
            output.Write(bytes.AsSpan(start, edit.Offset - start));
            output.Write(Utf8.GetBytes(edit.Text));
            start = edit.Offset + edit.Length;
        }
        output.Write(bytes.AsSpan(start));
        return output.ToArray();
    }

    private static void ReplaceFile(string path, byte[] bytes)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream) stream.Write(bytes);
            File.Replace(temporary, path, destinationBackupFileName: null);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
