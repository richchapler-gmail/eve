using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One prompt word's best score against one chunk: against the chunk's whole vector, or against a noun or place the chunk says.
public sealed record ChunkTerm(string Noun, double Similarity, string Matched);

// One of the person's chunks as the chunk pile read it: how close the whole prompt came, and each prompt word's best match in it.
public sealed record ChunkCandidate(string TurnId, int Position, DateTimeOffset? Said, string Chunk, string Kind, double PromptSimilarity, IReadOnlyList<ChunkTerm> Terms)
{
    // A Bronze chunk Re-Chunk has not yet read and no Silver row stands on, so it is packed with the turns said before its own.
    public bool Unrefined { get; init; }

    // How close each Prompt Chunk came, in the order said; empty for a prompt of one chunk.
    public IReadOnlyList<double> PromptSimilarities { get; init; } = [];
}

// One entry of the recall list: a transcript or a chunk, the score it is sorted by and what earned it.
public sealed record RecallEntry(string TurnId, int? Position, double Score, string By)
{
    public bool IsChunk => Position is not null;

    // Both comparisons it was scored by, so a reader sees the one it lost as well as the one it won.
    public double WordScore { get; init; }
    public double PromptScore { get; init; }

    // How its score was made, with its own numbers in: see RecallList.Equation.
    public string Equation { get; init; } = string.Empty;
}

// What the list packed: the transcripts' turn ids in order, the chunks, and every entry over the bar with whether it was packed and why not.
public sealed record RecallPacked(IReadOnlyList<string> TurnIds, IReadOnlyList<RecalledChunk> Chunks, IReadOnlyList<(RecallEntry Entry, bool Packed, string Why)> Entries);

// The recall list, three comparisons on even footing: by words, the prompt's nouns and places against each transcript and each chunk; by chunk,
// the whole prompt against each chunk; and by transcript, the whole prompt against each transcript; every one by vector, each candidate scored by
// its best, and the best of the whole list packed. eve-documentation/DECISIONS.md#decision-recall-is-one-list-of-transcripts-and-chunks
public static class RecallList
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // A Word Sum as a share of what every prompt word could add, so it reads on the same 0 to 1 as a cosine: each word's best similarity times its
    // rarity weight, over the sum of the weights.
    public static double WordScore(IEnumerable<(string Noun, double Similarity)> terms, IReadOnlyDictionary<string, double> weights)
    {
        double whole = weights.Values.Sum();
        if (whole <= 0)
            return 0;
        var best = (terms ?? []).GroupBy(term => term.Noun, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Max(term => term.Similarity), StringComparer.Ordinal);
        return Math.Round(weights.Sum(weight => (best.TryGetValue(weight.Key, out double similarity) ? similarity : 0) * weight.Value) / whole, 4);
    }

    // Each word's rarity among the chunks, as RankTurns weighs it among turns: one over the share of chunks, as a percent, it clears the rarity bar in.
    public static IReadOnlyDictionary<string, double> ChunkWeights(IReadOnlyList<ChunkCandidate> chunks, IEnumerable<string> nouns, double rarityBar,
        IReadOnlyDictionary<string, double>? nounShares = null)
    {
        int total = Math.Max(chunks.Count, 1);
        return (nouns ?? []).Distinct(StringComparer.Ordinal).ToDictionary(noun => noun, noun =>
        {
            int found = chunks.Count(chunk => chunk.Terms.Any(term => term.Noun == noun && term.Similarity >= rarityBar));
            double share = Math.Round(100.0 * Math.Max(found, 1) / total, 2);
            double agreement = nounShares is not null && nounShares.TryGetValue(noun, out double agreed) ? agreed : 1.0;
            return Math.Round(agreement / share, 6);
        }, StringComparer.Ordinal);
    }

    // A chunk's entry: the better of its Word Score and how close the whole prompt came.
    public static RecallEntry Chunk(ChunkCandidate chunk, IReadOnlyDictionary<string, double> weights)
    {
        double words = WordScore(chunk.Terms.Select(term => (term.Noun, term.Similarity)), weights);
        return Best(chunk.TurnId, chunk.Position, words, WordsBy(chunk.Terms.Select(term => (term.Noun, term.Similarity))), chunk.PromptSimilarity)
            with { Equation = Equation(chunk.Terms.Select(term => (term.Noun, term.Similarity)), weights, chunk.PromptSimilarity) };
    }

    // The score written as its sum, each matched word's best similarity s times its rarity ρ over every word's ρ, beside the prompt's cosine P, so a
    // reader can redo it: "W = (0.8200·3.1000 + 0.4000·0.9000) / 4.0000 = 0.7255 | P = 0.6100 | S = max(W, P) = 0.7255". A word that matched nothing adds 0.
    public static string Equation(IEnumerable<(string Noun, double Similarity)> terms, IReadOnlyDictionary<string, double> weights, double prompt)
    {
        double whole = weights.Values.Sum();
        var best = (terms ?? []).GroupBy(term => term.Noun, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Max(term => term.Similarity), StringComparer.Ordinal);
        var parts = weights.Where(weight => best.ContainsKey(weight.Key)).OrderByDescending(weight => best[weight.Key] * weight.Value)
            .Select(weight => $"{Text(best[weight.Key])}·{Text(weight.Value)}").ToList();
        double words = WordScore(best.Select(pair => (pair.Key, pair.Value)), weights);
        string sum = parts.Count == 0 ? "0" : parts.Count == 1 ? parts[0] : $"({string.Join(" + ", parts)})";
        return $"W = {sum} / {Text(whole)} = {Text(words)} | P = {Text(prompt)} | S = max(W, P) = {Text(Math.Max(words, prompt))}";
    }

    // A transcript's entry: the better of its Word Score, read from the Word Sum RankTurns gave it, and how close the whole prompt came.
    public static RecallEntry Transcript(string turnId, double? wordScore, string wordsBy, double? promptSimilarity)
        => Best(turnId, null, wordScore ?? 0, wordsBy, promptSimilarity ?? 0);

    private static RecallEntry Best(string turnId, int? position, double words, string wordsBy, double prompt)
        => (words >= prompt
            ? new RecallEntry(turnId, position, words, $"Word Score {Text(words)}{(wordsBy.Length > 0 ? " by " + wordsBy : string.Empty)}")
            : new RecallEntry(turnId, position, Math.Round(prompt, 4), $"prompt {Text(prompt)}"))
            with { WordScore = Math.Round(words, 4), PromptScore = Math.Round(prompt, 4) };

    // The words that found a candidate, closest first, three at most.
    public static string WordsBy(IEnumerable<(string Noun, double Similarity)> terms)
        => string.Join(", ", (terms ?? []).GroupBy(term => term.Noun, StringComparer.Ordinal)
            .Select(group => (Noun: group.Key, Similarity: group.Max(term => term.Similarity)))
            .OrderByDescending(term => term.Similarity).Take(3).Select(term => $"{term.Noun} {Text(term.Similarity)}"));

    // The list sorted highest first and the best cap of it packed, transcripts and chunks alike, nothing under the bar; a chunk of a transcript
    // already packed, or a transcript one of whose chunks is, adds nothing and is passed over.
    public static RecallPacked Pack(IReadOnlyList<RecallEntry> entries, IReadOnlyList<ChunkCandidate> chunks, double bar, int cap)
    {
        var byKey = (chunks ?? []).GroupBy(chunk => (chunk.TurnId, chunk.Position)).ToDictionary(group => group.Key, group => group.First());
        var turnIds = new List<string>();
        var packedChunks = new List<RecalledChunk>();
        var chunkTurns = new HashSet<string>(StringComparer.Ordinal);
        var listed = new List<(RecallEntry, bool, string)>();
        // One entry a candidate, its best; a tie goes to a chunk over a transcript, then to the purer tier, Gold, Silver, Bronze.
        foreach (var entry in (entries ?? []).GroupBy(entry => (entry.TurnId, entry.Position)).Select(group => group.OrderByDescending(entry => entry.Score).First())
                     .OrderByDescending(entry => entry.Score).ThenBy(entry => entry.IsChunk ? 0 : 1).ThenBy(entry => entry.Position is int at ? ChunkRecall.Tier(at) : 3)
                     .ThenBy(entry => entry.TurnId, StringComparer.Ordinal))
        {
            if (entry.Score < bar)
            {
                listed.Add((entry, false, $"under the {Text(bar)} bar"));
                continue;
            }
            if (turnIds.Count + packedChunks.Count >= cap)
            {
                listed.Add((entry, false, $"past the {cap} packed"));
                continue;
            }
            if (entry.IsChunk)
            {
                if (turnIds.Contains(entry.TurnId))
                {
                    listed.Add((entry, false, "its transcript is packed"));
                    continue;
                }
                var chunk = byKey[(entry.TurnId, entry.Position!.Value)];
                packedChunks.Add(new RecalledChunk(chunk.TurnId, chunk.Said, chunk.Chunk, entry.Score, chunk.Kind) { Reason = entry.By, WordScore = entry.WordScore, PromptScore = entry.PromptScore, Equation = entry.Equation, Tier = ChunkRecall.TierName(chunk.Position), Unrefined = chunk.Unrefined });
                chunkTurns.Add(chunk.TurnId);
                listed.Add((entry, true, string.Empty));
                continue;
            }
            if (chunkTurns.Contains(entry.TurnId))
            {
                listed.Add((entry, false, "its chunk is packed"));
                continue;
            }
            turnIds.Add(entry.TurnId);
            listed.Add((entry, true, string.Empty));
        }
        return new RecallPacked(turnIds, packedChunks, listed);
    }

    // The words each Prompt Chunk says, in the order said; a word none says, one the parse spelled its own way, counts in every one.
    public static IReadOnlyList<IReadOnlySet<string>> WordsOfEach(IReadOnlyList<string> promptChunks, IEnumerable<string> words)
    {
        var said = promptChunks.Select(_ => new HashSet<string>(StringComparer.Ordinal)).ToArray();
        foreach (string word in words.Distinct(StringComparer.Ordinal))
        {
            var sayers = Enumerable.Range(0, promptChunks.Count).Where(index => ChunkPrompt.Says(promptChunks[index], word)).ToList();
            foreach (int index in sayers.Count > 0 ? sayers : Enumerable.Range(0, promptChunks.Count))
                said[index].Add(word);
        }
        return said;
    }

    // The pile as one Prompt Chunk sees it: how close that chunk came, and only the words it says.
    public static IReadOnlyList<ChunkCandidate> For(IReadOnlyList<ChunkCandidate> chunks, int index, IReadOnlySet<string> words)
        => chunks.Select(chunk => chunk with
        {
            PromptSimilarity = index < chunk.PromptSimilarities.Count ? chunk.PromptSimilarities[index] : 0,
            Terms = chunk.Terms.Where(term => words.Contains(term.Noun)).ToArray(),
        }).ToArray();

    // The best cap of each Prompt Chunk's own list, in the order said, a memory packed once: one an earlier chunk took leaves room for the next best.
    // eve-documentation/DECISIONS.md#decision-each-prompt-chunk-is-recalled-for
    public static RecallPacked PackEach(IReadOnlyList<IReadOnlyList<RecallEntry>> lists, IReadOnlyList<ChunkCandidate> chunks, double bar, int cap)
    {
        var taken = new HashSet<(string, int?)>();
        var packedChunks = new List<RecalledChunk>();
        var listed = new List<(RecallEntry Entry, bool Packed, string Why)>();
        for (int index = 0; index < lists.Count; index++)
        {
            var packed = Pack(lists[index].Where(entry => !taken.Contains((entry.TurnId, entry.Position))).ToList(), chunks, bar, cap);
            packedChunks.AddRange(packed.Chunks.Select(chunk => chunk with { PromptChunk = index + 1 }));
            taken.UnionWith(packed.Entries.Where(item => item.Packed).Select(item => (item.Entry.TurnId, item.Entry.Position)));
            listed.AddRange(packed.Entries);
        }
        var entries = listed.GroupBy(item => (item.Entry.TurnId, item.Entry.Position))
            .Select(group => group.OrderByDescending(item => item.Packed).ThenByDescending(item => item.Entry.Score).First())
            .OrderByDescending(item => item.Entry.Score).ToList();
        return new RecallPacked([], packedChunks, entries);
    }

    private static string Text(double value) => value.ToString("0.####", Invariant);
}
