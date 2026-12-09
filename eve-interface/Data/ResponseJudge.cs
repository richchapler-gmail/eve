using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// How one benchmark answer is graded: one model call, blind to the trial, returning LongMemEval's own yes or no and four criteria scored 0 to 3 with a reason each.
// eve-documentation/DECISIONS.md#decision-the-response-judge-grades-each-benchmark-answer-once
public static class ResponseJudge
{
    // Changed whenever the instruction or the anchors change, so judgments made under different rubrics are never compared as one.
    public const string RubricVersion = "v3-2026-11-27";

    // The Costs row's Caller, so what the judge spends is read apart from what the answers spent.
    public const string Caller = "judge";

    // The Judge seat's family until a person picks one on Configure, Models; deliberately not the catalog's default, so moving the baseline does not move the judge.
    // Every evaluation that names no judge is judged by Sonnet, the answering family included, on the owner's word to spend on Sonnet alone for now.
    public const string DefaultFamily = "Sonnet";

    // Why a Judge step of a trial queued before the Judge seat existed is skipped rather than run on a model nobody chose. The judge a new evaluation
    // starts with: the Judge seat's, unless that is the family that answers, then the first other family, so no model grades its own answers. The owner
    // told the 8599 committee-style review on 2026-12-05 that the judge is never the responder; this makes it the default.
    public static string IndependentFamily(string judge, string answering, IReadOnlyList<string> families)
        => !string.Equals(judge, answering, StringComparison.OrdinalIgnoreCase)
            ? judge
            : families.FirstOrDefault(family => !string.Equals(family, answering, StringComparison.OrdinalIgnoreCase)) ?? judge;

    public const string NoJudgeModel = "this trial carries no judge model, because it was queued before the Judge seat existed; queue it again to judge it";

    public const int MaxTokens = 1024;
    public const int HighestScore = 3;

    public const string Accuracy = "accuracy";
    public const string Depth = "depth";
    public const string Groundedness = "groundedness";
    public const string Concision = "concision";

    public static readonly IReadOnlyList<string> Criteria = [Accuracy, Depth, Groundedness, Concision];

    // The anchors are the rubric; the benchmark check is the question's benchmark's own prompt, and the strict check is Eve's, both in the one call.
    public static readonly string Instruction = string.Join("\n", new[]
    {
        "You grade one response to one question against the question's correct answer and the user's history, every session the question is asked of. You are not told who or what wrote the response.",
        "Do four things and reply with one JSON object and nothing else.",
        "",
        "1. The benchmark check. Decide it exactly as it asks, and put its answer in \"verdict\": \"yes\" for yes or CORRECT, \"no\" for no or WRONG. Ignore any reply format the benchmark check names; this reply's shape is below.",
        "",
        "2. The strict check, in \"strict\": \"yes\" only if the response gives every part of the correct answer and claims nothing about the user that the history contradicts or does not hold; otherwise \"no\". A partial answer is \"no\" however generous the benchmark check is.",
        "",
        "3. The partial credit, in \"partial\": \"credit\" the share of the correct answer's parts the response gives, from 0 to 1; \"missed\" each part of the correct answer it leaves out, in a few words; \"wrong\" each thing it gives as part of the answer that is not. An answer with one part has a credit of 0 or 1.",
        "",
        "4. Score four criteria from 0 to 3, each with one short sentence of reason. Length earns nothing on any criterion.",
        "- accuracy: 3 the response gives the correct answer (for an unanswerable question, it says the information is not available); 2 the correct answer with a wrong detail beside it; 1 partly correct; 0 wrong, missing, or an answer invented for an unanswerable question.",
        "- depth: 3 it carries everything the correct answer needs; 2 it misses a minor part; 1 it misses a major part; 0 it carries none of it.",
        "- groundedness: 3 it states nothing about the user or their past that the history, the question and the correct answer do not support; 2 one unsupported minor detail; 1 an unsupported claim that matters; 0 it invents the answer. A detail the history holds is grounded, though the correct answer does not name it.",
        "- concision: 3 it answers directly with nothing extra; 2 a little extra; 1 padded, such as restating the question or offering more help; 0 the answer is buried.",
        "",
        "Reply in exactly this shape:",
        "{\"verdict\": \"yes\", \"strict\": \"yes\", \"partial\": {\"credit\": 1, \"missed\": [], \"wrong\": []}, \"accuracy\": {\"score\": 3, \"reason\": \"...\"}, \"depth\": {\"score\": 3, \"reason\": \"...\"}, \"groundedness\": {\"score\": 3, \"reason\": \"...\"}, \"concision\": {\"score\": 3, \"reason\": \"...\"}}"
    });

    public const string LongMemEvalJudge = "LongMemEval";
    public const string LoCoMoJudge = "LoCoMo";

    // Whose judge grades a question: LoCoMo's own for LoCoMo, except its adversarial questions, which Mem0 left out and LongMemEval's abstention
    // prompt grades; every other benchmark is LongMemEval's until its published method is written here.
    public static string BenchmarkJudge(string questionId, bool isAbstention)
        => !isAbstention && ContestedQuestionsTable.SourceOf(questionId) == LoCoMoConversion.Benchmark ? LoCoMoJudge : LongMemEvalJudge;

    // Mem0's LoCoMo judge, ACCURACY_PROMPT in evaluation/metrics/llm_judge.py of mem0ai/mem0 at commit aae5989, as written; Apache License 2.0,
    // Copyright Mem0. The published LoCoMo bars were graded with it. eve-documentation/DECISIONS.md#decision-each-answer-gets-its-benchmarks-verdict-and-eves-strict-one
    public const string LoCoMoJudgePrompt = """
        Your task is to label an answer to a question as ’CORRECT’ or ’WRONG’. You will be given the following data:
            (1) a question (posed by one user to another user), 
            (2) a ’gold’ (ground truth) answer, 
            (3) a generated answer
        which you will score as CORRECT/WRONG.

        The point of the question is to ask about something one user should know about the other user based on their prior conversations.
        The gold answer will usually be a concise and short answer that includes the referenced topic, for example:
        Question: Do you remember what I got the last time I went to Hawaii?
        Gold answer: A shell necklace
        The generated answer might be much longer, but you should be generous with your grading - as long as it touches on the same topic as the gold answer, it should be counted as CORRECT. 

        For time related questions, the gold answer will be a specific date, month, year, etc. The generated answer might be much longer or use relative time references (like "last Tuesday" or "next month"), but you should be generous with your grading - as long as it refers to the same date or time period as the gold answer, it should be counted as CORRECT. Even if the format differs (e.g., "May 7th" vs "7 May"), consider it CORRECT if it's the same date.

        Now it's time for the real question:
        Question: {question}
        Gold answer: {gold_answer}
        Generated answer: {generated_answer}

        First, provide a short (one sentence) explanation of your reasoning, then finish with CORRECT or WRONG. 
        Do NOT include both CORRECT and WRONG in your response, or it will break the evaluation script.

        Just return the label CORRECT or WRONG in a json format with the key as "label".
        """;

    // The benchmark check the judge named is sent: Mem0's prompt for LoCoMo, else LongMemEval's for the question's type.
    public static string BenchmarkCheck(string judge, string questionType, bool isAbstention, string question, string answer, string response)
        => judge == LoCoMoJudge
            ? LoCoMoJudgePrompt.Replace("{question}", question, StringComparison.Ordinal).Replace("{gold_answer}", answer, StringComparison.Ordinal).Replace("{generated_answer}", response, StringComparison.Ordinal)
            : LongMemEvalCheck(questionType, isAbstention, question, answer, response);

    // LongMemEval's judge prompt for each question type, as src/evaluation/evaluate_qa.py in xiaowu0162/LongMemEval writes it, so the verdict is the benchmark's.
    // Those prompts are MIT licensed, Copyright (c) 2024 Di Wu.
    public static string LongMemEvalCheck(string questionType, bool isAbstention, string question, string answer, string response)
    {
        if (isAbstention)
            return $"I will give you an unanswerable question, an explanation, and a response from a model. Please answer yes if the model correctly identifies the question as unanswerable. The model could say that the information is incomplete, or some other information is given but the asked information is not.\n\nQuestion: {question}\n\nExplanation: {answer}\n\nModel Response: {response}\n\nDoes the model correctly identify the question as unanswerable? Answer yes or no only.";

        const string Opening = "I will give you a question, a correct answer, and a response from a model. Please answer yes if the response contains the correct answer. Otherwise, answer no.";
        const string Steps = " If the response is equivalent to the correct answer or contains all the intermediate steps to get the correct answer, you should also answer yes. If the response only contains a subset of the information required by the answer, answer no.";

        return questionType switch
        {
            "temporal-reasoning" => $"{Opening}{Steps} In addition, do not penalize off-by-one errors for the number of days. If the question asks for the number of days/weeks/months, etc., and the model makes off-by-one errors (e.g., predicting 19 days when the answer is 18), the model's response is still correct. \n\nQuestion: {question}\n\nCorrect Answer: {answer}\n\nModel Response: {response}\n\nIs the model response correct? Answer yes or no only.",
            "knowledge-update" => $"{Opening} If the response contains some previous information along with an updated answer, the response should be considered as correct as long as the updated answer is the required answer.\n\nQuestion: {question}\n\nCorrect Answer: {answer}\n\nModel Response: {response}\n\nIs the model response correct? Answer yes or no only.",
            "single-session-preference" => $"I will give you a question, a rubric for desired personalized response, and a response from a model. Please answer yes if the response satisfies the desired response. Otherwise, answer no. The model does not need to reflect all the points in the rubric. The response is correct as long as it recalls and utilizes the user's personal information correctly.\n\nQuestion: {question}\n\nRubric: {answer}\n\nModel Response: {response}\n\nIs the model response correct? Answer yes or no only.",
            _ => $"{Opening}{Steps} \n\nQuestion: {question}\n\nCorrect Answer: {answer}\n\nModel Response: {response}\n\nIs the model response correct? Answer yes or no only."
        };
    }

    // The question's sessions in order, each opened by its date, each line its speaker's name where the benchmark gives one.
    public static string HistoryText(IReadOnlyList<LongMemEvalExchange> exchanges, SpeakerNames? speakers)
    {
        string user = speakers?.User is { Length: > 0 } named ? named : "User";
        string assistant = speakers?.Assistant is { Length: > 0 } other ? other : "Assistant";
        var lines = new List<string>();
        foreach (var exchange in exchanges ?? [])
        {
            if (exchange.ExchangeNumber == 1)
            {
                if (lines.Count > 0)
                    lines.Add(string.Empty);
                lines.Add(LongMemEvalHistory.SessionDateLine(exchange.SessionDate));
            }
            if (exchange.Prompt.Trim().Length > 0)
                lines.Add($"{user}: {exchange.Prompt.Trim()}");
            if (exchange.Response.Trim().Length > 0)
                lines.Add($"{assistant}: {exchange.Response.Trim()}");
        }
        return string.Join("\n", lines);
    }

    // The one prompt the judge is sent: the benchmark check as its benchmark wrote it, then the history and the same three texts again for the criteria.
    // Nothing names the trial, its memory or its model; eve-documentation/DECISIONS.md#decision-the-response-judge-grades-each-benchmark-answer-once
    public static string BuildPrompt(JudgeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return string.Join("\n", new[]
        {
            "<benchmark_check>",
            BenchmarkCheck(BenchmarkJudge(request.QuestionId, request.IsAbstention), request.QuestionType, request.IsAbstention, request.Question, request.ExpectedAnswer, request.Response),
            "</benchmark_check>",
            "",
            request.IsAbstention ? "The question is unanswerable from the user's history; the correct answer explains why." : "The question is answerable from the user's history.",
            request.History.Length > 0 ? $"<history>\n{request.History}\n</history>" : "The history could not be read, so judge groundedness by the question and the correct answer alone.",
            $"<question>{request.Question}</question>",
            $"<correct_answer>{request.ExpectedAnswer}</correct_answer>",
            $"<response>{request.Response}</response>"
        });
    }

    // The verdict and the four scores, or null with what was wrong; anything outside the shape is refused rather than guessed at.
    public static JudgmentScores? Parse(string? text, out string problem)
    {
        problem = string.Empty;
        string body = (text ?? string.Empty).Trim();
        int start = body.IndexOf('{');
        int end = body.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            problem = "the judge's reply held no JSON object";
            return null;
        }

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(body[start..(end + 1)]) as JsonObject;
        }
        catch (JsonException exception)
        {
            problem = "the judge's reply was not JSON: " + exception.Message;
            return null;
        }

        if (root is null)
        {
            problem = "the judge's reply was not a JSON object";
            return null;
        }

        bool? verdict = (root["verdict"] as JsonValue)?.TryGetValue(out string? said) == true
            ? said?.Trim().ToLowerInvariant() switch { "yes" => true, "no" => false, _ => null }
            : null;
        if (verdict is null)
        {
            problem = "the judge's verdict was not \"yes\" or \"no\"";
            return null;
        }

        bool? strict = (root["strict"] as JsonValue)?.TryGetValue(out string? strictSaid) == true
            ? strictSaid?.Trim().ToLowerInvariant() switch { "yes" => true, "no" => false, _ => null }
            : null;
        if (strict is null)
        {
            problem = "the judge's strict check was not \"yes\" or \"no\"";
            return null;
        }

        var scores = new List<CriterionScore>();
        foreach (string criterion in Criteria)
        {
            if (root[criterion] is not JsonObject entry
                || entry["score"] is not JsonValue scoreValue
                || !scoreValue.TryGetValue(out int score)
                || score < 0 || score > HighestScore)
            {
                problem = $"the judge gave {criterion} no whole score from 0 to {HighestScore}";
                return null;
            }

            string reason = (entry["reason"] as JsonValue)?.TryGetValue(out string? given) == true ? given?.Trim() ?? string.Empty : string.Empty;
            scores.Add(new CriterionScore(criterion, score, reason));
        }

        return new JudgmentScores(verdict.Value, scores, strict.Value) { Partial = PartialCredit.From(root["partial"]) };
    }

    // The judgment as the Judge step's Stages carries it, read back by Trials.
    public static JsonObject ToStages(Judgment judgment)
    {
        ArgumentNullException.ThrowIfNull(judgment);
        var criteria = new JsonObject();
        foreach (var score in judgment.Scores?.Scores ?? [])
            criteria[score.Criterion] = new JsonObject { ["score"] = score.Score, ["reason"] = score.Reason };

        return new JsonObject
        {
            ["questionStepNumber"] = judgment.QuestionStepNumber,
            ["questionId"] = judgment.QuestionId,
            ["questionType"] = judgment.QuestionType,
            ["isAbstention"] = judgment.IsAbstention,
            ["verdict"] = judgment.Scores is { } scores ? scores.Verdict : null,
            ["strict"] = judgment.Scores?.Strict,
            ["partial"] = judgment.Scores?.Partial?.ToJson(),
            ["benchmarkJudge"] = judgment.BenchmarkJudge,
            ["criteria"] = criteria,
            ["judgeModel"] = judgment.JudgeModel,
            ["rubricVersion"] = judgment.RubricVersion,
            ["costUsd"] = judgment.CostUsd is decimal cost ? JsonValue.Create(cost) : null
        };
    }

    // The judgment a Judge step row holds, or null for any other row.
    public static Judgment? FromStages(TrialStepRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.StepKind != EvaluationStepKind.Judge || row.StagesJson.Length == 0)
            return null;

        JsonObject? stages;
        try
        {
            stages = JsonNode.Parse(row.StagesJson) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }

        if (stages?["judgment"] is not JsonObject held)
            return null;

        JudgmentScores? scores = null;
        if (held["verdict"] is JsonValue verdictValue && verdictValue.TryGetValue(out bool verdict) && held["criteria"] is JsonObject criteria)
        {
            var read = Criteria
                .Select(name => criteria[name] is JsonObject entry && entry["score"] is JsonValue value && value.TryGetValue(out int score)
                    ? new CriterionScore(name, score, (entry["reason"] as JsonValue)?.TryGetValue(out string? reason) == true ? reason ?? string.Empty : string.Empty)
                    : null)
                .ToArray();
            bool? strict = held["strict"] is JsonValue strictValue && strictValue.TryGetValue(out bool strictly) ? strictly : null;
            if (read.All(score => score is not null))
                scores = new JudgmentScores(verdict, read.Select(score => score!).ToArray(), strict) { Partial = PartialCredit.From(held["partial"]) };
        }

        decimal? cost = held["costUsd"] is JsonValue costValue && costValue.TryGetValue(out decimal usd) ? usd : null;

        return new Judgment
        {
            TrialId = row.TrialId,
            StepNumber = row.StepNumber,
            Attempt = row.Attempt,
            QuestionStepNumber = held["questionStepNumber"] is JsonValue number && number.TryGetValue(out int step) ? step : 0,
            QuestionId = Text(held, "questionId"),
            QuestionType = Text(held, "questionType"),
            IsAbstention = held["isAbstention"] is JsonValue flag && flag.TryGetValue(out bool abstention) && abstention,
            Scores = scores,
            JudgeModel = Text(held, "judgeModel"),
            // A judgment from before the benchmark's own judges was graded by LongMemEval's prompt, whatever its benchmark.
            BenchmarkJudge = Text(held, "benchmarkJudge") is { Length: > 0 } judge ? judge : LongMemEvalJudge,
            RubricVersion = Text(held, "rubricVersion"),
            CostUsd = cost,
            Error = row.Error,
            JudgedAt = row.EndedAt ?? row.RecordedAt
        };
    }

    // What an answer shows when nothing graded it yet, or the judgment could not be made; the reason is on hover; pending, since unscored would read as a choice made.
    public const string Unscored = "pending";

    // The composite: the four criteria summed, out of HighestCompositeScore.
    public static int HighestCompositeScore => HighestScore * Criteria.Count;

    public static int Composite(JudgmentScores scores)
    {
        ArgumentNullException.ThrowIfNull(scores);
        return scores.Scores.Sum(score => score.Score);
    }

    // Shown on a 0 to 10 scale, whatever the criteria add up to, so a criterion added later moves the divisor and not the ruler; one decimal, the most the judge's whole points support.
    // The composite itself is stored as summed, in Judgments.Score.
    public const double ShownScale = 10;

    public static double OutOfTen(double composite) => composite * ShownScale / HighestCompositeScore;

    // One criterion's 0 to 3 on the same ten as the score: 2 is "6.7", so every number on the page is read on one scale.
    public static string CriterionText(int score)
        => (score * ShownScale / HighestScore).ToString("0.0", CultureInfo.InvariantCulture);

    // "4.2": the score alone, where the page already says it is out of ten.
    public static string ScoreText(double composite)
        => OutOfTen(composite).ToString("0.0", CultureInfo.InvariantCulture);

    public static string OutOfTenText(double composite)
        => $"{OutOfTen(composite).ToString("0.0", CultureInfo.InvariantCulture)}/{ShownScale.ToString("0", CultureInfo.InvariantCulture)}";

    // "Score 8.3 · accuracy 3 · depth 2 · groundedness 3 · concision 2 · LoCoMo's judge yes · strict no · $0.0040", or Unscored.
    public static string Summary(Judgment judgment)
    {
        ArgumentNullException.ThrowIfNull(judgment);
        if (judgment.Scores is not { } scores)
            return Unscored;

        string cost = judgment.CostUsd is decimal usd ? " · $" + usd.ToString("0.0000", CultureInfo.InvariantCulture) : string.Empty;
        return $"Score {ScoreText(Composite(scores))} · "
            + string.Join(" · ", scores.Scores.Select(score => $"{score.Criterion} {score.Score.ToString(CultureInfo.InvariantCulture)}"))
            + $" · {judgment.BenchmarkJudge}'s judge {(scores.Verdict ? "yes" : "no")}"
            + (scores.Strict is bool strict ? $" · strict {(strict ? "yes" : "no")}" : string.Empty)
            + (scores.Partial is { } partial ? " · partial credit " + partial.Percent : string.Empty)
            + cost;
    }

    // Every criterion's reason on its own line, for the summary's tooltip; an unscored answer says why instead. What each criterion is
    // called on a page and in a report, one set of terms for the pages and the dissertation alike; accuracy reads As Expected, since it
    // scores the answer against the expected one.
    public static string ShownName(string criterion) => criterion switch
    {
        Accuracy => "As Expected",
        Depth => "Depth",
        Groundedness => "Groundedness",
        Concision => "Concision",
        _ => criterion
    };

    public static string Reasons(Judgment judgment)
    {
        ArgumentNullException.ThrowIfNull(judgment);
        if (judgment.Scores is null)
            return "Not judged: " + (judgment.Error.Length > 0 ? judgment.Error : "no judgment came back");

        var lines = judgment.Scores.Scores.Select(score => $"{score.Criterion} {score.Score.ToString(CultureInfo.InvariantCulture)}: {score.Reason}").ToList();
        lines.Add($"Judged by {(judgment.JudgeModel.Length > 0 ? judgment.JudgeModel : "an unrecorded model")} under rubric {judgment.RubricVersion}");
        return string.Join("\n", lines);
    }

    // One row of Judgments; a judgment that could not be read keeps its row, with null scores and the error, so a gap is never silent.
    public static JudgmentCapture BuildRecord(Judgment judgment)
    {
        ArgumentNullException.ThrowIfNull(judgment);
        var reasons = new JsonObject();
        foreach (var score in judgment.Scores?.Scores ?? [])
            reasons[score.Criterion] = score.Reason;
        // Partial Credit rides in Reasons, a dynamic column already there, so the table's columns stay as they are.
        if (judgment.Scores?.Partial is { } partial)
            reasons["partial"] = partial.ToJson();

        return new JudgmentCapture(
            judgment.JudgedAt,
            judgment.TrialId,
            judgment.StepNumber,
            judgment.Attempt,
            judgment.QuestionStepNumber,
            judgment.QuestionId,
            judgment.QuestionType,
            judgment.IsAbstention,
            judgment.Scores?.Verdict,
            judgment.Scores is { } summed ? Composite(summed) : null,
            ScoreOf(judgment, Accuracy),
            ScoreOf(judgment, Depth),
            ScoreOf(judgment, Groundedness),
            ScoreOf(judgment, Concision),
            reasons,
            judgment.JudgeModel,
            judgment.RubricVersion,
            judgment.CostUsd,
            ParsedOrNull(judgment.TokensJson),
            judgment.Error,
            judgment.BenchmarkJudge,
            judgment.Scores?.Strict);
    }

    private static int? ScoreOf(Judgment judgment, string criterion)
        => judgment.Scores?.Scores.FirstOrDefault(score => score.Criterion == criterion)?.Score;

    // The tokens as the object they were written as, or null where there were none or they do not parse, as parse_json read them.
    private static JsonNode? ParsedOrNull(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonNode.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string Text(JsonObject owner, string name)
        => owner[name] is JsonValue value && value.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;
}

// What the judge is shown: the question, its type, whether it is answerable, the expected answer, the response and the question's whole history. Nothing about the trial.
public sealed record JudgeRequest(string QuestionId, string QuestionType, bool IsAbstention, string Question, string ExpectedAnswer, string Response, string History = "");

public sealed record CriterionScore(string Criterion, int Score, string Reason);

// The benchmark's yes or no, and the four criteria in ResponseJudge.Criteria's order; Partial is null for a judgment made before it was asked.
public sealed record JudgmentScores(bool Verdict, IReadOnlyList<CriterionScore> Scores, bool? Strict = null)
{
    public PartialCredit? Partial { get; init; }
}

// The share of the expected answer's parts a response gives, what it left out and what it gave that is not part of it.
public sealed record PartialCredit(decimal Credit, IReadOnlyList<string> Missed, IReadOnlyList<string> Wrong)
{
    public string Percent => Math.Round(Credit * 100, 0, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "%";

    // "Partial Credit: 50% · Missed: England", with "· Wrong: France" when the response gave something that is not part of the answer.
    public string Line
        => "Partial Credit: " + Percent
           + (Missed.Count > 0 ? " · Missed: " + string.Join(", ", Missed) : string.Empty)
           + (Wrong.Count > 0 ? " · Wrong: " + string.Join(", ", Wrong) : string.Empty);

    public JsonObject ToJson() => new()
    {
        ["credit"] = JsonValue.Create(Credit),
        ["missed"] = new JsonArray(Missed.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray()),
        ["wrong"] = new JsonArray(Wrong.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray())
    };

    // Null when the reply has no partial credit, or its credit is not a number from 0 to 1, so an older reply is read as it was.
    public static PartialCredit? From(JsonNode? node)
    {
        if (node is not JsonObject held || held["credit"] is not JsonValue value || !value.TryGetValue(out decimal credit) || credit < 0 || credit > 1)
            return null;
        static IReadOnlyList<string> Items(JsonNode? list)
            => list is JsonArray array
                ? array.Select(item => item is JsonValue text && text.TryGetValue(out string? said) ? said?.Trim() ?? string.Empty : string.Empty).Where(item => item.Length > 0).ToArray()
                : [];
        return new PartialCredit(credit, Items(held["missed"]), Items(held["wrong"]));
    }
}

// What the judge's one model call came back with; Ok is false when no reply came, and Text is the reply as written.
public sealed record JudgeReply(bool Ok, string Text, string Model, string TokensJson, decimal? CostUsd, string Error);

// One graded answer: which trial and step it grades, the scores or null when none could be read, and what grading it cost.
public sealed record Judgment
{
    public string TrialId { get; init; } = string.Empty;
    public int StepNumber { get; init; }
    public int Attempt { get; init; } = 1;
    public int QuestionStepNumber { get; init; }
    public string QuestionId { get; init; } = string.Empty;
    public string QuestionType { get; init; } = string.Empty;
    public bool IsAbstention { get; init; }
    public JudgmentScores? Scores { get; init; }
    public string JudgeModel { get; init; } = string.Empty;
    public string RubricVersion { get; init; } = ResponseJudge.RubricVersion;
    public string BenchmarkJudge { get; init; } = ResponseJudge.LongMemEvalJudge;
    public decimal? CostUsd { get; init; }
    public string TokensJson { get; init; } = string.Empty;
    public string Error { get; init; } = string.Empty;
    public DateTimeOffset JudgedAt { get; init; }
}
