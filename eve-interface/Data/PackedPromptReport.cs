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
    // The Word Sum it was ranked by, or the score recall kept from before Word Sum; null where there is neither.
    public double? Ranked => Score?.Ranking?.WordSum
        ?? (double.TryParse(Score?.Score, NumberStyles.Float, CultureInfo.InvariantCulture, out double read) ? read : null);
}

// What a packed prompt holds and why, read once from the packed prompt and the recall record, for every screen that shows it: Run draws it and
// enrich_prompt writes it, so fixing one fixes the other. What was packed is kept apart from why, so a reader never mistakes a score for memory.
public sealed class PackedPromptReport
{
    public const string SectionRule = "----------------------------";

    private PackedPromptReport(string lead, IReadOnlyList<PackedSelection> selections, IReadOnlyList<(eve.Providers.PackedTurn Turn, PackRanking? Ranking)> notPacked,
        IReadOnlyList<RecalledChunk> chunks)
    {
        Chunks = chunks;
        Lead = lead;
        Selections = selections;
        NotPacked = notPacked;
    }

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
            chunks.Count > 0 ? chunks : ChunkRecall.ReadBlock(packed));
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
