using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// One memory packed, drawn as a chunk's pill is: its kind small before its words, the whole of it with its place and time on hover; Place is its
// number in the Packed Prompt, which its score line names, so the pill can carry its own why.
public sealed record PackedMemoryShown(string Kind, string Chunk, string Tip, int Place = 0);

// The memories of a Packed Prompt as the Transcript page's pills, read by PackedMemories, so a memory reads as the turn's own chunks do.
public static class PackedMemoryPills
{
    public const string ConversationKind = "conversation";

    public static IReadOnlyList<PackedMemoryShown> Of(string? packedPrompt)
        => PackedMemories.Read(packedPrompt).Select(Pill).ToArray();

    private static PackedMemoryShown Pill(PackedMemory memory)
    {
        string place = $"#{memory.Place}{(memory.PromptChunk.Length > 0 ? $", for {memory.PromptChunk}" : string.Empty)}";
        if (memory.IsChunk)
        {
            string[] parts = memory.Lines[0].Split(" · ", 3);
            return new PackedMemoryShown(parts[1], parts[2], $"{place}, {parts[0]}: {parts[2]}", memory.Place);
        }
        var rows = memory.Rows;
        string said = rows.Count > 0 ? string.Join("  ", rows.Select(row => $"{row.Who}: {row.Said}")) : string.Join(" ", memory.Lines);
        return new PackedMemoryShown(ConversationKind, said, $"{place}, {(rows.Count > 0 ? rows[0].When : string.Empty)}: {said}", memory.Place);
    }
}
