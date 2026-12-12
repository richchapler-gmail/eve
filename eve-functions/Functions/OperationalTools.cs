using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tools: get_transcripts, the turns recorded for the person asking, a page at a time; get_chunks, the chunks recall reads with their tiers;
// get_cache, the texts the embedding cache holds; get_graph, the graph's nodes most named first, and one node's links when it is named.
public sealed class OperationalTools
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;

    public OperationalTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query)
        => _query = query ?? throw new ArgumentNullException(nameof(query));

    // Only the person asking's own turns, as the desktop shows only the person it acts as.
    public async Task<JsonNode?> GetTranscriptsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? userId = body[NameAskingUser.UserIdField] is JsonValue user && user.TryGetValue(out string? id) && !string.IsNullOrWhiteSpace(id) ? id : null;
        if (userId is null)
            return new JsonObject { ["message"] = "No person was named, so no turns are read." };
        return OperationalAnswer.Rows(await _query(OperationalAnswer.TranscriptsQuery(userId, body), cancellationToken).ConfigureAwait(false),
            OperationalAnswer.Page(body), OperationalAnswer.TranscriptColumns, ["Timestamp"]);
    }

    public async Task<JsonNode?> GetChunksAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var page = _query(OperationalAnswer.ChunksQuery(body), cancellationToken);
        var counts = _query(ChunkTiers.CountQuery, cancellationToken);
        var answer = OperationalAnswer.Rows(await page.ConfigureAwait(false), OperationalAnswer.Page(body), OperationalAnswer.ChunkColumns, ["LastTurn"]);
        var tiers = new JsonObject();
        foreach (var row in await counts.ConfigureAwait(false))
            tiers[row.Text("Tier") ?? string.Empty] = row.Int("Chunks");
        answer["tiers"] = tiers;
        return answer;
    }

    public async Task<JsonNode?> GetCacheAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var page = _query(OperationalAnswer.CacheQuery(body), cancellationToken);
        var summary = _query(TextCache.SummaryQuery, cancellationToken);
        var answer = OperationalAnswer.Rows(await page.ConfigureAwait(false), OperationalAnswer.Page(body), OperationalAnswer.CacheColumns, ["Created"]);
        foreach (var row in await summary.ConfigureAwait(false))
        {
            answer["texts"] = row.Int("Texts");
            answer["newest"] = row.Time("Newest")?.ToUniversalTime().ToString("O");
        }
        return answer;
    }

    public async Task<JsonNode?> GetGraphAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var answer = OperationalAnswer.Rows(await _query(OperationalAnswer.NodesQuery(body), cancellationToken).ConfigureAwait(false),
            OperationalAnswer.Page(body), OperationalAnswer.NodeColumns, ["Last"]);
        string? edges = OperationalAnswer.EdgesQuery(body);
        if (edges is not null)
            answer["edges"] = OperationalAnswer.Rows(await _query(edges, cancellationToken).ConfigureAwait(false), 0, OperationalAnswer.EdgeColumns, [])["rows"]!.DeepClone();
        return answer;
    }
}
