using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// read_logs, Eve MCP's tool for what eve wrote to Logs: the same query the Logs page runs, every value through LogQuery's quoting and never spliced in. It
// answers whoever Eve MCP admits, Eve Users, the owner's accounts alone today:
// decision-read-logs-reads-what-the-logs-page-reads
public sealed class ReadLogs
{
    public const int DefaultMinutes = 60;
    public const int MaxMinutes = 7 * 24 * 60;
    public const int DefaultLimit = 100;
    public const int MaxLimit = 1000;
    private static readonly TimeSpan KustoTimeout = TimeSpan.FromSeconds(60);

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<JsonObject>>> _queryRows;
    private readonly Func<DateTimeOffset> _now;

    public ReadLogs(Func<string, CancellationToken, Task<IReadOnlyList<JsonObject>>> queryRows, Func<DateTimeOffset>? now = null)
    {
        _queryRows = queryRows ?? throw new ArgumentNullException(nameof(queryRows));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public static ReadLogs Over(NonRetryingKustoClient kusto) => new(async (query, cancellationToken) =>
    {
        var reply = await kusto.QueryV2Async(query, KustoTimeout, cancellationToken).ConfigureAwait(false);
        if (!reply.IsSuccess)
            throw new InvalidOperationException($"Azure Data Explorer answered {reply.Status}.");
        return KustoTable.ReadObjects(reply.Finished().Text);
    });

    // The Logs page's query for the last `minutes`, one Type and one Level when named, at most `limit` rows, newest first.
    public static string Query(JsonObject body, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(body);
        int minutes = Clamp(body["minutes"], DefaultMinutes, MaxMinutes);
        int limit = Clamp(body["limit"], DefaultLimit, MaxLimit);
        return LogQuery.Build(EveTables.Logs, Named(body["type"]), before: null, limit, Named(body["level"]), since: now.AddMinutes(-minutes), search: Named(body["search"]), onlyTypes: AgentAccess.LogTypesFor(body));
    }

    public async Task<JsonNode?> ReadAsync(JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var rows = await _queryRows(Query(body, _now()), cancellationToken).ConfigureAwait(false);
        return JsonValue.Create(Text(rows, Named(body["search"]), body["detail"] is JsonValue asked && asked.TryGetValue(out bool withDetail) && withDetail));
    }

    // MCP tool: get_logs, a page of Logs as the Logs page draws it, repeats collapsed and each row's detail formatted; an admin's alone.
    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        return LogsPage.Answer(await _queryRows(LogsPage.Query(body, _now(), AgentAccess.LogTypesFor(body)), cancellationToken).ConfigureAwait(false));
    }

    // One line a row, newest first: when, Type, Level, From and the message, with its detail beneath when asked; a search keeps the rows holding it.
    public static string Text(IReadOnlyList<JsonObject> rows, string? search, bool detail)
    {
        var kept = rows.Where(row => search is null
            || JsonKinds.PythonText(row["Message"]).Contains(search, StringComparison.OrdinalIgnoreCase)
            || JsonKinds.PythonText(row["Detail"]).Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        var lines = new List<string> { LogDetail.Plural(kept.Count, "log row") + ", newest first" };
        foreach (var row in kept)
        {
            lines.Add(string.Join(" · ", new[] { "Timestamp", "Type", "Level", "Source", "Message" }.Select(column => JsonKinds.PythonText(row[column]).Trim())));
            if (detail && JsonKinds.PythonText(row["Detail"]).Trim() is { Length: > 0 } text)
                lines.Add("  " + text.Replace("\n", "\n  ", StringComparison.Ordinal));
        }
        return string.Join("\n", lines);
    }

    private static string? Named(JsonNode? value) => JsonKinds.StringOrNull(value) is { } text && text.Trim().Length > 0 && text.Trim() != LogTypes.FilterAll ? text.Trim() : null;

    private static int Clamp(JsonNode? value, int fallback, int max)
        => value is JsonValue number && number.TryGetValue(out int read) && read > 0 ? Math.Min(read, max) : fallback;
}
