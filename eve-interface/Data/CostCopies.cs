using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// Each day's Azure bill by the copy of eve that took it, the live one and each test copy, told apart by resource group.
// decision-the-test-copys-bill-is-told-by-its-resource-group
public static class CostCopies
{
    public const string Live = "Live";
    public const string Test = "Test Copy";

    // What a test copy borrows, so its line reads lower than what it uses.
    public const string Shared = "A test copy uses the live Data Explorer, API Management and Event Hub, so what it costs them is counted under Live. Every test copy keeps its files with the first, so that part is counted under Test Copy.";

    // The first copy's name stands alone; a further one is told by the number its group carries, such as Test Copy 02 for evetest02rg.
    private static string NameOf(string group, int index)
        => index == 0 ? Test : string.Concat(group.Where(char.IsAsciiDigit)) is { Length: > 0 } number ? $"{Test} {number}" : $"{Test} {index + 1:00}";

    // The group a resource's id names, lowercase, or nothing when it names none.
    public static string GroupOf(string? resourceId)
    {
        string[] parts = (resourceId ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        int at = Array.FindIndex(parts, part => part.Equals("resourceGroups", StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < parts.Length ? parts[at + 1].ToLowerInvariant() : string.Empty;
    }

    // testGroups names the test copies' groups by commas, the first copy's first, and Live is every other group, since the live eve was billed under another group before she was renamed. A day a copy has
    // no bill for is null, never free. Nothing when no test group is named, so there is no copy to tell apart.
    public static IReadOnlyList<(string Copy, IReadOnlyList<decimal?> Amounts)> ByDay(CostAnalysis analysis, IReadOnlyList<DateOnly> dates, string? testGroups)
    {
        string[] tests = (testGroups ?? string.Empty).ToLowerInvariant().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tests.Length == 0)
            return [];

        // Live is -1, as IndexOf says of a group that is no test copy's.
        var billed = analysis.AzureRows.ToLookup(row => (Copy: Array.IndexOf(tests, GroupOf(row.ResourceId)), row.UsageDate), row => row.Cost);
        IReadOnlyList<decimal?> Amounts(int copy) => dates.Select(date => billed.Contains((copy, date)) ? billed[(copy, date)].Sum() : (decimal?)null).ToList();
        return [(Live, Amounts(-1)), .. tests.Select((group, index) => (NameOf(group, index), Amounts(index)))];
    }
}
