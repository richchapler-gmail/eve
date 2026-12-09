using System;
using System.Collections.Generic;
using System.Globalization;

namespace maas.Data;

// Enrich's vector recall threshold, kept as the Heuristics row "recallSimilarity" so it is versioned, explained and
// read by Enrich on every channel the next turn, with nothing republished.
public static class RecallSimilarity
{
    public const string HeuristicId = "recallSimilarity";

    // Cosine similarity runs from -1 to 1, and only a positive closeness means anything for recall.
    public const double Least = 0.0;
    public const double Most = 1.0;

    // What RankTurns packs at until a version is saved, the one default Enrich and Enrich Settings share.
    public const double Default = 0.5;

    public const string Text =
        "The least cosine similarity a past turn's prompt or response must reach with the current prompt for Enrich to pack it. " +
        "Enrich ranks every past turn by similarity and shows the top five whichever side of this they fall.";

    public static string LiveQuery { get; } = RecallSetting.LiveQuery(HeuristicId);

    public sealed record Version(double Threshold, DateTimeOffset? Timestamp, string Reason, string Source);

    public static Version? Read(IReadOnlyList<KustoRow> rows)
    {
        foreach (var row in rows)
        {
            if (double.TryParse(row.Text("Threshold"), NumberStyles.Float, CultureInfo.InvariantCulture, out double threshold))
                return new Version(threshold, row.Time("Timestamp"), row.Text("Reason") ?? string.Empty, row.Text("Source") ?? string.Empty);
        }

        return null;
    }

    // Null when the typed value can be saved; otherwise the sentence the pane shows.
    public static string? Problem(string typed, string reason, Version? live, out double threshold)
    {
        threshold = 0;

        if (string.IsNullOrWhiteSpace(reason))
            return HeuristicEdit.ReasonRequired;

        if (!double.TryParse(typed?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out threshold))
            return $"\"{typed}\" is not a number, so the threshold cannot be saved.";

        if (threshold < Least || threshold > Most)
            return $"The threshold is a cosine similarity, so it must be between {Least:0.0} and {Most:0.0}.";

        if (live is not null && Math.Abs(live.Threshold - threshold) < 0.0001)
            return "Nothing was saved: this is the threshold that is already live.";

        return null;
    }

    // One version row, appended; Stage and Purpose say Enrich packs with it.
    public static string AppendCommand(double threshold, string reason, DateTimeOffset at)
        => RecallSetting.AppendCommand(HeuristicId, Text, threshold.ToString("0.####", CultureInfo.InvariantCulture), reason, at);
}
