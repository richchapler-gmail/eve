using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What the web interface's Operational page reads, a page at a time: the turns recorded for the person asking, the chunks recall reads with
// their tiers, the texts the embedding cache holds, and the graph's nodes with how many turns name each and what each links to.
public static class OperationalAnswer
{
    public const string GetTranscriptsFunctionName = "get_transcripts";
    public const string GetChunksFunctionName = "get_chunks";
    public const string GetCacheFunctionName = "get_cache";
    public const string GetGraphFunctionName = "get_graph";

    public static string Search(JsonObject body) => body["search"] is JsonValue value && value.TryGetValue(out string? text) ? text?.Trim() ?? string.Empty : string.Empty;
    public static int Page(JsonObject body) => body["page"] is JsonValue number && number.TryGetValue(out int given) ? Math.Max(given, 0) : 0;
    public static string Tier(JsonObject body)
        => body["tier"] is JsonValue value && value.TryGetValue(out string? text) && ChunkTiers.Choices.Contains(text) ? text! : ChunkTiers.Everyone;

    // The one column that says what a chunk is, given as it is shown.
    private const string KindColumn = "Kind";

    // A page's rows, one past the page read so More can be said without counting, each row the columns named, times as UTC text and lists as arrays.
    public static JsonObject Rows(IReadOnlyList<KustoRow> rows, int page, IReadOnlyList<string> columns, IReadOnlyList<string> times, IReadOnlyList<string>? lists = null)
    {
        var shown = rows.Take(Paging.RowsPerPage).Select(row =>
        {
            var item = new JsonObject();
            foreach (string column in columns)
                item[column] = lists?.Contains(column) == true ? new JsonArray(row.Strings(column).Select(text => (JsonNode?)JsonValue.Create(text)).ToArray())
                    : times.Contains(column) ? row.Time(column)?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                    : column == KindColumn ? ChunkKinds.Shown(row.Text(column)) : row.Text(column);
            return (JsonNode?)item;
        }).ToArray();
        return new JsonObject { ["rows"] = new JsonArray(shown), ["page"] = page, ["more"] = rows.Count > Paging.RowsPerPage };
    }

    public static string TranscriptsQuery(string userId, JsonObject body)
        => TranscriptPageQuery.Build(EveTables.Transcripts, Page(body) * Paging.RowsPerPage, Paging.RowsPerPage, Search(body), null, [userId]);

    public static readonly IReadOnlyList<string> TranscriptColumns = ["Timestamp", "Channel", "Prompt", "Response", "Confidence", "Model"];

    public static string ChunksQuery(JsonObject body, string userId) => ChunkTiers.PageQuery(Page(body) * Paging.RowsPerPage, Paging.RowsPerPage, Search(body), Tier(body), GraphDrawing.Text(body, "sort"), userId);

    public static readonly IReadOnlyList<string> ChunkColumns = ["Tier", "Who", "Kind", "Chunk", "SourceSilver", "SourceBronze", "SourceTurns", "FirstTurn", "LastTurn", "SourceKeys", "SourceSilverIds", "SourceTurnIds", "Reason", "Lasting"];

    public static readonly IReadOnlyList<string> ChunkListColumns = ["SourceKeys", "SourceSilverIds", "SourceTurnIds"];

    // The sources a press on a Chunks row asks for: its SourceKeys, SourceSilverIds and SourceTurnIds sent back as the row gave them.
    public static IReadOnlyList<string> Strings(JsonObject body, string field)
        => body[field] is JsonArray list ? list.Select(item => item is JsonValue value && value.TryGetValue(out string? text) ? text.Trim() : string.Empty).Where(text => text.Length > 0).ToList() : [];

    public static string CacheQuery(JsonObject body) => TextCache.NewestQuery(Page(body) * Paging.RowsPerPage, Paging.RowsPerPage, Search(body));

    public static readonly IReadOnlyList<string> CacheColumns = ["Text", "Created", "Dimensions", "Start"];

    // The graph's nodes, most named first, each with how many transcripts name it and when last; searched before it is paged.
    public static string NodesQuery(JsonObject body)
    {
        string search = Search(body);
        string filter = search.Length == 0 ? string.Empty : $" | where NodeId contains {KustoText.Quote(search)}";
        int skip = Page(body) * Paging.RowsPerPage;
        return $"{EveTables.Nodes}{filter}{ExcludedWordsTable.LeaveOut("NodeId")} | summarize Transcripts = dcount(TranscriptId), Last = max(Created) by NodeId | order by Transcripts desc, NodeId asc "
            + $"| serialize Row = row_number() | where Row > {skip.ToString(CultureInfo.InvariantCulture)} | take {(Paging.RowsPerPage + 1).ToString(CultureInfo.InvariantCulture)}";
    }

    public static readonly IReadOnlyList<string> NodeColumns = ["NodeId", "Transcripts", "Last"];

    // What one node links to and is linked from, each link once with how many transcripts say it.
    public static string? EdgesQuery(JsonObject body)
    {
        string? node = body["node"] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
        return node is null ? null
            : $"{EveTables.Edges} | where SourceId == {KustoText.Quote(node)} or TargetId == {KustoText.Quote(node)}{ExcludedWordsTable.LeaveOutEdges} "
              + "| summarize Transcripts = dcount(TranscriptId) by SourceId, Type, TargetId | order by Transcripts desc | take 200";
    }

    public static readonly IReadOnlyList<string> EdgeColumns = ["SourceId", "Type", "TargetId", "Transcripts"];
}
