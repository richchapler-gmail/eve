using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace maas.Data;

// A run's or an evaluation's results in one form that does not change between runs, so two reports written months apart compare field by field.
// The JSON is the record; the Markdown is how it reads. eve-documentation/DECISIONS.md#decision-a-results-report-is-one-form-kept-in-data-explorer
public sealed record ResultsReport
{
    [JsonPropertyOrder(0)] public string Form { get; init; } = BuildReport.Form;
    [JsonPropertyOrder(1)] public int FormVersion { get; init; } = BuildReport.FormVersion;
    [JsonPropertyOrder(2)] public string Level { get; init; } = string.Empty;
    [JsonPropertyOrder(3)] public string ReportId { get; init; } = string.Empty;
    [JsonPropertyOrder(4)] public DateTimeOffset WrittenAt { get; init; }
    [JsonPropertyOrder(5)] public string WrittenBy { get; init; } = string.Empty;
    [JsonPropertyOrder(6)] public string EveBuild { get; init; } = string.Empty;
    [JsonPropertyOrder(7)] public ReportEvaluation Evaluation { get; init; } = new();
    [JsonPropertyOrder(8)] public ReportAnalysis Analysis { get; init; } = new();
    [JsonPropertyOrder(9)] public IReadOnlyList<ReportRun> Runs { get; init; } = [];
    // Every question with every trial's answer; a run's report holds them, an evaluation's leaves them to its runs' reports.
    [JsonPropertyOrder(10)] public IReadOnlyList<ReportQuestion> Questions { get; init; } = [];
    // The evaluation exactly as the run played it, so a question can be played again after the evaluation is deleted.
    [JsonPropertyOrder(11)] public JsonNode? Played { get; init; }
}

public sealed record ReportEvaluation
{
    [JsonPropertyOrder(0)] public string Id { get; init; } = string.Empty;
    [JsonPropertyOrder(1)] public int Version { get; init; }
    [JsonPropertyOrder(2)] public string Name { get; init; } = string.Empty;
    [JsonPropertyOrder(3)] public string Source { get; init; } = string.Empty;
    [JsonPropertyOrder(4)] public string Flavor { get; init; } = string.Empty;
    [JsonPropertyOrder(5)] public string Revision { get; init; } = string.Empty;
    [JsonPropertyOrder(6)] public int? QuestionSet { get; init; }
    [JsonPropertyOrder(7)] public string QuestionSetVersion { get; init; } = string.Empty;
    [JsonPropertyOrder(8)] public int PauseSeconds { get; init; }
    [JsonPropertyOrder(9)] public string Thread { get; init; } = string.Empty;
    [JsonPropertyOrder(10)] public int Passes { get; init; }
    [JsonPropertyOrder(11)] public IReadOnlyList<string> Memories { get; init; } = [];
    [JsonPropertyOrder(12)] public string Model { get; init; } = string.Empty;
    [JsonPropertyOrder(13)] public string JudgeModel { get; init; } = string.Empty;
    [JsonPropertyOrder(14)] public IReadOnlyList<string> QuestionIds { get; init; } = [];
}

// The Analysis box's findings, worked: the same shape for one run and for an evaluation's runs taken together.
public sealed record ReportAnalysis
{
    [JsonPropertyOrder(0)] public string Finding { get; init; } = string.Empty;
    [JsonPropertyOrder(1)] public IReadOnlyList<ReportRanked> Comparison { get; init; } = [];
    // The benchmark the comparison's published results were measured on; added to version 1, as older readers ignore it.
    [JsonPropertyOrder(6)] public string Benchmark { get; init; } = LongMemEvalEvaluation.BenchmarkName;
    [JsonPropertyOrder(2)] public IReadOnlyList<ReportMemory> Memories { get; init; } = [];
    [JsonPropertyOrder(3)] public IReadOnlyList<ReportNoteLine> WhyThePassesDiffer { get; init; } = [];
    [JsonPropertyOrder(4)] public string Note { get; init; } = string.Empty;
    // Each memory's three lowest-scoring questions with a possible reason; added to version 1, as older readers ignore it.
    [JsonPropertyOrder(5)] public IReadOnlyList<QuestionResult> WorstOffenders { get; init; } = [];
}

public sealed record ReportRanked(
    [property: JsonPropertyOrder(0)] string Name,
    [property: JsonPropertyOrder(1)] string Model,
    [property: JsonPropertyOrder(2)] int? ModelIndex,
    [property: JsonPropertyOrder(3)] string Setting,
    [property: JsonPropertyOrder(4)] int? Questions,
    [property: JsonPropertyOrder(5)] decimal Accuracy,
    [property: JsonPropertyOrder(6)] bool IsEve);

public sealed record ReportMemory
{
    [JsonPropertyOrder(0)] public string Memory { get; init; } = string.Empty;
    [JsonPropertyOrder(1)] public double? Score { get; init; }
    [JsonPropertyOrder(2)] public decimal? AccuracyPercent { get; init; }
    [JsonPropertyOrder(3)] public int Questions { get; init; }
    [JsonPropertyOrder(4)] public int Passes { get; init; }
    [JsonPropertyOrder(5)] public int Answers { get; init; }
    [JsonPropertyOrder(6)] public int Judged { get; init; }
    [JsonPropertyOrder(7)] public IReadOnlyList<ReportCriterionMean> Criteria { get; init; } = [];
    [JsonPropertyOrder(8)] public string AccuracyWorking { get; init; } = string.Empty;
    [JsonPropertyOrder(9)] public string ScoreWorking { get; init; } = string.Empty;
    [JsonPropertyOrder(10)] public string Variability { get; init; } = string.Empty;
}

public sealed record ReportCriterionMean(
    [property: JsonPropertyOrder(0)] string Criterion,
    [property: JsonPropertyOrder(1)] string Name,
    [property: JsonPropertyOrder(2)] string Mean);

public sealed record ReportNoteLine(
    [property: JsonPropertyOrder(0)] string Header,
    [property: JsonPropertyOrder(1)] string Sentence);

public sealed record ReportRun
{
    [JsonPropertyOrder(0)] public string RunId { get; init; } = string.Empty;
    [JsonPropertyOrder(1)] public int EvaluationVersion { get; init; }
    [JsonPropertyOrder(2)] public DateTimeOffset StartedAt { get; init; }
    [JsonPropertyOrder(3)] public DateTimeOffset? EndedAt { get; init; }
    [JsonPropertyOrder(4)] public double DurationSeconds { get; init; }
    [JsonPropertyOrder(5)] public string Status { get; init; } = string.Empty;
    [JsonPropertyOrder(6)] public string RunOrder { get; init; } = string.Empty;
    [JsonPropertyOrder(7)] public string Model { get; init; } = string.Empty;
    [JsonPropertyOrder(8)] public string JudgeModel { get; init; } = string.Empty;
    [JsonPropertyOrder(9)] public decimal CostAnswersUsd { get; init; }
    [JsonPropertyOrder(10)] public decimal CostJudgeUsd { get; init; }
    [JsonPropertyOrder(11)] public decimal CostNoteUsd { get; init; }
    [JsonPropertyOrder(12)] public string Finding { get; init; } = string.Empty;
    [JsonPropertyOrder(13)] public IReadOnlyList<ReportTrial> Trials { get; init; } = [];
}

public sealed record ReportTrial
{
    [JsonPropertyOrder(0)] public int Pass { get; init; }
    [JsonPropertyOrder(1)] public string Memory { get; init; } = string.Empty;
    [JsonPropertyOrder(2)] public string TrialId { get; init; } = string.Empty;
    [JsonPropertyOrder(3)] public string Status { get; init; } = string.Empty;
    [JsonPropertyOrder(4)] public double? Score { get; init; }
    [JsonPropertyOrder(5)] public decimal? AccuracyPercent { get; init; }
    [JsonPropertyOrder(6)] public decimal CostAnswersUsd { get; init; }
    [JsonPropertyOrder(7)] public decimal CostJudgeUsd { get; init; }
    [JsonPropertyOrder(8)] public string EveBuild { get; init; } = string.Empty;
    [JsonPropertyOrder(9)] public string FunctionBuild { get; init; } = string.Empty;
    [JsonPropertyOrder(10)] public string Steps { get; init; } = string.Empty;
}

public sealed record ReportQuestion
{
    // "Q001": three digits, since the full set is 500 questions.
    [JsonPropertyOrder(0)] public string Label { get; init; } = string.Empty;
    [JsonPropertyOrder(1)] public int Number { get; init; }
    [JsonPropertyOrder(2)] public string QuestionId { get; init; } = string.Empty;
    [JsonPropertyOrder(3)] public string QuestionType { get; init; } = string.Empty;
    [JsonPropertyOrder(4)] public string Prompt { get; init; } = string.Empty;
    [JsonPropertyOrder(5)] public string ExpectedAnswer { get; init; } = string.Empty;
    [JsonPropertyOrder(6)] public IReadOnlyList<ReportAnswer> Answers { get; init; } = [];
}

public sealed record ReportAnswer
{
    [JsonPropertyOrder(0)] public string Memory { get; init; } = string.Empty;
    [JsonPropertyOrder(1)] public int Pass { get; init; }
    [JsonPropertyOrder(2)] public string TrialId { get; init; } = string.Empty;
    [JsonPropertyOrder(3)] public string Status { get; init; } = string.Empty;
    [JsonPropertyOrder(4)] public string Response { get; init; } = string.Empty;
    [JsonPropertyOrder(5)] public double? Score { get; init; }
    [JsonPropertyOrder(6)] public int? Points { get; init; }
    [JsonPropertyOrder(7)] public bool? BenchmarkPassed { get; init; }
    [JsonPropertyOrder(8)] public IReadOnlyList<ReportCriterion> Criteria { get; init; } = [];
    [JsonPropertyOrder(9)] public string Given { get; init; } = string.Empty;
    [JsonPropertyOrder(10)] public double? Seconds { get; init; }
    [JsonPropertyOrder(11)] public decimal? CostUsd { get; init; }
    [JsonPropertyOrder(12)] public decimal? JudgeCostUsd { get; init; }
    [JsonPropertyOrder(13)] public string Error { get; init; } = string.Empty;
    // Added at the end so a report saved before them reads the same; whose judge gave BenchmarkPassed, and Eve's strict check.
    [JsonPropertyOrder(14)] public string BenchmarkJudge { get; init; } = ResponseJudge.LongMemEvalJudge;
    [JsonPropertyOrder(15)] public bool? StrictPassed { get; init; }
    [JsonPropertyOrder(16)] public PartialCredit? Partial { get; init; }
}

public sealed record ReportCriterion(
    [property: JsonPropertyOrder(0)] string Criterion,
    [property: JsonPropertyOrder(1)] string Name,
    [property: JsonPropertyOrder(2)] int Score,
    [property: JsonPropertyOrder(3)] string Reason);

// One run as a report is built from it: the rows the Trials page already reads, and nothing else.
public sealed record ReportRunSource(
    RunSummary Run,
    IReadOnlyList<RunQuestion> Questions,
    IReadOnlyDictionary<string, (decimal Answers, decimal Judge)> Spent,
    RunRow? Record,
    IReadOnlyDictionary<string, TrialStepRow[]> Steps);

// Builds a run's report and an evaluation's from the rows, without the page, so every number in a report is the page's own.
public static class BuildReport
{
    public const string Form = "eve-results-report";

    // Raised only when a field changes meaning or goes; a field added keeps the version, as older readers ignore it.
    public const int FormVersion = 2;

    public const string RunLevel = "run";
    public const string EvaluationLevel = "evaluation";

    public static string NewReportId() => "report-" + Guid.NewGuid().ToString("N")[..12];

    // "Eve Results Report - LongMemEvalOracle-ABTest-Set1v1-2026111019 - run-a17d8ee9a33f", issuer first and no date added, so a folder sorts every
    // report together, then by evaluation, then by run; file_naming_standard in the owner's incoming.md.
    public static string FileName(ResultsReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        string name = report.Evaluation.Name.Length > 0 ? report.Evaluation.Name : report.Evaluation.Id;
        string scope = report.Level == RunLevel && report.Runs.Count == 1 ? report.Runs[0].RunId : EvaluationLevel;
        var invalid = new HashSet<char>(System.IO.Path.GetInvalidFileNameChars()) { '/', '\\', ':', '*', '?', '"', '<', '>', '|' };
        return new string($"MaaS Results Report - {name} - {scope}".Select(character => invalid.Contains(character) ? '-' : character).ToArray());
    }

    // "Q001", the same width for every question of the largest set.
    public static string QuestionLabel(int number) => "Q" + number.ToString("000", CultureInfo.InvariantCulture);

    // "Question 2" for "Q002", the way a question's box is headed on screen; a label of any other shape is shown as it is.
    public static string QuestionHeading(string label)
        => label is ['Q', .. var digits] && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            ? "Question " + number.ToString(CultureInfo.InvariantCulture)
            : label;

    public static ResultsReport ForRun(Evaluation evaluation, ReportRunSource run, string reportId, DateTimeOffset writtenAt, string writtenBy, string eveBuild)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        ArgumentNullException.ThrowIfNull(run);
        var played = PlayedOf(evaluation, run);
        var passes = PassesOf(played, run, 0);
        return new ResultsReport
        {
            Level = RunLevel,
            ReportId = reportId,
            WrittenAt = writtenAt,
            WrittenBy = writtenBy,
            EveBuild = eveBuild,
            Evaluation = EvaluationOf(played, run.Run.Trials),
            Analysis = Analyze(played, passes, run.Questions, ModelOf(run.Run.Trials), run.Record?.Note ?? string.Empty),
            Runs = [RunOf(played, run)],
            Questions = QuestionsOf(run),
            Played = Snapshot(played)
        };
    }

    // Every run taken together, each run's passes counted as passes of their own, as the evaluation's own score line takes them.
    public static ResultsReport ForEvaluation(Evaluation evaluation, IReadOnlyList<ReportRunSource> runs, string reportId, DateTimeOffset writtenAt, string writtenBy, string eveBuild)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        var ordered = (runs ?? []).OrderBy(run => run.Run.StartedAt).ToArray();
        var passes = new List<(string Memory, int Pass, IReadOnlyList<RunAnswer> Answers)>();
        foreach (var run in ordered)
            passes.AddRange(PassesOf(evaluation, run, passes.Select(pass => pass.Pass).DefaultIfEmpty(0).Max()));
        var trials = ordered.SelectMany(run => run.Run.Trials).ToArray();
        return new ResultsReport
        {
            Level = EvaluationLevel,
            ReportId = reportId,
            WrittenAt = writtenAt,
            WrittenBy = writtenBy,
            EveBuild = eveBuild,
            Evaluation = EvaluationOf(evaluation, trials),
            Analysis = Analyze(evaluation, passes, ordered.SelectMany(run => run.Questions).ToArray(), ModelOf(trials), string.Empty),
            Runs = ordered.Select(run => RunOf(PlayedOf(evaluation, run), run)).ToArray(),
            Played = Snapshot(evaluation)
        };
    }

    // The evaluation the run played, from its first trial's snapshot; the current version when no snapshot can be read.
    private static Evaluation PlayedOf(Evaluation evaluation, ReportRunSource run)
        => run.Run.Trials.Select(trial => trial.TryReadEvaluation()).FirstOrDefault(snapshot => snapshot is not null) ?? evaluation;

    private static JsonNode? Snapshot(Evaluation evaluation)
        => JsonNode.Parse(EvaluationJson.Write(evaluation));

    private static string ModelOf(IEnumerable<TrialRow> trials)
        => trials.Select(trial => trial.Model).FirstOrDefault(model => model.Length > 0) ?? string.Empty;

    // Each memory's trials, one per pass, with their answers in question order; offset numbers an evaluation's later runs after its earlier ones.
    private static IReadOnlyList<(string Memory, int Pass, IReadOnlyList<RunAnswer> Answers)> PassesOf(Evaluation evaluation, ReportRunSource run, int offset)
        => evaluation.PlayedTrials
            .SelectMany(memory => run.Run.Trials
                .Where(trial => trial.MemoryType == EvaluationWords.MemoryType(memory))
                .OrderBy(trial => trial.RunNumber)
                .Select(trial => (Memory: EvaluationWords.MemoryShortName(memory), Pass: offset + Math.Max(1, trial.RunNumber), Answers: AnswersOf(run, trial.TrialId))))
            .ToArray();

    private static IReadOnlyList<RunAnswer> AnswersOf(ReportRunSource run, string trialId)
        => run.Questions.SelectMany(question => question.Answers).Where(answer => answer.TrialId == trialId).ToArray();

    private static ReportEvaluation EvaluationOf(Evaluation evaluation, IReadOnlyCollection<TrialRow> trials)
        => new()
        {
            Id = evaluation.Id,
            Version = evaluation.Version,
            Name = evaluation.Name,
            Source = evaluation.Benchmark?.Name ?? evaluation.Source ?? string.Empty,
            Flavor = evaluation.Benchmark?.Flavor ?? string.Empty,
            Revision = evaluation.Benchmark?.Revision ?? string.Empty,
            QuestionSet = evaluation.Benchmark?.QuestionSet,
            QuestionSetVersion = evaluation.Benchmark?.QuestionSetVersion ?? string.Empty,
            PauseSeconds = evaluation.Benchmark?.PauseSeconds ?? 0,
            Thread = evaluation.Thread ?? "Unthreaded",
            Passes = Math.Max(1, evaluation.Runs),
            Memories = evaluation.PlayedTrials.Select(EvaluationWords.MemoryShortName).ToArray(),
            Model = ModelOf(trials) is { Length: > 0 } model ? model : evaluation.Model,
            JudgeModel = trials.Select(trial => trial.JudgeModel).FirstOrDefault(judge => judge.Length > 0) ?? evaluation.JudgeModel ?? string.Empty,
            QuestionIds = evaluation.Benchmark?.QuestionIds ?? []
        };

    private static ReportAnalysis Analyze(Evaluation evaluation, IReadOnlyList<(string Memory, int Pass, IReadOnlyList<RunAnswer> Answers)> passes, IReadOnlyList<RunQuestion> questions, string modelId, string note)
    {
        var names = evaluation.PlayedTrials.Select(EvaluationWords.MemoryShortName).ToArray();
        var byMemory = names
            .Select(name => (Name: name, Accuracy: BenchmarkAccuracy.OverPasses(passes.Where(pass => pass.Memory == name).OrderBy(pass => pass.Pass).Select(pass => (IEnumerable<RunAnswer>)pass.Answers))))
            .ToArray();
        var scores = names.Select(name => MeanScore(passes.Where(pass => pass.Memory == name).SelectMany(pass => pass.Answers))).ToArray();
        var working = RunWorking.Rows(passes);
        bool judged = byMemory.Any(memory => memory.Accuracy.Percent is not null);

        return new ReportAnalysis
        {
            Finding = BenchmarkAccuracy.Finding(byMemory, scores) ?? ResponseJudge.Unscored,
            Benchmark = PublishedResults.BenchmarkOf(evaluation.Benchmark?.Flavor),
            Comparison = judged
                ? AccuracyRanking.Rank(byMemory, modelId, evaluation.Benchmark?.Flavor ?? string.Empty)
                    .Select(row => new ReportRanked(row.Name, row.Model, row.ModelIndex, row.Setting, row.Questions, row.Accuracy, row.IsEve))
                    .ToArray()
                : [],
            Memories = names.Select((name, index) =>
            {
                var own = passes.Where(pass => pass.Memory == name).OrderBy(pass => pass.Pass).ToArray();
                var answers = own.SelectMany(pass => pass.Answers).ToArray();
                var mean = RunWorking.Mean(name, working.Where(row => row.Memory == name).ToArray());
                return new ReportMemory
                {
                    Memory = name,
                    Score = scores[index],
                    AccuracyPercent = byMemory[index].Accuracy.Percent,
                    Questions = byMemory[index].Accuracy.Questions,
                    Passes = own.Length,
                    Answers = answers.Length,
                    Judged = answers.Count(answer => answer.Composite is not null),
                    Criteria = ResponseJudge.Criteria.Select((criterion, at) => new ReportCriterionMean(criterion, ResponseJudge.ShownName(criterion), mean.Criteria[at])).ToArray(),
                    AccuracyWorking = RunWorking.AccuracyLine(name, own.Select(pass => (IEnumerable<RunAnswer>)pass.Answers)),
                    ScoreWorking = RunWorking.ScoreLine(name, answers),
                    Variability = RunVariability.Line(name, own.Select(pass => pass.Answers).ToArray())
                };
            }).ToArray(),
            WhyThePassesDiffer = RunNote.Bullets(note).Select(bullet => new ReportNoteLine(bullet.Header, bullet.Sentence)).ToArray(),
            Note = note,
            WorstOffenders = WorstOffenders.Of(questions, passes)
        };
    }

    // The mean of the judged answers' points on the ten the page shows, one place; null with nothing judged.
    private static double? MeanScore(IEnumerable<RunAnswer> answers)
    {
        var points = answers.Where(answer => answer.Composite is not null).Select(answer => (double)answer.Composite!.Value).ToArray();
        return points.Length == 0 ? null : Math.Round(ResponseJudge.OutOfTen(points.Average()), 1, MidpointRounding.AwayFromZero);
    }

    private static ReportRun RunOf(Evaluation played, ReportRunSource run)
    {
        var trials = run.Run.Trials;
        var passes = PassesOf(played, run, 0);
        var analysis = Analyze(played, passes, run.Questions, ModelOf(trials), string.Empty);
        return new ReportRun
        {
            RunId = run.Run.RunId,
            EvaluationVersion = run.Record?.EvaluationVersion ?? trials.Select(trial => trial.EvaluationVersion).FirstOrDefault(),
            StartedAt = run.Run.StartedAt,
            EndedAt = run.Run.EndedAt,
            DurationSeconds = Math.Round(run.Run.Duration.TotalSeconds, 1),
            Status = run.Run.Status,
            RunOrder = RunOrders.Word(trials.Select(trial => trial.RunOrder).FirstOrDefault(order => order.Length > 0)),
            Model = ModelOf(trials),
            JudgeModel = trials.Select(trial => trial.JudgeModel).FirstOrDefault(judge => judge.Length > 0) ?? string.Empty,
            CostAnswersUsd = trials.Sum(trial => SpentOf(run, trial.TrialId).Answers),
            CostJudgeUsd = trials.Sum(trial => SpentOf(run, trial.TrialId).Judge),
            CostNoteUsd = run.Record?.NoteCostUsd ?? 0m,
            Finding = analysis.Finding,
            Trials = trials
                .OrderBy(trial => Math.Max(1, trial.RunNumber))
                .ThenBy(trial => Array.IndexOf(TrialRequests.MemoryParameters.Select(EvaluationWords.MemoryType).ToArray(), trial.MemoryType))
                .Select(trial =>
                {
                    var answers = AnswersOf(run, trial.TrialId);
                    return new ReportTrial
                    {
                        Pass = Math.Max(1, trial.RunNumber),
                        Memory = RunTable.MemoryLabel(trial.MemoryType),
                        TrialId = trial.TrialId,
                        Status = trial.Status,
                        Score = MeanScore(answers),
                        AccuracyPercent = BenchmarkAccuracy.OverPasses([answers]).Percent,
                        CostAnswersUsd = SpentOf(run, trial.TrialId).Answers,
                        CostJudgeUsd = SpentOf(run, trial.TrialId).Judge,
                        EveBuild = trial.EveBuild,
                        FunctionBuild = trial.FunctionBuild,
                        Steps = run.Steps.TryGetValue(trial.TrialId, out var steps) ? TrialLines.StepsLine(steps) : string.Empty
                    };
                })
                .ToArray()
        };
    }

    private static (decimal Answers, decimal Judge) SpentOf(ReportRunSource run, string trialId)
        => run.Spent.TryGetValue(trialId, out var spent) ? spent : (0m, 0m);

    private static IReadOnlyList<ReportQuestion> QuestionsOf(ReportRunSource run)
    {
        var passOf = run.Run.Trials.ToDictionary(trial => trial.TrialId, trial => Math.Max(1, trial.RunNumber), StringComparer.Ordinal);
        return run.Questions.Select(question => new ReportQuestion
        {
            Label = QuestionLabel(question.Number),
            Number = question.Number,
            QuestionId = question.QuestionId,
            QuestionType = question.QuestionType,
            Prompt = question.Prompt,
            ExpectedAnswer = question.ExpectedAnswer,
            Answers = question.Answers
                .OrderBy(answer => answer.MemoryLabel, StringComparer.Ordinal)
                .ThenBy(answer => passOf.TryGetValue(answer.TrialId, out int pass) ? pass : 1)
                .Select(answer => new ReportAnswer
                {
                    Memory = answer.MemoryLabel,
                    Pass = passOf.TryGetValue(answer.TrialId, out int pass) ? pass : 1,
                    TrialId = answer.TrialId,
                    Status = answer.Status,
                    Response = answer.Response,
                    Score = answer.Composite is { } composite ? Math.Round(ResponseJudge.OutOfTen(composite), 1, MidpointRounding.AwayFromZero) : null,
                    Points = answer.Composite,
                    BenchmarkPassed = answer.BenchmarkPassed,
                    BenchmarkJudge = answer.BenchmarkJudge,
                    StrictPassed = answer.StrictPassed,
                    Partial = answer.Partial,
                    Criteria = answer.Criteria.Select(score => new ReportCriterion(score.Criterion, ResponseJudge.ShownName(score.Criterion), score.Score, score.Reason)).ToArray(),
                    Given = answer.PackedPrompt,
                    Seconds = answer.Seconds is { } seconds ? Math.Round(seconds, 1) : null,
                    CostUsd = answer.CostUsd,
                    JudgeCostUsd = answer.JudgeCostUsd,
                    Error = answer.Error
                })
                .ToArray()
        }).ToArray();
    }
}

// The report as JSON: camel case, every field written even when empty, so each report has the same fields as every other.
public static class ReportJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public static string Write(ResultsReport report) => JsonSerializer.Serialize(report, Options);

    public static ResultsReport Read(string json)
        => JsonSerializer.Deserialize<ResultsReport>(json, Options) ?? throw new JsonException("the report's JSON is empty");
}

// The report as Markdown, for pasting into a conversation or a document; every figure in it is a field of the JSON.
public static class ReportMarkdown
{
    public static string Write(ResultsReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var text = new StringBuilder();
        var evaluation = report.Evaluation;
        text.Append("# MaaS results: ").AppendLine(evaluation.Name.Length > 0 ? evaluation.Name : evaluation.Id);
        string scope = report.Level == BuildReport.RunLevel && report.Runs.Count == 1
            ? $"Run {report.Runs[0].RunId}"
            : $"Evaluation, {Count(report.Runs.Count, "run")} taken together";
        text.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{scope} · {report.Form} v{report.FormVersion} · {report.ReportId} · written {Utc(report.WrittenAt)} by {report.WrittenBy} · MaaS {report.EveBuild}"));
        text.AppendLine();

        text.AppendLine("## Setting");
        text.AppendLine("| | |").AppendLine("|---|---|");
        Row(text, "Evaluation", $"{evaluation.Name} ({evaluation.Id}, version {evaluation.Version.ToString(CultureInfo.InvariantCulture)})");
        Row(text, "Source", string.Join(" · ", new[]
        {
            evaluation.Source,
            evaluation.Flavor,
            evaluation.Revision.Length > 0 ? "revision " + evaluation.Revision : string.Empty,
            evaluation.QuestionSet is { } set ? $"question set {set.ToString(CultureInfo.InvariantCulture)} {evaluation.QuestionSetVersion}".Trim() : string.Empty,
            evaluation.QuestionIds.Count > 0 ? Count(evaluation.QuestionIds.Count, "question") : string.Empty
        }.Where(part => part.Length > 0)));
        Row(text, "Memories", string.Join(", ", evaluation.Memories));
        Row(text, "Answers", AccuracyRanking.ModelName(evaluation.Model));
        Row(text, "Judge", AccuracyRanking.ModelName(evaluation.JudgeModel));
        Row(text, "Play", $"{Count(evaluation.Passes, "pass")} · pause {evaluation.PauseSeconds.ToString(CultureInfo.InvariantCulture)} s · {evaluation.Thread}");
        text.AppendLine();

        WriteAnalysis(text, report.Analysis);
        WriteRuns(text, report.Runs);
        WriteQuestions(text, report.Questions);
        // One line ending whatever the machine, so a report saved on Windows reads the same as one copied anywhere else.
        return text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() + "\n";
    }

    private static void WriteAnalysis(StringBuilder text, ReportAnalysis analysis)
    {
        text.AppendLine("## Analysis");
        text.Append("**Finding**: ").AppendLine(analysis.Finding);
        text.AppendLine();

        if (analysis.Comparison.Count > 0)
        {
            text.AppendLine($"### Comparison to published {analysis.Benchmark} results");
            text.AppendLine("| Rank | Result | Model | Model index | Setting | n | Accuracy |").AppendLine("|---|---|---|---|---|---|---|");
            for (int index = 0; index < analysis.Comparison.Count; index++)
            {
                var row = analysis.Comparison[index];
                text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"| {index + 1} | {Cell(row.IsEve ? $"**{row.Name}**" : row.Name)} | {Cell(row.Model)} | {row.ModelIndex?.ToString(CultureInfo.InvariantCulture) ?? ""} | {AccuracyRanking.SettingWord(row.Setting)} | {row.Questions?.ToString(CultureInfo.InvariantCulture) ?? ""} | {row.Accuracy:0.#}% |"));
            }
            text.AppendLine();
        }

        text.AppendLine("### Accuracy");
        foreach (var memory in analysis.Memories)
            text.Append("* ").AppendLine(memory.AccuracyWorking);
        text.AppendLine();

        text.AppendLine("### Scores");
        text.Append("| Memory | Score | Judged | ").Append(string.Join(" | ", ResponseJudge.Criteria.Select(ResponseJudge.ShownName))).AppendLine(" |");
        text.Append("|---|---|---|").Append(string.Concat(ResponseJudge.Criteria.Select(_ => "---|"))).AppendLine();
        foreach (var memory in analysis.Memories)
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {memory.Memory} | {Score(memory.Score)} | {memory.Judged} of {memory.Answers} | {string.Join(" | ", memory.Criteria.Select(criterion => criterion.Mean))} |"));
        text.AppendLine();
        text.AppendLine("Criteria are each memory's mean points out of 3.");
        text.AppendLine();

        text.AppendLine("### Variability");
        foreach (var memory in analysis.Memories)
            text.Append("* ").AppendLine(memory.Variability);
        text.AppendLine();

        if (analysis.WorstOffenders.Count > 0)
        {
            text.AppendLine("### Challenges");
            text.AppendLine("The lowest mean scores over the passes of each memory that remembers, the lowest-scoring answer shown; Ephemeral is the control and is left out.");
            text.AppendLine();
            foreach (var offender in analysis.WorstOffenders)
            {
                text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"#### {offender.Memory} · {offender.Label} · {offender.QuestionType} · score {offender.Score:0.0} · LongMemEval {offender.Passed} of {offender.Judged} passed"));
                text.Append("* **Question**: ").AppendLine(OneLine(offender.Prompt));
                text.Append("* **Expected**: ").AppendLine(OneLine(offender.ExpectedAnswer));
                text.Append("* **Scores**: ").AppendLine(WorstOffenders.PassScoresLine(offender));
                text.Append(string.Create(CultureInfo.InvariantCulture, $"* **MaaS, pass {offender.LowestPass}, score {offender.LowestScore:0.0}**: ")).AppendLine(OneLine(offender.Response));
                text.Append("* **Judge**: ").AppendLine(OneLine(offender.Judgment));
                text.AppendLine();
            }
        }

        if (analysis.WhyThePassesDiffer.Count > 0 || analysis.Note.Length > 0)
        {
            text.AppendLine("### Why the passes differ");
            if (analysis.WhyThePassesDiffer.Count > 0)
            {
                text.AppendLine("| What differs | Why |").AppendLine("|---|---|");
                foreach (var line in analysis.WhyThePassesDiffer)
                    text.Append("| ").Append(Cell(line.Header)).Append(" | ").Append(Cell(line.Sentence)).AppendLine(" |");
            }
            else
                text.AppendLine(analysis.Note);
            text.AppendLine();
        }
    }

    private static void WriteRuns(StringBuilder text, IReadOnlyList<ReportRun> runs)
    {
        if (runs.Count == 0)
            return;

        text.AppendLine(runs.Count == 1 ? "## Passes" : "## Runs");
        foreach (var run in runs)
        {
            if (runs.Count > 1)
                text.Append("### ").Append(run.RunId).Append(" · ").AppendLine(run.Finding);
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"Started {Utc(run.StartedAt)} · {RunTable.FormatDuration(TimeSpan.FromSeconds(run.DurationSeconds))} · {run.Status} · {run.RunOrder} · answers {AccuracyRanking.ModelName(run.Model)}, judge {AccuracyRanking.ModelName(run.JudgeModel)} · cost answers {CostMoney.Rounded(run.CostAnswersUsd)}, judge {CostMoney.Rounded(run.CostJudgeUsd)}, note {CostMoney.Rounded(run.CostNoteUsd)}"));
            text.AppendLine();
            text.AppendLine("| Pass | Memory | Trial | Status | Score | Accuracy | Answers cost | Judge cost |").AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (var trial in run.Trials)
                text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"| {trial.Pass} | {trial.Memory} | {trial.TrialId} | {trial.Status} | {Score(trial.Score)} | {(trial.AccuracyPercent is { } percent ? $"{percent:0.#}%" : ResponseJudge.Unscored)} | {CostMoney.Rounded(trial.CostAnswersUsd)} | {CostMoney.Rounded(trial.CostJudgeUsd)} |"));
            text.AppendLine();
        }
    }

    // One row per question, each memory's mean score and how many passes the benchmark's judge and Eve's strict judge passed, so the Markdown reads at a glance; every answer, its
    // judgment and what Eve was given stay in the JSON.
    private static void WriteQuestions(StringBuilder text, IReadOnlyList<ReportQuestion> questions)
    {
        if (questions.Count == 0)
            return;

        var memories = questions.SelectMany(question => question.Answers).Select(answer => answer.Memory).Distinct(StringComparer.Ordinal).ToArray();
        text.AppendLine("## Questions");
        text.AppendLine("Each memory's mean score out of 10 over its passes, then how many passes the benchmark's own judge passed, then MaaS's partial credit where it was asked, or how many passes MaaS's strict judge passed before it was. Every answer, its judgment and what MaaS was given are in the JSON saved beside this file.");
        text.AppendLine();
        text.Append("| Question | Type | Asked | Expected | ").Append(string.Join(" | ", memories)).AppendLine(" |");
        text.Append("|---|---|---|---|").Append(string.Concat(memories.Select(_ => "---|"))).AppendLine();
        foreach (var question in questions)
        {
            var cells = memories.Select(memory =>
            {
                var own = question.Answers.Where(answer => answer.Memory == memory).ToArray();
                var scored = own.Where(answer => answer.Score is not null).Select(answer => answer.Score!.Value).ToArray();
                int verdicts = own.Count(answer => answer.BenchmarkPassed is not null);
                int strict = own.Count(answer => answer.StrictPassed is not null);
                var partial = own.Where(answer => answer.Partial is not null).Select(answer => answer.Partial!.Credit).ToArray();
                return scored.Length == 0
                    ? ResponseJudge.Unscored
                    : string.Create(CultureInfo.InvariantCulture, $"{scored.Average():0.0} · {own.Count(answer => answer.BenchmarkPassed == true)} of {verdicts}")
                        + (partial.Length > 0 ? " · partial credit " + new PartialCredit(partial.Average(), [], []).Percent
                            : strict == 0 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $" · strict {own.Count(answer => answer.StrictPassed == true)} of {strict}"));
            });
            text.Append("| ").Append(question.Label).Append(" | ").Append(Cell(question.QuestionType)).Append(" | ").Append(Cell(question.Prompt))
                .Append(" | ").Append(Cell(question.ExpectedAnswer)).Append(" | ").Append(string.Join(" | ", cells)).AppendLine(" |");
        }
        text.AppendLine();
    }

    private static void Row(StringBuilder text, string name, string value)
        => text.Append("| ").Append(name).Append(" | ").Append(Cell(value)).AppendLine(" |");

    private static string Cell(string value) => OneLine(value).Replace("|", "\\|", StringComparison.Ordinal);

    private static string OneLine(string value) => (value ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();

    private static string Score(double? score) => score is { } value ? value.ToString("0.0", CultureInfo.InvariantCulture) : ResponseJudge.Unscored;

    private static string Count(int count, string noun)
        => $"{count.ToString(CultureInfo.InvariantCulture)} {noun}{(count == 1 ? string.Empty : noun.EndsWith('s') ? "es" : "s")}";

    private static string Utc(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
