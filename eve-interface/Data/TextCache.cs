using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// The embedding cache: one vector for each text, prompts and words alike, held in EntityVectors, so a text asked again is not embedded again.
// It has no model column; a changed embedding model means emptying it by hand. eve-documentation/DECISIONS.md#decision-one-embedding-cache-for-every-text
public static class TextCache
{
    // The Data Explorer function check_cache, the one read of the cache, by the function app and the Cache page alike.
    public const string CheckFunction = "check_cache";

    // check_cache's body: each text's newest vector; a text the cache does not hold has no row.
    public static string CheckBody { get; } =
        $"{EveTables.EntityVectors} | where Entity in (texts) and array_length(Embedding) == {EmbeddingSize.Dimensions} | summarize arg_max(Created, Embedding) by Entity | project Text = Entity, Embedding";

    public static string CheckQuery(IEnumerable<string> texts)
        => $"{CheckFunction}(dynamic([{string.Join(", ", texts.Distinct(System.StringComparer.Ordinal).Select(KustoText.Quote))}]))";

    // What the Cache page shows: how many texts it holds and when the newest arrived, then the newest texts themselves.
    public const string SummaryQuery = EveTables.EntityVectors + " | summarize Texts = dcount(Entity), Newest = max(Created)";

    // One page of the newest texts, searched before it is paged; one row past the page is read so Older knows whether there is more.
    public static string NewestQuery(int skip, int count, string? search = null)
    {
        string filter = string.IsNullOrWhiteSpace(search) ? string.Empty : $" | where Entity contains {KustoText.Quote(search.Trim())}";
        return $"{EveTables.EntityVectors} | summarize arg_max(Created, *) by Entity{filter} | order by Created desc, Entity asc | serialize RowNumber = row_number() "
           + $"| where RowNumber > {System.Math.Max(0, skip)} | take {System.Math.Max(1, count) + 1} | project Text = Entity, Created, Dimensions = array_length(Embedding), "
           + "Start = strcat(round(todouble(Embedding[0]), 4), \" | \", round(todouble(Embedding[1]), 4), \" | \", round(todouble(Embedding[2]), 4))";
    }

    // check_cache's rows as each text's vector, read the same way by the function app and the Cache page's Test box.
    public static Dictionary<string, List<double>> ReadVectors(IEnumerable<JsonObject> rows)
    {
        var found = new Dictionary<string, List<double>>(System.StringComparer.Ordinal);
        foreach (var row in rows)
            if (row["Text"] is JsonValue textValue && textValue.TryGetValue(out string? text) && !string.IsNullOrEmpty(text) && row["Embedding"] is JsonArray { Count: > 0 } vector)
                found[text] = vector.Select(value => value is JsonValue number && number.TryGetValue(out double read) ? read : 0d).ToList();
        return found;
    }

    // A vector as the cache page and enrich_prompt show it: its size and its first few numbers, never all 3,072.
    public static string Shown(IReadOnlyList<double> vector, int first = 3)
        => vector.Count == 0
            ? string.Empty
            : $"{vector.Count} dims: {string.Join(" | ", vector.Take(first).Select(value => value.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)))}{(vector.Count > first ? " …" : string.Empty)}";
}
