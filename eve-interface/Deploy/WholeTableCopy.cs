using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Deploy;

// The copy of a table an Import replaces whole. The hourly export only adds, so it would keep the old rows beside the new; here every copy is
// written whole under a file name of its own, and only the newest is read. decision-every-table-is-backed-up-unless-it-is-named-with-a-reason
public static class WholeTableCopy
{
    // The start of every file's name in one copy: when it was made, then when the table's newest row came in.
    private static readonly Regex Named = new(@"\Awhole(?<made>[0-9]{14})from(?<newest>[0-9]{14})", RegexOptions.CultureInvariant);

    // A copy not written before had no name; Rows and Newest together tell a table replaced or thinned since from one that stands.
    public sealed record Holding(long Rows, DateTimeOffset? Newest);

    public static string HoldingQuery(string table) => $"{table} | summarize Rows = count(), Newest = max(ingestion_time())";

    public static Holding ReadHolding(string queryResponse)
    {
        var row = KustoTable.Read(queryResponse).First();
        return new Holding(long.Parse(row.Raw("Rows"), CultureInfo.InvariantCulture), row.Time("Newest"));
    }

    private static string Stamp(DateTimeOffset? at) => at is { } time ? time.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) : new string('0', 14);

    public static string NameFor(DateTimeOffset now, Holding holding) => $"whole{Stamp(now)}from{Stamp(holding.Newest)}";

    // Whether the copy standing under this name is still the table: made from the same newest row, and holding as many.
    public static bool Stands(string? name, Holding holding, long copied)
        => name is not null && Named.Match(name) is { Success: true } match && match.Groups["newest"].Value == Stamp(holding.Newest) && copied == holding.Rows;

    // The name is kept as the external table's description too, which Data Explorer shows as it was written.
    public static string NameCommand(string table) => $".show external table {DeployDataExplorerExport.ExternalTableName(table)} | project DocString";

    public static string CreateCommand(string table, string schema, string storageAccount, string name)
        => $"{DeployDataExplorerExport.ExternalTableCommand(table, schema, storageAccount)} with (namePrefix='{name}', docString='{name}')";

    // Of one table's files, those of its newest copy; a file with no such name belongs to a table that is only ever added to, and all of those are read.
    public static IReadOnlyList<string> NewestFiles(IReadOnlyList<string> paths)
    {
        string Made(string path) => Named.Match(Path.GetFileName(path)) is { Success: true } match ? match.Value : "";
        string newest = paths.Select(Made).DefaultIfEmpty("").Max(StringComparer.Ordinal)!;
        return paths.Where(path => Made(path) == newest).ToArray();
    }

    // Writes the table whole when its copy is not what it is now, and counts the copy again; a copy that stands costs two counts and nothing more.
    public static async Task<BackupComparison.Gap> BringUpToDateAsync(
        Func<string, CancellationToken, Task<string>> query,
        Func<string, CancellationToken, Task<string?>> tryShow,
        Func<string, CancellationToken, Task> execute,
        Func<string, CancellationToken, Task> export,
        string table, string schema, string storageAccount, DateTimeOffset now, CancellationToken cancellationToken)
    {
        async Task<long> CopiedAsync()
            => long.Parse(KustoTable.Read(await query($"external_table('{DeployDataExplorerExport.ExternalTableName(table)}') | count", cancellationToken)).First().Raw("Count"), CultureInfo.InvariantCulture);

        var holding = ReadHolding(await query(HoldingQuery(table), cancellationToken));
        string? shown = await tryShow(NameCommand(table), cancellationToken);
        string? name = shown is null || KustoTable.Read(shown).Count == 0 ? null : KustoTable.Read(shown).First().Text("DocString");
        if (name is not null && Named.IsMatch(name) && Stands(name, holding, await CopiedAsync()))
            return new BackupComparison.Gap(holding.Rows, 0, 0, 0);

        await execute(CreateCommand(table, schema, storageAccount, NameFor(now, holding)), cancellationToken);
        if (holding.Rows > 0)
            await export($"{DeployDataExplorerExport.AddToCopyCommand(table)} <| {table}", cancellationToken);
        long copied = holding.Rows > 0 ? await CopiedAsync() : 0;
        return new BackupComparison.Gap(holding.Rows, 0, Math.Abs(holding.Rows - copied), 0, copied);
    }
}
