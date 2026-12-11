using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One queue item as one row of QueueItems: a definite thing, a task, an idea or a photo to review, with one id for life.
public sealed record QueueItem(string ItemId, DateTimeOffset SavedAt, string SavedBy, string Queue, string Tab, string Title, string Description,
    double Priority, string Status, string WaitingOn, string Recurrence, string ParentId = "", IReadOnlyList<string>? WaitsOn = null)
{
    public IReadOnlyList<string> WaitsOnIds => WaitsOn ?? [];
}

// get_queue_items' and set_queue_item's reading and writing of QueueItems: a change is a new row for the same item, never an update, so an
// item's whole history reads in order. eve-documentation/DECISIONS.md#decision-the-queue-is-a-table-of-items-each-kept-whole
public static class QueueTable
{
    public const string GetFunctionName = "get_queue_items";
    public const string SetFunctionName = "set_queue_item";

    public static readonly string[] Statuses = ["Open", "Waiting", "Done", "Dropped"];
    // maas is the system's build work, eve is eve's own intentions beside her journal, and owner is the owner's; a new item is the system's unless named.
    public static readonly string[] Queues = ["maas", "eve", "owner"];
    public const string DefaultQueue = "maas";
    public const string DefaultTab = "Backlog";

    private const string Columns = "ItemId, SavedAt, SavedBy, Queue, Tab, Title, Description, Priority, Status, WaitingOn, Recurrence, ParentId, WaitsOn = tostring(WaitsOn)";

    // Each item's latest row, narrowed by queue, tab and status when given, most important first: the lowest priority number, then oldest.
    public static string LatestQuery(string? queue, string? tab, string? status)
    {
        var filters = new List<string>();
        if (!string.IsNullOrWhiteSpace(queue)) filters.Add($"Queue == {KustoText.Quote(queue.Trim())}");
        if (!string.IsNullOrWhiteSpace(tab)) filters.Add($"Tab == {KustoText.Quote(tab.Trim())}");
        if (!string.IsNullOrWhiteSpace(status)) filters.Add($"Status == {KustoText.Quote(status.Trim())}");
        string where = filters.Count == 0 ? string.Empty : " | where " + string.Join(" and ", filters);
        return $"{EveTables.QueueItems} | summarize arg_max(SavedAt, *) by ItemId{where} | order by Priority asc, SavedAt asc | project {Columns}";
    }

    // Every row of one item, oldest first, so its history reads in the order it happened.
    public static string HistoryQuery(string itemId)
        => $"{EveTables.QueueItems} | where ItemId == {KustoText.Quote(itemId)} | order by SavedAt asc | project {Columns}";

    public static IReadOnlyList<QueueItem> Read(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => !string.IsNullOrEmpty(row.Text("ItemId")) && row.Time("SavedAt") is not null)
            .Select(row => new QueueItem(row.Text("ItemId")!, row.Time("SavedAt")!.Value, row.Text("SavedBy") ?? "", row.Text("Queue") ?? "",
                row.Text("Tab") ?? "", row.Text("Title") ?? "", row.Text("Description") ?? "", row.Number("Priority") ?? 0, row.Text("Status") ?? "",
                row.Text("WaitingOn") ?? "", row.Text("Recurrence") ?? "", row.Text("ParentId") ?? "", Ids(row.Text("WaitsOn"))))
            .ToList();

    private static IReadOnlyList<string> Ids(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonNode.Parse(json) is JsonArray array ? array.Select(node => node?.ToString() ?? "").Where(id => id.Length > 0).ToList() : []; }
        catch (System.Text.Json.JsonException) { return []; }
    }

    // A change from a call: a field it names replaces the item's latest, a field it leaves out keeps it, and an item with no id is a new one,
    // which must have a title. A status outside Statuses is refused, so a typo cannot hide an item.
    public static (QueueItem? Item, string? Refusal) Change(JsonObject body, QueueItem? latest, string savedBy, DateTimeOffset now, Func<string> newId)
    {
        ArgumentNullException.ThrowIfNull(body);
        string? Field(string name) => body[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
        string? title = Field("title")?.Trim();
        if (latest is null && string.IsNullOrEmpty(title))
            return (null, "Not saved: a new item needs a title.");
        string? status = Field("status")?.Trim();
        if (status is not null && !Statuses.Contains(status, StringComparer.Ordinal))
            return (null, $"Not saved: status is one of {string.Join(", ", Statuses)}.");
        string? queueName = Field("queue")?.Trim();
        if (queueName is { Length: > 0 } && !Queues.Contains(queueName, StringComparer.Ordinal))
            return (null, $"Not saved: queue is one of {string.Join(", ", Queues)}.");
        IReadOnlyList<string>? waitsOn = body["waitsOn"] is JsonArray links ? links.Select(node => node?.ToString().Trim() ?? "").Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToList() : null;
        double? priority = body["priority"] is JsonValue number && number.TryGetValue(out double given) ? given : null;

        var item = new QueueItem(
            latest?.ItemId ?? newId(),
            now,
            savedBy,
            Field("queue")?.Trim() is { Length: > 0 } queue ? queue : latest?.Queue ?? DefaultQueue,
            Field("tab")?.Trim() is { Length: > 0 } tab ? tab : latest?.Tab ?? DefaultTab,
            string.IsNullOrEmpty(title) ? latest!.Title : title,
            Field("description") ?? latest?.Description ?? "",
            priority ?? latest?.Priority ?? 1000,
            status ?? latest?.Status ?? "Open",
            Field("waitingOn") ?? latest?.WaitingOn ?? "",
            Field("recurrence") ?? latest?.Recurrence ?? "",
            Field("parentId")?.Trim() ?? latest?.ParentId ?? "",
            waitsOn ?? latest?.WaitsOnIds ?? []);
        if (item.ParentId == item.ItemId || item.WaitsOnIds.Contains(item.ItemId))
            return (null, "Not saved: an item cannot be its own parent or wait on itself.");
        if (latest is not null && Same(item, latest))
            return (null, $"Not saved: {latest.Title} already reads that way.");
        return (item, null);
    }

    private static bool Same(QueueItem item, QueueItem latest)
        => item with { SavedAt = latest.SavedAt, SavedBy = latest.SavedBy, WaitsOn = latest.WaitsOn } == latest && item.WaitsOnIds.SequenceEqual(latest.WaitsOnIds);

    // Many new items in one call, as a list moved in from elsewhere arrives: each must be new and have a title, and an item may name its
    // parent by the key another in the same call gives itself, so a nested list keeps its shape. Nothing is added unless all of it can be.
    public const int MostAddedAtOnce = 500;

    public static (IReadOnlyList<QueueItem>? Items, string? Refusal) AddMany(JsonArray many, string savedBy, DateTimeOffset now, Func<string> newId)
    {
        ArgumentNullException.ThrowIfNull(many);
        if (many.Count == 0 || many.Count > MostAddedAtOnce)
            return (null, $"Not saved: add between 1 and {MostAddedAtOnce} items at once.");
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in many)
            if (node is JsonObject one && one["key"] is JsonValue key && key.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text))
                ids[text.Trim()] = newId();
        var added = new List<QueueItem>();
        foreach (var node in many)
        {
            if (node is not JsonObject one)
                return (null, "Not saved: each of items is an object.");
            if (one["itemId"] is not null)
                return (null, "Not saved: items adds new items only; change one with itemId alone.");
            var copy = (JsonObject)one.DeepClone();
            string? key = copy["key"]?.ToString().Trim();
            string? parentKey = copy["parentKey"]?.ToString().Trim();
            if (!string.IsNullOrEmpty(parentKey))
            {
                if (!ids.TryGetValue(parentKey, out string? parentId))
                    return (null, $"Not saved: no item in this call has the key {parentKey}.");
                copy["parentId"] = parentId;
            }

            string id = !string.IsNullOrEmpty(key) ? ids[key] : newId();
            var (item, refusal) = Change(copy, null, savedBy, now, () => id);
            if (item is null)
                return (null, refusal);
            added.Add(item);
        }

        return (added, null);
    }

    // One `.set-or-append` in the table's column order, WaitsOn travelling as JSON text that parse_json makes an array.
    public static string AppendCommand(IReadOnlyList<QueueItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            throw new ArgumentException("An append with no rows would write nothing and still look like a write.", nameof(items));
        var rows = items.Select(item => string.Join(", ",
            KustoText.Quote(item.ItemId),
            $"datetime({item.SavedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture)})",
            KustoText.Quote(item.SavedBy), KustoText.Quote(item.Queue), KustoText.Quote(item.Tab), KustoText.Quote(item.Title),
            KustoText.Quote(item.Description), $"real({item.Priority.ToString("R", CultureInfo.InvariantCulture)})",
            KustoText.Quote(item.Status), KustoText.Quote(item.WaitingOn), KustoText.Quote(item.Recurrence), KustoText.Quote(item.ParentId),
            KustoText.Quote(System.Text.Json.JsonSerializer.Serialize(item.WaitsOnIds))));
        return string.Join("\n",
            $".set-or-append {EveTables.QueueItems} <|",
            "datatable(ItemId: string, SavedAt: datetime, SavedBy: string, Queue: string, Tab: string, Title: string, Description: string, Priority: real, Status: string, WaitingOn: string, Recurrence: string, ParentId: string, WaitsOnJson: string)",
            "[",
            "    " + string.Join(",\n    ", rows),
            "]",
            "| project ItemId, SavedAt, SavedBy, Queue, Tab, Title, Description, Priority, Status, WaitingOn, Recurrence, ParentId, WaitsOn = parse_json(WaitsOnJson)");
    }

    public static JsonObject Json(QueueItem item)
        => new()
        {
            ["itemId"] = item.ItemId,
            ["savedAt"] = item.SavedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["savedBy"] = item.SavedBy,
            ["queue"] = item.Queue,
            ["tab"] = item.Tab,
            ["title"] = item.Title,
            ["description"] = item.Description,
            ["priority"] = item.Priority,
            ["status"] = item.Status,
            ["waitingOn"] = item.WaitingOn,
            ["recurrence"] = item.Recurrence,
            ["parentId"] = item.ParentId,
            ["waitsOn"] = new JsonArray(item.WaitsOnIds.Select(id => (JsonNode?)id).ToArray())
        };
}
