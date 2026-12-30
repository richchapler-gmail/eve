using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// One line a device has to say: when, how bad and what, written the same way by the service that sends it, the file it waits in and the function that keeps it.
public sealed record DeviceLine(DateTimeOffset? At, string Level, string Message);

public static class DeviceLog
{
    public const string FunctionName = "send_device_log";
    public const string Activity = "eve-service";
    public const string LinesField = "lines";
    public const string DeviceField = "device";
    public const string LoggedField = "logged";

    public static JsonObject Write(DeviceLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return new JsonObject { ["at"] = line.At?.ToString("O", CultureInfo.InvariantCulture), ["level"] = line.Level, ["message"] = line.Message };
    }

    // Null for anything that is not a line, so one damaged is passed over rather than holding up the rest.
    public static DeviceLine? Read(JsonNode? node)
        => node is JsonObject line && line["message"]?.ToString().Trim() is { } message
            ? new DeviceLine(DateTimeOffset.TryParse(line["at"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null, line["level"]?.ToString() ?? "", message)
            : null;

    public static DeviceLine? Read(string text)
    {
        try { return Read(JsonNode.Parse(text)); }
        catch (JsonException) { return null; }
    }
}
