using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tool: find_answer, given a question before it is put to the person, what they already said and what the queue and Decisions already hold that is
// nearest to it; and MCP tool: get_questions_asked, the same for each question lately put. Reads alone, no model but the embedding.
public sealed class FindAnswer
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly EmbedTexts _embed;

    public FindAnswer(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, EmbedTexts embed)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _embed = embed ?? throw new ArgumentNullException(nameof(embed));
    }

    public async Task<JsonNode?> FindAsync(JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        string userId = (JsonKinds.StringOrNull(body[NameAskingUser.UserIdField]) ?? string.Empty).Trim();
        string question = (JsonKinds.StringOrNull(body[EarlierAnswers.QuestionField]) ?? string.Empty).Trim();
        if (userId.Length == 0)
            return JsonValue.Create("No one was named, so there is nothing of theirs to search.");
        if (question.Length == 0)
            return JsonValue.Create("Send the question as it would be asked.");

        var (nearest, failures) = await NearestAsync(userId, question, null, cancellationToken).ConfigureAwait(false);
        return JsonValue.Create(EarlierAnswers.Text(nearest, failures, Clock(body)));
    }

    // MCP tool: get_questions_asked, each question an answer closed with lately, looked up as find_answer looks one up, in what stood before it was put.
    public async Task<JsonNode?> AskedAsync(JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        string userId = (JsonKinds.StringOrNull(body[NameAskingUser.UserIdField]) ?? string.Empty).Trim();
        if (userId.Length == 0)
            return JsonValue.Create("No one was named, so there is nothing of theirs to search.");
        int hours = JsonKinds.TryReadInteger(body[EarlierAnswers.HoursField], out long given) ? (int)Math.Clamp(given, 1, EarlierAnswers.MostHours) : EarlierAnswers.DefaultHours;

        var questions = (await _query(EarlierAnswers.AskedQuery(userId, hours), cancellationToken).ConfigureAwait(false))
            .Select(row => (At: row.Time("AskedAt") ?? DateTimeOffset.MinValue, Question: WhereWeAre.QuestionIn(row.Text("Response"))))
            .Where(asked => asked.Question is not null).ToArray();
        var asked = new AskedQuestion[Math.Min(questions.Length, EarlierAnswers.MostAsked)];
        await Parallel.ForEachAsync(Enumerable.Range(0, asked.Length), new ParallelOptions { MaxDegreeOfParallelism = LookedUpAtOnce, CancellationToken = cancellationToken }, async (at, token) =>
        {
            var (when, question) = questions[at];
            var (nearest, failures) = await NearestAsync(userId, question!, when, token).ConfigureAwait(false);
            asked[at] = new AskedQuestion(when, question!, nearest, failures);
        }).ConfigureAwait(false);
        return JsonValue.Create(EarlierAnswers.AskedText(asked, questions.Length - asked.Length, hours, Clock(body)));
    }

    // Each is three reads, so a day's questions leave Data Explorer free for whoever is waiting on an answer.
    private const int LookedUpAtOnce = 3;

    private static Func<DateTimeOffset, string> Clock(JsonObject body)
    {
        string timeZone = JsonKinds.StringOrNull(body["timeZone"]) ?? string.Empty;
        return moment => EnrichPrompt.FormatRecalledDatetime(moment.ToString("o", CultureInfo.InvariantCulture), timeZone);
    }

    // What stands nearest to one question, or stood before the moment given, and each place that could not be read.
    private async Task<(IReadOnlyList<EarlierAnswer> Nearest, IReadOnlyList<string> Failures)> NearestAsync(string userId, string question, DateTimeOffset? before, CancellationToken cancellationToken)
    {
        var words = EarlierAnswers.Words(question);
        var queue = words.Count == 0 ? Nothing : ReadAsync("the queue", EarlierAnswers.QueueQuery(words, before), cancellationToken);
        var decisions = words.Count == 0 ? Nothing : ReadAsync("Decisions", EarlierAnswers.DecisionsQuery(words, before), cancellationToken);
        var asked = (await _embed([question], cancellationToken).ConfigureAwait(false))[0];
        var vector = asked.Vector ?? throw new InvalidOperationException("The question got no vector: " + asked.Refusal);
        var said = ReadAsync("what was said", EarlierAnswers.SaidQuery(userId, vector, before), cancellationToken);

        var failures = new List<string>();
        async Task<IReadOnlyList<KustoRow>> Rows(Task<(IReadOnlyList<KustoRow> Rows, string? Error)> read)
        {
            var (rows, error) = await read.ConfigureAwait(false);
            if (error is not null)
                failures.Add(error);
            return rows;
        }

        // What was found by its words is weighed by its meaning, as what was said already is, so all of it stands in one list.
        var written = (await Rows(queue).ConfigureAwait(false)).Concat(await Rows(decisions).ConfigureAwait(false))
            .Select(row => (Source: row.Text("Source") ?? string.Empty, Said: row.Time("Said"), Text: EarlierAnswers.Shortened($"{row.Text("Heading")}: {row.Text("Line")}"))).ToArray();
        var vectors = written.Length == 0 ? [] : await _embed(written.Select(each => each.Text).ToArray(), cancellationToken).ConfigureAwait(false);
        var found = written.Select((each, at) => new EarlierAnswer(each.Source, each.Said, each.Text, EarlierAnswers.Similarity(vector, vectors[at].Vector ?? [])))
            .Concat((await Rows(said).ConfigureAwait(false)).Select(row => new EarlierAnswer("they said", row.Time("Said"),
                EarlierAnswers.Shortened(row.Text("Prompt") is { Length: > 0 } prompt ? $"{row.Text("Chunk")} Their words: \"{prompt}\"" : row.Text("Chunk") ?? string.Empty), row.Number("Similarity") ?? 0)));

        return (EarlierAnswers.Nearest(found), failures);
    }

    private static Task<(IReadOnlyList<KustoRow> Rows, string? Error)> Nothing => Task.FromResult<(IReadOnlyList<KustoRow>, string?)>(([], null));

    // One place that cannot be read costs its own answers and says so, never the others'.
    private async Task<(IReadOnlyList<KustoRow> Rows, string? Error)> ReadAsync(string place, string query, CancellationToken cancellationToken)
    {
        try
        {
            return (await _query(query, cancellationToken).ConfigureAwait(false), null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ([], $"{place}, {ExceptionText.Of(exception)}");
        }
    }
}
