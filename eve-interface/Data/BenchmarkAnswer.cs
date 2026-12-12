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
    public const int PageSize = 50;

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

    // A page of a set's questions, narrowed by type and search, each with its answer and whether it stands contested and why.
    public static JsonObject Questions(IReadOnlyList<LongMemEvalQuestion> questions, IReadOnlyDictionary<string, ContestStanding> standings, JsonObject body)
    {
        string search = body["search"] is JsonValue value && value.TryGetValue(out string? text) ? text?.Trim() ?? string.Empty : string.Empty;
        int page = body["page"] is JsonValue number && number.TryGetValue(out int given) ? Math.Max(given, 0) : 0;
        var matched = questions.Where(question => search.Length == 0
            || question.Question.Contains(search, StringComparison.OrdinalIgnoreCase) || question.Answer.Contains(search, StringComparison.OrdinalIgnoreCase)
            || question.QuestionId.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        return new JsonObject
        {
            ["questions"] = new JsonArray(matched.Skip(page * PageSize).Take(PageSize).Select(question =>
            {
                standings.TryGetValue(question.QuestionId, out var standing);
                return (JsonNode?)new JsonObject
                {
                    ["id"] = question.QuestionId, ["type"] = question.QuestionType, ["abstention"] = question.IsAbstention,
                    ["question"] = question.Question, ["answer"] = question.Answer, ["date"] = question.QuestionDate, ["turns"] = question.TurnCount,
                    ["contested"] = standing?.Contested ?? false, ["contestedBecause"] = standing?.Contested == true ? standing.Because : string.Empty,
                };
            }).ToArray()),
            ["types"] = new JsonArray(questions.Select(question => question.QuestionType).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(type => (JsonNode?)type).ToArray()),
            ["total"] = matched.Count,
            ["page"] = page,
            ["pages"] = Math.Max(1, (matched.Count + PageSize - 1) / PageSize),
        };
    }

    // How a set's questions are dealt into the question sets at the latest version: each stratum, how many the benchmark holds, its share, and
    // how many each set takes.
    public static JsonObject QuestionSets(IReadOnlyList<LongMemEvalQuestionKey> keys, IReadOnlyList<string> versions)
    {
        string version = LongMemEvalQuestionSets.Ordered(versions).LastOrDefault() ?? LongMemEvalQuestionSets.Version;
        var breakdown = LongMemEvalQuestionSets.Breakdown(keys, version);
        return new JsonObject
        {
            ["version"] = version,
            ["versions"] = new JsonArray(LongMemEvalQuestionSets.Ordered(versions).Select(each => (JsonNode?)each).ToArray()),
            ["strata"] = new JsonArray(breakdown.Select(row => (JsonNode?)new JsonObject
            {
                ["stratum"] = row.Stratum, ["benchmark"] = row.Benchmark, ["share"] = Math.Round(row.Share, 4),
                ["perSet"] = new JsonArray(row.PerSet.Select(count => (JsonNode?)count).ToArray()), ["leftOut"] = row.LeftOut,
            }).ToArray()),
            ["total"] = LongMemEvalQuestionSets.TotalLine(breakdown, version),
        };
    }
}
