using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// get_data_size's commands and its answer: what each Data Explorer table holds, on disk and in the hot cache, and what the last day and fortnight
// wrote to it, since the cluster's storage bill is both what is kept and how often it is written.
public static class DataSize
{
    public const string FunctionName = "get_data_size";

    public const string TablesCommand = ".show tables details | project Name = TableName, TotalRowCount, TotalExtentSize, TotalOriginalSize, HotExtentSize, TotalExtents, CachingPolicy, RetentionPolicy";
    public const string ViewsCommand = ".show materialized-views details | project Name = MaterializedViewName, TotalRowCount, TotalExtentSize, TotalOriginalSize, HotExtentSize, TotalExtents, CachingPolicy, RetentionPolicy";
    public const string WritesLastDayCommand = ".show data operations | where Database == current_database() and Timestamp > ago(1d) | summarize Writes = count(), Rows = sum(RowCount), Bytes = sum(ExtentSize) by Table";
    // Whole UTC days, as Cost's are, so the two read side by side.
    public const string WritesByDayCommand = ".show data operations | where Database == current_database() and Timestamp >= startofday(ago(13d)) | summarize Writes = count(), Rows = sum(RowCount), Bytes = sum(ExtentSize) by Day = startofday(Timestamp) | order by Day asc";

    public static JsonObject Answer(IReadOnlyList<KustoRow> tables, IReadOnlyList<KustoRow> views, IReadOnlyList<KustoRow> lastDay, IReadOnlyList<KustoRow> byDay, string? viewsRefusal = null)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(lastDay);
        ArgumentNullException.ThrowIfNull(byDay);
        var writes = lastDay.GroupBy(row => row.Text("Table") ?? string.Empty, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var held = tables.Select(row => (Row: row, Kind: "Table")).Concat(views.Select(row => (Row: row, Kind: "View")))
            .OrderByDescending(each => Whole(each.Row, "TotalExtentSize")).ThenBy(each => each.Row.Text("Name"), StringComparer.Ordinal).ToArray();

        var list = new JsonArray();
        foreach (var (row, kind) in held)
        {
            string name = row.Text("Name") ?? string.Empty;
            KustoRow? wrote = writes.TryGetValue(name, out var found) ? found : null;
            list.Add(new JsonObject
            {
                ["table"] = name,
                ["kind"] = kind,
                ["rows"] = Whole(row, "TotalRowCount"),
                ["bytes"] = Whole(row, "TotalExtentSize"),
                ["originalBytes"] = Whole(row, "TotalOriginalSize"),
                ["hotBytes"] = Whole(row, "HotExtentSize"),
                ["extents"] = Whole(row, "TotalExtents"),
                ["hotDays"] = Days(row.Text("CachingPolicy"), "DataHotSpan"),
                ["keptDays"] = Days(row.Text("RetentionPolicy"), "SoftDeletePeriod"),
                ["writesLastDay"] = Whole(wrote, "Writes"),
                ["rowsAddedLastDay"] = Whole(wrote, "Rows"),
                ["bytesAddedLastDay"] = Whole(wrote, "Bytes")
            });
        }

        return new JsonObject
        {
            ["bytes"] = held.Sum(each => Whole(each.Row, "TotalExtentSize")),
            ["hotBytes"] = held.Sum(each => Whole(each.Row, "HotExtentSize")),
            ["rows"] = held.Sum(each => Whole(each.Row, "TotalRowCount")),
            // Every table's, one since dropped included, so the day's total is what was written and not what is still here.
            ["writesLastDay"] = lastDay.Sum(row => Whole(row, "Writes")),
            ["bytesAddedLastDay"] = lastDay.Sum(row => Whole(row, "Bytes")),
            ["tables"] = list,
            ["days"] = new JsonArray(byDay.Select(row => (JsonNode?)new JsonObject
            {
                ["date"] = row.Time("Day")?.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["writes"] = Whole(row, "Writes"),
                ["rows"] = Whole(row, "Rows"),
                ["bytes"] = Whole(row, "Bytes")
            }).ToArray()),
            // The views are left out of the totals when they could not be read, and the answer says so rather than reading as none.
            ["notes"] = viewsRefusal is null ? new JsonArray() : new JsonArray($"The materialized views could not be read, so they are not counted: {viewsRefusal}")
        };
    }

    private static long Whole(KustoRow? row, string column) => (long)(row?.Number(column) ?? 0d);

    // A policy's span in days, null where it sets none. Data Explorer writes the span bare or under Value, depending on the policy.
    public static double? Days(string? policy, string property)
    {
        if (string.IsNullOrWhiteSpace(policy))
            return null;
        try
        {
            if (JsonNode.Parse(policy) is not JsonObject named)
                return null;
            var span = named[property] is JsonObject wrapped ? wrapped["Value"] : named[property];
            return span is JsonValue value && value.TryGetValue(out string? text) && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var parsed)
                ? Math.Round(parsed.TotalDays, 2)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
