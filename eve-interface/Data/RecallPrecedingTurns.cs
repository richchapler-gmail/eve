using System;
using System.Collections.Generic;
using System.Globalization;

namespace maas.Data;

// How many turns before each packed turn are packed with it, kept as the Heuristics row "recallPrecedingTurns" in its Threshold column, so
// Enrich and RankTurns read it on the next turn with nothing republished.
public static class RecallPrecedingTurns
{
    public const string HeuristicId = "recallPrecedingTurns";

    // None until a version is saved, so a turn is packed alone.
    public const int Default = 0;
    public const int Least = 0;
    public const int Most = 5;

    public const string Text =
        "How many turns before each packed turn, in its own conversation, are packed with it, so an answer reads with the lines that led to it. " +
        "They do not count against the cap.";

    public static string LiveQuery { get; } = RecallSetting.LiveQuery(HeuristicId);

    public sealed record Version(int Count, DateTimeOffset? Timestamp, string Reason, string Source);

    public static Version? Read(IReadOnlyList<KustoRow> rows)
    {
        foreach (var row in rows)
        {
            if (double.TryParse(row.Text("Threshold"), NumberStyles.Float, CultureInfo.InvariantCulture, out double count))
                return new Version((int)Math.Round(count, MidpointRounding.ToEven), row.Time("Timestamp"), row.Text("Reason") ?? string.Empty, row.Text("Source") ?? string.Empty);
        }

        return null;
    }

    public static bool IsUnchanged(string typed, Version? live)
        => int.TryParse(typed?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) && count == (live?.Count ?? Default);

    // Null when the typed value can be saved; otherwise the sentence the pane shows.
    public static string? Problem(string typed, string reason, out int count)
    {
        count = 0;

        if (string.IsNullOrWhiteSpace(reason))
            return HeuristicEdit.ReasonRequired;

        if (!int.TryParse(typed?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out count))
            return $"\"{typed}\" is not a whole number, so the turns before cannot be saved.";

        if (count < Least || count > Most)
            return $"The turns before are a count, so they must be from {Least} to {Most}.";

        return null;
    }

    public static string AppendCommand(int count, string reason, DateTimeOffset at)
        => RecallSetting.AppendCommand(HeuristicId, Text, count.ToString(CultureInfo.InvariantCulture), reason, at);

    // The live count in KQL, or the default when no version is saved.
    public static string LiveValueKql
        => $"toint(coalesce(toscalar({EveTables.Heuristics} | where Id == {KustoText.Quote(HeuristicId)} | summarize arg_max(Timestamp, Threshold, Retired) | where Retired == false | project Threshold), real({Default})))";
}
