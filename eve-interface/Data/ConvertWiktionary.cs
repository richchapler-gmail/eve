using System;
using System.Collections.Generic;
using System.Text.Json;

namespace maas.Data;

// Wiktextract's dump, one page per line in every language: each English page's word and type, counted by its senses, the type as the standard
// one where there is one and as Wiktextract names it where there is not.
public static class ConvertWiktionary
{
    private static readonly IReadOnlyDictionary<string, string> Types = new Dictionary<string, string>
    {
        ["noun"] = "NOUN", ["verb"] = "VERB", ["adj"] = "ADJ", ["adv"] = "ADV", ["name"] = "PROPN", ["pron"] = "PRON",
        ["det"] = "DET", ["article"] = "DET", ["prep"] = "ADP", ["postp"] = "ADP", ["conj"] = "CCONJ", ["intj"] = "INTJ",
        ["num"] = "NUM", ["particle"] = "PART"
    };

    public static IReadOnlyList<PosTagEntry> Rows(IEnumerable<string> lines) => LexiconRows.Count(Read(lines));

    private static IEnumerable<(string, string, int)> Read(IEnumerable<string> lines)
    {
        foreach (string line in lines)
        {
            // Most lines are other languages; the cheap test first, the parse only for English.
            if (!line.Contains("\"lang_code\": \"en\"", StringComparison.Ordinal) && !line.Contains("\"lang_code\":\"en\"", StringComparison.Ordinal))
                continue;
            using var page = JsonDocument.Parse(line);
            var root = page.RootElement;
            if (root.TryGetProperty("lang_code", out var lang) && lang.GetString() == "en"
                && root.TryGetProperty("word", out var word) && word.GetString() is { Length: > 0 } text
                && root.TryGetProperty("pos", out var pos) && pos.GetString() is { Length: > 0 } type)
                yield return (text, Types.GetValueOrDefault(type, type),
                    root.TryGetProperty("senses", out var senses) && senses.ValueKind == JsonValueKind.Array ? Math.Max(senses.GetArrayLength(), 1) : 1);
        }
    }
}
