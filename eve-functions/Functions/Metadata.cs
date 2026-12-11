using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tool: get_words, a page of the words the four lexicons hold, searched, sorted and narrowed by part and lexicon; and MCP tool:
// list_locations, every location GeoNames holds nested continent, country, region, with how many names it holds of each level.
public sealed class Metadata
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;

    public Metadata(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query)
        => _query = query ?? throw new ArgumentNullException(nameof(query));

    public async Task<JsonNode?> GetWordsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (query, edges, page) = LexiconWords.Ask(body);
        return LexiconWords.Answer(await _query(query, cancellationToken).ConfigureAwait(false), edges, page);
    }

    public async Task<JsonNode?> ListLocationsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var locations = _query(GeoNamesLocations.EveryLocationQuery, cancellationToken);
        var levels = _query(GeoNamesLocations.LevelCountsQuery, cancellationToken);
        return GeoNamesLocations.Answer(await locations.ConfigureAwait(false), await levels.ConfigureAwait(false));
    }
}
