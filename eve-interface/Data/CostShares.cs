using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// One slice of the month as billed: who was paid, how much, and what share of the whole.
public sealed record CostShare(string Name, decimal Amount, double Share, bool IsAnthropic, bool IsOther);

public static class CostShares
{
    public const string AnthropicName = "Anthropic";
    public const string OtherName = "Other Azure";

    // Anthropic, then the largest Azure resources, and the rest as one slice, so the donut stays readable at a glance.
    public static IReadOnlyList<CostShare> Build(decimal anthropic, IEnumerable<(string Name, decimal Amount)> azure, int azureSlices = 4)
    {
        var resources = azure.Where(resource => resource.Amount > 0m).OrderByDescending(resource => resource.Amount).ToList();
        decimal total = anthropic + resources.Sum(resource => resource.Amount);
        if (total <= 0m)
            return [];

        var shares = new List<CostShare>();
        if (anthropic > 0m)
            shares.Add(new CostShare(AnthropicName, anthropic, (double)(anthropic / total), IsAnthropic: true, IsOther: false));

        foreach (var (name, amount) in resources.Take(azureSlices))
            shares.Add(new CostShare(name, amount, (double)(amount / total), IsAnthropic: false, IsOther: false));

        decimal rest = resources.Skip(azureSlices).Sum(resource => resource.Amount);
        if (rest > 0m)
            shares.Add(new CostShare(OtherName, rest, (double)(rest / total), IsAnthropic: false, IsOther: true));

        return shares;
    }

    // The y axis's top and its step: the smallest 1, 2 or 5 times a power of ten that gives at most four steps over the tallest day.
    public static (decimal Top, decimal Step) Axis(decimal tallest)
    {
        if (tallest <= 0m)
            return (1m, 0.25m);

        decimal magnitude = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)tallest / 4)));
        foreach (decimal multiple in new[] { 1m, 2m, 5m, 10m })
        {
            decimal step = multiple * magnitude;
            if (tallest <= step * 4)
                return (Math.Ceiling(tallest / step) * step, step);
        }

        return (tallest, tallest / 4);
    }
}
