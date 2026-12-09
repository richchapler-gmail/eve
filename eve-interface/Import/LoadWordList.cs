using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

using maas.Deploy;

namespace maas.Import;

// Fills Data Explorer's lexicon tables from the embedded lists when Import on Sources is pressed, through staging so a reader never sees half a list.
public static class LoadWordList
{
    private static readonly TimeSpan LoadWait = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan LoadPollInterval = TimeSpan.FromSeconds(5);

    // Run only by Import on Sources; returns Skipped when the table already holds exactly these rows, so pressing it twice is safe.
    internal static Task<DeployStepResult?> LoadAsync(DataExplorerClient kusto, WordListData data, string databaseName, IDeployStepLog log, CancellationToken cancellationToken)
        => LoadWordListAsync(kusto, EveTables.LexiconTreebank, WordListPublication.WordStagingTable, "treebank", data.Words,
            WordListPublication.BuildWordLoadCommands(data), WordListPublication.PublishWordsFromStagingCommand, databaseName, log, cancellationToken);

    internal static Task<DeployStepResult?> LoadWordNetAsync(DataExplorerClient kusto, WordListData data, string databaseName, IDeployStepLog log, CancellationToken cancellationToken)
        => LoadWordListAsync(kusto, EveTables.LexiconWordNet, WordListPublication.WordNetStagingTable, "WordNet", data.Words,
            WordListPublication.BuildWordNetLoadCommands(data), WordListPublication.PublishWordNetFromStagingCommand, databaseName, log, cancellationToken);

    // One word list into its table through staging, the one load the build's own lists share.
    private static async Task<DeployStepResult?> LoadWordListAsync(DataExplorerClient kusto, string table, string staging, string name,
        IReadOnlyList<PosTagEntry> words, IReadOnlyList<string> commands, string publish, string databaseName, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string schema = WordListPublication.ExpectedWordSchema;
        var state = await ReadTableStateAsync(kusto, table, schema, cancellationToken);
        var stagingState = await ReadTableStateAsync(kusto, staging, schema, cancellationToken);
        if (state is null || stagingState is null)
            throw new InvalidOperationException($"The {table} or {staging} table list or schema could not be read; no rows were overwritten.");

        bool rowsMatch = state.Value && await ReadRowsMatchAsync(kusto, table, "Word", words, cancellationToken);
        if (ShouldSkipLoading(state, stagingState, rowsMatch))
        {
            string summary = $"{words.Count:N0} {name} word and part rows already match in {databaseName}; loading skipped.";
            log.Detail(summary);
            return DeployStepResult.SkippedAsAlreadyMatched(summary);
        }

        string columns = schema.Replace(",", ", ", StringComparison.Ordinal);
        if (state == false)
            await kusto.EnsureTableAsync(table, columns, cancellationToken);
        if (stagingState == false)
            await kusto.EnsureTableAsync(staging, columns, cancellationToken);

        log.Step($"Loading {words.Count:N0} {name} word and part rows in {commands.Count} batches");
        await ExecuteLoadCommandsAsync(kusto, staging, commands, log, cancellationToken);
        await WaitForCountAsync(kusto, staging, words.Count, log, cancellationToken);
        await kusto.ExecuteAsync($"publishing {table} from its complete staging table", publish, cancellationToken);
        await WaitForCountAsync(kusto, table, words.Count, log, cancellationToken);
        await kusto.ExecuteAsync($"removing temporary table {staging}", $".drop table {staging} ifexists", cancellationToken);
        return null;
    }

    private static async Task WaitForCountAsync(DataExplorerClient kusto, string tableName, long expected, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + LoadWait;
        while (true)
        {
            long? count = await ReadCountAsync(kusto, tableName, cancellationToken);
            if (count == expected)
                return;
            if (DateTimeOffset.UtcNow >= deadline)
                throw new InvalidOperationException($"{tableName} holds {count?.ToString() ?? "an unreadable number of"} rows after {LoadWait.TotalMinutes:0} minutes, expected {expected}.");
            log.Detail($"{tableName} holds {count?.ToString() ?? "?"} of {expected} rows; waiting");
            await Task.Delay(LoadPollInterval, cancellationToken);
        }
    }

    // Skipped only when the table is there with exactly these rows and no staging table is left from a load cut short.
    internal static bool ShouldSkipLoading(bool? tableMatches, bool? stagingExists, bool? rowsMatch)
        => tableMatches == true && stagingExists == false && rowsMatch == true;

    internal static bool RowsMatch(string response, string keyColumn, IReadOnlyList<PosTagEntry> expected)
    {
        using var document = JsonDocument.Parse(response);
        JsonElement tables = document.RootElement.GetProperty("Tables");
        if (tables.ValueKind != JsonValueKind.Array || tables.GetArrayLength() == 0)
            throw new InvalidOperationException("The POS row query returned no result table.");

        JsonElement table = tables[0];
        JsonElement columns = table.GetProperty("Columns");
        int keyIndex = ColumnIndex(columns, keyColumn);
        int tagIndex = ColumnIndex(columns, "Tag");
        int countIndex = ColumnIndex(columns, "Count");
        JsonElement rows = table.GetProperty("Rows");
        if (rows.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("The POS row query returned no rows array.");

        var remaining = new HashSet<PosTagEntry>(expected);
        foreach (JsonElement row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() <= Math.Max(Math.Max(keyIndex, tagIndex), countIndex) ||
                row[keyIndex].ValueKind != JsonValueKind.String || row[tagIndex].ValueKind != JsonValueKind.String ||
                row[countIndex].ValueKind != JsonValueKind.Number ||
                !remaining.Remove(new PosTagEntry(row[keyIndex].GetString()!, row[tagIndex].GetString()!, row[countIndex].GetInt64())))
                return false;
        }

        return remaining.Count == 0;
    }

    private static int ColumnIndex(JsonElement columns, string name)
    {
        if (columns.ValueKind == JsonValueKind.Array)
        {
            for (int index = 0; index < columns.GetArrayLength(); index++)
            {
                if (string.Equals(columns[index].GetProperty("ColumnName").GetString(), name, StringComparison.Ordinal))
                    return index;
            }
        }

        throw new InvalidOperationException($"The POS row query did not return its {name} column.");
    }

    private static async Task<bool> ReadRowsMatchAsync(
        DataExplorerClient kusto,
        string tableName,
        string keyColumn,
        IReadOnlyList<PosTagEntry> expected,
        CancellationToken cancellationToken)
    {
        string response = await kusto.QueryAsync($"{tableName} | project {keyColumn}, Tag, Count", cancellationToken);
        return RowsMatch(response, keyColumn, expected);
    }

    private static async Task<bool?> ReadTableStateAsync(
        DataExplorerClient kusto,
        string tableName,
        string expectedSchema,
        CancellationToken cancellationToken)
    {
        string? names = await kusto.TryShowAsync(".show tables", cancellationToken);
        var tableNames = ReadTableNames(names);
        if (tableNames is null)
            return null;
        if (!tableNames.Contains(tableName, StringComparer.OrdinalIgnoreCase))
            return false;

        string? columns = await ReadSchemaAsync(kusto, tableName, cancellationToken);
        if (columns is null)
            return null;

        if (!string.Equals(columns, expectedSchema, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"The existing {tableName} schema is {columns}, not {expectedSchema}; it was not changed.");

        return true;
    }

    private static async Task<string?> ReadSchemaAsync(DataExplorerClient kusto, string tableName, CancellationToken cancellationToken)
    {
        string? response = await kusto.TryShowAsync($".show table {tableName} schema as json", cancellationToken);
        return string.IsNullOrWhiteSpace(response) ? null : TableSchemaFingerprint.Columns(response);
    }

    private static async Task ExecuteLoadCommandsAsync(
        DataExplorerClient kusto,
        string tableName,
        IReadOnlyList<string> commands,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        for (int index = 0; index < commands.Count; index++)
        {
            await kusto.ExecuteAsync(
                $"loading {tableName} batch {index + 1}/{commands.Count}",
                commands[index],
                cancellationToken);
        }
    }

    private static string[]? ReadTableNames(string? response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;

        using var document = JsonDocument.Parse(response);
        if (!document.RootElement.TryGetProperty("Tables", out var tables) ||
            tables.ValueKind != JsonValueKind.Array || tables.GetArrayLength() == 0)
            return null;

        return tables[0].GetProperty("Rows").EnumerateArray()
            .Where(row => row.ValueKind == JsonValueKind.Array && row.GetArrayLength() > 0)
            .Select(row => row[0].GetString())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .ToArray();
    }

    private static async Task<long?> ReadCountAsync(DataExplorerClient kusto, string tableName, CancellationToken cancellationToken)
    {
        string response = await kusto.QueryAsync($"{tableName} | count", cancellationToken);
        using var document = JsonDocument.Parse(response);
        var rows = document.RootElement.GetProperty("Tables")[0].GetProperty("Rows");
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() == 0 || rows[0].GetArrayLength() == 0)
            return null;

        return rows[0][0].TryGetInt64(out long count) ? count : null;
    }
}
