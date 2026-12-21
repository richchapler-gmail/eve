using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tool: get_queue_items, the queue's items, eve's and the owner's, each as its latest row, or one item's whole history; and MCP tool:
// set_queue_item, a new item or a change to one, appended as a new row so nothing about an item is ever lost.
public sealed class QueueItems
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<DateTimeOffset> _now;

    public QueueItems(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command, Func<DateTimeOffset>? now = null)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Text(body, "itemId") is { Length: > 0 } itemId)
        {
            string asking = Text(body, NameAskingUser.UserIdField) ?? "";
            var history = QueueTable.Read(await _query(QueueTable.HistoryQuery(itemId), cancellationToken).ConfigureAwait(false)).Select(item => item with { Owner = QueueTable.OwnerFor(item.Owner, asking) });
            return new JsonObject { ["you"] = asking, ["itemId"] = itemId, ["history"] = new JsonArray(history.Select(item => (JsonNode?)QueueTable.Json(item)).ToArray()) };
        }

        if (Count(body, "next") is int next and > 0)
        {
            string asking = Text(body, NameAskingUser.UserIdField) ?? "";
            var all = QueueTable.Read(await _query(QueueTable.LatestQuery(null, null, null), cancellationToken).ConfigureAwait(false));
            return new JsonObject { ["you"] = asking, ["items"] = new JsonArray(QueueTable.Next(all, next).Select(item => (JsonNode?)QueueTable.Json(item)).ToArray()) };
        }

        // Owner, the value before sign-ins were named, is read as the person asking, so their queue holds what was theirs before.
        string person = Text(body, NameAskingUser.UserIdField) ?? "";
        string? owner = Text(body, "owner") is { } named ? (QueueTable.OwnerFor(named, person) == person && QueueTable.IsPerson(person) ? $"{person},{QueueTable.OwnerAlias}" : named) : null;
        var items = QueueTable.Read(await _query(QueueTable.LatestQuery(owner, Text(body, "subject"), Text(body, "status")), cancellationToken).ConfigureAwait(false))
            .Select(item => item with { Owner = QueueTable.OwnerFor(item.Owner, person) });
        return new JsonObject { ["you"] = person, ["items"] = new JsonArray(items.Select(item => (JsonNode?)QueueTable.Json(item)).ToArray()) };
    }

    public async Task<JsonNode?> SetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string savedBy = Text(body, NameAskingUser.UserIdField) ?? "eve";
        if (body["items"] is JsonArray many)
        {
            var (added, manyRefusal) = QueueTable.AddMany(many, savedBy, _now(), () => "q-" + Guid.NewGuid().ToString("N")[..10]);
            if (added is null)
                return new JsonObject { ["saved"] = false, ["message"] = manyRefusal };
            await _command(QueueTable.AppendCommand(added), cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["saved"] = true, ["added"] = added.Count, ["itemIds"] = new JsonArray(added.Select(item => (JsonNode?)item.ItemId).ToArray()) };
        }

        QueueItem? latest = null;
        if (Text(body, "itemId") is { Length: > 0 } itemId)
        {
            latest = QueueTable.Read(await _query(QueueTable.HistoryQuery(itemId), cancellationToken).ConfigureAwait(false)).LastOrDefault();
            if (latest is null)
                return new JsonObject { ["saved"] = false, ["message"] = $"Not saved: no item {itemId}; leave itemId out to add a new one." };
        }

        var (item, refusal) = QueueTable.Change(body, latest, savedBy, _now(), () => "q-" + Guid.NewGuid().ToString("N")[..10]);
        if (item is null)
            return new JsonObject { ["saved"] = false, ["message"] = refusal };
        await _command(QueueTable.AppendCommand([item]), cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["saved"] = true, ["item"] = QueueTable.Json(item) };
    }

    private static int? Count(JsonObject body, string name) => body[name] is JsonValue value
        ? value.TryGetValue(out int number) ? number : value.TryGetValue(out string? text) && int.TryParse(text, out int parsed) ? parsed : null
        : null;

    private static string? Text(JsonObject body, string name)
        => body[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}
