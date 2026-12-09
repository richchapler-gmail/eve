using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// stage_benchmark's commands and reads: a set's questions in Questions, their sessions in Conversations, made into exchanges in StagedBenchmarkTurns
// by Data Explorer alone, a pass at a time, each question once. eve-documentation/DECISIONS.md#decision-a-benchmark-is-staged-once-and-copied-on-demand
public static class StagedBenchmarkTurns
{
    public const string Schema = "Flavor: string, QuestionId: string, SessionNumber: int, SessionId: string, SessionKey: string, SessionDate: string, " +
                                 "Timestamp: datetime, ExchangeNumber: int, Prompt: string, Response: string, StagedAt: datetime";

    // Ten passes, each a fixed share of the questions by a hash of their ids, so the count of questions ready moves while a set stages.
    public const int Passes = 10;

    // One pass: the pass's questions not already staged, their sessions in order, each user turn and the reply after it one exchange, as
    // LongMemEvalHistory.Exchanges pairs them, a user turn with no reply or a reply with no user turn before it one with the other side empty.
    // The session's date, "2023/05/20 (Sat) 02:21", is the exchange's time. Each projected type is the table's, since an int plus 1 is a long in KQL.
    public static string StageCommand(string flavorId, int pass, DateTimeOffset stagedAt)
    {
        string flavor = KustoText.Quote(flavorId);
        string at = stagedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
        return $".set-or-append async {EveTables.StagedBenchmarkTurns} <|\n" +
               $"{EveTables.Questions}\n" +
               $"| where Flavor == {flavor} and hash(QuestionId, {Passes}) == {pass}\n" +
               $"| join kind=leftanti ({EveTables.StagedBenchmarkTurns} | where Flavor == {flavor} | distinct QuestionId) on QuestionId\n" +
               "| project Flavor, QuestionId, SessionKeys, SessionIds, SessionDates\n" +
               "| mv-expand with_itemindex = Position SessionKey = SessionKeys to typeof(string), SessionId = SessionIds to typeof(string), SessionDate = SessionDates to typeof(string)\n" +
               $"| join kind=inner ({EveTables.Conversations} | project SessionKey, TurnIndex, IsUser = tolower(Role) == 'user', Content) on SessionKey\n" +
               "| order by QuestionId asc, Position asc, TurnIndex asc\n" +
               "| extend SameBefore = prev(QuestionId) == QuestionId and prev(Position) == Position, SameAfter = next(QuestionId) == QuestionId and next(Position) == Position\n" +
               "| extend PromptBefore = iff(SameBefore and prev(IsUser), prev(Content), ''), ReplyAfter = SameAfter and not(next(IsUser))\n" +
               "| where not(IsUser) or not(ReplyAfter)\n" +
               "| extend Prompt = iff(IsUser, Content, PromptBefore), Response = iff(IsUser, '', Content)\n" +
               "| serialize ExchangeNumber = row_number(1, prev(QuestionId) != QuestionId or prev(Position) != Position)\n" +
               "| extend Day = replace_string(extract(@'\\d{4}/\\d{2}/\\d{2}', 0, SessionDate), '/', '-'), Clock = extract(@'\\d{1,2}:\\d{2}', 0, SessionDate)\n" +
               "| extend Timestamp = coalesce(todatetime(strcat(Day, ' ', iff(isempty(Clock), '00:00', Clock))), datetime(1970-01-01))\n" +
               "| project Flavor, QuestionId, SessionNumber = toint(Position + 1), SessionId, SessionKey, SessionDate, Timestamp, ExchangeNumber = toint(ExchangeNumber), " +
               $"Prompt, Response, StagedAt = datetime({at})";
    }

    // The questions ready, counted exactly, since an estimate past a few hundred is off: eve-documentation/DECISIONS.md#platform-dcount-is-an-estimate
    public static string ReadyQuery(string flavorId)
        => $"{EveTables.StagedBenchmarkTurns} | where Flavor == {KustoText.Quote(flavorId)} | summarize Count = count_distinct(QuestionId)";

    public static string ReadyByFlavorQuery
        => $"{EveTables.StagedBenchmarkTurns} | summarize Ready = count_distinct(QuestionId) by Flavor";

    public static string QuestionCountQuery(string flavorId)
        => $"{EveTables.Questions} | where Flavor == {KustoText.Quote(flavorId)} | count";

    // Every set's staged turns but this one's, for Purge on Benchmarks; a trial never runs it, since the staged turns are the master copy.
    public static string RemoveCommand(string flavorId)
        => $".set-or-replace async {EveTables.StagedBenchmarkTurns} <|\n{EveTables.StagedBenchmarkTurns} | where Flavor != {KustoText.Quote(flavorId)}";

    // One question's staged exchanges in the order they were said, all copy_benchmark_questions needs to send them.
    public static string ExchangesQuery(string flavorId, string questionId)
        => $"{EveTables.StagedBenchmarkTurns} | where Flavor == {KustoText.Quote(flavorId)} and QuestionId == {KustoText.Quote(questionId)} " +
           "| summarize arg_max(StagedAt, *) by SessionNumber, ExchangeNumber " +
           "| order by SessionNumber asc, ExchangeNumber asc " +
           "| project SessionNumber, SessionId, SessionKey, SessionDate, Timestamp, ExchangeNumber, Prompt, Response";

    // The rows ExchangesQuery returns as the exchanges LongMemEvalHistory.Exchanges makes from the same sessions, so either way of loading a
    // history writes the same turns.
    public static IReadOnlyList<LongMemEvalExchange> ReadExchanges(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new LongMemEvalExchange(
                (int)(row.Number("SessionNumber") ?? 0),
                row.Text("SessionId") ?? string.Empty,
                row.Text("SessionKey") ?? string.Empty,
                row.Text("SessionDate") ?? string.Empty,
                row.Time("Timestamp") ?? DateTimeOffset.UnixEpoch,
                (int)(row.Number("ExchangeNumber") ?? 0),
                row.Text("Prompt") ?? string.Empty,
                row.Text("Response") ?? string.Empty))
            .ToArray();

    // What a set's card says beside what its source serves.
    public static string ReadyLine(long ready, long total) => $"{ready:N0} of {total:N0} questions ready";
}
