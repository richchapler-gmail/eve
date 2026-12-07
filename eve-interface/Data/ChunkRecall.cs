using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace eve.Data;

// One chunk recall found for a prompt: the turn it came from, when it was said, the chunk and how close it is to the prompt.
public sealed record RecalledChunk(string TurnId, DateTimeOffset? Said, string Chunk, double Similarity, string Kind = ChunkKinds.Fact);

// query_chunks and the Chunks block of a Packed Prompt: the person's own chunks closest to the prompt, packed in place of whole turns whenever any is
// close enough, the turns being the fallback. eve-documentation/DECISIONS.md#decision-recall-packs-chunks-and-falls-back-to-turns
public static class ChunkRecall
{
    // How close a chunk must be to the prompt to be packed; text-embedding-3-large puts a chunk that answers near 0.5 and an unrelated one near 0.2.
    public const double Bar = 0.45;

    public const string Label = "Chunks:";

    // The person's chunks, the latest of each place in each turn, closest first above the bar, as many as Most Chunks Packed on Enrich Settings;
    // only their own side, since eve's chunks are her reading.
    public static string Query(IReadOnlyList<double> promptVector, string userId, string currentTurnId)
        => string.Join("\n",
            $"let PromptVector = dynamic({RecallQueries.Shortened(new JsonArray(promptVector.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()))});",
            $"let MostPacked = max_of(1, toint(round({RecallRankSetting.PackedChunks.LiveValueKql})));",
            $"{EveTables.Chunks}",
            $"| where UserId == {KustoText.Quote(userId)} and Author == \"{TranscriptLanes.UserSummaryAuthor}\" and TranscriptId != {KustoText.Quote(currentTurnId)}",
            "| summarize arg_max(Created, Chunk, Embedding, Kind) by TranscriptId, Position",
            "| extend Similarity = series_cosine_similarity(Embedding, PromptVector)",
            $"| where Similarity >= {Bar.ToString("0.00", CultureInfo.InvariantCulture)}",
            "| order by Similarity desc",
            "| where row_number() <= MostPacked",
            "| project TurnId = TranscriptId, Created, Chunk, Similarity, Kind");

    // The Chunks block as packed: one chunk a line, the day it was said first, newest first, so where two disagree the later reads as the later.
    public static string Block(IReadOnlyList<RecalledChunk> chunks)
        => chunks.Count == 0 ? string.Empty
            : Label + "\n" + string.Join("\n", chunks.OrderByDescending(chunk => chunk.Said ?? DateTimeOffset.MinValue)
                .Select(chunk => $"{Day(chunk.Said)} · {chunk.Kind} · {chunk.Chunk}"));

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
            chunks.Add(new RecalledChunk(string.Empty, said, parts[2].Trim(), 0, parts[1].Trim()));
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
                chunk["kind"]?.ToString() is { Length: > 0 } kind ? kind : ChunkKinds.Fact))
            .Where(chunk => chunk.Chunk.Length > 0).ToArray();

    public static JsonObject ToJson(RecalledChunk chunk) => new()
    {
        ["turnId"] = chunk.TurnId,
        ["said"] = chunk.Said?.ToString("o", CultureInfo.InvariantCulture),
        ["chunk"] = chunk.Chunk,
        ["kind"] = chunk.Kind,
        ["similarity"] = Math.Round(chunk.Similarity, 4),
    };
}
