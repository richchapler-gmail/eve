using System.Globalization;

namespace eve.Data;

// Sleep's first step: every person's Bronze chunks, the ones each turn makes, folded into Silver, each set of near-identical chunks one row with
// its newest words, how many times and when it was said, and every turn behind it. Near-identical is the same words or a cosine at or above
// SameBar; closer calls need a model to judge and are left as they are. The table is replaced whole, so a purged chunk never outlives its fold.
public static class ChunkFolding
{
    public const double SameBar = 0.95;

    public static string Command => string.Join("\n",
        $".set-or-replace {EveTables.SilverChunks} <|",
        $"let Bronze = materialize({EveTables.Chunks}",
        "| where isnotempty(Chunk) and array_length(Embedding) > 0",
        "| extend Written = ingestion_time()",
        "| summarize arg_max(Written, Chunk, Kind, Embedding, Created, UserId) by TranscriptId, Author, Position",
        "| extend Key = strcat(TranscriptId, '|', Author, '|', tostring(Position)), Words = trim(@'\\s+', replace_regex(tolower(Chunk), @'\\s+', ' ')));",
        "let Linked = Bronze",
        "| project UserId, Key, Words, Embedding",
        "| join kind=inner (Bronze | project UserId, OtherKey = Key, OtherWords = Words, OtherEmbedding = Embedding, OtherCreated = Created) on UserId",
        $"| where Words == OtherWords or series_cosine_similarity(Embedding, OtherEmbedding) >= {SameBar.ToString(CultureInfo.InvariantCulture)}",
        "| summarize arg_min(OtherCreated, OtherKey) by Key",
        "| project Key, Representative = OtherKey;",
        "Bronze",
        "| join kind=inner Linked on Key",
        "| summarize arg_max(Created, Chunk, Kind, Embedding), Count = count(), FirstSaid = min(Created), TranscriptIds = make_set(TranscriptId) by UserId, Representative",
        "| project UserId, Chunk, Kind, Embedding, Count, FirstSaid, LastSaid = Created, TranscriptIds, Folded = now()");

    // How many Silver chunks there are, zero before the table exists.
    public const string SilverCountQuery = "union isfuzzy=true (" + EveTables.SilverChunks + " | count), (print Count = 0) | summarize Silver = sum(Count)";
}
