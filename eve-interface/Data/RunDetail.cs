using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One run as the web's Run tab draws it, as the desktop's Run tab did: each memory's tally, then each question, misses first, with every
// answer's response, verdict, judges' line, criteria and Packed Prompt, as data rather than read_run's text.
public static class RunDetail
{
    public const string FunctionName = "get_run_detail";

    public static JsonObject Build(string runId, IReadOnlyList<TrialRow> trials, IReadOnlyList<RunQuestion> questions)
    {
        ArgumentNullException.ThrowIfNull(trials);
        ArgumentNullException.ThrowIfNull(questions);
        var tallies = new JsonArray();
        foreach (var memory in questions.SelectMany(question => question.Answers).GroupBy(answer => answer.MemoryLabel, StringComparer.Ordinal))
            tallies.Add(new JsonObject { ["memory"] = memory.Key, ["line"] = RunReview.Tally(memory) });

        return new JsonObject
        {
            ["runId"] = runId,
            ["trials"] = new JsonArray(trials.Select(trial => (JsonNode)new JsonObject
            {
                ["trialId"] = trial.TrialId,
                ["status"] = trial.Status,
                ["memory"] = RunTable.MemoryLabel(trial.MemoryType),
                ["model"] = trial.Model,
                ["ended"] = trial.EndedAt?.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) ?? string.Empty,
                ["reason"] = trial.Reason
            }).ToArray()),
            ["tallies"] = tallies,
            ["questions"] = new JsonArray(MissesFirst(questions).Select(Question).ToArray())
        };
    }

    // A question any answer missed comes before every question all answers matched, each group in the run's order, so what needs reading is on top.
    public static IReadOnlyList<RunQuestion> MissesFirst(IReadOnlyList<RunQuestion> questions)
        => questions.OrderBy(question => question.Answers.Any(answer => answer.BenchmarkPassed == false) ? 0 : 1).ThenBy(question => question.Number).ToArray();

    private static JsonNode Question(RunQuestion question) => new JsonObject
    {
        ["number"] = question.Number,
        ["questionId"] = question.QuestionId,
        ["questionType"] = question.QuestionType,
        ["prompt"] = question.Prompt.Trim(),
        ["expected"] = question.ExpectedAnswer.Trim(),
        ["missed"] = question.Answers.Any(answer => answer.BenchmarkPassed == false),
        ["answers"] = new JsonArray(question.Answers.Select(answer => (JsonNode)new JsonObject
        {
            ["memory"] = answer.MemoryLabel,
            ["status"] = answer.Status,
            ["response"] = MarkdownPlainText.Strip(answer.Response).Trim(),
            ["outcome"] = RunReview.Outcome(answer.BenchmarkPassed),
            ["judges"] = RunReview.Judges(answer),
            ["judgment"] = answer.Judgment,
            ["criteria"] = new JsonArray(answer.Criteria.Select(criterion => (JsonNode)new JsonObject
            {
                ["criterion"] = criterion.Criterion,
                ["score"] = criterion.Score,
                ["reason"] = criterion.Reason
            }).ToArray()),
            ["packedPrompt"] = answer.PackedPrompt,
            ["trialId"] = answer.TrialId,
            ["thumb"] = answer.Thumb,
            ["seconds"] = answer.Seconds,
            ["costUsd"] = answer.CostUsd,
            ["error"] = answer.Error.Length > 0 ? answer.Error : answer.EnrichError
        }).ToArray())
    };
}
