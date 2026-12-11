using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// A run read back for Trials: the trials one Run press queued, its status and duration, and each question with every trial's answer beside the expected one.
// A run is the trials one Run press queued, grouped by Detail.runId; a trial queued on its own is a run of one.
public static class RunTable
{
    public static IReadOnlyList<RunSummary> Group(IEnumerable<TrialRow> trials, DateTimeOffset now)
        => (trials ?? [])
            .GroupBy(trial => trial.RunId.Length > 0 ? trial.RunId : trial.TrialId, StringComparer.Ordinal)
            .Select(group => Summarize(group.Key, group, now))
            .OrderByDescending(run => run.StartedAt)
            .ToArray();

    // One row per question the run asked, in the order the first trial asked them; each trial's answer sits in TrialRequests' memory order.
    // Given the evaluation's own order, each question is numbered by its place there, so a run that left a contested question out still lines up.
    public static IReadOnlyList<RunQuestion> Questions(RunSummary run, IEnumerable<TrialStepRow> steps, IReadOnlyList<string>? order = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        // TrialStepAttempts.Latest keys on step and attempt alone, so each trial's rows go through it on their own.
        var latest = (steps ?? [])
            .GroupBy(step => step.TrialId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => LastAttempts(TrialStepAttempts.Latest(group).Where(step => step.StepKind == EvaluationStepKind.Question)),
                StringComparer.Ordinal);

        // Each trial's judgments by question id, the last attempt's; a question with a Judge step not yet run says so.
        var judgments = (steps ?? [])
            .GroupBy(step => step.TrialId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => TrialStepAttempts.Latest(group)
                    .Where(step => step.StepKind == EvaluationStepKind.Judge)
                    .Select(step => (Row: step, Judgment: ResponseJudge.FromStages(step)))
                    .GroupBy(item => item.Judgment?.QuestionId ?? string.Empty, StringComparer.Ordinal)
                    .ToDictionary(item => item.Key, item => item.Last(), StringComparer.Ordinal),
                StringComparer.Ordinal);

        var questions = new List<RunQuestion>();
        var indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var trial in run.Trials)
        {
            int ordinal = 0;
            foreach (var step in latest.TryGetValue(trial.TrialId, out var asked) ? asked : [])
            {
                ordinal++;
                var benchmark = Benchmark(step.StagesJson);
                string questionId = Text(benchmark, "questionId");
                string key = questionId.Length > 0 ? questionId : "#" + ordinal;
                if (!indexOf.TryGetValue(key, out int index))
                {
                    index = questions.Count;
                    indexOf[key] = index;
                    questions.Add(new RunQuestion(index + 1, questionId, Text(benchmark, "questionType"), step.Prompt, step.ExpectedAnswer, []));
                }

                var question = questions[index];
                var answer = new RunAnswer(trial.TrialId, MemoryLabel(trial.MemoryType), step.Status, step.Response, Seconds(step.StartedAt, step.EndedAt), step.CostUsd, step.Error)
                {
                    PackedPrompt = step.PackedPrompt,
                    TurnId = step.TurnId,
                    RecallJson = RecallOf(step.StagesJson),
                    EnrichError = EnrichErrorOf(step.StagesJson)
                };
                // Every answer shows a score line: its judgment, Judging… while the judge runs, or Unscored with the reason on hover.
                answer = questionId.Length > 0 && judgments.TryGetValue(trial.TrialId, out var judged) && judged.TryGetValue(questionId, out var found)
                    ? found.Judgment is { } judgment
                        ? answer with
                        {
                            Judgment = ResponseJudge.Summary(judgment),
                            JudgmentDetail = ResponseJudge.Reasons(judgment),
                            Composite = judgment.Scores is { } scores ? ResponseJudge.Composite(scores) : null,
                            Criteria = judgment.Scores?.Scores ?? [],
                            BenchmarkPassed = judgment.Scores?.Verdict,
                            BenchmarkJudge = judgment.BenchmarkJudge,
                            StrictPassed = judgment.Scores?.Strict,
                            Partial = judgment.Scores?.Partial,
                            JudgeCostUsd = judgment.CostUsd
                        }
                        : found.Row.Status == TrialStepStatuses.Started
                            ? answer with { Judgment = "Judging…" }
                            : answer with { Judgment = ResponseJudge.Unscored, JudgmentDetail = "Not judged: " + (found.Row.Error.Length > 0 ? found.Row.Error : found.Row.Status) }
                    : answer with { Judgment = ResponseJudge.Unscored, JudgmentDetail = "Not judged yet" };
                questions[index] = question with
                {
                    Prompt = question.Prompt.Length > 0 ? question.Prompt : step.Prompt,
                    ExpectedAnswer = question.ExpectedAnswer.Length > 0 ? question.ExpectedAnswer : step.ExpectedAnswer,
                    Answers = [.. question.Answers, answer]
                };
            }
        }

        if (order is { Count: > 0 })
            return questions
                .Select(question => order.ToList().IndexOf(question.QuestionId) is int place and >= 0 ? question with { Number = place + 1 } : question)
                .OrderBy(question => question.Number)
                .ToArray();
        return questions;
    }

    // A run is running while any trial still plays or waits, failed if any trial failed, stopped if any hit its cap, otherwise succeeded.
    public static string StatusOf(IReadOnlyList<TrialRow> trials)
    {
        if (trials.Any(trial => trial.Status == TrialStatuses.Running))
            return TrialStatuses.Running;
        if (trials.Any(trial => trial.Status is TrialStatuses.Queued or TrialStatuses.Resumed))
            return TrialStatuses.Queued;
        if (trials.Any(trial => trial.Status == TrialStatuses.Failed))
            return TrialStatuses.Failed;
        if (trials.Any(trial => trial.Status == TrialStatuses.StoppedCap))
            return TrialStatuses.StoppedCap;
        return TrialStatuses.Succeeded;
    }

    public static string MemoryLabel(string storedWord)
        => EvaluationWords.MemoryTypeFromWord(storedWord) is { } memoryType ? EvaluationWords.MemoryShortName(memoryType) : storedWord;

    // Data Factory's Monitor writes a duration as h:mm:ss, so History does too.
    public static string FormatDuration(TimeSpan duration)
    {
        var whole = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(duration.TotalSeconds)));
        return $"{(int)whole.TotalHours}:{whole.Minutes:00}:{whole.Seconds:00}";
    }

    // "42s", "8m23s" or "26h07m", the short form a badge has room for.
    public static string ClockDuration(TimeSpan duration)
    {
        var whole = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(duration.TotalSeconds)));
        return whole.TotalHours >= 1 ? $"{(int)whole.TotalHours}:{whole.Minutes:00}:{whole.Seconds:00}" : $"{(int)whole.TotalMinutes}:{whole.Seconds:00}";
    }

    // A timed badge, "RUNNING: 8:23".
    public static string TimedBadgeText(string word, TimeSpan elapsed)
        => elapsed > TimeSpan.Zero ? $"{word}: {ClockDuration(elapsed)}" : word;

    private static RunSummary Summarize(string runId, IEnumerable<TrialRow> group, DateTimeOffset now)
    {
        var order = TrialRequests.MemoryParameters.Select(EvaluationWords.MemoryType).ToList();
        var trials = group
            .OrderBy(trial => order.IndexOf(trial.MemoryType) is var index and >= 0 ? index : int.MaxValue)
            .ThenBy(trial => trial.StartedAt)
            .ToArray();

        var startedAt = trials.Min(trial => trial.StartedAt);
        string status = StatusOf(trials);
        DateTimeOffset? endedAt = TrialStatuses.IsFinished(status) && trials.All(trial => trial.EndedAt is not null)
            ? trials.Max(trial => trial.EndedAt!.Value)
            : null;

        var evaluation = trials[0].TryReadEvaluation();
        string name = evaluation?.Name is { Length: > 0 } saved ? saved : trials[0].EvaluationId;
        int questions = PlayedSteps.QuestionCount(evaluation);

        return new RunSummary(runId, name, trials[0].EvaluationId, trials[0].StartedBy, startedAt, endedAt, (endedAt ?? now) - startedAt, status, questions, trials);
    }

    // How long a run has played: from its first step, not from when it was queued, to its end or now. A run that has not taken a step reads its
    // queued time.
    public static TimeSpan PlayingElapsed(RunSummary run, IEnumerable<TrialStepRow>? steps, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(run);
        // Only this run's trials count, since the steps read for an evaluation hold every run's.
        var trialIds = run.Trials.Select(trial => trial.TrialId).ToHashSet(StringComparer.Ordinal);
        var started = (steps ?? []).Where(step => step.StartedAt != default && trialIds.Contains(step.TrialId)).Select(step => step.StartedAt).DefaultIfEmpty(run.StartedAt).Min();
        var ended = run.EndedAt ?? now;
        return ended > started ? ended - started : TimeSpan.Zero;
    }

    // What each unfinished trial of a run is doing, one part each, "Persistent: asking conv-41_q026, step 4, elapsed 0:12s", from its latest step.
    public static IReadOnlyList<string> PlayingLines(RunSummary run, IReadOnlyDictionary<string, TrialStepRow[]>? stepsByTrial, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(run);
        var lines = new List<string>();
        foreach (var trial in run.Trials.Where(trial => !TrialStatuses.IsFinished(trial.Status)))
        {
            var latest = stepsByTrial is not null && stepsByTrial.TryGetValue(trial.TrialId, out var rows) ? TrialStepAttempts.Latest(rows).LastOrDefault() : null;
            lines.Add($"{MemoryLabel(trial.MemoryType)}: {StepLine(latest, now)}");
        }
        return lines;
    }

    // Every step of a playing run's trials, oldest first, for the run's StepsBox, which shows the newest on top.
    public static IReadOnlyList<string> StepLines(RunSummary run, IReadOnlyDictionary<string, TrialStepRow[]>? stepsByTrial, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (stepsByTrial is null)
            return [];
        return run.Trials
            .SelectMany(trial => stepsByTrial.TryGetValue(trial.TrialId, out var rows)
                ? TrialStepAttempts.Latest(rows).Select(step => (Step: step, Line: $"{MemoryLabel(trial.MemoryType)}: {StepLine(step, now)}"))
                : Enumerable.Empty<(TrialStepRow Step, string Line)>())
            .OrderBy(each => each.Step.StartedAt)
            .Select(each => each.Line)
            .ToArray();
    }

    // One step in words with how long it has gone on, by the status rules; a finished step says how long the next has been waited for.
    public static string StepLine(TrialStepRow? step, DateTimeOffset now)
    {
        if (step is null)
            return "waiting to start";
        string questionId = Text(Benchmark(step.StagesJson), "questionId");
        string about = questionId.Length > 0 ? " " + questionId : string.Empty;
        string doing = step.StepKind switch
        {
            EvaluationStepKind.Question => "asking" + about,
            EvaluationStepKind.Wait => "pausing",
            EvaluationStepKind.WaitUntilRecorded => "waiting for the turn to be recorded",
            EvaluationStepKind.LoadHistory => "loading history",
            EvaluationStepKind.Judge => "judging" + about,
            _ => step.Kind,
        };
        string number = string.Create(CultureInfo.InvariantCulture, $"step {step.StepNumber}");
        if (step.EndedAt is not { } ended)
            return $"{doing}, {number}, elapsed {Elapsed(now - step.StartedAt)}";
        if (step.Error.Length > 0)
            return $"{doing} failed, {number}, {step.Error.Replace(":", ",", StringComparison.Ordinal).TrimEnd('.')}";
        return $"{doing} done, {number}, next waited for {Elapsed(now - ended)}";
    }

    // "2:56s", minutes and seconds as the status rules write time taken.
    private static string Elapsed(TimeSpan duration)
    {
        var whole = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(duration.TotalSeconds)));
        return string.Create(CultureInfo.InvariantCulture, $"{(int)whole.TotalMinutes}:{whole.Seconds:00}s");
    }

    // A retried question keeps only its last attempt, so each question is answered once per trial.
    private static IReadOnlyList<TrialStepRow> LastAttempts(IEnumerable<TrialStepRow> rows)
        => rows.GroupBy(step => step.StepNumber).Select(group => group.OrderBy(step => step.Attempt).Last()).OrderBy(step => step.StepNumber).ToArray();

    private static double? Seconds(DateTimeOffset startedAt, DateTimeOffset? endedAt)
        => endedAt is { } ended && startedAt != default ? Math.Max(0, (ended - startedAt).TotalSeconds) : null;

    private static JsonObject? Benchmark(string stagesJson)
    {
        if (string.IsNullOrWhiteSpace(stagesJson))
            return null;

        try
        {
            return (JsonNode.Parse(stagesJson) as JsonObject)?["benchmark"] as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // How Enrich ranked the question's recall, as the question step kept it, or empty for a step that kept none.
    // Why Enrich packed nothing, "query transcripts: query_transcript failed: …", empty when it ran or was skipped.
    public static string EnrichErrorOf(string stagesJson)
    {
        if (string.IsNullOrWhiteSpace(stagesJson))
            return string.Empty;
        try
        {
            var enrich = JsonNode.Parse(stagesJson)?["turn"]?["enrich"] as JsonObject;
            string error = enrich?["error"] is JsonValue value && value.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;
            string step = enrich?["failedStep"] is JsonValue stepValue && stepValue.TryGetValue(out string? named) ? named ?? string.Empty : string.Empty;
            return error.Length == 0 ? string.Empty : step.Length > 0 ? $"{step}: {error}" : error;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    public static string RecallOf(string stagesJson)
    {
        if (string.IsNullOrWhiteSpace(stagesJson))
            return string.Empty;
        try
        {
            return (JsonNode.Parse(stagesJson)?["turn"]?["enrich"]?["recall"] as JsonObject)?.ToJsonString() ?? string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static string Text(JsonObject? owner, string name)
        => owner?[name] is JsonValue value && value.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;
}

// One run: what ran, who started it, when, for how long, and how it ended.
public sealed record RunSummary(
    string RunId,
    string EvaluationName,
    string EvaluationId,
    string StartedBy,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    TimeSpan Duration,
    string Status,
    int QuestionsPerTrial,
    IReadOnlyList<TrialRow> Trials);

// One question of a run, with the answer each of its trials gave.
public sealed record RunQuestion(
    int Number,
    string QuestionId,
    string QuestionType,
    string Prompt,
    string ExpectedAnswer,
    IReadOnlyList<RunAnswer> Answers);

// One trial's answer to one question.
public sealed record RunAnswer(
    string TrialId,
    string MemoryLabel,
    string Status,
    string Response,
    double? Seconds,
    decimal? CostUsd,
    string Error)
{
    // The judge's line for this answer, "Score 8.3/10 · accuracy 3 · … · LoCoMo's judge yes · strict no", or Unscored; and each criterion's reason, or why it is unscored.
    public string Judgment { get; init; } = string.Empty;
    public string JudgmentDetail { get; init; } = string.Empty;
    // The judge's raw points, null while unscored, so a trial's score is the mean of its scored answers.
    public int? Composite { get; init; }
    // Each criterion's score and the judge's reason for it, the benchmark's own yes or no, and what judging cost, for the answer's score table.
    public IReadOnlyList<CriterionScore> Criteria { get; init; } = [];
    public bool? BenchmarkPassed { get; init; }
    // Whose judge gave BenchmarkPassed, and Eve's strict check beside it, null for an answer judged before the strict check existed.
    public string BenchmarkJudge { get; init; } = ResponseJudge.LongMemEvalJudge;
    public bool? StrictPassed { get; init; }
    // The share of the expected answer given, null for an answer judged before Partial Credit was asked.
    public PartialCredit? Partial { get; init; }
    public decimal? JudgeCostUsd { get; init; }
    // What recall packed for the question, so a run's report keeps what Eve was given beside what she answered.
    public string PackedPrompt { get; init; } = string.Empty;

    // The question's own turn, left out of its history when token reduction counts what full context would have sent.
    public string TurnId { get; init; } = string.Empty;

    // How recall ranked the turns, so Conversation can show each turn's score; empty for a run recorded before trials kept it.
    public string RecallJson { get; init; } = string.Empty;

    // Why Enrich packed nothing, so Run says so rather than "0 turns packed".
    public string EnrichError { get; init; } = string.Empty;
}

// The turns a run's Enrich packed, in its order, and the recall it read, the Eve weight included.
public sealed record RecordedRecall(IReadOnlyList<string> PackedTurnIds, RecallOverrides Recall, double? EveWeight);

// One loaded turn's part in a run's recall: its score in words, and whether it was packed, and packed only as the Turn Before another.
public sealed record TurnScore(string Score, bool Packed, bool TurnBefore)
{
    // How RankTurns ranked a packed turn, null for a turn before or for a run recorded before RankTurns returned it.
    public PackRanking? Ranking { get; init; }

    // Each speaker's facts as recall held them, so Run shows the lane a summary hit came from.
    public string PromptSummary { get; init; } = string.Empty;
    public string ResponseSummary { get; init; } = string.Empty;

    // What on the recall list packed it, "Word Score 0.6400 by dogs 1" or "prompt 0.5800", as recall kept it.
    public string Reason { get; init; } = string.Empty;

    // The score the recall list packed it by, as recall kept it; null for a turn before or one recorded before the list.
    public double? ListScore { get; init; }

    // A benchmark turn is recorded a second after the one before it in its session: LongMemEvalExchange.Time.
    public static DateTimeOffset TimeOf(DateTimeOffset sessionAt, int exchangeNumber) => sessionAt.AddSeconds(exchangeNumber - 1);

    // Every turn recall scored, by the time it was recorded at: the closest by meaning with their similarity, then what was packed and why.
    public static IReadOnlyDictionary<DateTimeOffset, TurnScore> Read(string? recallJson)
    {
        var scores = new Dictionary<DateTimeOffset, TurnScore>();
        if (Recall(recallJson) is not { } recall)
            return scores;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        static DateTimeOffset? At(string text) => DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at.ToUniversalTime() : null;
        foreach (var candidate in recall.SimilarCandidates)
            if (At(candidate.DateTime) is { } at)
                scores[at] = new TurnScore(candidate.Similarity.ToString("0.000", culture), false, false);
        foreach (var packed in recall.PackedTurns)
        {
            if (At(packed.DateTime) is not { } at)
                continue;
            bool turnBefore = PrecedingPairs.IsPreceding(packed.Reason);
            // A turn packed in its own right and also as the turn before another keeps its own score and reads as packed.
            if (turnBefore && scores.TryGetValue(at, out var held) && held.Packed && !held.TurnBefore)
                continue;
            string score = WordSumText(packed) ?? (packed.Score.Length > 0 ? packed.Score : scores.TryGetValue(at, out var seen) ? seen.Score : string.Empty);
            scores[at] = new TurnScore(score, true, turnBefore);
        }
        return scores;
    }

    // What a run's Enrich packed and the recall it packed with, so enrich_prompt's page can ask the question again as it was asked; null when none was kept.
    public static RecordedRecall? Recorded(string? recallJson)
        => Recall(recallJson) is { } recall
            ? new RecordedRecall(recall.PackedTurns.Select(packed => packed.TurnId).ToArray(),
                new RecallOverrides(recall.SimilarityThreshold, recall.PackedTurnCap, recall.EveWeight), recall.EveWeight)
            : null;

    // The closest turns RankTurns did not pack, best first, each with how it ranked, so Run can show why a turn was left out.
    public static IReadOnlyList<(maas.Providers.PackedTurn Turn, PackRanking? Ranking)> CutInOrder(string? recallJson)
    {
        if (Recall(recallJson) is not { } recall)
            return [];
        double bar = recall.SimilarityThreshold ?? RecallSimilarity.Default;
        return recall.CutTurns.Select(turn => (turn, PackRanking.Of(turn, bar))).ToArray();
    }

    // Each packed turn's score in the order the packed prompt holds them, so Run can badge each turn it shows: the packed prompt lists its
    // turns in the order recall packed them.
    public static IReadOnlyList<TurnScore> InPackedOrder(string? recallJson)
    {
        if (Recall(recallJson) is not { } recall)
            return [];
        var similarity = recall.SimilarCandidates.GroupBy(candidate => candidate.TurnId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Similarity, StringComparer.Ordinal);
        double bar = recall.SimilarityThreshold ?? RecallSimilarity.Default;
        return recall.PackedTurns.Select(packed => new TurnScore(
            WordSumText(packed) ?? (packed.Score.Length > 0 ? packed.Score
                : similarity.TryGetValue(packed.TurnId, out double found) ? found.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : string.Empty),
            true, PrecedingPairs.IsPreceding(packed.Reason))
        {
            Ranking = PackRanking.Of(packed, bar),
            PromptSummary = packed.PromptSummary,
            ResponseSummary = packed.ResponseSummary,
            Reason = packed.Reason,
            ListScore = double.TryParse(packed.Score, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double listed) ? listed : null,
        }).ToArray();
    }

    // A packed turn's score is the Word Sum it was ranked by, where recall kept one, not its best single word's similarity.
    private static string? WordSumText(maas.Providers.PackedTurn packed)
        => packed.WordSum is double sum ? sum.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture) : null;

    private static maas.Providers.Enrichment? Recall(string? recallJson)
    {
        if (string.IsNullOrWhiteSpace(recallJson))
            return null;
        try
        {
            using var document = JsonDocument.Parse(recallJson);
            return maas.Providers.EnrichClient.ReadRecallRecord(document.RootElement.Clone());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The badge's word: PACKED or TURN BEFORE with the score beside it, or the score alone for a turn that was ranked and left out; one term,
    // Turn Before, on every page.
    public string BadgeText => Packed ? (TurnBefore ? "TURN BEFORE" : "PACKED") + (Score.Length > 0 ? " · " + Score : string.Empty) : Score;
}

// One figure of a score line, "Cost: ~$0.016" over "total" or "Ephemeral: 4.4" over "average"; every score line on Trials is a row of these.
public sealed record ScoreFigure(string Name, string Value, string Caption)
{
    // A cost's value is the widest a line holds, so ScoreLine sizes its column by this name.
    public const string CostName = "Cost";

    public string Text => $"{Name}: {Value}";
    public bool IsPending => Value.StartsWith(ResponseJudge.Unscored, StringComparison.Ordinal);
}

// One trial's score and cost as its line on Trials shows them: the mean of its scored answers out of ten, or Unscored, and one total cost.
public static class TrialScore
{
    // "7.5", "7.5 (2 of 5 scored)" while some are unscored, or pending with none; out of ten, which the page does not repeat.
    public static string Text(IReadOnlyCollection<RunAnswer> answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var scored = answers.Where(answer => answer.Composite is not null).Select(answer => answer.Composite!.Value).ToArray();
        if (scored.Length == 0)
            return ResponseJudge.Unscored;
        string score = ResponseJudge.ScoreText(scored.Average());
        return scored.Length == answers.Count ? score : $"{score} ({scored.Length.ToString(CultureInfo.InvariantCulture)} of {answers.Count.ToString(CultureInfo.InvariantCulture)} scored)";
    }

    // "Cost: ~$0.016  |  Ephemeral: 4.2  |  Persistent: pending": the cost, then each memory's mean, pending keeping a memory's place; a caption
    // says a figure is made of more than one, "average" over two answers or more, and is empty on a single value.
    public static IReadOnlyList<ScoreFigure> Line(decimal answers, decimal judge, IEnumerable<(string Memory, IReadOnlyCollection<RunAnswer> Answers)> trials)
    {
        ArgumentNullException.ThrowIfNull(trials);
        var figures = new List<ScoreFigure> { new(ScoreFigure.CostName, TotalCost(answers, judge), "total") };
        figures.AddRange(trials.Select(trial => new ScoreFigure(trial.Memory, Mean(trial.Answers), AverageCaption(trial.Answers))));
        return figures;
    }

    // One trial's line: its cost, with what it is made of small under it, and its score over its own answers, "average" under it once it has two or
    // more.
    public static IReadOnlyList<ScoreFigure> TrialLine(decimal answers, decimal judge, IReadOnlyCollection<RunAnswer> scored)
        => [new ScoreFigure(ScoreFigure.CostName, TotalCost(answers, judge), SplitLine(answers, judge)), new ScoreFigure("Score", Text(scored), AverageCaption(scored))];

    private static string AverageCaption(IReadOnlyCollection<RunAnswer> answers)
        => answers.Count(answer => answer.Composite is not null) > 1 ? "average" : string.Empty;

    public static string LineText(IReadOnlyList<ScoreFigure> figures)
        => string.Join("  |  ", figures.Select(figure => figure.Text));

    private static string Mean(IReadOnlyCollection<RunAnswer> answers)
        => answers.Where(answer => answer.Composite is not null).Select(answer => answer.Composite!.Value).ToArray() is { Length: > 0 } scored
            ? ResponseJudge.ScoreText(scored.Average())
            : ResponseJudge.Unscored;

    // The main line's one figure, answers and judge together; the split is its caption.
    public static string TotalCost(decimal answers, decimal judge)
        => CostMoney.Rounded(answers + judge);

    // "answers ~$0.003 · judge ~$0.004": what a trial's total is made of, set small under it.
    public static string SplitLine(decimal answers, decimal judge)
        => $"answers {CostMoney.Rounded(answers)} · judge {CostMoney.Rounded(judge)}";
}

// The words Runs, Run and Question use for whether an answer matched the benchmark's expected answer, and a run's tally of them.
public static class RunReview
{
    // The words recall found in a turn, the turn's nouns and places each prompt word met; a word met only by the turn's whole sentence names none.
    public static IReadOnlyCollection<string> FoundWordsOf(PackRanking ranking)
        => ranking.Terms.Select(term => term.Matched.Trim()).Where(word => word.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    // The words to highlight: those picked, or every word found while none is.
    public static IReadOnlyCollection<string> MarkedWords(IReadOnlyCollection<string> found, IReadOnlyCollection<string> picked)
        => picked.Count > 0 ? picked : found;

    // Where each found word stands in a text as a whole word, any case, start and length, for highlighting; none when nothing was found.
    public static IReadOnlyList<(int Start, int Length)> FoundWords(string text, IReadOnlyCollection<string>? words)
    {
        if (words is not { Count: > 0 } || string.IsNullOrEmpty(text))
            return [];
        string pattern = @"\b(" + string.Join("|", words.OrderByDescending(word => word.Length).Select(System.Text.RegularExpressions.Regex.Escape)) + @")\b";
        return System.Text.RegularExpressions.Regex.Matches(text, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Select(match => (match.Index, match.Length)).ToArray();
    }

    public const string Matched = "matched";
    public const string Missed = "missed";
    public const string NotJudged = "not judged";

    // How long a page waits between reads of runs still playing.
    public static readonly TimeSpan ReadAgainAfter = TimeSpan.FromSeconds(8);

    // Runs are read the first time they are drawn, and again while any trial or run is still playing; finished runs are read once.
    public static bool ReadAgain(bool known, bool anyTrialUnfinished, IEnumerable<string> runStatuses, TimeSpan sinceRead)
        => !known || ((anyTrialUnfinished || (runStatuses ?? []).Any(status => !TrialStatuses.IsFinished(status))) && sinceRead > ReadAgainAfter);

    // The one run checked on Evaluation, the one Cancel acts on: the run chosen while it is still listed, else the newest; null with no runs.
    public static string? CheckedRunId(IReadOnlyList<string> runIdsNewestFirst, string? chosen)
        => runIdsNewestFirst is not { Count: > 0 } ids ? null : chosen is not null && ids.Contains(chosen, StringComparer.Ordinal) ? chosen : ids[0];

    // Said when a read of the runs fails, so a run whose status could not be read again is not taken for one still queued or running.
    public static string UnreadLine(string evaluation, DateTimeOffset? lastRead, string reason)
        => lastRead is { } at
            ? $"The runs of {evaluation} have not been read since {DisplayClock.Clock(at)}, so their status may be out of date: {reason}"
            : $"The runs of {evaluation} could not be read: {reason}";

    // The benchmark's own yes or no, in words; an answer the judge has not reached yet is not judged.
    public static string Outcome(bool? benchmarkPassed) => benchmarkPassed switch
    {
        true => Matched,
        false => Missed,
        null => NotJudged
    };

    // "LoCoMo's judge: missed · Partial Credit: 50% · Missed: England", the benchmark's verdict and Eve's partial credit on one answer; an answer
    // judged before Partial Credit carries Eve's strict judge instead, and neither when it was never asked.
    public static string Judges(RunAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        string line = $"{answer.BenchmarkJudge}'s judge: {Outcome(answer.BenchmarkPassed)}";
        if (answer.Partial is { } partial)
            return $"{line} · {partial.Line}";
        return answer.StrictPassed is null ? line : $"{line} · MaaS's strict judge: {Outcome(answer.StrictPassed)}";
    }

    // A run's results as read_run says them: each memory's score, then each question, what was expected and each answer's verdict with the
    // judges' lines, so a chat sees what the desktop's Run page shows without the packed prompts.
    public static string ResultText(IReadOnlyList<RunQuestion> questions)
    {
        ArgumentNullException.ThrowIfNull(questions);
        if (questions.Count == 0)
            return "No question has been asked yet.";
        var text = new StringBuilder();
        foreach (var memory in questions.SelectMany(question => question.Answers).GroupBy(answer => answer.MemoryLabel, StringComparer.Ordinal))
            text.Append(memory.Key).Append(": ").AppendLine(Tally(memory));
        foreach (var question in questions)
        {
            text.AppendLine()
                .Append("Question ").Append(question.Number.ToString(CultureInfo.InvariantCulture))
                .Append(question.QuestionId.Length > 0 ? $" ({question.QuestionId})" : string.Empty).Append(": ").AppendLine(question.Prompt.Trim())
                .Append("Expected: ").AppendLine(question.ExpectedAnswer.Trim());
            foreach (var answer in question.Answers)
            {
                text.Append("Response (").Append(answer.MemoryLabel).Append("): ").AppendLine(MarkdownPlainText.Strip(answer.Response).Trim())
                    .AppendLine(Verdict(answer.MemoryLabel, answer.BenchmarkPassed, answer.Composite, answer.Judgment))
                    .AppendLine(Judges(answer));
                if (answer.JudgmentDetail.Length > 0)
                    text.AppendLine(answer.JudgmentDetail.Trim());
            }
        }
        return text.ToString().TrimEnd();
    }

    // "Persistent · missed", beside the average under the criteria; with the judge's own line while there is no score to average.
    public static string Verdict(string memory, bool? benchmarkPassed, int? composite, string judgment)
        => composite is null && !string.IsNullOrEmpty(judgment) ? $"{memory} · {Outcome(benchmarkPassed)} · {judgment}" : $"{memory} · {Outcome(benchmarkPassed)}";

    // A question on Run as plain text to share: the question and what was expected, then each answer in full with its verdict, the judge's
    // reasons, its tokens and its packed prompt.
    public static string CopyText(RunQuestion question, Func<RunAnswer, string> tokens)
    {
        var text = new StringBuilder()
            .Append("Question ").Append(question.Number.ToString(CultureInfo.InvariantCulture)).Append(": ").AppendLine(question.Prompt.Trim())
            .Append("Expected: ").AppendLine(question.ExpectedAnswer.Trim());
        foreach (var answer in question.Answers)
        {
            text.AppendLine()
                .Append("Response (").Append(answer.MemoryLabel).Append("): ").AppendLine(MarkdownPlainText.Strip(answer.Response).Trim())
                .AppendLine(Verdict(answer.MemoryLabel, answer.BenchmarkPassed, answer.Composite, answer.Judgment))
                .AppendLine(Judges(answer));
            if (answer.Judgment.Length > 0)
                text.Append("Judgment: ").AppendLine($"{answer.Judgment}\n{answer.JudgmentDetail}".TrimEnd());
            if (tokens(answer) is { Length: > 0 } line)
                text.Append("Tokens: ").AppendLine(line);
            if (answer.PackedPrompt.Trim().Length > 0)
                text.AppendLine("Packed prompt:").AppendLine(string.Join("\n", PackedLines(answer.PackedPrompt)));
        }
        return text.ToString().TrimEnd();
    }

    // A succeeded run's heading at the right, for one memory: "Persistent · Benchmark Score: 0% · Partial Credit: 50% · Rubric Score: 4.2/10 · 8th of
    // 8", the place among the aggregated bars.
    public static string Headline(string memory, IReadOnlyList<RunAnswer> answers, IReadOnlyList<RankedResult> ranked)
    {
        var judged = (answers ?? []).Where(answer => answer.BenchmarkPassed is not null).ToArray();
        if (judged.Length == 0)
            return string.Empty;
        static string Percent(int right, int of) => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(100m * right / of, 0, MidpointRounding.AwayFromZero)}%");
        var parts = new List<string> { memory, $"Benchmark Score: {Percent(judged.Count(answer => answer.BenchmarkPassed == true), judged.Length)}" };
        var partial = judged.Where(answer => answer.Partial is not null).Select(answer => answer.Partial!.Credit).ToArray();
        if (partial.Length > 0)
            parts.Add("Partial Credit: " + new PartialCredit(partial.Average(), [], []).Percent);
        var scored = judged.Where(answer => answer.Composite is not null).Select(answer => (double)answer.Composite!.Value).ToArray();
        if (scored.Length > 0)
            parts.Add("Rubric Score: " + ResponseJudge.OutOfTenText(scored.Average()));
        var rows = (ranked ?? []).ToList();
        int at = rows.FindIndex(row => row.IsEve && row.Name == memory);
        if (at >= 0 && rows.Any(row => !row.IsEve))
            parts.Add($"{AccuracyRanking.Ordinal(at + 1)} of {rows.Count}");
        return string.Join(" · ", parts);
    }

    // "Benchmark Score: 60% · Partial Credit: 70%", over the answers judged, as the run's heading says it, or "not judged" while none are.
    public static string Tally(IEnumerable<RunAnswer> answers)
    {
        var judged = (answers ?? []).Where(answer => answer.BenchmarkPassed is not null).ToArray();
        if (judged.Length == 0)
            return NotJudged;
        string binary = "Benchmark Score: " + new PartialCredit((decimal)judged.Count(answer => answer.BenchmarkPassed == true) / judged.Length, [], []).Percent;
        var partial = judged.Where(answer => answer.Partial is not null).Select(answer => answer.Partial!.Credit).ToArray();
        return partial.Length == 0 ? binary : $"{binary} · Partial Credit: {new PartialCredit(partial.Average(), [], []).Percent}";
    }

    // The right of a run's heading: its models, then its status, "Models: Sonnet 5.5 answers · Sonnet 5.5 judges | Status: Succeeded". the accuracy
    // line dropped as adding nothing. Only the newest run, and any still playing, starts expanded; a heading pressed flips its run from where it
    // started.
    public static bool Expanded(bool newest, string? status, bool pressed)
        => (newest || !TrialStatuses.IsFinished(status)) != pressed;

    // A packed prompt as lines to read: each part Enrich joins with " | " on a line of its own, its Markdown bold marks dropped, so each packed
    // turn reads as "2023-10-06 20:57, you said: …" and "Eve said: …"
    public static IReadOnlyList<string> PackedLines(string? packedPrompt)
        => PackedParts(packedPrompt).Select(part => part.Replace("**", string.Empty, StringComparison.Ordinal)).ToArray();

    // The same lines with their bold marks kept, for a box that draws the Markdown.
    public static string PackedMarkdown(string? packedPrompt) => string.Join("\n", PackedParts(packedPrompt));

    // Only the parts above the recalled turns, for a box that draws the turns as a table of their own.
    public static string PackedHeadMarkdown(string? packedPrompt)
        => string.Join("\n", PackedParts(packedPrompt).Take(PackedParts(packedPrompt).Count() - PackedTable.Rows(packedPrompt).Count));

    // A v8 prompt is already a line per part, its turns a table drawn as one line a row; an older one is split at its " | " joins.
    private static IEnumerable<string> PackedParts(string? packedPrompt)
    {
        string text = packedPrompt ?? string.Empty;
        bool table = PackedTable.Holds(text);
        bool lines = table || PackedMemories.Holds(text);
        var heads = text
            .Split(lines ? ["\r\n", "\n"] : ["\r\n", "\n", " | "], StringSplitOptions.None)
            .Select(part => part.Trim())
            .Where(part => part.Length > 0 && !(table && PackedTable.IsTableLine(part)));
        return table ? heads.Concat(PackedTable.Rows(text).Select(PackedTable.AsLine)) : heads;
    }

    public static string ModelsAndStatus(string models, string status)
    {
        string said = string.IsNullOrEmpty(status) ? string.Empty : "Status: " + char.ToUpperInvariant(status[0]) + status[1..];
        return string.Join(" | ", new[] { models, said }.Where(part => !string.IsNullOrEmpty(part)));
    }

    // "Models: Sonnet 5.5 answers · Haiku 5.5 judges", for the right of a run's heading; empty for a run whose trials name no model.
    public static string Models(string answers, string judge)
    {
        static string Short(string model) => AccuracyRanking.ModelName(model).Replace("Claude ", string.Empty, StringComparison.Ordinal);
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(answers))
            parts.Add(Short(answers) + " answers");
        if (!string.IsNullOrEmpty(judge))
            parts.Add(Short(judge) + " judges");
        return parts.Count == 0 ? string.Empty : "Models: " + string.Join(" · ", parts);
    }

    // A run's questions with any missed answer first, then the not judged, then those all matched, each in its own order, so the misses lead.
    public static IReadOnlyList<RunQuestion> MissesFirst(IEnumerable<RunQuestion> questions)
        => (questions ?? []).OrderBy(question => question.Answers.Any(answer => answer.BenchmarkPassed == false) ? 0
                : question.Answers.Any(answer => answer.BenchmarkPassed is null) ? 1 : 2)
            .ThenBy(question => question.Number).ToArray();
}
