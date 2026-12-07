using System;
using System.Collections.Generic;
using System.Globalization;

namespace eve.Data;

// One recall number kept as a Heuristics row in its Threshold column, read by Enrich on the next turn; the shape the rarity bar, the
// pack deviations and the most chunks packed share, so another such setting is an instance rather than a class.
public sealed class RecallRankSetting
{
    // The share of turns a word is found in counts only near-exact matches, since at the pack bar every word is in every turn and every weight is the same.
    public static RecallRankSetting RarityBar { get; } = new(
        "recallRarityBar", "rarity bar", 0.9, 0.0, 1.0,
        "The least similarity at which a word counts as found in a past turn when recall weighs how rare the word is. A word found in fewer turns " +
        "weighs more; set below the similarity threshold, every word is found everywhere and every word weighs the same.");

    // Zero packs by Most Transcripts Packed alone; above zero a turn packs only when its Word Sum stands that many deviations over the mean.
    public static RecallRankSetting PackDeviations { get; } = new(
        "recallPackDeviations", "pack deviations", 1.0, 0.0, 3.0,
        "How far over the mean Word Sum of every scored turn, in standard deviations, a turn must stand to be packed. Zero packs by Most " +
        "Transcripts Packed alone; the cap still applies above zero.");

    // The most chunks recall packs, the closest first, five until a version is saved; a chunk is one fact, so five is a short prompt.
    public static RecallRankSetting PackedChunks { get; } = new(
        "recallPackedChunks", "most chunks packed", 5, 1, 50,
        "The most chunks Enrich packs into one prompt, the closest to the prompt first, each at least the chunk bar; the rest are left out.");

    public string HeuristicId { get; }
    public string Noun { get; }
    public double Default { get; }
    public double Least { get; }
    public double Most { get; }
    public string Text { get; }

    private RecallRankSetting(string heuristicId, string noun, double defaultValue, double least, double most, string text)
    {
        HeuristicId = heuristicId;
        Noun = noun;
        Default = defaultValue;
        Least = least;
        Most = most;
        Text = text;
    }

    public string LiveQuery => RecallSetting.LiveQuery(HeuristicId);

    // The live value inside a query, or the default when none is saved.
    public string LiveValueKql
        => $"toreal(coalesce(toscalar({EveTables.Heuristics} | where Id == {KustoText.Quote(HeuristicId)} | summarize arg_max(Timestamp, Threshold, Retired) | where Retired == false | project Threshold), real({Default.ToString("0.0###", CultureInfo.InvariantCulture)})))";

    public sealed record Version(double Value, DateTimeOffset? Timestamp, string Reason, string Source);

    public Version? Read(IReadOnlyList<KustoRow> rows)
    {
        foreach (var row in rows)
        {
            if (double.TryParse(row.Text("Threshold"), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                return new Version(value, row.Time("Timestamp"), row.Text("Reason") ?? string.Empty, row.Text("Source") ?? string.Empty);
        }

        return null;
    }

    public bool IsUnchanged(string typed, Version? live)
        => double.TryParse(typed?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
           && Math.Abs(value - (live?.Value ?? Default)) < 0.0001;

    // Null when the typed value can be saved; otherwise the sentence the pane shows.
    public string? Problem(string typed, string reason, out double value)
    {
        value = 0;

        if (string.IsNullOrWhiteSpace(reason))
            return HeuristicEdit.ReasonRequired;

        if (!double.TryParse(typed?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return $"\"{typed}\" is not a number, so the {Noun} cannot be saved.";

        if (value < Least || value > Most)
            return $"The {Noun} must be from {Least.ToString("0.0", CultureInfo.InvariantCulture)} to {Most.ToString("0.0", CultureInfo.InvariantCulture)}.";

        return null;
    }

    public string AppendCommand(double value, string reason, DateTimeOffset at)
        => RecallSetting.AppendCommand(HeuristicId, Text, value.ToString("0.####", CultureInfo.InvariantCulture), reason, at);
}
