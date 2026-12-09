using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// Which stage runs a heuristic: one table holds every stage's, and the Stage column keeps them apart.
// The table's Learn rows are left unread: eve-documentation/DECISIONS.md#decision-learn-is-buried-until-it-comes-back-with-a-purpose
public static class HeuristicStages
{
    public const string Analyze = "Analyze";

    public const string Enrich = "Enrich";

    public static readonly IReadOnlyList<string> All = [Analyze, Enrich];

    // Where a stage's heuristics sit on the Heuristics tab, in the order a turn runs them.
    public static int Order(string stage)
    {
        int at = All.ToList().IndexOf(stage);
        return at < 0 ? All.Count : at;
    }
}

// One declared entry of one version, with the kind it was saved as: a column, because some kinds
// cannot be told apart from the letters of the entry.
public sealed record HeuristicEntry(string Text, string Kind)
{
    // A bare word is still an entry, of the kind its own text implies. Named rather than an implicit
    // conversion, which would make every list-of-strings overload ambiguous with the list-of-entries one.
    public static HeuristicEntry Of(string text) => new(text, HeuristicEdit.KindOfText(text));
}

// One version of one Analyze heuristic, as the turn that ran it read it. Entries and Threshold live in
// the table and nowhere else, so an appended version changes every channel's next turn with nothing republished.
public sealed record AnalyzeHeuristic(
    string Id,
    string Stage,
    string Purpose,
    string Text,
    IReadOnlyList<HeuristicEntry> Entries,
    double Threshold,
    DateTimeOffset Timestamp,
    string Source,
    string Reason)
{
    // The entries' text alone, for the readers that only ever wanted the list: the version line, the
    // count on the Configure box and the words that cross to Enrich.
    public IReadOnlyList<string> Words => [.. Entries.Select(entry => entry.Text)];

    // How a turn names the version it ran with, in one spelling so the Analyze row and the merge line agree;
    // UTC, because that is what the table holds and what a reader would query back by.
    public string Version =>
        $"{Id}@{Timestamp.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture)}";
}

// What a person's edit to an Analyze heuristic becomes, kept pure so the rules can be called directly.
// Append-only: a save writes a new row and the previous version stays readable, because a turn that ran on it must keep resolving.
public static class HeuristicEdit
{
    // What Source a version appended from the Configure box carries, so a later reader can tell a
    // person's edit from a seed.
    public const string ByOwner = "owner";

    // Stored lowercase because the query lowercases the sentence before it matches; kept in the person's order rather than sorted.
    // The kind travels with the text, because some heuristics' kinds cannot be recomputed from the letters.
    public static IReadOnlyList<HeuristicEntry> Normalize(IEnumerable<HeuristicEntry> entries)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var kept = new List<HeuristicEntry>();

        foreach (var entry in entries)
        {
            // Inner runs of whitespace are collapsed because " have  a good day" and "have a good day"
            // are the same phrase to a reader and different strings to set_has_element.
            string tidy = string.Join(' ', (entry?.Text ?? string.Empty).Split(
                (char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

            if (tidy.Length > 0 && seen.Add(tidy))
                kept.Add(new HeuristicEntry(tidy, entry!.Kind));
        }

        return kept;
    }

    // The same rule for a list that carries no kind of its own, which is `meaningful`'s: a space makes
    // an entry a phrase, and that is decided here so the query, the box and the saved row agree.
    public static IReadOnlyList<string> Normalize(IEnumerable<string> entries)
        => [.. Normalize(entries.Select(entry => new HeuristicEntry(entry, KindOfText(entry))))
            .Select(entry => entry.Text)];

    public static string KindOfText(string? entry)
        => AnalyzeRowQuery.IsPhrase(entry ?? string.Empty) ? Phrase : Word;

    // Whether saving would change anything: the same entries in the same order, with the same kinds and
    // threshold, is the version already live, and appending it would add a row that says nothing.
    public static bool IsUnchanged(AnalyzeHeuristic live, IReadOnlyList<HeuristicEntry> entries, double threshold)
        => live.Entries.SequenceEqual(entries) &&
           Math.Abs(live.Threshold - threshold) < 0.0001;

    public static bool IsUnchanged(AnalyzeHeuristic live, IReadOnlyList<string> entries, double threshold)
        => IsUnchanged(live, [.. entries.Select(entry => new HeuristicEntry(entry, KindOfText(entry)))], threshold);

    // The one sentence a save refuses on: a version with no reason is a change nobody can account for later.
    public const string ReasonRequired = "A reason is needed before this can be saved.";

    // Column order is the table's, because `.set-or-append` matches positionally: eve-documentation/DECISIONS.md#platform-set-or-append-matches-columns-by-position.
    // Entries first, because entries with no version row are read by nothing; Words is null because the entries are rows.
	public static IReadOnlyList<string> AppendCommands(
		AnalyzeHeuristic live,
		IReadOnlyList<HeuristicEntry> entries,
		double threshold,
		string reason,
		DateTimeOffset at,
		string table = EveTables.Heuristics,
		string entryTable = EveTables.HeuristicEntries)
	{
		string moment = $"datetime({at.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffffffZ})";

		var rows = entries
			.Select((entry, position) =>
				$"\t{KustoText.Quote(live.Id)}, {moment}, int({position.ToString(CultureInfo.InvariantCulture)}), "
				+ $"{KustoText.Quote(entry.Text)}, {KustoText.Quote(entry.Kind)}");

		string entriesCommand = $@".set-or-append {entryTable} <|
datatable(Id: string, Timestamp: datetime, Position: int, Entry: string, Kind: string)
[
{string.Join($",{Environment.NewLine}", rows)}
]";

		string versionCommand = $@".set-or-append {table} <|
datatable(Id: string, Text: string, Timestamp: datetime, Source: string, Reason: string, Retired: bool, Stage: string, Purpose: string, Words: dynamic, Threshold: real)
[
	{KustoText.Quote(live.Id)}, {KustoText.Quote(live.Text)}, {moment}, {KustoText.Quote(ByOwner)}, {KustoText.Quote(reason)}, false, {KustoText.Quote(live.Stage)}, {KustoText.Quote(live.Purpose)}, dynamic(null), real({threshold.ToString("0.####", CultureInfo.InvariantCulture)})
]";

		return [entriesCommand, versionCommand];
	}

	public static IReadOnlyList<string> AppendCommands(
		AnalyzeHeuristic live,
		IReadOnlyList<string> entries,
		double threshold,
		string reason,
		DateTimeOffset at,
		string table = EveTables.Heuristics,
		string entryTable = EveTables.HeuristicEntries)
		=> AppendCommands(
			live,
			[.. entries.Select(entry => new HeuristicEntry(entry, KindOfText(entry)))],
			threshold,
			reason,
			at,
			table,
			entryTable);

	// The two words the entries table uses for what an entry is. Here rather than spelled at each
	// writer, because a save that wrote "phrases" would be read by the query as neither.
	public const string Phrase = "phrase";

	public const string Word = "word";

	// `personalPossessive`'s two kinds: `my` and `our` claim the word that follows, `mine` and `ours` only themselves.
	// The Configure box offers only these two, so an entry cannot be saved as a kind the query reads as neither.
	public const string Possessive = "possessive";

	public const string FirstPerson = "first person";

}

// The read of one Analyze heuristic's live version, as KQL and as a row reader. Here rather than in
// AnalyzeStore because the Heuristics tab reads the same rows through the same words.
public static class AnalyzeHeuristics
{
    // The live Id, with the two older Ids beside it because turns scored under them still name them.
    public const string Substance = "substance";

    // Feeds a line in the packed prompt saying what `my` and `our` turned out to mean.
    public const string PersonalPossessive = "personalPossessive";

    // The Analyze row each heuristic is read for, and the only place the row name and the heuristic Id are tied together.
    private static readonly IReadOnlyDictionary<string, string> ByQuestion =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [AnalyzeQuery.Questions.Substance] = Substance,
            [AnalyzeQuery.Questions.PersonalPossessive] = PersonalPossessive
        };

    // Every Analyze heuristic a reading has to read, in the order their rows run: none, since substance and personalPossessive were retired on
    // 2026-11-21, so their rows, which run only with a live version, do not run. The owner: "can we retire all of it for now?"
    public static readonly IReadOnlyList<string> All = [];

    public static string? For(string? question)
        => question is not null && ByQuestion.TryGetValue(question, out string? id) ? id : null;

    public static string? QuestionFor(string? id)
        => ByQuestion
            .Where(pair => string.Equals(pair.Value, id, StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Key)
            .FirstOrDefault();

    // The latest unretired version; `arg_max` before `where Retired` so a retired heuristic reads as absent.
    // Entries come from HeuristicEntries in saved order, falling back to the Words column for versions that have no entry rows.
    public static string LatestQuery(string id, string table = EveTables.Heuristics) => $@"let live = {table}
| where Id == {KustoText.Quote(id)}
| summarize arg_max(Timestamp, Text, Source, Reason, Retired, Stage, Purpose, Words, Threshold) by Id
| where Retired == false;
live
| join kind=leftouter (
    {EveTables.HeuristicEntries}
    | where Id == {KustoText.Quote(id)}
    | order by Position asc
    | summarize Entries = make_list(Entry), Kinds = make_list(Kind) by Id, Timestamp
  ) on Id, Timestamp
| extend Words = iff(array_length(Entries) > 0, Entries, Words)
| extend Kinds = iff(array_length(Entries) > 0, Kinds, dynamic([]))
| project Id, Stage, Purpose, Text, Words, Kinds, Threshold, Timestamp, Source, Reason";

    // Null when the heuristic has no live version: the stage does not run it, since there is no default to fall back to.
    // An entry with no stored kind takes the rule that applied when it was written: a space makes a phrase.
    public static AnalyzeHeuristic? Read(IReadOnlyList<KustoRow> rows)
    {
        if (rows.Count == 0)
            return null;

        var row = rows[0];

        string id = row.Text("Id") ?? string.Empty;
        var timestamp = row.Time("Timestamp");

        if (string.IsNullOrWhiteSpace(id) || timestamp is null)
            return null;

        var words = AnalyzeQuery.ReadArray(row.Text("Words"));
        var kinds = AnalyzeQuery.ReadArray(row.Text("Kinds"));

        return new AnalyzeHeuristic(
            id,
            row.Text("Stage") ?? string.Empty,
            row.Text("Purpose") ?? string.Empty,
            row.Text("Text") ?? string.Empty,
            [.. words.Select((word, at) => new HeuristicEntry(
                word,
                at < kinds.Count ? kinds[at] : HeuristicEdit.KindOfText(word)))],
            double.TryParse(row.Text("Threshold"), NumberStyles.Float, CultureInfo.InvariantCulture, out double threshold)
                ? threshold
                : 0,
            timestamp.Value,
            row.Text("Source") ?? string.Empty,
            row.Text("Reason") ?? string.Empty);
    }
}
