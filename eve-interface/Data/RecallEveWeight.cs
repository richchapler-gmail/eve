using System;
using System.Collections.Generic;
using System.Globalization;

namespace maas.Data;

// How much a word Eve said counts in recall against the same word the user said, kept as the Heuristics row "recallEveWeight" in its Threshold
// column, so it is versioned, explained and read by Enrich on every channel the next turn. eve-documentation/DECISIONS.md#decision-recall-weighs-who-said-it
public static class RecallEveWeight
{
    public const string HeuristicId = "recallEveWeight";

    // The user's words count 1; at 0 Eve's words are not counted at all, and above 1 they would outrank the user's, which recall never wants.
    public const double Least = 0.0;
    public const double Most = 1.0;

    // What RankTurns weighs at until a version is saved: both speakers count the same.
    public const double Default = 1.0;

    public const string Text =
        "How much a word MaaS said counts in recall against the same word said by the user, which counts 1. A noun match weighs each shared noun " +
        "by who said it, and a turn's response similarity is multiplied by it; at 1 both count the same, at 0 MaaS's words are not counted.";

    public static string LiveQuery { get; } = RecallSetting.LiveQuery(HeuristicId);

    public sealed record Version(double Weight, DateTimeOffset? Timestamp, string Reason, string Source);

    public static Version? Read(IReadOnlyList<KustoRow> rows)
    {
        foreach (var row in rows)
        {
            if (double.TryParse(row.Text("Threshold"), NumberStyles.Float, CultureInfo.InvariantCulture, out double weight))
                return new Version(weight, row.Time("Timestamp"), row.Text("Reason") ?? string.Empty, row.Text("Source") ?? string.Empty);
        }

        return null;
    }

    // True when the typed value is the weight already in force, live or default, so Save leaves it alone.
    public static bool IsUnchanged(string typed, Version? live)
        => double.TryParse(typed?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double weight)
           && Math.Abs(weight - (live?.Weight ?? Default)) < 0.0001;

    // Null when the typed value can be saved; otherwise the sentence the pane shows.
    public static string? Problem(string typed, string reason, out double weight)
    {
        weight = 0;

        if (string.IsNullOrWhiteSpace(reason))
            return HeuristicEdit.ReasonRequired;

        if (!double.TryParse(typed?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out weight))
            return $"\"{typed}\" is not a number, so the weight cannot be saved.";

        if (weight < Least || weight > Most)
            return $"The weight is MaaS's share of a word's count, so it must be between {Least:0.0} and {Most:0.0}.";

        return null;
    }

    public static string AppendCommand(double weight, string reason, DateTimeOffset at)
        => RecallSetting.AppendCommand(HeuristicId, Text, weight.ToString("0.####", CultureInfo.InvariantCulture), reason, at);
}
