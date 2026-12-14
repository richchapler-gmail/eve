using maas.Deploy;

namespace maas.DeployFromGitHub;

// The past of the desktop's instance, every Data Explorer table, copied into the instance GitHub deploys, as the workflow's identity, which reads
// the source by the desktop's Role Assignment GitHub Deploy Data Explorer row and writes its own database as its admin.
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

        Console.WriteLine($"Copying {DeployAzureDataExplorer.DatabaseName(source)} into {DeployAzureDataExplorer.DatabaseName(context)}"
            + (since is null ? string.Empty : $", rows taken in after {since.Value.ToUniversalTime():yyyy-MM-dd HH:mm} UTC"));
        var target = new DataExplorerClient(DataExplorerCopy.QueryUri(context), DeployAzureDataExplorer.DatabaseName(context), credential, DeployProbe.SilentLog);
        var outcomes = await DataExplorerCopy.RunAsync(target, DataExplorerCopy.QueryUri(source), DeployAzureDataExplorer.DatabaseName(source),
            DataExplorerCopy.Tag(fromPrefix, since), since, message => Console.WriteLine(message), CancellationToken.None);

        int failed = outcomes.Count(outcome => outcome.State == "Failed");
        foreach (var outcome in outcomes.Where(outcome => outcome.State == "Failed"))
            Console.WriteLine($"::error title=Copy::{outcome.Table} was not copied");
        Console.WriteLine($"Copy from {fromPrefix}: {outcomes.Count(outcome => outcome.State == "Copied")} tables copied, "
            + $"{outcomes.Count(outcome => outcome.State == "Already copied")} already, {failed} failed, of {outcomes.Count}");
        return failed == 0 ? 0 : 1;
    }
}
