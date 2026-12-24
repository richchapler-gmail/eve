using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// rechunk_chunks asked for refused: the facts an earlier, stricter gate kept out of Silver, judged again by today's gates from the quarantine alone,
// since their Bronze is behind the read-through mark and no model call makes them twice. decision-a-refused-fact-is-judged-again-when-the-gates-change
public static class ChunkRegating
{
    public const string RefusedField = "refused";

    // One Bronze chunk behind a refused fact.
    public sealed record Refused(string Subject, string Fact, ChunkRechunking.Bronze Behind);

    // The person's refused facts Silver does not hold, a misread chunk being no refused fact, a row for each Bronze chunk behind one that is still there, in its latest write.
    public static string RefusedQuery(string userId)
        => string.Join("\n",
            $"let Facts = {EveTables.SilverQuarantine} | where UserId == {KustoText.Quote(userId)} and isnotempty(Subject) and isnotempty(Chunk) and Reason !in ({KustoText.Quote(ChunkRechunking.Misread)}, {KustoText.Quote(ChunkRechunking.BorneOut)})",
            "  | summarize arg_max(Rechunked, BronzeKeys) by Subject, Chunk",
            $"  | join kind=leftanti ({ChunkRechunking.CurrentRows} | where UserId == {KustoText.Quote(userId)} | project Subject, Chunk) on Subject, Chunk",
            "  | mv-expand BronzeKey = BronzeKeys to typeof(string)",
            "  | project Subject, Fact = Chunk, BronzeKey;",
            $"{EveTables.Chunks} | where UserId == {KustoText.Quote(userId)} and isnotempty(Chunk) | extend Written = ingestion_time()",
            "| summarize arg_max(Written, Kind, Created) by TranscriptId, Author, Position",
            "| extend BronzeKey = strcat(TranscriptId, '|', Author, '|', tostring(Position))",
            "| join kind=inner Facts on BronzeKey",
            "| project Subject, Fact, TranscriptId, Author, Position, Kind, Created",
            "| order by Created asc, TranscriptId asc, Author asc, Position asc");

    // The quarantine keeps no kind and no lasting, so a fact put back takes its Bronze chunk's kind and is not called lasting.
    public static ChunkRechunking.Outcome Judge(string userId, IReadOnlyList<Refused> refused, DateTime rechunked, string model = ChunkRechunking.Model)
    {
        var chunks = refused.Select(row => row.Behind).ToList();
        var refinements = refused.Select((row, index) => (row.Subject, row.Fact, Number: index + 1))
            .GroupBy(row => (row.Subject, row.Fact))
            .Select(fact => new ChunkRechunking.Refinement(fact.Key.Subject, fact.Key.Fact, string.Empty, false, fact.Select(row => row.Number).ToList()))
            .ToList();
        return ChunkRechunking.Gate(userId, chunks, refinements, rechunked, model);
    }
}
