using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// The Bronze lines silver turned down: which they are once a turn's Silver is made, and the one query that says which of them recall and the graph leave out.
// decision-silver-controls-the-quality-of-bronze
public static class TurnedDownLines
{
    // How a row's reason opens, each with a switch of its own; what the prompt gave as its reason follows.
    public const string Dropped = "silver dropped it";
    public const string Refused = "silver refused it to the end";

    // Written when a line once turned down is read again and is not: a line's newest reading is the one that counts.
    public const string Stands = "silver let it stand, read again";

    private const string Ours = $"(Reason startswith_cs '{Dropped}' or Reason startswith_cs '{Refused}' or Reason == '{Stands}')";

    // Every other row of the quarantine: a fact kept out of Silver or a chunk found misread, which have readers of their own.
    public static string NotOurs => $"not{Ours} and {MemoryThumbs.NotOurs}";

    // The rows a prompt of silver's wrote.
    public const string BySilver = Ours;

    // A row for each line named behind a memory a prompt dropped, or that was still refused when the last was done, but none a kept memory stands on; then one for each turned down before and not now.
    public static IReadOnlyList<ChunkRechunking.Quarantined> Of(string userId, SilverMaking.Talk talk, IReadOnlyList<SilverMaking.Draft> kept, IReadOnlyList<SilverMaking.Draft> refused,
        IReadOnlyList<PromptSteps.Step> steps, IReadOnlySet<string> before, DateTime made)
    {
        var standing = kept.SelectMany(draft => talk.Beneath(draft)).Select(line => line.Key).ToHashSet(StringComparer.Ordinal);
        var named = steps.Where(step => step.Outcome == PromptSteps.Dropped).SelectMany(step => step.BronzeKeys.Select(key => (Key: key, Reason: Because(Dropped, step.Why))))
            // One that names no line turns none down, though a kept one that names none stands on all of its turns'.
            .Concat(refused.Where(draft => draft.Chunks.Count > 0).SelectMany(draft => talk.About(draft.Cites).Bronze.Where(line => draft.Chunks.Contains(line.Label, StringComparer.Ordinal))
                .Select(line => (line.Key, Reason: Because(Refused, draft.Refused.LastOrDefault() ?? string.Empty)))))
            .Where(line => !standing.Contains(line.Key)).GroupBy(line => line.Key, StringComparer.Ordinal).ToDictionary(same => same.Key, same => same.First().Reason, StringComparer.Ordinal);
        return talk.Bronze.DistinctBy(line => line.Key).Where(line => named.ContainsKey(line.Key) || before.Contains(line.Key))
            .Select(line => new ChunkRechunking.Quarantined(userId, string.Empty, line.Chunk.Trim(), [line.Key], [line.TranscriptId], named.GetValueOrDefault(line.Key, Stands), made)).ToList();
    }

    private static string Because(string how, string why) => why.Trim().Length == 0 ? how : $"{how}: {why.Trim()}";

    // The lines of these turns an earlier making turned down, by key.
    public static string BeforeQuery(string userId, IReadOnlyList<string> turns)
        => $"{Newest(userId)} | where Reason != '{Stands}' and tostring(split(Key, '|')[0]) in ({string.Join(", ", turns.Distinct(StringComparer.Ordinal).Select(KustoText.Quote))}) | distinct Key";

    // One turn's lines turned down and not let back since, each with its words and why, for the page that draws the turn.
    public static string OfTurnQuery(string userId, string turnId)
        => $"{Newest(userId)} | where Reason != '{Stands}' and Key startswith_cs {KustoText.Quote(turnId + "|")} | project Key, Chunk = ChunkText, Reason | order by Key asc";

    // What the prompt said, without how the row opens, which is for the switches to tell apart.
    public static string Why(string reason) => reason.IndexOf(": ", StringComparison.Ordinal) is var at and >= 0 ? reason[(at + 2)..] : string.Empty;

    // Each line read, by key, and whether its newest reading turned it down.
    public static string ReadingsOf(string userId) => $"{Newest(userId)} | project Rechunked, Key, Down = Reason != '{Stands}'";

    private static string Newest(string userId)
        => $"{EveTables.SilverQuarantine} | where {(userId.Length == 0 ? string.Empty : $"UserId == {KustoText.Quote(userId)} and ")}{Ours}"
            + " | summarize arg_max(Rechunked, Reason) by Key = tostring(BronzeKeys[0]), ChunkText = Chunk";

    // The switches that are on, by id, in one read, since recall plans this again at each of its uses. Neither ever saved is off, as each one's default is.
    private static string SwitchesOn
        => $"{EveTables.Heuristics} | where Id in ({KustoText.Quote(RecallRankSetting.DroppedLeftOut.HeuristicId)}, {KustoText.Quote(RecallRankSetting.RefusedLeftOut.HeuristicId)})"
            + " | summarize arg_max(Timestamp, Threshold, Retired) by Id | where Retired == false and toreal(Threshold) >= 1 | project Id";

    // The lines left out now, by key and words, so a line chunked again is read afresh: those dropped and those refused, each only while its own switch is on, and what the person turned down
    // by hand, whose Silver and Gold have no key. The two are told apart as they are read, so neither's newest word is taken for the other's; one read, since recall plans this again at each of its uses. Everybody's where nobody is named.
    public static string InForce(string userId = "")
        => $"{EveTables.SilverQuarantine} | where {(userId.Length == 0 ? string.Empty : $"UserId == {KustoText.Quote(userId)} and ")}({Ours} or {MemoryThumbs.Ours})"
            + $" | summarize arg_max(Rechunked, Reason) by ByHand = {MemoryThumbs.Ours}, Key = {MemoryThumbs.KeyOf}, ChunkText = Chunk"
            + $" | where Reason startswith_cs '{MemoryThumbs.Down}' or case(Reason startswith_cs '{Dropped}', '{RecallRankSetting.DroppedLeftOut.HeuristicId}', Reason startswith_cs '{Refused}', '{RecallRankSetting.RefusedLeftOut.HeuristicId}', '') in (({SwitchesOn})) | project Key, ChunkText";

    // Leaves out a word of a turn when every line that holds it, on the side that said it, was turned down; one no line holds stays. Needs Theirs, whether the person said it.
    public static string LeaveOutSaid(string column)
        => $"| lookup kind=leftouter ({EveTables.Chunks} | where TranscriptId in (({InForce()} | distinct tostring(split(Key, '|')[0]))) and Author in ('{TranscriptLanes.UserSummaryAuthor}', '{TranscriptLanes.EveSummaryAuthor}') and isnotempty(Chunk)"
            + " | extend Written = ingestion_time() | summarize arg_max(Written, Chunk) by TranscriptId, Author, Position"
            + $" | project TranscriptId, Theirs = Author == '{TranscriptLanes.UserSummaryAuthor}', Key = strcat(TranscriptId, '|', Author, '|', tostring(Position)), ChunkText = trim(@'\\s+', Chunk)"
            + $" | join kind=leftouter ({InForce()} | extend Down = true) on Key, ChunkText"
            + " | summarize DownText = strcat_array(make_list_if(ChunkText, Down == true), ' / '), StandingText = strcat_array(make_list_if(ChunkText, isnull(Down)), ' / ') by TranscriptId, Theirs) on TranscriptId, Theirs"
            + $" | where isempty(DownText) or not(DownText has {column}) or StandingText has {column} | project-away DownText, StandingText";
}
