using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One chunk recall packed for a prompt: the turn it came from, when it was said, the chunk, the score the recall list sorted it by and what earned it.
public sealed record RecalledChunk(string TurnId, DateTimeOffset? Said, string Chunk, double Similarity, string Kind = ChunkKinds.Fact)
{
    public string Reason { get; init; } = string.Empty;
    public double? WordScore { get; init; }
    public double? PromptScore { get; init; }
    public string Equation { get; init; } = string.Empty;

    // The rule that matched it, in plain words; empty for one packed before it was kept.
    public string MatchReason { get; init; } = string.Empty;

    // Gold, Silver or Bronze, read from the pile's position, so the Transcripts page badges a packed memory with the tier it came from.
    public string Tier { get; init; } = string.Empty;

    // Which of the prompt's chunks it was recalled for, from 1; 0 for a prompt of one chunk.
    public int PromptChunk { get; init; }

    // The memories it was made from that matched too and stayed out because it was packed.
    public MemoriesByTier LeftOut { get; init; } = MemoriesByTier.None;
}

// One prompt word with the vector embed_text gave it.
public sealed record PromptWord(string Noun, string Kind, JsonNode? Embedding, string EmbeddingError);

// How one Prompt Chunk's scores spread over every memory it was compared with, read before any is left out for being low.
public sealed record ScoreSpread(int Count, double Mean, double Deviation);

// The chunk pile, and the Chunks block of a Packed Prompt packed before v9: each of the person's memories, Gold, Silver and Bronze, scored by its cosine
// with each Prompt Chunk and nothing else. decision-memories-are-matched-by-cosine-similarity-alone
public static class ChunkRecall
{
    public const string Label = "Chunks:";

    // The memories read back for each Prompt Chunk, the closest first: far more than are packed, so what just missed is seen too.
    public const int MostShown = 200;

    // Where the answer's chunk positions start in the pile, past any count of the person's own.
    public const int AnswerPositions = 1000;

    // Where a Gold row's positions start, past both sides' Bronze, so a Gold row never collapses into a Bronze chunk of the turn it names.
    public const int GoldPositions = 2000;

    // Where a Silver row's positions start, past Gold's, so the two tiers never share a key for the turn they name.
    public const int SilverPositions = 5000;

    // A pile row's tier read from its position, Gold 0, Silver 1, Bronze 2, so a tie in the recall list goes to the purer row.
    public static int Tier(int position) => position >= SilverPositions ? 1 : position >= GoldPositions ? 0 : 2;

    // Where a row stands among ties within its tier: Gold and Silver by their position, which ranks the best-known fact first; Bronze all alike.
    public static int Rank(int position) => Tier(position) == 2 ? 0 : position;

    public static string TierName(int position) => Tier(position) switch { 0 => ChunkTiers.Gold, 1 => ChunkTiers.Silver, _ => ChunkTiers.Bronze };

    // Every current memory of the person in one read, or, through nodes, only those they lead to. The spread is of every score, and only then are the closest
    // kept, or the bar would be set by the best alone. decision-recall-uses-only-what-the-recall-rule-set-shows
    public static string Pile(IReadOnlyList<IReadOnlyList<double>> promptVectors, string userId, string currentTurnId, IReadOnlyList<RecallRule>? rules = null, NodeRecall.Matches? through = null)
    {
        bool Has(RecallRule rule) => (rules ?? RecallRules.All).Contains(rule);
        string[] When(RecallRule rule, params string[] lines) => Has(rule) ? lines : [];
        var each = Enumerable.Range(1, promptVectors.Count).ToArray();
        string columns = string.Join(", ", each.Select(number => $"P{number}"));
        // Each closeness is worked out where the vectors are read and the vectors go no further; carried on, they were most of a prompt's wait.
        // platform-a-query-that-runs-out-of-memory-answers-with-no-rows
        string closeness = string.Join(", ", promptVectors.Select((vector, index) => $"P{index + 1} = "
            + (vector.Count == 0 ? "0.0" : $"round(coalesce(series_cosine_similarity(Embedding, PromptVector{index + 1}), 0.0), 4)")));
        string closest = promptVectors.Count > 1 ? $"max_of({columns})" : columns;
        string most = (MostShown * promptVectors.Count).ToString(CultureInfo.InvariantCulture);
        var kinds = ChunkKinds.NeverRecalled.Where(kind => (rules ?? RecallRules.All).Any(rule => rule.Kind == ChunkKinds.Shown(kind))).ToList();
        return string.Join("\n", (string[])
        [
            string.Join("\n", promptVectors.Select((vector, index) => $"let PromptVector{index + 1} = dynamic({RecallQueries.Shortened(new JsonArray(vector.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()))});")),
            .. through is null ? (string[])[] : NodeRecall.LedLets(through, userId),
            $"let CurrentSilver = materialize({ChunkRechunking.CurrentRows} | where UserId == {KustoText.Quote(userId)} and isnotempty(Chunk)",
            $"| project Tier = 1, Chunk, Kind, Created = ValidFrom, Evidence = BronzeKeys, TurnIds = TranscriptIds, Entity = {MemoryVectors.Text("Chunk")});",
            $"let CurrentGold = materialize({ChunkDistilling.CurrentQuery} | where UserId == {KustoText.Quote(userId)}",
            // A fact kept under two subjects is one memory. decision-a-gold-fact-is-shown-once
            .. When(RecallRules.GoldOnce, ChunkDistilling.OncePerFact()),
            $"| project Tier = 0, Chunk, Kind, Created = LastSaid, Evidence = ChunkKeys, TurnIds = TranscriptIds, Entity = {MemoryVectors.Text("Chunk")}{(through is null ? string.Empty : ", Silvers = array_length(SilverIds)")});",
            // Kept, since every tier is read against it: a Silver or Gold turned down by hand is known by its words, with no key.
            .. through is not null ? (string[])[] : When(RecallRules.TurnedDown, $"let TurnedDown = materialize({TurnedDownLines.InForce(userId)});"),
            through is not null || !Has(RecallRules.TurnedDown) ? "let Refined = union CurrentGold, CurrentSilver;"
                : "let Refined = materialize(union CurrentGold, CurrentSilver | extend Key = \"\", ChunkText = trim(@\"\\s+\", Chunk) | join kind=leftanti TurnedDown on Key, ChunkText);",
            .. through is not null ? (string[])[] :
            [
                $"let Close = {EveTables.EntityVectors} | where Entity in ((Refined | distinct Entity))",
                $"| project Entity, {closeness} | summarize {string.Join(", ", each.Select(number => $"P{number} = max(P{number})"))} by Entity;",
            ],
            $"let Mine = materialize({EveTables.Chunks}",
            $"| where UserId == {KustoText.Quote(userId)} and Author in (\"{TranscriptLanes.UserSummaryAuthor}\", \"{TranscriptLanes.EveSummaryAuthor}\")" + (Has(RecallRules.NotItself) ? $" and TranscriptId != {KustoText.Quote(currentTurnId)}" : string.Empty)
                // Through nodes only the turns they lead to are read, so a prompt's wait doesn't grow with all that was ever said.
                + (through is null ? string.Empty : $" and TranscriptId in (({NodeRecall.LedNodes} | distinct TranscriptId))"),
            // Each side numbers its chunks from 1, so the answer's are set past the person's or the two sides would collapse into one.
            $"| extend Written = ingestion_time(), Position = iff(Author == \"{TranscriptLanes.EveSummaryAuthor}\", Position + {AnswerPositions}, Position), {closeness}",
            "| project-away Embedding);",
            $"let Latest = materialize({Chunks.LatestWrite("Mine")}",
            $"| summarize arg_max(Written, Created, Chunk, {columns}, Kind, Author) by TranscriptId, Position",
            // A question asked before matches a question best and answers nothing, and a figure of speech is no fact, so neither comes back as a memory.
            (kinds.Count > 0 ? $"| where {ChunkKinds.LeavesOut("Kind", kinds)}" : string.Empty) + ");",
            // An answer recorded as not known is no memory; how sure any other was changes nothing. decision-every-answer-carries-its-confidence
            .. When(RecallRules.NotKnown, $"let NotKnown = {EveTables.Transcripts} | where TranscriptId in ((Latest | distinct TranscriptId)) and Role == '{TranscriptRoles.Exchange}' and Answered == false | distinct TranscriptId;"),
            // A chunk Re-Chunk found its turn does not bear out is no memory; matched by its words too, so a place chunked again is read afresh.
            // decision-a-misread-chunk-is-mended-in-silver-and-left-out-of-recall
            .. When(RecallRules.Misread, $"let Misread = {ChunkRechunking.MisreadRows(userId)} | project Key, ChunkText;"),
            "let Bronze = Latest",
            .. When(RecallRules.NotKnown, $"| where Author != \"{TranscriptLanes.EveSummaryAuthor}\" or TranscriptId !in (NotKnown)"),
            $"| extend Key = strcat(TranscriptId, \"|\", Author, \"|\", tostring(iff(Author == \"{TranscriptLanes.EveSummaryAuthor}\", Position - {AnswerPositions}, Position)))",
            .. When(RecallRules.Misread, "| extend ChunkText = trim(@\"\\s+\", Chunk) | join kind=leftanti Misread on Key, ChunkText"),
            // Through nodes the same is left out once it is known which were led to, since this read is planned again at each of its uses there.
            .. through is not null ? (string[])[] : When(RecallRules.TurnedDown, $"| extend ChunkText = trim(@\"\\s+\", Chunk) | join kind=leftanti TurnedDown on Key, ChunkText"),
            $"| project Tier = 2, Chunk, Kind, Created, Evidence = pack_array(Key), TurnIds = pack_array(TranscriptId), Position = tolong(Position), {columns};",
            .. through is not null ? NodeRecall.PulledLets(through.Asked, each.Select(number => $"P{number}").ToList(), closeness, userId) :
            [
                $"let Memories = materialize(union Bronze, (Refined | join kind=inner Close on Entity | project Tier, Chunk, Kind, Created, Evidence, TurnIds, Position = tolong(0), {columns}));",
                // The mean and deviation are of every score, before the low ones go. decision-recall-uses-only-what-the-recall-rule-set-shows
                $"let Spread = Memories | summarize Spreads = pack_array({string.Join(", ", each.Select(number => $"pack_array(count(), avg(P{number}), stdevp(P{number}))"))}) | extend Every = 1;",
                $"Memories | extend Closest = {closest}{(Has(RecallRules.ClosestRead) ? $" | top {most} by Closest desc" : string.Empty)} | extend Every = 1 | join kind=inner Spread on Every",
                // Gold and Silver are numbered after the cut, so a number never runs past its tier's; the most said comes first, which settles a tie.
                "| order by array_length(TurnIds) desc, Created desc | serialize Row = row_number()",
                $"| project TurnId = tostring(TurnIds[-1]), Position = case(Tier == 0, {GoldPositions} + Row, Tier == 1, {SilverPositions} + Row, Position), Created, Chunk, Kind,",
                $"  PromptSimilarities = pack_array({columns}), Evidence, TurnIds = iff(Tier == 2, dynamic(null), TurnIds), Spreads",
            ],
        ]);
    }

    // How each Prompt Chunk's scores spread, the same on every row of the pile; none for a pile with no rows.
    public static IReadOnlyList<ScoreSpread> ReadSpreads(IReadOnlyList<JsonObject> rows)
        => List((rows ?? []).Select(row => row["Spreads"]).FirstOrDefault(spreads => List(spreads).Count > 0)).Select(List).Where(spread => spread.Count == 3)
            .Select(spread => new ScoreSpread((int)Number(spread[0]), Number(spread[1]), Number(spread[2]))).ToArray();

    // The chunk pile's rows as candidates.
    public static IReadOnlyList<ChunkCandidate> ReadPile(IReadOnlyList<JsonObject> rows)
        => (rows ?? []).Select(row => new ChunkCandidate(
                row["TurnId"]?.ToString() ?? string.Empty,
                row["Position"] is JsonValue position && position.TryGetValue(out int at) ? at : int.TryParse(row["Position"]?.ToString(), out int parsed) ? parsed : 0,
                Said(row["Created"]),
                (row["Chunk"]?.ToString() ?? string.Empty).Trim(),
                row["Kind"]?.ToString() is { Length: > 0 } kind ? kind : ChunkKinds.Fact,
                List(row["PromptSimilarities"]).Select(Number).ToArray())
            {
                Evidence = List(row["Evidence"]).Select(key => key?.ToString() ?? string.Empty).Where(key => key.Length > 0).ToArray(),
                TurnIds = List(row["TurnIds"]).Select(id => id?.ToString() ?? string.Empty).Where(id => id.Length > 0).ToArray(),
            })
            .Where(chunk => chunk.Chunk.Length > 0).ToArray();

    public static DateTimeOffset? Said(JsonNode? created)
        => DateTimeOffset.TryParse(created?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var said) ? said : null;

    // A dynamic column's list, which the cluster returns as an array or as its text.
    private static JsonArray List(JsonNode? node)
        => node as JsonArray ?? (node is JsonValue text && text.TryGetValue(out string? json) && json.TrimStart().StartsWith('[') ? JsonNode.Parse(json) as JsonArray : null) ?? [];

    private static double Number(JsonNode? node)
        => node is JsonValue value && value.TryGetValue(out double number) ? number
            : double.TryParse(node?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : 0;

    // The chunks a Packed Prompt's Chunks block holds, read back from its lines, for a run whose stored recall kept none; how close each came is
    // not in the block, so it reads as 0.
    public static IReadOnlyList<RecalledChunk> ReadBlock(string? packedPrompt)
    {
        var lines = (packedPrompt ?? string.Empty).ReplaceLineEndings("\n").Split('\n');
        int start = Array.FindIndex(lines, line => line.Trim() == Label);
        if (start < 0)
            return [];
        var chunks = new List<RecalledChunk>();
        foreach (string line in lines.Skip(start + 1))
        {
            var parts = line.Split(" · ", 3);
            if (parts.Length < 3)
                break;
            var said = DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : (DateTimeOffset?)null;
            chunks.Add(new RecalledChunk(string.Empty, said, parts[2].Trim(), 0, ChunkKinds.Shown(parts[1].Trim())));
        }
        return chunks;
    }

    public static string Day(DateTimeOffset? said)
        => said is { } at ? at.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "undated";

    // The chunks a recall record kept, as packedChunks carries them.
    public static IReadOnlyList<RecalledChunk> Read(JsonNode? packedChunks)
        => (packedChunks as JsonArray ?? []).OfType<JsonObject>().Select(chunk => new RecalledChunk(
                chunk["turnId"]?.ToString() ?? string.Empty,
                DateTimeOffset.TryParse(chunk["said"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null,
                chunk["chunk"]?.ToString() ?? string.Empty,
                chunk["similarity"] is JsonValue value && value.TryGetValue(out double similarity) ? similarity : 0,
                chunk["kind"]?.ToString() is { Length: > 0 } kind ? kind : ChunkKinds.Fact) { Reason = chunk["reason"]?.ToString() ?? string.Empty, WordScore = Score(chunk["wordScore"]), PromptScore = Score(chunk["promptScore"]), Equation = chunk["equation"]?.ToString() ?? string.Empty, MatchReason = chunk["matchReason"]?.ToString() ?? string.Empty, Tier = chunk["tier"]?.ToString() ?? string.Empty })
            .Where(chunk => chunk.Chunk.Length > 0).ToArray();

    public static JsonObject ToJson(RecalledChunk chunk) => new()
    {
        ["turnId"] = chunk.TurnId,
        ["said"] = chunk.Said?.ToString("o", CultureInfo.InvariantCulture),
        ["chunk"] = chunk.Chunk,
        ["kind"] = chunk.Kind,
        ["reason"] = chunk.Reason,
        ["similarity"] = Math.Round(chunk.Similarity, 4),
        ["wordScore"] = chunk.WordScore,
        ["promptScore"] = chunk.PromptScore,
        ["equation"] = chunk.Equation,
        ["matchReason"] = chunk.MatchReason,
        ["tier"] = chunk.Tier,
    };

    private static double? Score(JsonNode? node) => node is JsonValue value && value.TryGetValue(out double score) ? score : null;
}
