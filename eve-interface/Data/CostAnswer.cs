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

    // One to the longest range the Costs page reads; anything else, a word among them, is the default.
    public static int Days(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return body[DaysField] is JsonValue value && value.TryGetValue(out int days)
            ? Math.Clamp(days, 1, CostAnalysis.LongestRangeDays)
            : DefaultDays;
    }

    // The last days through today, oldest first, then the month so far and where it is headed.
    public static JsonObject Answer(CostAnalysis analysis, DateOnly today, int days, IReadOnlyList<string> notes)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        var rows = new JsonArray();
        foreach (var date in Enumerable.Range(0, days).Select(back => today.AddDays(back - days + 1)))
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
        return new JsonObject
        {
            ["currency"] = "USD",
            ["days"] = rows,
            ["monthToDate"] = Figures(spend.ClaudeMonthToDate, spend.AzureMonthToDate, spend.TotalMonthToDate),
            ["projectedMonth"] = Figures(spend.ClaudeProjected, spend.AzureProjected, spend.TotalProjected),
            ["notes"] = new JsonArray(notes.Select(note => (JsonNode?)note).ToArray())
        };
    }

    private static JsonObject Figures(CostFigure claude, CostFigure azure, CostFigure total)
        => new() { ["claude"] = claude.Amount, ["azure"] = azure.Amount, ["total"] = total.Amount };
}
