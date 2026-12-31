using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// A chunk filed as the wrong kind is filed again by whoever has read it: a joke kept as a fact, or a plain fact kept as figurative, which nothing recalls until it is put back.
// decision-a-joke-is-kept-and-never-remembered
public static class KeptJokes
{
    public const string MarkFunctionName = "mark_jokes";
    public const string KeysField = "keys";
    public const string KindField = "kind";

    // A turn's chunks are read and written again with their vectors, so a call holds few turns and one read fewer still.
    public const int MostTurnsMarked = 40;
    public const int TurnsPerRead = 8;

    // Every row of the turns named, each turn's last summarizing whole with its vectors, since a turn is written again whole: recall reads only a turn's
    // latest writing, so one chunk written alone would hide the rest of its turn.
    public static string TurnsQuery(string userId, IReadOnlyList<string> transcriptIds)
        => string.Join("\n",
            Chunks.LatestWrite($"({EveTables.Chunks} | where UserId == {KustoText.Quote(userId)} and TranscriptId in ({Quoted(transcriptIds)}) | extend Written = ingestion_time())"),
            "| summarize arg_max(Written, Chunk, Embedding, Created, Kind) by TranscriptId, Author, Position",
            "| project TranscriptId, Author, Position, Chunk, Embedding, Created, Kind");

    // The person's chunks now filed as jokes, one taken back left out, so Silver standing on an earlier joke and this one alone ends too.
    public static string EarlierQuery(string userId)
        => $"{EveTables.Chunks} | where UserId == {KustoText.Quote(userId)} | summarize arg_max(ingestion_time(), Kind) by TranscriptId, Author, Position"
            + $" | where Kind in ({string.Join(", ", ChunkKinds.NotMeant.Select(KustoText.Quote))}) | project Key = strcat(TranscriptId, '|', Author, '|', tostring(Position))";

    // Gold that stands on one of these chunks, to be distilled again by its subject.
    public static string GoldQuery(string userId, IReadOnlyList<string> keys)
        => string.Join("\n",
            $"{ChunkDistilling.CurrentQuery} | where UserId == {KustoText.Quote(userId)}",
            $"| where array_length(set_intersect(ChunkKeys, dynamic([{Quoted(keys)}]))) > 0",
            "| project Subject, Chunk, ChunkKeys");

    // A turn's rows with the named ones given the kind, or none when each has it already; everything else goes back as it was.
    public static IReadOnlyList<ChunkRecord> Marked(IReadOnlyList<ChunkRecord> turn, IReadOnlySet<string> keys, string kind)
        => turn.Any(row => keys.Contains(KeyOf(row)) && row.Kind != kind)
            ? turn.Select(row => keys.Contains(KeyOf(row)) ? row with { Kind = kind } : row).ToList()
            : [];

    public static string KeyOf(ChunkRecord row) => $"{row.TranscriptId}|{row.Author}|{row.Position.ToString(CultureInfo.InvariantCulture)}";

    private static string Quoted(IReadOnlyList<string> values) => string.Join(", ", values.Distinct(StringComparer.Ordinal).Select(KustoText.Quote));
}
