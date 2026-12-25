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

        var (found, _) = await NearestAsync(userId, [(question, null)], cancellationToken).ConfigureAwait(false);
        var (nearest, failures) = found[0];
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
        var looked = questions.Take(EarlierAnswers.MostAsked).ToArray();
        if (looked.Length == 0)
            return JsonValue.Create(EarlierAnswers.AskedText([], 0, hours, Clock(body)));
        var (found, notCompared) = await NearestAsync(userId, looked.Select(one => (one.Question!, (DateTimeOffset?)one.At)).ToArray(), cancellationToken).ConfigureAwait(false);
        var asked = looked.Zip(found, (one, near) => new AskedQuestion(one.At, one.Question!, near.Nearest, near.Failures)).ToArray();
        return JsonValue.Create(EarlierAnswers.AskedText(asked, questions.Length - asked.Length, hours, Clock(body), notCompared));
    }

    // Each is three reads, so a day's questions leave Data Explorer free for whoever is waiting on an answer.
    private const int LookedUpAtOnce = 3;

    private static Func<DateTimeOffset, string> Clock(JsonObject body)
    {
        string timeZone = JsonKinds.StringOrNull(body["timeZone"]) ?? string.Empty;
        return moment => EnrichPrompt.FormatRecalledDatetime(moment.ToString("o", CultureInfo.InvariantCulture), timeZone);
    }

    private sealed record Written(string Source, DateTimeOffset? Said, string Text);

    // What stands nearest to each question, or stood before the moment given with it, each place that could not be read, and how many lines were not compared.
    // At most two embedding calls however many questions there are, since every answer's memory search shares the one allowance they draw on.
    private async Task<(IReadOnlyList<(IReadOnlyList<EarlierAnswer> Nearest, IReadOnlyList<string> Failures)> Found, int NotCompared)> NearestAsync(
        string userId, IReadOnlyList<(string Question, DateTimeOffset? Before)> questions, CancellationToken cancellationToken)
    {
        var embedding = _embed(questions.Select(one => one.Question).ToArray(), cancellationToken);
        var read = new (Written[] Written, EarlierAnswer[] Said, List<double> Vector, List<string> Failures)[questions.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, questions.Count), new ParallelOptions { MaxDegreeOfParallelism = LookedUpAtOnce, CancellationToken = cancellationToken }, async (at, token) =>
        {
            var (question, before) = questions[at];
            var words = EarlierAnswers.Words(question);
            var queue = words.Count == 0 ? Nothing : ReadAsync("the queue", EarlierAnswers.QueueQuery(words, before), token);
            var decisions = words.Count == 0 ? Nothing : ReadAsync("Decisions", EarlierAnswers.DecisionsQuery(words, before), token);
            var asked = (await embedding.ConfigureAwait(false))[at];
            var vector = asked.Vector ?? throw new InvalidOperationException("The question got no vector: " + asked.Refusal);
            var said = ReadAsync("what was said", EarlierAnswers.SaidQuery(userId, vector, before), token);

            var failures = new List<string>();
            async Task<IReadOnlyList<KustoRow>> Rows(Task<(IReadOnlyList<KustoRow> Rows, string? Error)> reading)
            {
                var (rows, error) = await reading.ConfigureAwait(false);
                if (error is not null)
                    failures.Add(error);
                return rows;
            }

            static IEnumerable<(int Rank, Written Line)> Ranked(IReadOnlyList<KustoRow> rows, Func<KustoRow, string> writtenBy)
                => rows.Select((row, rank) => (rank, new Written(row.Text("Source") + writtenBy(row), row.Time("Said"), EarlierAnswers.Shortened($"{row.Text("Heading")}: {row.Text("Line")}"))));

            var written = Ranked(await Rows(queue).ConfigureAwait(false), row => EarlierAnswers.LineWrittenBy(row.Text("SavedBy") ?? string.Empty, row.Text("TitleBy") ?? string.Empty))
                .Concat(Ranked(await Rows(decisions).ConfigureAwait(false), row => EarlierAnswers.WrittenBy(row.Text("SavedBy") ?? string.Empty, row.Text("Savers") ?? string.Empty))).OrderBy(each => each.Rank).Select(each => each.Line).ToArray();
            var spoken = (await Rows(said).ConfigureAwait(false)).Select(row => new EarlierAnswer("they said", row.Time("Said"),
                EarlierAnswers.Shortened(row.Text("Prompt") is { Length: > 0 } prompt ? $"{row.Text("Chunk")} Their words: \"{prompt}\"" : row.Text("Chunk") ?? string.Empty), row.Number("Similarity") ?? 0)).ToArray();
            read[at] = (written, spoken, vector, failures);
        }).ConfigureAwait(false);

        // What was found by its words is weighed by its meaning, as what was said already is, so all of it stands in one list.
        var (texts, notCompared) = EarlierAnswers.ToCompare(read.Select(one => (IReadOnlyList<string>)one.Written.Select(line => line.Text).ToArray()).ToArray());
        var embedded = texts.Count == 0 ? [] : await _embed(texts, cancellationToken).ConfigureAwait(false);
        var vectors = texts.Zip(embedded).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal);

        var found = read.Select(one =>
        {
            var compared = one.Written.Where(line => vectors.ContainsKey(line.Text)).ToArray();
            // A line with no vector was never compared, and unsaid it would read as nothing decided.
            var failures = one.Failures.Concat(compared.Where(line => vectors[line.Text].Vector is null).Select(line => "some of the queue and Decisions, " + vectors[line.Text].Refusal).Distinct(StringComparer.Ordinal)).ToArray();
            var answers = compared.Select(line => new EarlierAnswer(line.Source, line.Said, line.Text, EarlierAnswers.Similarity(one.Vector, vectors[line.Text].Vector ?? []))).Concat(one.Said);
            return (EarlierAnswers.Nearest(answers), (IReadOnlyList<string>)failures);
        }).ToArray();
        return (found, notCompared);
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
