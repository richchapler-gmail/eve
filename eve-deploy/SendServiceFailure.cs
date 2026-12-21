using maas.Data;
using maas.Diagnostics;

namespace maas.DeployFromGitHub;

// One eve-service job's failure, written to the instance's Logs as an ERROR row of Type service, from the device whose service failed.
public static class SendServiceFailure
{
    public static async Task<int> RunAsync(string message)
    {
        string tenant = DeployAll.Required("AZURE_TENANT_ID");
        var credential = DeployAll.Credential(tenant);
        var (context, _) = await DeployAll.ContextAsync(credential, tenant, DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        // A failure that did not reach Logs exits non-zero, so the service tries it again rather than taking it as written.
        bool sent = await DeployAll.SendToLogsAsync(credential, context,
            [new LogEntry(DateTimeOffset.UtcNow, Guid.NewGuid().ToString("n"), "ERROR", message, LogTypes.Service, Source: Environment.MachineName)]);
        return sent ? 0 : 1;
    }
}
