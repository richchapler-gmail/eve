using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using eve.Data;
using eve.Diagnostics;
using ConversationTurn = eve.Providers.ConversationTurn;
using ThreadModes = eve.Providers.ThreadModes;
using TranscribeOutcome = eve.Providers.TranscribeOutcome;

namespace eve.Functions;

// evaluate-run-step: reads one trial's rows, has the piece for the step DecideNextEvaluationStep names do it, writes its rows, and says when to call again.
// The pieces are their own classes and write no trial rows: eve-documentation/DECISIONS.md#decision-run-evaluation-orchestrates-pieces-that-know-no-trial-tables
// One step per call, because an evaluation spans real time and no single HTTP call may: eve-documentation/DECISIONS.md#decision-a-test-run-is-a-data-factory-job-advancing-one-step-at-a-time
public sealed class TrialEntryPoints
{
    // The longest a pipeline's Wait is asked for at once; a longer wait is several slices, each re-checked against the clock.
    public const int MaxWaitSliceMinutes = 60;

    // How long Wait until recorded waits for a turn to reach Transcripts, polled once a minute; the Event Hub batches every ten seconds.
    public const int RecordedWaitMinutes = 10;

    public const int PollMinutes = 1;

    // An evaluation saved when Eve had a phone may still switch to it, so the step is refused in words rather than run.
    public const string TelephoneRefused =
        "Switch channel to telephone is refused: eve has no phone, so only desktop can be switched to. Change the step to desktop or remove it.";

    public static readonly TimeSpan KustoTimeout = TimeSpan.FromSeconds(60);

    private readonly TrialStore _store;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<string> _newId;
    private readonly TrialPieces _pieces;

    // Where a trial's start, end and failures are written as Logs rows; null in tests, which keep their own record.
    public AppLog? Log { get; init; }

    public const int HistoryExchangesPerCall = LoadHistory.ExchangesPerCall;

    public static IReadOnlyList<eve.Purge.PurgeGroup> PurgeStepGroups => PurgeMemory.Groups;

    public TrialEntryPoints(
        TrialStore store,
        Func<TurnArguments, CancellationToken, Task<JsonObject>> runTurn,
        string functionBuild,
        Func<DateTimeOffset>? utcNow = null,
        Func<string>? newId = null,
        Func<string, CancellationToken, Task>? purge = null,
        Func<TurnRecord, CancellationToken, Task<TranscribeOutcome>>? recordTurn = null,
        Func<string, CancellationToken, Task<IReadOnlyList<double>?>>? embed = null,
        Func<JudgeRequest, string, string, CancellationToken, Task<JudgeReply>>? judge = null,
        Func<string, CancellationToken, Task<IReadOnlyList<string>>>? readIds = null,
        Func<string, string, string, CancellationToken, Task<JudgeReply>>? note = null)
        : this(
            store,
            TrialPieces.Local(
                new ReadFingerprint(functionBuild),
                new PurgeMemory(purge, null, readIds),
                new LoadHistory(recordTurn, embed),
                new ReadBenchmarkQuestion(store?.ReadBenchmarkQuestionAsync),
                new CheckRecorded(store?.IsRecordedAsync ?? throw new ArgumentNullException(nameof(store)), store.ReadLastTrialTurnAsync),
                runTurn ?? throw new ArgumentNullException(nameof(runTurn)),
                judge,
                note),
            utcNow ?? (() => DateTimeOffset.UtcNow),
            newId ?? (() => Guid.NewGuid().ToString("N")))
    {
    }

    // The trial's steps over any pieces and clock, so a test decides with its own clock and ids exactly as the function app does.
    public TrialEntryPoints(TrialStore store, TrialPieces pieces, Func<DateTimeOffset> utcNow, Func<string> newId)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _pieces = pieces ?? throw new ArgumentNullException(nameof(pieces));
        _utcNow = utcNow ?? throw new ArgumentNullException(nameof(utcNow));
        _newId = newId ?? throw new ArgumentNullException(nameof(newId));
    }

    // Trials, TrialSteps and the reads the pieces need, in Data Explorer, a throttled write sent again; Judgments through the Event Hub, sent once,
    // since nothing in a trial reads them back.
    public static TrialStore KustoStore(NonRetryingKustoClient kusto, Func<IReadOnlyList<byte[]>, CancellationToken, Task> sendRecords)
    {
        ArgumentNullException.ThrowIfNull(kusto);
        ArgumentNullException.ThrowIfNull(sendRecords);
        return TrialStore.Kusto(
            async (csl, token) =>
            {
                var reply = await kusto.QueryV2Async(csl, KustoTimeout, token).ConfigureAwait(false);
                if (!reply.IsSuccess)
                    throw new InvalidOperationException($"Azure Data Explorer answered {reply.Status}: {JsonKinds.Truncate(reply.Text, 400)}");
                return KustoTable.Read(reply.Text);
            },
            async (csl, token) =>
            {
                var reply = await KustoThrottle.SendAsync(attempt => kusto.CommandAsync(csl, KustoTimeout, attempt), token).ConfigureAwait(false);
                if (!reply.IsSuccess)
                    throw new InvalidOperationException($"Azure Data Explorer refused the write ({reply.Status}): {JsonKinds.Truncate(reply.Text, 400)}");
            }) with
        {
            AppendJudgmentAsync = (judgment, token) => sendRecords([SendEvent.Encode(ResponseJudge.BuildRecord(judgment), SendEvent.JudgmentKind)], token),
        };
    }

    // Every piece in this process, as evaluate-run-step calls them.
    public static TrialPieces LocalPieces(NonRetryingKustoClient kusto, TrialStore store, TurnEntryPoints turns, TranscribeEntryPoints transcribe, JudgeResponse judge, string functionBuild)
    {
        ArgumentNullException.ThrowIfNull(kusto);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(turns);
        ArgumentNullException.ThrowIfNull(transcribe);
        ArgumentNullException.ThrowIfNull(judge);
        // One way to run a command and one to read ids, shared by the purge and the kept history's copy.
        async Task Command(string command, CancellationToken token)
        {
            var reply = await KustoThrottle.SendAsync(attempt => kusto.CommandAsync(command, KustoTimeout, attempt), token).ConfigureAwait(false);
            if (!reply.IsSuccess)
                throw new InvalidOperationException($"Azure Data Explorer refused it ({reply.Status}): {JsonKinds.Truncate(reply.Text, 400)}");
        }
        async Task<IReadOnlyList<string>> ReadIds(string query, CancellationToken token)
        {
            var reply = await KustoThrottle.SendAsync(attempt => kusto.QueryV1Async(query, KustoTimeout, attempt), token).ConfigureAwait(false);
            if (!reply.IsSuccess)
                throw new InvalidOperationException($"Azure Data Explorer refused the query ({reply.Status}): {JsonKinds.Truncate(reply.Text, 400)}");
            return KustoTable.Read(reply.Text).Select(row => row.Text("Id") ?? string.Empty).Where(id => id.Length > 0).ToArray();
        }
        async Task<IReadOnlyList<KustoRow>> ReadRows(string query, CancellationToken token)
        {
            var reply = await KustoThrottle.SendAsync(attempt => kusto.QueryV1Async(query, KustoTimeout, attempt), token).ConfigureAwait(false);
            if (!reply.IsSuccess)
                throw new InvalidOperationException($"Azure Data Explorer refused the query ({reply.Status}): {JsonKinds.Truncate(reply.Text, 400)}");
            return KustoTable.Read(reply.Text);
        }
        // A history turn is sent as every channel's is, and embed_turn embeds it off the hub; CheckRecorded waits for it to land.
        async Task<TranscribeOutcome> SendHistoryTurn(TurnRecord record, CancellationToken token)
        {
            var body = new JsonObject { ["turn"] = record.ToJson() };
            var sent = await transcribe.SendTurnAsync(body, null, null, embedEntities: false, token).ConfigureAwait(false);
            return sent["ok"]?.GetValue<bool>() == true
                ? TranscribeOutcome.Sent(record.TurnId, record.Prompt.Length, record.Response.Length, sent["bytes"]?.GetValue<int>() ?? 0)
                : TranscribeOutcome.Failed(sent["failure"]?["message"]?.GetValue<string>() ?? "send_event refused it");
        }
        return TrialPieces.Local(
            new ReadFingerprint(functionBuild),
            new PurgeMemory(Command, null, ReadIds),
            new LoadHistory(turns.RecordAsync, async (text, token) => (await transcribe.Embed([text], token).ConfigureAwait(false))[0].Vector, ReadIds, Command),
            new ReadBenchmarkQuestion(store.ReadBenchmarkQuestionAsync),
            new CheckRecorded(store.IsRecordedAsync, store.ReadLastTrialTurnAsync),
            turns.RunTurnAsync,
            judge.JudgeAsync,
            judge.NoteAsync,
            new CopyBenchmarkQuestions(ReadRows, ReadIds, SendHistoryTurn,
                (userId, token) => transcribe.EntityVectors.RunAsync(null, userId, TimeSpan.Zero, token)));
    }

    // The deployed source's hash and each function's own fingerprint, so a trial names the code it ran on even between deploys.
    public static string FunctionBuild(FunctionSettings settings)
        => string.Join(" ", new[]
        {
            string.IsNullOrWhiteSpace(settings?.CallHandlerSource) ? "source unrecorded" : $"source {settings!.CallHandlerSource!.Trim()}",
            $"process {Short(GenerateModelCall.InstructionSha256)}",
            $"enrich {Short(EnrichPrompt.FingerprintSha256)}",
            $"transcribe {Short(TranscribeTurn.RecordShapeSha256)}"
        });

    private static string TrialIdOf(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        string trialId = JsonKinds.StringOrNull(body[TrialPipelineParameters.TrialId])?.Trim() ?? string.Empty;
        if (trialId.Length == 0)
            throw new ArgumentException($"A trial call needs {TrialPipelineParameters.TrialId}.");
        return trialId;
    }

    // The part of a call both functions make first: an answer that stops here, or the trial ready to play with what was read.
    private async Task<TrialStart> StartAsync(string trialId, CancellationToken cancellationToken)
    {
        var history = TrialHistory.Of(await _store.ReadTrialAsync(trialId, cancellationToken));
        if (history is null)
            return TrialStart.Stopped(Done(trialId, TrialStatuses.Failed, $"no Trials row names trial {trialId}, so there is nothing to advance"));

        var trial = history.Latest;
        if (TrialStatuses.IsFinished(trial.Status))
            return TrialStart.Stopped(Done(trialId, trial.Status, trial.Reason));

        var now = _utcNow();

        if (trial.TryReadEvaluation() is not { } evaluation)
        {
            await AppendTrialAsync(TrialRequests.WithStatus(trial, TrialStatuses.Failed, "the trial's evaluation snapshot could not be read", now, ended: true), cancellationToken);
            return TrialStart.Stopped(Done(trialId, TrialStatuses.Failed, "the trial's evaluation snapshot could not be read"));
        }

        // A queued or resumed trial starts only when the queue has room, up to TrialQueue.MostAtOnce side by side, earliest run first.
        // The queue is read here, in Azure, because two presses of Run start two pipelines that only meet in Trials.
        if (trial.Status is TrialStatuses.Queued or TrialStatuses.Resumed && _store.ReadQueueAsync is { } readQueue)
        {
            string? blocker = TrialQueue.Blocker(await readQueue(cancellationToken), trialId);
            if (blocker is not null)
            {
                string waiting = $"waiting for {blocker} to finish";

                // Written once per blocker, so Trials can say what it waits for without a row every minute.
                if (trial.Reason != waiting)
                    await AppendTrialAsync(TrialRequests.WithStatus(trial, trial.Status, waiting, now, ended: false), cancellationToken);

                return TrialStart.Stopped(new JsonObject
                {
                    ["ready"] = false,
                    ["done"] = false,
                    [TrialPipelineParameters.TrialId] = trialId,
                    ["waitMinutes"] = PollMinutes,
                    ["status"] = trial.Status,
                    ["detail"] = waiting
                });
            }
        }

        // The first call after a queue or a resume records which Eve this pass runs against.
        if (trial.Status is TrialStatuses.Queued or TrialStatuses.Resumed)
        {
            string started = trial.Reason.StartsWith("waiting for ", StringComparison.Ordinal) ? "started after waiting its turn" : trial.Reason;
            var fingerprint = await _pieces.ReadFingerprint(cancellationToken);
            trial = TrialRequests.WithStatus(trial, TrialStatuses.Running, started, now, ended: false) with
            {
                FunctionBuild = fingerprint.FunctionBuild,
                InstructionSha256 = fingerprint.InstructionSha256
            };
            await AppendTrialAsync(trial, cancellationToken);
        }

        return new TrialStart(null, trial, history, evaluation, now);
    }

    // evaluate-start-trial: reads the trial and its evaluation, waits its turn in the queue and stamps the build; answers ready, or done, or the minutes to wait.
    // The pipeline calls it until ready before its advance loop: eve-documentation/DECISIONS.md#decision-a-test-run-is-a-data-factory-job-advancing-one-step-at-a-time
    public async Task<JsonObject> StartTrialAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var started = await StartAsync(TrialIdOf(body), cancellationToken);
        return started.Answer ?? new JsonObject
        {
            ["ready"] = true,
            ["done"] = false,
            [TrialPipelineParameters.TrialId] = started.Trial!.TrialId,
            ["waitMinutes"] = 0,
            ["status"] = started.Trial.Status,
            ["detail"] = started.Trial.Reason
        };
    }

    public async Task<JsonObject> RunStepAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string trialId = TrialIdOf(body);
        var started = await StartAsync(trialId, cancellationToken);
        if (started.Answer is not null)
            return started.Answer;
        var (trial, history, evaluation, now) = (started.Trial!, started.History!, started.Evaluation!, started.Now);

        var rows = await _store.ReadStepsAsync(trialId, cancellationToken);
        var next = DecideNextEvaluationStep.From(evaluation, rows, history.StartedAt, history.ResumedAt, now);

        if (next.Action == TrialAction.Finish)
            return await FinishAsync(trial, next, now, cancellationToken);

        var context = TrialContext.From(rows);
        var (waitMinutes, row) = await PerformAsync(trial, evaluation, rows, next, context, now, cancellationToken);

        return new JsonObject
        {
            ["done"] = false,
            [TrialPipelineParameters.TrialId] = trialId,
            ["waitMinutes"] = waitMinutes,
            ["status"] = TrialStatuses.Running,
            ["stepNumber"] = next.StepNumber,
            ["attempt"] = next.Attempt,
            ["kind"] = row.Kind,
            ["stepStatus"] = row.Status,
            ["detail"] = row.Error
        };
    }

    // A finished trial hands on nothing, because Play queued every trial of the run and its repeats together; the queue plays them side by side.
    // A cap stops the whole run, because the cap is a spending limit: the run's trials still waiting are stopped with it, and those already playing finish.
    private async Task<JsonObject> FinishAsync(TrialRow trial, NextEvaluationStep next, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var finished = TrialRequests.WithStatus(trial, next.Status, next.Reason, now, ended: true);
        await AppendTrialAsync(finished, cancellationToken);

        if (finished.Status == TrialStatuses.StoppedCap && finished.RunId.Length > 0 && _store.ReadQueueAsync is { } readQueue)
        {
            var waiting = (await readQueue(cancellationToken))
                .Where(entry => entry.GroupId == finished.RunId && entry.TrialId != finished.TrialId && entry.Status is TrialStatuses.Queued or TrialStatuses.Resumed);
            foreach (var entry in waiting)
            {
                if (TrialHistory.Of(await _store.ReadTrialAsync(entry.TrialId, cancellationToken)) is { } sibling && !TrialStatuses.IsFinished(sibling.Latest.Status))
                    await AppendTrialAsync(TrialRequests.WithStatus(sibling.Latest, TrialStatuses.StoppedCap, $"trial {finished.TrialId} of run {finished.RunId} hit its cap, so this trial did not start", now, ended: true), cancellationToken);
            }
        }

        await FinishRunIfLastAsync(finished, now, cancellationToken);
        return Done(trial.TrialId, finished.Status, finished.Reason);
    }

    // The run's last trial to finish writes the run's finished row, with the note on why its passes differ when it has more than one.
    // The trial is already finished, so a run row that cannot be written leaves the run read from its trials, as runs before the table are.
    // eve-documentation/DECISIONS.md#decision-a-run-is-a-row-of-its-own-beside-its-evaluation
    private async Task FinishRunIfLastAsync(TrialRow finished, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (finished.RunId.Length == 0 || _store.ReadRunTrialsAsync is not { } readRun || _store.AppendRunAsync is not { } appendRun)
            return;

        try
        {
            var trials = (await readRun(finished.RunId, cancellationToken).ConfigureAwait(false))
                .Where(row => row.TrialId != finished.TrialId)
                .Append(finished)
                .ToArray();
            if (!RunsTable.AllFinished(trials))
                return;

            string note = string.Empty;
            decimal? noteCost = null;
            if (RunNote.Wanted(trials) && _pieces.WriteRunNote is { } writeNote)
            {
                var steps = new List<TrialStepRow>();
                foreach (var row in trials)
                    steps.AddRange(await _store.ReadStepsAsync(row.TrialId, cancellationToken).ConfigureAwait(false));
                var run = RunTable.Group(trials, now).First();
                var reply = await writeNote(new RunNoteRequest(RunNote.BuildPrompt(RunTable.Questions(run, steps), trials), finished.JudgeModel, finished.RunId), cancellationToken).ConfigureAwait(false);
                note = reply.Ok ? reply.Text.Trim() : "No note: " + reply.Error;
                noteCost = reply.CostUsd;
            }

            await appendRun(RunsTable.Finished(trials, note, noteCost, now), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task<(int WaitMinutes, TrialStepRow Row)> PerformAsync(
        TrialRow trial, Evaluation evaluation, IReadOnlyList<TrialStepRow> rows, NextEvaluationStep next, TrialContext context, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var step = next.Step!;
        var started = new TrialStepRow
        {
            TrialId = trial.TrialId,
            StepNumber = next.StepNumber,
            Attempt = next.Attempt,
            Kind = EvaluationStepKinds.Spell(step.Kind),
            StartedAt = next.InProgress?.StartedAt ?? now,
            ConversationId = context.ConversationId ?? string.Empty,
            SessionId = context.SessionId ?? string.Empty,
            RecordedAt = now
        };

        switch (step.Kind)
        {
            case EvaluationStepKind.Question when step.QuestionId is { Length: > 0 }:
                return (0, await BenchmarkQuestionAsync(trial, evaluation, step, started, now, cancellationToken));

            case EvaluationStepKind.Prompt:
            case EvaluationStepKind.Question:
                return (0, await TurnAsync(trial, evaluation, rows, step, started, cancellationToken));

            case EvaluationStepKind.LoadHistory:
                return (0, await LoadHistoryAsync(trial, evaluation, step, next, started, now, cancellationToken));

            case EvaluationStepKind.Judge:
                return (0, await JudgeAsync(trial, evaluation, rows, step, started, now, cancellationToken));

            case EvaluationStepKind.NewConversation:
            {
                var row = started with
                {
                    Status = TrialStepStatuses.Succeeded,
                    EndedAt = now,
                    ConversationId = _newId(),
                    SessionId = context.SessionId ?? _newId(),
                    StagesJson = new JsonObject { ["minted"] = "conversation" }.ToJsonString()
                };
                await AppendStepAsync(row, cancellationToken);
                return (0, row);
            }

            case EvaluationStepKind.NewSession:
            {
                // A new session starts a new conversation as well, as a fresh window on the desktop does.
                var row = started with
                {
                    Status = TrialStepStatuses.Succeeded,
                    EndedAt = now,
                    ConversationId = _newId(),
                    SessionId = _newId(),
                    StagesJson = new JsonObject { ["minted"] = "session and conversation" }.ToJsonString()
                };
                await AppendStepAsync(row, cancellationToken);
                return (0, row);
            }

            case EvaluationStepKind.Wait:
                return await WaitAsync(step, next, started, now, cancellationToken);

            // Ephemeral recalls nothing, so it has no recorded turn to wait for; a Purge ahead of the next trial waits on its own.
            case EvaluationStepKind.WaitUntilRecorded when TurnMemoryTypes.Normalize(trial.MemoryType) == TurnMemoryTypes.None:
            {
                var row = started with
                {
                    Status = TrialStepStatuses.Succeeded,
                    EndedAt = now,
                    StagesJson = new JsonObject { ["note"] = "Ephemeral reads no memory, so there was nothing to wait for" }.ToJsonString()
                };
                await AppendStepAsync(row, cancellationToken);
                return (0, row);
            }

            case EvaluationStepKind.WaitUntilRecorded:
                return await WaitUntilRecordedAsync(next, started, context, now, cancellationToken);

            case EvaluationStepKind.SwitchChannel:
            {
                bool desktop = step.Channel == EvaluationChannel.Desktop;
                var row = started with
                {
                    Status = desktop ? TrialStepStatuses.Succeeded : TrialStepStatuses.Failed,
                    EndedAt = now,
                    Error = desktop ? string.Empty : TelephoneRefused,
                    StagesJson = new JsonObject
                    {
                        ["channel"] = step.Channel is { } channel ? EvaluationWords.Channel(channel) : null,
                        ["turnsRunOn"] = CostChannels.Automated
                    }.ToJsonString()
                };
                await AppendStepAsync(row, cancellationToken);
                return (0, row);
            }

            case EvaluationStepKind.Purge:
                return await PurgeAsync(next, started, now, cancellationToken);

            default:
            {
                var row = started with { Status = TrialStepStatuses.Failed, EndedAt = now, Error = $"step kind {step.Kind} is not one a trial can play" };
                await AppendStepAsync(row, cancellationToken);
                return (0, row);
            }
        }
    }

    // purge_memory runs the desktop Purge's Memory commands, so a trial in Azure needs nothing from the desktop; each command is in the row whole.
    // It first waits, through check_recorded, for the last turn any trial answered to reach Transcripts, so nothing lands after it and leaks into the next trial.
    private async Task<(int, TrialStepRow)> PurgeAsync(NextEvaluationStep next, TrialStepRow started, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var inProgress = next.InProgress;
        string? turnId = inProgress is not null
            ? ReadText(inProgress.StagesJson, "waitingFor")
            : await _pieces.ReadLastTrialTurn(cancellationToken);
        bool? recorded = null;

        if (turnId is not null)
        {
            var deadline = ReadTime(inProgress?.StagesJson, "deadline") ?? now.AddMinutes(RecordedWaitMinutes);
            recorded = await _pieces.CheckRecorded(turnId, cancellationToken);
            if (recorded == false && now < deadline)
            {
                if (inProgress is not null)
                    return (PollMinutes, inProgress);

                var waiting = started with
                {
                    Status = TrialStepStatuses.Started,
                    StagesJson = new JsonObject { ["waitingFor"] = turnId, ["deadline"] = Iso(deadline) }.ToJsonString()
                };
                await AppendStepAsync(waiting, cancellationToken);
                return (PollMinutes, waiting);
            }
        }

        var purged = await _pieces.PurgeMemory(started.TrialId, cancellationToken);
        var failures = purged.Failures;
        var sent = new JsonArray(purged.Sent.Select(item => (JsonNode?)new JsonObject { ["description"] = item.Description, ["command"] = item.Command }).ToArray());

        // Refused only because NodeFirstAndLastSeen has not caught up with the last turns: wait a poll and purge again, to the same bound as the wait for a turn.
        var retryDeadline = ReadTime(inProgress?.StagesJson, "deadline") ?? now.AddMinutes(RecordedWaitMinutes);
        if (purged.WaitingOnTheView && now < retryDeadline)
        {
            var waitingOnTheView = (inProgress ?? started) with
            {
                Status = TrialStepStatuses.Started,
                RecordedAt = now,
                StagesJson = new JsonObject
                {
                    ["waitingFor"] = turnId,
                    ["deadline"] = Iso(retryDeadline),
                    ["waitingOnTheView"] = string.Join("; ", failures)
                }.ToJsonString()
            };
            await AppendStepAsync(waitingOnTheView, cancellationToken);
            return (PollMinutes, waitingOnTheView);
        }

        var row = (inProgress ?? started) with
        {
            Status = failures.Count == 0 ? TrialStepStatuses.Succeeded : TrialStepStatuses.Failed,
            EndedAt = _utcNow(),
            Error = string.Join("; ", failures),
            RecordedAt = now,
            StagesJson = new JsonObject
            {
                ["waitedFor"] = turnId,
                ["turnRecorded"] = recorded,
                ["purged"] = new JsonArray(PurgeStepGroups.Select(group => (JsonNode?)JsonValue.Create(group.Label)).ToArray()),
                ["commands"] = sent,
                ["failures"] = new JsonArray(failures.Select(failure => (JsonNode?)JsonValue.Create(failure)).ToArray())
            }.ToJsonString()
        };
        await AppendStepAsync(row, cancellationToken);
        return (0, row);
    }

    // A prompt or a question is one run_turn on channel automated, said by the automated persona; a question's expected answer is copied and never compared.
    private async Task<TrialStepRow> TurnAsync(
        TrialRow trial, Evaluation evaluation, IReadOnlyList<TrialStepRow> rows, EvaluationStep step, TrialStepRow started, CancellationToken cancellationToken)
    {
        using var source = AppLog.From(trial.Source);
        var turn = started with
        {
            Status = TrialStepStatuses.Started,
            ConversationId = started.ConversationId.Length > 0 ? started.ConversationId : _newId(),
            SessionId = started.SessionId.Length > 0 ? started.SessionId : _newId(),
            TurnId = _newId(),
            Prompt = step.Text ?? string.Empty,
            ExpectedAnswer = step.Kind == EvaluationStepKind.Question ? step.ExpectedAnswer ?? string.Empty : string.Empty,
            Model = trial.Model
        };
        await AppendStepAsync(turn, cancellationToken);

        var arguments = new TurnArguments(
            turn.Prompt,
            CostChannels.Automated,
            turn.ConversationId,
            turn.SessionId,
            turn.TurnId,
            trial.Model,
            TurnMemoryTypes.Normalize(trial.MemoryType),
            trial.TimeZone,
            AutomatedPersona.UserIdFor(trial.TrialId),
            AutomatedPersona.UserDisplayName,
            new TrialOrigin(trial.TrialId, trial.EvaluationId, trial.EvaluationVersion, turn.StepNumber, turn.Attempt, turn.SessionId))
        {
            Source = trial.Source,
            Recall = evaluation.Recall,
            PreviousTurnId = PreviousTurnId(rows, turn.ConversationId),
            ThreadMode = ThreadModes.IsThreaded(evaluation.Thread) ? ThreadModes.Threaded : ThreadModes.Unthreaded,
            Thread = ThreadModes.IsThreaded(evaluation.Thread) ? EarlierTurns(rows, turn.ConversationId) : Array.Empty<ConversationTurn>()
        };

        JsonObject? result = null;
        string error = string.Empty;
        try
        {
            result = await _pieces.RunTurn(arguments, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            error = "run_turn failed: " + ExceptionText.Of(exception);
        }

        var ended = _utcNow();
        var finished = TurnRow(turn, step, result, error, ended);
        await AppendStepAsync(finished, cancellationToken);
        return finished;
    }

    // A benchmark question's history written into Transcripts as the question's own user, at the benchmark's dates, with no model call.
    // Ephemeral reads no memory, so it loads nothing; its Threaded trial carries the history in the thread instead.
    private async Task<TrialStepRow> LoadHistoryAsync(
        TrialRow trial, Evaluation evaluation, EvaluationStep step, NextEvaluationStep next, TrialStepRow started, DateTimeOffset now, CancellationToken cancellationToken)
    {
        string questionId = step.QuestionId ?? string.Empty;

        if (!LoadHistory.Loads(trial.MemoryType))
        {
            var skipped = started with
            {
                Status = TrialStepStatuses.Succeeded,
                EndedAt = now,
                StagesJson = new JsonObject
                {
                    ["questionId"] = questionId,
                    ["note"] = "Ephemeral reads no memory, so the history was not loaded; a Threaded trial sends it as the thread"
                }.ToJsonString()
            };
            await AppendStepAsync(skipped, cancellationToken);
            return skipped;
        }

        var inProgress = next.InProgress;
        var row = inProgress ?? started;
        int alreadyLoaded = ReadInt(inProgress?.StagesJson, "loaded") ?? 0;
        HistoryLoaded loadedSoFar;
        // The staged copy when the host has one, so the history comes from StagedBenchmarkTurns through send_event; load_history otherwise.
        if (_pieces.CopyBenchmarkQuestions is { } copy && evaluation.Benchmark is { } benchmark)
        {
            loadedSoFar = await copy(new CopyQuestionsRequest(trial, benchmark.Flavor, questionId, row.StepNumber, row.Attempt, alreadyLoaded), cancellationToken);
        }
        else
        {
            var asked = await _pieces.ReadBenchmarkQuestion(new BenchmarkQuestionRequest(evaluation.Benchmark, questionId), cancellationToken);
            if (asked.Question is not { } read)
                return await FailAsync(started, now, asked.Failure, cancellationToken);
            loadedSoFar = await _pieces.LoadHistory(new LoadHistoryRequest(trial, read, row.StepNumber, row.Attempt,
                alreadyLoaded, ReadText(inProgress?.StagesJson, "lastTurnId") ?? string.Empty), cancellationToken);
        }

        if (loadedSoFar.Failure.Length > 0)
            return await FailAsync(row, _utcNow(), loadedSoFar.Failure, cancellationToken);

        // The wait is timed from the first call that found every exchange sent, so a load that never lands fails rather than waiting forever.
        DateTimeOffset? waitingSince = null;
        if (loadedSoFar.Waiting)
        {
            waitingSince = DateTimeOffset.TryParse(ReadText(inProgress?.StagesJson, "waitingSince"), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var since) ? since : _utcNow();
            if (LoadHistory.WaitFailure(waitingSince.Value, _utcNow(), loadedSoFar.Missing, loadedSoFar.Total) is { } waited)
                return await FailAsync(row, _utcNow(), waited, cancellationToken);
        }

        int loaded = loadedSoFar.Loaded;
        string lastTurnId = loadedSoFar.LastTurnId;
        string userId = loadedSoFar.UserId;
        bool finished = loadedSoFar.Finished;
        var stages = new JsonObject
        {
            ["questionId"] = questionId,
            ["userId"] = userId,
            ["sessions"] = loadedSoFar.Sessions,
            ["loaded"] = loaded,
            ["total"] = loadedSoFar.Total,
            ["lastTurnId"] = lastTurnId
        };
        if (waitingSince is { } waitStart)
        {
            stages["waitingSince"] = waitStart.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            stages["missing"] = loadedSoFar.Missing;
        }

        var written = row with
        {
            Status = finished ? TrialStepStatuses.Succeeded : TrialStepStatuses.Started,
            EndedAt = finished ? _utcNow() : null,
            TurnId = finished ? lastTurnId : string.Empty,
            RecordedAt = _utcNow(),
            StagesJson = stages.ToJsonString()
        };
        await AppendStepAsync(written, cancellationToken);
        return written;
    }

    // A benchmark question asked as its own user, as of its question date, in UTC so recalled dates read as the benchmark wrote them.
    // A Threaded trial sends the whole history as one thread, each session opened with its date: the studies' full-history baseline.
    private async Task<TrialStepRow> BenchmarkQuestionAsync(
        TrialRow trial, Evaluation evaluation, EvaluationStep step, TrialStepRow started, DateTimeOffset now, CancellationToken cancellationToken)
    {
        string questionId = step.QuestionId ?? string.Empty;
        var asked = await _pieces.ReadBenchmarkQuestion(new BenchmarkQuestionRequest(evaluation.Benchmark, questionId), cancellationToken);
        if (asked.Question is not { } read)
            return await FailAsync(started, now, asked.Failure, cancellationToken);

        var question = read.Question;
        var asOf = LongMemEvalHistory.ParseDate(question.QuestionDate);
        if (asOf is null)
            return await FailAsync(started, now, $"question {questionId}'s date \"{question.QuestionDate}\" is not in LongMemEval's own format, so it cannot be asked as of it", cancellationToken);

        bool threaded = ThreadModes.IsThreaded(evaluation.Thread);
        using var source = AppLog.From(trial.Source);
        var turn = started with
        {
            Status = TrialStepStatuses.Started,
            ConversationId = LongMemEvalHistory.StableId(trial.TrialId, questionId, "question conversation"),
            SessionId = LongMemEvalHistory.StableId(trial.TrialId, questionId, "question session"),
            TurnId = _newId(),
            Prompt = question.Question,
            ExpectedAnswer = question.Answer,
            Model = trial.Model
        };
        await AppendStepAsync(turn, cancellationToken);

        var arguments = new TurnArguments(
            turn.Prompt,
            CostChannels.Automated,
            turn.ConversationId,
            turn.SessionId,
            turn.TurnId,
            trial.Model,
            TurnMemoryTypes.Normalize(trial.MemoryType),
            LongMemEvalHistory.TimeZone,
            LongMemEvalHistory.UserIdFor(trial.TrialId, questionId),
            AutomatedPersona.UserDisplayName,
            new TrialOrigin(trial.TrialId, trial.EvaluationId, trial.EvaluationVersion, turn.StepNumber, turn.Attempt, turn.SessionId))
        {
            Source = trial.Source,
            Recall = evaluation.Recall,
            Speakers = eve.Data.SpeakerNames.Of(questionId),
            ThreadMode = threaded ? ThreadModes.Threaded : ThreadModes.Unthreaded,
            Thread = threaded ? HistoryThread(LongMemEvalHistory.Exchanges(question, read.Turns)) : Array.Empty<ConversationTurn>(),
            AsOf = asOf
        };

        JsonObject? result = null;
        string error = string.Empty;
        try
        {
            result = await _pieces.RunTurn(arguments, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            error = "run_turn failed: " + ExceptionText.Of(exception);
        }

        var finished = TurnRow(turn, step, result, error, _utcNow());
        var stages = JsonNode.Parse(finished.StagesJson) as JsonObject ?? new JsonObject();
        stages["benchmark"] = new JsonObject
        {
            ["name"] = evaluation.Benchmark?.Name,
            ["flavor"] = evaluation.Benchmark?.Flavor,
            ["questionId"] = questionId,
            ["questionType"] = question.QuestionType,
            ["isAbstention"] = question.IsAbstention,
            ["questionDate"] = question.QuestionDate,
            ["threadTurns"] = arguments.Thread.Count
        };
        finished = finished with { StagesJson = stages.ToJsonString() };
        await AppendStepAsync(finished, cancellationToken);
        return finished;
    }

    // The history as one thread: every exchange in order, each session's first prompt opened with the session's date.
    public static IReadOnlyList<ConversationTurn> HistoryThread(IReadOnlyList<LongMemEvalExchange> exchanges)
        => (exchanges ?? [])
            .Select(exchange => new ConversationTurn(
                exchange.ExchangeNumber == 1 ? LongMemEvalHistory.SessionDateLine(exchange.SessionDate) + "\n\n" + exchange.Prompt : exchange.Prompt,
                exchange.Response))
            .ToArray();

    // Grades the question step before it, blind to the trial; a judgment that cannot be made is recorded and skipped, so a run is never lost to its grader.
    // The judge's cost is kept in Stages and Judgments, never in CostUsd, so it is read apart from the answers' and no cost cap counts it.
    private async Task<TrialStepRow> JudgeAsync(TrialRow trial, Evaluation evaluation, IReadOnlyList<TrialStepRow> rows, EvaluationStep step, TrialStepRow started, DateTimeOffset now, CancellationToken cancellationToken)
    {
        string questionId = step.QuestionId ?? string.Empty;
        var asked = TrialStepAttempts.Latest(rows)
            .LastOrDefault(row => row.StepNumber < started.StepNumber
                && row.StepKind == EvaluationStepKind.Question
                && row.Status == TrialStepStatuses.Succeeded
                && JsonKinds.StringOrNull(ReadBenchmark(row.StagesJson)?["questionId"]) == questionId);

        if (asked is null)
        {
            var nothing = started with
            {
                Status = TrialStepStatuses.Skipped,
                EndedAt = now,
                Error = $"question {questionId} has no answered step before this one, so there is nothing to judge",
                RecordedAt = now
            };
            await AppendStepAsync(nothing, cancellationToken);
            return nothing;
        }

        var benchmark = ReadBenchmark(asked.StagesJson);
        // The whole history the question is asked of, so a remembered detail beyond the expected answer reads as grounded; unread, the judge is told so.
        var read = await _pieces.ReadBenchmarkQuestion(new BenchmarkQuestionRequest(evaluation.Benchmark, questionId), cancellationToken);
        string history = read.Question is { } held
            ? ResponseJudge.HistoryText(LongMemEvalHistory.Exchanges(held.Question, held.Turns), eve.Data.SpeakerNames.Of(questionId))
            : string.Empty;
        var request = new JudgeRequest(
            questionId,
            JsonKinds.StringOrNull(benchmark?["questionType"]) ?? string.Empty,
            JsonKinds.IsTruthy(benchmark?["isAbstention"]),
            asked.Prompt,
            asked.ExpectedAnswer,
            asked.Response,
            history);

        var judging = started with { Status = TrialStepStatuses.Started, TurnId = asked.TurnId };
        await AppendStepAsync(judging, cancellationToken);

        var reply = _pieces.JudgeResponse is null
            ? new JudgeReply(false, string.Empty, string.Empty, string.Empty, null, "the function app was built without a judge, so this answer was not judged")
            : trial.JudgeModel.Length == 0
                ? new JudgeReply(false, string.Empty, string.Empty, string.Empty, null, ResponseJudge.NoJudgeModel)
                : await _pieces.JudgeResponse(new JudgeResponseRequest(request, trial.JudgeModel, asked.TurnId), cancellationToken);

        var scored = JudgeScore.Of(reply);
        var scores = scored.Scores;
        var ended = _utcNow();
        var judgment = new Judgment
        {
            TrialId = judging.TrialId,
            StepNumber = judging.StepNumber,
            Attempt = judging.Attempt,
            QuestionStepNumber = asked.StepNumber,
            QuestionId = questionId,
            QuestionType = request.QuestionType,
            IsAbstention = request.IsAbstention,
            Scores = scores,
            JudgeModel = reply.Model,
            BenchmarkJudge = ResponseJudge.BenchmarkJudge(questionId, request.IsAbstention),
            CostUsd = reply.CostUsd,
            TokensJson = reply.TokensJson,
            Error = scored.Problem,
            JudgedAt = ended
        };

        string error = judgment.Error;
        if (_store.AppendJudgmentAsync is { } appendJudgment)
        {
            try
            {
                await appendJudgment(judgment, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                error = string.Join("; ", new[] { error, "the Judgments row was not written: " + ExceptionText.Of(exception) }.Where(part => part.Length > 0));
            }
        }

        var row = judging with
        {
            Status = scores is null ? TrialStepStatuses.Skipped : TrialStepStatuses.Succeeded,
            EndedAt = ended,
            Model = reply.Model,
            TokensJson = reply.TokensJson,
            StagesJson = new JsonObject
            {
                ["judgment"] = ResponseJudge.ToStages(judgment),
                ["reply"] = reply.Text
            }.ToJsonString(),
            Error = error,
            RecordedAt = ended
        };
        await AppendStepAsync(row, cancellationToken);
        return row;
    }

    private static JsonObject? ReadBenchmark(string stagesJson)
    {
        if (string.IsNullOrWhiteSpace(stagesJson))
            return null;

        try
        {
            return (JsonNode.Parse(stagesJson) as JsonObject)?["benchmark"] as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private async Task<TrialStepRow> FailAsync(TrialStepRow row, DateTimeOffset now, string error, CancellationToken cancellationToken)
    {
        var failed = row with { Status = TrialStepStatuses.Failed, EndedAt = now, Error = error, RecordedAt = now };
        await AppendStepAsync(failed, cancellationToken);
        return failed;
    }

    // A test's thread is its own answered turns in the same conversation, read from its TrialSteps rows, which are written directly and so are there at once.
    // Each carries the packed prompt run_turn sent: eve-documentation/DECISIONS.md#decision-a-test-case-says-whether-its-turns-are-threaded
    // The last turn the trial answered in this conversation, the one this turn follows; empty when it is the conversation's first.
    public static string PreviousTurnId(IReadOnlyList<TrialStepRow> rows, string conversationId)
        => (rows ?? [])
            .Where(row => row.ConversationId == conversationId
                && row.Status == TrialStepStatuses.Succeeded
                && row.TurnId.Length > 0
                && (row.Kind == EvaluationStepKinds.Spell(EvaluationStepKind.Prompt) || row.Kind == EvaluationStepKinds.Spell(EvaluationStepKind.Question)))
            .OrderBy(row => row.StepNumber)
            .ThenBy(row => row.Attempt)
            .Select(row => row.TurnId)
            .LastOrDefault() ?? string.Empty;

    public static IReadOnlyList<ConversationTurn> EarlierTurns(IReadOnlyList<TrialStepRow> rows, string conversationId)
        => (rows ?? [])
            .Where(row => row.ConversationId == conversationId
                && row.Status == TrialStepStatuses.Succeeded
                && (row.Kind == EvaluationStepKinds.Spell(EvaluationStepKind.Prompt) || row.Kind == EvaluationStepKinds.Spell(EvaluationStepKind.Question)))
            .OrderBy(row => row.StepNumber)
            .ThenBy(row => row.Attempt)
            .Select(row => new ConversationTurn(row.PackedPrompt, row.Response))
            .ToArray();

    // What a turn's finished row carries: run_turn's result whole in Stages, and the columns a scorer reads without opening it.
    public static TrialStepRow TurnRow(TrialStepRow started, EvaluationStep step, JsonObject? result, string error, DateTimeOffset ended)
    {
        bool ok = result is not null && JsonKinds.IsTruthy(result["ok"]);
        string failure = error.Length > 0
            ? error
            : ok ? string.Empty : string.Join("; ", (result?["errors"] as JsonArray ?? new JsonArray()).Select(item => JsonKinds.StringOrNull(item) ?? string.Empty).Where(text => text.Length > 0));

        var stages = new JsonObject
        {
            ["turn"] = result?["stages"]?.DeepClone(),
            ["timings"] = result?["timings"]?.DeepClone(),
            ["memoryType"] = JsonKinds.Copy(result?["memoryType"]),
            ["costReason"] = JsonKinds.Copy(result?["costReason"]),
            ["instructionSha256"] = JsonKinds.Copy(result?["instructionSha256"])
        };

        if (step.Kind == EvaluationStepKind.Question)
        {
            stages["scoring"] = new JsonObject
            {
                ["rule"] = step.Scoring is { } scoring ? EvaluationWords.Scoring(scoring) : null,
                ["mustContain"] = step.MustContain is { } terms ? new JsonArray(terms.Select(term => (JsonNode?)JsonValue.Create(term)).ToArray()) : null,
                ["rubric"] = step.Rubric,
                ["scored"] = false
            };

            if (step.FollowUp is not null)
                stages["followUp"] = new JsonObject
                {
                    ["text"] = step.FollowUp,
                    ["maxTries"] = step.FollowUpMaxTries,
                    ["evaluated"] = false,
                    ["note"] = "follow-ups are not evaluated yet, so this one was recorded and not asked"
                };
        }

        decimal? cost = null;
        if (result?["costUsd"] is JsonValue costValue && costValue.TryGetValue(out decimal usd))
            cost = usd;
        else if (result?["costUsd"] is JsonValue costNumber && JsonKinds.TryReadDouble(costNumber, out double asDouble))
            cost = (decimal)asDouble;

        return started with
        {
            Status = ok ? TrialStepStatuses.Succeeded : TrialStepStatuses.Failed,
            EndedAt = ended,
            PackedPrompt = JsonKinds.StringOrNull(result?["packedPrompt"]) ?? string.Empty,
            Response = JsonKinds.StringOrNull(result?["response"]) ?? string.Empty,
            Model = JsonKinds.StringOrNull(result?["model"]) is { Length: > 0 } answered ? answered : started.Model,
            TokensJson = result?["tokens"]?.ToJsonString() ?? string.Empty,
            CostUsd = cost,
            StagesJson = stages.ToJsonString(),
            Error = failure,
            RecordedAt = ended
        };
    }

    // A wait is written started with when it ends, and finished by the first call at or after that time.
    private async Task<(int, TrialStepRow)> WaitAsync(EvaluationStep step, NextEvaluationStep next, TrialStepRow started, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (next.Action == TrialAction.Run)
        {
            var until = now + step.WaitFor;
            var waiting = started with
            {
                Status = TrialStepStatuses.Started,
                StagesJson = new JsonObject { ["minutes"] = step.Minutes ?? 0, ["seconds"] = step.Seconds ?? 0, ["waitUntil"] = Iso(until) }.ToJsonString()
            };
            await AppendStepAsync(waiting, cancellationToken);
            // A short wait is held inside this call, so a 5-second pause takes 5 seconds rather than whatever the pipeline's own loop adds.
            if (step.WaitFor <= HeldWaitLimit)
            {
                await Task.Delay(step.WaitFor, cancellationToken);
                var held = waiting with { Status = TrialStepStatuses.Succeeded, EndedAt = _utcNow(), RecordedAt = _utcNow() };
                await AppendStepAsync(held, cancellationToken);
                return (0, held);
            }
            return (WaitSlice(until - now), waiting);
        }

        var inProgress = next.InProgress!;
        var waitUntil = ReadTime(inProgress.StagesJson, "waitUntil") ?? now;

        if (now < waitUntil)
            return (WaitSlice(waitUntil - now), inProgress);

        var done = inProgress with { Status = TrialStepStatuses.Succeeded, EndedAt = now, RecordedAt = now };
        await AppendStepAsync(done, cancellationToken);
        return (0, done);
    }

    // Polls Transcripts for the last turn said before this step, once a minute, until it lands or the bound passes.
    private async Task<(int, TrialStepRow)> WaitUntilRecordedAsync(NextEvaluationStep next, TrialStepRow started, TrialContext context, DateTimeOffset now, CancellationToken cancellationToken)
    {
        string? turnId = context.LastTurnBefore(next.StepNumber);

        if (turnId is null)
        {
            var nothing = started with
            {
                Status = TrialStepStatuses.Succeeded,
                EndedAt = now,
                StagesJson = new JsonObject { ["note"] = "no turn was said before this step, so there was nothing to wait for" }.ToJsonString()
            };
            await AppendStepAsync(nothing, cancellationToken);
            return (0, nothing);
        }

        var inProgress = next.InProgress;
        var startedAt = inProgress?.StartedAt ?? now;
        var deadline = ReadTime(inProgress?.StagesJson, "deadline") ?? now.AddMinutes(RecordedWaitMinutes);
        bool recorded = await _pieces.CheckRecorded(turnId, cancellationToken);

        string Stages(bool landed) => new JsonObject
        {
            ["turnId"] = turnId,
            ["deadline"] = Iso(deadline),
            ["recorded"] = landed,
            ["waitedSeconds"] = (long)Math.Max(0, (now - startedAt).TotalSeconds)
        }.ToJsonString();

        if (recorded)
        {
            var landed = (inProgress ?? started) with { TurnId = turnId, Status = TrialStepStatuses.Succeeded, EndedAt = now, StagesJson = Stages(true), RecordedAt = now };
            await AppendStepAsync(landed, cancellationToken);
            return (0, landed);
        }

        if (now >= deadline)
        {
            var timedOut = (inProgress ?? started) with
            {
                TurnId = turnId,
                Status = TrialStepStatuses.Failed,
                EndedAt = now,
                Error = $"turn {turnId} was not in {EveTables.Transcripts} within {RecordedWaitMinutes} minute(s)",
                StagesJson = Stages(false),
                RecordedAt = now
            };
            await AppendStepAsync(timedOut, cancellationToken);
            return (0, timedOut);
        }

        if (inProgress is not null)
            return (RecordedPoll(now - startedAt), inProgress);

        var waiting = started with { TurnId = turnId, Status = TrialStepStatuses.Started, StagesJson = Stages(false) };
        await AppendStepAsync(waiting, cancellationToken);
        return (RecordedPoll(TimeSpan.Zero), waiting);
    }

    // The longest wait held inside one call to the function, well inside the pipeline's call timeout.
    public static readonly TimeSpan HeldWaitLimit = TimeSpan.FromSeconds(20);

    // Wait until recorded checks again after the pipeline's shortest pause for its first minute, since a turn usually lands in seconds,
    // so the time it reports is when the turn landed rather than the next whole minute; after that, once a minute.
    public static int RecordedPoll(TimeSpan waited)
        => waited < TimeSpan.FromMinutes(1) ? 0 : PollMinutes;

    // Under a minute left, the pipeline's shortest pause and a check again, so seconds are not held for a whole minute; else whole minutes.
    public static int WaitSlice(TimeSpan remaining)
        => remaining < TimeSpan.FromMinutes(1) ? 0 : Slice(remaining);

    // At least one minute, so a pipeline loop never spins, and at most one slice.
    public static int Slice(TimeSpan remaining)
        => (int)Math.Clamp(Math.Ceiling(remaining.TotalMinutes), 1, MaxWaitSliceMinutes);

    // Every trial row and every step row passes here, so each start, end and failure reaches Logs without a call at each place it happens.
    private async Task AppendTrialAsync(TrialRow row, CancellationToken cancellationToken)
    {
        await _store.AppendTrialAsync(row, cancellationToken);
        if (TrialLogLine.For(row) is { } line)
            Write(line);
    }

    private async Task AppendStepAsync(TrialStepRow row, CancellationToken cancellationToken)
    {
        await _store.AppendStepAsync(row, cancellationToken);
        if (TrialLogLine.For(row) is { } line)
            Write(line);
    }

    private void Write((string Level, string Message) line)
    {
        if (Log is null)
            return;
        if (line.Level == LogLevels.Error)
            Log.Error(line.Message, LogTypes.Trial);
        else if (line.Level == LogLevels.Warn)
            Log.Warn(line.Message, LogTypes.Trial);
        else
            Log.Info(line.Message, LogTypes.Trial);
    }

    private static JsonObject Done(string trialId, string status, string detail) => new()
    {
        ["ready"] = false,
        ["done"] = true,
        [TrialPipelineParameters.TrialId] = trialId,
        ["waitMinutes"] = 0,
        ["status"] = status,
        ["detail"] = detail
    };

    private static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);

    private static string? ReadText(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonNode.Parse(json)?[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrEmpty(text) ? text : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static int? ReadInt(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonNode.Parse(json)?[name] is JsonValue value && value.TryGetValue(out int number) ? number : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static DateTimeOffset? ReadTime(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonNode.Parse(json)?[name] is JsonValue value && value.TryGetValue(out string? text)
                   && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
                ? parsed
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string Short(string value) => value.Length <= 12 ? value : value[..12];
}

// What a call reads before it plays: an Answer when it stops there (done, failed or waiting), or the trial with its history, evaluation and the time it was read.
internal sealed record TrialStart(JsonObject? Answer, TrialRow? Trial, TrialHistory? History, Evaluation? Evaluation, DateTimeOffset Now)
{
    public static TrialStart Stopped(JsonObject answer) => new(answer, null, null, null, default);
}

// The Logs line for a trial row or a step row, or null for one that says nothing new: a start and success at INFO, a stop at its cap as a
// warning, any failure as an error, each naming its run, order, pass and memory.
public static class TrialLogLine
{
    public static (string Level, string Message)? For(TrialRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        string level = row.Status switch
        {
            TrialStatuses.Running => LogLevels.Info,
            TrialStatuses.Succeeded => LogLevels.Info,
            TrialStatuses.StoppedCap => LogLevels.Warn,
            TrialStatuses.Failed => LogLevels.Error,
            _ => string.Empty
        };
        return level.Length == 0 ? null : (level, $"{Name(row)} {row.Status}: {row.Reason}".TrimEnd(' ', ':'));
    }

    public static (string Level, string Message)? For(TrialStepRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Status == TrialStepStatuses.Failed
            ? (LogLevels.Error, $"Trial {row.TrialId} step {row.StepNumber} ({row.Kind}, attempt {row.Attempt}) failed: {row.Error}".TrimEnd(' ', ':'))
            : null;
    }

    // "Trial tr-1 (persistent, pass 2 of run run-1, serial)", so a run's trials can be read in the order they played.
    private static string Name(TrialRow row)
        => row.RunId.Length == 0
            ? $"Trial {row.TrialId} ({row.MemoryType})"
            : $"Trial {row.TrialId} ({row.MemoryType}, pass {row.RunNumber} of run {row.RunId}, {RunOrders.Word(row.RunOrder).ToLowerInvariant()})";
}
