using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HNAUnlocker.Core
{
    /// <summary>
    /// Forwards a command line to the running instance and returns its answer.  One request and
    /// one reply per connection, each a single line of UTF-8 JSON; every read and wait is bounded.
    /// The pipe only admits Administrators and SYSTEM, matching the elevated instances using it.
    /// </summary>
    public static class ControlChannel
    {
        public const int ProtocolVersion = 1;
        internal const int MaxMessageBytes = 64 * 1024;
        public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
        public static readonly TimeSpan RequestReadTimeout = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan HandlerTimeout = TimeSpan.FromSeconds(60);

        /// <summary>Per Windows session, like the single-instance mutex.</summary>
        public static string DefaultPipeName =>
            "HNAUnlocker.Control." + Process.GetCurrentProcess().SessionId.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public static PipeSecurity AdministratorsOnly()
        {
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            return security;
        }

        internal static byte[] EncodeRequest(IReadOnlyList<string> args)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer))
            {
                w.WriteStartObject();
                w.WriteNumber("v", ProtocolVersion);
                w.WriteStartArray("args");
                foreach (string arg in args ?? Array.Empty<string>()) w.WriteStringValue(arg ?? string.Empty);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            buffer.WriteByte((byte)'\n');
            return buffer.ToArray();
        }

        internal static string[] DecodeRequest(string line)
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("args", out JsonElement args)
                || args.ValueKind != JsonValueKind.Array || args.GetArrayLength() > CommandLineOptions.MaxArguments)
                throw new InvalidDataException("The forwarded command is malformed.");
            return args.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String
                ? item.GetString() : throw new InvalidDataException("The forwarded command is malformed.")).ToArray();
        }

        internal static byte[] EncodeReply(ControlReply reply)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer))
            {
                w.WriteStartObject();
                w.WriteNumber("v", ProtocolVersion);
                w.WriteNumber("exitCode", reply.ExitCode);
                w.WriteString("result", ExitCodes.NameOf(reply.ExitCode));
                if (reply.Message == null) w.WriteNull("message"); else w.WriteString("message", reply.Message);
                w.WriteBoolean("showWindow", reply.ShowWindow);
                w.WriteEndObject();
            }
            buffer.WriteByte((byte)'\n');
            return buffer.ToArray();
        }

        internal static ControlReply DecodeReply(string line)
        {
            using JsonDocument document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("exitCode", out JsonElement code)
                || !code.TryGetInt32(out int exitCode))
                throw new InvalidDataException("The running instance sent a malformed reply.");
            string message = root.TryGetProperty("message", out JsonElement m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
            bool show = root.TryGetProperty("showWindow", out JsonElement s) && s.ValueKind == JsonValueKind.True;
            return new ControlReply(exitCode, message, show);
        }

        /// <summary>Reads one newline-terminated line, refusing anything longer than the message limit.</summary>
        internal static async Task<string> ReadLineAsync(Stream stream, CancellationToken token)
        {
            var bytes = new List<byte>(256);
            var one = new byte[1];
            while (true)
            {
                int read = await stream.ReadAsync(one.AsMemory(0, 1), token).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(bytes.ToArray());
                if (bytes.Count >= MaxMessageBytes) throw new InvalidDataException("The control message is too long.");
                bytes.Add(one[0]);
            }
        }

        /// <summary>
        /// Sends the arguments.  Returns null when no instance is listening, so the caller can fall
        /// back; otherwise the reply, or a refusal when the instance did not answer in time.
        /// </summary>
        public static ControlReply Send(string pipeName, IReadOnlyList<string> args, TimeSpan replyTimeout,
            Func<int, bool> verifyServer = null, TimeSpan? connectTimeout = null)
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try { client.Connect((int)(connectTimeout ?? ConnectTimeout).TotalMilliseconds); }
            catch (TimeoutException) { return null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException)
            {
                return new ControlReply(ExitCodes.NotElevated, L10n.T("Cli.Forward.NotElevated"));
            }

            if (verifyServer != null)
            {
                if (!GetNamedPipeServerProcessId(client.SafePipeHandle.DangerousGetHandle(), out uint serverPid)
                    || !verifyServer((int)serverPid))
                    return new ControlReply(ExitCodes.Refused, L10n.T("Cli.Forward.Untrusted"));
            }

            using var timeout = new CancellationTokenSource(replyTimeout);
            try
            {
                byte[] request = EncodeRequest(args);
                client.WriteAsync(request, 0, request.Length, timeout.Token).GetAwaiter().GetResult();
                client.Flush();
                string line = ReadLineAsync(client, timeout.Token).GetAwaiter().GetResult();
                return DecodeReply(line);
            }
            catch (OperationCanceledException)
            {
                return new ControlReply(ExitCodes.Refused, L10n.T("Cli.Forward.NoAnswer", (int)replyTimeout.TotalSeconds));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or EndOfStreamException)
            {
                return new ControlReply(ExitCodes.Refused, L10n.T("Cli.Forward.NoAnswer", (int)replyTimeout.TotalSeconds));
            }
        }

        /// <summary>True when the process is this same executable (a squatting pipe is never trusted).</summary>
        public static bool IsSameExecutable(int processId, string expectedPath)
        {
            if (string.IsNullOrEmpty(expectedPath)) return false;
            IntPtr process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)processId);
            if (process == IntPtr.Zero) return false;
            try
            {
                string path = GetExecutablePath(process);
                return path != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(expectedPath), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
            finally { CloseHandle(process); }
        }

        internal static string GetExecutablePath(IntPtr process)
        {
            var path = new StringBuilder(32768);
            int size = path.Capacity;
            return QueryFullProcessImageNameW(process, 0, path, ref size) ? path.ToString() : null;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint processId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder path, ref int size);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }

    /// <summary>Serves forwarded commands one at a time on a background task.</summary>
    public sealed class ControlServer : IDisposable
    {
        private readonly string _pipeName;
        private readonly Func<string[], Task<ControlReply>> _handler;
        private readonly PipeSecurity _security;
        private readonly CancellationTokenSource _stop = new();
        private Task _loop;
        private int _busy;

        public ControlServer(string pipeName, Func<string[], Task<ControlReply>> handler, PipeSecurity security = null)
        {
            _pipeName = pipeName ?? throw new ArgumentNullException(nameof(pipeName));
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _security = security ?? ControlChannel.AdministratorsOnly();
        }

        private const int MaxInstances = 4;

        public void Start() => _loop ??= Task.Run(LoopAsync);

        private async Task LoopAsync()
        {
            int consecutiveFailures = 0;
            while (!_stop.IsCancellationRequested)
            {
                NamedPipeServerStream server;
                try
                {
                    // A few instances, so the previous client's instance closing late never blocks the next one.
                    server = NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut, MaxInstances, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous, 0, 0, _security);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Busy or held by someone else: back off (50 ms doubling to 1 s) and keep serving until stopped,
                    // so a transient failure never leaves the running instance unreachable.
                    int delay = Math.Min(1000, 50 << Math.Min(consecutiveFailures++, 5));
                    try { await Task.Delay(delay, _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                    continue;
                }
                consecutiveFailures = 0;
                using (server)
                {
                    try { await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    catch (IOException) { continue; }
                    Interlocked.Increment(ref _busy);
                    try { await ServeAsync(server).ConfigureAwait(false); }
                    catch (Exception) { /* A broken client never stops the server. */ }
                    finally { Interlocked.Decrement(ref _busy); }
                }
            }
        }

        private async Task ServeAsync(NamedPipeServerStream server)
        {
            ControlReply reply;
            string[] args = null;
            using (var read = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
            {
                read.CancelAfter(ControlChannel.RequestReadTimeout);
                try { args = ControlChannel.DecodeRequest(await ControlChannel.ReadLineAsync(server, read.Token).ConfigureAwait(false)); }
                catch (Exception ex) when (ex is InvalidDataException or JsonException)
                {
                    await WriteAsync(server, new ControlReply(ExitCodes.BadArguments, ex.Message)).ConfigureAwait(false);
                    return;
                }
            }
            try
            {
                Task<ControlReply> handling = _handler(args);
                Task finished = await Task.WhenAny(handling, Task.Delay(ControlChannel.HandlerTimeout)).ConfigureAwait(false);
                reply = finished == handling
                    ? await handling.ConfigureAwait(false)
                    : new ControlReply(ExitCodes.Refused, L10n.T("Cli.Forward.NoAnswer", (int)ControlChannel.HandlerTimeout.TotalSeconds));
            }
            catch (Exception ex) { reply = new ControlReply(ExitCodes.InternalError, ex.Message); }
            await WriteAsync(server, reply ?? new ControlReply(ExitCodes.InternalError)).ConfigureAwait(false);
        }

        private static async Task WriteAsync(NamedPipeServerStream server, ControlReply reply)
        {
            byte[] bytes = ControlChannel.EncodeReply(reply);
            using var write = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await server.WriteAsync(bytes.AsMemory(), write.Token).ConfigureAwait(false);
            await server.FlushAsync(write.Token).ConfigureAwait(false);
            try { server.WaitForPipeDrain(); } catch (IOException) { }
        }

        /// <summary>Stops listening, letting a reply that is being written finish within <paramref name="wait"/>.</summary>
        public void Stop(TimeSpan wait)
        {
            DateTime deadline = DateTime.UtcNow + wait;
            while (Volatile.Read(ref _busy) > 0 && DateTime.UtcNow < deadline) Thread.Sleep(20);
            _stop.Cancel();
            try { _loop?.Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException) { }
        }

        public void Dispose()
        {
            Stop(TimeSpan.Zero);
            _stop.Dispose();
        }
    }
}
