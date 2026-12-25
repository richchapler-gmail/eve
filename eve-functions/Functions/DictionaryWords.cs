using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tools: get_dictionary_words and set_dictionary_words, the asking person's own dictionary, since the gateway names the person and the body cannot.
public sealed class DictionaryWords
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<DateTimeOffset> _now;

    public DictionaryWords(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command, Func<DateTimeOffset>? now = null)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
        => AskingUser(body) is { } user ? DictionaryWordsTable.Answer(await StandingAsync(user, cancellationToken).ConfigureAwait(false)) : Nobody();

    // Written straight to the table, not through the records hub, since the page reads the dictionary back the moment it is saved.
    public async Task<JsonNode?> SetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (AskingUser(body) is not { } user)
            return Nobody();
        var (rows, refusal) = DictionaryWordsTable.Change(body, _now());
        if (rows is null)
            return new JsonObject { ["saved"] = false, ["message"] = refusal };
        await _command(DictionaryWordsTable.AppendCommand(user, rows), cancellationToken).ConfigureAwait(false);
        var answer = DictionaryWordsTable.Answer(await StandingAsync(user, cancellationToken).ConfigureAwait(false));
        answer["saved"] = true;
        answer["message"] = $"{(rows[0].Kept ? "Added" : "Removed")}: {string.Join(", ", rows.Select(row => row.Word))}";
        return answer;
    }

    private async Task<IReadOnlyList<DictionaryWord>> StandingAsync(string user, CancellationToken cancellationToken)
        => DictionaryWordsTable.Read(await _query(DictionaryWordsTable.StandingQuery(user), cancellationToken).ConfigureAwait(false));

    private static string? AskingUser(JsonObject body)
        => body[NameAskingUser.UserIdField] is JsonValue user && user.TryGetValue(out string? who) && !string.IsNullOrWhiteSpace(who) ? who.Trim() : null;

    private static JsonObject Nobody() => new() { ["saved"] = false, ["words"] = new JsonArray(), ["message"] = "A dictionary is a person's own, and nobody is signed in." };
}
