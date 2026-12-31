using System.Text.Json.Nodes;
using maas.Data;
using maas.Diagnostics;

namespace maas.DeployFromGitHub;

// One eve-service row written to the instance's Logs, Type service, from the device it ran on: a job's failure as ERROR, the service's start as INFO;
// or GitHub's line to go live saying why it stopped, Type deploy.
public static class SendServiceRow
{
    public static Task<int> RunAsync(string message) => RunAsync(message, "ERROR");

    public static async Task<int> RunAsync(string message, string level, string type = LogTypes.Service)
    {
        if (type == LogTypes.Service && await SentThroughEveAsync(message, level))
            return 0;
        string tenant = DeployAll.Required("AZURE_TENANT_ID");
        var credential = DeployAll.Credential(tenant);
        var (context, _) = await DeployAll.ContextAsync(credential, tenant, DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        // A row that did not reach Logs exits non-zero, so the service tries it again rather than taking it as written.
        bool sent = await DeployAll.SendToLogsAsync(credential, context,
            [new LogEntry(DateTimeOffset.UtcNow, Guid.NewGuid().ToString("n"), level, message, type, Source: Environment.MachineName)]);
        return sent ? 0 : 1;
    }

    // Every device logs through eve herself; when she cannot be reached, which is the very time a failure matters most, the row is written without her.
    // decision-every-device-logs-through-eve
    private static async Task<bool> SentThroughEveAsync(string message, string level)
    {
        try
        {
            var body = new JsonObject { [DeviceLog.DeviceField] = Environment.MachineName, [DeviceLog.LinesField] = new JsonArray(DeviceLog.Write(new DeviceLine(DateTimeOffset.UtcNow, level, message))) };
            var (status, answer) = await GetApprovals.AskAsync(DeviceLog.FunctionName, body.ToJsonString());
            return Logged(status, answer);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            Console.Error.WriteLine($"eve did not take the line, so it is written straight to Logs: {exception.Message}");
            return false;
        }
    }

    public static bool Logged(int status, string answer)
        => status == 200 && GetApprovals.Envelope(answer)?["output"]?[DeviceLog.LoggedField] is JsonValue logged && logged.TryGetValue(out int count) && count == 1;
}
