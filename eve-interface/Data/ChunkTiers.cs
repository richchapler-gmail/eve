using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// The Chunks page's medallion: every chunk with its tier, Bronze as each turn made it and Silver as Re-Chunk made it stand alone, read as one list,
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

    // A Silver row's Kind when Re-Chunk kept the fact out, shown in the Silver tier with its Reason but never counted as Silver.
    public const string Quarantined = "quarantined";

    // Each subject's facts its latest Re-Chunk kept out, so a gate that fails is seen as it lands and an older run's reasons do not pile up; one put
    // back in Silver since is refused no longer. A misread chunk goes by its own newest reading, since the row that bears it out names no subject.
    public static string CurrentQuarantine
        => $"{EveTables.SilverQuarantine} | join kind=inner ({EveTables.SilverQuarantine} | summarize Rechunked = max(Rechunked) by UserId, Subject) on UserId, Subject, Rechunked | where Reason != '{ChunkRechunking.BorneOut}'"
            + $" | extend Key = iff(Reason == '{ChunkRechunking.Misread}', tostring(BronzeKeys[0]), ''), ChunkText = Chunk"
            + $" | join kind=leftanti ({ChunkRechunking.BorneOutRows} | project UserId, Key, ChunkText) on UserId, Key, ChunkText"
            + $" | join kind=leftanti ({ChunkRechunking.CurrentRows} | project UserId, Subject, Chunk) on UserId, Subject, Chunk";

    // Each chunk's latest write beside its Silver and Gold. Who is whose words it reads, the person, eve or both, never whose memory it is: Silver and
    // Gold read it from the authors in the keys they stand on. Sources are the Bronze and turns behind a row, FirstTurn to LastTurn their range.
    // One person's alone, so a benchmark's made-up history, kept under a user of its own, is neither listed nor counted; everyone's when none is named.
    private static string Of(string userId) => userId.Length == 0 ? string.Empty : $" | where UserId == {KustoText.Quote(userId)}";

    private static string Union(string userId) => string.Join("\n",
        "union isfuzzy=true",
        $"({EveTables.Chunks}{Of(userId)} | where isnotempty(Chunk) | extend Written = ingestion_time()",
        "  | summarize arg_max(Written, Chunk, Kind, Created, UserId) by TranscriptId, Author, Position",
        $"  | extend Who = {BronzeWho}",
        $"  | project Tier = '{Bronze}', Who, Kind, Chunk, SourceBronze = tolong(0), SourceTurns = tolong(1), FirstTurn = Created, LastTurn = Created, SourceKeys = dynamic([]), SourceTurnIds = pack_array(TranscriptId), Reason = ''),",
        $"({ChunkRechunking.CurrentRows}{Of(userId)} | project Tier = '{Silver}', Who = {KeysWho("BronzeKeys")}, Kind, Chunk, SourceBronze = tolong(array_length(BronzeKeys)), SourceTurns = tolong(array_length(TranscriptIds)), FirstTurn = ValidFrom, LastTurn = Rechunked, SourceKeys = BronzeKeys, SourceTurnIds = TranscriptIds, Reason = '', Lasting = iff(Lasting, 'yes', 'no')),",
        $"({CurrentQuarantine}{Of(userId)} | project Tier = '{Silver}', Who = {KeysWho("BronzeKeys")}, Kind = '{Quarantined}', Chunk, SourceBronze = tolong(array_length(BronzeKeys)), SourceTurns = tolong(array_length(TranscriptIds)), FirstTurn = Rechunked, LastTurn = Rechunked, SourceKeys = BronzeKeys, SourceTurnIds = TranscriptIds, Reason),",
        $"({ChunkDistilling.CurrentQuery} {ChunkDistilling.OncePerFact()}{Of(userId)} | project {GoldColumns})");

    private static string GoldColumns => $"Tier = '{Gold}', Who = {KeysWho("ChunkKeys")}, Kind, Chunk, SourceBronze = tolong(array_length(ChunkKeys)), SourceTurns = tolong(array_length(TranscriptIds)), FirstTurn = FirstSaid, LastTurn = LastSaid, SourceKeys = ChunkKeys, SourceTurnIds = TranscriptIds, Reason = ''";

    private static string BronzeWho => $"case(Author == '{TranscriptLanes.EveSummaryAuthor}', 'eve', Author == '{TranscriptLanes.TurnSummaryAuthor}', 'both', UserId)";

    // Whose words a row standing on several Bronze chunks reads, by the author inside each key, TranscriptId|Author|Position: eve's when every key is
    // hers, both when some are or a key is a whole turn's, else the person's, a row with no keys among them.
    public static string KeysWho(string keys)
        => $"case(array_length({keys}) > 0 and countof(tostring({keys}), '|{TranscriptLanes.EveSummaryAuthor}|') == array_length({keys}), 'eve', tostring({keys}) contains_cs '|{TranscriptLanes.EveSummaryAuthor}|' or tostring({keys}) contains_cs '|{TranscriptLanes.TurnSummaryAuthor}|', 'both', UserId)";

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

    // The current Silver a row's Bronze keys stand behind, only the person asking's, so a Gold row reads back through Silver to Bronze; null when it names none.
    public static string? SourceSilverQuery(IReadOnlyList<string> keys, string userId)
    {
        var shown = keys.Where(key => key.Contains('|', System.StringComparison.Ordinal)).Distinct().Take(MostSourcesShown).ToList();
        if (shown.Count == 0)
            return null;
        return string.Join("\n",
            $"{ChunkRechunking.CurrentRows} | where UserId == {KustoText.Quote(userId)}",
            $"| where array_length(set_intersect(BronzeKeys, dynamic([{string.Join(", ", shown.Select(KustoText.Quote))}]))) > 0",
            "| project Subject, Kind, Chunk, Rechunked",
            "| order by Rechunked desc");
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

    // What was said in most turns first, over the whole tier and not the page alone.
    public const string MostSaid = "Most Said", MostSilver = "Most Silver", MostBronze = "Most Bronze";

    private static string OrderOf(string sort, string tier) => sort switch
    {
        MostSaid => "SourceTurns desc, ",
        MostBronze => "SourceBronze desc, ",
        MostSilver when tier == Gold => "SourceSilver desc, ",
        _ => string.Empty,
    };

    // Gold alone, each row with how many Silver facts stand on the Bronze it was made from, as a press on its count finds them.
    private static string GoldWithSilver(string userId) => string.Join("\n",
        $"let GoldRows = materialize({ChunkDistilling.CurrentQuery}",
        $"{ChunkDistilling.OncePerFact()}{Of(userId)} | project UserId, Subject, Chunk, Kind, ChunkKeys, TranscriptIds, FirstSaid, LastSaid);",
        "let GoldKeys = GoldRows | project UserId, Subject, Chunk, ChunkKeys | mv-expand BronzeKey = ChunkKeys to typeof(string);",
        $"let SilverKeys = {ChunkRechunking.CurrentRows} | project UserId, SilverId, BronzeKeys | mv-expand BronzeKey = BronzeKeys to typeof(string) | project UserId, SilverId, BronzeKey;",
        "let SilverBehind = GoldKeys | join kind=inner SilverKeys on UserId, BronzeKey | summarize SourceSilver = count_distinct(SilverId) by UserId, Subject, Chunk;",
        $"GoldRows | join kind=leftouter SilverBehind on UserId, Subject, Chunk | project {GoldColumns}, SourceSilver = coalesce(SourceSilver, 0)");

    // Gold for one person alone, each row as the graph reads it; a query with no person named is refused, never read as everyone's.
    public static string GoldForPerson(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new System.ArgumentException("A person is named, since Gold is only ever read for one.", nameof(userId));
        return string.Join("\n",
            ChunkDistilling.CurrentQuery,
            $"{ChunkDistilling.OncePerFact()}\n| where UserId == {KustoText.Quote(userId)} | project UserId, Subject, Chunk, ChunkKeys, TranscriptIds, FirstSaid, LastSaid");
    }

    // One Gold row as the graph reads it: its subject, its words, the turns behind it and when it was first and last said.
    public sealed record GoldMemory(string Subject, string Chunk, IReadOnlyList<string> TranscriptIds, DateTimeOffset? FirstSaid, DateTimeOffset? LastSaid);

    public static IReadOnlyList<GoldMemory> ParseGold(IEnumerable<KustoRow> rows)
        => (rows ?? []).Select(row => new GoldMemory(row.Text("Subject") ?? string.Empty, row.Text("Chunk") ?? string.Empty, row.Strings("TranscriptIds"), row.Time("FirstSaid"), row.Time("LastSaid"))).ToList();

    public static string PageQuery(int skip, int take, string search, string tier = Everyone, string sort = "", string userId = "")
    {
        string filter = search.Trim().Length == 0 ? string.Empty : $"\n| where Chunk contains {KustoText.Quote(search.Trim())}";
        if (tier is Bronze or Silver or Gold)
            filter += $"\n| where Tier == '{tier}'";
        return $"{(tier == Gold ? GoldWithSilver(userId) : Union(userId))}{filter}\n| order by {OrderOf(sort, tier)}LastTurn desc, Tier asc, tostring(SourceTurnIds[0]) asc, Who asc, Kind asc, Chunk asc\n| take {(skip + take + 1).ToString(CultureInfo.InvariantCulture)}\n| serialize Row = row_number()\n| where Row > {skip.ToString(CultureInfo.InvariantCulture)}";
    }

    // Every tier's count, quarantined facts left out, and, as the funnel's first stage, every turn's, counted as TranscriptPageQuery groups a turn, by ExchangeId.
    public static string CountQuery(string userId = "") => string.Join("\n",
        $"let ChunkRows = {Union(userId)};",
        $"union (ChunkRows | where Kind != '{Quarantined}' | summarize Chunks = count() by Tier),",
        $"({EveTables.Transcripts} | where Role != '{TranscriptRoles.Feedback}'{(userId.Length == 0 ? string.Empty : $" and {TranscriptUser.Is(KustoText.Quote(userId))}")} | summarize Chunks = count_distinct(ExchangeId) | extend Tier = '{Transcripts}')");
}
