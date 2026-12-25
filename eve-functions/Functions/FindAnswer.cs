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
// nearest to it. Reads alone, no model but the embedding.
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

        var words = EarlierAnswers.Words(question);
        var queue = words.Count == 0 ? Nothing : ReadAsync("the queue", EarlierAnswers.QueueQuery(words), cancellationToken);
        var decisions = words.Count == 0 ? Nothing : ReadAsync("Decisions", EarlierAnswers.DecisionsQuery(words), cancellationToken);
        var asked = (await _embed([question], cancellationToken).ConfigureAwait(false))[0];
        var vector = asked.Vector ?? throw new InvalidOperationException("The question got no vector: " + asked.Refusal);
        var said = ReadAsync("what was said", EarlierAnswers.SaidQuery(userId, vector), cancellationToken);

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

        string timeZone = JsonKinds.StringOrNull(body["timeZone"]) ?? string.Empty;
        return JsonValue.Create(EarlierAnswers.Text(EarlierAnswers.Nearest(found), failures,
            moment => EnrichPrompt.FormatRecalledDatetime(moment.ToString("o", CultureInfo.InvariantCulture), timeZone)));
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
