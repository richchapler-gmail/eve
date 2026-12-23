using maas.Data;
using maas.Deploy;
using maas.Diagnostics;

namespace maas.DeployFromGitHub;

// DECISIONS.md copied into the Decisions table and proven there, section for section and word for word, so the file can be retired once the table holds
// it; run on main whenever the file changes until then. Written straight to the table, as set_decision writes, since the proof reads it back at once.
public static class LoadDecisions
{
    // Kept small, since every section is a whole body of text and one command holds them all.
    private const int RowsPerAppend = 20;

    public static async Task<int> RunAsync(string path)
    {
        var sections = DecisionsTable.Sections(await File.ReadAllTextAsync(path));
        string tenant = DeployAll.Required("AZURE_TENANT_ID");
        var credential = DeployAll.Credential(tenant);
        var (context, _) = await DeployAll.ContextAsync(credential, tenant, DeployAll.Required("AZURE_SUBSCRIPTION_ID"));
        var client = new DataExplorerClient(DataExplorerCopy.QueryUri(context), DeployAzureDataExplorer.DatabaseName(context), credential, DeployProbe.SilentLog);

        var rows = DecisionsTable.FromFile(sections, await LatestAsync(client), DateTimeOffset.UtcNow);
        foreach (var batch in rows.Chunk(RowsPerAppend))
            await client.ExecuteAsync($"Decisions: {batch.Length} sections of DECISIONS.md", DecisionsTable.AppendCommand(batch), CancellationToken.None);

        var (same, missing, changed) = DecisionsTable.Compare(sections, await LatestAsync(client));
        string verdict = Verdict(sections.Count, same, rows.Count, missing, changed);
        Console.WriteLine(verdict);
        if (missing.Count > 0)
            Console.WriteLine($"::error title=Decisions::{verdict}");
        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summary)
            File.AppendAllText(summary, $"### {verdict}\n");
        await DeployAll.SendToLogsAsync(credential, context, [DeployAll.Entry(missing.Count == 0 ? LogLevels.Info : LogLevels.Error, verdict)]);
        return missing.Count == 0 ? 0 : 1;
    }

    // One status line, as Logs and the summary read it: the proof first, then what this run wrote and what the table changed since.
    public static string Verdict(int sections, int same, int written, IReadOnlyList<string> missing, IReadOnlyList<string> changed)
    {
        var parts = new List<string> { $"Decisions: {same} of {sections} sections in the table word for word", $"{written} written this run" };
        if (missing.Count > 0)
            parts.Add($"missing {string.Join(", ", missing.Take(5))}{(missing.Count > 5 ? $" and {missing.Count - 5} more" : "")}");
        if (changed.Count > 0)
            parts.Add($"{changed.Count} changed in the table since");
        return string.Join(", ", parts);
    }

    private static async Task<IReadOnlyDictionary<string, Decision>> LatestAsync(DataExplorerClient client)
        => DecisionsTable.FromQueryReply(await client.QueryAsync(DecisionsTable.EveryLatestQuery, CancellationToken.None))
            .ToDictionary(decision => decision.DecisionId, StringComparer.Ordinal);
}
