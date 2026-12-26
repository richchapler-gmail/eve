using System;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Service;

// What Hearth last heard from eve about being stopped, kept in a file beside the install so a restart does not forget it, and read by Update,
// since a stopped Hearth that went on installing main would still run whatever reached main. `decision-a-stopped-hearth-installs-nothing`
public sealed class HearthStop(string installFolder, Action<string>? say = null)
{
    public const string StoppedFile = "stopped.txt";
    public const string Stopped = "stopped";
    public const string NotHeardYet = "waiting to hear from eve";

    private readonly string _path = Path.Combine(installFolder, StoppedFile);
    private volatile bool _heard;
    private volatile bool _stopped;

    // Why Update is held, or null when it may run. Held until eve is heard once, since the stop may have been pressed while Hearth was off.
    public string? Held() => _stopped || File.Exists(_path) ? Stopped : _heard ? null : NotHeardYet;

    // Keeps what one call for work says. A refusal says nothing of a stop but counts as heard, since a key not trusted yet may need an update to mend.
    public void Hear(HttpStatusCode answered, string body)
    {
        if (answered is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _heard = true;
            return;
        }
        if (answered != HttpStatusCode.OK || ReadStopped(body) is not { } stopped)
            return;
        bool was = _stopped || File.Exists(_path);
        // Held in memory before the file, so a disk that refuses the write still stops this copy.
        _stopped = stopped;
        _heard = true;
        if (stopped && !File.Exists(_path))
            File.WriteAllText(_path, DateTimeOffset.UtcNow.ToString("O"));
        else if (!stopped)
            File.Delete(_path);
        if (was != stopped)
            say?.Invoke(stopped ? "Stopped from eve: no job but this one runs until it is started" : "Started again from eve");
    }

    // Whether take_hearth_work's invoke envelope says Hearth is stopped; null when it is not that envelope, so nothing unread lifts a stop.
    public static bool? ReadStopped(string envelope)
    {
        try
        {
            return JsonNode.Parse(envelope) is JsonObject root && root["output"] is JsonObject output && output.ContainsKey(HearthWork.WorkField)
                ? output[HearthWork.StoppedField]?.GetValue<bool>() ?? false
                : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
