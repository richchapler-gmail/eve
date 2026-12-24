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

    public const string TablesCommand = ".show tables details | project Name = TableName, TotalRowCount, TotalExtentSize, TotalOriginalSize, HotExtentSize, TotalExtents, CachingPolicy, RetentionPolicy, MaxExtentsCreationTime, DocString";
    public const string ViewsCommand = ".show materialized-views details | project Name = MaterializedViewName, TotalRowCount, TotalExtentSize, TotalOriginalSize, HotExtentSize, TotalExtents, CachingPolicy, RetentionPolicy, MaxExtentsCreationTime, DocString";
    // What feeds each table and view, so the list says what the drawing of the tables said with arrows.
    public const string UpdatePoliciesCommand = ".show table * policy update";
    public const string ViewSourcesCommand = ".show materialized-views | project Name, SourceTable";
    public const string WritesLastDayCommand = ".show data operations | where Database == current_database() and Timestamp > ago(1d) | summarize Writes = count(), Rows = sum(RowCount), Bytes = sum(ExtentSize) by Table";
    // Whole UTC days, as Cost's are, so the two read side by side.
    public const string WritesByDayCommand = ".show data operations | where Database == current_database() and Timestamp >= startofday(ago(13d)) | summarize Writes = count(), Rows = sum(RowCount), Bytes = sum(ExtentSize) by Day = startofday(Timestamp) | order by Day asc";

    // A table an import makes, and a view, have no docstring in the schema script, so their words are here.
    private static readonly IReadOnlyDictionary<string, string> MadeElsewhere = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [EveTables.Questions] = "Every benchmark's questions with their expected answers, loaded by Import.",
        [EveTables.Conversations] = "The conversations each benchmark's questions are asked about, loaded by Import.",
        [EveTables.QuestionSetVersions] = "Each version of a question set after the first, a row each.",
        [EveTables.NodeFirstAndLastSeen] = "Each noun and place once, with when it was first and last said."
    };

    public static JsonObject Answer(IReadOnlyList<KustoRow> tables, IReadOnlyList<KustoRow> views, IReadOnlyList<KustoRow> lastDay, IReadOnlyList<KustoRow> byDay, string? viewsRefusal = null,
        IReadOnlyDictionary<string, string>? filledBy = null, string? filledByRefusal = null)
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
                ["description"] = row.Text("DocString") is { Length: > 0 } words ? words : MadeElsewhere.GetValueOrDefault(name) ?? string.Empty,
                ["filledBy"] = filledBy?.GetValueOrDefault(name) ?? string.Empty,
                ["lastWrite"] = (row.Time("MaxExtentsCreationTime") is { Year: > 1 } wroteAt ? wroteAt : (DateTimeOffset?)null)?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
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
            ["notes"] = new JsonArray(new[]
            {
                viewsRefusal is null ? null : $"The materialized views could not be read, so they are not counted: {viewsRefusal}",
                filledByRefusal is null ? null : $"What fills each table could not be read: {filledByRefusal}"
            }.OfType<string>().Select(note => (JsonNode?)note).ToArray())
        };
    }

    // Each table an update policy or a view fills, by name, and what it is filled from; a table no policy feeds is written by eve's functions
    // and is left out, since the cluster cannot say which.
    public static IReadOnlyDictionary<string, string> FilledBy(IReadOnlyList<KustoRow> policies, IReadOnlyList<KustoRow> views)
    {
        ArgumentNullException.ThrowIfNull(policies);
        ArgumentNullException.ThrowIfNull(views);
        var filled = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in policies)
        {
            string name = (row.Text("EntityName") ?? string.Empty).Split('.').Last().Trim('[', ']', '\'', '"', ' ');
            string sources = string.Join(", ", Policies(row.Raw("Policy"))
                .Where(policy => policy["IsEnabled"] is JsonValue enabled && enabled.TryGetValue(out bool on) && on)
                .Select(policy => $"{policy["Source"]} by {(policy["Query"]?.ToString() ?? string.Empty).Replace("()", string.Empty, StringComparison.Ordinal)}"));
            if (name.Length > 0 && sources.Length > 0)
                filled[name] = sources;
        }
        foreach (var view in views)
            if (view.Text("Name") is { Length: > 0 } name)
                filled[name] = $"{view.Text("SourceTable")}, as a view";
        return filled;
    }

    private static IEnumerable<JsonObject> Policies(string policy)
    {
        try
        {
            return policy.Length > 0 && JsonNode.Parse(policy) is JsonArray policies ? policies.OfType<JsonObject>() : [];
        }
        catch (JsonException)
        {
            return [];
        }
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
