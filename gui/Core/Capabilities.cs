using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace HNAUnlocker.Core
{
    /// <summary>The <c>--capabilities</c> answer, so a launcher can adapt to older and newer builds.</summary>
    public static class Capabilities
    {
        public const int FormatVersion = 1;

        public static string ToJson(string version)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("app", "HNAUnlocker");
                w.WriteString("version", version ?? string.Empty);
                w.WriteNumber("capabilitiesFormat", FormatVersion);
                w.WriteNumber("statusFormat", StatusFile.FormatVersion);

                w.WriteStartArray("options");
                foreach (OptionInfo option in CommandLineOptions.Options)
                {
                    w.WriteStartObject();
                    w.WriteString("name", option.Name);
                    if (option.ValueKind == null) w.WriteNull("value"); else w.WriteString("value", option.ValueKind);
                    if (option.Min is double min) w.WriteNumber("min", min);
                    if (option.Max is double max) w.WriteNumber("max", max);
                    w.WriteBoolean("alone", option.Alone);
                    w.WriteBoolean("headlessOnly", option.HeadlessOnly);
                    w.WriteString("since", option.Since);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteString("gameArgumentSeparator", "--");

                w.WriteStartObject("defaults");
                w.WriteNumber("timeoutSeconds", CommandLineOptions.DefaultTimeoutSeconds);
                w.WriteEndObject();

                w.WriteStartArray("statusStates");
                foreach (string state in StatusStates.All) w.WriteStringValue(state);
                w.WriteEndArray();
                w.WriteStartArray("featureStates");
                foreach (string state in FeatureStates.All) w.WriteStringValue(state);
                w.WriteEndArray();

                w.WriteStartObject("exitCodes");
                foreach (var pair in ExitCodes.Names)
                    w.WriteString(pair.Key.ToString(CultureInfo.InvariantCulture), pair.Value);
                w.WriteEndObject();

                w.WriteStartArray("forwardedToRunningInstance");
                foreach (string name in new[] { "--fps", "--fov", "--anti-fade", "--stop" }) w.WriteStringValue(name);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(buffer.ToArray());
        }
    }
}
