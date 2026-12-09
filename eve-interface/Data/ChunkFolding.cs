using System.Globalization;

namespace maas.Data;

// Sleep's first step: every person's Bronze chunks, the ones each turn makes, folded into Silver, each set of near-identical chunks one row with
// its newest words, how many times and when it was said, and every turn behind it. Near-identical is the same words or a cosine at or above
// SameBar; closer calls need a model to judge and are left as they are. The table is replaced whole, so a purged chunk never outlives its fold.
public static class ChunkFolding
{
    public const double SameBar = 0.95;
    // The embedding model's leading dimensions stand for the whole vector, so near-identical is judged on these; see DECISIONS.
    public const int LinkDimensions = 256;

    public static string Command => string.Join("\n",
        $".set-or-replace {EveTables.SilverChunks} <|",
        $"let Bronze = materialize({EveTables.Chunks}",
        "| where isnotempty(Chunk) and array_length(Embedding) > 0",
        "| extend Written = ingestion_time()",
        "| summarize arg_max(Written, Chunk, Kind, Embedding, Created, UserId) by TranscriptId, Author, Position",
        "| extend Key = strcat(TranscriptId, '|', Author, '|', tostring(Position)), Words = trim(@'\\s+', replace_regex(tolower(Chunk), @'\\s+', ' ')));",
        // Pairs carry the vector's first LinkDimensions only, within one person and one kind: whole vectors on every pair ran Data Explorer out of memory.
        $"let Short = Bronze | project UserId, Kind, Key, Words, Created, Vector = array_slice(Embedding, 0, {(LinkDimensions - 1).ToString(CultureInfo.InvariantCulture)});",
        "let Linked = Short",
        "| join kind=inner hint.strategy=shuffle (Short | project UserId, Kind, OtherKey = Key, OtherWords = Words, OtherVector = Vector, OtherCreated = Created) on UserId, Kind",
        $"| where Words == OtherWords or series_cosine_similarity(Vector, OtherVector) >= {SameBar.ToString(CultureInfo.InvariantCulture)}",
        "| summarize arg_min(OtherCreated, OtherKey) by Key",
        "| project Key, Representative = OtherKey;",
        "Bronze",
        "| join kind=inner Linked on Key",
        "| summarize arg_max(Created, Chunk, Kind, Embedding), Count = count(), FirstSaid = min(Created), TranscriptIds = make_set(TranscriptId) by UserId, Representative",
        "| project UserId, Chunk, Kind, Embedding, Count, FirstSaid, LastSaid = Created, TranscriptIds, Folded = now()");

    // How many Silver chunks there are, zero before the table exists.
    public const string SilverCountQuery = "union isfuzzy=true (" + EveTables.SilverChunks + " | count), (print Count = 0) | summarize Silver = sum(Count)";
}
