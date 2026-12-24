using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// MCP tool: list_users, everybody who has used eve, read from Transcripts alone; who may use her and has not yet needs a directory read she is not granted.
public sealed class ListUsers
{
    public const string FunctionName = "list_users";

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;

    public ListUsers(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query) => _query = query ?? throw new ArgumentNullException(nameof(query));

    // When and through what, never what was said; an evaluation's made-up people are left out, and the newest name given is the one shown.
    public static string Query { get; } = string.Join("\n",
        "let Said = materialize(" + EveTables.Transcripts,
        $"| where Role == '{TranscriptRoles.Exchange}'",
        $"| extend Person = {TranscriptUser.Id}",
        $"| where isnotempty(Person) and not(Person startswith {KustoText.Quote(TrialRequests.TrialIdPrefix)})",
        "| project Person, Timestamp, TranscriptId, Name = trim(@'\\s+', tostring(Payload.UserDisplayName)), Channel = tostring(Payload.Channel));",
        "let Named = Said | where isnotempty(Name) and Name != Person | summarize arg_max(Timestamp, Name) by Person | project Person, Name;",
        "Said",
        "| summarize FirstUsed = min(Timestamp), Transcripts = dcount(TranscriptId), arg_max(Timestamp, Channel) by Person",
        "| join kind=leftouter Named on Person",
        "| project UserId = Person, Name, FirstUsed, LastUsed = Timestamp, Channel, Transcripts",
        "| order by LastUsed desc");

    public async Task<JsonNode?> ListAsync(JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        string? asking = body["userId"] is JsonValue user && user.TryGetValue(out string? id) ? id : null;
        return Answer(await _query(Query, cancellationToken).ConfigureAwait(false), asking);
    }

    public static JsonObject Answer(IReadOnlyList<KustoRow> rows, string? asking)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return new JsonObject
        {
            ["users"] = new JsonArray(rows.Select(row => (JsonNode?)new JsonObject
            {
                ["userId"] = row.Text("UserId") ?? string.Empty,
                ["name"] = row.Text("Name") ?? string.Empty,
                ["asking"] = !string.IsNullOrEmpty(asking) && row.Text("UserId") == asking,
                ["firstUsed"] = row.Text("FirstUsed"),
                ["lastUsed"] = row.Text("LastUsed"),
                ["channel"] = row.Text("Channel") ?? string.Empty,
                ["transcripts"] = row.Int("Transcripts")
            }).ToArray())
        };
    }
}
