using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;


namespace maas.Deploy;

// Every table one instance's Data Explorer database holds, copied into the same table of another's by a cross-cluster query run on the receiving
// cluster, so an instance starts with the past of the one it replaces. eve-documentation/DECISIONS.md#decision-an-instance-is-filled-by-one-copy-from-the-one-it-replaces
public static class DataExplorerCopy
{
    public sealed record Column(string Name, string Type);

    // SourceRows is what the source offered the copy, every row or a cutover's later ones, so a table that came up short is told from one that took it all.
    public sealed record Outcome(string Table, string State, long Before, long After, long SourceRows = 0);

    // A whole copy that left a table holding fewer rows than the source gave it is short, whatever the append reported; a cutover's copy is judged by
    // what it added, since the table held rows before it.
    public static Outcome Verified(Outcome outcome, bool cutover) => outcome.State switch
    {
        "Copied" or "Already copied" when !cutover && outcome.After < outcome.SourceRows => outcome with { State = "Short" },
        "Copied" when cutover && outcome.After - outcome.Before < outcome.SourceRows => outcome with { State = "Short" },
        _ => outcome
    };

    // The run as one table a person reads at a glance, for the workflow's summary page.
    public static string Summary(string heading, IReadOnlyList<Outcome> outcomes)
    {
        var text = new System.Text.StringBuilder($"### {heading}\n\n| Table | State | Source | Before | After |\n|---|---|---:|---:|---:|\n");
        foreach (var outcome in outcomes)
            text.Append($"| {outcome.Table} | {outcome.State} | {outcome.SourceRows:N0} | {outcome.Before:N0} | {outcome.After:N0} |\n");
        return text.ToString();
    }

    // The extent tag a copy writes and checks, so a second run of the same copy adds nothing, whatever else the table holds.
    public static string Tag(string fromPrefix, DateTime? since = null)
        => since is null ? $"copied-from-{fromPrefix}" : $"copied-from-{fromPrefix}-since-{since.Value.ToUniversalTime():yyyyMMddHHmm}";

    // The rows a copy takes: every row, or at a cutover only those the source took in after the first copy, by when each was ingested.
    public static string Rows(string source, DateTime? since)
        => since is null ? source : $"{source} | where ingestion_time() > datetime({since.Value.ToUniversalTime():yyyy-MM-ddTHH:mm:ssZ})";

    public static string QueryUri(DeployContext context) => $"https://{DeployAzureDataExplorer.ClusterName(context)}.{context.Location}.kusto.windows.net";

    public static string Source(string queryUri, string database, string table)
        => $"cluster({KustoText.Quote(queryUri)}).database({KustoText.Quote(database)}).{Name(table)}";

    public static string Name(string name) => $"['{name.Replace("'", "\\'")}']";

    // The receiving table's columns in its own order: each one the source has, cast to the receiving type, and an empty value for one it lacks;
    // a column only the source has is left behind, since the receiving schema is the one the code reads.
    public static string Projection(IReadOnlyList<Column> target, IReadOnlyList<Column> source)
    {
        var sourceTypes = source.ToDictionary(column => column.Name, column => column.Type, StringComparer.Ordinal);
        return string.Join(", ", target.Select(column => sourceTypes.TryGetValue(column.Name, out string? type)
            ? $"{Name(column.Name)} = {(type == column.Type ? Name(column.Name) : Cast(column.Type, Name(column.Name)))}"
            : $"{Name(column.Name)} = {Empty(column.Type)}"));
    }

    private static string Cast(string type, string value) => type switch
    {
        "string" => $"tostring({value})",
        "dynamic" => $"todynamic({value})",
        _ => $"to{type}({value})"
    };

    private static string Empty(string type) => type == "string" ? "\"\"" : $"{type}(null)";

    // The append, tagged and guarded by the same tag, so the copy is safe to run again and never doubles a table.
    public static string AppendCommand(string table, string tag, string query)
        => $".set-or-append async {Name(table)} with (tags='[\"ingest-by:{tag}\"]', ingestIfNotExists='[\"{tag}\"]') <| {query}";

    // An update policy array with every policy turned off, or null when none is on, so a copied source table does not route its rows a second
    // time into tables the copy fills itself.
    public static string? Disabled(string? policy)
    {
        if (string.IsNullOrWhiteSpace(policy) || JsonNode.Parse(policy) is not JsonArray policies || policies.Count == 0)
            return null;
        bool anyOn = false;
        foreach (var item in policies.OfType<JsonObject>())
        {
            anyOn |= item["IsEnabled"]?.GetValue<bool>() != false;
            item["IsEnabled"] = false;
        }
        return anyOn ? policies.ToJsonString() : null;
    }

    // A table that held rows of its own before the copy, a deploy's seed rows above all, keeps one of each row the two instances both held;
    // rewritten under the copy's tag, so a later run sees it copied, and while the update policies are off, so the rewrite routes nothing.
    public static string DeduplicateCommand(string table, string tag)
        => $".set-or-replace {Name(table)} with (tags='[\"ingest-by:{tag}\"]') <| {Name(table)} | extend CopyRowKey = hash_sha256(tostring(pack_all())) "
            + "| summarize take_any(*) by CopyRowKey | project-away CopyRowKey";

    // Every policy turned on, or null when none is off: the schema declares every update policy on, so the copy ends with them on whatever it found,
    // and a copy that was stopped part-way, as by closing the app, is repaired by the next. eve-documentation/DECISIONS.md#decision-an-instance-is-filled-by-one-copy-from-the-one-it-replaces
    public static string? Enabled(string? policy)
    {
        if (string.IsNullOrWhiteSpace(policy) || JsonNode.Parse(policy) is not JsonArray policies || policies.Count == 0)
            return null;
        bool anyOff = false;
        foreach (var item in policies.OfType<JsonObject>())
        {
            anyOff |= item["IsEnabled"]?.GetValue<bool>() == false;
            item["IsEnabled"] = true;
        }
        return anyOff ? policies.ToJsonString() : null;
    }

    // The tables whose update policies are off, read from the whole database at once.
    public static async Task<IReadOnlyList<string>> TablesWithPoliciesOffAsync(DataExplorerClient target, CancellationToken cancellationToken)
        => KustoTable.Read(await target.ShowAsync(".show table * policy update", cancellationToken))
            .Where(row => Enabled(row.Raw("Policy")) is not null)
            .Select(row => row.Text("EntityName")!.Split('.').Last().Trim('[', ']', '\'', '"', ' '))
            .ToArray();

    public static string AlterPolicy(string table, string policy) => $".alter table {Name(table)} policy update ```{policy}```";

    // The copy, table by table, with every update policy off for its length and every one on again whatever happens.
    public static async Task<IReadOnlyList<Outcome>> RunAsync(DataExplorerClient target, string sourceUri, string sourceDatabase, string tag, DateTime? since, Action<string> say,
        CancellationToken cancellationToken)
    {
        var tables = KustoTable.Read(await target.ShowAsync(".show tables | project TableName", cancellationToken))
            .Select(row => row.Text("TableName")!).Where(name => !string.IsNullOrEmpty(name)).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        say($"{tables.Length} tables in the receiving database");

        int turnedOff = 0;
        foreach (string table in tables)
        {
            string? policy = KustoTable.Read(await target.ShowAsync($".show table {Name(table)} policy update", cancellationToken)).FirstOrDefault().Raw("Policy");
            if (Disabled(policy) is { } off)
            {
                await target.ShowAsync(AlterPolicy(table, off), cancellationToken);
                turnedOff++;
            }
        }
        say($"Update policies off on {turnedOff} tables while the copy runs");

        var outcomes = new List<Outcome>();
        try
        {
            // A table that fails is reported and the rest still copy, since each is its own append and one refusal says nothing of the others.
            foreach (string table in tables)
            {
                try
                {
                    var outcome = await CopyWhenNotThrottledAsync(target, sourceUri, sourceDatabase, table, tag, since, say, cancellationToken);
                    if (outcome.State is "Copied" or "Already copied" && await HoldsRepeatsAsync(target, Source(sourceUri, sourceDatabase, table), table, cancellationToken))
                        outcome = outcome with { After = await DeduplicateAsync(target, table, tag, say, cancellationToken) };
                    outcomes.Add(Verified(outcome, since is not null));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    say($"{table}: failed: {exception.Message}");
                    outcomes.Add(new Outcome(table, "Failed", -1, -1));
                }
            }
        }
        finally
        {
            int turnedOn = 0;
            foreach (string table in tables)
            {
                string? policy = KustoTable.Read(await target.ShowAsync($".show table {Name(table)} policy update", CancellationToken.None)).FirstOrDefault().Raw("Policy");
                if (Enabled(policy) is { } on)
                {
                    await target.ShowAsync(AlterPolicy(table, on), CancellationToken.None);
                    turnedOn++;
                }
            }
            say($"Update policies on again on {turnedOn} tables");
        }
        return outcomes;
    }

    public const int ThrottledAttempts = 4;

    // A table the cluster throttled is tried again after a wait that grows, since a deploy's own commands share the cluster with the copy;
    // trying again is safe because the append is refused once its tag is there.
    private static async Task<Outcome> CopyWhenNotThrottledAsync(DataExplorerClient target, string sourceUri, string sourceDatabase, string table, string tag, DateTime? since,
        Action<string> say, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await CopyTableAsync(target, sourceUri, sourceDatabase, table, tag, since, say, cancellationToken);
            }
            catch (Exception exception) when (attempt < ThrottledAttempts && IsThrottled(exception))
            {
                say($"{table}: throttled, trying again in {30 * attempt} seconds");
                await Task.Delay(TimeSpan.FromSeconds(30 * attempt), cancellationToken);
            }
        }
    }

    public static bool IsThrottled(Exception exception) => exception.Message.Contains("hrottl", StringComparison.OrdinalIgnoreCase);

    private static async Task<Outcome> CopyTableAsync(DataExplorerClient target, string sourceUri, string sourceDatabase, string table, string tag, DateTime? since, Action<string> say,
        CancellationToken cancellationToken)
    {
        string source = Source(sourceUri, sourceDatabase, table);
        long before = await CountAsync(target, Name(table), cancellationToken);

        IReadOnlyList<Column> sourceColumns;
        try
        {
            sourceColumns = await SchemaAsync(target, source, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            say($"{table}: not in the source, nothing to copy");
            return new Outcome(table, "Not in source", before, before);
        }

        long rows = await CountAsync(target, Rows(source, since), cancellationToken);
        if (rows == 0)
        {
            say($"{table}: the source is empty");
            return new Outcome(table, "Source empty", before, before, 0);
        }

        string query = $"{Rows(source, since)} | project {Projection(await SchemaAsync(target, Name(table), cancellationToken), sourceColumns)}";
        string operation = KustoTable.Read(await target.ShowAsync(AppendCommand(table, tag, query), cancellationToken)).FirstOrDefault().Raw("OperationId");
        say($"{table}: copying {rows:N0} rows");

        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            var state = KustoTable.Read(await target.ShowAsync($".show operations {operation}", cancellationToken)).FirstOrDefault();
            string? status = state.Text("State");
            if (status is "InProgress" or "Scheduled" or null)
                continue;
            long after = await CountAsync(target, Name(table), cancellationToken);
            if (status != "Completed")
                throw new InvalidOperationException($"{table}: the copy ended {status}: {state.Text("Status")}");
            say($"{table}: {before:N0} rows before, {after:N0} after");
            return new Outcome(table, after > before ? "Copied" : "Already copied", before, after, rows);
        }
    }

    // Whether the table holds more rows than the source gave it and some of them repeat, the mark of rows both instances held; asked of the rows
    // and not of the extents, since Data Explorer merges a copied extent with its neighbours and the tag then covers both.
    private static async Task<bool> HoldsRepeatsAsync(DataExplorerClient target, string source, string table, CancellationToken cancellationToken)
    {
        long rows = await CountAsync(target, Name(table), cancellationToken);
        if (rows <= await CountAsync(target, source, cancellationToken))
            return false;
        long distinct = await CountAsync(target, $"{Name(table)} | summarize by CopyRowKey = hash_sha256(tostring(pack_all()))", cancellationToken);
        return distinct < rows;
    }

    private static async Task<long> DeduplicateAsync(DataExplorerClient target, string table, string tag, Action<string> say, CancellationToken cancellationToken)
    {
        long before = await CountAsync(target, Name(table), cancellationToken);
        await target.ShowAsync(DeduplicateCommand(table, tag), cancellationToken);
        long after = await CountAsync(target, Name(table), cancellationToken);
        say($"{table}: {before - after:N0} repeated rows removed, {after:N0} kept");
        return after;
    }

    private static async Task<IReadOnlyList<Column>> SchemaAsync(DataExplorerClient client, string table, CancellationToken cancellationToken)
        => KustoTable.Read(await client.QueryAsync($"{table} | getschema | project ColumnName, ColumnType", cancellationToken))
            .Select(row => new Column(row.Text("ColumnName")!, row.Text("ColumnType")!)).ToArray();

    private static async Task<long> CountAsync(DataExplorerClient client, string table, CancellationToken cancellationToken)
        => long.Parse(KustoTable.Read(await client.QueryAsync($"{table} | count", cancellationToken)).First().Raw("Count"));
}
