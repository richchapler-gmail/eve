using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What the web interface's Benchmarks page reads: each set, how many of its questions are loaded and staged; a page of a set's questions with
// each one's contest standing; and how a set's questions are dealt into the question sets.
public static class BenchmarkAnswer
{
    public const string ListFunctionName = "list_benchmarks";
    public const string GetQuestionsFunctionName = "get_questions";
    public const string GetQuestionSetsFunctionName = "get_question_sets";
    public const string SetContestFunctionName = "set_contest";
    public const string AddQuestionSetVersionFunctionName = "add_question_set_version";

    public static string? Flavor(JsonObject body)
    {
        string? id = body["flavor"] is JsonValue value && value.TryGetValue(out string? text) ? text?.Trim() : null;
        return LongMemEvalPublication.Flavors.Any(flavor => flavor.Id == id) ? id : null;
    }

    // Each set in its own order: what it is, how many questions its publication holds, how many are loaded and from which revision, and how many staged.
    public static JsonObject List(IReadOnlyList<KustoRow> loaded, IReadOnlyList<KustoRow> ready)
    {
        var loadedBy = loaded.GroupBy(row => row.Text("Flavor") ?? string.Empty).ToDictionary(group => group.Key, group => group.ToList());
        var readyBy = ready.ToDictionary(row => row.Text("Flavor") ?? string.Empty, row => row.Int("Ready"));
        return new JsonObject
        {
            ["benchmarks"] = new JsonArray(LongMemEvalPublication.Flavors.Select(flavor => (JsonNode?)new JsonObject
            {
                ["id"] = flavor.Id, ["title"] = flavor.Title, ["benchmark"] = flavor.Benchmark, ["description"] = flavor.Description,
                ["base"] = flavor.IsBase, ["published"] = flavor.PublishedQuestions,
                ["loaded"] = loadedBy.TryGetValue(flavor.Id, out var rows) ? rows.Sum(row => row.Int("Questions")) : 0,
                ["revision"] = rows is null ? string.Empty : string.Join(", ", rows.Select(row => row.Text("Revision") ?? string.Empty)),
                ["staged"] = readyBy.GetValueOrDefault(flavor.Id),
            }).ToArray()),
        };
    }

    // A page of a set's questions, narrowed by type, search and whether contested ones and uncontested ones are shown, each with its answer and
    // where its contest stands, as the desktop's Questions page drew them.
    public static JsonObject Questions(IReadOnlyList<LongMemEvalQuestion> questions, IReadOnlyDictionary<string, ContestStanding> standings, JsonObject body)
    {
        string search = body["search"] is JsonValue value && value.TryGetValue(out string? text) ? text?.Trim() ?? string.Empty : string.Empty;
        int page = body["page"] is JsonValue number && number.TryGetValue(out int given) ? Math.Max(given, 0) : 0;
        bool Shows(string name) => body[name] is not JsonValue flag || !flag.TryGetValue(out bool shown) || shown;
        var matched = QuestionList.Shown(questions, standings, Shows("uncontested"), Shows("contested"), search);
        int contested = questions.Count(question => QuestionList.IsContested(question.QuestionId, standings));
        return new JsonObject
        {
            ["questions"] = new JsonArray(matched.Skip(page * Paging.RowsPerPage).Take(Paging.RowsPerPage).Select(question =>
            {
                standings.TryGetValue(question.QuestionId, out var standing);
                return (JsonNode?)new JsonObject
                {
                    ["id"] = question.QuestionId, ["type"] = question.QuestionType, ["abstention"] = question.IsAbstention,
                    ["question"] = question.Question, ["answer"] = question.Answer, ["date"] = question.QuestionDate, ["turns"] = question.TurnCount,
                    ["contested"] = standing?.Contested ?? false, ["contestedBecause"] = standing?.Contested == true ? standing.Because : string.Empty,
                    ["standing"] = ContestedQuestionsTable.StandingLine(standing),
                };
            }).ToArray()),
            ["types"] = new JsonArray(questions.Select(question => question.QuestionType).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(type => (JsonNode?)type).ToArray()),
            ["total"] = matched.Count,
            ["countLine"] = string.Create(CultureInfo.InvariantCulture, $"{questions.Count:N0} questions · {contested:N0} contested · {questions.Count - contested:N0} in play")
                + (matched.Count == questions.Count ? string.Empty : string.Create(CultureInfo.InvariantCulture, $" · showing {matched.Count:N0}")),
            ["page"] = page,
            ["pages"] = Math.Max(1, (matched.Count + Paging.RowsPerPage - 1) / Paging.RowsPerPage),
        };
    }

    // How a set's questions are dealt into the question sets at the version asked, else the latest: each stratum, how many the benchmark holds,
    // its share, how many each set takes and how many are left over, and each set's questions under its strata, as the desktop's page drew them.
    public static JsonObject QuestionSets(IReadOnlyList<LongMemEvalQuestion> questions, IReadOnlyList<string> versions, string? asked = null)
    {
        var ordered = LongMemEvalQuestionSets.Ordered(versions);
        string version = asked is { Length: > 0 } && ordered.Contains(asked) ? asked : ordered.LastOrDefault() ?? LongMemEvalQuestionSets.Version;
        var keys = questions.Select(question => new LongMemEvalQuestionKey(question.QuestionId, question.QuestionType, question.IsAbstention)).ToArray();
        var breakdown = LongMemEvalQuestionSets.Breakdown(keys, version);
        var assigned = LongMemEvalQuestionSets.Assign(keys, version);
        return new JsonObject
        {
            ["version"] = version,
            ["versions"] = new JsonArray(ordered.Select(each => (JsonNode?)each).ToArray()),
            ["strata"] = new JsonArray(breakdown.Select(row => (JsonNode?)new JsonObject
            {
                ["stratum"] = row.Stratum, ["benchmark"] = row.Benchmark, ["share"] = Math.Round(row.Share, 4),
                ["perSet"] = new JsonArray(row.PerSet.Select(count => (JsonNode?)count).ToArray()), ["leftOut"] = row.LeftOut,
            }).ToArray()),
            ["sets"] = new JsonArray(Enumerable.Range(1, LongMemEvalQuestionSets.Count).Select(set => (JsonNode?)new JsonArray(questions
                .Where(question => assigned.TryGetValue(question.QuestionId, out int number) && number == set)
                .OrderBy(question => question.QuestionId, StringComparer.Ordinal)
                .Select(question => (JsonNode?)new JsonObject
                {
                    ["stratum"] = LongMemEvalQuestionSets.StratumOf(question.QuestionType, question.IsAbstention), ["question"] = question.Question,
                    ["type"] = question.QuestionType, ["abstention"] = question.IsAbstention,
                }).ToArray())).ToArray()),
            ["abstention"] = LongMemEvalPublication.AbstentionFilter,
            ["total"] = LongMemEvalQuestionSets.TotalLine(breakdown, version),
        };
    }

    // set_contest's row: a question contested or its contest withdrawn, with the reason, as the desktop's Contest box wrote it.
    public static (string? Command, string? Refusal) Contest(JsonObject body, string by, DateTimeOffset now)
    {
        string? Text(string name) => body[name] is JsonValue value && value.TryGetValue(out string? text) ? text?.Trim() : null;
        if (Text("questionId") is not { Length: > 0 } questionId)
            return (null, "Not saved: name the question by its questionId.");
        bool contested = body["contested"] is not JsonValue flag || !flag.TryGetValue(out bool given) || given;
        string because = Text("because") ?? string.Empty;
        if (ContestedQuestionsTable.MissingReason(contested, because) is { } missing)
            return (null, missing);
        string source = ContestedQuestionsTable.SourceOf(questionId);
        return (ContestedQuestionsTable.AppendCommand(source, questionId, contested, by, because, ContestedQuestionsTable.ReferenceOf(source), now), null);
    }
}
