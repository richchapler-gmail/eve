using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tool: get_excluded_words, the words kept out of the graph and those the lexicons propose; and MCP tool: set_excluded_words, words
// excluded or brought back, each a row appended as Exclusions appends, so the latest row for a word is the one that stands.
public sealed class ExcludedWords
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<DateTimeOffset> _now;

    public ExcludedWords(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command, Func<DateTimeOffset>? now = null)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (standing, found) = await ReadAsync(cancellationToken).ConfigureAwait(false);
        return ExcludedWordsTable.Answer(standing, found);
    }

    // Written straight to the table, not through the records hub, since the page reads the list back the moment it is saved.
    public async Task<JsonNode?> SetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (_, found) = await ReadAsync(cancellationToken).ConfigureAwait(false);
        string by = body[NameAskingUser.UserIdField] is JsonValue user && user.TryGetValue(out string? id) && !string.IsNullOrWhiteSpace(id) ? id : "eve";
        var (rows, refusal) = ExcludedWordsTable.Change(body, found, by, _now());
        if (rows is null)
            return new JsonObject { ["saved"] = false, ["message"] = refusal };
        await _command(ExcludedWordsTable.AppendCommand(rows), cancellationToken).ConfigureAwait(false);
        var (standing, after) = await ReadAsync(cancellationToken).ConfigureAwait(false);
        var answer = ExcludedWordsTable.Answer(standing, after);
        answer["saved"] = true;
        answer["message"] = $"{(rows[0].Excluded ? "Excluded" : "Brought back")} {rows.Count:N0}: {string.Join(", ", System.Linq.Enumerable.Select(rows, row => row.Word))}";
        return answer;
    }

    private async Task<(IReadOnlyList<ExcludedWord> Standing, IReadOnlyList<ProposedExclusion> Found)> ReadAsync(CancellationToken cancellationToken)
    {
        var standing = ExcludedWordsTable.Read(await _query(ExcludedWordsTable.StandingQuery, cancellationToken).ConfigureAwait(false));
        var found = ExcludedWordsTable.ReadNounAndDeterminer(await _query(ExcludedWordsTable.NounAndDeterminerQuery, cancellationToken).ConfigureAwait(false));
        return (standing, found);
    }
}
