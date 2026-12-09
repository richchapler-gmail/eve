using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// The Trials rows the Evaluations tab writes to ask for a run, a run again or a resume, and the Data Factory call that starts the job.
public static class TrialRequests
{
    // Every trial id, and so every trial user, starts with it; Purge gathers trial users by it.
    public const string TrialIdPrefix = "tr-";

    public static string NewTrialId() => TrialIdPrefix + Guid.NewGuid().ToString("N")[..12];

    // A new trial of one evaluation version, queued; the model is the exact id the evaluation's family resolves to now, and the family stays in the snapshot.
    public static TrialRow Queued(
        Evaluation evaluation,
        string trialId,
        string modelId,
        string startedBy,
        string eveBuild,
        string timeZone,
        DateTimeOffset now,
        string parentTrialId = "",
        int runNumber = 1,
        string batteryRunId = "")
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        var tidy = EvaluationJson.Tidy(evaluation);

        return new TrialRow
        {
            TrialId = trialId,
            EvaluationId = tidy.Id,
            EvaluationVersion = tidy.Version,
            EvaluationSnapshotJson = EvaluationJson.Write(tidy),
            StartedAt = now,
            StartedBy = startedBy ?? string.Empty,
            Model = modelId ?? string.Empty,
            MemoryType = tidy.MemoryType is { } arm ? EvaluationWords.MemoryType(arm) : string.Empty,
            Status = TrialStatuses.Queued,
            ModelFamily = tidy.Model,
            TimeZone = timeZone ?? string.Empty,
            Reason = runNumber > 1 ? $"run {runNumber} of {tidy.Runs}" : !string.IsNullOrEmpty(parentTrialId) ? $"run again of {parentTrialId}" : "run from the Evaluations tab",
            ParentTrialId = parentTrialId ?? string.Empty,
            RunNumber = Math.Max(1, runNumber),
            EveBuild = eveBuild ?? string.Empty,
            BatteryRunId = batteryRunId ?? string.Empty,
            RecordedAt = now
        };
    }

    // Run again: a new run of the given evaluation (the same version, or the latest), its first trial recording the trial it came from.
    public static TrialRow RunAgain(TrialRow previous, Evaluation evaluation, string trialId, string groupId, string modelId, string startedBy, string eveBuild, string timeZone, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(previous);
        return QueuedRun(evaluation, trialId, groupId, modelId, startedBy, eveBuild, timeZone, now, parentTrialId: previous.TrialId, batteryRunId: previous.BatteryRunId);
    }

    // The next run of a finished trial, under the first trial of the set so every run names the same parent.
    public static TrialRow NextRun(TrialRow finished, string trialId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(finished);
        string first = finished.RunNumber > 1 && finished.ParentTrialId.Length > 0 ? finished.ParentTrialId : finished.TrialId;
        int repeat = finished.RunNumber + 1;
        var evaluation = finished.TryReadEvaluation();

        return finished with
        {
            TrialId = trialId,
            Status = TrialStatuses.Queued,
            StartedAt = now,
            EndedAt = null,
            Reason = $"run {repeat} of {evaluation?.Runs.ToString(CultureInfo.InvariantCulture) ?? "?"}",
            ParentTrialId = first,
            RunNumber = repeat,
            FunctionBuild = string.Empty,
            InstructionSha256 = string.Empty,
            LearnHeuristicsVersion = string.Empty,
            RecordedAt = now
        };
    }

    // The trials every Run plays, in the order they are played: Ephemeral, then Eve's Persistent Memory Architecture.
    // Transcript stays a memory type run_turn answers as, but a trial never plays it.
    public static readonly IReadOnlyList<MemoryParameter> MemoryParameters = [MemoryParameter.None, MemoryParameter.Persistent];

    public static string NewRunId() => "run-" + Guid.NewGuid().ToString("N")[..12];

    // The first trial of a run, queued; Play queues the rest with it through EveryTrial.
    // A run plays the chosen trials in MemoryParameters' order, or every trial when none are named.
    public static TrialRow QueuedRun(
        Evaluation evaluation, string trialId, string groupId, string modelId, string startedBy, string eveBuild, string timeZone, DateTimeOffset now,
        string parentTrialId = "", string batteryRunId = "", IReadOnlyCollection<MemoryParameter>? trials = null)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        var played = TrialsOf(trials);
        var arm = played[0];
        return Queued(evaluation with { MemoryType = arm }, trialId, modelId, startedBy, eveBuild, timeZone, now, parentTrialId: parentTrialId, batteryRunId: batteryRunId) with
        {
            RunId = groupId ?? string.Empty,
            RunTrials = played.Count == MemoryParameters.Count ? [] : played.Select(EvaluationWords.MemoryType).ToArray(),
            Reason = TrialReason(arm, played, groupId ?? string.Empty)
        };
    }

    // The next trial of a finished trial's run, or null when it was a single trial or the last trial; same evaluation version, same model.
    public static TrialRow? NextTrial(TrialRow finished, string trialId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(finished);
        if (finished.RunId.Length == 0 || finished.TryReadEvaluation() is not { } evaluation)
            return null;

        var played = TrialsOf(finished.RunTrials.Select(EvaluationWords.MemoryTypeFromWord).OfType<MemoryParameter>().ToArray());
        int index = played.Select(EvaluationWords.MemoryType).ToList().IndexOf(finished.MemoryType);
        if (index < 0 || index + 1 >= played.Count)
            return null;

        var arm = played[index + 1];
        return Queued(evaluation with { MemoryType = arm }, trialId, finished.Model, finished.StartedBy, finished.EveBuild, finished.TimeZone, now, batteryRunId: finished.BatteryRunId) with
        {
            RunId = finished.RunId,
            RunTrials = finished.RunTrials,
            RunOrder = finished.RunOrder,
            Source = finished.Source,
            JudgeModel = finished.JudgeModel,
            Reason = TrialReason(arm, played, finished.RunId)
        };
    }

    // Every trial one Play asks for, queued together so they play side by side: one run, each pass a replicate holding every trial, numbered by
    // RunNumber. eve-documentation/DECISIONS.md#decision-a-run-plays-its-trials-in-passes
    public static IReadOnlyList<TrialRow> EveryTrial(TrialRow first, Func<string> newTrialId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(newTrialId);
        int passes = Math.Max(1, first.TryReadEvaluation()?.Runs ?? 1);

        var arms = new List<TrialRow> { first };
        while (NextTrial(arms[^1], newTrialId(), now) is { } next)
            arms.Add(next with { Source = first.Source, JudgeModel = first.JudgeModel });

        var every = new List<TrialRow>();
        foreach (var arm in arms)
        {
            every.Add(arm);
            var repeat = arm;
            while (repeat.RunNumber < passes)
            {
                repeat = NextRun(repeat, newTrialId(), now);
                every.Add(repeat);
            }
        }
        return every.OrderBy(row => row.RunNumber).ToArray();
    }

    // The trials a run plays: the chosen ones in MemoryParameters' order, or all of them when none are chosen.
    public static IReadOnlyList<MemoryParameter> TrialsOf(IReadOnlyCollection<MemoryParameter>? chosen)
    {
        var played = MemoryParameters.Where(arm => chosen is null || chosen.Count == 0 || chosen.Contains(arm)).ToArray();
        return played.Length == 0 ? MemoryParameters : played;
    }

    private static string TrialReason(MemoryParameter arm, IReadOnlyList<MemoryParameter> played, string groupId)
    {
        int position = played.ToList().IndexOf(arm) + 1;
        return $"trial {position.ToString(CultureInfo.InvariantCulture)} of {played.Count.ToString(CultureInfo.InvariantCulture)} ({EvaluationWords.MemoryType(arm)}) of comparison {groupId}";
    }

    // A resume is a new status row on the same trial, so the history keeps that it stopped and who asked it to go on.
    public static TrialRow Resume(TrialRow latest, string resumedBy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(latest);
        if (!TrialStatuses.CanResume(latest.Status))
            throw new InvalidOperationException($"Trial {latest.TrialId} is {latest.Status}; only a failed or stopped trial can be resumed.");

        return latest with
        {
            Status = TrialStatuses.Resumed,
            EndedAt = null,
            Reason = $"resumed by {resumedBy} after it {latest.Status}: {latest.Reason}",
            RecordedAt = now
        };
    }

    // The same trial at a later status; every other column is carried forward, because a reader takes only the latest row.
    public static TrialRow WithStatus(TrialRow latest, string status, string reason, DateTimeOffset now, bool ended)
        => latest with
        {
            Status = status,
            Reason = reason ?? string.Empty,
            EndedAt = ended ? now : null,
            RecordedAt = now
        };

    // A trial cancelled by hand: failed, so it is finished and the queue moves on, and Resume can still continue it from where it stopped.
    public static TrialRow CancelByHand(TrialRow latest, string author, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(latest);
        return WithStatus(latest, TrialStatuses.Failed, $"cancelled by {(string.IsNullOrWhiteSpace(author) ? "hand" : author)}, so it no longer holds the queue", now, ended: true);
    }

    // Cancel on a run: every unfinished trial cancelled by hand, and in a run every trial not started yet written as cancelled before it started,
    // so a run stuck between trials reads as finished and nothing later plays its remaining trials unasked.
    public static IReadOnlyList<TrialRow> CancelRunByHand(IReadOnlyList<TrialRow> latestTrials, string author, DateTimeOffset now, Func<string> newTrialId)
    {
        ArgumentNullException.ThrowIfNull(newTrialId);
        var trials = latestTrials ?? [];
        var rows = trials.Where(trial => !TrialStatuses.IsFinished(trial.Status)).Select(trial => CancelByHand(trial, author, now)).ToList();
        if (trials.Count == 0 || trials[0].RunId.Length == 0)
            return rows;

        string who = string.IsNullOrWhiteSpace(author) ? "hand" : author;
        var arm = NextTrial(trials.OrderBy(trial => trial.StartedAt).Last(), newTrialId(), now);
        while (arm is not null)
        {
            if (!trials.Any(trial => trial.MemoryType == arm.MemoryType))
                rows.Add(WithStatus(arm, TrialStatuses.Failed, $"cancelled by {who} before it started, so run {arm.RunId} stops here", now, ended: true));
            arm = NextTrial(arm, newTrialId(), now);
        }

        return rows;
    }

    // createRun on the factory's REST API, as the signed-in person, who needs Data Factory Contributor on the factory.
    public static string CreateRunUri(string factoryId, string pipelineName, string apiVersion)
        => $"https://management.azure.com{factoryId}/pipelines/{pipelineName}/createRun?api-version={apiVersion}";

    // A trial left Queued, Resumed or Running with no evepipeline_trial run behind it can never finish, and it holds the queue for every later trial.
    public const string StuckReason = "no evepipeline_trial run was in progress, so nothing could finish it; marked failed so the queue can move";

    // The statuses of a pipeline run that can still call evaluate-run-step.
    public static readonly IReadOnlyList<string> ActivePipelineStatuses = ["Queued", "InProgress", "Canceling"];

    // queryPipelineRuns on the factory's REST API, as the signed-in person.
    public static string ActiveRunsUri(string factoryId, string apiVersion)
        => $"https://management.azure.com{factoryId}/queryPipelineRuns?api-version={apiVersion}";

    // A run updates as it goes, so a week back reaches any trial still playing.
    public static JsonObject ActiveRunsBody(string pipelineName, DateTimeOffset now)
        => new()
        {
            ["lastUpdatedAfter"] = now.AddDays(-7).UtcDateTime.ToString("o", CultureInfo.InvariantCulture),
            ["lastUpdatedBefore"] = now.AddHours(1).UtcDateTime.ToString("o", CultureInfo.InvariantCulture),
            ["filters"] = new JsonArray(
                new JsonObject { ["operand"] = "PipelineName", ["operator"] = "Equals", ["values"] = new JsonArray(pipelineName) },
                new JsonObject { ["operand"] = "Status", ["operator"] = "In", ["values"] = new JsonArray(ActivePipelineStatuses.Select(status => (JsonNode)status).ToArray()) })
        };

    // How many runs the answer lists; an answer that cannot be read counts as one, so nothing is marked failed on a guess.
    public static int ActiveRunCount(string body)
    {
        try
        {
            return JsonNode.Parse(body) is JsonObject { } root && root["value"] is JsonArray runs ? runs.Count : 1;
        }
        catch (System.Text.Json.JsonException)
        {
            return 1;
        }
    }

    // Every unfinished trial is stuck when no pipeline run is active, and none is while one is.
    public static IReadOnlyList<TrialQueueEntry> Stuck(IReadOnlyList<TrialQueueEntry> unfinished, int activeRuns)
        => activeRuns > 0 ? [] : (unfinished ?? []).ToArray();

    public static JsonObject CreateRunBody(TrialRow trial)
    {
        ArgumentNullException.ThrowIfNull(trial);
        return new JsonObject
        {
            [TrialPipelineParameters.TrialId] = trial.TrialId,
            [TrialPipelineParameters.EvaluationId] = trial.EvaluationId,
            [TrialPipelineParameters.EvaluationVersion] = trial.EvaluationVersion
        };
    }
}

// The three parameters evepipeline_trial is started with; the function reads the trial's own rows for everything else.
public static class TrialPipelineParameters
{
    public const string TrialId = "trialId";
    public const string EvaluationId = "evaluationId";
    public const string EvaluationVersion = "evaluationVersion";
}
