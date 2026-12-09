using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// One row of Trials: a trial's state at one moment, append-only, so a trial is the latest row for its TrialId.
// The fingerprint columns say which Eve the trial played against: eve-documentation/DECISIONS.md#decision-a-test-run-is-a-data-factory-job-advancing-one-step-at-a-time
public sealed record TrialRow
{
    public string TrialId { get; init; } = string.Empty;
    public string EvaluationId { get; init; } = string.Empty;
    public int EvaluationVersion { get; init; }

    // The evaluation as EvaluationJson wrote it when the trial was queued, so a later save cannot change what this trial plays.
    public string EvaluationSnapshotJson { get; init; } = string.Empty;

    public DateTimeOffset StartedAt { get; init; }
    public string StartedBy { get; init; } = string.Empty;

    // The exact model id the family resolved to when the trial was queued; the family stays in the evaluation snapshot and in ModelFamily.
    public string Model { get; init; } = string.Empty;

    public string MemoryType { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTimeOffset? EndedAt { get; init; }

    // Carried in the Detail column.
    public string ModelFamily { get; init; } = string.Empty;

    // Carried in the Detail column: the exact model the Judge seat resolved to when the trial was queued; every Judge step of the trial runs on it.
    public string JudgeModel { get; init; } = string.Empty;

    public string TimeZone { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;

    public string ParentTrialId { get; init; } = string.Empty;
    public int RunNumber { get; init; } = 1;
    public string EveBuild { get; init; } = string.Empty;
    public string FunctionBuild { get; init; } = string.Empty;
    public string InstructionSha256 { get; init; } = string.Empty;
    public string LearnHeuristicsVersion { get; init; } = string.Empty;
    public string BatteryRunId { get; init; } = string.Empty;

    // Carried in the Detail column: the run this trial belongs to, empty for a single trial.
    public string RunId { get; init; } = string.Empty;

    // Carried in the Detail column: the memory words of the trials this run plays, in order; empty plays every trial in TrialRequests.MemoryParameters.
    public IReadOnlyList<string> RunTrials { get; init; } = [];

    // When the trial began to run, its first running row, as the Trials page reads it; null while it waits, since StartedAt is when its run was queued.
    public DateTimeOffset? RanFrom { get; init; }

    // Carried in the Detail column: whether the run plays its trials one at a time or side by side; empty is side by side.
    public string RunOrder { get; init; } = string.Empty;

    // Carried in the Detail column: the computer that started the trial, which each of its turns records as its source.
    public string Source { get; init; } = string.Empty;

    public DateTimeOffset RecordedAt { get; init; }

    public Evaluation? TryReadEvaluation()
    {
        try
        {
            return EvaluationSnapshotJson.Length == 0 ? null : EvaluationJson.Read(EvaluationSnapshotJson);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

// One row of TrialSteps: one attempt of one step at one moment; a step is the latest row per (TrialId, StepNumber, Attempt).
public sealed record TrialStepRow
{
    public string TrialId { get; init; } = string.Empty;
    public int StepNumber { get; init; }
    public int Attempt { get; init; } = 1;

    // EvaluationJson's spelling of the step kind, such as "question" or "waitUntilRecorded".
    public string Kind { get; init; } = string.Empty;

    public string Status { get; init; } = string.Empty;
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public string ConversationId { get; init; } = string.Empty;
    public string SessionId { get; init; } = string.Empty;
    public string TurnId { get; init; } = string.Empty;
    public string Prompt { get; init; } = string.Empty;
    public string PackedPrompt { get; init; } = string.Empty;
    public string Response { get; init; } = string.Empty;

    // Copied from the question, never compared with the response: scoring is a later round.
    public string ExpectedAnswer { get; init; } = string.Empty;

    public string Model { get; init; } = string.Empty;

    // JSON text for the dynamic columns; empty when the step had none.
    public string TokensJson { get; init; } = string.Empty;
    public decimal? CostUsd { get; init; }
    public string StagesJson { get; init; } = string.Empty;

    public string Error { get; init; } = string.Empty;
    public DateTimeOffset RecordedAt { get; init; }

    public EvaluationStepKind? StepKind
        => EvaluationStepKinds.Parse(Kind);
}

// Who and what made a remembered turn, carried on the Transcripts row's Payload.Test; null on a turn no test made.
public sealed record TrialOrigin(
    string TrialId,
    string EvaluationId,
    int EvaluationVersion,
    int StepNumber,
    int Attempt,
    string SessionId);

public static class TrialStatuses
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Resumed = "resumed";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string StoppedCap = "stopped: cap";

    public static bool IsFinished(string? status)
        => status is Succeeded or Failed or StoppedCap;

    // Resume continues a trial that ended without finishing its steps; a succeeded trial has nothing left to continue.
    public static bool CanResume(string? status)
        => status is Failed or StoppedCap;
}

public static class TrialStepStatuses
{
    public const string Started = "started";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Skipped = "skipped";

    public static bool IsDone(string? status) => status is Succeeded or Skipped;
}

// The automated persona a test's turns are said by: each trial is its own user, so a trial recalls only what it planted: eve-documentation/DECISIONS.md#decision-memory-records-which-test-and-user-made-it
public static class AutomatedPersona
{
    public static string UserIdFor(string trialId) => trialId;

    public const string UserDisplayName = "eve";
}

// The step kinds as EvaluationJson spells them, so TrialSteps holds the published spelling.
public static class EvaluationStepKinds
{
    public static string Spell(EvaluationStepKind kind)
        => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());

    public static EvaluationStepKind? Parse(string? spelled)
        => Enum.TryParse<EvaluationStepKind>(spelled?.Trim(), ignoreCase: true, out var kind) && Enum.IsDefined(kind) ? kind : null;
}

// The latest row per (StepNumber, Attempt), because each attempt writes a started row and then a finished one.
public static class TrialStepAttempts
{
    public static IReadOnlyList<TrialStepRow> Latest(IEnumerable<TrialStepRow> rows)
        => (rows ?? [])
            .Select((row, index) => (Row: row, Index: index))
            .GroupBy(item => (item.Row.StepNumber, item.Row.Attempt))
            .Select(group => group.OrderBy(item => item.Row.RecordedAt).ThenBy(item => item.Index).Last().Row)
            .OrderBy(row => row.StepNumber)
            .ThenBy(row => row.Attempt)
            .ToArray();

    // The money a trial has spent, summed over every attempt's latest row; an unpriced attempt adds nothing it cannot name.
    public static decimal Spent(IEnumerable<TrialStepRow> latest)
        => (latest ?? []).Sum(row => row.CostUsd ?? 0m);
}

// What a trial's Trials rows say together: its latest row, when it was first queued and when it was last resumed.
public sealed record TrialHistory(TrialRow Latest, DateTimeOffset StartedAt, DateTimeOffset? ResumedAt)
{
    // Null when there are no rows; the rows may come in any order, so they are ordered by RecordedAt here.
    public static TrialHistory? Of(IEnumerable<TrialRow> rows)
    {
        var ordered = (rows ?? []).Select((row, index) => (Row: row, Index: index))
            .OrderBy(item => item.Row.RecordedAt).ThenBy(item => item.Index)
            .Select(item => item.Row)
            .ToArray();

        if (ordered.Length == 0)
            return null;

        var resumed = ordered.LastOrDefault(row => row.Status == TrialStatuses.Resumed);

        // A trial stays in its run whichever row last forgot to say so, or its next trial would never be queued.
        var latest = ordered[^1];
        if (latest.RunId.Length == 0 && ordered.LastOrDefault(row => row.RunId.Length > 0) is { } grouped)
            latest = latest with { RunId = grouped.RunId };
        if (latest.RunTrials.Count == 0 && ordered.LastOrDefault(row => row.RunTrials.Count > 0) is { } chosen)
            latest = latest with { RunTrials = chosen.RunTrials };
        if (latest.RunOrder.Length == 0 && ordered.LastOrDefault(row => row.RunOrder.Length > 0) is { } order)
            latest = latest with { RunOrder = order.RunOrder };

        return new TrialHistory(latest, ordered[0].StartedAt, resumed?.RecordedAt);
    }
}

// One trial as the queue sees it: its latest status, its run, when its run (or the trial itself, if on its own) was first queued,
// and for a serial run, its pass and memory, which set its place in the run.
public sealed record TrialQueueEntry(string TrialId, string Status, DateTimeOffset StartedAt, string GroupId, DateTimeOffset QueueStartedAt,
    string RunOrder = "", int RunNumber = 1, string MemoryType = "");

// How a run plays its trials.
public static class RunOrders
{
    public const string Parallel = "parallel";
    public const string Serial = "serial";

    public static bool IsSerial(string? order) => order == Serial;

    public static string Word(string? order) => IsSerial(order) ? "Serial" : "Parallel";
}

// Which trial a queued or resumed trial must wait for: up to MostAtOnce play side by side, the earliest run's first.
// eve-documentation/DECISIONS.md#decision-trials-play-side-by-side-up-to-a-limit
public static class TrialQueue
{
    // Six keeps model calls and the Dev cluster's writes under what they take.
    public const int MostAtOnce = 6;

    // Null when the trial may start: fewer than MostAtOnce are running, and of every waiting trial it is among the first by when its run was queued.
    public static string? Blocker(IReadOnlyList<TrialQueueEntry> entries, string trialId, int mostAtOnce = MostAtOnce)
    {
        var all = entries ?? [];

        // A trial already running, or one the queue does not hold, has nothing left to wait for.
        var self = all.FirstOrDefault(entry => entry.TrialId == trialId);
        if (self is null || self.Status == TrialStatuses.Running)
            return null;

        // A serial run's trial waits for the one before it in its run, whatever room the queue has.
        if (SerialBlocker(all, self) is { } before)
            return Name(before);

        var running = all.Where(entry => entry.TrialId != trialId && entry.Status == TrialStatuses.Running).ToArray();
        if (running.Length >= mostAtOnce)
            return Name(running[0]);

        // A serial trial held by its own run takes no place in the queue, so it cannot keep another run waiting.
        var waiting = all
            .Where(entry => entry.Status is TrialStatuses.Queued or TrialStatuses.Resumed)
            .Where(entry => SerialBlocker(all, entry) is null)
            .OrderBy(entry => entry.QueueStartedAt)
            .ThenBy(entry => entry.StartedAt)
            .ThenBy(entry => entry.TrialId, StringComparer.Ordinal)
            .ToList();
        int place = waiting.FindIndex(entry => entry.TrialId == trialId);
        int room = mostAtOnce - running.Length;
        return place < room ? null : Name(waiting[room - 1]);
    }

    // The trial a serial run's trial must wait for: another of its run still running, or the one before it in pass then memory order. Null otherwise.
    public static TrialQueueEntry? SerialBlocker(IReadOnlyList<TrialQueueEntry> entries, TrialQueueEntry self)
    {
        if (!RunOrders.IsSerial(self.RunOrder) || self.GroupId.Length == 0)
            return null;

        var run = entries.Where(entry => entry.GroupId == self.GroupId && entry.TrialId != self.TrialId).ToArray();
        if (run.FirstOrDefault(entry => entry.Status == TrialStatuses.Running) is { } running)
            return running;

        return run
            .Where(entry => entry.Status is TrialStatuses.Queued or TrialStatuses.Resumed)
            .Where(entry => PlayOrder(entry).CompareTo(PlayOrder(self)) < 0)
            .OrderBy(PlayOrder)
            .FirstOrDefault();
    }

    private static readonly string[] MemoryPlayOrder = TrialRequests.MemoryParameters.Select(EvaluationWords.MemoryType).ToArray();

    // Pass first, then memory in the order a run plays them, then id, so two readers always agree which trial is next.
    private static (int Pass, int Memory, string Id) PlayOrder(TrialQueueEntry entry)
    {
        int memory = Array.IndexOf(MemoryPlayOrder, entry.MemoryType);
        return (entry.RunNumber, memory < 0 ? int.MaxValue : memory, entry.TrialId);
    }

    // The queue as the in-memory store sees it: each trial's latest row, the run any of its rows names, and its run's first queued time.
    public static IReadOnlyList<TrialQueueEntry> Entries(IEnumerable<TrialRow> rows)
    {
        var latest = (rows ?? [])
            .GroupBy(row => row.TrialId)
            .Select(trial => (Run: trial.OrderBy(row => row.RecordedAt).Last(), Group: trial.Select(row => row.RunId).FirstOrDefault(group => group.Length > 0) ?? string.Empty))
            .ToArray();
        var starts = latest
            .GroupBy(item => item.Group.Length > 0 ? item.Group : item.Run.TrialId)
            .ToDictionary(group => group.Key, group => group.Min(item => item.Run.StartedAt));

        return latest
            .Where(item => !TrialStatuses.IsFinished(item.Run.Status))
            .Select(item => new TrialQueueEntry(item.Run.TrialId, item.Run.Status, item.Run.StartedAt, item.Group,
                starts[item.Group.Length > 0 ? item.Group : item.Run.TrialId], item.Run.RunOrder, item.Run.RunNumber, item.Run.MemoryType))
            .ToArray();
    }

    private static string Name(TrialQueueEntry entry)
        => entry.GroupId.Length > 0 ? $"{entry.GroupId} ({entry.TrialId}, {entry.Status})" : $"{entry.TrialId} ({entry.Status})";
}

// The Trials page's open boxes are paths, an evaluation's run, then its pass, then its trial, each under the one before;
// a stand-in's paths move under the run that replaces it, so what the owner opened stays open and nothing else opens.
public static class AuthorOpenPaths
{
    public static bool IsUnder(string path, string root)
        => path == root || path.StartsWith(root + "/", StringComparison.Ordinal);

    public static IReadOnlyList<string> Moved(IEnumerable<string> open, string from, string to)
        => (open ?? []).Where(path => IsUnder(path, from)).Select(path => to + path[from.Length..]).ToArray();
}
