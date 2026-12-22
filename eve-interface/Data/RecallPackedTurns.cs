using System;
using System.Collections.Generic;
using System.Globalization;

namespace maas.Data;

// The most memories Enrich packs for each Prompt Chunk, kept as the Heuristics row "recallPackedTurns" in its Threshold column,
// so it is versioned, explained and read by Enrich on every channel the next turn, with nothing republished.
public static class RecallPackedTurns
{
    public const string HeuristicId = "recallPackedTurns";

    // Enrich packs three for each until a version is saved; it never packs none, because a cap of zero is memory switched off by another name.
    public const int Default = 3;
    public const int Least = 1;
    public const int Most = 20;

    public const string Text =
        "The most memories Enrich packs for each Prompt Chunk: the best of its recall list, each scored by its words or by how close the Prompt Chunk " +
        "came; the rest are cut and shown as cut.";

    public static string LiveQuery { get; } = RecallSetting.LiveQuery(HeuristicId);

    public sealed record Version(int Cap, DateTimeOffset? Timestamp, string Reason, string Source);

    public static Version? Read(IReadOnlyList<KustoRow> rows)
    {
        foreach (var row in rows)
        {
            if (double.TryParse(row.Text("Threshold"), NumberStyles.Float, CultureInfo.InvariantCulture, out double cap))
                return new Version((int)Math.Round(cap, MidpointRounding.ToEven), row.Time("Timestamp"), row.Text("Reason") ?? string.Empty, row.Text("Source") ?? string.Empty);
        }

        return null;
    }

    // True when the typed value is the cap already in force, live or default, so Save leaves it alone.
    public static bool IsUnchanged(string typed, Version? live)
        => int.TryParse(typed?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int cap) && cap == (live?.Cap ?? Default);

    // Null when the typed value can be saved; otherwise the sentence the pane shows.
    public static string? Problem(string typed, string reason, out int cap)
    {
        cap = 0;

        if (string.IsNullOrWhiteSpace(reason))
            return HeuristicEdit.ReasonRequired;

        if (!int.TryParse(typed?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out cap))
            return $"\"{typed}\" is not a whole number, so the cap cannot be saved.";

        if (cap < Least || cap > Most)
            return $"The cap is a count of memories, so it must be from {Least} to {Most}.";

        return null;
    }

    // One version row, appended; Stage and Purpose say Enrich packs with it.
    public static string AppendCommand(int cap, string reason, DateTimeOffset at)
        => RecallSetting.AppendCommand(HeuristicId, Text, cap.ToString(CultureInfo.InvariantCulture), reason, at);
}
