using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// One past turn as enrich_prompt weighed it: packed, the turn before one, cut by the cap, or not picked, and in plain words why.
public sealed record PackCandidate(
    string Outcome,
    string Reason,
    string TurnId,
    DateTimeOffset? Timestamp,
    string Prompt,
    string Response,
    string Precedes,
    int? PackOrder,
    string Noun,
    int? MeaningRank,
    double? Similarity,
    int? Hop = null)
{
    public bool Packed => Outcome is PackOutcome.Packed or PackOutcome.TurnBefore;

    // How RankTurns ranked it, for a packed or cut turn; none for a turn before or one the bar filtered out.
    public PackRanking? Ranking { get; init; }
}

// One box of the Packed Prompt row's turns: a turn, and the turns before it that were packed so it reads with what led to it.
public sealed record PackGroup(PackCandidate Turn, IReadOnlyList<PackCandidate> Before);

// How a packed turn's outcome is named, grouped with the turns before it, filtered and badged, wherever packing is shown.
public static class PackOutcome
{
    public const string Packed = "packed";
    public const string TurnBefore = "turn before";
    public const string Cut = "cut";
    public const string NotPicked = "not picked";

    // The noun that scored the turn and its score, each a column of their own, "0.370 (#3)" for meaning, or empty where the turn has none.

    public static string MeaningCell(PackCandidate candidate)
        => candidate.Similarity is double similarity ? $"{similarity.ToString("0.000", CultureInfo.InvariantCulture)} (#{candidate.MeaningRank?.ToString(CultureInfo.InvariantCulture)})" : string.Empty;

    // The turns as the page draws them: each packed turn with the turns before it inside its box, as Run draws a packed prompt, then the rest as
    // RankTurns ordered them. A turn packed as the turn before another is not listed again as not picked, since it was packed.
    public static IReadOnlyList<PackGroup> Grouped(IReadOnlyList<PackCandidate> candidates)
    {
        var before = candidates.Where(candidate => candidate.Outcome == TurnBefore).ToLookup(candidate => candidate.Precedes, StringComparer.Ordinal);
        var packedBefore = candidates.Where(candidate => candidate.Outcome == TurnBefore).Select(candidate => candidate.TurnId).ToHashSet(StringComparer.Ordinal);
        var groups = new List<PackGroup>();
        var placed = new HashSet<PackCandidate>();
        foreach (var candidate in candidates.Where(candidate => candidate.Outcome != TurnBefore))
        {
            if (!candidate.Packed && packedBefore.Contains(candidate.TurnId))
                continue;
            var leadIns = before[candidate.TurnId].ToArray();
            placed.UnionWith(leadIns);
            groups.Add(new PackGroup(candidate, leadIns));
        }
        // A turn before whose packed turn is not among the rows still shows, after the rest.
        groups.AddRange(candidates.Where(candidate => candidate.Outcome == TurnBefore && !placed.Contains(candidate)).Select(candidate => new PackGroup(candidate, [])));
        return groups;
    }

    // The groups whose outcome is ticked; a turn before shown on its own counts as packed, since it was, and one the cap cut as not picked, since
    // it was not packed.
    public static IReadOnlyList<PackGroup> Shown(IReadOnlyList<PackGroup> groups, bool packed, bool notPicked)
        => groups.Where(group => group.Turn.Outcome is Packed or TurnBefore ? packed : notPicked).ToArray();

    // The corner badge of a packed turn or a turn before, as Run badges a packed prompt: "PACKED · 0.147", "TURN BEFORE · 0.099".
    public static string BadgeText(PackCandidate candidate)
    {
        string score = candidate.Similarity is double similarity ? similarity.ToString("0.000", CultureInfo.InvariantCulture) : string.Empty;
        return new TurnScore(score, true, candidate.Outcome == TurnBefore).BadgeText;
    }
}
