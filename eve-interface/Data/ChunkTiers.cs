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

    // The funnel's first stage, the turns the tiers are made from; counted beside them but never a tier get_chunks pages.
    public const string Transcripts = "Transcripts";

    public const string Everyone = "All";
    public static readonly IReadOnlyList<string> Choices = [Everyone, Bronze, Silver, Gold];

    // Each chunk's latest write, as recall reads it, beside the Silver table where it exists. Who is whose words the chunk reads: the person, eve,
    // or both for a turn's summary; Silver keeps no author yet, so it reads the person; Gold reads the authors in its ChunkKeys. A row's sources are
    // the Bronze chunks and turns behind it, counted and named by SourceKeys and SourceTurnIds, and FirstTurn to LastTurn the range of those turns.
    private static string Union => string.Join("\n",
        "union isfuzzy=true",
        $"({EveTables.Chunks} | where isnotempty(Chunk) | extend Written = ingestion_time()",
        "  | summarize arg_max(Written, Chunk, Kind, Created, UserId) by TranscriptId, Author, Position",
        $"  | extend Who = {BronzeWho}",
        $"  | project Tier = '{Bronze}', Who, Kind, Chunk, SourceBronze = tolong(0), SourceTurns = tolong(1), FirstTurn = Created, LastTurn = Created, SourceKeys = dynamic([]), SourceTurnIds = pack_array(TranscriptId)),",
        $"({EveTables.SilverChunks} | where Count >= {ChunkFolding.FewestFolded} | project Tier = '{Silver}', Who = UserId, Kind, Chunk, SourceBronze = tolong(Count), SourceTurns = tolong(array_length(TranscriptIds)), FirstTurn = FirstSaid, LastTurn = LastSaid, SourceKeys = dynamic([]), SourceTurnIds = TranscriptIds),",
        $"({ChunkDistilling.CurrentQuery} | mv-apply ChunkKey = ChunkKeys to typeof(string) on (summarize Authors = make_set(tostring(split(ChunkKey, '|')[1])))",
        $"  | extend Who = case(array_length(Authors) == 1 and tostring(Authors[0]) == '{TranscriptLanes.EveSummaryAuthor}', 'eve', set_has_element(Authors, '{TranscriptLanes.TurnSummaryAuthor}') or set_has_element(Authors, '{TranscriptLanes.EveSummaryAuthor}'), 'both', UserId)",
        $"  | project Tier = '{Gold}', Who, Kind, Chunk, SourceBronze = tolong(array_length(ChunkKeys)), SourceTurns = tolong(array_length(TranscriptIds)), FirstTurn = FirstSaid, LastTurn = LastSaid, SourceKeys = ChunkKeys, SourceTurnIds = TranscriptIds)");

    private static string BronzeWho => $"case(Author == '{TranscriptLanes.EveSummaryAuthor}', 'eve', Author == '{TranscriptLanes.TurnSummaryAuthor}', 'both', UserId)";

    // The most of a row's sources one press opens, so a Silver chunk said in hundreds of turns still answers quickly.
    public const int MostSourcesShown = 100;

    // The Bronze chunks a row names by key, TranscriptId|Author|Position as ChunkDistilling.Statement.Key writes it; null when it names none.
    public static string? SourceChunksQuery(IReadOnlyList<string> keys)
    {
        var shown = keys.Where(key => key.Contains('|', System.StringComparison.Ordinal)).Distinct().Take(MostSourcesShown).ToList();
        if (shown.Count == 0)
            return null;
        string turns = string.Join(", ", shown.Select(key => KustoText.Quote(key[..key.IndexOf('|', System.StringComparison.Ordinal)])).Distinct());
        return string.Join("\n",
            $"{EveTables.Chunks} | where TranscriptId in ({turns}) and isnotempty(Chunk) | extend Written = ingestion_time()",
            "| summarize arg_max(Written, Chunk, Kind, Created, UserId) by TranscriptId, Author, Position",
            $"| where strcat(TranscriptId, '|', Author, '|', tostring(Position)) in ({string.Join(", ", shown.Select(KustoText.Quote))})",
            $"| project Who = {BronzeWho}, Kind, Chunk, Created",
            "| order by Created desc");
    }

    // The turns a row names, each once with its prompt and answer, newest first, only the person asking's; null when it names none.
    public static string? SourceTurnsQuery(IReadOnlyList<string> transcriptIds, string userId)
    {
        var shown = transcriptIds.Where(id => id.Length > 0).Distinct().Take(MostSourcesShown).ToList();
        if (shown.Count == 0)
            return null;
        return string.Join("\n",
            $"let Exchanges = {EveTables.Transcripts} | where TranscriptId in ({string.Join(", ", shown.Select(KustoText.Quote))}) | distinct ExchangeId;",
            $"{EveTables.Transcripts} | where Role == '{TranscriptRoles.Exchange}' and ExchangeId in (Exchanges) and {TranscriptUser.Is(KustoText.Quote(userId))}",
            "| summarize arg_min(Timestamp, Prompt, Response) by ExchangeId",
            "| project Timestamp, Prompt, Response",
            "| order by Timestamp desc");
    }

    public static string PageQuery(int skip, int take, string search, string tier = Everyone)
    {
        string filter = search.Trim().Length == 0 ? string.Empty : $"\n| where Chunk contains {KustoText.Quote(search.Trim())}";
        if (tier is Bronze or Silver or Gold)
            filter += $"\n| where Tier == '{tier}'";
        return $"{Union}{filter}\n| order by LastTurn desc, Tier asc\n| serialize Row = row_number()\n| where Row > {skip.ToString(CultureInfo.InvariantCulture)}\n| take {(take + 1).ToString(CultureInfo.InvariantCulture)}";
    }

    // Every tier's count and, as the funnel's first stage, every turn's, counted as TranscriptPageQuery groups a turn, by ExchangeId.
    public static string CountQuery => string.Join("\n",
        $"let ChunkRows = {Union};",
        "union (ChunkRows | summarize Chunks = count() by Tier),",
        $"({EveTables.Transcripts} | where Role != '{TranscriptRoles.Feedback}' | summarize Chunks = count_distinct(ExchangeId) | extend Tier = '{Transcripts}')");
}
