using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace HNAUnlocker.Core
{
    /// <summary>Status file states.  Values are part of the status-file contract.</summary>
    public static class StatusStates
    {
        public const string Starting = "starting";
        public const string WaitingForGame = "waiting-for-game";
        public const string Attached = "attached";
        public const string Applied = "applied";
        public const string Stopping = "stopping";
        public const string Stopped = "stopped";
        public const string GameExited = "game-exited";
        public const string Error = "error";
        /// <summary>Patches are still in the running game and restoring keeps being retried (format 2).</summary>
        public const string Degraded = "degraded";

        public static readonly string[] All =
            { Starting, WaitingForGame, Attached, Applied, Stopping, Stopped, GameExited, Error, Degraded };
    }

    /// <summary>Per-feature states for FOV and anti-fade.</summary>
    public static class FeatureStates
    {
        public const string Off = "off";
        public const string Pending = "pending";
        public const string Active = "active";
        public const string Unavailable = "unavailable";

        public static readonly string[] All = { Off, Pending, Active, Unavailable };
    }

    /// <summary>One status-file snapshot.  Equal snapshots are not rewritten.</summary>
    public sealed record StatusSnapshot
    {
        public string State { get; init; } = StatusStates.Starting;
        public uint? GamePid { get; init; }
        public int RequestedFps { get; init; }
        public int? AppliedFps { get; init; }
        public double RequestedFov { get; init; }
        public double? AppliedFov { get; init; }
        public string FovStatus { get; init; } = FeatureStates.Off;
        public string FovError { get; init; }
        public bool RequestedAntiFade { get; init; }
        public bool? AppliedAntiFade { get; init; }
        public string AntiFadeStatus { get; init; } = FeatureStates.Off;
        public string AntiFadeError { get; init; }
        public string ErrorCode { get; init; }
        public string ErrorMessage { get; init; }
        public string ErrorCause { get; init; }
        public int? ErrorWin32 { get; init; }
        public string ErrorOperation { get; init; }
        public string ErrorFeature { get; init; }
        public string ErrorAddress { get; init; }
        /// <summary>Comma-separated features still patched in the game (kept as text so snapshots compare by value).</summary>
        public string Leftover { get; init; } = "";
        /// <summary>Comma-separated features taken over from an earlier session.</summary>
        public string Adopted { get; init; } = "";
        public bool? RestoreComplete { get; init; }
        public string Message { get; init; }
        public bool Final { get; init; }
        public int? ExitCode { get; init; }
    }

    /// <summary>
    /// Writes the status JSON atomically: a temporary file in the same folder is renamed over
    /// the previous one, so a reader sees either the old or the new complete file.
    /// </summary>
    public sealed class StatusFile
    {
        /// <summary>2 (0.5.0): adds the degraded state, leftover, adopted, restoreComplete and structured error fields.</summary>
        public const int FormatVersion = 2;
        private const int WriteAttempts = 5;
        private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(25);

        private readonly string _path;
        private readonly string _version;
        private readonly int _processId;
        private long _sequence;

        public StatusFile(string path, string version, int processId)
        {
            _path = System.IO.Path.GetFullPath(path ?? throw new ArgumentNullException(nameof(path)));
            _version = version ?? string.Empty;
            _processId = processId;
        }

        public string Path => _path;

        /// <summary>Writes the snapshot; returns false after a bounded number of failed attempts.</summary>
        public bool Write(StatusSnapshot snapshot, DateTimeOffset now)
        {
            byte[] json = Serialize(snapshot, _version, _processId, now, Interlocked.Increment(ref _sequence));
            string directory = System.IO.Path.GetDirectoryName(_path);
            string temporary = _path + "." + _processId.ToString(CultureInfo.InvariantCulture) + ".tmp";
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                    using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(json, 0, json.Length);
                        stream.Flush(flushToDisk: true);
                    }
                    File.Move(temporary, _path, overwrite: true);
                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A reader may briefly hold the file open; retry a few times, then give up on this update.
                    if (attempt >= WriteAttempts)
                    {
                        try { File.Delete(temporary); } catch (Exception) { }
                        return false;
                    }
                    Thread.Sleep(RetryDelay);
                }
            }
        }

        internal static byte[] Serialize(StatusSnapshot s, string version, int processId, DateTimeOffset now, long sequence)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteNumber("format", FormatVersion);
                w.WriteString("app", "HNAUnlocker");
                w.WriteString("version", version);
                w.WriteNumber("pid", processId);
                w.WriteNumber("sequence", sequence);
                w.WriteString("updated", now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
                w.WriteString("state", s.State);
                w.WriteBoolean("final", s.Final);
                if (s.ExitCode is int exitCode) w.WriteNumber("exitCode", exitCode); else w.WriteNull("exitCode");
                if (s.GamePid is uint gamePid) w.WriteNumber("gamePid", gamePid); else w.WriteNull("gamePid");

                w.WriteStartObject("fps");
                w.WriteNumber("requested", s.RequestedFps);
                if (s.AppliedFps is int fps) w.WriteNumber("applied", fps); else w.WriteNull("applied");
                w.WriteEndObject();

                w.WriteStartObject("fov");
                w.WriteNumber("requested", s.RequestedFov);
                if (s.AppliedFov is double fov) w.WriteNumber("applied", fov); else w.WriteNull("applied");
                w.WriteString("status", s.FovStatus);
                WriteNullableString(w, "error", s.FovError);
                w.WriteEndObject();

                w.WriteStartObject("antiFade");
                w.WriteBoolean("requested", s.RequestedAntiFade);
                if (s.AppliedAntiFade is bool antiFade) w.WriteBoolean("applied", antiFade); else w.WriteNull("applied");
                w.WriteString("status", s.AntiFadeStatus);
                WriteNullableString(w, "error", s.AntiFadeError);
                w.WriteEndObject();

                WriteList(w, "leftover", s.Leftover);
                WriteList(w, "adopted", s.Adopted);
                if (s.RestoreComplete is bool complete) w.WriteBoolean("restoreComplete", complete); else w.WriteNull("restoreComplete");

                if (string.IsNullOrEmpty(s.ErrorCode)) w.WriteNull("error");
                else
                {
                    w.WriteStartObject("error");
                    w.WriteString("code", s.ErrorCode);
                    WriteNullableString(w, "cause", s.ErrorCause);
                    if (s.ErrorWin32 is int win32) w.WriteNumber("win32", win32); else w.WriteNull("win32");
                    WriteNullableString(w, "operation", s.ErrorOperation);
                    WriteNullableString(w, "feature", s.ErrorFeature);
                    WriteNullableString(w, "address", s.ErrorAddress);
                    w.WriteString("message", s.ErrorMessage ?? string.Empty);
                    w.WriteEndObject();
                }
                WriteNullableString(w, "message", s.Message);
                w.WriteEndObject();
            }
            return buffer.ToArray();
        }

        private static void WriteList(Utf8JsonWriter w, string name, string commaSeparated)
        {
            w.WriteStartArray(name);
            foreach (string item in (commaSeparated ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
                w.WriteStringValue(item);
            w.WriteEndArray();
        }

        private static void WriteNullableString(Utf8JsonWriter w, string name, string value)
        {
            if (string.IsNullOrEmpty(value)) w.WriteNull(name); else w.WriteString(name, value);
        }
    }
}
