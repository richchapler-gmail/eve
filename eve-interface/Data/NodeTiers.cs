using System;
using System.Collections.Generic;

namespace maas.Data;

// The nodes above Bronze, each a row in its own table with the whole line it came from. A change is a new row of the same id and the newest Made is read,
// so any earlier day can still be. decision-silver-and-gold-nodes-are-versions-with-their-whole-lineage
public static class NodeTiers
{
    public const string BronzeNodeTier = "Bronze Node";
    public const string SilverNodeTier = "Silver Node";
    public const string GoldNodeTier = "Gold Node";

    // A Bronze node is one word one speaker said in one turn, a row of Nodes, and this is how the tiers above name it, as a Bronze chunk is named.
    public static string BronzeNodeId(string transcriptId, string author, string word) => $"{transcriptId}|{author}|{word}";

    // One thing said in one or more turns, its duplicates joined and every form it was said in kept. Its vector is EntityVectors' own for its Words.
    // IsCurrent is false on the row that takes it apart again.
    public sealed record SilverNode(string UserId, string SilverNodeId, string Words, IReadOnlyList<string> Forms, string Type,
        IReadOnlyList<string> BronzeNodeIds, IReadOnlyList<string> ChunkIds, IReadOnlyList<string> TranscriptIds, bool IsCurrent, string Model, DateTime Made);

    // The thing itself, every name for it joined, made from Silver nodes alone.
    public sealed record GoldNode(string UserId, string GoldNodeId, string Words, IReadOnlyList<string> Names, string Type,
        IReadOnlyList<string> SilverNodeIds, IReadOnlyList<string> BronzeNodeIds, IReadOnlyList<string> ChunkIds, IReadOnlyList<string> TranscriptIds,
        bool IsCurrent, string Model, DateTime Made);
}
