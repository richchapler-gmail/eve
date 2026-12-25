using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// Something already said or decided that may answer a question: where it stands, when, its words, and its vector where the search gave none.
public sealed record EarlierAnswer(string Source, DateTimeOffset? Said, string Text, double Similarity);

// A question eve closed an answer with, when, what already stood near it before it was put, and each place that could not be searched.
public sealed record AskedQuestion(DateTimeOffset AskedAt, string Question, IReadOnlyList<EarlierAnswer> Nearest, IReadOnlyList<string> Failures);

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
    // About half of what the embedding model takes in a minute, so a day's questions leave room for whoever is waiting on an answer.
    public const int MostCompared = 80_000;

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
    public static string SaidQuery(string userId, IReadOnlyList<double> question, DateTimeOffset? before = null)
        => string.Join("\n",
            $"let QuestionVector = dynamic({RecallQueries.Shortened(new System.Text.Json.Nodes.JsonArray(question.Select(value => (System.Text.Json.Nodes.JsonNode?)System.Text.Json.Nodes.JsonValue.Create(value)).ToArray()))});",
            $"let Mine = materialize({EveTables.Chunks}",
            $"| where UserId == {KustoText.Quote(userId)} and Author == {KustoText.Quote(TranscriptLanes.UserSummaryAuthor)}{(before is { } asked ? $" and Created < {KustoText.Time(asked)}" : string.Empty)}",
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

    // The lines of the queue that tell what the owner said or approved, holding the most of the question's words, the item saved last first among equals.
    // Each says who first wrote it and its title, and when: a save carries every earlier line forward in its own name, so the newest row's saver is not it.
    // What the code composes when an item is freed is left out, since it carries another's words in the name of whoever ended the item.
    public static string QueueQuery(IReadOnlyList<string> words, DateTimeOffset? before = null)
        => string.Join("\n",
            $"let Found = materialize({EveTables.QueueItems}{SavedUntil(before)}",
            "| summarize arg_max(SavedAt, Title, Description, Comment) by ItemId",
            $"| project ItemId, SavedAt, Title = {AgentNames.CurrentIn("Title")}, Line = split(strcat(Description, '\\n', Comment), '\\n')",
            "| mv-expand Line to typeof(string)",
            $"| where Line has 'owner' and strlen(Line) > 20 and not(Line startswith {KustoText.Quote(Freed)})",
            $"| extend Held = {Held("strcat(Title, ' ', Line)", words)}",
            $"| where Held >= {Least(words)}",
            $"| order by Held desc, SavedAt desc | take {MostWritten.ToString(CultureInfo.InvariantCulture)});",
            $"let FirstWritten = materialize({EveTables.QueueItems}{SavedUntil(before)}",
            "| where ItemId in ((Found | project ItemId))",
            $"| project ItemId, SavedAt, SavedBy, Line = split(strcat({AgentNames.CurrentIn("Title")}, '\\n', Description, '\\n', Comment), '\\n')",
            "| mv-expand Line to typeof(string)",
            "| where Line in ((Found | project Line)) or Line in ((Found | project Title))",
            "| summarize arg_min(SavedAt, SavedBy) by ItemId, Line);",
            "Found",
            "| join kind=leftouter (FirstWritten | project ItemId, Line, Written = SavedAt, SavedBy) on ItemId, Line",
            "| join kind=leftouter (FirstWritten | project ItemId, Title = Line, TitleBy = SavedBy) on ItemId, Title",
            "| order by Held desc, SavedAt desc",
            "| project Source = strcat('queue ', ItemId), Said = coalesce(Written, SavedAt), Heading = Title, Line, SavedBy, TitleBy");

    // Each choice in force that holds the most of the question's words; how a platform behaves and what once went wrong are not answers of his.
    public static string DecisionsQuery(IReadOnlyList<string> words, DateTimeOffset? before = null)
        => string.Join("\n",
            $"{EveTables.Decisions}{SavedUntil(before)}",
            "| summarize arg_max(SavedAt, SavedBy, Kind, Status, Title, Decided), Savers = make_set(SavedBy) by DecisionId",
            $"| where Kind == {KustoText.Quote(DecisionsTable.Kinds[0])} and Status == {KustoText.Quote(DecisionsTable.InForce)}",
            $"| extend Held = {Held("strcat(Title, ' ', Decided)", words)}",
            $"| where Held >= {Least(words)}",
            $"| order by Held desc, SavedAt desc | take {MostWritten.ToString(CultureInfo.InvariantCulture)}",
            "| project Source = DecisionId, Said = SavedAt, Heading = Title, Line = Decided, SavedBy, Savers = strcat_array(Savers, '|')");

    // Who wrote a decision down, since one of eve's own can say in other words that the owner agreed; its own is a proposal until he or eve saves it.
    public static string WrittenBy(string savedBy, string savers)
    {
        string newest = Writer(savedBy);
        var earlier = savers.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(Writer).Where(name => name != newest).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return $", written by {newest}{Weight(newest)}{(earlier.Length == 0 ? string.Empty : $", an earlier version by {string.Join(" and ", earlier)}")}";
    }

    // Who wrote a line of the queue, and its title where that was one of eve's own, since the title is read with the line.
    public static string LineWrittenBy(string savedBy, string titleBy)
    {
        string line = Writer(savedBy), title = Writer(titleBy);
        return $", written by {line}{Weight(line)}{(title == line || title == TheOwnerOrEve ? string.Empty : $", its title by {title}{Weight(title)}")}";
    }

    // How QueueTable.Freed opens the line it composes.
    public const string Freed = "Free to take up: ";

    public const string TheOwnerOrEve = "the owner or eve";
    public const string Unnamed = "somebody unnamed";

    // Only a person's sign-in, eve and the file the first decisions came from speak for the two; any other saver is named, so a new kind of name never passes for them.
    private static string Writer(string saver)
        => saver == DecisionsFile || string.Equals(saver, QueueTable.Eve, StringComparison.OrdinalIgnoreCase) || Guid.TryParseExact(saver, "D", out _) ? TheOwnerOrEve
            : string.IsNullOrWhiteSpace(saver) ? Unnamed : AgentNames.Current(saver);

    private const string DecisionsFile = "DECISIONS.md";

    private static string Weight(string writer) => writer == TheOwnerOrEve ? string.Empty : ", a proposal that settles nothing";

    // An answer given after the question was put is the reply to it and not an earlier answer.
    private static string SavedUntil(DateTimeOffset? before) => before is { } asked ? $" | where SavedAt < {KustoText.Time(asked)}" : string.Empty;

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

    // The lines to embed for all the questions together, a line they share once: each question's best, then each one's second, until there is no more
    // room; and how many were left out.
    public static (IReadOnlyList<string> Texts, int LeftOut) ToCompare(IReadOnlyList<IReadOnlyList<string>> written)
    {
        var all = Enumerable.Range(0, written.Count == 0 ? 0 : written.Max(lines => lines.Count))
            .SelectMany(rank => written.Where(lines => lines.Count > rank).Select(lines => lines[rank])).Distinct(StringComparer.Ordinal).ToArray();
        int characters = 0;
        var texts = all.TakeWhile(line => (characters += line.Length) <= MostCompared).ToArray();
        return (texts, all.Length - texts.Length);
    }

    public const string NothingNear = "Nothing said or decided comes near this question, so it may be asked, once and in plain words.";
    public const string NotSearched = "Not searched: ";

    // What a search that failed says, so a place nobody looked in is never read as a place that held nothing.
    public static string Text(IReadOnlyList<EarlierAnswer> nearest, IReadOnlyList<string> failures, Func<DateTimeOffset, string> when)
    {
        var lines = new List<string>();
        if (nearest.Count > 0)
        {
            lines.Add("Already said or decided, nearest first. If one of these answers the question, act on it and do not ask; if one answers part, ask only the rest. One marked a proposal answers nothing.");
            lines.AddRange(nearest.Select((answer, at) => $"{at + 1}. {Line(answer, when)}"));
        }
        else if (failures.Count == 0)
            lines.Add(NothingNear);
        else
            lines.Add("Nothing near was found in what could be searched.");
        lines.AddRange(failures.Select(failure => NotSearched + failure));
        return string.Join("\n", lines);
    }

    private static string Line(EarlierAnswer answer, Func<DateTimeOffset, string> when)
        => $"{answer.Source}, {(answer.Said is { } said ? when(said) : "undated")}, {answer.Similarity.ToString("0.00", CultureInfo.InvariantCulture)}: {answer.Text}";

    // get_questions_asked: the questions eve put to the person lately, each with what already stood near it before she asked, so those they had
    // answered can be counted. Whoever reads it judges which were, since nearness alone is no answer. decision-questions-already-answered-are-counted
    public const string AskedFunctionName = "get_questions_asked";
    public const string HoursField = "hours";
    public const int DefaultHours = 24;
    public const int MostHours = 168;
    // Each is a search of its own, so a week of questions cannot crowd out a waiting person.
    public const int MostAsked = 30;
    public const int MostNearEach = 3;

    // Each answer once, as it was first recorded, the newest first.
    public static string AskedQuery(string userId, int hours)
        => string.Join("\n",
            $"{EveTables.Transcripts} | where Timestamp > ago({hours.ToString(CultureInfo.InvariantCulture)}h) and Role == '{TranscriptRoles.Exchange}' and {TranscriptUser.Is(KustoText.Quote(userId))}",
            "| where Response has '?'",
            "| summarize arg_min(Timestamp, Response) by ExchangeId",
            "| order by Timestamp desc",
            "| project AskedAt = Timestamp, Response");

    public static string AskedText(IReadOnlyList<AskedQuestion> asked, int leftOut, int hours, Func<DateTimeOffset, string> when, int notCompared = 0)
    {
        string span = hours == 1 ? "the last hour" : $"the last {hours.ToString(CultureInfo.InvariantCulture)} hours";
        if (asked.Count == 0)
            return $"No answer in {span} closed with a question to them.";
        var lines = new List<string>
        {
            $"{(asked.Count == 1 ? "1 question" : $"{asked.Count.ToString(CultureInfo.InvariantCulture)} questions")} put to them in {span}, oldest first. Beneath each is what stood near it before it was asked, nearest first; count a question as already answered only when one of those answers it, and one marked a proposal answers nothing.",
        };
        if (leftOut > 0)
            lines.Add($"{leftOut.ToString(CultureInfo.InvariantCulture)} earlier not looked up.");
        if (notCompared > 0)
            lines.Add($"{notCompared.ToString(CultureInfo.InvariantCulture)} lines of the queue and Decisions, those sharing the fewest words with a question, not compared.");
        foreach (var (question, at) in asked.OrderBy(one => one.AskedAt).Select((one, at) => (one, at)))
        {
            lines.Add($"{at + 1}. {when(question.AskedAt)}: {question.Question}");
            lines.AddRange(question.Nearest.Take(MostNearEach).Select(answer => "   " + Line(answer, when)));
            if (question.Nearest.Count == 0 && question.Failures.Count == 0)
                lines.Add("   Nothing near was said or decided before it.");
            lines.AddRange(question.Failures.Select(failure => "   " + NotSearched + failure));
        }
        return string.Join("\n", lines);
    }
}
