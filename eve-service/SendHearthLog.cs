using System.Net;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Service;

// What Hearth has to say, sent to eve's Logs through its own door, in order. A line waits in a file beside the install until eve has it, so a night with no
// network or an update in the middle loses none, and a line that cannot be sent never stops a job.
public sealed class SendHearthLog(string file, Func<JsonObject, CancellationToken, Task<(HttpStatusCode Status, string Body)>> call, Func<DateTimeOffset> now)
{
    public const string FileName = "unsent-log.jsonl";
    public const int MostWaiting = 1_000;
    public const int MostAtOnce = 50;

    private readonly object _writing = new();

    public void Add(string level, string message)
    {
        string line = DeviceLog.Write(new DeviceLine(now(), level, message)).ToJsonString();
        lock (_writing)
        {
            var waiting = Waiting();
            // The newest are kept, since what is happening now is what somebody asks about.
            File.WriteAllLines(file, waiting.Append(line).TakeLast(MostWaiting));
        }
    }

    // Sends what waits, the oldest first, and answers whether anything still does.
    public async Task<bool> SendAsync(CancellationToken cancellationToken)
    {
        string[] sent;
        lock (_writing)
            sent = Waiting().Take(MostAtOnce).ToArray();
        if (sent.Length == 0)
            return false;
        var lines = new JsonArray(sent.Select(text => (JsonNode?)(DeviceLog.Read(text) is { } line ? DeviceLog.Write(line) : new JsonObject())).ToArray());
        var (status, body) = await call(new JsonObject { [DeviceLog.LinesField] = lines }, cancellationToken);
        int logged = status == HttpStatusCode.OK ? Logged(body) : 0;
        if (logged > 0)
        {
            lock (_writing)
            {
                // Lines added meanwhile stand after these, and when the file was full the oldest of these are already gone from it.
                var taken = sent.Take(logged).ToHashSet(StringComparer.Ordinal);
                File.WriteAllLines(file, Waiting().Where(line => !taken.Contains(line)));
            }
        }
        lock (_writing)
            return Waiting().Length > 0;
    }

    private string[] Waiting() => File.Exists(file) ? File.ReadAllLines(file).Where(line => line.Length > 0).ToArray() : [];

    private static int Logged(string envelope)
    {
        try { return (JsonNode.Parse(envelope)?["output"] as JsonObject)?[DeviceLog.LoggedField]?.GetValue<int>() ?? 0; }
        catch (Exception exception) when (exception is System.Text.Json.JsonException or InvalidOperationException) { return 0; }
    }
}
