using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// One packed memory's score against each Prompt Chunk, in the order said, and their sum, as its Equation line wrote them; Scores is empty where
// the line kept no sum, a memory packed before Prompt Chunks were added up.
public sealed record PromptChunkMemory(int Place, string Kind, string Chunk, IReadOnlyList<string> Scores, string Sum, string MatchReason = "");

// One Prompt Chunk as its line in the Packed Prompt says it, and the memories packed under it.
public sealed record PromptChunkShown(int Number, string Text, IReadOnlyList<PromptChunkMemory> Memories);

// A Packed Prompt of several Prompt Chunks read back for the Transcripts page: each chunk, the memories recalled for it and every one's score for
// each chunk with its sum, so the page shows the math the pack was ranked by. decision-each-prompt-chunk-is-recalled-for
public static class PromptChunkSums
{
    private static readonly Regex ChunkLine = new(@"^Prompt Chunk (?<number>\d+): (?<text>.*)$", RegexOptions.Compiled);

    // "Σ Sᵢ = 0.62 + 0.41 + 0.1 = 1.13", as RecallList.SumEquation writes it; null for an equation of any other shape.
    private static readonly Regex Sum = new(@"^Σ Sᵢ = (?<scores>.+) = (?<sum>[\d.]+)$", RegexOptions.Compiled);

    public static (IReadOnlyList<string> Scores, string Sum)? Parts(string? equation)
        => Sum.Match((equation ?? string.Empty).Trim()) is { Success: true } sum
            ? (sum.Groups["scores"].Value.Split(" + ").Select(score => score.Trim()).ToArray(), sum.Groups["sum"].Value)
            : null;

    // None for a prompt of one chunk, since its memories' scores are already their own.
    public static IReadOnlyList<PromptChunkShown> Of(string? packedPrompt, IReadOnlyList<RecallScoreLine> lines)
    {
        var chunks = PackedMemories.PromptChunkLines(packedPrompt)
            .Select(line => ChunkLine.Match(line)).Where(match => match.Success)
            .Select(match => (Number: int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture), Line: match.Value, Text: match.Groups["text"].Value))
            .ToList();
        if (chunks.Count < 2)
            return [];
        var memories = PackedMemories.Read(packedPrompt);
        return chunks.Select(chunk => new PromptChunkShown(chunk.Number, chunk.Text, memories
            .Where(memory => memory.PromptChunk == chunk.Line)
            .Select(memory => Memory(memory, lines.FirstOrDefault(line => line.Name == $"Memory {memory.Place.ToString(CultureInfo.InvariantCulture)}")))
            .ToArray())).ToArray();
    }

    private static PromptChunkMemory Memory(PackedMemory memory, RecallScoreLine? line)
    {
        var (kind, text) = memory.IsChunk && memory.Lines[0].Split(" · ", 3) is { Length: 3 } parts
            ? (parts[1], parts[2])
            : (PackedMemoryPills.ConversationKind, memory.Rows.FirstOrDefault().Said ?? string.Join(" ", memory.Lines));
        var sum = Parts(line?.Equation);
        string total = sum?.Sum ?? (line is null ? string.Empty : line.Score.ToString("0.####", CultureInfo.InvariantCulture));
        return new PromptChunkMemory(memory.Place, kind, text, sum?.Scores ?? [], total, line?.MatchReason ?? string.Empty);
    }
}
