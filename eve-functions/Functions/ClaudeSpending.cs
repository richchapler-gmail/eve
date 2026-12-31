using System;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Functions;

// What Claude has cost this month beside what its account may spend, told to the owner before the account stops.
public static class ClaudeSpending
{
    // Of the $200 a month the Claude account may spend, in dollars. decision-jobs-start-on-sonnet-and-earn-anything-dearer
    public const decimal ToldPast = 150m;
    private const int DaysBeforeProjecting = 5;

    // The item that tells the owner Claude is on the way past ToldPast this month, or null. A month a few days old is judged by what it has spent
    // and not by its projection, which one busy day then throws far out.
    public static JsonObject? Warning(JsonObject answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        decimal spent = Amount(answer["monthToDate"]?["claude"]) ?? 0, projected = Amount(answer["projectedMonth"]?["claude"]) ?? 0;
        decimal gone = (Amount(answer["month"]?["daysInMonth"]) ?? 0) - (Amount(answer["month"]?["remainingDays"]) ?? 0);
        if (spent < ToldPast && (projected < ToldPast || gone < DaysBeforeProjecting))
            return null;
        string Whole(decimal amount) => "$" + amount.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        return new JsonObject
        {
            ["title"] = $"Cost Manager: Claude Heads Past {Whole(ToldPast)}",
            ["description"] = $"Claude has cost {Whole(spent)} so far this month and is on the way to {Whole(Math.Max(spent, projected))}. The account stops at $200, and my memory stops with it, since both are paid from the same place. Raise the account's limit, or tell me which jobs should wait.\n\nFor the workers:\nWritten by run_waiting_jobs, once a month at most. The Cost page's Spend by job says which job it is.",
            ["owner"] = QueueTable.OwnerAlias, ["subject"] = "memory-cost", ["priority"] = -0.5, [AgentAccess.AgentField] = "Cost Manager",
        };
    }

    private static decimal? Amount(JsonNode? node) => node is JsonValue value ? value.TryGetValue(out decimal exact) ? exact : value.TryGetValue(out double near) ? (decimal)near : value.TryGetValue(out int whole) ? whole : null : null;
}
