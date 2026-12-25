using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// Reads a Kusto v2 response into rows that outlive the JsonDocument, by cloning each element so it is detached from the pooled buffer.
// There is one reader, so every caller gets detached rows.
public static class KustoTable
{
    // The rows of the primary result, by column name; a response with no primary result, Columns or Rows reads as no rows.
    public static IReadOnlyList<KustoRow> Read(string responseText)
    {
        if (string.IsNullOrWhiteSpace(responseText))
            return [];

        using var document = JsonDocument.Parse(responseText);
        var primaryTable = FindPrimaryResultTable(document.RootElement);

        if (primaryTable.ValueKind != JsonValueKind.Object ||
            !primaryTable.TryGetProperty("Columns", out var columns) ||
            !primaryTable.TryGetProperty("Rows", out var rows))
            return [];

        // The first of two names that differ only in case is the one read, rather than the read throwing.
        var columnIndex = columns.EnumerateArray()
            .Select((column, index) => new { Name = GetColumnName(column), Index = index })
            .Where(column => !string.IsNullOrWhiteSpace(column.Name))
            .GroupBy(column => column.Name!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Index, StringComparer.OrdinalIgnoreCase);

        // CLONED BEFORE THE DOCUMENT IS DISPOSED. This is the whole point of the file; see above.
        return rows.EnumerateArray()
            .Where(row => row.ValueKind == JsonValueKind.Array)
            .Select(row => new KustoRow(row.Clone(), columnIndex))
            .ToList();
    }

    // Why a response that answered 200 did not finish, in the cluster's words, or null when it did: a query past a limit sends what rows it had, often none.
    // platform-a-query-that-runs-out-of-memory-answers-with-no-rows
    public static string? Unfinished(string responseText)
    {
        if (string.IsNullOrWhiteSpace(responseText))
            return null;
        using var document = JsonDocument.Parse(responseText);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return UnfinishedV1(document.RootElement);
        foreach (var frame in document.RootElement.EnumerateArray())
        {
            if (frame.ValueKind != JsonValueKind.Object || !frame.TryGetProperty("HasErrors", out var hasErrors) || hasErrors.ValueKind != JsonValueKind.True)
                continue;
            if (!frame.TryGetProperty("OneApiErrors", out var errors))
                return "no reason given";
            // The reason alone: whole, the wrapping took the room Logs gives it and cut off which limit was passed.
            var reasons = errors.ValueKind == JsonValueKind.Array ? errors.EnumerateArray().Select(KustoRequest.ReasonIn).OfType<string>().Distinct().ToList() : [];
            string said = reasons.Count > 0 ? string.Join("; ", reasons) : errors.GetRawText();
            return Cut(said);
        }
        return null;
    }

    // v1 has no last frame: where the rows stop, it puts {"Exceptions":[...]} in place of a row.
    private static string? UnfinishedV1(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Tables", out var tables) || tables.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var table in tables.EnumerateArray())
        {
            if (table.ValueKind != JsonValueKind.Object || !table.TryGetProperty("Rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var row in rows.EnumerateArray())
                if (row.ValueKind == JsonValueKind.Object && row.TryGetProperty("Exceptions", out var exceptions))
                    return Cut(exceptions.GetRawText());
        }
        return null;
    }

    private static string Cut(string said) => said.Length <= 600 ? said : said[..600];

    // The response when the cluster finished it; one it gave up on throws with its words, so a failed read never looks like nothing found.
    // decision-a-failed-read-is-not-an-empty-result
    public static string Finished(string responseText)
        => Unfinished(responseText) is { } said ? throw new InvalidOperationException($"Data Explorer did not finish the query: {said}") : responseText;

    // The same rows as JSON objects keyed by column name, for the functions whose results carry the rows on as JSON.
    public static IReadOnlyList<JsonObject> ReadObjects(string responseText)
        => Read(responseText).Select(row => row.ToJsonObject()).ToList();

    // v2 wraps the tables in an object; v1 and some responses send a bare array. Both are accepted
    // because both have been observed from the same cluster.
    private static JsonElement FindPrimaryResultTable(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("Tables", out var tables) &&
            tables.ValueKind == JsonValueKind.Array)
            return FindPrimaryResultTableInArray(tables);

        if (root.ValueKind == JsonValueKind.Array)
            return FindPrimaryResultTableInArray(root);

        return default;
    }

    private static JsonElement FindPrimaryResultTableInArray(JsonElement tables)
    {
        foreach (var table in tables.EnumerateArray())
        {
            if (table.ValueKind == JsonValueKind.Object &&
                table.TryGetProperty("TableKind", out var tableKind) &&
                tableKind.GetString() == "PrimaryResult")
                return table;
        }

        // A response that does not label its tables still has exactly one shaped like a result.
        foreach (var table in tables.EnumerateArray())
        {
            if (table.ValueKind == JsonValueKind.Object &&
                table.TryGetProperty("Columns", out _) &&
                table.TryGetProperty("Rows", out _))
                return table;
        }

        return default;
    }

    private static string? GetColumnName(JsonElement column)
    {
        return column.ValueKind switch
        {
            JsonValueKind.Object when column.TryGetProperty("ColumnName", out var columnName) => columnName.GetString(),
            JsonValueKind.Object when column.TryGetProperty("Name", out var name) => name.GetString(),
            JsonValueKind.Array when column.GetArrayLength() > 0 => column[0].GetString(),
            _ => null
        };
    }
}

// Read by column name rather than position, so an inserted column does not silently break it; KustoTable.Read clones the element first.
public readonly struct KustoRow(JsonElement row, IReadOnlyDictionary<string, int> columnIndex)
{
    public string? Text(string name)
    {
        if (columnIndex == null || !columnIndex.TryGetValue(name, out int index) || index >= row.GetArrayLength())
            return null;

        var value = row[index];
        return value.ValueKind == JsonValueKind.Null ? null : value.ToString();
    }

    // A time with no offset is UTC, the only zone Data Explorer writes.
    public DateTimeOffset? Time(string name)
        => DateTimeOffset.TryParse(Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;

    // Null rather than zero when the cell is empty, because a threshold that is absent and one that is 0 are different things.
    public double? Number(string name)
        => double.TryParse(Text(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : null;

    // A flag arrives as a bool or as 0 and 1, depending on the column's type.
    public bool Flag(string name)
    {
        string? text = Text(name);
        if (string.IsNullOrWhiteSpace(text))
            return false;

        return bool.TryParse(text, out bool parsed)
            ? parsed
            : int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) && number != 0;
    }

    // A dynamic column as the JSON it arrived as, since ToString would flatten an object; a string is returned unquoted.
    public string Raw(string name)
    {
        if (columnIndex == null || !columnIndex.TryGetValue(name, out int index) || index >= row.GetArrayLength())
            return string.Empty;

        var value = row[index];
        return value.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
            JsonValueKind.String => value.GetString() ?? string.Empty,
            _ => value.GetRawText()
        };
    }

    // Every column the row has, in the result's order, each value as the JSON it arrived as.
    public JsonObject ToJsonObject()
    {
        var named = new JsonObject();
        if (columnIndex == null)
            return named;

        foreach (var (name, index) in columnIndex.OrderBy(column => column.Value))
            if (index < row.GetArrayLength())
                named[name] = JsonNode.Parse(row[index].GetRawText());

        return named;
    }

    // A dynamic array of strings, whether it arrived as JSON or as JSON-encoded text; anything else reads as empty.
    public IReadOnlyList<string> Strings(string name)
    {
        string raw = Raw(name);
        if (raw.Length == 0 || raw[0] != '[')
            return [];
        try
        {
            using var document = JsonDocument.Parse(raw);
            return document.RootElement.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public int Int(string name)
        => int.TryParse(Text(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;

    public bool? Bool(string name)
    {
        string? text = Text(name);
        return text == null ? null : bool.TryParse(text, out bool parsed) ? parsed : null;
    }

    // Decimal rather than double, because parsing the wire text straight into decimal keeps 3.75 as 3.75.
    public decimal Money(string name)
        => decimal.TryParse(Text(name), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal parsed)
            ? parsed
            : 0m;
}
