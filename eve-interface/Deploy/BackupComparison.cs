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
    // Rows is what the table holds that its copy should have by now, Old the ones from before the export began, which it never takes by itself.
    public sealed record Gap(long Rows, long Old, long Missing, long MissingOld);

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

    // Rows that hash alike are counted, so one of two equal rows gone is still one missing. A row with no ingestion time is as old as any.
    public static string Query(string table, string copy, string schema, string startCursor, TimeSpan settledAfter)
    {
        string hash = RowHash(schema);
        return $"""
            let Copied = {copy} | extend RowHash = {hash} | summarize Copies = count() by RowHash;
            {table}
            | extend Ingested = ingestion_time(), IsOld = cursor_before_or_at({KustoText.Quote(startCursor)})
            | where IsOld or isnull(Ingested) or Ingested <= now() - {(long)settledAfter.TotalSeconds}s
            | extend RowHash = {hash}
            | summarize Rows = count(), Old = countif(IsOld) by RowHash
            | join kind=leftouter Copied on RowHash
            | extend Missing = max_of(Rows - coalesce(Copies, 0), 0)
            | summarize Rows = sum(Rows), Old = sum(Old), Missing = sum(Missing), MissingOld = sum(min_of(Missing, Old))
            """;
    }

    public static Gap Read(string queryResponse)
    {
        var row = KustoTable.Read(queryResponse).First();
        long Count(string column) => long.TryParse(row.Raw(column), out long count) ? count : 0;
        return new Gap(Count("Rows"), Count("Old"), Count("Missing"), Count("MissingOld"));
    }

    public static async Task<Gap> CompareAsync(DataExplorerClient kusto, string table, string copy, string? startCursor, TimeSpan settledAfter, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(startCursor))
            throw new InvalidOperationException($"{table}'s export does not say where it began.");
        string schema = await kusto.ReadExistingSchemaAsync(table, cancellationToken)
            ?? throw new InvalidOperationException($"{table} does not exist, so its copy cannot be compared.");
        return Read(await kusto.QueryAsync(Query(table, copy, schema, startCursor, settledAfter), cancellationToken));
    }

    // One missing row fails it, and so does a table that could not be compared: a null gap.
    public static (string Line, bool Failed) Describe(IReadOnlyList<(string Table, Gap? Gap)> gaps)
    {
        var details = new List<string> { $"{gaps.Count(entry => entry.Gap is { Missing: 0 })} of {gaps.Count} tables whole" };
        details.AddRange(gaps.Where(entry => entry.Gap is { Missing: > 0 })
            .Select(entry => $"{entry.Table} missing {entry.Gap!.Missing} of {entry.Gap.Rows} with {entry.Gap.MissingOld} from before its export began"));
        details.AddRange(gaps.Where(entry => entry.Gap is null).Select(entry => $"{entry.Table} not compared"));
        return ("Backup: " + string.Join(", ", details), details.Count > 1);
    }

    public const string RehearsalTable = "BackupRehearsal";
    public const string RehearsalCopy = "BackupRehearsalCopy";
    private const string RehearsalSchema = "Id:string, Note:string";

    // The test copy exports nothing, so there the comparison is tried on a small table and a second one standing in for its copy: it must count the rows
    // from before the export, fail on one missing row and pass once that row is back. Returns what went wrong, or null.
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

            await Add(RehearsalTable, "one", "two", "three");
            string cursor = KustoTable.Read(await kusto.QueryAsync("print Cursor = cursor_current()", cancellationToken)).First().Text("Cursor") ?? "";
            await Add(RehearsalTable, "four");

            foreach (var (added, expected) in new (string[], Gap)[]
            {
                (["four"], new(4, 3, 3, 3)),
                (["one", "two"], new(4, 3, 1, 1)),
                (["three"], new(4, 3, 0, 0))
            })
            {
                await Add(RehearsalCopy, added);
                var found = await CompareAsync(kusto, RehearsalTable, RehearsalCopy, cursor, TimeSpan.Zero, cancellationToken);
                if (found != expected)
                    return $"The backup check's rehearsal expected {expected} and found {found}";
                if (Describe([(RehearsalTable, found)]).Failed != (expected.Missing > 0))
                    return $"The backup check's rehearsal judged {found} wrongly";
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
