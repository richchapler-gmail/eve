using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace eve.Data;

// The Chunks page's medallion: every chunk with its tier, Bronze as each turn made it and Silver as ChunkFolding folded it, read as one list,
// newest said first; Gold, confirmed by the person, comes with confirming.
public static class ChunkTiers
{
    public const string Bronze = "Bronze";
    public const string Silver = "Silver";
    public const string Gold = "Gold";

    // Each chunk's latest write, as recall reads it, beside the Silver table where it exists.
    private static string Union => string.Join("\n",
        "union isfuzzy=true",
        $"({EveTables.Chunks} | where isnotempty(Chunk) | extend Written = ingestion_time()",
        "  | summarize arg_max(Written, Chunk, Kind, Created) by TranscriptId, Author, Position",
        $"  | project Tier = '{Bronze}', Kind, Chunk, Said = tolong(1), LastSaid = Created, Turns = tolong(1)),",
        $"({EveTables.SilverChunks} | project Tier = '{Silver}', Kind, Chunk, Said = tolong(Count), LastSaid, Turns = tolong(array_length(TranscriptIds)))");

    public static string PageQuery(int skip, int take, string search)
    {
        string filter = search.Trim().Length == 0 ? string.Empty : $"\n| where Chunk contains {KustoText.Quote(search.Trim())}";
        return $"{Union}{filter}\n| order by LastSaid desc, Tier asc\n| serialize Row = row_number()\n| where Row > {skip.ToString(CultureInfo.InvariantCulture)}\n| take {(take + 1).ToString(CultureInfo.InvariantCulture)}";
    }

    public static string CountQuery => $"{Union}\n| summarize Chunks = count() by Tier";

    // "Bronze 1,087 | Silver 640 | Gold 0", every tier named even when it has none.
    public static string CountsLine(IReadOnlyDictionary<string, long> counts)
        => string.Join(FooterStatus.Separator, new[] { Bronze, Silver, Gold }.Select(tier => $"{tier} {(counts.TryGetValue(tier, out long count) ? count : 0).ToString("N0", CultureInfo.InvariantCulture)}"));
}
