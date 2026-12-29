using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// A word's latest exclusion row, the one that stands: out of the graph, or brought back.
public sealed record ExcludedWord(string Word, bool Excluded, string By, string Because, DateTimeOffset At);

// A word proposed for the list from the build's own lexicons, and why; the owner excludes it or
// leaves it.
public sealed record ProposedExclusion(string Word, string Because);

// The stop list: words that never become a node or an edge, whatever the lexicons say, found as they come and kept apart from the
// lexicons so a reload never touches them. decision-excluded-words-are-a-stop-list-found-as-they-come
public static class ExcludedWordsTable
{
    public const string GetFunctionName = "get_excluded_words";
    public const string SetFunctionName = "set_excluded_words";

    // get_excluded_words' answer: the words that stand excluded, who and why, and the proposals not yet on the list.
    public static JsonObject Answer(IReadOnlyList<ExcludedWord> standing, IReadOnlyList<ProposedExclusion> found)
        => new()
        {
            ["excluded"] = new JsonArray(standing.Select(word => (JsonNode?)new JsonObject
            {
                ["word"] = word.Word, ["by"] = word.By, ["because"] = word.Because, ["at"] = word.At.ToUniversalTime().ToString("O"),
            }).ToArray()),
            ["proposed"] = new JsonArray(Remaining(standing, found).Select(proposal => (JsonNode?)new JsonObject
            {
                ["word"] = proposal.Word, ["because"] = proposal.Because,
            }).ToArray()),
        };

    // set_excluded_words' rows: each word given, excluded or brought back, its reason the proposal's when one is not given; refused when no word is.
    public static (IReadOnlyList<ExcludedWord>? Rows, string? Refusal) Change(JsonObject body, IReadOnlyList<ProposedExclusion> found, string by, DateTimeOffset now)
    {
        bool excluded = body["excluded"] is not JsonValue flag || !flag.TryGetValue(out bool given) || given;
        string? because = body["because"] is JsonValue reason && reason.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
        var words = (body["words"] as JsonArray ?? [])
            .Select(word => word is JsonValue value && value.TryGetValue(out string? one) ? Key(one) : string.Empty)
            .Where(word => word.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        if (words.Length == 0)
            return (null, "No word was given: words is a list of the words to exclude or bring back.");
        var reasons = All(found).ToDictionary(proposal => Key(proposal.Word), proposal => proposal.Because, StringComparer.Ordinal);
        return (words.Select(word => new ExcludedWord(word, excluded, by,
            because ?? (excluded ? reasons.GetValueOrDefault(word, "found on Exclusions") : "brought back"), now)).ToArray(), null);
    }

    // Kept lowercased, as Nodes keeps words, so "Aaaagh" and "aaaagh" are one exclusion.
    public static string Key(string word) => (word ?? string.Empty).Trim().ToLowerInvariant();

    // The one read of the stop list, so fnParse, parse_nouns and get_excluded_words cannot disagree on which word stands excluded.
    public const string StandingFunction = "parse_excluded_words";

    // Each word's latest row, only those that stand excluded; fuzzy, so a database whose table is not yet made reads as an empty list.
    public static readonly string StandingBody =
        $"union isfuzzy=true {EveTables.ExcludedWords}, (datatable(Word: string, Excluded: bool, ExcludedBy: string, ExcludedBecause: string, ExcludedAt: datetime)[])\n" +
        "| summarize arg_max(ExcludedAt, Excluded, ExcludedBy, ExcludedBecause) by Word\n" +
        "| where Excluded\n" +
        "| project Word, Excluded, ExcludedBy, ExcludedBecause, ExcludedAt";

    // Leaves an excluded word out where the graph is read, since its rows were written before it was excluded; nothing is deleted, so Include
    // brings it back whole.
    public static string LeaveOut(params string[] columns)
        => string.Concat(columns.Select(column => $"\n| where {column} !in (({StandingFunction}() | project Word))"));

    // An edge goes with either of its ends or its verb. A place's "in" is what holds it and never a verb said, so excluding the word keeps it.
    public static readonly string LeaveOutEdges = LeaveOut("SourceId", "TargetId") + $"\n| where Type == \"in\" or Type !in (({StandingFunction}() | project Word))";

    public static readonly string StandingQuery = $"{StandingFunction}()\n| order by ExcludedAt desc";

    public static IReadOnlyList<ExcludedWord> Read(IReadOnlyList<KustoRow> rows)
        => (rows ?? []).Select(row => new ExcludedWord(row.Text("Word") ?? string.Empty, row.Bool("Excluded") ?? true, row.Text("ExcludedBy") ?? string.Empty,
            row.Text("ExcludedBecause") ?? string.Empty, DateTimeOffset.TryParse(row.Text("ExcludedAt"), out var at) ? at : DateTimeOffset.MinValue)).ToArray();

    // Rows appended, never updated: bringing a word back is a later row with Excluded false.
    public static string AppendCommand(IEnumerable<ExcludedWord> rows)
        => $".set-or-append {EveTables.ExcludedWords} <|\n" +
           "datatable(Word: string, Excluded: bool, ExcludedBy: string, ExcludedBecause: string, ExcludedAt: datetime)\n[\n" +
           string.Join(",\n", rows.Select(row =>
               $"\t{KustoText.Quote(Key(row.Word))}, {(row.Excluded ? "true" : "false")}, {KustoText.Quote(row.By)}, " +
               $"{KustoText.Quote(row.Because.Trim())}, {KustoText.Time(row.At)}")) +
           "\n]";

    // The proposals not yet on the list, so one excluded drops out of the proposals.
    public static IReadOnlyList<ProposedExclusion> Remaining(IReadOnlyList<ExcludedWord> standing, IReadOnlyList<ProposedExclusion>? found = null)
    {
        var excluded = standing.Select(word => Key(word.Word)).ToHashSet(StringComparer.Ordinal);
        return All(found).Where(proposal => !excluded.Contains(Key(proposal.Word))).ToArray();
    }

    // The build's proposals, then those found in the lexicons, a word proposed twice kept with its first reason.
    public static IReadOnlyList<ProposedExclusion> All(IReadOnlyList<ProposedExclusion>? found = null)
        => Proposed.Concat(found ?? []).GroupBy(proposal => Key(proposal.Word), StringComparer.Ordinal).Select(group => group.First()).ToArray();

    // A word any lexicon calls both a noun and a determiner ("a", the vitamin) would be the nearest noun to a verb in "I bought a car" once
    // fnParse gives every part, so each is proposed.
    public const string NounAndDeterminer = "a determiner, which some lexicon also calls a noun";

    public static readonly string NounAndDeterminerQuery =
        $"{EveTables.Lexicon} | where Tag in (\"NOUN\", \"DET\") | summarize Parts = dcount(Tag) by Word | where Parts == 2 | project Word | order by Word asc";

    public static IReadOnlyList<ProposedExclusion> ReadNounAndDeterminer(IReadOnlyList<KustoRow> rows)
        => (rows ?? []).Select(row => Key(row.Text("Word") ?? string.Empty)).Where(word => word.Length > 0)
            .Select(word => new ProposedExclusion(word, NounAndDeterminer)).ToArray();

    private const string Letter = "a single letter";
    private const string Held = "a letter held three or more times: a shout, a stretch or a typo";
    private const string Numeral = "a Roman numeral";
    private const string Repeated = "baby talk repeated";
    private const string Grammar = "a word of grammar, which some lexicon calls a noun but is never a thing";

    // The closed classes: determiners, pronouns, prepositions and conjunctions, which Wiktionary and WordNet also list as nouns (a letter, a
    // name), so once any lexicon's noun is a node they would be nodes in every sentence. Helper verbs ("is", "has", "can") are left out, since
    // an edge is often one.
    private static readonly string[] GrammarWords =
    [
        "a", "an", "the", "this", "that", "these", "those", "some", "any", "each", "every", "no", "all", "both", "either", "neither", "such", "another",
        "i", "me", "my", "mine", "myself", "you", "your", "yours", "yourself", "he", "him", "his", "himself", "she", "her", "hers", "herself",
        "it", "its", "itself", "we", "our", "ours", "ourselves", "they", "them", "their", "theirs", "themselves", "who", "whom", "whose", "which", "what",
        "of", "in", "on", "at", "to", "for", "with", "by", "from", "about", "into", "over", "under", "after", "before", "between", "through",
        "during", "without", "within", "against", "among", "upon", "onto", "off", "out", "up", "down",
        "and", "or", "but", "nor", "so", "yet", "if", "because", "although", "though", "while", "whereas", "unless", "than", "as", "whether",
        "not", "very", "just", "there", "here", "then", "too", "also"
    ];

    // Found on 2026-11-19 in the treebank's and WordNet's lists, among words some lexicon calls a noun, name or verb, since only those could
    // reach the graph.
    public static readonly IReadOnlyList<ProposedExclusion> Proposed =
    [
        .. GrammarWords.Select(word => new ProposedExclusion(word, Grammar)),
        .. "bcdefghjklmnopqrstuvwxz".Select(letter => new ProposedExclusion(letter.ToString(), Letter)),
        new("earthhhhhhh", Held), new("breeeding", Held), new("chrisssake", Held), new("commment", Held), new("saaaaaam", Held),
        new("uppp", Held), new("usss", Held),
        new("viii", Numeral), new("xiii", Numeral), new("xviii", Numeral), new("xxiii", Numeral), new("xxviii", Numeral),
        new("lxxviii", Numeral), new("lxxx", Numeral),
        new("dada", Repeated), new("lolo", Repeated)
    ];
}
