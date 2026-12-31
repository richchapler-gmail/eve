using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// One turn as the packed prompt holds it: its time, and each side as a row, who said it and what, exactly as packed.
public sealed record PackedTurnRows(string When, string You, string Eve, IReadOnlyList<(string When, string Who, string Said)> Rows);

// One turn recall found, the turns before it packed to lead into it, and how recall scored it; null where no recall record was kept.
public sealed record PackedSelection(int Place, PackedTurnRows Turn, IReadOnlyList<PackedTurnRows> TurnsBefore, TurnScore? Score)
{
    // The score the recall list packed it by, as its memory heading says; null for a prompt packed before memories had headings.
    public double? ListScore { get; init; }

    // Both scores it was weighed by, its words' and its meaning's; null where the recall record kept neither.
    public double? WordScore { get; init; }
    public double? PromptScore { get; init; }

    // The list's score, else the Word Sum it was ranked by, or the score recall kept from before Word Sum; null where there is none.
    public double? Ranked => ListScore ?? Score?.Ranking?.WordSum
        ?? (double.TryParse(Score?.Score, NumberStyles.Float, CultureInfo.InvariantCulture, out double read) ? read : null);
}

// One memory that just missed: what it is, when it was said, its first words, its scores and why it was left out.
public sealed record NotPackedMemory(bool IsChunk, string Said, string Text, double Score, double? WordScore, double? PromptScore, string Why)
{
    public string Equation { get; init; } = string.Empty;

    // Empty for one left out before its tier was kept.
    public string Tier { get; init; } = string.Empty;
}

// What a packed prompt holds and why, read once from the packed prompt and the recall record, for every screen that shows it: Run draws it and
// enrich_prompt writes it, so fixing one fixes the other. What was packed is kept apart from why, so a reader never mistakes a score for memory.
public sealed class PackedPromptReport
{
    public const string SectionRule = "----------------------------";

    private PackedPromptReport(string lead, IReadOnlyList<PackedSelection> selections, IReadOnlyList<(maas.Providers.PackedTurn Turn, PackRanking? Ranking)> notPacked,
        IReadOnlyList<RecalledChunk> chunks, string packed = "", IReadOnlyList<PackedMemory>? memories = null)
    {
        Packed = packed;
        Memories = memories ?? [];
        Chunks = chunks;
        Lead = lead;
        Selections = selections;
        NotPacked = notPacked;
    }

    // How many memories could be packed and the least score that could be, as this run read them; null where the record kept neither.
    public int? Cap { get; init; }
    public double? Bar { get; init; }

    // The memories that just missed, best first.
    public IReadOnlyList<NotPackedMemory> NotPackedNext { get; init; } = [];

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
    public IReadOnlyList<(maas.Providers.PackedTurn Turn, PackRanking? Ranking)> NotPacked { get; }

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
            chunks.Count > 0 ? chunks : ChunkRecall.ReadBlock(packed), packed)
        {
            // Where nothing was packed, why the closest was left out is all there is to say.
            NotPackedNext = LeftOut(ReadRecord(recallJson)),
        };
    }

    // A prompt packed as memories: each transcript's last pair is the turn recall found and the pairs above it its turns before; each chunk keeps the
    // reason the recall record gave it.
    private static PackedPromptReport OfMemories(string packed, string? recallJson)
    {
        var memories = PackedMemories.Read(packed);
        var found = new Queue<TurnScore>(TurnScore.InPackedOrder(recallJson).Where(score => !score.TurnBefore));
        var record = ReadRecord(recallJson);
        var bothScores = new Queue<(double? Words, double? Meaning)>((record?["packedTurns"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>()
            .Where(turn => string.IsNullOrEmpty(turn["precedes"]?.ToString()))
            .Select(turn => (ReadNumber(turn["packWordScore"]), ReadNumber(turn["packPromptScore"]))));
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
                chunks.Add(new RecalledChunk(string.Empty, said, parts[2].Trim(), memory.Score ?? kept?.Similarity ?? 0, parts[1].Trim())
                {
                    Reason = kept?.Reason ?? string.Empty,
                    WordScore = kept?.WordScore,
                    PromptScore = kept?.PromptScore,
                    Equation = kept?.Equation ?? string.Empty,
                    MatchReason = kept?.MatchReason ?? string.Empty,
                    Tier = kept?.Tier ?? string.Empty,
                });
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
            var (words, meaning) = bothScores.Count > 0 ? bothScores.Dequeue() : (null, null);
            selections.Add(new PackedSelection(memory.Place, pairs[^1], pairs[..^1], score) { ListScore = memory.Score ?? score?.ListScore, WordScore = words, PromptScore = meaning });
        }
        return new PackedPromptReport(PackedMemories.Lead(packed), selections, TurnScore.CutInOrder(recallJson), chunks, packed, memories)
        {
            Cap = record?["packedTurnCap"] is System.Text.Json.Nodes.JsonValue cap && cap.TryGetValue(out int most) ? most : null,
            Bar = ReadNumber(record?["similarityThreshold"]),
            NotPackedNext = LeftOut(record),
        };
    }

    private static IReadOnlyList<NotPackedMemory> LeftOut(System.Text.Json.Nodes.JsonObject? record)
        => (record?["notPacked"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>().Select(next => new NotPackedMemory(
            next["kind"]?.ToString() == "chunk",
            When(next["said"]?.ToString() ?? string.Empty),
            next["text"]?.ToString() ?? string.Empty,
            ReadNumber(next["score"]) ?? 0,
            ReadNumber(next["wordScore"]),
            ReadNumber(next["promptScore"]),
            next["why"]?.ToString() ?? string.Empty) { Equation = next["equation"]?.ToString() ?? string.Empty, Tier = next["tier"]?.ToString() ?? string.Empty }).ToArray();

    private static System.Text.Json.Nodes.JsonObject? ReadRecord(string? recallJson)
    {
        try
        {
            return string.IsNullOrWhiteSpace(recallJson) ? null : System.Text.Json.Nodes.JsonNode.Parse(recallJson) as System.Text.Json.Nodes.JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static double? ReadNumber(System.Text.Json.Nodes.JsonNode? node)
        => node is System.Text.Json.Nodes.JsonValue value && (value.TryGetValue(out double number) || (value.TryGetValue(out string? text)
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))) ? number : null;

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
                why.Add($"  {chunk.Similarity.ToString("0.0000", CultureInfo.InvariantCulture)} · {ChunkRecall.Day(chunk.Said)} · {ChunkKinds.Shown(chunk.Kind)} · {chunk.Chunk}"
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

    // A kept report read back in its two halves: what the model was sent, without its banner, and everything after Not Sent's banner, why each
    // memory was packed, the times and what failed; a report kept before the banners is all Sent and has no Not Sent.
    public static (string Sent, string NotSent) Halves(string? kept)
    {
        string text = (kept ?? string.Empty).Replace("\r\n", "\n");
        int notSent = text.IndexOf(NotSentBanner, StringComparison.Ordinal);
        string sent = notSent < 0 ? text : text[..notSent];
        string why = notSent < 0 ? string.Empty : text[(notSent + NotSentBanner.Length)..];
        if (sent.StartsWith(SentBanner, StringComparison.Ordinal))
        {
            int lineEnd = sent.IndexOf('\n');
            sent = lineEnd < 0 ? string.Empty : sent[(lineEnd + 1)..];
        }
        return (sent.Trim(), why.Trim('\n', ' '));
    }

    // Not Sent is read only by a person, so it says how each score was made in plain arithmetic: a line per memory, then each word's part of it, best
    // first, indented; nothing is padded into columns, since a chat wraps lines where it likes.
    // The first line of Not Sent: how memories are picked, in one plain sentence, with the bar and the count this run used.
    public static IEnumerable<string> HowPicked(int? cap, double? bar, bool eachChunk = false, bool byWords = false)
    {
        if (!byWords)
        {
            string over = bar is double lowest ? $"at least {lowest.ToString("0.00", CultureInfo.InvariantCulture)} and " : string.Empty;
            yield return $"How memories were picked: every memory was scored from 0 to 1 by how close it is in meaning to {(eachChunk ? "each chunk of your message" : "your message")}, and one was packed when it scored "
                + $"{over}well over the rest, two standard deviations above their average{(cap is int top ? $", {top.ToString(CultureInfo.InvariantCulture)} at most{(eachChunk ? " for each chunk" : string.Empty)}" : string.Empty)}.";
            yield break;
        }
        string best = cap is int most ? $"the {most.ToString(CultureInfo.InvariantCulture)} best" : "the best";
        string least = bar is double floor ? $" that scored at least {floor.ToString("0.00", CultureInfo.InvariantCulture)}" : string.Empty;
        if (eachChunk)
        {
            string highest = cap is int each ? $"the highest sums of those that stood out for it, {each.ToString(CultureInfo.InvariantCulture)} at most for each chunk" : "the highest sums";
            string leftOut = bar is double under ? $", leaving out any that scored under {under.ToString("0.00", CultureInfo.InvariantCulture)} on every chunk" : string.Empty;
            yield return $"How memories were picked: every saved statement was scored from 0 to 1 against each chunk of your message, by its words or its meaning, whichever came closer; its scores were added up, and each chunk's own best, then {highest}, were packed{leftOut}.";
            yield break;
        }
        yield return $"How memories were picked: every saved statement was scored from 0 to 1 by its words or its meaning, whichever came closer to your message, and {best}{least} were packed.";
    }

    // The line under a memory that writes its score as its sum, read back by RecallScoreLines.
    public const string EquationLabel = "Equation:";

    // The line under a packed fact that names its tier, Gold, Silver or Bronze, read back by RecallScoreLines.
    public const string TierLabel = "Tier:";

    // The line under a packed fact that says what matched it, read back by RecallScoreLines.
    public const string MatchReasonLabel = "Match Reason:";

    // Each word's part, said once in full so the rest can be read as numbers.
    public const string HowWordsScore = "Each of your words was matched to the closest word in this memory, where 1.000 is an exact match, then multiplied by "
        + "how much that word counts. A word counts more when few past conversations have it, and less when the word lists doubt it is a noun.";

    private string MemoriesText(bool notPacked)
    {
        var lines = new List<string> { $"{SentBanner}, {Packed.Trim().Length.ToString("N0", CultureInfo.InvariantCulture)} characters =====", Packed.Trim(), string.Empty, NotSentBanner };
        var selections = Selections.ToDictionary(selection => selection.Place);
        if (Memories.Count == 0)
            lines.Add("Nothing was packed.");
        else
            lines.AddRange(HowPicked(Cap, Bar, Memories.Any(memory => memory.PromptChunk.Length > 0), byWords: selections.Count > 0 || Chunks.Any(chunk => chunk.WordScore is not null)));
        bool explained = false;
        foreach (var memory in Memories)
        {
            lines.Add(string.Empty);
            string place = $"Memory {memory.Place.ToString(CultureInfo.InvariantCulture)}";
            if (memory.IsChunk)
            {
                var chunk = Chunks.FirstOrDefault(chunk => memory.Lines[0].EndsWith(chunk.Chunk, StringComparison.Ordinal));
                string closest = chunk?.Reason.IndexOf(" by ", StringComparison.Ordinal) is int by and > 0 ? $", closest words {chunk.Reason[(by + 4)..]}" : string.Empty;
                lines.Add($"{place}, a saved statement: score {Number(chunk?.Similarity)}, from {Winner(chunk?.WordScore, chunk?.PromptScore, chunk?.Reason)}");
                if (memory.PromptChunk.Length > 0)
                    lines.Add($"  Recalled for {memory.PromptChunk}");
                // Kept only by a memory packed before cosine alone matched it.
                if (chunk?.WordScore is not null)
                    lines.Add($"  Its words: {Number(chunk.WordScore)}{closest}");
                lines.Add($"  Its meaning: {Number(chunk?.PromptScore)}");
                if (chunk?.Equation is { Length: > 0 } equation)
                    lines.Add($"  {EquationLabel} {equation}");
                if (chunk?.Tier is { Length: > 0 } tier)
                    lines.Add($"  {TierLabel} {tier}");
                if (chunk?.MatchReason is { Length: > 0 } matched)
                    lines.Add($"  {MatchReasonLabel} {matched}");
                continue;
            }
            if (!selections.TryGetValue(memory.Place, out var selection))
                continue;
            string before = selection.TurnsBefore.Count switch
            {
                0 => string.Empty,
                1 => ", with the turn before it",
                int count => $", with the {count.ToString(CultureInfo.InvariantCulture)} turns before it",
            };
            lines.Add($"{place}, a past conversation{before}: score {Number(selection.ListScore)}, from {Winner(selection.WordScore, selection.PromptScore, selection.Score?.Reason)}");
            var ranking = selection.Score?.Ranking;
            if (WordSumParts(ranking) is { Whole: > 0 } parts)
            {
                string sum = $"{Number(parts.Sum)} ÷ {Number(parts.Whole)} = {Number(selection.WordScore ?? Math.Min(1, parts.Sum / parts.Whole))}";
                if (!explained)
                {
                    lines.Add($"  Its words: {HowWordsScore} Added up, the matches came to {Number(parts.Sum)} out of a possible {Number(parts.Whole)}, "
                        + "what an exact match on every word would give.");
                    lines.Add($"  {sum}");
                    explained = true;
                }
                else
                    lines.Add($"  Its words: {sum}");
                lines.AddRange((ranking?.Ordered ?? Array.Empty<TermScore>()).Select(term => "    " + Part(term)));
            }
            else
                lines.Add($"  Its words: {Number(selection.WordScore)}");
            lines.Add($"  Its meaning: {Number(selection.PromptScore)}");
        }
        if (notPacked && NotPackedNext.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add($"Not packed, the next {NotPackedNext.Count.ToString(CultureInfo.InvariantCulture)}:");
            foreach (var next in NotPackedNext)
            {
                lines.Add($"  {Number(next.Score)}, {(next.IsChunk ? "a saved statement" : "a past conversation")}{(next.Said.Length > 0 ? " from " + next.Said : string.Empty)}: "
                    + $"\"{Clip(next.Text)}\"; {(next.WordScore is null ? string.Empty : $"words {Number(next.WordScore)}, ")}meaning {Number(next.PromptScore)}; {next.Why}");
                if (next.Equation.Length > 0)
                    lines.Add($"    {EquationLabel} {next.Equation}");
                if (next.Tier.Length > 0)
                    lines.Add($"    {TierLabel} {next.Tier}");
            }
        }
        return string.Join("\n", lines).TrimEnd();
    }

    private static string Clip(string text) => text.Length <= 80 ? text : text[..80].TrimEnd() + "…";

    private static string Number(double? value) => value is double number ? number.ToString("0.0000", CultureInfo.InvariantCulture) : "not kept";

    // Which of the two scores the memory kept, read from both where they were kept, else from what the recall list said won.
    private static string Winner(double? words, double? meaning, string? reason)
        => words is double w && meaning is double m ? (w >= m ? "its words" : "its meaning")
            : (reason ?? string.Empty).StartsWith("prompt ", StringComparison.Ordinal) ? "its meaning" : "its words";

    // "scoring matched "score" in what you said: 0.701 × 5.0000 = 3.5050": one word's part of the words' score.
    public static string Part(TermScore term)
    {
        string found = term.Matched.Length > 0 ? $"\"{term.Matched}\"" : "the turn's words";
        string exactly = term.Similarity >= 0.9995 ? " exactly" : string.Empty;
        string where = term.Lane switch
        {
            TranscriptLanes.Prompt => " in what you said",
            TranscriptLanes.Response => " in the reply",
            TranscriptLanes.PromptSummary => " in the summary of what you said",
            TranscriptLanes.ResponseSummary => " in the summary of the reply",
            _ => string.Empty,
        };
        string similarity = term.Similarity.ToString("0.000", CultureInfo.InvariantCulture);
        return term.Weight is double weight
            ? $"{term.Word} matched {found}{exactly}{where}: {similarity} × {weight.ToString("0.0000", CultureInfo.InvariantCulture)} = {(term.Similarity * weight).ToString("0.0000", CultureInfo.InvariantCulture)}"
            : $"{term.Word} matched {found}{exactly}{where}: {similarity}";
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
