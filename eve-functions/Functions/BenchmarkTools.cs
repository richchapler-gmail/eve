using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tools: list_benchmarks, each set and how many of its questions are loaded and staged; get_questions, a page of a set's questions with
// their contest standings; get_question_sets, how a set's questions are dealt into the question sets.
public sealed class BenchmarkTools
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;

    public BenchmarkTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query)
        => _query = query ?? throw new ArgumentNullException(nameof(query));

    public async Task<JsonNode?> ListAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var loaded = _query(LongMemEvalPublication.LoadedQuery, cancellationToken);
        var ready = _query(StagedBenchmarkTurns.ReadyByFlavorQuery, cancellationToken);
        return BenchmarkAnswer.List(await loaded.ConfigureAwait(false), await ready.ConfigureAwait(false));
    }

    public async Task<JsonNode?> GetQuestionsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? flavor = BenchmarkAnswer.Flavor(body);
        if (flavor is null)
            return new JsonObject { ["message"] = "No set was named: flavor is one of list_benchmarks' ids." };
        string? type = body["type"] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text : null;
        var questions = _query(LongMemEvalPublication.QuestionsQuery(flavor, type), cancellationToken);
        var standings = _query(ContestedQuestionsTable.StandingsQuery, cancellationToken);
        return BenchmarkAnswer.Questions(LongMemEvalPublication.ReadQuestions(await questions.ConfigureAwait(false)),
            ContestedQuestionsTable.ReadStandings(await standings.ConfigureAwait(false)), body);
    }

    public async Task<JsonNode?> GetQuestionSetsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? flavor = BenchmarkAnswer.Flavor(body);
        if (flavor is null)
            return new JsonObject { ["message"] = "No set was named: flavor is one of list_benchmarks' ids." };
        var keys = _query(LongMemEvalPublication.QuestionKeysQuery(flavor), cancellationToken);
        var versions = _query(QuestionSetVersionTable.Query, cancellationToken);
        return BenchmarkAnswer.QuestionSets(LongMemEvalPublication.ReadQuestionKeys(await keys.ConfigureAwait(false)),
            QuestionSetVersionTable.Read(await versions.ConfigureAwait(false)));
    }
}
