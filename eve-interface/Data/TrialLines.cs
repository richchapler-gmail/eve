using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace eve.Data;

// The Evaluations tab's Trials view: one line per trial in the list, and the selected trial as a headline over one card per step of its evaluation.
public static class TrialLines
{
    private const int ResponseCharacters = 80;

    // A trial still waiting to start says what it waits for, never how it was asked for, because "run from the Evaluations tab" under a queued trial reads as its state.
    public static string WhereItIs(TrialRow trial)
    {
        ArgumentNullException.ThrowIfNull(trial);
        if (trial.Status is not (TrialStatuses.Queued or TrialStatuses.Resumed))
            return trial.Reason;

        return trial.Reason.StartsWith("waiting for ", StringComparison.Ordinal) ? trial.Reason : "waiting its turn: it starts when nothing else is running";
    }

    // One trial as a row of the comparison: which Eve, what it was asked to remember with, what it answered to the last question, and what that cost.
    // Nothing is scored and nothing is marked; the answer is shown as it was said, for a person to judge.
    public static TrialComparison Compare(TrialRow trial, IReadOnlyList<TrialStepRow> rows, Func<DateTimeOffset, string> formatTime)
    {
        ArgumentNullException.ThrowIfNull(trial);
        var latest = TrialStepAttempts.Latest((rows ?? []).Where(row => row.TrialId == trial.TrialId));
        var evaluation = trial.TryReadEvaluation();

        var probe = latest.LastOrDefault(row => row.StepKind == EvaluationStepKind.Question && row.Response.Length > 0);
        string expected = probe is { ExpectedAnswer.Length: > 0 } ? probe.ExpectedAnswer
            : PlayedSteps.Of(evaluation).LastOrDefault(step => step.Kind == EvaluationStepKind.Question)?.ExpectedAnswer ?? string.Empty;

        // An unfinished trial shows its state, never its reason, because "run from the Evaluations tab" in the answer column reads as an answer.
        IReadOnlyList<TextSegment> answer = probe is null
            ? [new TextSegment(
                !TrialStatuses.IsFinished(trial.Status) ? trial.Status + "…"
                : trial.Status == TrialStatuses.Succeeded ? "no answer recorded"
                : Or(trial.Reason, trial.Status), false)]
            : [new TextSegment(probe.Response.ReplaceLineEndings(" ").Trim(), false)];

        string seconds = trial.EndedAt is { } ended ? $"{Math.Max(0, (ended - trial.StartedAt).TotalSeconds).ToString("0", CultureInfo.InvariantCulture)} s" : string.Empty;
        decimal spent = TrialStepAttempts.Spent(latest);
        decimal judged = JudgeSpent(latest);

        return new TrialComparison(
            trial,
            formatTime(trial.StartedAt),
            Or(trial.EveBuild, "unrecorded"),
            Or(trial.ModelFamily, Or(trial.Model, "none")),
            trial.MemoryType,
            answer,
            expected,
            seconds,
            spent > 0 ? "$" + spent.ToString("0.0000", CultureInfo.InvariantCulture) : string.Empty)
        {
            JudgeCost = judged > 0 ? "judge $" + judged.ToString("0.0000", CultureInfo.InvariantCulture) : string.Empty
        };
    }

    // The headings of the trials every Run plays, in the dissertation's words.
    public const string EphemeralHeading = EvaluationWords.EphemeralName;
    public const string PersistentHeading = EvaluationWords.PersistentName;

    // One row per run, newest first: when, which Eve and model, each trial's answer, time and cost, and what was expected.
    // A trial not started yet says so; when a trial ran more than once, its latestTrial is the one shown.
    public static IReadOnlyList<RunComparison> CompareGroups(
        IReadOnlyList<TrialRow> trials, IReadOnlyList<TrialStepRow> rows, Func<DateTimeOffset, string> formatTime)
        => (trials ?? [])
            .Where(trial => trial.RunId.Length > 0)
            .GroupBy(trial => trial.RunId, StringComparer.Ordinal)
            .Select(group =>
            {
                var first = group.OrderBy(trial => trial.StartedAt).First();

                TrialCell Arm(MemoryParameter memoryType, string heading)
                {
                    string word = EvaluationWords.MemoryType(memoryType);
                    var trial = group.Where(candidate => candidate.MemoryType == word).OrderBy(candidate => candidate.StartedAt).LastOrDefault();
                    if (trial is null)
                        return new TrialCell(heading, [new TextSegment("not started yet", false)], string.Empty, string.Empty, string.Empty);

                    var compared = Compare(trial, rows, formatTime);
                    if (compared.Answer.Count == 1 && !TrialStatuses.IsFinished(trial.Status) && trial.Status != TrialStatuses.Running && trial.Reason.StartsWith("waiting for ", StringComparison.Ordinal))
                        compared = compared with { Answer = [new TextSegment($"queued… {trial.Reason}", false)] };
                    return new TrialCell(heading, compared.Answer, compared.Seconds, compared.Cost, compared.Expected);
                }

                var cells = new[]
                {
                    Arm(MemoryParameter.None, EphemeralHeading),
                    Arm(MemoryParameter.Persistent, PersistentHeading)
                };

                return new RunComparison(
                    group.Key,
                    group.OrderBy(trial => trial.StartedAt).ToArray(),
                    first.StartedAt,
                    formatTime(first.StartedAt),
                    Or(first.EveBuild, "unrecorded"),
                    Or(first.ModelFamily, Or(first.Model, "none")),
                    cells[0],
                    cells[1],
                    cells.Select(cell => cell.Expected).FirstOrDefault(expected => expected.Length > 0) ?? string.Empty);
            })
            .OrderByDescending(group => group.StartedAt)
            .ToArray();

    // One trial's trial as the card and Compare read it: its answer as it was said, answered or where it is, a one-character mark, and its time and cost.
    public static TrialOutcome OutcomeOf(TrialRow trial, IReadOnlyList<TrialStepRow> rows, Func<DateTimeOffset, string> formatTime)
    {
        ArgumentNullException.ThrowIfNull(trial);
        var compared = Compare(trial, rows, formatTime);
        string timeAndCost = string.Join(" · ", new[] { compared.Seconds, compared.Cost, compared.JudgeCost }.Where(part => part.Length > 0));

        if (!TrialStatuses.IsFinished(trial.Status))
            return trial.Status == TrialStatuses.Running
                ? new TrialOutcome(compared.Answer, "running…", RunningMark, timeAndCost, compared.Expected)
                : new TrialOutcome(compared.Answer, "queued…", QueuedMark, timeAndCost, compared.Expected);

        var latest = TrialStepAttempts.Latest((rows ?? []).Where(row => row.TrialId == trial.TrialId));
        bool answered = latest.Any(row => row.StepKind == EvaluationStepKind.Question && row.Response.Length > 0);
        if (!answered)
            return trial.Status == TrialStatuses.Succeeded
                ? new TrialOutcome(compared.Answer, "no answer recorded", NoAnswerMark, timeAndCost, compared.Expected)
                : new TrialOutcome(compared.Answer, trial.Status, FailedMark, timeAndCost, compared.Expected);

        // Whether the answer is right is the owner's to judge by reading it; nothing scores a trial until scoring is
        // built.
        return new TrialOutcome(compared.Answer, "answered", AnsweredMark, timeAndCost, compared.Expected);
    }

    // The marks a trial's row shows per trial, in the order Ephemeral, Persistent.
    public const string AnsweredMark = "●";
    public const string NoAnswerMark = "○";
    public const string QueuedMark = "…";
    public const string RunningMark = "▸";
    public const string FailedMark = "!";

    // What judging a trial's answers cost, kept apart from what the answers cost.
    public static decimal JudgeSpent(IEnumerable<TrialStepRow> latest)
        => (latest ?? []).Select(row => ResponseJudge.FromStages(row)?.CostUsd ?? 0m).Sum();

    // One evaluation as its card on the Evaluations tab: when it last ran and each trial of its latest Run at a glance.
    public static EvaluationCardSummary CardSummary(
        Evaluation evaluation, IReadOnlyList<TrialRow> trials, IReadOnlyList<TrialStepRow> rows, Func<DateTimeOffset, string> formatTime, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        var evaluationTrials = (trials ?? []).Where(trial => trial.EvaluationId == evaluation.Id).ToArray();
        var latestGroup = CompareGroups(evaluationTrials, rows, formatTime).FirstOrDefault();
        var latestTrial = evaluationTrials.OrderBy(trial => trial.StartedAt).LastOrDefault();

        // When leads the trials' line, so the results under it are read against the time they were made.
        string lastTrial = latestTrial is null ? "never" : formatTime(latestTrial.StartedAt);

        EvaluationCardTrial Arm(MemoryParameter memoryType, string heading)
        {
            string word = EvaluationWords.MemoryType(memoryType);
            var trial = latestGroup?.Trials.Where(candidate => candidate.MemoryType == word).OrderBy(candidate => candidate.StartedAt).LastOrDefault();
            if (trial is null)
                return new EvaluationCardTrial(heading, "not run yet", string.Empty) { Name = EvaluationWords.MemoryName(memoryType) };

            var outcome = OutcomeOf(trial, rows, formatTime);
            return new EvaluationCardTrial(heading, outcome.Verdict, outcome.TimeAndCost) { Name = EvaluationWords.MemoryName(memoryType), Status = trial.Status, StartedAt = trial.StartedAt, EndedAt = trial.EndedAt };
        }

        // The trial doing something now: the running one, else the one that will run next.
        var current = evaluationTrials.Where(trial => trial.Status == TrialStatuses.Running).OrderBy(trial => trial.StartedAt).LastOrDefault()
            ?? evaluationTrials.Where(trial => !TrialStatuses.IsFinished(trial.Status)).OrderBy(trial => trial.StartedAt).FirstOrDefault();

        // The card is narrow, so it shows the short forms with the full name on hover.
        return new EvaluationCardSummary(
            lastTrial,
            Arm(MemoryParameter.None, EvaluationWords.EphemeralShortName),
            Arm(MemoryParameter.Persistent, EvaluationWords.PersistentShortName),
            evaluationTrials.Any(trial => !TrialStatuses.IsFinished(trial.Status)))
        {
            Doing = current is null ? string.Empty : Doing(current, rows ?? [], now ?? DateTimeOffset.UtcNow),
            Build = latestTrial is null ? string.Empty : $"Build: {Or(latestTrial.EveBuild, "unrecorded")}"
        };
    }

    // What an unfinished trial is doing right now, in one line for its card's status box: what it waits for while queued, and while running,
    // which step it is on and what that step does, read from the evaluation the trial plays, and for how long.
    public static string Doing(TrialRow trial, IReadOnlyList<TrialStepRow> rows, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(trial);
        if (TrialStatuses.IsFinished(trial.Status))
            return string.Empty;

        string arm = MemoryShortName(trial.MemoryType);
        if (trial.Status != TrialStatuses.Running)
            return $"{arm}: {QueuedInWords(trial)}";

        var steps = PlayedSteps.Of(trial.TryReadEvaluation());
        string of = steps.Count > 0 ? $" of {steps.Count.ToString(CultureInfo.InvariantCulture)}" : string.Empty;
        string What(int number) => number >= 1 && number <= steps.Count ? StepInWords(steps[number - 1]) : "a step";
        string Step(int number) => $"step {number.ToString(CultureInfo.InvariantCulture)}{of}";

        var latest = (rows ?? []).Where(row => row.TrialId == trial.TrialId).OrderBy(row => row.StepNumber).ThenBy(row => row.Attempt).LastOrDefault();
        if (latest is null)
            return $"{arm}: starting {Step(1)}, {What(1)}";

        int at = latest.StepNumber;
        if (latest.Status == TrialStepStatuses.Started)
            return $"{arm}: {Step(at)}, {What(at)} · {Math.Max(0, (int)(now - latest.StartedAt).TotalSeconds).ToString(CultureInfo.InvariantCulture)} s";

        if (latest.Status == TrialStepStatuses.Failed)
            return $"{arm}: {Step(at)} failed ({What(at)}); trying it again";

        return steps.Count > 0 && at >= steps.Count
            ? $"{arm}: every step done, finishing"
            : $"{arm}: {Step(at)} done ({What(at)}); next, {What(at + 1)}";
    }

    // What a step does, said as it happens: the words a prompt or a question says, or what the step waits for or changes.
    public static string StepInWords(EvaluationStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        string text = Abbreviate(step.Text ?? string.Empty);
        return step.Kind switch
        {
            EvaluationStepKind.Prompt => text.Length > 0 ? $"saying \"{text}\"" : "saying something",
            EvaluationStepKind.Question => text.Length > 0 ? $"asking \"{text}\"" : "asking something",
            EvaluationStepKind.Purge => "emptying memory",
            EvaluationStepKind.LoadHistory => "loading the question's history",
            EvaluationStepKind.Judge => "judging the answer",
            EvaluationStepKind.WaitUntilRecorded => "waiting for the last turn to be recorded",
            EvaluationStepKind.NewSession => "starting a new session",
            EvaluationStepKind.NewConversation => "starting a new conversation",
            EvaluationStepKind.Wait => step.Minutes is { } minutes ? $"waiting {minutes.ToString(CultureInfo.InvariantCulture)} minute(s)" : "waiting",
            EvaluationStepKind.SwitchChannel => step.Channel is { } channel ? $"switching to the {channel.ToString().ToLowerInvariant()} channel" : "switching channel",
            _ => EvaluationWords.StepKind(step.Kind).ToLowerInvariant()
        };
    }

    // The card's short trial name; a trial that is not one of the trials keeps its own word.
    public static string MemoryShortName(string memoryType)
        => EvaluationWords.MemoryTypeFromWord(memoryType) is { } known ? EvaluationWords.MemoryShortName(known) : memoryType;

    // A queued trial's wait without the trial ids the record carries, which mean nothing on a card.
    private static string QueuedInWords(TrialRow trial)
    {
        string where = WhereItIs(trial);
        return where.StartsWith("waiting for cg-", StringComparison.Ordinal) || where.StartsWith("waiting for tr-", StringComparison.Ordinal)
            ? "waiting for the trial ahead of it to finish"
            : where;
    }

    // The wait between a question's loaded history and its question, drawn between them as a step: how long the question's own wait and
    // pause took, or, before they have played, what they will do.
    // When the trial asked its nth question, its Question step's start, or null before it played: the moment recall read memory for it.
    public static DateTimeOffset? QuestionAskedAt(IEnumerable<TrialStepRow> rows, int questionNumber)
    {
        var questions = TrialStepAttempts.Latest(rows ?? []).OrderBy(row => row.StepNumber).Where(row => row.StepKind == EvaluationStepKind.Question).ToArray();
        return questionNumber >= 1 && questionNumber <= questions.Length ? questions[questionNumber - 1].StartedAt : null;
    }

    public static string WaitLine(IEnumerable<TrialStepRow> rows, int questionNumber, int? pauseSeconds = null)
    {
        var waits = TrialStepAttempts.Latest(rows ?? []).OrderBy(row => row.StepNumber).Where(row => row.StepKind == EvaluationStepKind.WaitUntilRecorded).ToArray();
        string name = EvaluationWords.StepKind(EvaluationStepKind.WaitUntilRecorded);
        if (questionNumber < 1 || questionNumber > waits.Length)
            return $"{name}: the question waits until the loaded history is in memory"
                + (pauseSeconds is > 0 ? $", then pauses {pauseSeconds.Value.ToString(CultureInfo.InvariantCulture)} s" : string.Empty);
        var wait = waits[questionNumber - 1];
        string line = wait.EndedAt is { } ended
            ? $"{name}: {Math.Max(0, (ended - wait.StartedAt).TotalSeconds).ToString("0.0", CultureInfo.InvariantCulture)} s until the loaded history was in memory"
            : $"{name}: {wait.Status}";
        // The pause, where the evaluation has one: the Wait played after the question's Wait until recorded and before its question.
        var pause = TrialStepAttempts.Latest(rows ?? []).OrderBy(row => row.StepNumber)
            .FirstOrDefault(row => row.StepKind == EvaluationStepKind.Wait && row.StepNumber == wait.StepNumber + 1);
        if (pause is not null)
            line += pause.EndedAt is { } paused
                ? $"; then paused {Math.Max(0, (paused - pause.StartedAt).TotalSeconds).ToString("0", CultureInfo.InvariantCulture)} s"
                : $"; then pausing, {pause.Status}";
        return line;
    }

    // A trial's steps on one line in the order played, each with how long it took, so the history plainly loads and waits before the question;
    // a step that had nothing to do reads skipped rather than 0.0 s, so a zero is never taken for a wait that held.
    public static string StepsLine(IEnumerable<TrialStepRow> rows)
        => string.Join(" · ", TrialStepAttempts.Latest(rows ?? []).OrderBy(row => row.StepNumber).Select(row =>
            (row.StepKind is { } kind ? EvaluationWords.StepKind(kind) : Or(row.Kind, "step"))
            + (SkippedNote(row) is not null ? " skipped"
                : row.EndedAt is { } ended ? " " + Math.Max(0, (ended - row.StartedAt).TotalSeconds).ToString("0.0", CultureInfo.InvariantCulture) + " s" : " " + row.Status)));

    // Why a step did nothing, from the note a step writes when it had nothing to do; null for a step that did its work.
    public static string? SkippedNote(TrialStepRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.StagesJson.Length == 0)
            return null;
        try
        {
            return System.Text.Json.Nodes.JsonNode.Parse(row.StagesJson) is System.Text.Json.Nodes.JsonObject stages && stages["note"] is System.Text.Json.Nodes.JsonValue note && note.TryGetValue(out string? text) && text.Length > 0
                ? text
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string Abbreviate(string text)
    {
        string flat = text.ReplaceLineEndings(" ").Trim();
        return flat.Length <= ResponseCharacters ? flat : flat[..ResponseCharacters] + "…";
    }

    private static string Short(string value)
        => string.IsNullOrEmpty(value) ? "none" : value.Length <= 12 ? value : value[..12];

    private static string Or(string value, string otherwise)
        => string.IsNullOrWhiteSpace(value) ? otherwise : value;
}

// A piece of text and whether it is marked; nothing marks text until scoring is built, so every piece is plain.
public sealed record TextSegment(string Text, bool Marked);

// One trial as a row of the Trials comparison.
public sealed record TrialComparison(
    TrialRow Run,
    string When,
    string Build,
    string Model,
    string Memory,
    IReadOnlyList<TextSegment> Answer,
    string Expected,
    string Seconds,
    string Cost)
{
    // What judging this trial's answers cost, "judge $0.0040", empty when nothing was judged; never part of Cost.
    public string JudgeCost { get; init; } = string.Empty;
}

// One trial of a run: its question answer as it was said, its time and its cost.
public sealed record TrialCell(string Heading, IReadOnlyList<TextSegment> Answer, string Seconds, string Cost, string Expected)
{
    public string TimeAndCost => string.Join(" · ", new[] { Seconds, Cost }.Where(part => part.Length > 0));
}

// One Run as a row: the dissertation trials side by side, in the order they were played.
public sealed record RunComparison(
    string GroupId,
    IReadOnlyList<TrialRow> Trials,
    DateTimeOffset StartedAt,
    string When,
    string Build,
    string Model,
    TrialCell Ephemeral,
    TrialCell Persistent,
    string Expected);

// One trial of an evaluation's latest Run on its card: whether it answered, or where the trial is, and its time and cost.
// Heading is the short form the card has room for; Name is the full name its hover shows.
public sealed record EvaluationCardTrial(string Heading, string Verdict, string TimeAndCost)
{
    public string Name { get; init; } = Heading;

    // The latest row's status of this trial in the evaluation's latest run, empty when it has not run; Trials draws its badge from it.
    public string Status { get; init; } = string.Empty;

    // When the trial was queued and when it ended, for the time and run time beside its badge; null when it has not run or not ended.
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
}

// What an evaluation's card shows about its trials: when it last ran and on which build, the trials of its latest Run, and whether any trial is still on its way.
public sealed record EvaluationCardSummary(
    string LastTrial,
    EvaluationCardTrial Ephemeral,
    EvaluationCardTrial Persistent,
    bool AnyUnfinished)
{
    // What the trial on its way is doing now, empty when nothing is; the card's status box shows it in place of a bare spinner.
    public string Doing { get; init; } = string.Empty;

    // "Build: 1.2026.1023.1823" for the latestTrial, empty when the evaluation has never run.
    public string Build { get; init; } = string.Empty;
}


// One trial's trial read for the card and Compare.
public sealed record TrialOutcome(IReadOnlyList<TextSegment> Answer, string Verdict, string Mark, string TimeAndCost, string Expected);
