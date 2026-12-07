using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace eve.Data;

// One turn as the packed prompt holds it: its time, and each side as a row, who said it and what, exactly as packed.
public sealed record PackedTurnRows(string When, string You, string Eve, IReadOnlyList<(string When, string Who, string Said)> Rows);

// One turn recall found, the turns before it packed to lead into it, and how recall scored it; null where no recall record was kept.
public sealed record PackedSelection(int Place, PackedTurnRows Turn, IReadOnlyList<PackedTurnRows> TurnsBefore, TurnScore? Score)
{
    // The score the recall list packed it by, as its memory heading says; null for a prompt packed before memories had headings.
    public double? ListScore { get; init; }

    // The list's score, else the Word Sum it was ranked by, or the score recall kept from before Word Sum; null where there is none.
    public double? Ranked => ListScore ?? Score?.Ranking?.WordSum
        ?? (double.TryParse(Score?.Score, NumberStyles.Float, CultureInfo.InvariantCulture, out double read) ? read : null);
}

// What a packed prompt holds and why, read once from the packed prompt and the recall record, for every screen that shows it: Run draws it and
// enrich_prompt writes it, so fixing one fixes the other. What was packed is kept apart from why, so a reader never mistakes a score for memory.
public sealed class PackedPromptReport
{
    public const string SectionRule = "----------------------------";

    private PackedPromptReport(string lead, IReadOnlyList<PackedSelection> selections, IReadOnlyList<(eve.Providers.PackedTurn Turn, PackRanking? Ranking)> notPacked,
        IReadOnlyList<RecalledChunk> chunks, string packed = "", IReadOnlyList<PackedMemory>? memories = null)
    {
        Packed = packed;
        Memories = memories ?? [];
        Chunks = chunks;
        Lead = lead;
        Selections = selections;
        NotPacked = notPacked;
    }

    // The Packed Prompt word for word, and its memories in the order packed; none for a prompt packed before memories had headings.
    public string Packed { get; }
    public IReadOnlyList<PackedMemory> Memories { get; }

    // The chunks packed in place of turns, closest first, each with how close it came; none where turns were packed.
    public IReadOnlyList<RecalledChunk> Chunks { get; }

    // The packed prompt without its turns: the question, the instructions in force and any chunks, word for word.
    public string Lead { get; }

    // The turns found, in the order they were packed, each with the turns before it.
    public IReadOnlyList<PackedSelection> Selections { get; }

    // The closest turns recall did not pack, best first.
    public IReadOnlyList<(eve.Providers.PackedTurn Turn, PackRanking? Ranking)> NotPacked { get; }

    public int TurnCount => Selections.Sum(selection => 1 + selection.TurnsBefore.Count);

    public static PackedPromptReport Of(string? packedPrompt, string? recallJson)
    {
        string packed = packedPrompt ?? string.Empty;
        if (PackedMemories.Holds(packed))
            return OfMemories(packed, recallJson);
        var turns = Turns(packed);
        var scores = TurnScore.InPackedOrder(recallJson);
        var selections = new List<PackedSelection>();
        var before = new List<PackedTurnRows>();
        for (int index = 0; index < turns.Count; index++)
        {
            var score = index < scores.Count ? scores[index] : null;
            if (score is { TurnBefore: true })
            {
                before.Add(turns[index]);
                continue;
            }
            selections.Add(new PackedSelection(selections.Count + 1, turns[index], before.ToArray(), score));
            before.Clear();
        }
        // A turn before with no turn after it in the packed prompt still was packed, so it stays with the last turn found rather than vanishing.
        if (before.Count > 0)
        {
            if (selections.Count == 0)
                selections.Add(new PackedSelection(1, before[^1], before.Take(before.Count - 1).ToArray(), null));
            else
                selections[^1] = selections[^1] with { TurnsBefore = selections[^1].TurnsBefore.Concat(before).ToArray() };
        }
        var chunks = PackedChunks(recallJson);
        return new PackedPromptReport(PackedTable.WithoutTable(packed), selections, TurnScore.CutInOrder(recallJson),
            chunks.Count > 0 ? chunks : ChunkRecall.ReadBlock(packed), packed);
    }

    // A prompt packed as memories: each transcript's last pair is the turn recall found and the pairs above it its turns before; each chunk keeps the
    // reason the recall record gave it.
    private static PackedPromptReport OfMemories(string packed, string? recallJson)
    {
        var memories = PackedMemories.Read(packed);
        var found = new Queue<TurnScore>(TurnScore.InPackedOrder(recallJson).Where(score => !score.TurnBefore));
        var reasons = PackedChunks(recallJson);
        var selections = new List<PackedSelection>();
        var chunks = new List<RecalledChunk>();
        foreach (var memory in memories)
        {
            if (memory.IsChunk)
            {
                var parts = memory.Lines[0].Split(" · ", 3);
                var said = DateTimeOffset.TryParse(parts[0].Replace(" UTC", string.Empty, StringComparison.Ordinal), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : (DateTimeOffset?)null;
                var kept = reasons.FirstOrDefault(chunk => PackedMemories.OneLine(chunk.Chunk) == parts[2].Trim());
                chunks.Add(new RecalledChunk(string.Empty, said, parts[2].Trim(), memory.Score ?? kept?.Similarity ?? 0, parts[1].Trim()) { Reason = kept?.Reason ?? string.Empty });
                continue;
            }
            var rows = memory.Rows;
            var pairs = Enumerable.Range(0, (rows.Count + 1) / 2).Select(pair =>
            {
                var sides = rows.Skip(2 * pair).Take(2).ToArray();
                return new PackedTurnRows(sides[0].When, sides[0].Said, sides.Length > 1 ? sides[1].Said : string.Empty, sides);
            }).ToArray();
            if (pairs.Length == 0)
                continue;
            var score = found.Count > 0 ? found.Dequeue() : null;
            selections.Add(new PackedSelection(memory.Place, pairs[^1], pairs[..^1], score) { ListScore = memory.Score ?? score?.ListScore });
        }
        return new PackedPromptReport(PackedMemories.Lead(packed), selections, TurnScore.CutInOrder(recallJson), chunks, packed, memories);
    }

    private static IReadOnlyList<RecalledChunk> PackedChunks(string? recallJson)
    {
        try
        {
            return string.IsNullOrWhiteSpace(recallJson) ? [] : ChunkRecall.Read(System.Text.Json.Nodes.JsonNode.Parse(recallJson)?["packedChunks"]);
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    // Each turn's two sides as the packed prompt holds them: a table's rows two to a turn since packer v8, the older " | " parts before it.
    private static IReadOnlyList<PackedTurnRows> Turns(string packedPrompt)
    {
        if (PackedTable.Holds(packedPrompt))
        {
            var rows = PackedTable.Rows(packedPrompt);
            return Enumerable.Range(0, (rows.Count + 1) / 2).Select(pair =>
            {
                var sides = rows.Skip(2 * pair).Take(2).ToArray();
                return new PackedTurnRows(sides[0].When, sides[0].Said, sides.Length > 1 ? sides[1].Said : string.Empty, sides);
            }).ToArray();
        }
        return EnrichmentWalkthrough.ReadPackedItems(packedPrompt)
            .Select(item => new PackedTurnRows(item.When, item.You, item.Eve,
                item.Eve.Length > 0 ? new[] { (item.When, "you", item.You), (item.When, "eve", item.Eve) } : new[] { (item.When, "you", item.You) }))
            .ToArray();
    }

    // The saved report without its first heading, for a page whose box is already labelled Packed Prompt.
    public static string WithoutHeading(string? text)
    {
        string said = text ?? string.Empty;
        return said.StartsWith(Heading + "\n", StringComparison.Ordinal) ? said[(Heading.Length + 1)..] : said;
    }

    public const string Heading = "Packed Prompt";

    // The report as plain text, a chat's tool output: every row exactly as packed, then why each turn was packed, and the closest left out where
    // asked for; enrich_prompt leaves those out. A chat draws a table as raw pipes, so each row is one line, "when · who: said".
    public string Text(bool notPacked = true)
    {
        // A prompt with no memory in it is the same word for word in either packer, so it reads with the banners too.
        if (Memories.Count > 0 || (Selections.Count == 0 && Chunks.Count == 0 && Packed.Trim().Length > 0))
            return MemoriesText(notPacked);
        var packed = new List<string> { Heading, Lead };
        foreach (var selection in Selections)
        {
            packed.Add(string.Empty);
            packed.Add($"Selection #{selection.Place.ToString(CultureInfo.InvariantCulture)}");
            foreach (var earlier in selection.TurnsBefore)
                packed.AddRange(earlier.Rows.Select(row => $"Turn Before · {Line(row)}"));
            packed.AddRange(selection.Turn.Rows.Select(Line));
        }

        var why = new List<string> { "Why Packed" };
        if (Chunks.Count > 0)
        {
            why.Add("Chunks, best first, each scored on the recall list by its words or the whole prompt");
            foreach (var chunk in Chunks.OrderByDescending(chunk => chunk.Similarity))
                why.Add($"  {chunk.Similarity.ToString("0.0000", CultureInfo.InvariantCulture)} · {ChunkRecall.Day(chunk.Said)} · {chunk.Kind} · {chunk.Chunk}"
                    + (chunk.Reason.Length > 0 ? $" · {chunk.Reason}" : string.Empty));
        }
        foreach (var selection in Selections)
        {
            string ranked = selection.Ranked is double sum ? $", {PackRanking.WordSumName} {sum.ToString("0.0000", CultureInfo.InvariantCulture)}" : ", no score kept";
            string before = selection.TurnsBefore.Count switch
            {
                0 => string.Empty,
                1 => ", with 1 Turn Before",
                int count => $", with {count.ToString(CultureInfo.InvariantCulture)} Turns Before",
            };
            why.Add($"Selection #{selection.Place.ToString(CultureInfo.InvariantCulture)}{ranked}{before}");
            foreach (var term in selection.Score?.Ranking?.Ordered ?? Array.Empty<TermScore>())
                why.Add("  " + LookingFor(term));
            if (selection.Score?.PromptSummary is { Length: > 0 } promptSummary)
                why.Add($"  {TranscriptLanes.PromptSummary}: {TranscriptLanes.OneLine(promptSummary)}");
            if (selection.Score?.ResponseSummary is { Length: > 0 } responseSummary)
                why.Add($"  {TranscriptLanes.ResponseSummary}: {TranscriptLanes.OneLine(responseSummary)}");
        }
        if (Selections.Count == 0 && Chunks.Count == 0)
            why.Add("Nothing was packed.");
        if (notPacked && NotPacked.Count > 0)
        {
            why.Add(string.Empty);
            why.Add("Not Packed, closest first");
            foreach (var (turn, ranking) in NotPacked)
            {
                string sum = ranking?.WordSum is double wordSum ? $", {PackRanking.WordSumName} {wordSum.ToString("0.0000", CultureInfo.InvariantCulture)}" : string.Empty;
                why.Add($"  {When(turn.DateTime)}{sum}: {turn.FirstLine}");
            }
        }
        return string.Join("\n", packed).TrimEnd() + "\n" + SectionRule + "\n" + string.Join("\n", why).TrimEnd();
    }

    // What the model was sent, word for word between two banners, then everything a reader is shown about it that the model was not sent.
    public const string SentBanner = "===== Packed Prompt: sent to the model";
    public const string NotSentBanner = "===== Not sent to the model =====";

    // Not Sent is read only by a person, so it says how each score was made in plain arithmetic: a line per memory, then each word's part of it, best
    // first, indented; nothing is padded into columns, since a chat wraps lines where it likes.
    public const string HowScored = "How a memory is scored: each word of the prompt finds the closest word in the memory, 0 to 1, times its weight, "
        + "one over the percent of turns the word is found in, so a rarer word counts more, times the share of word lists that call it a noun, so a word "
        + "they doubt counts less; those added are the Word Sum, and the Word Sum over the most "
        + "every word could add is the Word Score. A memory's score is the better of its Word Score and how close the whole prompt is to it.";

    private string MemoriesText(bool notPacked)
    {
        var lines = new List<string> { $"{SentBanner}, {Packed.Trim().Length.ToString("N0", CultureInfo.InvariantCulture)} characters =====", Packed.Trim(), string.Empty, NotSentBanner };
        var selections = Selections.ToDictionary(selection => selection.Place);
        if (Memories.Count == 0)
            lines.Add("Nothing was packed.");
        else
            lines.Add(HowScored);
        foreach (var memory in Memories)
        {
            lines.Add(string.Empty);
            string place = $"Memory {memory.Place.ToString(CultureInfo.InvariantCulture)}";
            if (memory.IsChunk)
            {
                var chunk = Chunks.FirstOrDefault(chunk => memory.Lines[0].EndsWith(chunk.Chunk, StringComparison.Ordinal));
                lines.Add($"{place}: a chunk, {ScoredBy(chunk?.Similarity, chunk?.Reason)}");
                continue;
            }
            if (!selections.TryGetValue(memory.Place, out var selection))
                continue;
            string before = selection.TurnsBefore.Count switch
            {
                0 => string.Empty,
                1 => " with 1 Turn Before",
                int count => $" with {count.ToString(CultureInfo.InvariantCulture)} Turns Before",
            };
            var ranking = selection.Score?.Ranking;
            bool byWords = (selection.Score?.Reason ?? string.Empty).StartsWith("Word Score", StringComparison.Ordinal);
            if (byWords && WordSumParts(ranking) is { Whole: > 0 } parts)
            {
                lines.Add($"{place}: a transcript{before}, score {Number(selection.ListScore)} = Word Sum {Number(parts.Sum)} ÷ {Number(parts.Whole)}, the most its words could add");
                lines.AddRange((ranking?.Ordered ?? Array.Empty<TermScore>()).Select(term => "  " + Part(term)));
            }
            else
                lines.Add($"{place}: a transcript{before}, {ScoredBy(selection.ListScore, selection.Score?.Reason)}");
        }
        if (notPacked && NotPacked.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("Not Packed, closest first");
            foreach (var (turn, ranking) in NotPacked)
            {
                string sum = ranking?.WordSum is double wordSum ? $", {PackRanking.WordSumName} {wordSum.ToString("0.0000", CultureInfo.InvariantCulture)}" : string.Empty;
                lines.Add($"  {When(turn.DateTime)}{sum}: {turn.FirstLine}");
            }
        }
        return string.Join("\n", lines).TrimEnd();
    }

    private static string Number(double? value) => value is double number ? number.ToString("0.0000", CultureInfo.InvariantCulture) : "not kept";

    // "score 0.5540, how close the whole prompt is to it" or "score 0.9000, its Word Score, by dogs 1": what the recall list kept of a memory
    // whose words were not kept one by one.
    private static string ScoredBy(double? score, string? reason)
    {
        string why = reason ?? string.Empty;
        if (why.StartsWith("prompt ", StringComparison.Ordinal))
            return $"score {Number(score)}, how close the whole prompt is to it";
        if (why.StartsWith("Word Score ", StringComparison.Ordinal))
            return $"score {Number(score)}, its Word Score" + (why.IndexOf(" by ", StringComparison.Ordinal) is int by and > 0 ? $", closest words {why[(by + 4)..]}" : string.Empty);
        return $"score {Number(score)}" + (why.Length > 0 ? $", {why}" : string.Empty);
    }

    // "scoring: 0.701 to score in Prompt × 5.0000 = 3.5050": one word's part of the Word Sum.
    public static string Part(TermScore term)
    {
        string found = term.Matched.Length > 0 ? term.Matched : "the turn's words";
        string where = term.Lane.Length > 0 ? $" in {term.Lane}" : string.Empty;
        string similarity = term.Similarity.ToString("0.000", CultureInfo.InvariantCulture);
        return term.Weight is double weight
            ? $"{term.Word}: {similarity} to {found}{where} × {weight.ToString("0.0000", CultureInfo.InvariantCulture)} = {(term.Similarity * weight).ToString("0.0000", CultureInfo.InvariantCulture)}"
            : $"{term.Word}: {similarity} to {found}{where}";
    }

    // A transcript's Word Sum and the most every word could add, a word met twice counted once; the one over the other is its Word Score.
    public static (double Sum, double Whole)? WordSumParts(PackRanking? ranking)
        => ranking?.WordSum is double sum
            ? (sum, ranking.Terms.Where(term => term.Weight is not null).GroupBy(term => term.Word, StringComparer.Ordinal).Sum(group => group.Max(term => term.Weight!.Value)))
            : null;


    // "looking for dog, found dogs in Prompt, 0.822 × 1.3889 (in 0.72% of turns)": what one prompt word looked for and how much it added.
    public static string LookingFor(TermScore term)
    {
        string found = term.Matched.Length > 0 ? term.Matched : "the turn's words";
        string where = term.Lane.Length > 0 ? $" in {term.Lane}" : string.Empty;
        string weighed = term.Weight is double weight
            ? $" × {weight.ToString("0.0000", CultureInfo.InvariantCulture)}" + (term.Share is double share ? $" (in {share.ToString("0.##", CultureInfo.InvariantCulture)}% of turns)" : string.Empty)
            : string.Empty;
        return $"looking for {term.Word}, found {found}{where}, {PackRanking.Score(term.Similarity)}{weighed}";
    }

    private static string Line((string When, string Who, string Said) row) => $"{row.When} · {row.Who}: {row.Said}";

    // A recall record's time as the packed prompt writes one, to the minute in UTC; the text as it came when it is not a time.
    private static string When(string dateTime)
        => DateTimeOffset.TryParse(dateTime, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC"
            : dateTime;
}
