using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// One turn of a question's history that the benchmark marks as holding the answer, placed by its session and turn as the Evaluations page counts them.
public sealed record EvidenceTurn(int Session, int Turn, string Role, string Content)
{
    public bool IsUser => string.Equals(Role, "user", StringComparison.OrdinalIgnoreCase);
}

// One link of the chain: a stage the answer has to pass through, whether it held there, and what was found; Held is null when it could not be checked.
public sealed record ChainLink(string Stage, bool? Held, string Detail)
{
    public string Mark => Held switch { true => "✓", false => "✗", null => "?" };
}

// The expected answer followed from the history it was said in to the answer Eve gave, stage by stage, so the first broken link says where it was
// lost. Every check is a text match without case, so a paraphrase reads as missing, and each detail says what was matched.
public static class EvidenceChain
{
    public const string HistoryStage = "In the history";
    public const string TranscriptStage = "In the transcript";
    public const string GraphStage = "In the graph";
    public const string PackedStage = "Recalled and packed";
    public const string AnswerStage = "In the answer";

    private const int Snippet = 160;

    // The five links in order; memory is the trial user's turns and graph, null when it has not been read; askedAt is when the question was asked,
    // the moment recall read memory, so a turn or a node that landed after it held too late.
    public static IReadOnlyList<ChainLink> Follow(QuestionResult result, IReadOnlyList<EvidenceTurn> evidence, TrialMemory? memory, DateTimeOffset? askedAt = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        var turns = evidence ?? [];
        string expected = result.ExpectedAnswer.Trim();
        var words = AnswerWords(expected);
        var links = new List<ChainLink>();

        links.Add(turns.Count == 0
            ? new ChainLink(HistoryStage, null, "The benchmark marks no turn as holding the answer.")
            : new ChainLink(HistoryStage, true, string.Join(" · ", turns.Select(turn =>
                string.Create(CultureInfo.InvariantCulture, $"Session {turn.Session}, turn {turn.Turn} ({turn.Role}): {Cut(turn.Content)}")))));

        var recorded = memory is null ? [] : turns.Select(turn => (Turn: turn, Id: memory.TranscriptIdFor(turn.IsUser, turn.Content))).ToArray();
        if (memory is null)
            links.Add(new ChainLink(TranscriptStage, null, "The trial's memory was not read."));
        else if (turns.Count == 0)
            links.Add(new ChainLink(TranscriptStage, null, string.Create(CultureInfo.InvariantCulture, $"No marked turn to look for among the trial's {memory.Turns.Count} recorded turns.")));
        else
        {
            var found = recorded.Where(pair => pair.Id is not null)
                .Select(pair => (pair.Turn, pair.Id, Row: memory.Turns.First(turn => turn.TranscriptId == pair.Id)))
                .ToArray();
            if (found.Length == 0)
                links.Add(new ChainLink(TranscriptStage, false, string.Create(CultureInfo.InvariantCulture, $"None of the {turns.Count} marked turns is among the trial's {memory.Turns.Count} recorded turns.")));
            else
            {
                bool inTime = askedAt is not { } asked || found.Any(turn => LandedBy(turn.Row.Landed ?? turn.Row.Captured, asked));
                string each = string.Join(" · ", found.Select(turn => string.Create(CultureInfo.InvariantCulture,
                    $"Session {turn.Turn.Session}, turn {turn.Turn.Turn} recorded as {turn.Id}{Timing(turn.Row.Captured, turn.Row.Landed, askedAt)}")));
                links.Add(new ChainLink(TranscriptStage, inTime, inTime ? each : $"Recorded, but none landed before the question was asked{Asked(askedAt)}: {each}"));
            }
        }

        if (memory is null)
            links.Add(new ChainLink(GraphStage, null, "The trial's memory was not read."));
        else
        {
            var made = recorded.Where(pair => pair.Id is not null)
                .SelectMany(pair => memory.PartsOf(pair.Id!, pair.Turn.IsUser ? TrialMemory.UserAuthor : TrialMemory.EveAuthor))
                .ToArray();
            // Only the marked turns' own nodes and edges count, since a node another turn made says nothing of whether this turn's fact was stored.
            var carryingParts = made.Where(part => words.Any(word => Holds(part.Source, word) || Holds(part.Target, word) || Holds(part.Type, word))).ToArray();
            var carrying = carryingParts
                .Select(part => part.IsEdge ? $"{part.Source} → {part.Type} → {part.Target}" : part.Source)
                .Distinct(StringComparer.Ordinal)
                .Take(8)
                .ToArray();
            string madeLine = string.Create(CultureInfo.InvariantCulture, $"the marked turns made {made.Length} nodes and edges");
            int inTime = askedAt is { } asked ? carryingParts.Count(part => LandedBy(part.Landed, asked)) : carryingParts.Length;
            var first = carryingParts.Min(part => part.Landed);
            string timing = askedAt is { } at && carryingParts.Length > 0
                ? string.Create(CultureInfo.InvariantCulture, $"; {inTime} of the {carryingParts.Length} landed before the question was asked{Asked(at)}")
                    + (first is { } landed ? $", the first {Relative(landed, at)}" : string.Empty)
                : string.Empty;
            // An answer the marked turns never say, a sum or a difference, is worked out at answer time, so the graph is not expected to hold it.
            bool workedOut = turns.Count > 0 && !turns.Any(turn => Says(turn.Content, expected));
            links.Add(words.Count == 0
                ? new ChainLink(GraphStage, null, $"The expected answer has no word to look for; {madeLine}.")
                : workedOut
                ? new ChainLink(GraphStage, null, $"The marked turns never say \"{expected}\", so it is worked out from them rather than stored; {madeLine}.")
                : new ChainLink(GraphStage, inTime > 0, carrying.Length > 0
                    ? $"Carrying \"{string.Join(" ", words)}\": {string.Join(" · ", carrying)}{timing}; {madeLine}."
                    : $"No node or edge the marked turns made carries \"{string.Join(" ", words)}\"; {madeLine}."));
        }

        // Packing holds only when every marked turn was packed, since the answer may need them all; the expected answer's words alone are no
        // proof, as "8" turns up in a timestamp and "road bike" in another turn. eve-documentation/DECISIONS.md#decision-packing-is-proved-by-the-marked-turn
        bool packedAnswer = Says(result.Given, expected);
        string wordsLine = packedAnswer ? $"\"{expected}\" appears in what MaaS was given" : $"\"{expected}\" does not appear in what MaaS was given";
        if (result.Given.Length == 0)
            links.Add(new ChainLink(PackedStage, false, "Recall packed nothing."));
        else if (turns.Count == 0)
            links.Add(new ChainLink(PackedStage, null, $"No turn is marked, so only the words were looked for: {wordsLine}."));
        else
        {
            var packed = turns.Where(turn => Holds(result.Given, Cut(turn.Content, 60).TrimEnd('…'))).ToArray();
            var missing = turns.Except(packed).Select(turn => string.Create(CultureInfo.InvariantCulture, $"session {turn.Session}, turn {turn.Turn}")).ToArray();
            string detail = string.Create(CultureInfo.InvariantCulture, $"{packed.Length} of the {turns.Count} marked turns were packed")
                + (missing.Length > 0 ? $"; missing {string.Join(", ", missing)}" : string.Empty)
                + (packedAnswer && missing.Length > 0 ? $"; {wordsLine}, from another turn" : string.Empty) + ".";
            links.Add(new ChainLink(PackedStage, missing.Length == 0, detail));
        }

        bool answered = Says(result.Response, expected);
        links.Add(new ChainLink(AnswerStage, answered,
            answered ? $"The answer says \"{expected}\"." : $"The answer does not say \"{expected}\": {Cut(result.Response)}"));
        return links;
    }

    // "✗ In the graph: …", one line a link, for the page and for the judge.
    public static string Lines(IReadOnlyList<ChainLink> links)
        => string.Join("\n", (links ?? []).Select(link => $"{link.Mark} {link.Stage}: {link.Detail}"));

    // The words of the expected answer worth looking for: runs of letters and digits, three or more, without case, so "Disney+" finds a node "disney".
    public static IReadOnlyList<string> AnswerWords(string expected)
        => System.Text.RegularExpressions.Regex.Matches(expected ?? string.Empty, @"[\p{L}\p{N}]+").Select(match => match.Value)
            .Where(word => word.Length >= 3)
            .Select(word => word.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    // A row that has no landing time is counted as in time, since nothing says it was late.
    private static bool LandedBy(DateTimeOffset? landed, DateTimeOffset asked) => landed is not { } at || at <= asked;

    // ", captured 2023-05-26 09:35, landed 20:08:08, 29 s before the question": captured is the benchmark's own date, landed tonight's clock.
    private static string Timing(DateTimeOffset? captured, DateTimeOffset? landed, DateTimeOffset? asked)
    {
        var parts = new List<string>();
        if (captured is { } wrote)
            parts.Add("captured " + DisplayClock.Format(wrote, "yyyy-MM-dd HH:mm"));
        if (landed is { } arrived)
            parts.Add("landed " + DisplayClock.Format(arrived, "HH:mm:ss") + (asked is { } at ? ", " + Relative(arrived, at) : string.Empty));
        return parts.Count == 0 ? string.Empty : ", " + string.Join(", ", parts);
    }

    private static string Asked(DateTimeOffset? asked)
        => asked is { } at ? " at " + DisplayClock.Format(at, "HH:mm:ss") : string.Empty;

    // "104 s before the question" or "12 s after the question".
    private static string Relative(DateTimeOffset landed, DateTimeOffset asked)
    {
        double seconds = (landed - asked).TotalSeconds;
        return string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(seconds):0} s {(seconds <= 0 ? "before" : "after")} the question");
    }

    // Whether text says the expected answer: each of its letter-and-digit runs as a whole word, so "Mindful.org." is said by "**Mindful.org**"
    // and "8" is not said by a timestamp "2023/05/28".
    public static bool Says(string? text, string expected)
    {
        var wanted = Tokens(expected);
        if (wanted.Count == 0)
            return false;
        var said = Tokens(text).ToHashSet(StringComparer.Ordinal);
        return wanted.All(said.Contains);
    }

    private static IReadOnlyList<string> Tokens(string? text)
        => System.Text.RegularExpressions.Regex.Matches(text ?? string.Empty, @"[\p{L}\p{N}]+").Select(match => match.Value.ToLowerInvariant()).ToArray();

    private static bool Holds(string? text, string part)
        => part.Length > 0 && (text ?? string.Empty).Contains(part, StringComparison.OrdinalIgnoreCase);

    private static string Cut(string? text, int length = Snippet)
    {
        string one = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return one.Length <= length ? one : one[..length] + "…";
    }
}
