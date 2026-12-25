using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Functions;

// get_cost's answer as a manager reads it: the page's own tree and the list of who was paid left out, amounts to the hundredth of a cent, and the last
// complete day set beside the seven before it by code, so no model does the sums.
public static class ManagerFigures
{
    private const int DaysBefore = 7;
    // Of the $200 a month the Claude account may spend, in dollars. decision-jobs-start-on-sonnet-and-earn-anything-dearer
    public const decimal ClaudeToldPast = 150m;
    private const int DaysBeforeProjecting = 5;

    public static JsonObject Costs(JsonObject answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var figures = new JsonObject();
        foreach (var (name, value) in answer)
            if (name is not ("tree" or "paid"))
                figures[name] = Rounded(value);
        figures["compared"] = Compared(answer);
        return figures;
    }

    // The item that tells the owner Claude is on the way past ClaudeToldPast this month, or null. A month a few days old is judged by what it has spent
    // and not by its projection, which one busy day then throws far out.
    public static JsonObject? ClaudeWarning(JsonObject answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        decimal spent = Amount(answer["monthToDate"]?["claude"]) ?? 0, projected = Amount(answer["projectedMonth"]?["claude"]) ?? 0;
        decimal gone = (Amount(answer["month"]?["daysInMonth"]) ?? 0) - (Amount(answer["month"]?["remainingDays"]) ?? 0);
        if (spent < ClaudeToldPast && (projected < ClaudeToldPast || gone < DaysBeforeProjecting))
            return null;
        string Whole(decimal amount) => "$" + amount.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        return new JsonObject
        {
            ["title"] = $"Cost Manager: Claude Heads Past {Whole(ClaudeToldPast)}",
            ["description"] = $"Claude has cost {Whole(spent)} so far this month and is on the way to {Whole(Math.Max(spent, projected))}. The account stops at $200, and my memory stops with it, since both are paid from the same place. Raise the account's limit, or tell me which jobs should wait.\n\nFor the workers:\nWritten by run_waiting_jobs, once a month at most. The Cost page's Spend by job says which job it is.",
            ["owner"] = QueueTable.OwnerAlias, ["subject"] = ManagerJobs.Cost.Subject, ["priority"] = ManagerJobs.Cost.PressingPriority, [AgentAccess.AgentField] = ManagerJobs.Cost.Name,
        };
    }

    // A day counts as complete once Azure has reported it, since its bill comes a day or more late and a missing one is not zero.
    private static JsonNode Compared(JsonObject answer)
    {
        var days = (answer["days"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        int last = days.FindLastIndex(day => Amount(day["azure"]) is not null && Amount(day["claude"]) is not null);
        if (last < DaysBefore)
            return JsonValue.Create($"Not compared: fewer than {DaysBefore} days stand before the last complete one. Ask for more days.");
        var lines = new JsonArray();
        void Add(string kind, string name, IReadOnlyList<decimal?> amounts)
        {
            var before = amounts.Skip(last - DaysBefore).Take(DaysBefore).OfType<decimal>().ToList();
            decimal? now = amounts.ElementAtOrDefault(last);
            if (now is null && before.Count == 0)
                return;
            decimal? usual = before.Count == 0 ? null : before.Average();
            lines.Add(new JsonObject
            {
                [kind] = name, ["lastDay"] = Rounded(now), ["averageOfTheSevenBefore"] = Rounded(usual),
                ["change"] = now is { } a && usual is { } b ? Rounded(a - b) : null, ["changeAsDollarsAMonth"] = name != "turns" && now is { } c && usual is { } d ? Rounded((c - d) * 30) : null,
            });
        }
        foreach (string whole in new[] { "total", "azure", "claude", "turns" })
            Add("figure", whole, days.Select(day => Amount(day[whole])).ToList());
        foreach (var (list, kind) in new[] { ("services", "service"), ("jobs", "job"), ("copies", "copy") })
            foreach (var row in (answer[list] as JsonArray ?? []).OfType<JsonObject>())
                Add(kind, JsonKinds.StringOrNull(row[kind]) ?? "", (row["amounts"] as JsonArray ?? []).Select(Amount).ToList());
        return new JsonObject { ["lastCompleteDay"] = days[last]["date"]?.DeepClone(), ["lines"] = lines };
    }

    private static decimal? Amount(JsonNode? node) => node is JsonValue value ? value.TryGetValue(out decimal exact) ? exact : value.TryGetValue(out double near) ? (decimal)near : value.TryGetValue(out int whole) ? whole : null : null;

    private static JsonNode? Rounded(decimal? amount) => amount is { } value ? JsonValue.Create(Math.Round(value, 4)) : null;

    private static JsonNode? Rounded(JsonNode? node) => node switch
    {
        JsonObject some => new JsonObject(some.Select(pair => KeyValuePair.Create(pair.Key, Rounded(pair.Value)))),
        JsonArray many => new JsonArray(many.Select(Rounded).ToArray()),
        _ => Amount(node) is { } amount ? Rounded(amount) : node?.DeepClone(),
    };
}
