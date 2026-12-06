using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace eve.Data;

// What a trial does next, decided from the evaluation snapshot and every step row so far and nothing else.
// Every flow rule lives here, so a new flow extends this and the evaluation, never the pipeline: eve-documentation/DECISIONS.md#decision-a-test-run-is-a-data-factory-job-advancing-one-step-at-a-time
public static class DecideNextEvaluationStep
{
    public static NextEvaluationStep From(
        Evaluation evaluation,
        IReadOnlyList<TrialStepRow> rows,
        DateTimeOffset startedAt,
        DateTimeOffset? resumedAt,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(evaluation);

        var latest = TrialStepAttempts.Latest(rows ?? []);
        var steps = PlayedSteps.Of(evaluation);

        NextEvaluationStep? next = null;

        for (int index = 0; index < steps.Count && next is null; index++)
        {
            int number = index + 1;
            var step = steps[index];
            var attempts = latest.Where(row => row.StepNumber == number).ToArray();

            if (attempts.Any(row => TrialStepStatuses.IsDone(row.Status)))
                continue;

            if (attempts.Length == 0)
            {
                next = NextEvaluationStep.Run(number, 1, step);
                continue;
            }

            var last = attempts[^1];
            bool sinceResume = resumedAt is not { } resumed || last.RecordedAt >= resumed;

            if (last.Status == TrialStepStatuses.Started)
            {
                // A wait, a purge waiting for the last turn to be recorded, and a history loaded a slice per call carry on across calls; any other step left started was abandoned, so it runs again.
                next = (step.Kind is EvaluationStepKind.Wait or EvaluationStepKind.WaitUntilRecorded or EvaluationStepKind.Purge or EvaluationStepKind.LoadHistory) && sinceResume
                    ? NextEvaluationStep.Continue(number, last.Attempt, step, last)
                    : NextEvaluationStep.Run(number, last.Attempt + 1, step);
                continue;
            }

            // A failure before the latest resume is retried; one since it ends the trial, and Resume is how a person asks again.
            next = sinceResume
                ? NextEvaluationStep.Finish(TrialStatuses.Failed, $"step {number} ({EvaluationWords.StepKind(step.Kind)}) failed: {Said(last.Error)}")
                : NextEvaluationStep.Run(number, last.Attempt + 1, step);
        }

        if (next is null)
            return NextEvaluationStep.Finish(TrialStatuses.Succeeded, $"all {steps.Count} step(s) succeeded");

        if (next.Action == TrialAction.Finish)
            return next;

        if (evaluation.CostCapUsd is decimal costCap && TrialStepAttempts.Spent(latest) >= costCap)
            return NextEvaluationStep.Finish(TrialStatuses.StoppedCap,
                $"the cost cap of ${Money(costCap)} was reached: ${Money(TrialStepAttempts.Spent(latest))} spent before step {next.StepNumber}");

        // The clock restarts at a resume, so a trial stopped by its time cap can be resumed.
        var clockStart = resumedAt is { } since && since > startedAt ? since : startedAt;
        if (evaluation.TimeCapMinutes is int minutes && now - clockStart >= TimeSpan.FromMinutes(minutes))
            return NextEvaluationStep.Finish(TrialStatuses.StoppedCap,
                $"the time cap of {minutes} minute(s) was reached before step {next.StepNumber}");

        return next;
    }

    private static string Said(string error) => string.IsNullOrWhiteSpace(error) ? "no error was recorded" : error.Trim();

    private static string Money(decimal value) => value.ToString("0.0000", CultureInfo.InvariantCulture);
}

public enum TrialAction
{
    // Start an attempt of a step.
    Run,

    // Look again at a wait that is already under way.
    Continue,

    // End the trial with a status.
    Finish
}

public sealed record NextEvaluationStep(TrialAction Action, int StepNumber, int Attempt, EvaluationStep? Step, TrialStepRow? InProgress, string Status, string Reason)
{
    public static NextEvaluationStep Run(int number, int attempt, EvaluationStep step)
        => new(TrialAction.Run, number, attempt, step, null, string.Empty, string.Empty);

    public static NextEvaluationStep Continue(int number, int attempt, EvaluationStep step, TrialStepRow inProgress)
        => new(TrialAction.Continue, number, attempt, step, inProgress, string.Empty, string.Empty);

    public static NextEvaluationStep Finish(string status, string reason)
        => new(TrialAction.Finish, 0, 0, null, null, status, reason);
}

// The conversation, session and last turn the trial is in, read from the rows of steps that succeeded.
public sealed record TrialContext(string? ConversationId, string? SessionId, IReadOnlyList<(int StepNumber, string TurnId)> Turns)
{
    public static TrialContext From(IReadOnlyList<TrialStepRow> rows)
    {
        var done = TrialStepAttempts.Latest(rows ?? [])
            .Where(row => TrialStepStatuses.IsDone(row.Status))
            .ToArray();

        string? conversation = done.LastOrDefault(row => row.ConversationId.Length > 0)?.ConversationId;
        string? session = done.LastOrDefault(row => row.SessionId.Length > 0)?.SessionId;
        var turns = done.Where(row => row.TurnId.Length > 0).Select(row => (row.StepNumber, row.TurnId)).ToArray();

        return new TrialContext(conversation, session, turns);
    }

    // The turn a Wait until recorded at this step waits for: the last one said before it.
    public string? LastTurnBefore(int stepNumber)
        => Turns.Where(turn => turn.StepNumber < stepNumber).Select(turn => turn.TurnId).LastOrDefault();
}
