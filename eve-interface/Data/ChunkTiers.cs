using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// The Chunks page's medallion: every chunk with its tier, Bronze as each turn made it and Silver as ChunkFolding folded it, read as one list,
// newest said first; Gold is each subject's newest Distilled Chunks.
public static class ChunkTiers
{
    public const string Bronze = "Bronze";
    public const string Silver = "Silver";
    public const string Gold = "Gold";

    public const string Everyone = "All";
    public static readonly IReadOnlyList<string> Choices = [Everyone, Bronze, Silver, Gold];

    // Each chunk's latest write, as recall reads it, beside the Silver table where it exists. Who is whose words the chunk reads: the person, eve,
    // or both for a turn's summary; Silver keeps no author yet, so it reads the person; Gold reads the authors in its ChunkKeys. A row's sources are
    // the Bronze chunks and turns behind it, and FirstTurn to LastTurn the range of those turns.
    private static string Union => string.Join("\n",
        "union isfuzzy=true",
        $"({EveTables.Chunks} | where isnotempty(Chunk) | extend Written = ingestion_time()",
        "  | summarize arg_max(Written, Chunk, Kind, Created, UserId) by TranscriptId, Author, Position",
        $"  | extend Who = case(Author == '{TranscriptLanes.EveSummaryAuthor}', 'eve', Author == '{TranscriptLanes.TurnSummaryAuthor}', 'both', UserId)",
        $"  | project Tier = '{Bronze}', Who, Kind, Chunk, SourceBronze = tolong(0), SourceTurns = tolong(1), FirstTurn = Created, LastTurn = Created),",
        $"({EveTables.SilverChunks} | where Count >= {ChunkFolding.FewestFolded} | project Tier = '{Silver}', Who = UserId, Kind, Chunk, SourceBronze = tolong(Count), SourceTurns = tolong(array_length(TranscriptIds)), FirstTurn = FirstSaid, LastTurn = LastSaid),",
        $"({ChunkDistilling.CurrentQuery} | mv-apply ChunkKey = ChunkKeys to typeof(string) on (summarize Authors = make_set(tostring(split(ChunkKey, '|')[1])))",
        $"  | extend Who = case(array_length(Authors) == 1 and tostring(Authors[0]) == '{TranscriptLanes.EveSummaryAuthor}', 'eve', set_has_element(Authors, '{TranscriptLanes.TurnSummaryAuthor}') or set_has_element(Authors, '{TranscriptLanes.EveSummaryAuthor}'), 'both', UserId)",
        $"  | project Tier = '{Gold}', Who, Kind, Chunk, SourceBronze = tolong(array_length(ChunkKeys)), SourceTurns = tolong(array_length(TranscriptIds)), FirstTurn = FirstSaid, LastTurn = LastSaid)");

    public static string PageQuery(int skip, int take, string search, string tier = Everyone)
    {
        string filter = search.Trim().Length == 0 ? string.Empty : $"\n| where Chunk contains {KustoText.Quote(search.Trim())}";
        if (tier is Bronze or Silver or Gold)
            filter += $"\n| where Tier == '{tier}'";
        return $"{Union}{filter}\n| order by LastTurn desc, Tier asc\n| serialize Row = row_number()\n| where Row > {skip.ToString(CultureInfo.InvariantCulture)}\n| take {(take + 1).ToString(CultureInfo.InvariantCulture)}";
    }

    public static string CountQuery => $"{Union}\n| summarize Chunks = count() by Tier";
}
