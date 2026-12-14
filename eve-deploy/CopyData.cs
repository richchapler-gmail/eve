using maas.Diagnostics;
using maas.Data;
using maas.Deploy;

namespace maas.DeployFromGitHub;

// Another instance's Data Explorer tables copied into the instance this run deploys, as the workflow's identity, which reads the source as a viewer
// and writes its own database as its admin; every table is checked against what the source gave it, and the run is told on the summary page and in Logs.
// eve-documentation/DECISIONS.md#decision-an-instance-is-filled-by-one-copy-from-the-one-it-replaces
public static class CopyData
{
    public static async Task<int> RunAsync(string fromPrefix, DateTime? since)
    {
        string tenant = DeployAll.Required("AZURE_TENANT_ID");
        var credential = DeployAll.Credential(tenant);
        var (context, _) = await DeployAll.ContextAsync(credential, tenant, DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        var source = context with { PermanentPrefix = fromPrefix };
        if (source.PermanentPrefix == context.PermanentPrefix)
        {
            Console.WriteLine($"::error title=Copy::{fromPrefix} is the instance itself");
            return 2;
        }

        var log = new List<LogEntry>();
        void Say(string level, string message)
        {
            Console.WriteLine(message);
            log.Add(DeployAll.Entry(level, $"Copy: {message}"));
        }

        string heading = $"Copy of {DeployAzureDataExplorer.DatabaseName(source)} into {DeployAzureDataExplorer.DatabaseName(context)}"
            + (since is null ? string.Empty : $", rows taken in after {since.Value.ToUniversalTime():yyyy-MM-dd HH:mm} UTC");
        Say(LogLevels.Info, heading);
        var target = new DataExplorerClient(DataExplorerCopy.QueryUri(context), DeployAzureDataExplorer.DatabaseName(context), credential, DeployProbe.SilentLog);
        var outcomes = await DataExplorerCopy.RunAsync(target, DataExplorerCopy.QueryUri(source), DeployAzureDataExplorer.DatabaseName(source),
            DataExplorerCopy.Tag(fromPrefix, since), since, message => Say(LogLevels.Info, message), CancellationToken.None);

        var wrong = outcomes.Where(outcome => outcome.State is "Failed" or "Short").ToArray();
        foreach (var outcome in wrong)
        {
            Console.WriteLine($"::error title=Copy::{outcome.Table} is {outcome.State.ToLowerInvariant()}: {outcome.After:N0} of {outcome.SourceRows:N0} rows");
            log.Add(DeployAll.Entry(LogLevels.Error, $"Copy: {outcome.Table} is {outcome.State.ToLowerInvariant()}, {outcome.After:N0} of {outcome.SourceRows:N0} rows"));
        }
        Say(wrong.Length == 0 ? LogLevels.Info : LogLevels.Error,
            $"Copy from {fromPrefix}: {outcomes.Count(outcome => outcome.State == "Copied")} tables copied, "
            + $"{outcomes.Count(outcome => outcome.State == "Already copied")} already, {wrong.Length} wrong, of {outcomes.Count}");

        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
            File.AppendAllText(summary, DataExplorerCopy.Summary(heading, outcomes));
        await DeployAll.SendToLogsAsync(credential, context, log);
        return wrong.Length == 0 ? 0 : 1;
    }
}
