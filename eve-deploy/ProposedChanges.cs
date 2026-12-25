using System.Text.Json.Nodes;
using maas.Data;
using maas.Deploy;
using maas.Diagnostics;

namespace maas.DeployFromGitHub;

// The changes the worker wrote, read out of Logs one file each, and one of them put into the files of a clean checkout. Reading needs Azure and writing needs
// GitHub, so each is its own command and no job holds both. decision-the-worker-proposes-code-and-holds-no-key
public static class ProposedChanges
{
    public static async Task<int> ReadAsync(string folder)
    {
        var client = await ClientAsync();
        Directory.CreateDirectory(folder);
        int kept = 0;
        foreach (var row in KustoTable.Read(await client.QueryAsync(ProposedChange.Query, CancellationToken.None)))
        {
            // The id is a file's name here, so it is an id and nothing else.
            if (Guid.TryParseExact(row.Text("LogId"), "n", out var id) && JsonNode.Parse(row.Text("Reason") ?? "null") is JsonObject said)
            {
                File.WriteAllText(Path.Combine(folder, $"{id:n}.json"), said.ToJsonString());
                kept++;
            }
        }
        Console.WriteLine($"Proposed changes: {kept} in the last two days");
        return 0;
    }

    // Prints the item, the title and what it does, a line each, for the script that opens it; the same rules as when it was written, since a row in between is
    // only text.
    public static int Apply(string changePath, string root)
    {
        var said = JsonNode.Parse(File.ReadAllText(changePath)) as JsonObject;
        if (ProposedChange.Read(said?["itemId"]?.ToString() ?? string.Empty, said) is not { } change)
        {
            Console.Error.WriteLine("It holds no change.");
            return 1;
        }
        var files = change.Edits.Select(edit => edit.Path).Distinct().Where(path => ProposedChange.MayTouch(path) && File.Exists(Path.Combine(root, path)))
            .ToDictionary(path => path, path => File.ReadAllText(Path.Combine(root, path)));
        var (made, refused) = change.Apply(files);
        if (refused.Length > 0)
        {
            Console.Error.WriteLine(refused);
            return 1;
        }
        foreach (var (path, text) in made)
        {
            // A file that began with a byte order mark keeps it, or every line of the file reads as changed.
            string at = Path.Combine(root, path);
            bool marked = File.ReadAllBytes(at) is [0xEF, 0xBB, 0xBF, ..];
            File.WriteAllText(at, text, new System.Text.UTF8Encoding(marked));
        }
        Console.WriteLine(change.ItemId);
        Console.WriteLine(change.Title);
        Console.WriteLine(change.Said);
        return 0;
    }

    internal static async Task<DataExplorerClient> ClientAsync()
    {
        string tenant = DeployAll.Required("AZURE_TENANT_ID");
        var credential = DeployAll.Credential(tenant);
        var (context, _) = await DeployAll.ContextAsync(credential, tenant, DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        var database = await DataExplorerDatabase.LocateAsync(credential, context, CancellationToken.None) ?? throw new InvalidOperationException("no Data Explorer database");
        return new DataExplorerClient(database.QueryUri, database.DatabaseName, credential, new Quiet());
    }

    private sealed class Quiet : IDeployStepLog
    {
        public void Step(string message) { }
        public void Detail(string message) { }
        public void Success(string message) { }
        public void Error(string message) => Console.WriteLine($"Data Explorer: {message}");
    }
}
