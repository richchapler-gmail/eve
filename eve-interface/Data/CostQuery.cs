using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// The text of the Costs and Rates reads and the names of the tables they read, apart from the store so the query can be asserted against the schema without sending it.
// See eve-documentation/DECISIONS.md#decision-data-explorer-names-and-escaping-are-declared-once.
public static class CostQuery
{
    public const string TableOverrideVariable = "MAAS_DATA_EXPLORER_COSTS_TABLE";
    public const string RatesTableOverrideVariable = "MAAS_DATA_EXPLORER_RATES_TABLE";

    // Every column the tab asks for, named here so a test can compare them with eve-graph-schema.kql, since Kusto returns an unknown column as an undifferentiated 400.
    // There is no Cost column: eve-documentation/DECISIONS.md#decision-costs-store-tokens-and-money-is-derived-on-read.
    public static readonly IReadOnlyList<string> ProjectedColumns =
    [
        "Timestamp",
        "CallId",
        "Caller",
        "Channel",
        "Model",
        "InputTokens",
        "CacheWriteTokens",
        "CacheReadTokens",
        "OutputTokens",
        "Measured",
        "TurnId"
    ];

    public static readonly IReadOnlyList<string> RateColumns =
    [
        "Model",
        "EffectiveFrom",
        "InputPerMillion",
        "CacheWritePerMillion",
        "CacheReadPerMillion",
        "OutputPerMillion"
    ];

    public static readonly IReadOnlyList<string> FilteredColumns =
    [
        "Timestamp",
        "Caller",
        "Channel"
    ];

    public static IReadOnlyList<string> ReferencedColumns =>
        ProjectedColumns.Concat(FilteredColumns).Distinct(StringComparer.Ordinal).ToList();

    // A table name is declared, not discovered, and the environment variable remains as the escape hatch: eve-documentation/DECISIONS.md#decision-data-explorer-names-and-escaping-are-declared-once.
    public static string ResolveTableName(Func<string, string?>? readEnvironment = null)
        => Resolve(TableOverrideVariable, EveTables.Costs, readEnvironment);

    public static string ResolveRatesTableName(Func<string, string?>? readEnvironment = null)
        => Resolve(RatesTableOverrideVariable, EveTables.Rates, readEnvironment);

    private static string Resolve(string variable, string fallback, Func<string, string?>? readEnvironment)
    {
        string? overridden = (readEnvironment ?? Environment.GetEnvironmentVariable)(variable);
        return string.IsNullOrWhiteSpace(overridden) ? fallback : overridden.Trim();
    }

    // The paging cursor is a timestamp, not an offset, because the table grows at the newest end while it is read; strictly less-than avoids repeating the boundary row.
    // since is separate from before and both can be set, so the tab can page backwards inside a monthly floor.
    public static string Build(
        string tableName,
        DateTimeOffset? since,
        DateTimeOffset? before,
        int rowCount,
        string? caller = null,
        string? channel = null)
    {
        var filters = new List<string>();

        if (since is { } floor)
            filters.Add($"| where Timestamp >= datetime({Kusto(floor)})");

        if (before is { } cursor)
            filters.Add($"| where Timestamp < datetime({Kusto(cursor)})");

        if (!string.IsNullOrWhiteSpace(caller))
            filters.Add($"| where Caller == {KustoText.Quote(caller.Trim())}");

        if (!string.IsNullOrWhiteSpace(channel))
        {
            // Every spelling the ledger holds, not just the current one, built from CostChannelVocabulary so the list has one home.
            var stored = CostChannelVocabulary.StoredValuesFor(channel.Trim())
                .Select(value => $"{KustoText.Quote(value)}");
            filters.Add($"| where Channel in ({string.Join(", ", stored)})");
        }

        return string.Join(
            " ",
            new[] { tableName }
                .Concat(filters)
                .Append($"| project {string.Join(", ", ProjectedColumns)}")
                .Append($"| order by Timestamp desc | take {rowCount}"));
    }

    // The analysis reads every call since a floor rather than a page, because a day's ledger and a turn's cost are wrong when calls are missing.
    // The ceiling is a guard; a read that reaches it is reported as incomplete rather than summed as if whole.
    public const int WindowRowCeiling = 50_000;

    public static readonly IReadOnlyList<string> AzureCostColumns =
    [
        "UsageDate",
        "ResourceId",
        "MeterSubCategory",
        "Cost",
        "Currency",
        "CapturedAt"
    ];

    public static readonly IReadOnlyList<string> AnthropicCostColumns =
    [
        "UsageDate",
        "Description",
        "Model",
        "CostType",
        "Cost",
        "Currency",
        "CapturedAt"
    ];

    public static readonly IReadOnlyList<string> TurnColumns =
    [
        "TurnId",
        "Timestamp",
        "Channel"
    ];

    public static string BuildWindow(string tableName, DateOnly since)
        => Build(tableName, StartOf(since), null, WindowRowCeiling);

    // Each day is the whole of its latest capture, so a charge a later capture restates away is gone rather than left at its old value.
    public static string BuildAzureDaily(string tableName, DateOnly since)
        => LatestCaptureOfEachDay(tableName, since)
           + $"| project {string.Join(", ", AzureCostColumns)} "
           + "| order by UsageDate asc, ResourceId asc, MeterSubCategory asc";

    public static string BuildAnthropicDaily(string tableName, DateOnly since)
        => LatestCaptureOfEachDay(tableName, since)
           + $"| project {string.Join(", ", AnthropicCostColumns)} "
           + "| order by UsageDate asc, Description asc";

    // The cluster's cost per hour on the last whole day Azure billed it, from the costs pipeline's latest capture of that day.
    public static string BuildClusterHourly(string tableName, DateOnly since)
        => LatestCaptureOfEachDay(tableName, since)
           + "| where ResourceId has '/providers/microsoft.kusto/clusters/' and UsageDate < startofday(now()) "
           + "| summarize Cost = sum(Cost), Currency = take_any(Currency) by UsageDate "
           + "| top 1 by UsageDate desc "
           + "| project HourlyCost = Cost / 24.0, Currency";

    // A step's cost, said for the status bar: the cluster's hours it spent at that rate, which the cluster bills busy or idle, and that it called no model.
    public static string ClusterTimeLine(TimeSpan elapsed, decimal? hourly)
        => hourly is decimal rate
            ? $"Cost: about {CostMoney.Format(rate * (decimal)elapsed.TotalHours)} of Data Explorer time it bills busy or idle, no model calls"
            : "Cost: no model calls, Data Explorer time priced once the costs pipeline has captured a whole day";

    private static string LatestCaptureOfEachDay(string tableName, DateOnly since)
        => $"let costDays = {tableName} | where UsageDate >= datetime({Kusto(StartOf(since))}); "
           + "costDays | join kind=inner (costDays | summarize CapturedAt = max(CapturedAt) by UsageDate) on UsageDate, CapturedAt ";

    // One row per exchange, grouped as the Transcripts tab groups them, so a row without a TurnId is still a turn; its ExchangeId stands in, matching no Costs row.
    public static string BuildTurns(string transcriptsTableName, DateOnly since)
        => $"{transcriptsTableName} | where Timestamp >= datetime({Kusto(StartOf(since))}) "
           + $"| where Role != '{TranscriptRoles.Feedback}' and isnotempty(ExchangeId) "
           + "| summarize Timestamp = min(Timestamp), TurnId = max(TranscriptId), Channel = max(tostring(Payload.Channel)) by ExchangeId "
           + "| extend TurnId = iif(isempty(TurnId), ExchangeId, TurnId) "
           + $"| project {string.Join(", ", TurnColumns)} "
           + "| order by Timestamp desc";

    private static DateTimeOffset StartOf(DateOnly day)
        => new(day.Year, day.Month, day.Day, 0, 0, 0, TimeSpan.Zero);

    // The whole rate table, every time, because pricing a call needs the rate in force when it ran and the table is only tens of rows.
    // Ordered oldest-first, stated rather than left to Kusto, and re-sorted newest-first by CostRateTable.
    public static string BuildRates(string tableName)
        => $"{tableName} | project {string.Join(", ", RateColumns)} | order by Model asc, EffectiveFrom asc";

    private static string Kusto(DateTimeOffset value)
        => value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
}
