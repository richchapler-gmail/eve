using System.Globalization;
using maas.Data;
using maas.Deploy;

namespace maas.DeployFromGitHub;

// What the owner approved by his own press in the last day, read as GitHub's identity by a job that can write nothing on GitHub, a line each: the pull request,
// when he was asked, and the item. decision-a-press-puts-its-pull-request-in-line
public static class ApprovedChangesList
{
    public static async Task<int> WriteAsync(string path)
    {
        string tenant = DeployAll.Required("AZURE_TENANT_ID");
        var credential = DeployAll.Credential(tenant);
        var (context, _) = await DeployAll.ContextAsync(credential, tenant, DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        var database = await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) ?? throw new InvalidOperationException("no Data Explorer database");
        var client = new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, DeployProbe.SilentLog);
        var approved = ApprovedChanges.Read(KustoTable.Read(await client.QueryAsync(ApprovedChanges.Query(ApprovedChanges.Kept), CancellationToken.None)));
        File.WriteAllLines(path, approved.Select(Line));
        Console.WriteLine($"Approved changes: {approved.Count} in the last day");
        return 0;
    }

    public static string Line(ApprovedChange change)
        => string.Create(CultureInfo.InvariantCulture, $"{change.Pull} {change.AskedAt.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ} {change.ItemId}");
}
