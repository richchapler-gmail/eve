using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// Something already said or decided that may answer a question: where it stands, when, its words, and its vector where the search gave none.
public sealed record EarlierAnswer(string Source, DateTimeOffset? Said, string Text, double Similarity);

// find_answer: what the person already said, and what the queue and Decisions already record of it, nearest to a question before it is put to them.
// Recall reads what they say and never what eve is about to ask, so a yes already given was asked for again. decision-a-question-is-looked-up-before-it-is-asked
public static class EarlierAnswers
{
    public const string FunctionName = "find_answer";
    public const string QuestionField = "question";

    // A looser bar than recall's, since the asker reads each one and judges it; a miss costs the person the same question twice.
    public const double Near = 0.4;
    public const int MostFound = 8;
    public const int MostSaid = 20;
    public const int MostWritten = 25;
    public const int MostWords = 12;
    // Enough of one answer to act on; a spoken turn can run to pages.
    public const int MostCharacters = 600;

    // Said by nearly every question, so they would bring back whatever is longest.
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "about", "after", "again", "already", "also", "before", "could", "does", "each", "every", "from", "going", "have", "into", "just", "like", "need", "okay",
        "please", "shall", "should", "some", "than", "that", "them", "then", "there", "these", "they", "this", "those", "want", "were", "what", "when", "where",
        "which", "will", "with", "would", "your", "yours", "ready", "right", "sure", "owner",
    };

    // The question's own words, cut to the part their other forms share, "approve" and "approval" alike.
    public static IReadOnlyList<string> Words(string question)
        => Regex.Matches((question ?? string.Empty).ToLowerInvariant(), @"[\p{L}\p{N}]+").Select(match => match.Value)
            .Where(word => word.Length >= 4 && !Common.Contains(word)).Select(Stem).Distinct(StringComparer.Ordinal).Take(MostWords).ToArray();

    private static string Stem(string word)
    {
        string stem = Regex.Replace(word, "(ing|ed|es|al|s|e)$", string.Empty);
        return stem.Length >= 4 ? stem : word;
    }

    // What the person said, by meaning, each turn once with its whole prompt; their own questions answer nothing.
    public static string SaidQuery(string userId, IReadOnlyList<double> question)
        => string.Join("\n",
            $"let QuestionVector = dynamic({RecallQueries.Shortened(new System.Text.Json.Nodes.JsonArray(question.Select(value => (System.Text.Json.Nodes.JsonNode?)System.Text.Json.Nodes.JsonValue.Create(value)).ToArray()))});",
            $"let Mine = materialize({EveTables.Chunks}",
            $"| where UserId == {KustoText.Quote(userId)} and Author == {KustoText.Quote(TranscriptLanes.UserSummaryAuthor)}",
            "| extend Written = ingestion_time(), Similarity = series_cosine_similarity(Embedding, QuestionVector)",
            "| project TranscriptId, Written, Created, Kind, Chunk, Similarity);",
            $"let Closest = materialize({Chunks.LatestWrite("Mine")}",
            $"| where Kind != {KustoText.Quote(ChunkKinds.Question)} and Similarity >= {Near.ToString("0.0#", CultureInfo.InvariantCulture)}",
            "| summarize arg_max(Similarity, Chunk, Created) by TranscriptId",
            $"| top {MostSaid.ToString(CultureInfo.InvariantCulture)} by Similarity desc);",
            "Closest",
            $"| join kind=leftouter ({EveTables.Transcripts} | where TranscriptId in ((Closest | project TranscriptId)) and Role == '{TranscriptRoles.Exchange}'",
            "  | summarize arg_max(Timestamp, Prompt) by TranscriptId) on TranscriptId",
            "| project Said = Created, Chunk, Prompt, Similarity");

    // The lines of the queue that tell what the owner said or approved, holding the most of the question's words; the newest first among equals.
    public static string QueueQuery(IReadOnlyList<string> words)
        => string.Join("\n",
            $"{EveTables.QueueItems}",
            "| summarize arg_max(SavedAt, Title, Description, Comment) by ItemId",
            "| mv-expand Line = split(strcat(Description, '\\n', Comment), '\\n') to typeof(string)",
            "| where Line has 'owner' and strlen(Line) > 20",
            $"| extend Held = {Held("strcat(Title, ' ', Line)", words)}",
            $"| where Held >= {Least(words)}",
            $"| order by Held desc, SavedAt desc | take {MostWritten.ToString(CultureInfo.InvariantCulture)}",
            "| project Source = strcat('queue ', ItemId), Said = SavedAt, Heading = Title, Line");

    // Each choice in force that holds the most of the question's words; how a platform behaves and what once went wrong are not answers of his.
    public static string DecisionsQuery(IReadOnlyList<string> words)
        => string.Join("\n",
            $"{EveTables.Decisions}",
            "| summarize arg_max(SavedAt, Kind, Status, Title, Decided) by DecisionId",
            $"| where Kind == {KustoText.Quote(DecisionsTable.Kinds[0])} and Status == {KustoText.Quote(DecisionsTable.InForce)}",
            $"| extend Held = {Held("strcat(Title, ' ', Decided)", words)}",
            $"| where Held >= {Least(words)}",
            $"| order by Held desc, SavedAt desc | take {MostWritten.ToString(CultureInfo.InvariantCulture)}",
            "| project Source = DecisionId, Said = SavedAt, Heading = Title, Line = Decided");

    private static string Held(string text, IReadOnlyList<string> words)
        => string.Join(" + ", words.Select(word => $"toint({text} hasprefix {KustoText.Quote(word)})"));

    private static string Least(IReadOnlyList<string> words) => Math.Min(2, words.Count).ToString(CultureInfo.InvariantCulture);

    public static string Shortened(string text)
    {
        string line = PackedMemories.OneLine(text);
        return line.Length <= MostCharacters ? line : line[..(MostCharacters - 1)].TrimEnd() + "…";
    }

    public static double Similarity(IReadOnlyList<double> one, IReadOnlyList<double> other)
    {
        if (one.Count == 0 || one.Count != other.Count)
            return 0;
        double product = 0, oneSquared = 0, otherSquared = 0;
        for (int at = 0; at < one.Count; at++)
        {
            product += one[at] * other[at];
            oneSquared += one[at] * one[at];
            otherSquared += other[at] * other[at];
        }
        return oneSquared == 0 || otherSquared == 0 ? 0 : product / Math.Sqrt(oneSquared * otherSquared);
    }

    // The nearest first, the same words once; one below the bar is no answer.
    public static IReadOnlyList<EarlierAnswer> Nearest(IEnumerable<EarlierAnswer> found)
        => found.Where(answer => answer.Similarity >= Near).OrderByDescending(answer => answer.Similarity)
            .DistinctBy(answer => answer.Text, StringComparer.Ordinal).Take(MostFound).ToArray();

    public const string NothingNear = "Nothing said or decided comes near this question, so it may be asked, once and in plain words.";
    public const string NotSearched = "Not searched: ";

    // What a search that failed says, so a place nobody looked in is never read as a place that held nothing.
    public static string Text(IReadOnlyList<EarlierAnswer> nearest, IReadOnlyList<string> failures, Func<DateTimeOffset, string> when)
    {
        var lines = new List<string>();
        if (nearest.Count > 0)
        {
            lines.Add("Already said or decided, nearest first. If one of these answers the question, act on it and do not ask; if one answers part, ask only the rest.");
            lines.AddRange(nearest.Select((answer, at) => $"{at + 1}. {answer.Source}, {(answer.Said is { } said ? when(said) : "undated")}, {answer.Similarity.ToString("0.00", CultureInfo.InvariantCulture)}: {answer.Text}"));
        }
        else if (failures.Count == 0)
            lines.Add(NothingNear);
        else
            lines.Add("Nothing near was found in what could be searched.");
        lines.AddRange(failures.Select(failure => NotSearched + failure));
        return string.Join("\n", lines);
    }
}
