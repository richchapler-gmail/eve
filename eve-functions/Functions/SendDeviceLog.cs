using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Private, run by eve's service on a device: send_device_log, the lines it has to say since it last could, each a row of Type service in Logs from that device.
// It is send_log's writing behind a door of its own: Hearth's key opens this and not the tool, and its lines can only be Hearth's.
// decision-every-device-logs-through-eve
public sealed class SendDeviceLog
{
    public const int MostLines = 50;
    public const int MostMessage = 1_000;
    public const int MostAnHour = 600;
    // A device off the network keeps its lines this long, so an older one is a clock that is wrong.
    public static readonly TimeSpan Oldest = TimeSpan.FromDays(30);

    private readonly HearthWork _hearth;
    private readonly Func<string?> _gateway;
    private readonly Func<LogCapture, CancellationToken, Task> _write;
    private readonly Func<DateTimeOffset> _now;
    private readonly Queue<DateTimeOffset> _written = new();

    public SendDeviceLog(HearthWork hearth, Func<string?> gateway, Func<LogCapture, CancellationToken, Task> write, Func<DateTimeOffset>? now = null)
    {
        _hearth = hearth ?? throw new ArgumentNullException(nameof(hearth));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    // logged is how many of the lines, from the first, are in Logs, so the device sends again only what is not.
    public async Task<JsonNode?> RunAsync(string? principal, JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        string device, number = "";
        if (CheckCaller.IsIdentity(principal, _gateway(), maas.Providers.FunctionAppRoutes.InvokeRole))
        {
            (var refusal, number) = await _hearth.AdmitAsync(body, cancellationToken).ConfigureAwait(false);
            if (refusal is not null)
                return refusal;
            device = HearthWork.DeviceName;
        }
        // A person signed in as themselves, which no chat is, on a device of theirs that says its own name and never Hearth's.
        else if (CheckCaller.Run(principal, maas.Providers.FunctionAppRoutes.InvokeRole) is { Allowed: true, PersonId.Length: > 0 }
            && body[DeviceLog.DeviceField]?.ToString().Trim() is { Length: > 0 and <= 60 } named && !named.Any(char.IsControl)
            && !string.Equals(named, HearthWork.DeviceName, StringComparison.OrdinalIgnoreCase))
            device = named;
        else
            return new JsonObject { [DeviceLog.LoggedField] = 0, ["message"] = "This answers eve's service alone" };

        int logged = 0;
        foreach (var line in ((body[DeviceLog.LinesField] as JsonArray) ?? []).Take(MostLines))
        {
            if (DeviceLog.Read(line) is { } said && said.Message.Length > 0)
            {
                if (!MayWrite())
                    break;
                var now = _now();
                var at = said.At is { } then && then <= now && now - then < Oldest ? then : now;
                string level = SendLog.Levels.Contains(said.Level, StringComparer.Ordinal) ? said.Level : LogLevels.Info;
                await _write(new LogCapture(Guid.NewGuid().ToString("N"), at, LogTypes.Service, DeviceLog.Activity, string.Empty, level, string.Empty, string.Empty,
                    JsonKinds.Truncate(said.Message, MostMessage), string.Empty, 0, string.Empty, string.Empty, device), cancellationToken).ConfigureAwait(false);
            }
            logged++;
        }
        var answer = new JsonObject { [DeviceLog.LoggedField] = logged };
        if (number.Length > 0)
            answer[HearthWork.NumberField] = number;
        return answer;
    }

    private bool MayWrite()
    {
        lock (_written)
        {
            while (_written.TryPeek(out var first) && _now() - first >= TimeSpan.FromHours(1))
                _written.Dequeue();
            if (_written.Count >= MostAnHour)
                return false;
            _written.Enqueue(_now());
            return true;
        }
    }
}
