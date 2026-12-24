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
        string tenant = DeployAll.Required("AZURE_TENANT_ID");
        var credential = DeployAll.Credential(tenant);
        var (context, _) = await DeployAll.ContextAsync(credential, tenant, DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        // A row that did not reach Logs exits non-zero, so the service tries it again rather than taking it as written.
        bool sent = await DeployAll.SendToLogsAsync(credential, context,
            [new LogEntry(DateTimeOffset.UtcNow, Guid.NewGuid().ToString("n"), level, message, type, Source: Environment.MachineName)]);
        return sent ? 0 : 1;
    }
}
