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
