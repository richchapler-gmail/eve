using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace maas.Data;

// Kept away from the transport so a test can check the query text and the rows without a network; Data Explorer
// owns the reading itself: eve-documentation/DECISIONS.md#decision-dissection-is-pure-kql.
public static class AnalyzeQuery
{
    // The question names the desktop asks for by name; the rest are read and carried but never singled
    // out, so they are not spelled here.
    public static class Questions
    {
        public const string Substance = "substance";
        public const string PersonalPossessive = "personal possessive";
        public const string Who = "who";
        public const string WhatWords = "what, words";
        public const string WhatPhrases = "what, phrases";
        public const string Identifiers = "identifiers";
        public const string Where = "where";
    }

    // The "who" finding a first-person pronoun produces, which is a reading of the sentence rather than a
    // name the graph holds.
    public const string TheSpeaker = "the speaker";

    // The moment written the one way every query writes it, so two queries about the same turn cannot
    // resolve "next Friday" against two different clocks.
    public static string Moment(DateTimeOffset saidAt)
        => $"datetime({saidAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)})";

    // KQL takes backslash escapes inside a quoted literal, so a prompt with a quote or a backslash in it
    // is escaped rather than stripped; a stripped prompt would not be the sentence that was asked about.
    public static string Literal(string? value)
    {
        var builder = new StringBuilder("\"");

        foreach (char character in value ?? string.Empty)
        {
            if (character is '\\' or '"')
                builder.Append('\\');

            builder.Append(character switch
            {
                '\r' => "\\r",
                '\n' => "\\n",
                '\t' => "\\t",
                _ => character.ToString()
            });
        }

        return builder.Append('"').ToString();
    }

    // Dynamic columns arrive as JSON text, not as arrays, because the row reader hands back the raw cell.
    public static IReadOnlyList<string> ReadArray(string? cell)
    {
        if (string.IsNullOrWhiteSpace(cell))
            return [];

        try
        {
            using var document = JsonDocument.Parse(cell);

            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return [];

            return document.RootElement
                .EnumerateArray()
                .Select(element => element.ValueKind == JsonValueKind.String ? element.GetString() ?? string.Empty : element.ToString())
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // A row with no Question is dropped, because nothing could ever ask for it again; the query and its time
    // travel with each finding because nothing else knows which query answered which row.
    public static IReadOnlyList<AnalyzeFinding> ReadRows(IReadOnlyList<KustoRow> rows, string query, TimeSpan took)
    {
        var findings = new List<AnalyzeFinding>(rows.Count);

        foreach (var row in rows)
        {
            string question = row.Text("Question") ?? string.Empty;

            if (string.IsNullOrWhiteSpace(question))
                continue;

            findings.Add(new AnalyzeFinding(
                question,
                row.Text("Finding") ?? string.Empty,
                row.Text("How") ?? string.Empty,
                ReadScore(row.Text("Score")),
                ReadArray(row.Text("Matched")),
                row.Int("Ordinal"),
                ReadRank(row.Text("Rank")),
                query,
                took));
        }

        return findings;
    }

    public static double ReadScore(string? cell)
        => double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : 0;

    // One rather than zero when the column is absent, so a desktop running against a function deployed
    // before Rank existed reads every finding as the best answer to its question instead of hiding them all.
    public static int ReadRank(string? cell)
        => int.TryParse(cell, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed >= 1
            ? parsed
            : 1;

    // Several findings pack a list into one cell with commas, so the desktop unpacks rather than asking
    // the function for a second shape of the same answer.
    public static IReadOnlyList<string> Split(string? value)
        => (value ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
}

// How, Matched and the runnable Query travel with the Finding so a reading can be argued with, not only believed.
// Unread is set only on a row that did not run: eve-documentation/DECISIONS.md#decision-a-failed-read-is-not-an-empty-result.
public sealed record AnalyzeFinding(
    string Question,
    string Finding,
    string How,
    double Score,
    IReadOnlyList<string> Matched,
    int Ordinal,
    int Rank = 1,
    string Query = "",
    TimeSpan Took = default,
    string Unread = "",
    int Attempts = 1)
{
    public bool DidNotRun => !string.IsNullOrWhiteSpace(Unread);

    // What a row that did not run says where its finding would be. One phrase, defined once, because the
    // Analyze cell, the merge line, the Enrich comment and the mini-graph all have to say the same thing.
    public const string DidNotRunText = "did not run";

    public static AnalyzeFinding Failed(
        string question,
        string reason,
        string query,
        TimeSpan took,
        int ordinal,
        int attempts)
        => new(question, DidNotRunText, string.Empty, 0, [], ordinal, 1, query, took, reason, attempts);

    // The reason with the try count on it when there was more than one, so "did not run" on the screen
    // carries both what went wrong and how hard it was tried before being called failed.
    public string Why
        => !DidNotRun ? string.Empty
            : Attempts > 1 ? $"{Unread} (after {Attempts} tries)"
            : Unread;
}

// Versions travel with the findings so the merge reads the threshold this reading ran with, never one of its own.
// Unread says why a version is absent, because "no live row" and "could not reach the table" must not look alike.
public sealed partial record PromptAnalysis(
    IReadOnlyList<AnalyzeFinding> Findings,
    TimeSpan RoundTrip,
    IReadOnlyDictionary<string, AnalyzeHeuristic>? Versions = null,
    IReadOnlyDictionary<string, string>? Unread = null)
{
    public static readonly PromptAnalysis Empty = new([], TimeSpan.Zero);

    // Asked by the Analyze row's name, because that is what readers hold; AnalyzeHeuristics ties it to the heuristic Id.
    public AnalyzeHeuristic? VersionFor(string question)
        => AnalyzeHeuristics.For(question) is { } id
           && Versions is not null
           && Versions.TryGetValue(id, out var version)
            ? version
            : null;

    public string UnreadFor(string question)
        => AnalyzeHeuristics.For(question) is { } id
           && Unread is not null
           && Unread.TryGetValue(id, out string? reason)
            ? reason ?? string.Empty
            : string.Empty;

    public AnalyzeHeuristic? Substance => VersionFor(AnalyzeQuery.Questions.Substance);

    public string SubstanceUnread => UnreadFor(AnalyzeQuery.Questions.Substance);

    // A reading carrying one named version and nothing else, which is what a test and the Configure box
    // build. Here rather than at each caller so a dictionary of one is never spelled out by hand.
    public static PromptAnalysis With(
        IReadOnlyList<AnalyzeFinding> findings,
        TimeSpan roundTrip,
        AnalyzeHeuristic? version,
        string unread = "",
        string question = AnalyzeQuery.Questions.Substance)
    {
        string id = AnalyzeHeuristics.For(question) ?? question;

        return new PromptAnalysis(
            findings,
            roundTrip,
            version is null ? null : new Dictionary<string, AnalyzeHeuristic> { [id] = version },
            string.IsNullOrWhiteSpace(unread) ? null : new Dictionary<string, string> { [id] = unread });
    }

    // Composed from the rows rather than returned as a row of its own, so the title cannot disagree with them.
    public string Summary
    {
        get
        {
            var parts = new List<string>();

            void Add(string label, IEnumerable<string> values)
            {
                var kept = values.Where(value => !string.IsNullOrWhiteSpace(value)).ToList();

                if (kept.Count > 0)
                    parts.Add($"{label}: {string.Join(", ", kept)}");
            }

            if (Top(AnalyzeQuery.Questions.Substance) is { Length: > 0 } substance)
                parts.Add($"substance {substance}");

            Add("who", Names);
            Add("what", All(AnalyzeQuery.Questions.WhatWords).SelectMany(AnalyzeQuery.Split).Take(3));
            Add("when", All(WhenHappens).Take(1));
            Add("where", All(AnalyzeQuery.Questions.Where));

            // The chat label and the turn's record both keep this string, so the loss goes in it.
            if (DidNotRunLine is { Length: > 0 } lost)
                parts.Add(lost);

            return string.Join(" | ", parts);
        }
    }

    private const string WhenHappens = "when, happens";

    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);

    // In map order, so every reader can say which rows were lost rather than quietly showing a shorter table.
    public IReadOnlyList<AnalyzeFinding> DidNotRun
        => [.. Findings
            .Where(finding => finding.DidNotRun)
            .OrderBy(finding => finding.Ordinal)];

    public int DidNotRunCount => DidNotRun.Count;

    // One phrase for the Analyze title and the summary; empty when every row ran,
    // because a count of nothing on the screen reads as a loss.
    public string DidNotRunLine
        => DidNotRunCount == 0
            ? string.Empty
            : $"{DidNotRunCount} {(DidNotRunCount == 1 ? "row" : "rows")} did not run";

    // Highest score wins, because a question may be answered by more than one technique and the function
    // ranks them rather than choosing between them.
    public string? Top(string question)
        => Matching(question).Select(finding => finding.Finding).FirstOrDefault();

    public IReadOnlyList<string> All(string question)
        => Matching(question)
            .Select(finding => finding.Finding)
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    // The best few for one question, by the rank the function assigned rather than by a cut this side
    // takes on Score: the function is the only thing that knows how its own techniques compare.
    public IReadOnlyList<AnalyzeFinding> TopN(string question, int n)
        => Matching(question)
            .Where(finding => finding.Rank <= n)
            .ToList();

    public IReadOnlyList<string> TopNValues(string question, int n)
        => TopN(question, n)
            .Select(finding => finding.Finding)
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IReadOnlyList<string> Names
        => All(AnalyzeQuery.Questions.Who)
            .Where(name => !string.Equals(name, AnalyzeQuery.TheSpeaker, StringComparison.OrdinalIgnoreCase))
            .ToList();

    public IReadOnlyList<string> KeyPhrases => KeyPhrasesAt(SearchWidth);

    // Two, the smallest width that matched the Haiku baseline over the owner's twenty cases (7, 8, 8, 8, 8
    // of 18 for 1, 2, 3, 5 and every finding); wider only adds terms that find nothing.
    public const int SearchWidth = 2;

    // The speaker is dropped before the width is applied, because "the speaker" always scores 1.0 and no node
    // is named after it; each term is then asked in its singular as well.
    public IReadOnlyList<string> TermsAt(int width)
        => WithSingulars(
            AnalyzeMap.QuestionsWith(AnalyzeRole.NodeTerm)
                .SelectMany(question => Matching(question)
                    .Select(finding => finding.Finding)
                    .Where(value => !string.Equals(value, AnalyzeQuery.TheSpeaker, StringComparison.OrdinalIgnoreCase))
                    .Take(width)
                    .SelectMany(AnalyzeQuery.Split))
                .Where(term => !string.IsNullOrWhiteSpace(term)));

    // The same rule is spelled in KQL in AnalyzeRowQuery.PersonalPossessiveQuery; change both or a word resolves one way only.
    // `sses` rather than `ses`, because `ses` would cut `houses` to `hous`.
    public static string Singular(string value)
    {
        string text = (value ?? string.Empty).Trim();
        if (text.Length > 4 && text.EndsWith("ies", StringComparison.OrdinalIgnoreCase))
            return string.Concat(text.AsSpan(0, text.Length - 3), "y");
        if (text.Length > 5 && text.EndsWith("sses", StringComparison.OrdinalIgnoreCase))
            return text[..^2];
        if (text.Length > 3 && text.EndsWith("s", StringComparison.OrdinalIgnoreCase)
            && !text.EndsWith("ss", StringComparison.OrdinalIgnoreCase))
            return text[..^1];
        return text;
    }

    // As written first, then singular, so `dogs` reaches `dog` and a word the graph holds in the plural is not lost.
    public static IReadOnlyList<string> WithSingulars(IEnumerable<string> words)
    {
        var both = new List<string>();
        foreach (string word in words ?? [])
        {
            if (string.IsNullOrWhiteSpace(word))
                continue;

            string written = word.Trim();
            if (!both.Contains(written, StringComparer.OrdinalIgnoreCase))
                both.Add(written);

            string one = Singular(written);
            if (one.Length > 0 && !both.Contains(one, StringComparer.OrdinalIgnoreCase))
                both.Add(one);
        }
        return both;
    }

    public IReadOnlyList<string> KeyPhrasesAt(int width)
        => TopNValues(AnalyzeQuery.Questions.WhatWords, width).SelectMany(AnalyzeQuery.Split)
            .Concat(TopNValues(AnalyzeQuery.Questions.WhatPhrases, width).SelectMany(AnalyzeQuery.Split))
            .Concat(TopNValues(AnalyzeQuery.Questions.Identifiers, width))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    // The filter row only surfaces a score; AnalyzeFilterMerge decides, once, so nothing else re-derives it.
    public bool AsksTheGraph => AnalyzeFilterMerge.Merge(this).AsksTheGraph;

    // The terms a graph query would ask by: the names first because they are the surest, then the key
    // phrases, de-duplicated case-insensitively so "Maya" and "maya" are not asked for twice.
    public IReadOnlyList<string> Terms => TermsAt(SearchWidth);

    // Grouped by purpose, filter then lookup then pack, because Enrich writes them down the page in that order.
    // A finding the map does not carry is from an older reading and is dropped.
    public IReadOnlyList<AnalyzeFinding> SearchFindings
        => Findings
            .Where(finding => AnalyzeMap.For(finding.Question) is not null)
            .OrderBy(finding => AnalyzePurpose.Order(AnalyzeMap.For(finding.Question)!.Purpose))
            .ThenBy(finding => AnalyzeMap.For(finding.Question)!.Ordinal)
            .ThenBy(finding => finding.Rank)
            .ToList();

    // Every text accessor comes through here, so a row that did not run can never be read as something the
    // sentence said; DidNotRun still reaches it for the screen.
    private IEnumerable<AnalyzeFinding> Matching(string question)
        => Findings
            .Where(finding => !finding.DidNotRun)
            .Where(finding => string.Equals(finding.Question, question, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(finding => finding.Score);
}
