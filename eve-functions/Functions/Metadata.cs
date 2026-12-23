using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tool: get_words, a page of the words the four lexicons hold, searched, sorted and narrowed by part and lexicon; and MCP tool:
// list_locations, every location GeoNames holds nested continent, country, region, with how many names it holds of each level; and MCP tool:
// list_names, the names the asking person's turns say, for review.
public sealed class Metadata
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;

    public Metadata(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query)
        => _query = query ?? throw new ArgumentNullException(nameof(query));

    public async Task<JsonNode?> GetWordsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (query, edges, page) = LexiconWords.Ask(body);
        var words = _query(query, cancellationToken);
        bool withSources = body["sources"] is JsonValue flag && flag.TryGetValue(out bool asked) && asked;
        var sources = withSources ? _query(LexiconWords.SourcesQuery, cancellationToken) : null;
        var answer = LexiconWords.Answer(await words.ConfigureAwait(false), edges, page, LexiconWords.ChosenTags(body));
        if (sources is not null)
            answer["sources"] = LexiconWords.SourceCounts(await sources.ConfigureAwait(false));
        return answer;
    }

    public async Task<JsonNode?> ListLocationsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var locations = _query(GeoNamesLocations.EveryLocationQuery, cancellationToken);
        var levels = _query(GeoNamesLocations.LevelCountsQuery, cancellationToken);
        return GeoNamesLocations.Answer(await locations.ConfigureAwait(false), await levels.ConfigureAwait(false));
    }

    public async Task<JsonNode?> ListNamesAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string userId = body[NameAskingUser.UserIdField] is JsonValue user && user.TryGetValue(out string? id) ? id ?? string.Empty : string.Empty;
        if (userId.Length == 0)
            return new JsonObject { ["names"] = new JsonArray(), ["message"] = "No person was named by the gateway, so there are no transcripts to read names from." };
        return NameWords.Answer(await _query(NameWords.ListQuery(userId), cancellationToken).ConfigureAwait(false));
    }
}
