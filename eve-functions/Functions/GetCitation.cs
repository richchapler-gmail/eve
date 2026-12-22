using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// get_citation, Eve MCP's tool for the exact exchange behind a memory, on demand: the caller's own turns alone, the user named by NameAskingUser
// from the token, never by the body.
public sealed class GetCitation
{
    private static readonly TimeSpan KustoTimeout = TimeSpan.FromSeconds(30);
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<JsonObject>>> _queryRows;

    public GetCitation(Func<string, CancellationToken, Task<IReadOnlyList<JsonObject>>> queryRows)
        => _queryRows = queryRows ?? throw new ArgumentNullException(nameof(queryRows));

    public static GetCitation Over(NonRetryingKustoClient kusto) => new(async (query, cancellationToken) =>
    {
        var reply = await kusto.QueryV2Async(query, KustoTimeout, cancellationToken).ConfigureAwait(false);
        if (!reply.IsSuccess)
            throw new InvalidOperationException($"Azure Data Explorer answered {reply.Status}.");
        return KustoTable.ReadObjects(reply.Finished().Text);
    });

    public async Task<JsonNode?> CiteAsync(JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        string userId = JsonKinds.StringOrNull(body[NameAskingUser.UserIdField]) ?? string.Empty;
        if (userId.Trim().Length == 0)
            return JsonValue.Create("No one was named, so there is no exchange to cite.");
        var rows = await _queryRows(Citations.Query(userId, JsonKinds.StringOrNull(body["words"]), JsonKinds.StringOrNull(body["transcriptId"])), cancellationToken).ConfigureAwait(false);
        return JsonValue.Create(Citations.Text(rows));
    }
}
