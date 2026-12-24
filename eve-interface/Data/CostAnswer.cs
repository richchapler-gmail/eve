using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// get_cost's answer, built from the same CostAnalysis the desktop's Costs page reads, so a chat, a page and the desktop see one set of numbers.
public static class CostAnswer
{
    // The function and the MCP tool, one name.
    public const string FunctionName = "get_cost";

    public const string DaysField = "days";
    public const int DefaultDays = 7;
    public const string RangeField = "range";
    public const string CallsSinceField = "callsSince";

    // One to the longest range the Costs page reads; anything else, a word among them, is the default.
    public static int Days(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return body[DaysField] is JsonValue value && value.TryGetValue(out int days)
            ? Math.Clamp(days, 1, CostAnalysis.LongestRangeDays)
            : DefaultDays;
    }

    // The range the vendor totals and the per-turn figure cover, named as CostRange names it; the month so far when not named or not known.
    public static CostRange Range(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return body[RangeField] is JsonValue value && value.TryGetValue(out string? text) && Enum.TryParse(text, ignoreCase: true, out CostRange range)
            && Enum.IsDefined(range) ? range : CostRange.MonthToDate;
    }

    // The first UTC day whose calls and meters are listed beneath it; none when left out or not a day, since a month's calls are megabytes.
    public static DateOnly? CallsSince(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return body[CallsSinceField] is JsonValue value && value.TryGetValue(out string? text)
            && DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ? day : null;
    }

    // The last days through today, oldest first, then the month so far and where it is headed, then what the web interface's Cost page shows beside them:
    // each vendor over the range with the last day it reported, cost per turn, cost by resource this month, and the month by vendor, part and day.
    public static JsonObject Answer(CostAnalysis analysis, DateOnly today, int days, IReadOnlyList<string> notes, CostRange range = CostRange.MonthToDate, DateOnly? callsSince = null, string? testGroup = null)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        var rows = new JsonArray();
        var dates = Enumerable.Range(0, days).Select(back => today.AddDays(back - days + 1)).ToList();
        foreach (var date in dates)
        {
            var day = analysis.DayOrEmpty(date);
            decimal? claude = day.Claude.Amount;
            decimal? azure = day.AzureBilled;
            rows.Add(new JsonObject
            {
                ["date"] = CostAnalysis.DayText(date),
                ["claude"] = claude,
                ["claudeFrom"] = day.AnthropicActual.HasValue ? "anthropic" : "ledger",
                ["azure"] = azure,
                ["total"] = claude is decimal c && azure is decimal a ? c + a : null,
                ["turns"] = day.TurnsKnown ? day.TurnCount : null
            });
        }

        var spend = analysis.Spend(today);
        var (from, through) = CostAnalysis.RangeDays(range, today);
        var rangeDays = Enumerable.Range(0, through.DayNumber - from.DayNumber + 1).Select(offset => analysis.DayOrEmpty(from.AddDays(offset))).ToList();
        var anthropicReported = Reported(rangeDays, day => day.AnthropicActual);
        var azureReported = Reported(rangeDays, day => day.AzureBilled);
        int turns = rangeDays.Sum(day => day.TurnCount);
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var monthDays = Enumerable.Range(0, today.Day).Select(offset => analysis.DayOrEmpty(monthStart.AddDays(offset))).ToList();

        // Cost by resource at one grain: each Anthropic model and each Azure resource, never a vendor beside its own parts.
        var paid = new JsonArray();
        foreach (var model in CostAnalysis.LatestAnthropic(analysis.AnthropicRows).Where(row => row.UsageDate >= monthStart && row.UsageDate <= today)
                     .GroupBy(row => CostModelVocabulary.Current(string.IsNullOrWhiteSpace(row.Model) ? row.Description : row.Model), StringComparer.OrdinalIgnoreCase)
                     .Select(group => (Name: group.Key, Cost: group.Sum(row => row.Cost))).OrderByDescending(model => model.Cost))
            paid.Add(Paid(model.Name, model.Cost));
        foreach (var resource in analysis.ByResource(monthStart, today))
            paid.Add(Paid(resource.Name, resource.Cost));

        // The table reaches back thirty days or to the month's start, whichever is earlier, so a page can total each range from its days.
        var treeStart = monthStart < today.AddDays(-29) ? monthStart : today.AddDays(-29);
        var tree = CostTree.Build(treeStart, today, analysis.AnthropicRows, analysis.AzureRows, CostAnalysis.ResourceName, analysis.Priced,
            spend.ClaudeProjected.Display, spend.AzureProjected.Display);

        return new JsonObject
        {
            ["currency"] = "USD",
            ["days"] = rows,
            // The same days by service, Data Explorer beside Claude, so the bill says where it went.
            ["services"] = new JsonArray(CostServices.ByDay(analysis, dates)
                .Select(service => (JsonNode?)new JsonObject { ["service"] = service.Service, ["amounts"] = new JsonArray(service.Amounts.Select(amount => (JsonNode?)amount).ToArray()) })
                .ToArray()),
            // The same days' Azure bill, the live eve's and the test copy's apart, so the test copy is seen and what it costs known.
            ["copies"] = new JsonArray(CostCopies.ByDay(analysis, dates, testGroup)
                .Select(copy => (JsonNode?)new JsonObject { ["copy"] = copy.Copy, ["amounts"] = new JsonArray(copy.Amounts.Select(amount => (JsonNode?)amount).ToArray()) })
                .ToArray()),
            ["copiesNote"] = CostCopies.Shared,
            // The ledger's own price of each job's calls, by the same days, so a job's size is read beside the bill.
            ["jobs"] = new JsonArray(CostJobs.ByDay(analysis.Priced, dates)
                .Select(job => (JsonNode?)new JsonObject { ["job"] = job.Job, ["amounts"] = new JsonArray(job.Amounts.Select(amount => (JsonNode?)amount).ToArray()) })
                .ToArray()),
            ["monthToDate"] = Figures(spend.ClaudeMonthToDate, spend.AzureMonthToDate, spend.TotalMonthToDate),
            ["projectedMonth"] = Figures(spend.ClaudeProjected, spend.AzureProjected, spend.TotalProjected),
            ["month"] = new JsonObject { ["daysInMonth"] = spend.DaysInMonth, ["remainingDays"] = spend.RemainingDays },
            ["range"] = new JsonObject { ["name"] = range.ToString(), ["label"] = CostAnalysis.RangeLabel(range), ["from"] = CostAnalysis.DayText(from), ["through"] = CostAnalysis.DayText(through) },
            ["vendors"] = new JsonObject
            {
                ["anthropic"] = Vendor(anthropicReported, analysis.AnthropicPulledAt),
                ["azure"] = Vendor(azureReported, analysis.AzurePulledAt)
            },
            ["perTurn"] = new JsonObject { ["amount"] = turns > 0 ? (anthropicReported.Sum + azureReported.Sum) / turns : null, ["turns"] = turns },
            ["paid"] = paid,
            ["tree"] = new JsonArray(tree.Select(node => (JsonNode?)Node(node, callsSince is DateOnly since ? CostAnalysis.DayText(since) : null)).ToArray()),
            ["notes"] = new JsonArray(notes.Select(note => (JsonNode?)note).ToArray())
        };
    }

    // Each figure with whether it is a floor, said "at least", and how it was reached, which a page shows on hover.
    private static JsonObject Figures(CostFigure claude, CostFigure azure, CostFigure total)
        => new()
        {
            ["claude"] = claude.Amount,
            ["azure"] = azure.Amount,
            ["total"] = total.Amount,
            ["atLeast"] = new JsonObject { ["claude"] = claude.IsFloor, ["azure"] = azure.IsFloor, ["total"] = total.IsFloor },
            ["how"] = new JsonObject { ["claude"] = claude.Tooltip, ["azure"] = azure.Tooltip, ["total"] = total.Tooltip }
        };

    // The sum of one vendor's reported days, and the last day it reported; a day it has not reported adds nothing.
    public static (decimal Sum, DateOnly? Latest) Reported(IEnumerable<CostDay> days, Func<CostDay, decimal?> reported)
    {
        decimal sum = 0m;
        DateOnly? latest = null;
        foreach (var day in days)
        {
            if (reported(day) is not decimal amount)
                continue;
            sum += amount;
            latest = day.Date;
        }

        return (sum, latest);
    }

    private static JsonObject Vendor((decimal Sum, DateOnly? Latest) reported, DateTimeOffset? pulledAt)
        => new()
        {
            ["total"] = reported.Sum,
            ["reportedThrough"] = reported.Latest is DateOnly day ? CostAnalysis.DayText(day) : null,
            ["pulledAt"] = pulledAt?.ToString("o", System.Globalization.CultureInfo.InvariantCulture)
        };

    private static JsonObject Paid(string name, decimal cost) => new() { ["name"] = name, ["cost"] = cost };

    // A day before callsSince keeps its count of calls or meters in its detail and lists none of them.
    private static JsonObject Node(CostTreeNode node, string? callsSince)
        => new()
        {
            ["name"] = node.Name,
            ["level"] = node.Level.ToString(),
            ["amount"] = node.Amount,
            ["projected"] = node.Projected,
            ["detail"] = node.Detail,
            ["children"] = new JsonArray(node.Level == CostTreeLevel.Day && (callsSince is null || string.CompareOrdinal(node.Name, callsSince) < 0)
                ? []
                : node.Children.Select(child => (JsonNode?)Node(child, callsSince)).ToArray())
        };
}
