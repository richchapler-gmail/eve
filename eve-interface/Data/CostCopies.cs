using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// Each day's Azure bill by the copy of eve that took it, the live one and the test copy, told apart by resource group.
// decision-the-test-copys-bill-is-told-by-its-resource-group
public static class CostCopies
{
    public const string Live = "Live";
    public const string Test = "Test Copy";

    // What the test copy borrows from the live one, so its line reads lower than what it uses.
    public const string Shared = "The test copy uses the live Data Explorer, API Management and Event Hub, so what it costs them is counted under Live.";

    // The group a resource's id names, lowercase, or nothing when it names none.
    public static string GroupOf(string? resourceId)
    {
        string[] parts = (resourceId ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        int at = Array.FindIndex(parts, part => part.Equals("resourceGroups", StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < parts.Length ? parts[at + 1].ToLowerInvariant() : string.Empty;
    }

    // Test Copy is the group named and Live is every other, since the live eve was billed under another group before she was renamed. A day a copy has
    // no bill for is null, never free. Nothing when no test group is named, so there is no copy to tell apart.
    public static IReadOnlyList<(string Copy, IReadOnlyList<decimal?> Amounts)> ByDay(CostAnalysis analysis, IReadOnlyList<DateOnly> dates, string? testGroup)
    {
        if (testGroup?.Trim().ToLowerInvariant() is not { Length: > 0 } test)
            return [];

        var billed = analysis.AzureRows.ToLookup(row => (Test: GroupOf(row.ResourceId) == test, row.UsageDate), row => row.Cost);
        IReadOnlyList<decimal?> Amounts(bool isTest) => dates.Select(date => billed.Contains((isTest, date)) ? billed[(isTest, date)].Sum() : (decimal?)null).ToList();
        return [(Live, Amounts(false)), (Test, Amounts(true))];
    }
}
