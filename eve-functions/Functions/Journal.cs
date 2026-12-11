using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tool: write_journal_entry, a thought, observation or intention of eve's in her own words; and MCP tool: read_journal, her entries newest
// first, by topic or words. eve alone curates it: the owner reads it, and a correction is a new entry naming the one it corrects.
public sealed class Journal
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<DateTimeOffset> _now;

    public Journal(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command, Func<DateTimeOffset>? now = null)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<JsonNode?> WriteAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (entry, refusal) = JournalTable.New(body, _now(), () => "j-" + Guid.NewGuid().ToString("N")[..10]);
        if (entry is null)
            return new JsonObject { ["written"] = false, ["message"] = refusal };
        await _command(JournalTable.AppendCommand(entry), cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["written"] = true, ["entry"] = JournalTable.Json(entry) };
    }

    public async Task<JsonNode?> ReadAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? Text(string name) => body[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
        int count = body["count"] is JsonValue number && number.TryGetValue(out int given) ? given : 50;
        var entries = JournalTable.Read(await _query(JournalTable.ReadQuery(Text("topic"), Text("words"), count), cancellationToken).ConfigureAwait(false));
        return new JsonObject { ["entries"] = new JsonArray(entries.Select(entry => (JsonNode?)JournalTable.Json(entry)).ToArray()) };
    }
}
