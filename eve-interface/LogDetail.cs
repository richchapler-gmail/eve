using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace maas;

// Detail's shape differs by Type, so it is rendered as key-per-line without knowing its fields; anything that
// cannot be flattened or parsed is printed as it is, never dropped or replaced.
public static class LogDetail
{
    // Two spaces, because these lines sit under a row that is already indented by the list itself.
    private const string Indent = "  ";

    // Model first, because a row with no TurnId has only Detail to name its model;
    // keys not listed follow in the order they arrived.
    private static readonly string[] LeadingKeys =
    [
        "Model", "TurnId", "NodesWritten", "EdgesWritten", "NewNodes", "NewEdges", "RowsOwed"
    ];

    public static bool IsEmpty(string? detail)
        => string.IsNullOrWhiteSpace(detail)
        || detail!.Trim() is "{}" or "null" or "[]";

    // One "Key: value" per line, indented. Returns empty for a row that carried no Detail, so a caller
    // can tell "nothing to show" from "something to show" without parsing the result.
    public static string Format(string? detail)
    {
        if (IsEmpty(detail))
            return string.Empty;

        string text = detail!.Trim();

        if (!TryReadPairs(text, out var pairs))
            return Indent + text;

        var builder = new StringBuilder();

        foreach (var (key, value) in pairs)
        {
            if (builder.Length > 0)
                builder.Append('\n');

            builder.Append(Indent).Append(key).Append(": ").Append(value);
        }

        return builder.ToString();
    }

    private static bool TryReadPairs(string text, out IReadOnlyList<(string Key, string Value)> pairs)
    {
        pairs = [];

        try
        {
            using var document = JsonDocument.Parse(text);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            var read = document.RootElement
                .EnumerateObject()
                .Select(property => (property.Name, Value: Flatten(property.Value)))
                .ToList();

            if (read.Count == 0)
                return false;

            pairs = read
                .OrderBy(pair => Rank(pair.Name))
                .ToList();

            return true;
        }
        catch (JsonException)
        {
            // Not JSON, or not JSON this understands. The caller prints it as it stands.
            return false;
        }
    }

    private static int Rank(string key)
    {
        int index = Array.IndexOf(LeadingKeys, key);
        return index < 0 ? LeadingKeys.Length : index;
    }

    // Scalars become themselves; anything nested stays JSON rather than being invented into prose.
    private static string Flatten(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Select(Flatten)),
        _ => value.GetRawText()
    };

    public static string Plural(int count, string noun)
        => $"{count.ToString(CultureInfo.InvariantCulture)} {noun}{(count == 1 ? string.Empty : "s")}";
}
