using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Deploy;

// Whether a table's copy holds every row the table does, row by row rather than by count, since a purge leaves the copy rows the table no longer
// has and those would hide missing ones. decision-data-explorer-is-exported-to-private-storage-every-hour
public static class BackupComparison
{
    // Rows is what the table holds that its copy should have by now, Old the ones from before the export began, which it never
    // takes by itself, and Filled how many of those this run wrote into it.
    public sealed record Gap(long Rows, long Old, long Missing, long MissingOld, long Filled = 0);

    // The export's last hour is still to come, and so are the rows of the run before when that one was late.
    public static readonly TimeSpan SettledAfter = TimeSpan.FromHours(2);

    // Types that read back from Parquet exactly; a datetime loses its last digits there and a dynamic may be written another way.
    private static readonly HashSet<string> ExactTypes = new(StringComparer.OrdinalIgnoreCase) { "string", "guid", "int", "long", "bool" };

    // One number for a row, the same in the table and in its copy.
    public static string RowHash(string schema)
    {
        var columns = schema.Split(',')
            .Select(column => column.Split(':', 2))
            .Where(parts => parts.Length == 2 && ExactTypes.Contains(parts[1].Trim()))
            .Select(parts => $"hash(tostring({parts[0].Trim()}))")
            .ToList();
        if (columns.Count == 0)
            throw new InvalidOperationException($"No column of ({schema}) can tell one row from another.");
        return columns.Count == 1 ? columns[0] : $"hash_combine({string.Join(", ", columns)})";
    }

    // The table's rows its copy should have by now, each with its hash and whether it is from before the export began, beside how often the copy holds
    // each hash. A row with no ingestion time is as old as any, since the export never takes it either.
    private static string Settled(string table, string copy, string schema, string startCursor, TimeSpan settledAfter)
    {
        string hash = RowHash(schema);
        return $"""
            let Copied = {copy} | extend RowHash = {hash} | summarize Copies = count() by RowHash;
            {table}
            | extend Ingested = ingestion_time()
            | extend IsOld = isnull(Ingested) or cursor_before_or_at({KustoText.Quote(startCursor)})
            | where IsOld or Ingested <= now() - {(long)settledAfter.TotalSeconds}s
            | extend RowHash = {hash}
            """;
    }

    // Rows that hash alike are counted, so one of two equal rows gone is still one missing.
    public static string Query(string table, string copy, string schema, string startCursor, TimeSpan settledAfter)
        => $"""
            {Settled(table, copy, schema, startCursor, settledAfter)}
            | summarize Rows = count(), Old = countif(IsOld) by RowHash
            | join kind=leftouter Copied on RowHash
            | extend Missing = max_of(Rows - coalesce(Copies, 0), 0)
            | summarize Rows = sum(Rows), Old = sum(Old), Missing = sum(Missing), MissingOld = sum(min_of(Missing, Old))
            """;

    // The rows themselves that MissingOld counts, in the table's own columns: of rows that hash alike the newer are taken as copied first, since the
    // export brings those. It reads the copy as it stands, so run twice it finds nothing the second time.
    public static string MissingOldQuery(string table, string copy, string schema, string startCursor, TimeSpan settledAfter)
        => $"""
            {Settled(table, copy, schema, startCursor, settledAfter)}
            | sort by RowHash asc, toint(IsOld) asc
            | extend Nth = row_number(1, RowHash != prev(RowHash))
            | join kind=leftouter Copied on RowHash
            | where IsOld and Nth > coalesce(Copies, 0)
            | project {string.Join(", ", schema.Split(',').Select(column => column.Split(':', 2)[0].Trim()))}
            """;

    // Every row from before the export began, for a copy that holds none of them: nothing is compared or sorted, which a large table's vectors make costly.
    public static string EveryOldQuery(string table, string startCursor)
        => $"{table} | where isnull(ingestion_time()) or cursor_before_or_at({KustoText.Quote(startCursor)})";

    public static Gap Read(string queryResponse)
    {
        var row = KustoTable.Read(queryResponse).First();
        long Count(string column) => long.TryParse(row.Raw(column), out long count) ? count : 0;
        return new Gap(Count("Rows"), Count("Old"), Count("Missing"), Count("MissingOld"));
    }

    public static async Task<Gap> CompareAsync(DataExplorerClient kusto, string table, string copy, string? startCursor, TimeSpan settledAfter, CancellationToken cancellationToken)
    {
        var (schema, cursor) = await ReadBasisAsync(kusto, table, startCursor, cancellationToken);
        return Read(await kusto.QueryAsync(Query(table, copy, schema, cursor, settledAfter), cancellationToken));
    }

    private static async Task<(string Schema, string StartCursor)> ReadBasisAsync(DataExplorerClient kusto, string table, string? startCursor, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(startCursor))
            throw new InvalidOperationException($"{table}'s export does not say where it began.");
        string schema = await kusto.ReadExistingSchemaAsync(table, cancellationToken)
            ?? throw new InvalidOperationException($"{table} does not exist, so its copy cannot be compared.");
        return (schema, startCursor);
    }

    // Writes into the copy what it lacks from before its export began, by add, which is handed how many rows and the query that gives them, then compares again, so what is
    // reported is what the copy now holds. Nothing lacking, nothing is written.
    public static async Task<Gap> FillAsync(DataExplorerClient kusto, string table, string copy, Func<long, string, Task> add, string? startCursor, TimeSpan settledAfter,
        CancellationToken cancellationToken)
    {
        var gap = await CompareAsync(kusto, table, copy, startCursor, settledAfter, cancellationToken);
        if (gap.MissingOld == 0)
            return gap;
        var (schema, cursor) = await ReadBasisAsync(kusto, table, startCursor, cancellationToken);
        await add(gap.MissingOld, gap.MissingOld == gap.Old ? EveryOldQuery(table, cursor) : MissingOldQuery(table, copy, schema, cursor, settledAfter));
        return await CompareAsync(kusto, table, copy, startCursor, settledAfter, cancellationToken) with { Filled = gap.MissingOld };
    }

    // One missing row fails it, and so does a table that could not be compared: a null gap.
    public static (string Line, bool Failed) Describe(IReadOnlyList<(string Table, Gap? Gap)> gaps)
    {
        var details = new List<string> { $"{gaps.Count(entry => entry.Gap is { Missing: 0 })} of {gaps.Count} tables whole" };
        details.AddRange(gaps.Where(entry => entry.Gap is { Missing: > 0 })
            .Select(entry => $"{entry.Table} missing {entry.Gap!.Missing} of {entry.Gap.Rows} with {entry.Gap.MissingOld} from before its export began"));
        details.AddRange(gaps.Where(entry => entry.Gap is { Filled: > 0 }).Select(entry => $"{entry.Table} given {entry.Gap!.Filled}"));
        details.AddRange(gaps.Where(entry => entry.Gap is null).Select(entry => $"{entry.Table} not compared"));
        return ("Backup: " + string.Join(", ", details), gaps.Any(entry => entry.Gap is not { Missing: 0 }));
    }

    public const string RehearsalTable = "BackupRehearsal";
    public const string RehearsalCopy = "BackupRehearsalCopy";
    private const string RehearsalSchema = "Id:string, Note:string";

    // The test copy exports nothing, so there the comparison is tried on a small table and a second one standing in for its copy: it must count the rows
    // from before the export, fail on one missing row, write the missing ones, and find nothing to write the second time. Returns what went wrong, or null.
    public static async Task<string?> RehearseAsync(DataExplorerClient kusto, CancellationToken cancellationToken)
    {
        Task Run(string command) => kusto.ExecuteAsync("the backup check's rehearsal", command, cancellationToken);
        Task Add(string table, params string[] ids)
            => Run($".append {table} <| datatable({RehearsalSchema}) [{string.Join(", ", ids.Select(id => $"'{id}', 'rehearsal'"))}]");
        try
        {
            foreach (string table in new[] { RehearsalTable, RehearsalCopy })
            {
                await Run($".drop table {table} ifexists");
                await Run($".create table {table} ({RehearsalSchema})");
            }

            // Two rows alike, so one of them copied is still one to write.
            await Add(RehearsalTable, "one", "two", "three", "three");
            string cursor = KustoTable.Read(await kusto.QueryAsync("print Cursor = cursor_current()", cancellationToken)).First().Text("Cursor") ?? "";
            await Add(RehearsalTable, "four");

            foreach (var (added, expected) in new (string[], Gap)[]
            {
                (["four"], new(5, 4, 4, 4)),
                (["one", "two", "three"], new(5, 4, 1, 1))
            })
            {
                await Add(RehearsalCopy, added);
                var found = await CompareAsync(kusto, RehearsalTable, RehearsalCopy, cursor, TimeSpan.Zero, cancellationToken);
                if (found != expected)
                    return $"The backup check's rehearsal expected {expected} and found {found}";
                if (Describe([(RehearsalTable, found)]).Failed != (expected.Missing > 0))
                    return $"The backup check's rehearsal judged {found} wrongly";
            }

            // One row short, then none, then a copy holding nothing, which takes every old row at once and leaves the newer one to the export.
            foreach (var (emptied, expected) in new (bool, Gap)[] { (false, new(5, 4, 0, 0, 1)), (false, new(5, 4, 0, 0)), (true, new(5, 4, 1, 0, 4)) })
            {
                if (emptied)
                    await Run($".clear table {RehearsalCopy} data");
                var whole = await FillAsync(kusto, RehearsalTable, RehearsalCopy, (_, query) => Run($".append {RehearsalCopy} <| {query}"), cursor, TimeSpan.Zero, cancellationToken);
                if (whole != expected)
                    return $"The backup fill's rehearsal expected {expected} and found {whole}";
            }

            return null;
        }
        finally
        {
            foreach (string table in new[] { RehearsalTable, RehearsalCopy })
                await kusto.TryShowAsync($".drop table {table} ifexists", CancellationToken.None);
        }
    }
}
