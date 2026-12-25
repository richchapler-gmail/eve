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

        var asked = (await _embed([question], cancellationToken).ConfigureAwait(false))[0];
        var vector = asked.Vector ?? throw new InvalidOperationException("The question got no vector: " + asked.Refusal);
        var read = await SearchAsync(userId, question, vector, null, cancellationToken).ConfigureAwait(false);
        var (nearest, failures) = Weigh(read, await MeaningsAsync([read], cancellationToken).ConfigureAwait(false));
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
        var looked = questions.Take(EarlierAnswers.MostAsked).Select(asked => (asked.At, Question: asked.Question!)).ToArray();
        // Embedded together, never question by question: the limit on those calls is the one a waiting prompt's recall is held to as well.
        var vectors = looked.Length == 0 ? [] : await _embed(looked.Select(asked => asked.Question).ToArray(), cancellationToken).ConfigureAwait(false);
        var reads = new Search[looked.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, looked.Length), new ParallelOptions { MaxDegreeOfParallelism = LookedUpAtOnce, CancellationToken = cancellationToken }, async (at, token) =>
        {
            var (when, question) = looked[at];
            reads[at] = vectors[at].Vector is { } vector ? await SearchAsync(userId, question, vector, when, token).ConfigureAwait(false)
                : new Search([], [], [], ["the question got no vector, " + vectors[at].Refusal]);
        }).ConfigureAwait(false);
        var meanings = await MeaningsAsync(reads, cancellationToken).ConfigureAwait(false);
        var asked = looked.Zip(reads, (one, read) => (one, Found: Weigh(read, meanings)))
            .Select(each => new AskedQuestion(each.one.At, each.one.Question, each.Found.Nearest, each.Found.Failures)).ToArray();
        return JsonValue.Create(EarlierAnswers.AskedText(asked, questions.Length - asked.Length, hours, Clock(body)));
    }

    // Each is three reads, so a day's questions leave Data Explorer free for whoever is waiting on an answer.
    private const int LookedUpAtOnce = 3;

    private static Func<DateTimeOffset, string> Clock(JsonObject body)
    {
        string timeZone = JsonKinds.StringOrNull(body["timeZone"]) ?? string.Empty;
        return moment => EnrichPrompt.FormatRecalledDatetime(moment.ToString("o", CultureInfo.InvariantCulture), timeZone);
    }

    // One question's reads: its vector, what was found by its words, what was said near its meaning, and each place that could not be read.
    private sealed record Search(IReadOnlyList<double> Vector, IReadOnlyList<(string Source, DateTimeOffset? Said, string Text)> Written, IReadOnlyList<EarlierAnswer> Said, IReadOnlyList<string> Failures);

    // What stands near one question, or stood before the moment given.
    private async Task<Search> SearchAsync(string userId, string question, IReadOnlyList<double> vector, DateTimeOffset? before, CancellationToken cancellationToken)
    {
        var words = EarlierAnswers.Words(question);
        var queue = words.Count == 0 ? Nothing : ReadAsync("the queue", EarlierAnswers.QueueQuery(words, before), cancellationToken);
        var decisions = words.Count == 0 ? Nothing : ReadAsync("Decisions", EarlierAnswers.DecisionsQuery(words, before), cancellationToken);
        var said = ReadAsync("what was said", EarlierAnswers.SaidQuery(userId, vector, before), cancellationToken);
        var read = await Task.WhenAll(queue, decisions, said).ConfigureAwait(false);

        return new Search(vector,
            read[0].Rows.Concat(read[1].Rows).Select(row => (row.Text("Source") ?? string.Empty, row.Time("Said"), EarlierAnswers.Shortened($"{row.Text("Heading")}: {row.Text("Line")}"))).ToArray(),
            read[2].Rows.Select(row => new EarlierAnswer("they said", row.Time("Said"),
                EarlierAnswers.Shortened(row.Text("Prompt") is { Length: > 0 } prompt ? $"{row.Text("Chunk")} Their words: \"{prompt}\"" : row.Text("Chunk") ?? string.Empty), row.Number("Similarity") ?? 0)).ToArray(),
            read.Select(each => each.Error).OfType<string>().ToArray());
    }

    // Each text the searches found by its words, once, with its vector; one line answers many questions, so a text is embedded once for all of them.
    private async Task<IReadOnlyDictionary<string, TextEmbedding>> MeaningsAsync(IEnumerable<Search> reads, CancellationToken cancellationToken)
    {
        var texts = reads.SelectMany(read => read.Written).Select(each => each.Text).Distinct(StringComparer.Ordinal).ToArray();
        var found = new Dictionary<string, TextEmbedding>(StringComparer.Ordinal);
        foreach (var some in texts.Chunk(TextsPerCall))
        {
            var vectors = await _embed(some, cancellationToken).ConfigureAwait(false);
            for (int at = 0; at < some.Length; at++)
                found[some[at]] = vectors[at];
        }
        return found;
    }

    // At 600 characters each, well inside what one embedding call takes.
    private const int TextsPerCall = 500;

    // What was found by its words is weighed by its meaning, as what was said already is, so all of it stands in one list; what got no vector is named, never dropped unsaid.
    private static (IReadOnlyList<EarlierAnswer> Nearest, IReadOnlyList<string> Failures) Weigh(Search read, IReadOnlyDictionary<string, TextEmbedding> meanings)
    {
        var written = read.Written.Select(each => (each.Source, each.Said, each.Text, Meaning: meanings[each.Text])).ToArray();
        var unread = written.Where(each => each.Meaning.Vector is null).ToArray();
        return (EarlierAnswers.Nearest(written.Where(each => each.Meaning.Vector is not null)
                .Select(each => new EarlierAnswer(each.Source, each.Said, each.Text, EarlierAnswers.Similarity(read.Vector, each.Meaning.Vector!))).Concat(read.Said)),
            unread.Length == 0 ? read.Failures : [.. read.Failures, $"{unread.Length} found in the queue and Decisions, {unread[0].Meaning.Refusal}"]);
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
