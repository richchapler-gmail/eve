using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// What a person said before there was a Bronze Node prompt, read by it a word and its family at a time, newest first, so each thing's node is seen to get better and what was no thing leaves the graph.
// What is left is told from the rows alone, so the run takes up where it stopped and reads no turn twice. decision-older-turns-get-their-nodes-a-family-at-a-time
public static class NodeBackfill
{
    public const string ToolName = NodeMaking.BackfillFunctionName;
    public const string MostField = "most";

    // Turns a time: a tool's answer has to come before it is given up on, and what is said now is never kept waiting.
    public const int MostTurns = NodeMaking.MostTurns;

    // While this many Silver nodes wait for Gold, no more older turns are read: the clock puts NodeMaking.MostDue in Gold a tick, what was just said among them.
    public const int MostWaiting = 2 * NodeMaking.MostDue;

    // A turn this old is no longer on its way through the live run.
    public static readonly TimeSpan Older = TimeSpan.FromHours(2);

    public sealed record Turn(string TranscriptId, string ConversationId, DateTimeOffset Said, string Prompt, string Pasted, string Response);

    private static string List(IEnumerable<string> values) => string.Join(", ", values.Select(KustoText.Quote).DefaultIfEmpty("''"));

    private static string Read(string userId) => $"{EveTables.BronzeNodes} | where UserId == {KustoText.Quote(userId)} and Author == '{TranscriptLanes.UserAuthor}'";

    private static string Mine(string userId) => $"{EveTables.Transcripts} | where Role == '{TranscriptRoles.Exchange}' and {TranscriptUser.Is(KustoText.Quote(userId))}";

    // A word, its singular or plural, and the words WordNet says come from it or it from: review, reviews, reviewer.
    public static IReadOnlyList<string> Family(string word)
        => WordFamilies.Of(word).Prepend(word).SelectMany(each => PluralForms.SingularsOf(each).Concat(PluralForms.PluralsOf(each)).Prepend(each)).Distinct(StringComparer.Ordinal).ToList();

    // How many of a person's older turns were read in the last day, each long after it was said and so by this run, and how many of their Silver nodes wait for Gold.
    public static string DoneQuery(string userId, DateTimeOffset now)
        => $"let Turns = toscalar({Read(userId)} and Write > {now.AddDays(-1).ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)} and Created < unixtime_milliseconds_todatetime(Write) - 1h | distinct TranscriptId | count);\n"
            + $"let Waiting = toscalar({NodeMaking.WaitingForGoldQuery(userId, now - GoldMaking.MostWaited)} | count);\nprint Turns, Waiting";

    // All a person's older turns, All, and those neither the prompt nor Silver has read, Left. A benchmark's turns are another person's.
    private static string LeftLets(string userId, DateTimeOffset now, IReadOnlyList<string> leftAlone)
        => string.Join("\n",
            $"let Done = union ({Read(userId)} | distinct TranscriptId), ({EveTables.SilverNodes} | where UserId == {KustoText.Quote(userId)} | mv-expand TranscriptId = TranscriptIds to typeof(string) | distinct TranscriptId);",
            $"let All = materialize({Mine(userId)} and Timestamp < {KustoText.Time(now - Older)} and isnotempty(Prompt) | summarize Timestamp = min(Timestamp) by TranscriptId);",
            $"let Left = materialize(All | where TranscriptId !in ({List(leftAlone)}) | join kind=leftanti Done on TranscriptId);") + "\n";

    private static string Words => $"{EveTables.Nodes} | where Author =~ '{TranscriptLanes.UserAuthor}'";

    // The word the clock takes: of those with a turn left, the one said in the most turns, read or not, so a word once begun is finished before the next.
    public static string WordQuery(string userId, DateTimeOffset now, GoldMaking.Failed failed)
        => LeftLets(userId, now, failed.Left) + string.Join("\n",
            $"{Words} and TranscriptId in ((All | project TranscriptId)) | distinct NodeId, TranscriptId",
            $"| join kind=leftanti ({ExcludedWordsTable.StandingFunction}() | project NodeId = Word) on NodeId",
            "| join kind=leftouter (Left | project TranscriptId, IsLeft = true) on TranscriptId",
            "| summarize Turns = count(), Left = countif(IsLeft == true) by NodeId | where Left > 0 | sort by Turns desc, NodeId asc | take 1 | project NodeId");

    // The next turns left that hold one of these words, or any when there are none, newest first, with how many more there are.
    public static string NextQuery(string userId, DateTimeOffset now, IReadOnlyList<string> leftAlone, IReadOnlyList<string> words, int most)
        => LeftLets(userId, now, leftAlone) + string.Join("\n",
            $"let Holding = materialize(Left{(words.Count == 0 ? string.Empty : $" | where TranscriptId in (({Words} and NodeId in ({List(words)}) | distinct TranscriptId))")});",
            $"let Next = Holding | top {most.ToString(CultureInfo.InvariantCulture)} by Timestamp desc;",
            $"{Mine(userId)} and TranscriptId in ((Next | project TranscriptId))",
            "| summarize arg_max(Timestamp, ConversationId, Prompt, Pasted = tostring(Payload.Pasted), Response) by TranscriptId",
            "| extend Held = toscalar(Holding | count), Left = toscalar(Left | count) | order by Timestamp desc");

    // Turns by id, for a batch tried again, whatever has read them.
    public static string NamedQuery(string userId, IReadOnlyList<string> turns)
        => $"{Mine(userId)} and TranscriptId in ({List(turns)}) and isnotempty(Prompt)\n| summarize arg_max(Timestamp, ConversationId, Prompt, Pasted = tostring(Payload.Pasted), Response) by TranscriptId | order by Timestamp desc";

    // Which of these turns the prompt or Silver has read already.
    public static string ReadQuery(string userId, IReadOnlyList<string> turns)
        => $"union ({Read(userId)} and TranscriptId in ({List(turns)}) | distinct TranscriptId), ({EveTables.SilverNodes} | where UserId == {KustoText.Quote(userId)} and array_length(set_intersect(TranscriptIds, dynamic([{List(turns)}]))) > 0"
            + $" | mv-expand TranscriptId = TranscriptIds to typeof(string) | where TranscriptId in ({List(turns)}) | distinct TranscriptId) | distinct TranscriptId";

    public static string ExcludedQuery => $"{ExcludedWordsTable.StandingFunction}() | project Word";

    public static IReadOnlyList<Turn> Turns(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new Turn(row.Text("TranscriptId") ?? string.Empty, row.Text("ConversationId") ?? string.Empty, row.Time("Timestamp") ?? DateTimeOffset.MinValue, row.Text("Prompt") ?? string.Empty, row.Text("Pasted") ?? string.Empty, row.Text("Response") ?? string.Empty))
            .Where(turn => turn.TranscriptId.Length > 0).ToList();
}
