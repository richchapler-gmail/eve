using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tools: list_benchmarks, each set and how many of its questions are loaded and staged; get_questions, a page of a set's questions with
// their contest standings; get_question_sets, how a set's questions are dealt into the question sets; set_contest, a question contested or its
// contest withdrawn; add_question_set_version, a new shuffle of the question sets.
public sealed class BenchmarkTools
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<DateTimeOffset> _now;

    public BenchmarkTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task>? command = null, Func<DateTimeOffset>? now = null)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? ((_, _) => Task.CompletedTask);
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    private static string By(JsonObject body) => body[NameAskingUser.UserIdField] is JsonValue user && user.TryGetValue(out string? id) && !string.IsNullOrWhiteSpace(id) ? id : "web";

    // Written straight to the cluster, since the page reads the standing back at once.
    public async Task<JsonNode?> SetContestAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (command, refusal) = BenchmarkAnswer.Contest(body, By(body), _now());
        if (command is null)
            return new JsonObject { ["saved"] = false, ["message"] = refusal };
        await _command(command, cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["saved"] = true, ["message"] = "Saved." };
    }

    // The next version after the newest, as the desktop's New version saved it; the sets it deals are worked out when read.
    public async Task<JsonNode?> AddQuestionSetVersionAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string version = LongMemEvalQuestionSets.NextVersion(QuestionSetVersionTable.Read(await _query(QuestionSetVersionTable.Query, cancellationToken).ConfigureAwait(false)));
        await _command(QuestionSetVersionTable.CreateCommand, cancellationToken).ConfigureAwait(false);
        await _command(QuestionSetVersionTable.AppendCommand(version, _now(), By(body)), cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["saved"] = true, ["version"] = version, ["message"] = $"Saved version {version}." };
    }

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
        var questions = _query(LongMemEvalPublication.QuestionsQuery(flavor, null), cancellationToken);
        var versions = _query(QuestionSetVersionTable.Query, cancellationToken);
        string? version = body["version"] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
        return BenchmarkAnswer.QuestionSets(LongMemEvalPublication.ReadQuestions(await questions.ConfigureAwait(false)),
            QuestionSetVersionTable.Read(await versions.ConfigureAwait(false)), version);
    }
}
