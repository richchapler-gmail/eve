using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What the web interface's Logs page draws, as the desktop's Logs page drew it: a page of rows newest first, a run's rows on one instant in the
// order it did them, consecutive repeats of one sentence collapsed into a row with its count and window, and each row's detail formatted.
public static class LogsPage
{
    public const string FunctionName = "get_logs";

    // How far back the page reads: the desktop's ranges less This Session, which has no meaning in a browser.
    public static readonly IReadOnlyList<string> Ranges = ["Last Hour", "Last 24 Hours", "Today", "Last 7 Days", "Last 30 Days", "Everything"];

    public static DateTimeOffset? Since(string? range, DateTimeOffset now, TimeSpan offset) => range switch
    {
        "Last 24 Hours" => now.AddHours(-24),
        "Today" => new DateTimeOffset(now.ToOffset(offset).Date, offset),
        "Last 7 Days" => now.AddDays(-7),
        "Last 30 Days" => now.AddDays(-30),
        "Everything" => null,
        _ => now.AddHours(-1)
    };

    public static string Query(JsonObject body, DateTimeOffset now, IReadOnlyList<string>? onlyTypes = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        string? Text(string name) => body[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
        int offsetMinutes = body["offsetMinutes"] is JsonValue minutes && minutes.TryGetValue(out int given) ? Math.Clamp(given, -14 * 60, 14 * 60) : 0;
        DateTimeOffset? before = Text("before") is { } cursor && DateTimeOffset.TryParse(cursor, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null;
        return LogQuery.Build(EveTables.Logs, Text("types"), before, Paging.RowsPerPage, Text("levels"), since: Since(Text("range"), now, TimeSpan.FromMinutes(offsetMinutes)), search: Text("search"), onlyTypes: onlyTypes);
    }

    private static string Field(JsonObject row, string name) => row[name] switch { null => "", JsonValue value => value.ToString(), JsonNode node => node.ToJsonString() };

    private static int ActivityRank(string activity) => activity switch { "read-transcript" => 0, "node" => 1, "edge" => 2, "discarded" => 3, _ => 4 };

    // The rows as the page draws them, with the oldest instant read, so Older reads on from it, and whether a full page came back.
    public static JsonObject Answer(IReadOnlyList<JsonObject> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var shown = new List<JsonObject>();
        JsonObject? previous = null;
        foreach (var row in rows.OrderByDescending(row => Time(row)).ThenBy(row => ActivityRank(Field(row, "Activity"))))
        {
            bool detail = Field(row, "LogId").Contains('|', StringComparison.Ordinal);
            if (previous is not null && !detail && !(previous["isDetail"]?.GetValue<bool>() ?? false)
                && new[] { "Type", "Source", "Level", "Message" }.All(name => previous[name.ToLowerInvariant()]?.GetValue<string>() == Field(row, name)))
            {
                previous["count"] = previous["count"]!.GetValue<int>() + 1;
                previous["from"] = Time(row).UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
                continue;
            }
            string stamp = Time(row).UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
            previous = new JsonObject
            {
                ["from"] = stamp, ["to"] = stamp, ["count"] = 1, ["isDetail"] = detail,
                ["type"] = Field(row, "Type"), ["source"] = Field(row, "Source"), ["level"] = Field(row, "Level"), ["message"] = Field(row, "Message"),
                ["activity"] = Field(row, "Activity"), ["outcome"] = Field(row, "Outcome"), ["logId"] = Field(row, "LogId"),
                ["detail"] = LogDetail.Format(Field(row, "Detail"))
            };
            shown.Add(previous);
        }
        return new JsonObject
        {
            ["rows"] = new JsonArray(shown.Select(row => (JsonNode?)row).ToArray()),
            ["oldest"] = rows.Count == 0 ? null : rows.Min(Time).UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            ["more"] = rows.Count >= Paging.RowsPerPage,
            ["types"] = new JsonArray(LogTypes.FilterValues.Where(type => type != LogTypes.FilterAll).Select(type => (JsonNode?)type).ToArray()),
            ["levels"] = new JsonArray(LogLevels.FilterValues.Where(level => level != LogLevels.FilterAll).Select(level => (JsonNode?)level).ToArray()),
            ["ranges"] = new JsonArray(Ranges.Select(range => (JsonNode?)range).ToArray())
        };
    }

    private static DateTimeOffset Time(JsonObject row)
        => DateTimeOffset.TryParse(Field(row, "Timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at : DateTimeOffset.MinValue;
}
