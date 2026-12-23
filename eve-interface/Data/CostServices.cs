using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// Each day's bill by the service that took it, Claude beside each Azure service, so a chart says where the money went and not only to whom.
// A resource's service is read from its id's type; Data Explorer's machines and disks are billed to its cluster, so they count as its own.
public static class CostServices
{
    public const string Claude = "Claude";

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["microsoft.kusto"] = "Data Explorer",
        ["microsoft.apimanagement"] = "API Management",
        ["microsoft.eventhub"] = "Event Hub",
        ["microsoft.datafactory"] = "Data Factory",
        ["microsoft.web"] = "Function App",
        ["microsoft.storage"] = "Storage",
        ["microsoft.network"] = "Network",
        ["microsoft.cognitiveservices"] = "Foundry",
        ["microsoft.keyvault"] = "Key Vault",
        ["microsoft.dashboard"] = "Grafana"
    };

    // A type with no name here is shown as it is billed, so a new service is never hidden, only unnamed.
    public static string Name(string? resourceId)
    {
        string[] parts = (resourceId ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
        int providers = Array.FindLastIndex(parts, part => part.Equals("providers", StringComparison.OrdinalIgnoreCase));
        string type = providers >= 0 && providers + 1 < parts.Length ? parts[providers + 1] : CostAnalysis.ResourceName(resourceId);
        return string.IsNullOrWhiteSpace(type) ? "Unknown" : Names.TryGetValue(type, out string? name) ? name : type;
    }

    // One row per service over the dates given, its amount for each date and zero where nothing is billed yet; the biggest service first.
    public static IReadOnlyList<(string Service, IReadOnlyList<decimal> Amounts)> ByDay(CostAnalysis analysis, IReadOnlyList<DateOnly> dates)
        => analysis.AzureRows.Where(row => dates.Contains(row.UsageDate)).Select(row => (Service: Name(row.ResourceId), Day: row.UsageDate, row.Cost))
            .Concat(dates.Select(date => (Service: Claude, Day: date, Cost: analysis.DayOrEmpty(date).Claude.Amount ?? 0m)))
            .GroupBy(line => line.Service, StringComparer.Ordinal)
            .Select(service => (service.Key, Amounts: (IReadOnlyList<decimal>)dates.Select(date => service.Where(line => line.Day == date).Sum(line => line.Cost)).ToList()))
            .Where(service => service.Amounts.Any(amount => amount != 0m))
            .OrderByDescending(service => service.Amounts.Sum()).ThenBy(service => service.Key, StringComparer.Ordinal)
            .ToList();
}
