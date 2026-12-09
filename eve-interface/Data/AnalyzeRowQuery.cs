using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace maas.Data;

// One Analyze question, the KQL emission that answers it, and the step names that KQL reads.
// The emission ends at the five shared columns; ranking is left to the shared Tail so no row ranks differently by wording.
public sealed record AnalyzeRowEmission(string Question, string Emission, params string[] Reads)
{
    // A query written out in full rather than assembled from steps, because no step feeds it; Build substitutes
    // only the sentence and version. Null on every assembled row.
    public string? Whole { get; init; }

    // How that row's result becomes findings, when the result is not the five columns every
    // assembled row projects. Null on every assembled row.
    public Func<IReadOnlyList<KustoRow>, string, TimeSpan, IReadOnlyList<AnalyzeFinding>>? Read { get; init; }
}

public static class AnalyzeRowQuery
{
    // Analyze's own order, which is the map's order. A reader lays the Analyze table beside the
    // queries and follows it down.
    public static readonly IReadOnlyList<AnalyzeRowEmission> Rows =
    [
        // The share of the sentence's words that carry substance, higher is better on a 0-100% scale.
        // The only filtering row: its score alone decides whether the graph is searched.
        new("substance", string.Empty)
        {
            Whole = SubstanceQuery,
            Read = ReadSubstance,
        },

        // The phrases `my` and `our` claim; it scores and filters nothing, and what becomes of a phrase
        // is a lookup in Enrich and a line in the packed prompt.
        new("personal possessive", string.Empty)
        {
            Whole = PersonalPossessiveQuery,
            Read = ReadPersonalPossessive
        },

        // Two techniques for who the sentence is about, unioned in one query rather than two rows
        // that whoever read them would have to reconcile.
        new("who", """
| extend _speaker = pack_array(pack("f", iff(has_first, "the speaker", ""), "h", strcat("set_intersect (", strcat_array(set_intersect(toks, firstperson), " "), ")"), "sc", 1.0, "m", set_intersect(toks, firstperson)))
| extend _bags = array_concat(_speaker, whobags)
| mv-expand _it = _bags to typeof(dynamic)
| project Question = "who", Finding = tostring(_it["f"]), How = tostring(_it["h"]), Score = toreal(_it["sc"]), Matched = _it["m"]
""", "has_first", "toks", "firstperson", "whobags"),

        new("who, spelling", """
| mv-expand _it = spellbags to typeof(dynamic)
| project Question = "who, spelling", Finding = tostring(_it["f"]), How = tostring(_it["h"]), Score = toreal(_it["sc"]), Matched = _it["m"]
""", "spellbags"),

        new("what, words", """
| project Question = "what, words", Finding = strcat_array(picked, ", "), How = strcat("extract_all, set_difference, mv-apply make_list_if, array_slice (", array_length(core), " of ", array_length(toks), ")"), Score = round(min_of(toreal(1), toreal(array_length(core)) / max_of(toreal(array_length(toks)), toreal(1)) + 0.2), 3), Matched = picked
""", "picked", "core", "toks"),

        new("what, phrases", """
| project Question = "what, phrases", Finding = strcat_array(phrases, ", "), How = strcat("mv-apply with_itemindex, make_list_if, array_slice (", array_length(phrases), ")"), Score = round(min_of(toreal(1), 0.4 + 0.15 * toreal(array_length(phrases))), 3), Matched = phrases
""", "phrases"),

        new("identifiers", """
| extend _items = array_concat(codes, numbered)
| mv-expand _it = _items to typeof(string)
| extend _iscode = _it matches regex @"^[A-Za-z]{2,}\d"
| project Question = "identifiers", Finding = _it, How = iff(_iscode, "extract_all, matches regex (letters then digits)", "extract_all (counted noun then digits)"), Score = iff(_iscode, 0.9, 0.7), Matched = pack_array(_it)
""", "codes", "numbered"),

        new("when, said", """
| project Question = "when, said", Finding = format_datetime(said_local, "yyyy-MM-dd HH:mm"), How = strcat("datetime_utc_to_local, format_datetime (", timeZone, ")"), Score = 1.0, Matched = pack_array(timeZone)
""", "said_local"),

        new("when, happens", """
| project Question = "when, happens", Finding = iff(isnull(when_happens), "", strcat(tostring(weekabbr[tolong(dayofweek(when_happens) / 1d)]), " ", format_datetime(when_happens, "yyyy-MM-dd HH:mm"))), How = strcat("datetime_add, startofday, startofyear, dayofweek, case (", when_phrase, iff(past_date_bias, ", past-biased", ""), iff(isnotnull(bare), ", nearest year", ""), ")"), Score = case(time_markers > 1, 0.6, isnotnull(bare), 1.0, daytgt >= 0, 0.9, isnotnull(fwd_v) or isnotnull(ago_v), 0.9, 0.8), Matched = set_difference(pack_array(when_phrase), dynamic([""]))
""", "when_happens", "weekabbr", "when_phrase", "past_date_bias", "bare", "time_markers", "daytgt", "fwd_v", "ago_v"),

        new("where", """
| mv-expand _it = placenames to typeof(string)
| project Question = "where", Finding = _it, How = strcat("extract_all, make_set_if, array_index_of (", strcat_array(placenames, " "), ")"), Score = 0.8, Matched = pack_array(_it)
""", "placenames"),

        new("contradiction", """
| extend _items = pack_array(iff(daymismatch, strcat("it says ", dayword, " but ", format_datetime(when_happens, "yyyy-MM-dd"), " is a ", resolved_dayname), ""), iff(tense_clash and delta > 0, "a past-tense verb with a date in the future", ""), iff(tense_clash and delta < 0, "a future marker with a date in the past", ""), iff(time_markers > 1, strcat(time_markers, " separate time expressions that do not have to agree"), ""))
| mv-expand _it = _items to typeof(string)
| project Question = "contradiction", Finding = _it, How = "dayofweek, format_datetime, case", Score = case(_it startswith "it says", 1.0, _it startswith "a past", 0.7, _it startswith "a future", 0.7, 0.5), Matched = pack_array(_it)
""", "daymismatch", "dayword", "when_happens", "resolved_dayname", "tense_clash", "delta", "time_markers")
    ];

    private static readonly Dictionary<string, AnalyzeRowEmission> ByQuestion =
        Rows.ToDictionary(row => row.Question, StringComparer.OrdinalIgnoreCase);

    public static AnalyzeRowEmission? For(string question)
        => ByQuestion.TryGetValue(question, out var row) ? row : null;

    // Where the sentence goes in a query written out in full. A marker rather than an interpolation,
    // so the declared text reads as KQL and a reader can see the shape of what will run.
    public const string SentenceMarker = "{sentence}";

    // The query joins to the entries of the exact version the turn ran with, so a query copied off the
    // screen later still returns the score shown even after the heuristic is saved again.
    public const string VersionMarker = "{version}";

    // The whole query as it runs, so pasting it into Data Explorer returns what the screen shows; entries are joined
    // from HeuristicEntries, never typed here. eve-documentation/DECISIONS.md#decision-the-substance-query-scores-phrases-first-through-leftouter-joins
    public const string SubstanceQuery = """
let heuristic = "substance";
let version = {version};
let entries = HeuristicEntries
| where Id == heuristic and Timestamp == version
| extend normalized = strcat_array(extract_all(@"([a-z0-9]+)", tolower(Entry)), " ")
| where isnotempty(normalized);
let phrases = entries | where Kind == "phrase" | distinct normalized;
let words = entries | where Kind == "word" | distinct normalized;
let threshold = toscalar(Heuristics | where Id == heuristic and Timestamp == version | project Threshold);
let spoken = extract_all(@"([a-z0-9]+)", tolower({sentence}));
let padded = strcat(" ", strcat_array(spoken, " "), " ");
let matched = phrases | where padded contains strcat(" ", normalized, " ") | project phrase = normalized;
let claimed = matched | mv-expand word = split(phrase, " ") to typeof(string) | distinct word, phrase;
print spoken = spoken
| mv-expand with_itemindex = position word = spoken to typeof(string)
| join kind=leftouter claimed on word
| join kind=leftouter (words | project word = normalized, single = normalized) on word
| extend WordScore = iff(isnotempty(phrase) or isnotempty(single), 0, 1)
| order by position asc
| summarize Words = make_list(strcat(word, ":", WordScore, iff(isnotempty(phrase), strcat(" via '", phrase, "'"), ""))),
            Phrases = make_set_if(phrase, isnotempty(phrase)),
            Score = round(100.0 * avg(todouble(WordScore))),
            Threshold = take_any(threshold)
""";

    // The words with their 0 or 1, and the phrase that zeroed a word, travel as How and Matched because
    // they are what makes the percent arguable.
    private static IReadOnlyList<AnalyzeFinding> ReadSubstance(
        IReadOnlyList<KustoRow> rows,
        string query,
        TimeSpan took)
    {
        if (rows.Count == 0)
            return [];

        var row = rows[0];

        double score = AnalyzeQuery.ReadScore(row.Text("Score"));
        var words = AnalyzeQuery.ReadArray(row.Text("Words"));
        var phrases = AnalyzeQuery.ReadArray(row.Text("Phrases"));

        string how = phrases.Count == 0
            ? $"extract_all, mv-expand, join on HeuristicEntries, avg ({string.Join(" ", words)})"
            : $"extract_all, mv-expand, join on HeuristicEntries, avg " +
              $"(phrases: {string.Join("; ", phrases)}) ({string.Join(" ", words)})";

        return
        [
            new AnalyzeFinding(
                AnalyzeFilterMerge.Substance,
                AnalyzeFilterMerge.Percent(score),
                how,
                score,
                words,
                AnalyzeMap.For(AnalyzeFilterMerge.Substance)?.Ordinal ?? 1,
                1,
                query,
                took)
        ];
    }

    // Only entries of Kind `possessive` claim the next word, which is cut to its singular only for matching so `my dogs`
    // reaches the nodes `my dog` does; the phrase keeps the sentence's own words for the prompt.
    public const string PersonalPossessiveQuery = """
let heuristic = "personalPossessive";
let version = {version};
let entries = HeuristicEntries
| where Id == heuristic and Timestamp == version
| extend normalized = strcat_array(extract_all(@"([a-z0-9]+)", tolower(Entry)), " ")
| where isnotempty(normalized);
let claimers = coalesce(toscalar(entries | where Kind == "possessive" | summarize make_set(normalized)), dynamic([]));
let singular = (w:string) { case(
    strlen(w) > 4 and w endswith "ies", strcat(substring(w, 0, strlen(w) - 3), "y"),
    strlen(w) > 5 and w endswith "sses", substring(w, 0, strlen(w) - 2),
    strlen(w) > 3 and w endswith "s" and not(w endswith "ss"), substring(w, 0, strlen(w) - 1),
    w) };
let spoken = extract_all(@"([a-z0-9]+)", tolower({sentence}));
print spoken = spoken
| mv-expand with_itemindex = position word = spoken to typeof(string)
| where set_has_element(claimers, word)
| extend next = tostring(spoken[position + 1])
| where isnotempty(next)
| extend Claimed = singular(next)
| order by position asc
| project Phrase = strcat(word, " ", next), Claimed
""";

    // The singular travels as Matched because it is the word Enrich's lookup runs for.
    private static IReadOnlyList<AnalyzeFinding> ReadPersonalPossessive(
        IReadOnlyList<KustoRow> rows,
        string query,
        TimeSpan took)
    {
        int ordinal = AnalyzeMap.For(AnalyzeQuery.Questions.PersonalPossessive)?.Ordinal ?? 2;

        return
        [
            .. rows
                .Select(row => (Phrase: row.Text("Phrase") ?? string.Empty, Claimed: row.Text("Claimed") ?? string.Empty))
                .Where(found => found.Phrase.Length > 0)
                .Select((found, at) => new AnalyzeFinding(
                    AnalyzeQuery.Questions.PersonalPossessive,
                    found.Phrase,
                    "extract_all, join on HeuristicEntries, the word after a possessive, matched in its singular",
                    1.0,
                    [found.Claimed],
                    ordinal,
                    at + 1,
                    query,
                    took))
        ];
    }

    // How one row's result becomes findings. Every assembled row projects the same five columns and
    // is read the same way; a row written out in full brings its own reader.
    public static IReadOnlyList<AnalyzeFinding> Read(
        string question,
        IReadOnlyList<KustoRow> rows,
        string query,
        TimeSpan took)
        => For(question)?.Read is { } read
            ? read(rows, query, took)
            : AnalyzeQuery.ReadRows(rows, query, took);

    // Identical on every assembled row. Rank is the finding's place among its own question's answers,
    // which is what the desktop's width cut reads.
    public static string Tail(int ordinal) => $"""
| where isnotempty(Finding)
| extend Score = round(todouble(Score), 3)
| order by Score desc
| extend Rank = row_number()
| extend Ordinal = {ordinal.ToString(CultureInfo.InvariantCulture)}
| project Question, Finding, How, Score, Matched, Ordinal, Rank
""";

    // One row's whole query, ready to paste, with parameters substituted as literals so it runs as copied.
    // No leading `//` header: Kusto answers "No query was found" for a one-line body that opens with a comment.
    public static string Build(string question, string prompt, DateTimeOffset saidAt, string timeZone)
        => Build(question, prompt, saidAt, timeZone, null);

    // `version` is the live heuristic version a written-out row joins to; without one such a row throws,
    // because there is deliberately no copy of the list here to fall back to.
    public static string Build(
        string question,
        string prompt,
        DateTimeOffset saidAt,
        string timeZone,
        AnalyzeHeuristic? version)
    {
        var row = For(question)
            ?? throw new ArgumentOutOfRangeException(nameof(question), question, "No Analyze row is declared for that question.");

        if (row.Whole is { } whole)
        {
            string written = whole.Replace(SentenceMarker, AnalyzeQuery.Literal(prompt), StringComparison.Ordinal);

            if (written.Contains(VersionMarker, StringComparison.Ordinal))
            {
                if (version is null)
                    throw new InvalidOperationException(
                        $"The '{question}' row joins to one version of a heuristic, and no version of it was read.");

                written = written.Replace(VersionMarker, VersionLiteral(version.Timestamp), StringComparison.Ordinal);
            }

            return Readable(written.Trim());
        }

        var entry = AnalyzeMap.For(question);
        var steps = AnalyzeSteps.Closure(row.Reads);
        var query = new StringBuilder();

        foreach (var step in steps.Where(step => step.Kql.StartsWith("let ", StringComparison.Ordinal)))
            query.AppendLine(Substituted(step.Kql.Trim(), saidAt, timeZone));

        query.Append("print s = ").Append(AnalyzeQuery.Literal(prompt)).AppendLine();

        foreach (var step in steps.Where(step => !step.Kql.StartsWith("let ", StringComparison.Ordinal)))
            query.AppendLine(Substituted(step.Kql.Trim(), saidAt, timeZone));

        query.AppendLine(Substituted(row.Emission.Trim(), saidAt, timeZone));
        query.Append(Tail(entry?.Ordinal ?? 99).Trim());

        return Readable(query.ToString());
    }

    // To the tick, unlike AnalyzeQuery.Moment: the join is on equality, and two versions saved in one second
    // would otherwise both match.
    public static string VersionLiteral(DateTimeOffset version)
        => $"datetime({version.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture)}Z)";

    // WHAT MAKES AN ENTRY A PHRASE: a space in it. One rule, asked here and nowhere else, so the
    // query, the Configure box and the saved version cannot disagree about which list an entry is in.
    public static bool IsPhrase(string entry) => entry.Trim().Contains(' ', StringComparison.Ordinal);

    // Shown queries wrap here; breaking a `dynamic([...])` list after a comma changes nothing Kusto runs,
    // so the shown text and the run text stay the same text.
    public const int WidestLine = 110;

    public static string Readable(string kql)
    {
        var lines = new List<string>();

        foreach (string line in kql.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            lines.AddRange(WrapLine(line));

        return string.Join(Environment.NewLine, lines);
    }

    private static IEnumerable<string> WrapLine(string line)
    {
        int opened = line.IndexOf("dynamic([", StringComparison.Ordinal);

        if (line.Length <= WidestLine || opened < 0)
            return [line];

        int from = opened + "dynamic([".Length;
        string indent = new(' ', from);
        var wrapped = new List<string>();
        var current = new StringBuilder(line[..from]);
        int depth = 0;
        bool quoted = false;

        for (int at = from; at < line.Length; at++)
        {
            char character = line[at];
            current.Append(character);

            if (character == '"')
                quoted = !quoted;
            else if (!quoted && character is '[' or '(' or '{')
                depth++;
            else if (!quoted && character is ']' or ')' or '}')
                depth--;
            else if (!quoted && character == ',' && depth == 0 && current.Length >= WidestLine)
            {
                wrapped.Add(current.ToString());
                current = new StringBuilder(indent);
            }
        }

        wrapped.Add(current.ToString());
        return wrapped;
    }

    private static string Substituted(string kql, DateTimeOffset saidAt, string timeZone)
        => Replace(
            Replace(kql, AnalyzeSteps.SaidAtParameter, AnalyzeQuery.Moment(saidAt)),
            AnalyzeSteps.TimeZoneParameter,
            AnalyzeQuery.Literal(timeZone));

    // On a word boundary, so a parameter's name inside a longer one is left alone.
    private static string Replace(string kql, string name, string value)
        => System.Text.RegularExpressions.Regex.Replace(
            kql,
            $@"(?<![A-Za-z0-9_]){System.Text.RegularExpressions.Regex.Escape(name)}(?![A-Za-z0-9_])",
            value.Replace("$", "$$", StringComparison.Ordinal));
}
