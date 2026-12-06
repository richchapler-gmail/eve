using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using static eve.Data.KustoText;

namespace eve.Data;

// The text sent to Trials and TrialSteps and the reading of what comes back; both tables are append-only and read latest-row-wins.
// Column order is the table's, because .set-or-append matches positionally.
public static class TrialTable
{
    private const string TrialColumns =
        "TrialId, EvaluationId, EvaluationVersion, Evaluation, StartedAt, StartedBy, Model, MemoryType, Status, EndedAt, Detail, " +
        "ParentTrialId, RunNumber, EveBuild, FunctionBuild, InstructionSha256, LearnHeuristicsVersion, BatteryRunId, RecordedAt";

    private const string TrialProjection =
        "TrialId, EvaluationId, EvaluationVersion, Evaluation = tostring(Evaluation), StartedAt, StartedBy, Model, MemoryType, Status, EndedAt, Detail = tostring(Detail), " +
        "ParentTrialId, RunNumber, EveBuild, FunctionBuild, InstructionSha256, LearnHeuristicsVersion, BatteryRunId, RecordedAt";

    private const string StepProjection =
        "TrialId, StepNumber, Attempt, Kind, Status, StartedAt, EndedAt, ConversationId, SessionId, TurnId, Prompt, PackedPrompt, Response, " +
        "ExpectedAnswer, Model, Tokens = tostring(Tokens), CostUsd, Stages = tostring(Stages), Error, RecordedAt";

    // Every row of one trial, oldest first, so TrialHistory can see when it was queued and last resumed.
    public static string TrialHistoryQuery(string trialId)
        => $"{EveTables.Trials} | where TrialId == {KustoText.Quote(trialId)} | order by RecordedAt asc | project {TrialProjection}";

    // The latest row of each trial of one evaluation, newest trial first, with the run id and run order any of its rows carries,
    // so a later row written by code that did not know them cannot drop the trial out of its run or turn a serial run parallel.
    public static string TrialsForEvaluationQuery(string evaluationId, int take = 50)
        => $"{EveTables.Trials} | where EvaluationId == {KustoText.Quote(evaluationId)} | extend RowRunId = tostring(Detail.runId), RowRunOrder = tostring(Detail.runOrder) | summarize arg_max(RecordedAt, *), StickyRunId = take_anyif(RowRunId, isnotempty(RowRunId)), StickyRunOrder = take_anyif(RowRunOrder, isnotempty(RowRunOrder)), RanFrom = minif(RecordedAt, Status == '{TrialStatuses.Running}') by TrialId | order by StartedAt desc | take {Math.Clamp(take, 1, 500)} | project {TrialProjection}, StickyRunId, StickyRunOrder, RanFrom";

    // Every trial of the last 90 days with its latest status, the run it belongs to and when that run (or the trial, if it has none) was first queued.
    // evaluate-start-trial and evaluate-run-step read it before a queued or resumed trial starts: eve-documentation/DECISIONS.md#decision-trials-play-side-by-side-up-to-a-limit
    public static string QueueQuery()
        => $@"let LatestTrials = {EveTables.Trials}
| where RecordedAt > ago(90d)
| extend RowRunId = tostring(Detail.runId), RowRunOrder = tostring(Detail.runOrder)
| summarize arg_max(RecordedAt, Status, StartedAt, RunNumber, MemoryType), GroupId = take_anyif(RowRunId, isnotempty(RowRunId)), RunOrder = take_anyif(RowRunOrder, isnotempty(RowRunOrder)) by TrialId
| extend QueueKey = iff(isempty(GroupId), TrialId, GroupId);
LatestTrials
| join kind=inner (LatestTrials | summarize QueueStartedAt = min(StartedAt) by QueueKey) on QueueKey
| where Status in ('{TrialStatuses.Queued}', '{TrialStatuses.Resumed}', '{TrialStatuses.Running}')
| project TrialId, Status, StartedAt, GroupId, QueueStartedAt, RunOrder, RunNumber, MemoryType";

    public static IReadOnlyList<TrialQueueEntry> ReadQueue(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new TrialQueueEntry(
            row.Text("TrialId") ?? string.Empty,
            row.Text("Status") ?? string.Empty,
            row.Time("StartedAt") ?? default,
            row.Text("GroupId") ?? string.Empty,
            row.Time("QueueStartedAt") ?? row.Time("StartedAt") ?? default,
            row.Text("RunOrder") ?? string.Empty,
            Math.Max(1, row.Int("RunNumber")),
            row.Text("MemoryType") ?? string.Empty)).ToArray();

    // The latest row of each run that hangs under one first trial.
    public static string RunsQuery(string firstTrialId)
        => $"{EveTables.Trials} | where ParentTrialId == {KustoText.Quote(firstTrialId)} and RunNumber > 1 | summarize arg_max(RecordedAt, *) by TrialId | project {TrialProjection}";

    // Every step row of one trial, oldest first; TrialStepAttempts.Latest picks the row each attempt now stands at.
    public static string StepsQuery(string trialId)
        => $"{EveTables.TrialSteps} | where TrialId == {KustoText.Quote(trialId)} | order by RecordedAt asc | project {StepProjection}";

    // Every step row of the named trials, oldest first, so an evaluation's card reads only its latestTrials' steps.
    // No trial reads no rows, because an empty in() is not valid KQL.
    public static string StepsForTrialsQuery(IEnumerable<string> runIds)
    {
        var ids = (runIds ?? []).Distinct(StringComparer.Ordinal).Select(KustoText.Quote).ToArray();
        return ids.Length == 0
            ? $"{EveTables.TrialSteps} | take 0 | project {StepProjection}"
            : $"{EveTables.TrialSteps} | where TrialId in ({string.Join(", ", ids)}) | order by RecordedAt asc | project {StepProjection}";
    }

    // Whether a turn has reached Transcripts yet, which is what Wait until recorded waits for.
    public static string TurnRecordedQuery(string turnId)
        => $"{EveTables.Transcripts} | where TranscriptId == {KustoText.Quote(turnId)} | summarize Recorded = count()";

    public static bool ReadRecorded(IReadOnlyList<KustoRow> rows)
        => rows.Count > 0 && rows[0].Int("Recorded") > 0;

    // The last turn any test answered since the last purge that finished, which a Purge step waits to see recorded before it empties anything.
    // A turn still on its way through the Event Hub would land after the purge and become the next trial's memory.
    public static string LastTrialTurnSincePurgeQuery()
        => $@"let lastPurge = toscalar({EveTables.TrialSteps} | where Kind == '{EvaluationStepKinds.Spell(EvaluationStepKind.Purge)}' and Status == '{TrialStepStatuses.Succeeded}' | summarize max(EndedAt));
{EveTables.TrialSteps}
| where Kind in ('{EvaluationStepKinds.Spell(EvaluationStepKind.Prompt)}', '{EvaluationStepKinds.Spell(EvaluationStepKind.Question)}') and Status == '{TrialStepStatuses.Succeeded}' and isnotempty(TurnId)
| where isnull(lastPurge) or EndedAt > lastPurge
| top 1 by EndedAt desc
| project TurnId";

    public static string? ReadLastTurnId(IReadOnlyList<KustoRow> rows)
        => rows.Count > 0 && rows[0].Text("TurnId") is { Length: > 0 } turnId ? turnId : null;

    public static string AppendTrialCommand(TrialRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var detail = new JsonObject
        {
            ["modelFamily"] = row.ModelFamily,
            ["judgeModel"] = row.JudgeModel,
            ["timeZone"] = row.TimeZone,
            ["reason"] = row.Reason,
            ["runId"] = row.RunId,
            ["source"] = row.Source
        };
        if (row.RunOrder.Length > 0)
            detail["runOrder"] = row.RunOrder;
        if (row.RunTrials.Count > 0)
            detail["trials"] = new JsonArray(row.RunTrials.Select(word => (JsonNode?)JsonValue.Create(word)).ToArray());

        string values = string.Join(", ",
            KustoText.Quote(row.TrialId),
            KustoText.Quote(row.EvaluationId),
            Int(row.EvaluationVersion),
            KustoText.Quote(row.EvaluationSnapshotJson),
            Time(row.StartedAt),
            KustoText.Quote(row.StartedBy),
            KustoText.Quote(row.Model),
            KustoText.Quote(row.MemoryType),
            KustoText.Quote(row.Status),
            Time(row.EndedAt),
            KustoText.Quote(detail.ToJsonString()),
            KustoText.Quote(row.ParentTrialId),
            Int(row.RunNumber),
            KustoText.Quote(row.EveBuild),
            KustoText.Quote(row.FunctionBuild),
            KustoText.Quote(row.InstructionSha256),
            KustoText.Quote(row.LearnHeuristicsVersion),
            KustoText.Quote(row.BatteryRunId),
            Time(row.RecordedAt));

        return $@".set-or-append {EveTables.Trials} <|
datatable(TrialId: string, EvaluationId: string, EvaluationVersion: int, EvaluationSnapshotJson: string, StartedAt: datetime, StartedBy: string, Model: string, MemoryType: string, Status: string, EndedAt: datetime, DetailJson: string, ParentTrialId: string, RunNumber: int, EveBuild: string, FunctionBuild: string, InstructionSha256: string, LearnHeuristicsVersion: string, BatteryRunId: string, RecordedAt: datetime)
[
    {values}
]
| project TrialId, EvaluationId, EvaluationVersion, Evaluation = parse_json(EvaluationSnapshotJson), StartedAt, StartedBy, Model, MemoryType, Status, EndedAt, Detail = parse_json(DetailJson), ParentTrialId, RunNumber, EveBuild, FunctionBuild, InstructionSha256, LearnHeuristicsVersion, BatteryRunId, RecordedAt";
    }

    public static string AppendStepCommand(TrialStepRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        string values = string.Join(", ",
            KustoText.Quote(row.TrialId),
            Int(row.StepNumber),
            Int(row.Attempt),
            KustoText.Quote(row.Kind),
            KustoText.Quote(row.Status),
            Time(row.StartedAt),
            Time(row.EndedAt),
            KustoText.Quote(row.ConversationId),
            KustoText.Quote(row.SessionId),
            KustoText.Quote(row.TurnId),
            KustoText.Quote(row.Prompt),
            KustoText.Quote(row.PackedPrompt),
            KustoText.Quote(row.Response),
            KustoText.Quote(row.ExpectedAnswer),
            KustoText.Quote(row.Model),
            KustoText.Quote(row.TokensJson),
            Real(row.CostUsd),
            KustoText.Quote(row.StagesJson),
            KustoText.Quote(row.Error),
            Time(row.RecordedAt));

        return $@".set-or-append {EveTables.TrialSteps} <|
datatable(TrialId: string, StepNumber: int, Attempt: int, Kind: string, Status: string, StartedAt: datetime, EndedAt: datetime, ConversationId: string, SessionId: string, TurnId: string, Prompt: string, PackedPrompt: string, Response: string, ExpectedAnswer: string, Model: string, TokensJson: string, CostUsd: real, StagesJson: string, Error: string, RecordedAt: datetime)
[
    {values}
]
| project TrialId, StepNumber, Attempt, Kind, Status, StartedAt, EndedAt, ConversationId, SessionId, TurnId, Prompt, PackedPrompt, Response, ExpectedAnswer, Model, Tokens = parse_json(TokensJson), CostUsd, Stages = parse_json(StagesJson), Error, RecordedAt";
    }

    // What the pipeline appends when its loop stops short of done: the trial's latest row again, failed, unless it had already finished.
    // The trial id and pipeline run id are ADF expressions, and both are generated ids that hold no quote.
    public static string RecordFailedByPipelineCommand(string runIdExpression, string pipelineRunIdExpression)
        => $@".set-or-append {EveTables.Trials} <|
{EveTables.Trials}
| where TrialId == '{runIdExpression}'
| summarize arg_max(RecordedAt, *) by TrialId
| where Status !in ('{TrialStatuses.Succeeded}', '{TrialStatuses.Failed}', '{TrialStatuses.StoppedCap}')
| extend Status = '{TrialStatuses.Failed}', EndedAt = now(), RecordedAt = now()
| extend Detail = bag_pack('modelFamily', tostring(Detail.modelFamily), 'judgeModel', tostring(Detail.judgeModel), 'timeZone', tostring(Detail.timeZone), 'source', tostring(Detail.source), 'reason', strcat('the trial pipeline stopped before evaluate-run-step said done; Data Factory run ', '{pipelineRunIdExpression}', ' says why'))
| project {TrialColumns}";

    public static IReadOnlyList<TrialRow> ReadTrials(IReadOnlyList<KustoRow> rows)
        => rows.Select(row =>
        {
            var detail = ParseObject(row.Text("Detail"));
            return new TrialRow
            {
                TrialId = row.Text("TrialId") ?? string.Empty,
                EvaluationId = row.Text("EvaluationId") ?? string.Empty,
                EvaluationVersion = row.Int("EvaluationVersion"),
                EvaluationSnapshotJson = row.Text("Evaluation") ?? string.Empty,
                StartedAt = row.Time("StartedAt") ?? default,
                StartedBy = row.Text("StartedBy") ?? string.Empty,
                Model = row.Text("Model") ?? string.Empty,
                MemoryType = row.Text("MemoryType") ?? string.Empty,
                Status = row.Text("Status") ?? string.Empty,
                EndedAt = row.Time("EndedAt"),
                ModelFamily = Text(detail, "modelFamily"),
                JudgeModel = Text(detail, "judgeModel"),
                TimeZone = Text(detail, "timeZone"),
                Reason = Text(detail, "reason"),
                RunId = row.Text("StickyRunId") is { Length: > 0 } sticky ? sticky : Text(detail, "runId"),
                Source = Text(detail, "source"),
                RunOrder = row.Text("StickyRunOrder") is { Length: > 0 } stickyOrder ? stickyOrder : Text(detail, "runOrder"),
                RanFrom = row.Time("RanFrom"),
                RunTrials = detail?["trials"] is JsonArray chosen ? chosen.Select(node => node?.GetValue<string>() ?? string.Empty).Where(word => word.Length > 0).ToArray() : [],
                ParentTrialId = row.Text("ParentTrialId") ?? string.Empty,
                RunNumber = Math.Max(1, row.Int("RunNumber")),
                EveBuild = row.Text("EveBuild") ?? string.Empty,
                FunctionBuild = row.Text("FunctionBuild") ?? string.Empty,
                InstructionSha256 = row.Text("InstructionSha256") ?? string.Empty,
                LearnHeuristicsVersion = row.Text("LearnHeuristicsVersion") ?? string.Empty,
                BatteryRunId = row.Text("BatteryRunId") ?? string.Empty,
                RecordedAt = row.Time("RecordedAt") ?? default
            };
        }).ToArray();

    public static IReadOnlyList<TrialStepRow> ReadSteps(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new TrialStepRow
        {
            TrialId = row.Text("TrialId") ?? string.Empty,
            StepNumber = row.Int("StepNumber"),
            Attempt = Math.Max(1, row.Int("Attempt")),
            Kind = row.Text("Kind") ?? string.Empty,
            Status = row.Text("Status") ?? string.Empty,
            StartedAt = row.Time("StartedAt") ?? default,
            EndedAt = row.Time("EndedAt"),
            ConversationId = row.Text("ConversationId") ?? string.Empty,
            SessionId = row.Text("SessionId") ?? string.Empty,
            TurnId = row.Text("TurnId") ?? string.Empty,
            Prompt = row.Text("Prompt") ?? string.Empty,
            PackedPrompt = row.Text("PackedPrompt") ?? string.Empty,
            Response = row.Text("Response") ?? string.Empty,
            ExpectedAnswer = row.Text("ExpectedAnswer") ?? string.Empty,
            Model = row.Text("Model") ?? string.Empty,
            TokensJson = row.Text("Tokens") ?? string.Empty,
            CostUsd = decimal.TryParse(row.Text("CostUsd"), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal cost) ? cost : null,
            StagesJson = row.Text("Stages") ?? string.Empty,
            Error = row.Text("Error") ?? string.Empty,
            RecordedAt = row.Time("RecordedAt") ?? default
        }).ToArray();

    private static JsonObject? ParseObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Text(JsonObject? owner, string name)
        => owner?[name] is JsonValue value && value.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;
}

// Where the trial's functions read and write a trial, as rows; Kusto composes it over TrialTable's text, and a test composes it over lists.
public sealed record TrialStore(
    Func<string, CancellationToken, Task<IReadOnlyList<TrialRow>>> ReadTrialAsync,
    Func<string, CancellationToken, Task<IReadOnlyList<TrialStepRow>>> ReadStepsAsync,
    Func<string, CancellationToken, Task<IReadOnlyList<TrialRow>>> ReadRunsAsync,
    Func<string, CancellationToken, Task<bool>> IsRecordedAsync,
    Func<TrialRow, CancellationToken, Task> AppendTrialAsync,
    Func<TrialStepRow, CancellationToken, Task> AppendStepAsync,
    Func<CancellationToken, Task<IReadOnlyList<TrialQueueEntry>>>? ReadQueueAsync = null,
    Func<CancellationToken, Task<string?>>? ReadLastTrialTurnAsync = null,
    Func<string, string, CancellationToken, Task<BenchmarkQuestion?>>? ReadBenchmarkQuestionAsync = null,
    Func<Judgment, CancellationToken, Task>? AppendJudgmentAsync = null,
    Func<string, CancellationToken, Task<IReadOnlyList<TrialRow>>>? ReadRunTrialsAsync = null,
    Func<RunRow, CancellationToken, Task>? AppendRunAsync = null)
{
    public static TrialStore Kusto(
        Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query,
        Func<string, CancellationToken, Task> command)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(command);

        return new TrialStore(
            async (trialId, token) => TrialTable.ReadTrials(await query(TrialTable.TrialHistoryQuery(trialId), token).ConfigureAwait(false)),
            async (trialId, token) => TrialTable.ReadSteps(await query(TrialTable.StepsQuery(trialId), token).ConfigureAwait(false)),
            async (firstTrialId, token) => TrialTable.ReadTrials(await query(TrialTable.RunsQuery(firstTrialId), token).ConfigureAwait(false)),
            async (turnId, token) => TrialTable.ReadRecorded(await query(TrialTable.TurnRecordedQuery(turnId), token).ConfigureAwait(false)),
            (row, token) => command(TrialTable.AppendTrialCommand(row), token),
            (row, token) => command(TrialTable.AppendStepCommand(row), token),
            async token => TrialTable.ReadQueue(await query(TrialTable.QueueQuery(), token).ConfigureAwait(false)),
            async token => TrialTable.ReadLastTurnId(await query(TrialTable.LastTrialTurnSincePurgeQuery(), token).ConfigureAwait(false)),
            async (flavor, questionId, token) =>
            {
                var question = LongMemEvalPublication.ReadQuestions(await query(LongMemEvalPublication.QuestionsByIdQuery(flavor, [questionId]), token).ConfigureAwait(false))
                    .FirstOrDefault(candidate => candidate.QuestionId == questionId);
                if (question is null)
                    return null;

                IReadOnlyDictionary<string, IReadOnlyList<LongMemEvalTurn>> turns = question.SessionKeys.Count == 0
                    ? new Dictionary<string, IReadOnlyList<LongMemEvalTurn>>(StringComparer.Ordinal)
                    : LongMemEvalPublication.ReadTurns(await query(LongMemEvalPublication.TurnsQuery(question.SessionKeys), token).ConfigureAwait(false));
                return new BenchmarkQuestion(question, turns);
            },
            // Judgments go through the Event Hub, so the caller that holds a sender sets AppendJudgmentAsync.
            null,
            async (runId, token) => TrialTable.ReadTrials(await query(RunsTable.RunTrialsQuery(runId), token).ConfigureAwait(false)),
            (run, token) => command(RunsTable.AppendCommand(run), token));
    }
}

// One benchmark question as a trial plays it: the question with its expected answer and date, and its history's turns by session key.
public sealed record BenchmarkQuestion(LongMemEvalQuestion Question, IReadOnlyDictionary<string, IReadOnlyList<LongMemEvalTurn>> Turns);
