using System;
using System.Collections.Generic;
using System.Globalization;

namespace maas.Data;

// One recall number kept as a Heuristics row in its Threshold column, read by Enrich on the next turn; the shape the rarity bar and the
// pack deviations share, so a third such setting is an instance rather than a class.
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

    // Bronze Padding: the transcripts before a new one shown to the live chunker, read and never chunked, so "it" or a bare "yes" can say what it
    // means. eve-documentation/DECISIONS.md#decision-a-memory-is-made-with-what-was-said-around-it
    public static RecallRankSetting BronzePadding { get; } = new(
        "chunkBronzePadding", "bronze padding", 1.0, 0.0, 3.0,
        "How many of the person's transcripts before a new one the live chunker reads beside it, both sides, to tell what words like it, " +
        "them and yes point to; they are never chunked. Zero reads none.", HeuristicStages.Chunk, whole: true);

    // Silver Padding: Re-Chunk runs after the conversation, so it can read the transcripts after a chunk's own as well as those before.
    public static RecallRankSetting SilverPaddingBefore { get; } = new(
        "chunkSilverPaddingBefore", "silver padding before", ChunkRechunking.TurnsBefore, 0.0, 5.0,
        "How many of the person's transcripts before a Bronze chunk's own Re-Chunk reads beside it to make it stand alone.", HeuristicStages.Chunk, whole: true);

    public static RecallRankSetting SilverPaddingAfter { get; } = new(
        "chunkSilverPaddingAfter", "silver padding after", 0.0, 0.0, 5.0,
        "How many of the person's transcripts after a Bronze chunk's own Re-Chunk reads beside it to make it stand alone.", HeuristicStages.Chunk, whole: true);

    public string HeuristicId { get; }
    public string Noun { get; }
    public double Default { get; }
    public double Least { get; }
    public double Most { get; }
    public string Text { get; }
    public string Stage { get; }

    // A count of transcripts is whole: 1.5 of one is refused rather than rounded where nobody sees it.
    public bool Whole { get; }

    private RecallRankSetting(string heuristicId, string noun, double defaultValue, double least, double most, string text, string stage = HeuristicStages.Enrich, bool whole = false)
    {
        Stage = stage;
        Whole = whole;
        HeuristicId = heuristicId;
        Noun = noun;
        Default = defaultValue;
        Least = least;
        Most = most;
        Text = text;
    }

    public string LiveQuery => RecallSetting.LiveQuery(HeuristicId);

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

        if (Whole && Math.Abs(value - Math.Round(value)) > 0.0001)
            return $"The {Noun} is a count of transcripts, so it must be a whole number.";

        return null;
    }

    public string AppendCommand(double value, string reason, DateTimeOffset at)
        => RecallSetting.AppendCommand(HeuristicId, Text, value.ToString("0.####", CultureInfo.InvariantCulture), reason, at, Stage);

    // The live value as a whole count, its default when none is saved, kept inside its bounds.
    public int Count(IReadOnlyList<KustoRow> rows)
        => (int)Math.Round(Math.Clamp(Read(rows)?.Value ?? Default, Least, Most), MidpointRounding.ToEven);
}
