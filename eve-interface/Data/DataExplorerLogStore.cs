using System;
using System.Collections.Generic;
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
using maas.Diagnostics;

namespace maas.Data;

// Read path for the one Logs table, filterable by Type: eve-documentation/DECISIONS.md#decision-logs-is-one-table-typed-by-a-row-value.
// Writes go through the records Event Hub; this only queries.
public sealed class DataExplorerLogStore
{
    private static readonly HttpClient _httpClient = new();

    // MaxPageSize caps a single request so it cannot become a table scan; paging with the cursor still walks back
    // as far as the reader wants.
    public const int DefaultPageSize = Paging.RowsPerPage;
    public const int MaxPageSize = 1000;

    private readonly Uri _queryEndpoint;
    private readonly string _databaseName;
    private readonly string _tableName;
    private readonly TokenCredential _credential;

    public DataExplorerLogStore(string queryUri, string databaseName, string tableName, TokenCredential credential)
    {
        var baseUri = new Uri(queryUri.TrimEnd('/') + "/");
        _queryEndpoint = new Uri(baseUri, "v2/rest/query");
        _databaseName = databaseName;
        _tableName = tableName;

        // Wrapped here rather than by the caller, so the token fetch cost in the send path does not depend on the credential passed in.
        _credential = CachingTokenCredential.Wrap(credential);
    }

    // There is no conversation scope: a pipeline row's ConversationId is provenance, not session, and this tab is the system's log, so it shows the system's rows.
    public async Task<IReadOnlyList<LogEntry>> QueryRecentAsync(
        int rowCount = DefaultPageSize,
        string? type = null,
        DateTimeOffset? before = null,
        CancellationToken cancellationToken = default,
        string? levelFilter = null,
        DateTimeOffset? after = null,
        DateTimeOffset? since = null)
    {
        rowCount = Math.Clamp(rowCount, 1, MaxPageSize);

        // The text is built in LogQuery, a pure function that can be asserted, because this class holds an HttpClient and cannot be linked into tests.
        // The paging cursor is a Timestamp rather than an offset, so rows arriving at the newest end cannot repeat on a later page; the read is newest first.
        string csl = LogQuery.Build(_tableName, type, before, rowCount, levelFilter, after, since);

        var entries = ReadEntries(await ExecuteQueryAsync(csl, cancellationToken));

        // A catch-up read was ordered ascending so it could not skip rows; every caller is promised newest first.
        if (after is not null)
            entries.Reverse();

        return entries;
    }

    public string DatabaseName => _databaseName;

    private static List<LogEntry> ReadEntries(string responseText)
    {
        var entries = new List<LogEntry>();
        foreach (var row in KustoTable.Read(responseText))
        {
            DateTimeOffset timestamp = row.Time("Timestamp") ?? DateTimeOffset.MinValue;
            string logId = row.Text("LogId") ?? Guid.NewGuid().ToString("N");
            string level = row.Text("Level") ?? "INFO";
            string message = row.Text("Message") ?? string.Empty;
            // Translated on the way out, so nothing above this line has to know the row is old.
            string rowType = LogVocabulary.Current(row.Text("Type") ?? LogTypes.App);
            string activity = LogVocabulary.Current(row.Text("Activity") ?? string.Empty);
            string outcome = row.Text("Outcome") ?? string.Empty;
            // Mapped on read like Type: rows written before the rename keep their words and nothing rewrites them.
            string channel = CostChannelVocabulary.Current(row.Text("Channel") ?? string.Empty);
            string turnId = row.Text("TurnId") ?? string.Empty;
            // Kept as the raw JSON it arrives as. Formatting is a rendering decision and belongs at the
            // screen, not here, and a row whose Detail could not be parsed is still worth showing verbatim.
            string detail = row.Raw("Detail");
            string source = row.Text("Source") ?? string.Empty;
            entries.Add(new LogEntry(timestamp, logId, level, message, rowType, activity, outcome, channel, turnId, detail, source));
        }

        return entries;
    }

    private async Task<string> ExecuteQueryAsync(string query, CancellationToken cancellationToken)
    {
        string requestJson = JsonSerializer.Serialize(new
        {
            db = _databaseName,
            csl = query
        });

        using var response = await SendKustoRequestAsync(_queryEndpoint, requestJson, cancellationToken);
        string responseText = await response.Content.ReadAsStringAsync(cancellationToken);

        // The query goes in the message because the service's 400 body is identical for an unknown table, an unknown column and a syntax error.
        // Naming the database, table and text is the only way the caller can diagnose it; typed so the tab can show ShortReason.
        if (!response.IsSuccessStatusCode)
            throw new LogQueryException(
                _databaseName,
                _tableName,
                (int)response.StatusCode,
                response.ReasonPhrase,
                responseText,
                query);

        return responseText;
    }

    private Task<HttpResponseMessage> SendKustoRequestAsync(Uri endpoint, string requestJson, CancellationToken cancellationToken)
        => KustoRequest.SendAsync(_httpClient, _credential, endpoint, requestJson, cancellationToken);
}
