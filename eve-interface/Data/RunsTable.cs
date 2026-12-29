using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using static maas.Data.KustoText;

namespace maas.Data;

// One state of one run: what was played, by whom and when, how many passes, how it ended, and the note on why its passes differ.
public sealed record RunRow
{
    public string RunId { get; init; } = string.Empty;
    public string EvaluationId { get; init; } = string.Empty;
    public int EvaluationVersion { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public string StartedBy { get; init; } = string.Empty;
    public int Passes { get; init; } = 1;
    public string Model { get; init; } = string.Empty;
    public string JudgeModel { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTimeOffset? EndedAt { get; init; }
    public string Note { get; init; } = string.Empty;
    public decimal? NoteCostUsd { get; init; }
    public DateTimeOffset RecordedAt { get; init; }
}

// The Runs table: a run's queued row written at Play, its finished row written by evaluate-run-step when its last trial ends.
// decision-a-run-is-a-row-of-its-own-beside-its-evaluation
public static class RunsTable
{
    private const string Columns =
        "RunId, EvaluationId, EvaluationVersion, StartedAt, StartedBy, Passes, Model, JudgeModel, Status, EndedAt, Note, NoteCostUsd, RecordedAt";

    // The run as Play queues it, from the trials it is writing in the same moment.
    public static RunRow Queued(IReadOnlyCollection<TrialRow> trials, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(trials);
        var first = trials.First();
        return new RunRow
        {
            RunId = first.RunId,
            EvaluationId = first.EvaluationId,
            EvaluationVersion = first.EvaluationVersion,
            StartedAt = first.StartedAt,
            StartedBy = first.StartedBy,
            Passes = trials.Max(trial => Math.Max(1, trial.RunNumber)),
            Model = first.Model,
            JudgeModel = first.JudgeModel,
            Status = TrialStatuses.Queued,
            RecordedAt = now
        };
    }

    // The run once every trial of it has finished, its status read from them as RunTable reads it, with the note if one was written.
    public static RunRow Finished(IReadOnlyCollection<TrialRow> trials, string note, decimal? noteCostUsd, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(trials);
        var queued = Queued(trials, now);
        return queued with
        {
            StartedAt = trials.Min(trial => trial.StartedAt),
            Status = RunTable.StatusOf(trials.ToArray()),
            EndedAt = now,
            Note = note ?? string.Empty,
            NoteCostUsd = noteCostUsd
        };
    }

    // True when every trial of the run has finished, so the trial finishing now is the run's last.
    public static bool AllFinished(IEnumerable<TrialRow> trials)
        => trials.All(trial => TrialStatuses.IsFinished(trial.Status));

    public static string AppendCommand(RunRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        string values = string.Join(", ",
            KustoText.Quote(row.RunId),
            KustoText.Quote(row.EvaluationId),
            Int(row.EvaluationVersion),
            Time(row.StartedAt),
            KustoText.Quote(row.StartedBy),
            Int(row.Passes),
            KustoText.Quote(row.Model),
            KustoText.Quote(row.JudgeModel),
            KustoText.Quote(row.Status),
            Time(row.EndedAt),
            KustoText.Quote(row.Note),
            Real(row.NoteCostUsd),
            Time(row.RecordedAt));

        return $@".set-or-append {EveTables.Runs} <|
datatable(RunId: string, EvaluationId: string, EvaluationVersion: int, StartedAt: datetime, StartedBy: string, Passes: int, Model: string, JudgeModel: string, Status: string, EndedAt: datetime, Note: string, NoteCostUsd: real, RecordedAt: datetime)
[
    {values}
]";
    }

    // The newest runs of every evaluation, each by its latest row, for read_run when no run is named.
    public static string LatestQuery(int take)
        => $"{EveTables.Runs} | summarize arg_max(RecordedAt, *) by RunId | top {take} by StartedAt desc | project {Columns}";

    // Each listed run's Benchmark Score over its judged answers, the latest judgment of each question of each of its trials, from Trials' run id.
    public static string ScoresQuery(IEnumerable<string> runIds)
        => $"{EveTables.Trials} | extend RunId = tostring(Detail.runId) | where RunId in ({string.Join(", ", runIds.Select(KustoText.Quote))}) | distinct TrialId, RunId"
           + $" | join kind=inner ({EveTables.Judgments} | summarize arg_max(JudgedAt, Verdict) by TrialId, QuestionId) on TrialId"
           + " | summarize Judged = count(), Passed = countif(Verdict) by RunId";

    // "0%", by run id, for each run with a judged answer.
    public static IReadOnlyDictionary<string, string> ReadScores(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => row.Int("Judged") > 0).ToDictionary(
            row => row.Text("RunId") ?? string.Empty,
            row => new PartialCredit((decimal)row.Int("Passed") / row.Int("Judged"), [], []).Percent,
            StringComparer.Ordinal);

    // The latest row of each trial of one run, with the run id any of its rows carries, as TrialTable reads an evaluation's.
    public static string RunTrialsQuery(string runId)
        => $"{EveTables.Trials} | extend RowRunId = tostring(Detail.runId) | summarize arg_max(RecordedAt, *), StickyRunId = take_anyif(RowRunId, isnotempty(RowRunId)) by TrialId | where StickyRunId == {KustoText.Quote(runId)} | project TrialId, EvaluationId, EvaluationVersion, Evaluation = tostring(Evaluation), StartedAt, StartedBy, Model, MemoryType, Status, EndedAt, Detail = tostring(Detail), ParentTrialId, RunNumber, EveBuild, FunctionBuild, InstructionSha256, LearnHeuristicsVersion, BatteryRunId, RecordedAt, StickyRunId";

    public static IReadOnlyList<RunRow> ReadRuns(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new RunRow
        {
            RunId = row.Text("RunId") ?? string.Empty,
            EvaluationId = row.Text("EvaluationId") ?? string.Empty,
            EvaluationVersion = row.Int("EvaluationVersion"),
            StartedAt = row.Time("StartedAt") ?? default,
            StartedBy = row.Text("StartedBy") ?? string.Empty,
            Passes = Math.Max(1, row.Int("Passes")),
            Model = row.Text("Model") ?? string.Empty,
            JudgeModel = row.Text("JudgeModel") ?? string.Empty,
            Status = row.Text("Status") ?? string.Empty,
            EndedAt = row.Time("EndedAt"),
            Note = row.Text("Note") ?? string.Empty,
            NoteCostUsd = row.Number("NoteCostUsd") is { } cost ? (decimal)cost : null,
            RecordedAt = row.Time("RecordedAt") ?? default
        }).ToArray();
}

// The note on why a run's passes differ: one model call on the run's Judge model that reads every answer and judgment side by side and votes on
// nothing.
public static class RunNote
{
    public const string Caller = "note";
    public const int MaxTokens = 500;

    public static ModelPrompt Instruction { get; } = new("Note Run", "Says why the same question scored differently from one pass to the next.", JobModels.Judge,
        "You read one run of an evaluation: the same questions answered several times by each memory, once per pass, each answer with the judge's score and reasons. " +
        "Say what differs between the passes of each memory that explains the spread of its scores, naming the passes. " +
        "Do not score anything again, and do not say which memory is better. " +
        "Answer only in standard bullets, at most five, most important first, each a short bold header, a colon, then one simple sentence, exactly in this form: " +
        "* **Bullet header**: Bullet sentence. " +
        "No text before or after the bullets, no sub-bullets.") { Caller = Caller };

    // The note's bullets as header and sentence, for the page to set the header in bold; empty for a note written before bullets, which is shown as
    // it was.
    public static IReadOnlyList<(string Header, string Sentence)> Bullets(string? note)
    {
        var lines = (note ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var bullets = new List<(string Header, string Sentence)>();
        foreach (string line in lines)
        {
            var match = System.Text.RegularExpressions.Regex.Match(line, @"^[*\-]\s+\*\*(?<header>[^*]+?)\*\*\s*:?\s*(?<sentence>.+)$");
            if (!match.Success)
                return [];
            bullets.Add((match.Groups["header"].Value.Trim().TrimEnd(':'), match.Groups["sentence"].Value.Trim()));
        }
        return bullets;
    }

    // Each question once, then each memory's answer in each pass with its judgment; the trial ids map each answer to its memory and pass.
    public static string BuildPrompt(IReadOnlyList<RunQuestion> questions, IReadOnlyCollection<TrialRow> trials)
    {
        ArgumentNullException.ThrowIfNull(questions);
        ArgumentNullException.ThrowIfNull(trials);
        var byTrial = trials.ToDictionary(trial => trial.TrialId, StringComparer.Ordinal);
        var text = new StringBuilder();
        foreach (var question in questions)
        {
            text.Append("Question ").Append(question.Number.ToString(CultureInfo.InvariantCulture)).Append(": ").AppendLine(question.Prompt);
            text.Append("Expected answer: ").AppendLine(question.ExpectedAnswer);
            foreach (var answer in question.Answers
                .OrderBy(answer => answer.MemoryLabel, StringComparer.Ordinal)
                .ThenBy(answer => byTrial.TryGetValue(answer.TrialId, out var trial) ? trial.RunNumber : 0))
            {
                int pass = byTrial.TryGetValue(answer.TrialId, out var trial) ? Math.Max(1, trial.RunNumber) : 1;
                text.Append("- ").Append(answer.MemoryLabel).Append(", pass ").Append(pass.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
                text.Append("  Answer: ").AppendLine(answer.Response);
                text.Append("  Judgment: ").AppendLine(answer.Judgment);
                if (answer.JudgmentDetail.Length > 0)
                    text.Append("  Reasons: ").AppendLine(answer.JudgmentDetail);
            }
            text.AppendLine();
        }
        return text.ToString().TrimEnd();
    }

    // A run of one pass has nothing to compare, so it gets no note.
    public static bool Wanted(IReadOnlyCollection<TrialRow> trials)
        => trials.Select(trial => Math.Max(1, trial.RunNumber)).Distinct().Count() > 1;
}
