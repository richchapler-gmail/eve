using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// The text of the Logs read and the name of its table, apart from DataExplorerLogStore so a test can check it against the schema.
// See ResolveTableName for why a recorded table name is not trusted.
public static class LogQuery
{
    // Kept as the published name though the table is Logs, because a machine may already set the variable under this name.
    public const string TableOverrideVariable = "MAAS_DATA_EXPLORER_APP_LOGS_TABLE";

    // Named here so a test can check them against eve-graph-schema.kql, since a dropped column would be an undifferentiated 400.
    // Eve MCP's tool and the function app's function that read these rows, one name for both, as every function is named.
    public const string ReadLogsFunctionName = "read_logs";

    public static readonly IReadOnlyList<string> ProjectedColumns =
    [
        "Timestamp",
        "LogId",
        "Level",
        "Message",
        "Type",
        "Activity",
        "Outcome",
        // The per-Type payload, projected because the tab renders it under a clicked row and copies it beneath every row.
        "Detail",
        // Projected though nothing filters on them yet, so one query by TurnId reads a whole turn across components.
        "Channel",
        "TurnId",
        // Shown beside Type, so a line says which computer, phone or service wrote it.
        "Source"
    ];

    // Columns the query names in a predicate rather than a projection. Same requirement, different
    // clause, so they are listed separately rather than folded into the projection.
    public static readonly IReadOnlyList<string> FilteredColumns =
    [
        "Type",
        "Timestamp",
        // Filtered as well as projected: the tab shows WARN and ERROR by default. See Build.
        "Level",
        // Filtered as well as projected: it carries the marker that identifies remembered Learn rows.
        "LogId"
    ];

    // Every column the query names anywhere.
    public static IReadOnlyList<string> ReferencedColumns =>
        ProjectedColumns.Concat(FilteredColumns).Distinct(StringComparer.Ordinal).ToList();

    // One read is one screenful, read again on every auto-refresh tick; declared beside the query text because
    // the page size and the text that fetches it are one contract.
    public const int PageSize = 50;

    // A table name is declared once: eve-documentation/DECISIONS.md#decision-data-explorer-names-and-escaping-are-declared-once.
    // The environment variable stays as a deliberate escape hatch for pointing the tab at a copy of the table.
    public static string ResolveTableName(Func<string, string?>? readEnvironment = null)
    {
        string? overridden = (readEnvironment ?? Environment.GetEnvironmentVariable)(TableOverrideVariable);
        return string.IsNullOrWhiteSpace(overridden) ? EveTables.Logs : overridden.Trim();
    }

    // Where the page was read from and when, and nothing more: which rows the page leaves out is the Type and Level filters' to show.
    public static string StatusLine(string sourceLabel, DateTimeOffset readAt)
        => $"{sourceLabel}, read {DisplayClock.Clock(readAt)}";

    public static string UpdatedLine(DateTimeOffset readAt) => $"Last updated {DisplayClock.Clock(readAt)}";

    public static string FooterLine(string sourceLabel, DateTimeOffset readAt)
        => $"{StatusLine(sourceLabel, readAt)}.";

    // `before` walks backwards into history and `after` catches up on what has landed since; never both,
    // because a read either deepens the page or tops it up.
    public static string Build(
        string tableName,
        string? type,
        DateTimeOffset? before,
        int rowCount,
        string? level = null,
        DateTimeOffset? after = null,
        DateTimeOffset? since = null,
        string? search = null)
    {
        if (before is not null && after is not null)
            throw new ArgumentException("A log read is either older than a cursor or newer than one, never both.", nameof(after));

        var filters = Filters(type, level, since);

        // Searched in Kusto before `take`, so a search finds every match in the period, not only those among the newest rows.
        if (!string.IsNullOrWhiteSpace(search))
            filters.Add($"| where Message contains {KustoText.Quote(search.Trim())} or Detail contains {KustoText.Quote(search.Trim())}");

        // Strictly less-than, so the boundary row is not returned twice.
        if (before is { } cursor)
            filters.Add($"| where Timestamp < datetime({cursor.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffffffZ})");

        // Strictly greater-than, for the same reason in the other direction.
        if (after is { } newest)
            filters.Add($"| where Timestamp > datetime({newest.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffffffZ})");

        // A catch-up read is ascending, so a burst bigger than one page cannot leave a hole the cursor has
        // already passed; the caller reverses, so every read still hands back newest first.
        string order = after is null ? "desc" : "asc";

        return string.Join(
            " ",
            new[] { tableName }
                .Concat(filters)
                .Append($"| project {string.Join(", ", ProjectedColumns)}")
                .Append($"| order by Timestamp {order} | take {rowCount}"));
    }

    // A filter's values as the Logs page's multi-select and read_logs both send them, "ERROR,WARN", each trimmed; none is every value.
    public static IReadOnlyList<string> Choices(string? joined)
        => string.IsNullOrWhiteSpace(joined) ? [] : joined.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    // The predicate every page shares, so a page read older or newer admits the same rows.
    private static List<string> Filters(string? type, string? level, DateTimeOffset? since = null)
    {
        var filters = new List<string>();

        // The time range comes first, so Kusto narrows by time before it reads Level, Type and LogId.
        if (since is { } start)
            filters.Add($"| where Timestamp >= datetime({start.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffffffZ})");

        // Filtered in Kusto before `take`, because filtering after it gives short pages and stalls the cursor.
        // Deploy matches its current spelling only: eve-documentation/DECISIONS.md#decision-the-log-filter-matches-deploy-on-its-current-spelling.
        string levels = string.Join(", ", LogLevels.Written.Select(level => KustoText.Quote(level.ToLowerInvariant())));
        string narrated = string.Join(
            ", ",
            LogLevels.NarratedTypes.Select(value => $"{KustoText.Quote(value.ToLowerInvariant())}"));

        filters.Add(
            $"| where tolower(Level) in ({levels})"
            + $" or tolower(Type) in ({narrated})"
            + $" or LogId contains {KustoText.Quote(LogMarkers.Remembered)}");

        // Matched against every spelling the value has ever had, not just the current one, so
        // selecting a member does not show less history than selecting nothing. See LogVocabulary.
        if (Choices(type) is { Count: > 0 } types)
        {
            string stored = string.Join(
                ", ",
                types.SelectMany(LogVocabulary.StoredValuesFor).Distinct(StringComparer.Ordinal).Select(value => $"{KustoText.Quote(value)}"));

            filters.Add($"| where Type in ({stored})");
        }

        // Narrows what the clause above admitted, rather than replacing it: selecting INFO is how the
        // deploy and remembered rows are read on their own. Case-insensitive, because four writers spelled Level differently.
        if (Choices(level) is { Count: > 0 } chosenLevels)
            filters.Add($"| where tolower(Level) in ({string.Join(", ", chosenLevels.Select(each => KustoText.Quote(each.ToLowerInvariant())))})");

        return filters;
    }
}

// The span of time the Logs tab reads and Copy carries; Last hour by default, because a whole-table copy ran to 29,271 lines.
public enum LogTimeRange
{
    LastHour,
    ThisSession,
    Today,
    Everything
}

public static class LogTimeRanges
{
    public const LogTimeRange Default = LogTimeRange.LastHour;

    public static readonly IReadOnlyList<LogTimeRange> All = [LogTimeRange.LastHour, LogTimeRange.ThisSession, LogTimeRange.Today, LogTimeRange.Everything];

    public static string Label(LogTimeRange range) => range switch
    {
        LogTimeRange.LastHour => "Last Hour",
        LogTimeRange.ThisSession => "This Session",
        LogTimeRange.Today => "Today",
        _ => "Everything"
    };

    // The setting's stored word back to a range; anything unknown, or nothing stored, is the default.
    public static LogTimeRange Parse(string? stored)
        => Enum.TryParse(stored, ignoreCase: false, out LogTimeRange range) && All.Contains(range) ? range : Default;

    // A range whose start moves with the clock is read whole on every refresh, because topping up only adds newer rows and would keep ones the range has left.
    public static bool Slides(LogTimeRange range) => range is LogTimeRange.LastHour or LogTimeRange.Today;

    // Where the range starts: an hour before now, when eve last started, midnight in the display time zone, or no limit.
    public static DateTimeOffset? Since(LogTimeRange range, DateTimeOffset now, DateTimeOffset sessionStartedAt, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        switch (range)
        {
            case LogTimeRange.LastHour:
                return now.AddHours(-1);
            case LogTimeRange.ThisSession:
                return sessionStartedAt;
            case LogTimeRange.Today:
                var local = TimeZoneInfo.ConvertTime(now, zone);
                var midnight = new DateTime(local.Year, local.Month, local.Day, 0, 0, 0, DateTimeKind.Unspecified);
                return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight));
            default:
                return null;
        }
    }
}
