using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tool: get_decisions, every decision as its latest row, by kind, subject, status or words, or one decision's whole history; and MCP tool:
// set_decision, a new decision or a change to one, appended as a new row so what was decided and why is never lost.
public sealed class Decisions
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<DateTimeOffset> _now;
    private readonly Action<string> _warn;

    public Decisions(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command, Func<DateTimeOffset>? now = null,
        Action<string>? warn = null)
    {
        _warn = warn ?? (_ => { });
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Text(body, "decisionId") is { } decisionId)
        {
            var history = DecisionsTable.Read(await _query(DecisionsTable.HistoryQuery(decisionId), cancellationToken).ConfigureAwait(false));
            return new JsonObject { ["decisionId"] = decisionId, ["history"] = new JsonArray(history.Select(row => (JsonNode?)DecisionsTable.Json(row)).ToArray()) };
        }
        var decisions = DecisionsTable.Read(await _query(DecisionsTable.LatestQuery(Text(body, "kind"), Text(body, "subject"), Text(body, "status"), Text(body, "words")), cancellationToken).ConfigureAwait(false));
        // Asked for a count, the first of those read; asked for none, every one read.
        IEnumerable<Decision> shown = body["count"] is JsonValue number && number.TryGetValue(out int count) ? decisions.Take(count) : decisions;
        return new JsonObject { ["total"] = decisions.Count, ["decisions"] = new JsonArray(shown.Select(row => (JsonNode?)DecisionsTable.Json(row)).ToArray()) };
    }

    // Written straight to the table, not through the records hub, since a change is read back at once as the decision's latest row.
    public async Task<JsonNode?> SetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string savedBy = NameAskingUser.SavedBy(body);
        IReadOnlyList<Decision> history = [];
        if (Text(body, "decisionId") is { } decisionId)
            history = DecisionsTable.Read(await _query(DecisionsTable.HistoryQuery(decisionId), cancellationToken).ConfigureAwait(false));
        var latest = history.LastOrDefault();
        if (AgentAccess.Asking(body) is { } agent && DecisionsTable.AgentRefusal(body, history, agent) is { } notTheirs)
        {
            // Never the words sent, nor an id nobody has saved, which would put them in front of whoever reads Logs.
            _warn($"{DecisionsTable.SetFunctionName} refused {(notTheirs == DecisionsTable.AgentsDoNotApprove ? "an approval written" : "a change")} by {agent} {(latest is null ? "in a new decision" : $"to {latest.DecisionId}")}");
            return new JsonObject { ["saved"] = false, ["message"] = notTheirs };
        }
        var (decision, refusal) = DecisionsTable.Change(body, latest, savedBy, _now());
        if (decision is null)
            return new JsonObject { ["saved"] = false, ["message"] = refusal };
        await _command(DecisionsTable.AppendCommand([decision]), cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["saved"] = true, ["new"] = latest is null, ["decision"] = DecisionsTable.Json(decision) };
    }

    private static string? Text(JsonObject body, string name)
        => body[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}
