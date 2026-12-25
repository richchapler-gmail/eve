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

    // Every turn a Silver or Gold row stands on; empty for a Bronze chunk, which stands on TurnId alone.
    public IReadOnlyList<string> TurnIds { get; init; } = [];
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
// its best, and the best of the whole list packed. decision-recall-is-one-list-of-transcripts-and-chunks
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

    // Each word's rarity among the chunks: one over the share of chunks, as a percent, it clears the rarity bar in. A word no chunk holds is no rare find,
    // so it weighs as the held ones do on average: decision-a-word-no-memory-holds-weighs-as-an-ordinary-one
    public static IReadOnlyDictionary<string, double> ChunkWeights(IReadOnlyList<ChunkCandidate> chunks, IEnumerable<string> nouns, double rarityBar,
        IReadOnlyDictionary<string, double>? nounShares = null)
    {
        int total = Math.Max(chunks.Count, 1);
        double Rarity(int found) => 1 / Math.Round(100.0 * found / total, 2);
        var holding = (nouns ?? []).Distinct(StringComparer.Ordinal).ToDictionary(noun => noun,
            noun => chunks.Count(chunk => chunk.Terms.Any(term => term.Noun == noun && term.Similarity >= rarityBar)), StringComparer.Ordinal);
        double unheld = holding.Values.Where(found => found > 0).Select(Rarity).DefaultIfEmpty(Rarity(1)).Average();
        return holding.ToDictionary(word => word.Key, word =>
        {
            double agreement = nounShares is not null && nounShares.TryGetValue(word.Key, out double agreed) ? agreed : 1.0;
            return Math.Round(agreement * (word.Value > 0 ? Rarity(word.Value) : unheld), 6);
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

    // Highest score first; a tie goes to a chunk over a transcript, then to the purer tier, Gold, Silver, Bronze, then to the best-known fact, and
    // among Bronze, which all rank alike, to the one closest in meaning, never first to whichever turn id sorts first.
    private static IOrderedEnumerable<T> BestFirst<T>(IEnumerable<T> items, Func<T, RecallEntry> entryOf)
        => items.OrderByDescending(item => entryOf(item).Score).ThenBy(item => entryOf(item).IsChunk ? 0 : 1)
            .ThenBy(item => entryOf(item).Position is int at ? ChunkRecall.Tier(at) : 3).ThenBy(item => entryOf(item).Position is int rank ? ChunkRecall.Rank(rank) : 0)
            .ThenByDescending(item => entryOf(item).PromptScore).ThenBy(item => entryOf(item).TurnId, StringComparer.Ordinal);

    // The list sorted highest first and the best cap of it packed, transcripts and chunks alike, nothing under the bar; a chunk of a transcript
    // already packed, or a transcript one of whose chunks is, adds nothing and is passed over.
    public static RecallPacked Pack(IReadOnlyList<RecallEntry> entries, IReadOnlyList<ChunkCandidate> chunks, double bar, int cap)
    {
        var byKey = (chunks ?? []).GroupBy(chunk => (chunk.TurnId, chunk.Position)).ToDictionary(group => group.Key, group => group.First());
        var turnIds = new List<string>();
        var packedChunks = new List<RecalledChunk>();
        var chunkTurns = new HashSet<string>(StringComparer.Ordinal);
        var listed = new List<(RecallEntry, bool, string)>();
        // One entry a candidate, its best.
        foreach (var entry in BestFirst((entries ?? []).GroupBy(entry => (entry.TurnId, entry.Position)).Select(group => group.OrderByDescending(entry => entry.Score).First()), entry => entry))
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

    // Which Prompt Chunks say one of the prompt's nouns or places themselves; one that says none names nothing to remember and recalls nothing, unless
    // none of them names anything, when every one recalls as before. decision-each-prompt-chunk-is-recalled-for
    public static IReadOnlyList<bool> NamesSomething(IReadOnlyList<string> promptChunks, IEnumerable<string> nouns)
    {
        var words = (nouns ?? []).Distinct(StringComparer.Ordinal).ToList();
        var names = promptChunks.Select(chunk => words.Any(word => ChunkPrompt.Says(chunk, word))).ToList();
        return names.Contains(true) ? names : promptChunks.Select(_ => true).ToList();
    }

    // The pile as one Prompt Chunk sees it: how close that chunk came, and only the words it says.
    public static IReadOnlyList<ChunkCandidate> For(IReadOnlyList<ChunkCandidate> chunks, int index, IReadOnlySet<string> words)
        => chunks.Select(chunk => chunk with
        {
            PromptSimilarity = index < chunk.PromptSimilarities.Count ? chunk.PromptSimilarities[index] : 0,
            Terms = chunk.Terms.Where(term => words.Contains(term.Noun)).ToArray(),
        }).ToArray();

    public const double PackDeviations = 2;

    // The members of a list score much alike, so a chunk that asks for several asks each to stand out by less, or the line would leave most of them out.
    public const double SeveralDeviations = 1;

    // How many times Most Packed a chunk that asks for several things may pack, nine to start: enough for a list, few enough to read.
    public const int SeveralTimes = 3;

    // The places a prompt of one chunk may fill.
    public static int Places(IReadOnlyList<string> promptChunks, int cap)
        => promptChunks.Count == 1 && ChunkPrompt.AsksForSeveral(promptChunks[0]) ? cap * SeveralTimes : cap;

    // Which Prompt Chunks fill more places: one that asks for several, or, when it recalled nothing itself, as "what were the other four options" does,
    // the nearest one before it that did, else after it. decision-a-question-for-several-things-gets-more-memories
    public static IReadOnlyList<bool> FillsSeveral(IReadOnlyList<string> promptChunks, IReadOnlyList<bool> recalled)
    {
        var fills = new bool[promptChunks.Count];
        for (int asking = 0; asking < promptChunks.Count; asking++)
        {
            if (!ChunkPrompt.AsksForSeveral(promptChunks[asking]))
                continue;
            int at = Enumerable.Range(0, asking + 1).Reverse().Concat(Enumerable.Range(asking + 1, promptChunks.Count - asking - 1)).FirstOrDefault(index => recalled[index], -1);
            if (at >= 0)
                fills[at] = true;
        }
        return fills;
    }

    // Under this many scores a mean and its spread say little, so a small memory packs by the bar and the cap alone.
    public const int FewestToMeasure = 30;

    // The score a memory must reach to be packed for one Prompt Chunk beside its own best; zero where there is too little to measure.
    public static double Line(IReadOnlyList<RecallEntry> list, double deviations = PackDeviations)
        => list.Count < FewestToMeasure ? 0 : Math.Min(1, RankTurns.PackLine(list.Select(entry => entry.Score).ToList(), deviations));

    // One list for a prompt of several chunks, both ways of choosing at once: each Prompt Chunk's own best memory is packed, so none it asks about is
    // crowded out, then the highest sums of a memory's scores against every Prompt Chunk, each under the one it came closest to and at most cap under
    // any one, more under one that asks for several. Past a chunk's own best, a memory must stand PackDeviations over the mean of that chunk's scores.
    // decision-each-prompt-chunk-is-recalled-for
    public static RecallPacked PackSum(IReadOnlyList<IReadOnlyList<RecallEntry>> lists, IReadOnlyList<ChunkCandidate> chunks, double bar, int cap,
        IReadOnlyList<string>? promptChunks = null)
    {
        var byKey = (chunks ?? []).GroupBy(chunk => (chunk.TurnId, chunk.Position)).ToDictionary(group => group.Key, group => group.First());
        var summed = BestFirst(lists.SelectMany((list, index) => list.Select(entry => (Entry: entry, Index: index)))
            .GroupBy(item => (item.Entry.TurnId, Position: item.Entry.Position ?? 0))
            .Where(group => byKey.ContainsKey(group.Key))
            .Select(group =>
            {
                var scores = Enumerable.Range(0, lists.Count).Select(index => group.Where(item => item.Index == index).Select(item => item.Entry.Score).DefaultIfEmpty(0).Max()).ToList();
                var closest = group.OrderByDescending(item => item.Entry.Score).ThenBy(item => item.Index).First();
                return (Entry: closest.Entry with { Score = Math.Round(scores.Sum(), 4), Equation = SumEquation(scores) }, Closest: closest.Entry.Score, closest.Index);
            }), item => item.Entry)
            .ToList();
        var own = new HashSet<(string TurnId, int Position)>();
        foreach (var list in lists)
        {
            var best = BestFirst(list.Where(entry => entry.Score >= bar && !own.Contains((entry.TurnId, entry.Position ?? 0))), entry => entry).FirstOrDefault();
            if (best is not null)
                own.Add((best.TurnId, best.Position ?? 0));
        }
        var several = promptChunks is null ? lists.Select(_ => false).ToList() : FillsSeveral(promptChunks, lists.Select(list => list.Any(entry => entry.Score >= bar)).ToList());
        var caps = several.Select(more => more ? cap * SeveralTimes : cap).ToList();
        var lines = lists.Select((list, index) => Line(list, several[index] ? SeveralDeviations : PackDeviations)).ToList();
        // Each chunk's own best holds a place under the chunk it is set out beneath, which a sum packed first cannot take.
        var room = Enumerable.Range(0, lists.Count).Select(index => caps[index] - summed.Count(item => item.Index == index && own.Contains((item.Entry.TurnId, item.Entry.Position ?? 0)))).ToArray();
        var packedChunks = new List<RecalledChunk>();
        var listed = new List<(RecallEntry Entry, bool Packed, string Why)>();
        foreach (var (entry, closest, index) in summed)
        {
            bool isOwn = own.Contains((entry.TurnId, entry.Position ?? 0));
            string why = closest < bar ? $"under the {Text(bar)} bar on every Prompt Chunk"
                : isOwn ? string.Empty
                : closest < lines[index] ? $"under Prompt Chunk {index + 1}'s line of {Text(lines[index])}"
                : room[index] <= 0 ? $"past the {caps[index]} packed for Prompt Chunk {index + 1}" : string.Empty;
            if (why.Length == 0 && !isOwn)
                room[index]--;
            listed.Add((entry, why.Length == 0, why));
            if (why.Length > 0)
                continue;
            var chunk = byKey[(entry.TurnId, entry.Position ?? 0)];
            packedChunks.Add(new RecalledChunk(chunk.TurnId, chunk.Said, chunk.Chunk, entry.Score, chunk.Kind)
            {
                Reason = entry.By, WordScore = entry.WordScore, PromptScore = entry.PromptScore, Equation = entry.Equation,
                Tier = ChunkRecall.TierName(entry.Position ?? 0), Unrefined = chunk.Unrefined, PromptChunk = index + 1,
            });
        }
        return new RecallPacked([], packedChunks, listed);
    }

    // The sum written out, a score for each Prompt Chunk in the order said: "Σ Sᵢ = 0.62 + 0.41 + 0.1 = 1.13".
    public static string SumEquation(IReadOnlyList<double> scores)
        => $"Σ Sᵢ = {string.Join(" + ", scores.Select(Text))} = {Text(Math.Round(scores.Sum(), 4))}";

    private static string Text(double value) => value.ToString("0.####", Invariant);
}
