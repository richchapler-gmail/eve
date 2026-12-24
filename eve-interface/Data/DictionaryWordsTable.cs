using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One word of a person's own dictionary, or one taken out of it when Kept is false.
public sealed record DictionaryWord(string Word, bool Kept, DateTimeOffset At);

// Each person's own dictionary: words correct_prompt leaves as they are typed, added by that person and nobody else, a row a change, the newest in
// force. decision-a-persons-own-words-are-never-corrected
public static class DictionaryWordsTable
{
    public const string GetFunctionName = "get_dictionary_words";
    public const string SetFunctionName = "set_dictionary_words";
    public const int MostCharacters = 60;
    public const int MostAtOnce = 100;

    // Kept lowercased, so a word is one word however it is typed.
    public static string Key(string? word) => (word ?? string.Empty).Trim().ToLowerInvariant();

    // The words in force for one person; fuzzy, so a database whose table is not yet made reads as an empty dictionary.
    public static string StandingQuery(string userId)
        => $"union isfuzzy=true {EveTables.DictionaryWords}, (datatable(UserId: string, Word: string, Kept: bool, SavedAt: datetime)[])"
            + $" | where UserId == {KustoText.Quote(userId)} | summarize arg_max(SavedAt, Kept) by Word | where Kept";

    public static IReadOnlyList<DictionaryWord> Read(IReadOnlyList<KustoRow> rows)
        => (rows ?? []).Where(row => !string.IsNullOrEmpty(row.Text("Word")))
            .Select(row => new DictionaryWord(row.Text("Word")!, true, row.Time("SavedAt") ?? DateTimeOffset.MinValue)).ToArray();

    // set_dictionary_words' rows: each word given, added or taken out; refused when there is none, or when one is several words, since only a word is corrected.
    public static (IReadOnlyList<DictionaryWord>? Rows, string? Refusal) Change(JsonObject body, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(body);
        bool kept = body["kept"] is not JsonValue flag || !flag.TryGetValue(out bool given) || given;
        var words = (body["words"] as JsonArray ?? []).Select(word => word is JsonValue value && value.TryGetValue(out string? one) ? Key(one) : string.Empty)
            .Where(word => word.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        if (words.Length == 0)
            return (null, "No word was given.");
        if (words.Length > MostAtOnce)
            return (null, $"Not saved: at most {MostAtOnce} words at once.");
        if (words.FirstOrDefault(word => word.Any(char.IsWhiteSpace) || word.Length > MostCharacters) is { } wrong)
            return (null, $"Not saved: \"{wrong}\" is not one word of at most {MostCharacters} characters.");
        return (words.Select(word => new DictionaryWord(word, kept, now)).ToArray(), null);
    }

    // Column order is the table's, because .set-or-append matches positionally.
    public static string AppendCommand(string userId, IReadOnlyList<DictionaryWord> rows)
        => $".set-or-append {EveTables.DictionaryWords} <|\n"
            + "datatable(UserId: string, Word: string, Kept: bool, SavedAt: datetime)\n[\n"
            + string.Join(",\n", rows.Select(row => $"\t{KustoText.Quote(userId)}, {KustoText.Quote(row.Word)}, {(row.Kept ? "true" : "false")}, {KustoText.Time(row.At)}"))
            + "\n]";

    public static JsonObject Answer(IReadOnlyList<DictionaryWord> standing)
        => new()
        {
            ["words"] = new JsonArray(standing.OrderBy(word => word.Word, StringComparer.Ordinal)
                .Select(word => (JsonNode?)new JsonObject { ["word"] = word.Word, ["at"] = word.At.ToUniversalTime().ToString("O") }).ToArray()),
        };
}
