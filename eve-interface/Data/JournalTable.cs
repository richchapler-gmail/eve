using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// One journal entry: a thought, an observation or an intention of eve's, its topics, and the queue items it gave rise to or concerns.
public sealed record JournalEntry(string EntryId, DateTimeOffset WrittenAt, string Kind, string Text, IReadOnlyList<string> Topics, IReadOnlyList<string> ItemIds, string Corrects);

// write_journal_entry's and read_journal's writing and reading of Journal. eve-documentation/DECISIONS.md#decision-eve-keeps-a-journal-of-her-own
public static class JournalTable
{
    public const string WriteFunctionName = "write_journal_entry";
    public const string ReadFunctionName = "read_journal";
    public static readonly string[] Kinds = ["Thought", "Observation", "Intention"];
    public const int MostRead = 200;

    private const string Columns = "EntryId, WrittenAt, Kind, Text, Topics = tostring(Topics), ItemIds = tostring(ItemIds), Corrects";

    // The newest entries first, narrowed to a topic or words in the text when given.
    public static string ReadQuery(string? topic, string? words, int count)
    {
        var filters = new List<string>();
        if (!string.IsNullOrWhiteSpace(topic)) filters.Add($"set_has_element(Topics, {KustoText.Quote(topic.Trim())})");
        if (!string.IsNullOrWhiteSpace(words)) filters.Add($"Text has {KustoText.Quote(words.Trim())}");
        string where = filters.Count == 0 ? string.Empty : " | where " + string.Join(" and ", filters);
        return $"{EveTables.Journal}{where} | order by WrittenAt desc | take {Math.Clamp(count, 1, MostRead).ToString(CultureInfo.InvariantCulture)} | project {Columns}";
    }

    public static IReadOnlyList<JournalEntry> Read(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => !string.IsNullOrEmpty(row.Text("EntryId")) && row.Time("WrittenAt") is not null)
            .Select(row => new JournalEntry(row.Text("EntryId")!, row.Time("WrittenAt")!.Value, row.Text("Kind") ?? "", row.Text("Text") ?? "",
                List(row.Text("Topics")), List(row.Text("ItemIds")), row.Text("Corrects") ?? ""))
            .ToList();

    // An entry from a call: words are needed, a kind outside Kinds is refused, topics and items are lists of words.
    public static (JournalEntry? Entry, string? Refusal) New(JsonObject body, DateTimeOffset now, Func<string> newId)
    {
        ArgumentNullException.ThrowIfNull(body);
        string? text = body["text"] is JsonValue words && words.TryGetValue(out string? given) ? given?.Trim() : null;
        if (string.IsNullOrEmpty(text))
            return (null, "Not written: an entry needs its words.");
        string kind = body["kind"] is JsonValue named && named.TryGetValue(out string? k) && !string.IsNullOrWhiteSpace(k) ? k.Trim() : "Thought";
        if (!Kinds.Contains(kind, StringComparer.Ordinal))
            return (null, $"Not written: kind is one of {string.Join(", ", Kinds)}.");
        string corrects = body["corrects"] is JsonValue c && c.TryGetValue(out string? id) ? id?.Trim() ?? "" : "";
        return (new JournalEntry(newId(), now, kind, text, Strings(body["topics"]), Strings(body["itemIds"]), corrects), null);
    }

    public static string AppendCommand(JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string at = entry.WrittenAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
        return string.Join("\n",
            $".set-or-append {EveTables.Journal} <|",
            "datatable(EntryId: string, WrittenAt: datetime, Kind: string, Text: string, TopicsJson: string, ItemIdsJson: string, Corrects: string)",
            "[",
            $"    {KustoText.Quote(entry.EntryId)}, datetime({at}), {KustoText.Quote(entry.Kind)}, {KustoText.Quote(entry.Text)}, "
                + $"{KustoText.Quote(JsonSerializer.Serialize(entry.Topics))}, {KustoText.Quote(JsonSerializer.Serialize(entry.ItemIds))}, {KustoText.Quote(entry.Corrects)}",
            "]",
            "| project EntryId, WrittenAt, Kind, Text, Topics = parse_json(TopicsJson), ItemIds = parse_json(ItemIdsJson), Corrects");
    }

    public static JsonObject Json(JournalEntry entry)
        => new()
        {
            ["entryId"] = entry.EntryId,
            ["writtenAt"] = entry.WrittenAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["kind"] = entry.Kind,
            ["text"] = entry.Text,
            ["topics"] = new JsonArray(entry.Topics.Select(topic => (JsonNode?)topic).ToArray()),
            ["itemIds"] = new JsonArray(entry.ItemIds.Select(id => (JsonNode?)id).ToArray()),
            ["corrects"] = entry.Corrects
        };

    private static IReadOnlyList<string> Strings(JsonNode? node)
        => node is JsonArray array ? array.Select(item => item?.ToString().Trim() ?? "").Where(item => item.Length > 0).Distinct(StringComparer.Ordinal).ToList() : [];

    private static IReadOnlyList<string> List(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return Strings(JsonNode.Parse(json)); }
        catch (JsonException) { return []; }
    }
}
