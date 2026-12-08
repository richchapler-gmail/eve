using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using eve.Data;

namespace eve.Test;

// The Governance page's statistics: how many turns there are, how many chunks they made, and how many lack what recall needs, a summary, chunks or
// vectors, so what a purge or backfill would change is counted before it runs.
public static class TurnStatistics
{
    public static string Query => string.Join("\n",
        $"{EveTables.Transcripts}",
        "| where Role == 'Exchange'",
        "| summarize arg_max(Timestamp, PromptEmbedding) by TurnId = TranscriptId",
        $"| lookup kind=leftouter ({EveTables.Chunks} | summarize Summaries = countif(Author == '{TranscriptLanes.TurnSummaryAuthor}'), Pieces = countif(Author != '{TranscriptLanes.TurnSummaryAuthor}') by TurnId = TranscriptId) on TurnId",
        "| summarize Turns = count(), Chunks = sum(coalesce(Pieces, 0)), NoSummary = countif(coalesce(Summaries, 0) == 0),",
        "    NoChunks = countif(coalesce(Pieces, 0) == 0), NoVectors = countif(array_length(PromptEmbedding) == 0)",
        $"| extend Silver = toscalar({ChunkFolding.SilverCountQuery})");

    // Each count under its name, in the order a reader asks: how much there is, then what is missing.
    public static IReadOnlyList<(string Name, string Value)> Read(IReadOnlyList<KustoRow> rows)
    {
        bool any = rows is { Count: > 0 };
        string Count(string column) => ((long)(any ? rows![0].Number(column) ?? 0 : 0)).ToString("N0", CultureInfo.InvariantCulture);
        return
        [
            ("Turns", Count("Turns")),
            ("Bronze chunks", Count("Chunks")),
            ("Silver chunks", Count("Silver")),
            ("Without a summary", Count("NoSummary")),
            ("Without chunks", Count("NoChunks")),
            ("Without vectors", Count("NoVectors")),
        ];
    }
}
