using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// What every lexicon's converter makes: a row per word and type, the word lowercased, counted. Each converter only reads its own source's format.
// eve-documentation/DECISIONS.md#decision-a-lexicon-keeps-everything-its-source-gives
public static class LexiconRows
{
    public static IReadOnlyList<PosTagEntry> Count(IEnumerable<(string Word, string Tag, int By)> found)
        => found.GroupBy(each => (Word: each.Word.ToLowerInvariant(), each.Tag))
            .Select(group => new PosTagEntry(group.Key.Word, group.Key.Tag, group.Sum(each => (long)each.By)))
            .OrderBy(row => row.Word, StringComparer.Ordinal).ThenBy(row => row.Tag, StringComparer.Ordinal)
            .ToArray();

    // Order does not matter: the same rows are the same list.
    public static bool Same(IReadOnlyList<PosTagEntry> converted, IReadOnlyList<PosTagEntry> embedded)
        => converted.Count == embedded.Count && converted.ToHashSet().SetEquals(embedded);

    // A list in the embedded files' own form, so a converted release can replace the one the build carries.
    public static string ToJson(string source, string sourceUrl, string license, string tagset, IReadOnlyList<PosTagEntry> rows)
        => System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["source"] = source, ["sourceUrl"] = sourceUrl, ["license"] = license, ["tagset"] = tagset,
            ["rows"] = rows.Select(row => new object[] { row.Word, row.Tag, row.Count }).ToArray()
        });
}
