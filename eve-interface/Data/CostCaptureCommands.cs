using System;

namespace maas.Data;

// The costs pipeline's window and its two appends, as Data Factory expressions and KQL, built apart from the deploy step so tests can drive them.
// Each Web call's JSON is embedded in the command as a dynamic literal, so the mapping runs in Kusto and column positions are read from the response.
public static class CostCaptureCommands
{
    public const string WindowDaysParameter = "windowDays";
    public const string WindowEndDaysAgoParameter = "windowEndDaysAgo";

    // A week re-read every day covers Azure's lag of up to 72 hours and most restatements: decision-a-cost-capture-rereads-a-trailing-window-and-readers-take-the-latest.
    public const int DefaultWindowDays = 7;

    // The most daily buckets Anthropic's cost report returns on one page; the request asks for all of them.
    public const int AnthropicBucketsPerPage = 31;

    public const string AnthropicVersion = "2023-06-01";

    // T and Z are not .NET format specifiers, so they are copied through and the result is RFC 3339 UTC.
    private const string TimeFormat = "yyyy-MM-ddTHH:mm:ssZ";

    // Whole UTC days: the window starts windowDays before its end, and ends windowEndDaysAgo days before today began, so today's partial day is never read.
    public static string WindowStartExpression
        => $"formatDateTime(addDays(startOfDay(utcNow()), mul(-1, add(pipeline().parameters.{WindowDaysParameter}, pipeline().parameters.{WindowEndDaysAgoParameter}))), '{TimeFormat}')";

    public static string WindowEndExpression
        => $"formatDateTime(addDays(startOfDay(utcNow()), mul(-1, pipeline().parameters.{WindowEndDaysAgoParameter})), '{TimeFormat}')";

    // Cost Management's "to" is inclusive, so it is the last second before the end Anthropic is given.
    public static string AzureWindowLastSecondExpression
        => $"formatDateTime(addSeconds(addDays(startOfDay(utcNow()), mul(-1, pipeline().parameters.{WindowEndDaysAgoParameter})), -1), '{TimeFormat}')";

    // The cost report for the window, grouped by description so each line names its model and token type.
    public static string AnthropicCostReportUrl(string costReportAddress)
        => $"{costReportAddress}?starting_at=@{{{WindowStartExpression}}}&ending_at=@{{{WindowEndExpression}}}"
           + $"&bucket_width=1d&limit={AnthropicBucketsPerPage}&group_by%5B%5D=description";

    // True when Cost Management returned every row on one page; a nextLink means rows were left behind.
    public static string AzureCostsFitOnePageExpression(string queryActivity)
        => $"@equals(coalesce(activity('{queryActivity}').output.properties?.nextLink, ''), '')";

    public static string AnthropicCostsFitOnePageExpression(string queryActivity)
        => $"@not(equals(activity('{queryActivity}').output?.has_more, true))";

    // Positions are read from properties.columns, because Cost Management orders its columns as it chooses; UsageDate arrives as the number yyyyMMdd.
    public static string AppendAzureCosts(string azureCostsTable, string queryActivity)
        => $@".append {azureCostsTable} <|
let Response = dynamic(@{{string(activity('{queryActivity}').output.properties)}});
let Positions = toscalar(
    print Columns = Response.columns
    | mv-expand with_itemindex = Position Column = Columns
    | summarize make_bag(bag_pack(tostring(Column.name), Position)));
print Rows = Response.rows
| mv-expand Row = Rows
| extend UsageNumber = tolong(Row[toint(Positions.UsageDate)])
| project
    CapturedAt = now(),
    UsageDate = make_datetime(toint(UsageNumber / 10000), toint(UsageNumber / 100 % 100), toint(UsageNumber % 100)),
    ResourceId = tostring(Row[toint(Positions.ResourceId)]),
    MeterSubCategory = tostring(Row[toint(Positions.MeterSubCategory)]),
    Cost = toreal(Row[toint(Positions.PreTaxCost)]),
    Currency = tostring(Row[toint(Positions.Currency)])";

    // One WARN row in Logs, in the table's column order because .append matches by position. The refusal is embedded as JSON, so no quote in it can end the
    // command, and goes straight to Data Explorer as the appends do, a row a skipped copy, since the factory holds no Event Hub grant.
    public static string TellSkippedCosts(string logsTable, string activity, string refusedActivity, string message)
        => $@".append {logsTable} <|
let Refusal = dynamic(@{{string(activity('{refusedActivity}').error)}});
print
    LogId = tostring(new_guid()),
    Timestamp = now(),
    Type = '{LogTypes.Function}',
    Activity = '{activity}',
    Outcome = 'skipped',
    Level = '{LogLevels.Warn}',
    ConversationId = '',
    ExchangeId = '',
    SourceTranscriptIds = dynamic([]),
    Message = '{message}',
    Reason = tostring(Refusal.message),
    DurationMs = long(null),
    Detail = bag_pack('refusal', Refusal, 'pipelineRunId', '@{{pipeline().RunId}}'),
    Channel = 'system',
    TranscriptId = '',
    Source = 'data-factory'";

    // Anthropic states amounts in cents as decimal strings, so Cost is divided into dollars; Raw keeps the line item as it was sent.
    public static string AppendAnthropicCosts(string anthropicCostsTable, string queryActivity)
        => $@".append {anthropicCostsTable} <|
let Buckets = dynamic(@{{string(activity('{queryActivity}').output.data)}});
print Bucket = Buckets
| mv-expand Bucket
| mv-expand Item = Bucket.results
| where isnotnull(Item)
| project
    CapturedAt = now(),
    UsageDate = todatetime(Bucket.starting_at),
    Model = tostring(Item.model),
    Description = tostring(Item.description),
    CostType = tostring(Item.cost_type),
    Cost = toreal(tostring(Item.amount)) / 100.0,
    Currency = tostring(Item.currency),
    Raw = Item";
}
