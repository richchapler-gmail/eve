using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

public enum CostTreeLevel
{
    Vendor,
    Part,
    Day,
    Item
}

// One row of the Costs table: a vendor, one of its parts (an Anthropic model or an Azure resource), a UTC day, or the day's items, each with the dollars under it.
public sealed record CostTreeNode(string Key, CostTreeLevel Level, string Name, decimal Amount, string Projected, string Detail, IReadOnlyList<CostTreeNode> Children)
{
    public string DisplayAmount => CostMoney.Format(Amount);
}

// The month nested from the top down: what each vendor billed, then what it billed for, then when, and only at the bottom the items of a day.
// The amounts are the vendors' own reports; an Anthropic day's items are Eve's recorded calls for that model, which say what the bill was for.
public static class CostTree
{
    public const string AnthropicName = "Anthropic";
    public const string AzureName = "Azure";

    public static IReadOnlyList<CostTreeNode> Build(
        DateOnly monthStart,
        DateOnly today,
        IEnumerable<AnthropicCostRow> anthropic,
        IEnumerable<AzureCostRow> azure,
        Func<string, string> resourceName,
        IEnumerable<PricedCost> calls,
        string anthropicProjected,
        string azureProjected)
    {
        bool InMonth(DateOnly day) => day >= monthStart && day <= today;

        var anthropicRows = CostAnalysis.LatestAnthropic(anthropic).Where(row => InMonth(row.UsageDate)).ToList();
        var azureRows = CostAnalysis.LatestAzure(azure).Where(row => InMonth(row.UsageDate)).ToList();
        var callsByModelDay = calls
            .Where(call => InMonth(DateOnly.FromDateTime(call.Entry.Timestamp.UtcDateTime)))
            .ToLookup(call => (Model: CostModelVocabulary.Current(call.Entry.Model), Day: DateOnly.FromDateTime(call.Entry.Timestamp.UtcDateTime)));

        var anthropicParts = anthropicRows
            .GroupBy(row => CostModelVocabulary.Current(string.IsNullOrWhiteSpace(row.Model) ? row.Description : row.Model), StringComparer.OrdinalIgnoreCase)
            .Select(model => Part(
                $"anthropic|{model.Key}",
                model.Key,
                model.GroupBy(row => row.UsageDate).Select(day =>
                {
                    var dayCalls = callsByModelDay[(model.Key, day.Key)].OrderByDescending(call => call.Entry.Timestamp).ToList();
                    return Day(
                        $"anthropic|{model.Key}|{DayText(day.Key)}",
                        day.Key,
                        day.Sum(row => row.Cost),
                        dayCalls.Count == 0 ? "no call of eve's recorded" : Plural(dayCalls.Count, "call"),
                        dayCalls.Select(call => CallItem($"anthropic|{model.Key}|{DayText(day.Key)}", call)).ToList());
                })))
            .ToList();

        var azureParts = azureRows
            .GroupBy(row => resourceName(row.ResourceId), StringComparer.OrdinalIgnoreCase)
            .Select(resource => Part(
                $"azure|{resource.Key}",
                resource.Key,
                resource.GroupBy(row => row.UsageDate).Select(day =>
                {
                    string dayKey = $"azure|{resource.Key}|{DayText(day.Key)}";
                    var meters = day
                        .GroupBy(row => string.IsNullOrWhiteSpace(row.MeterSubCategory) ? "(no meter)" : row.MeterSubCategory, StringComparer.OrdinalIgnoreCase)
                        .Select(meter => new CostTreeNode($"{dayKey}|{meter.Key}", CostTreeLevel.Item, meter.Key, meter.Sum(row => row.Cost), string.Empty, "meter", []))
                        .OrderByDescending(meter => meter.Amount)
                        .ToList();
                    return Day(dayKey, day.Key, day.Sum(row => row.Cost), Plural(meters.Count, "meter"), meters);
                })))
            .ToList();

        return
        [
            Vendor(AnthropicName, anthropicParts, anthropicRows.Select(row => (DateOnly?)row.UsageDate).Max(), anthropicProjected),
            Vendor(AzureName, azureParts, azureRows.Select(row => (DateOnly?)row.UsageDate).Max(), azureProjected)
        ];
    }

    // Every row a reader sees with the given rows open, top to bottom, with each row's depth.
    public static IReadOnlyList<(CostTreeNode Node, int Depth)> Visible(IEnumerable<CostTreeNode> roots, ISet<string> open)
    {
        var visible = new List<(CostTreeNode, int)>();

        void Walk(CostTreeNode node, int depth)
        {
            visible.Add((node, depth));
            if (open.Contains(node.Key))
                foreach (var child in node.Children)
                    Walk(child, depth + 1);
        }

        foreach (var root in roots)
            Walk(root, 0);

        return visible;
    }

    private static CostTreeNode Vendor(string name, IReadOnlyList<CostTreeNode> parts, DateOnly? latest, string projected)
        => new(
            name.ToLowerInvariant(),
            CostTreeLevel.Vendor,
            name,
            parts.Sum(part => part.Amount),
            projected,
            latest is DateOnly day ? $"reported through {day.ToString("MMM d", CultureInfo.InvariantCulture)} (UTC)" : "nothing reported this month",
            parts.OrderByDescending(part => part.Amount).ToList());

    private static CostTreeNode Part(string key, string name, IEnumerable<CostTreeNode> days)
    {
        var ordered = days.OrderByDescending(day => day.Name, StringComparer.Ordinal).ToList();
        return new(key, CostTreeLevel.Part, name, ordered.Sum(day => day.Amount), string.Empty, Plural(ordered.Count, "day"), ordered);
    }

    private static CostTreeNode Day(string key, DateOnly day, decimal amount, string detail, IReadOnlyList<CostTreeNode> items)
        => new(key, CostTreeLevel.Day, DayText(day), amount, string.Empty, detail, items);

    private static CostTreeNode CallItem(string dayKey, PricedCost call)
    {
        var entry = call.Entry;
        string time = entry.Timestamp.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        string detail = $"{entry.Caller} · {entry.Channel} · {entry.InputTokens.ToString("N0", CultureInfo.InvariantCulture)} in, {entry.OutputTokens.ToString("N0", CultureInfo.InvariantCulture)} out"
                        + (call.Cost is null ? " · unpriced" : string.Empty)
                        + (entry.TurnIds.Count == 0 ? string.Empty : $" · for {Plural(entry.TurnIds.Count, "turn")}: {string.Join(", ", entry.TurnIds)}");
        return new CostTreeNode($"{dayKey}|{entry.Timestamp.UtcTicks}|{entry.CallId}", CostTreeLevel.Item, $"{time} UTC", call.Cost ?? 0m, string.Empty, detail, []);
    }

    private static string DayText(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Plural(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
