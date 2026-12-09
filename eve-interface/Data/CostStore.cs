using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Azure;

namespace maas.Data;

// Read path for the Costs and Rates tables, kept close to DataExplorerLogStore except for row-specific parsing.
// Query text stays in CostQuery so tests can guard it without linking this transport-heavy type.
public sealed class DataExplorerCostStore
{
    private static readonly HttpClient _httpClient = new();

    // Cost rows arrive slowly enough that 500 calls usually covers months in one round trip.
    public const int DefaultPageSize = 500;
    public const int MaxPageSize = 5000;

    private readonly Uri _queryEndpoint;
    private readonly string _databaseName;
    private readonly string _tableName;
    private readonly string _ratesTableName;
    private readonly string _transcriptsTableName;
    private readonly TokenCredential _credential;

    public DataExplorerCostStore(
        string queryUri,
        string databaseName,
        string tableName,
        string ratesTableName,
        TokenCredential credential,
        string transcriptsTableName = EveTables.Transcripts)
    {
        var baseUri = new Uri(queryUri.TrimEnd('/') + "/");
        _queryEndpoint = new Uri(baseUri, "v2/rest/query");
        _databaseName = databaseName;
        _tableName = tableName;
        _ratesTableName = ratesTableName;
        _transcriptsTableName = string.IsNullOrWhiteSpace(transcriptsTableName) ? EveTables.Transcripts : transcriptsTableName;

        // Wrap here so this class, not its caller, decides whether token fetches are cached.
        _credential = CachingTokenCredential.Wrap(credential);
    }

    public string TableName => _tableName;

    public string RatesTableName => _ratesTableName;

    public string TranscriptsTableName => _transcriptsTableName;

    public string AzureCostsTableName => EveTables.AzureCosts;

    public string AnthropicCostsTableName => EveTables.AnthropicCosts;

    // Named so empty-state messages can say which database was checked, not just which table.
    public string DatabaseName => _databaseName;

    public async Task<IReadOnlyList<CostEntry>> QueryRecentAsync(
        int rowCount = DefaultPageSize,
        DateTimeOffset? since = null,
        DateTimeOffset? before = null,
        string? caller = null,
        string? channel = null,
        CancellationToken cancellationToken = default)
    {
        rowCount = Math.Clamp(rowCount, 1, MaxPageSize);

        string csl = CostQuery.Build(_tableName, since, before, rowCount, caller, channel);
        return ToEntries(await ReadRowsAsync(csl, _tableName, cancellationToken));
    }

    // Every call since the floor, up to CostQuery.WindowRowCeiling, for the analysis sections; the caller compares the count with the ceiling.
    public async Task<IReadOnlyList<CostEntry>> QueryWindowAsync(DateOnly since, CancellationToken cancellationToken = default)
        => ToEntries(await ReadRowsAsync(CostQuery.BuildWindow(_tableName, since), _tableName, cancellationToken));

    public async Task<IReadOnlyList<AzureCostRow>> QueryAzureCostsAsync(DateOnly since, CancellationToken cancellationToken = default)
    {
        var rows = await ReadRowsAsync(CostQuery.BuildAzureDaily(AzureCostsTableName, since), AzureCostsTableName, cancellationToken);

        return rows
            .Where(row => row.Time("UsageDate") != null)
            .Select(row => new AzureCostRow(
                row.Time("CapturedAt") ?? DateTimeOffset.MinValue,
                CostAnalysis.DayOf(row.Time("UsageDate")!.Value),
                row.Text("ResourceId") ?? string.Empty,
                row.Text("MeterSubCategory") ?? string.Empty,
                row.Money("Cost"),
                row.Text("Currency") ?? string.Empty))
            .ToList();
    }

    public async Task<IReadOnlyList<AnthropicCostRow>> QueryAnthropicCostsAsync(DateOnly since, CancellationToken cancellationToken = default)
    {
        var rows = await ReadRowsAsync(CostQuery.BuildAnthropicDaily(AnthropicCostsTableName, since), AnthropicCostsTableName, cancellationToken);

        return rows
            .Where(row => row.Time("UsageDate") != null)
            .Select(row => new AnthropicCostRow(
                row.Time("CapturedAt") ?? DateTimeOffset.MinValue,
                CostAnalysis.DayOf(row.Time("UsageDate")!.Value),
                row.Text("Description") ?? string.Empty,
                row.Text("Model") ?? string.Empty,
                row.Text("CostType") ?? string.Empty,
                row.Money("Cost"),
                row.Text("Currency") ?? string.Empty))
            .ToList();
    }

    public async Task<IReadOnlyList<CostTurn>> QueryTurnsAsync(DateOnly since, CancellationToken cancellationToken = default)
    {
        var rows = await ReadRowsAsync(CostQuery.BuildTurns(_transcriptsTableName, since), _transcriptsTableName, cancellationToken);

        return rows
            .Where(row => !string.IsNullOrWhiteSpace(row.Text("TurnId")))
            .Select(row => new CostTurn(
                row.Text("TurnId")!.Trim(),
                row.Time("Timestamp") ?? DateTimeOffset.MinValue,
                CostAnalysis.ChannelOf(row.Text("Channel"))))
            .ToList();
    }

    private static IReadOnlyList<CostEntry> ToEntries(IReadOnlyList<KustoRow> rows)
    {
        return rows.Select(row => new CostEntry(
            row.Time("Timestamp") ?? DateTimeOffset.MinValue,
            row.Text("Caller") ?? string.Empty,
            // Read legacy channel names through the current vocabulary so historical rows match the diagram.
            CostChannelVocabulary.Current(row.Text("Channel") ?? string.Empty),
            row.Text("Model") ?? string.Empty,
            row.Int("InputTokens"),
            row.Int("CacheWriteTokens"),
            row.Int("CacheReadTokens"),
            row.Int("OutputTokens"),
            // Missing historical values read as measured because every writer has always set this flag.
            row.Bool("Measured") ?? true,
            row.Text("CallId") ?? string.Empty,
            row.Text("TurnId") ?? string.Empty)).ToList();
    }

    // Query the whole rates table so each call is priced against the row that was effective when it ran.
    public async Task<CostRateTable> QueryRatesAsync(CancellationToken cancellationToken = default)
        => CostRateTable.FromRateRows(await ReadRowsAsync(CostQuery.BuildRates(_ratesTableName), _ratesTableName, cancellationToken));

    // KustoTable parses the response so this store cannot return rows from a disposed JsonDocument.
    // The table is passed with the query so a failure names the table that was read, which is what tells a missing table from a broken read.
    private async Task<IReadOnlyList<KustoRow>> ReadRowsAsync(string csl, string tableName, CancellationToken cancellationToken)
        => KustoTable.Read(await ExecuteQueryAsync(csl, tableName, cancellationToken));

    private async Task<string> ExecuteQueryAsync(string query, string tableName, CancellationToken cancellationToken)
    {
        string requestJson = JsonSerializer.Serialize(new { db = _databaseName, csl = query });

        using var response = await SendKustoRequestAsync(_queryEndpoint, requestJson, cancellationToken);
        string responseText = await response.Content.ReadAsStringAsync(cancellationToken);

        // Include the query so callers can distinguish failures the service reports with the same body.
        if (!response.IsSuccessStatusCode)
            throw new LogQueryException(
                _databaseName,
                tableName,
                (int)response.StatusCode,
                response.ReasonPhrase,
                responseText,
                query);

        return responseText;
    }

    private Task<HttpResponseMessage> SendKustoRequestAsync(Uri endpoint, string requestJson, CancellationToken cancellationToken)
        => KustoRequest.SendAsync(_httpClient, _credential, endpoint, requestJson, cancellationToken);

    // KustoTable centralizes the shared row reader so stores cannot drift on JsonDocument lifetime handling.
}

// Write path for the Costs table, using KustoStore only for shared transport, auth and retry behavior.
// The write stays best effort: a failed cost row must not fail the call it was recording.
public sealed class DataExplorerCostSink(KustoStore transport, string table)
{
    public async Task<bool> WriteAsync(IReadOnlyList<CostEntry> entries, CancellationToken cancellationToken = default)
    {
        if (entries.Count == 0)
            return true;

        // Batch rows into one ingest command because the fixed per-command overhead dominates this path.
        string command = KustoRowRenderer.RenderCosts(entries, table);
        await transport.ExecuteCommandAsync(command, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public Task<bool> WriteAsync(CostEntry entry, CancellationToken cancellationToken = default)
        => WriteAsync([entry], cancellationToken);
}
