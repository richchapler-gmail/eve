using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// One of the person's memories as the chunk pile read it: its cosine with each Prompt Chunk, in the order said.
public sealed record ChunkCandidate(string TurnId, int Position, DateTimeOffset? Said, string Chunk, string Kind, IReadOnlyList<double> PromptSimilarities)
{
    // The Bronze chunks it stands on, its own key for a Bronze one.
    public IReadOnlyList<string> Evidence { get; init; } = [];

    // Every turn a Silver or Gold row stands on; empty for a Bronze chunk, which stands on TurnId alone.
    public IReadOnlyList<string> TurnIds { get; init; } = [];

    public double Closest => PromptSimilarities.DefaultIfEmpty(0).Max();
}

// One entry of the recall list: a memory, the cosine it is sorted by and that cosine as written for a reader.
public sealed record RecallEntry(string TurnId, int Position, double Score, string Equation);

// What the list packed: the chunks, and every entry with whether it was packed and why not.
public sealed record RecallPacked(IReadOnlyList<RecalledChunk> Chunks, IReadOnlyList<(RecallEntry Entry, bool Packed, string Why)> Entries);

// The recall list: each Prompt Chunk against each memory by cosine alone, and one test for every one of them.
// decision-recall-uses-only-what-the-recall-rule-set-shows
public static class RecallList
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // What matches a memory, as Transcripts names it.
    public const string CosineSimilarity = "Cosine Similarity";

    // How far over the mean of a Prompt Chunk's scores a memory must stand.
    public const double PackDeviations = 2;

    // Under this many scores a mean and its spread say little, so a small memory packs by the bar and the cap alone.
    public const int FewestToMeasure = 30;

    // The mean plus two standard deviations of every score a Prompt Chunk was given; zero where there is too little to measure.
    public static double Line(ScoreSpread? spread, IReadOnlyList<RecallRule>? rules = null)
        => !(rules ?? RecallRules.All).Contains(RecallRules.StandsOut) || spread is null
            || (spread.Count < FewestToMeasure && (rules ?? RecallRules.All).Contains(RecallRules.EnoughToMeasure)) ? 0 : Math.Min(1, Math.Round(spread.Mean + PackDeviations * spread.Deviation, 4));

    // For each Prompt Chunk, the cap closest memories at its line and at the bar or over. One that two want stands once, under the closer; what a
    // matching one was made from is left out; the closest are placed first, and a tie goes to the purer tier, then to the most said. Each acts only while RecallRules lists it. decision-each-prompt-chunk-is-recalled-for
    public static RecallPacked Pack(IReadOnlyList<ChunkCandidate> chunks, IReadOnlyList<ScoreSpread> spreads, int promptChunks, double bar, int cap, IReadOnlyList<RecallRule>? rules = null)
    {
        bool Has(RecallRule rule) => (rules ?? RecallRules.All).Contains(rule);
        int each = Math.Max(1, promptChunks);
        var lines = Enumerable.Range(0, each).Select(index => Line(index < spreads.Count ? spreads[index] : null, rules)).ToArray();
        var room = Enumerable.Repeat(cap, each).ToArray();
        var packed = new List<(RecalledChunk Chunk, RecallEntry Entry)>();
        var stands = new HashSet<ChunkCandidate>(ReferenceEqualityComparer.Instance);
        var why = new Dictionary<ChunkCandidate, string>(ReferenceEqualityComparer.Instance);
        var covered = Covered((chunks ?? []).Where(chunk => Enumerable.Range(0, each).Any(index => (!Has(RecallRules.Bar) || Score(chunk, index) >= bar) && Score(chunk, index) >= lines[index])));
        foreach (var (chunk, index, score) in (chunks ?? []).SelectMany(chunk => Enumerable.Range(0, each).Select(index => (Chunk: chunk, Index: index, Score: Score(chunk, index))))
            .OrderByDescending(pair => pair.Score).ThenBy(pair => Has(RecallRules.PurerFirst) ? ChunkRecall.Tier(pair.Chunk.Position) : 0)
            .ThenBy(pair => Has(RecallRules.MostSaidFirst) ? ChunkRecall.Rank(pair.Chunk.Position) : 0)
            .ThenBy(pair => pair.Chunk.TurnId, StringComparer.Ordinal).ThenBy(pair => pair.Index))
        {
            if (Has(RecallRules.OnceOnly) && stands.Contains(chunk))
                continue;
            // Which Prompt Chunk it came closest to, so the page shows it dropped under that one.
            string where = each > 1 ? $" for Prompt Chunk {index + 1}" : string.Empty;
            string left = Has(RecallRules.Bar) && score < bar ? $"under the {Text(bar)} bar" + where
                : score < lines[index] ? each > 1 ? $"under Prompt Chunk {index + 1}'s line of {Text(lines[index])}" : $"under the line of {Text(lines[index])}"
                : Has(RecallRules.Hides) && covered.Contains(chunk) ? "its parent came back" + where
                : Has(RecallRules.MostPacked) && room[index] <= 0 ? $"past the {cap} packed" + where : string.Empty;
            if (left.Length > 0)
            {
                // The first reason is its closest Prompt Chunk's.
                why.TryAdd(chunk, left);
                continue;
            }
            room[index]--;
            var entry = new RecallEntry(chunk.TurnId, chunk.Position, score, Equation(chunk, index, each));
            stands.Add(chunk);
            packed.Add((new RecalledChunk(chunk.TurnId, chunk.Said, chunk.Chunk, score, chunk.Kind)
            {
                Reason = $"prompt {Text(score)}", PromptScore = score, Equation = entry.Equation, MatchReason = CosineSimilarity,
                Tier = ChunkRecall.TierName(chunk.Position), PromptChunk = each > 1 ? index + 1 : 0,
                LeftOut = Has(RecallRules.Hides) ? LeftOut(chunk, covered) : MemoriesByTier.None,
            }, entry));
        }
        var missed = (chunks ?? []).Where(chunk => !stands.Contains(chunk)).OrderByDescending(chunk => chunk.Closest).ThenBy(chunk => ChunkRecall.Tier(chunk.Position))
            .Select(chunk => (new RecallEntry(chunk.TurnId, chunk.Position, chunk.Closest, Equation(chunk, Home(chunk), each)), false, why.GetValueOrDefault(chunk, string.Empty)));
        return new RecallPacked(packed.Select(item => item.Chunk).ToList(), [.. packed.Select(item => (item.Entry, true, string.Empty)), .. missed]);
    }

    // Matched in the page's order, Gold 1st, Silver 2nd, Bronze 3rd: a memory whose parent matches is not brought back beside it, whichever is closer. A parent
    // stands on every Bronze chunk of its child. decision-recall-uses-only-what-the-recall-rule-set-shows
    private static HashSet<ChunkCandidate> Covered(IEnumerable<ChunkCandidate> matching)
    {
        var covered = new HashSet<ChunkCandidate>(ReferenceEqualityComparer.Instance);
        var above = new List<HashSet<string>>();
        foreach (var tier in matching.Where(chunk => chunk.Evidence.Count > 0).GroupBy(chunk => ChunkRecall.Tier(chunk.Position)).OrderBy(tier => tier.Key))
        {
            covered.UnionWith(tier.Where(chunk => above.Any(from => chunk.Evidence.All(from.Contains))));
            above.AddRange(tier.Select(chunk => chunk.Evidence.ToHashSet(StringComparer.Ordinal)).ToArray());
        }
        return covered;
    }

    // The memories that matched and stayed out because this one, made from them, was packed.
    private static MemoriesByTier LeftOut(ChunkCandidate kept, IEnumerable<ChunkCandidate> covered)
    {
        var from = covered.Where(chunk => ChunkRecall.Tier(chunk.Position) > ChunkRecall.Tier(kept.Position) && chunk.Evidence.All(kept.Evidence.Contains))
            .ToLookup(chunk => ChunkRecall.TierName(chunk.Position));
        return new(from[ChunkTiers.Silver].Count(), from[ChunkTiers.Bronze].Count());
    }

    private static double Score(ChunkCandidate chunk, int index) => index < chunk.PromptSimilarities.Count ? chunk.PromptSimilarities[index] : 0;

    private static int Home(ChunkCandidate chunk) => Math.Max(0, chunk.PromptSimilarities.ToList().IndexOf(chunk.Closest));

    // The score as written: "S = cos(P, M) = 0.62", or for several Prompt Chunks its cosine with each and the one it was packed for,
    // "Sᵢ = 0.62, 0.41, 0.1 | S1 = 0.62", which PromptChunkSums reads back.
    private static string Equation(ChunkCandidate chunk, int index, int each)
        => each == 1 ? $"S = cos(P, M) = {Text(Score(chunk, 0))}"
            : $"Sᵢ = {string.Join(", ", Enumerable.Range(0, each).Select(other => Text(Score(chunk, other))))} | S{index + 1} = {Text(Score(chunk, index))}";

    private static string Text(double value) => value.ToString("0.####", Invariant);
}
