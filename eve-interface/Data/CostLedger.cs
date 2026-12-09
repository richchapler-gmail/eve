using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// Prices a set of calls against the rate table for the Cost tab: today, this month, by model and by caller, plus the calls newest first.
// Not TokenLedger, which accumulates one approach's tokens within one turn; this reads the persisted Costs table across every turn.
public sealed class CostLedger
{
    private readonly CostRateTable _rates;

    public CostLedger(CostRateTable? rates = null)
    {
        _rates = rates ?? CostRateTable.Empty;
    }

    public CostRateTable Rates => _rates;

    // Priced at the rate in force when the call ran, selected by the entry's own timestamp rather than the clock at reading.
    public PricedCost Price(CostEntry entry)
    {
        var rate = _rates.Resolve(entry.Model, entry.Timestamp);

        if (rate == null)
            return new PricedCost(entry, null, null);

        return new PricedCost(
            entry,
            rate.Price(entry.UncachedInputTokens, entry.CacheWriteTokens, entry.CacheReadTokens, entry.OutputTokens),
            rate);
    }

    public IReadOnlyList<PricedCost> PriceAll(IEnumerable<CostEntry> entries)
        => entries.Select(Price).ToList();

    // now is a parameter so today is testable, and it carries the offset that puts the day boundary at the person's midnight rather than UTC's.
    public CostSummary Summarize(IEnumerable<CostEntry> entries, DateTimeOffset now)
    {
        var priced = PriceAll(entries);

        DateTimeOffset startOfToday = StartOfDay(now);
        DateTimeOffset startOfMonth = StartOfMonth(now);

        // The panels break down the header's number, so they are built from the header's window.
        var month = InWindow(priced, startOfMonth, now);

        return new CostSummary(
            // Sorted here rather than trusted from the query, because concatenated pages and local buffers are not ordered.
            Calls: priced.OrderByDescending(call => call.Entry.Timestamp).ToList(),
            Today: CostTotal.Of(InWindow(priced, startOfToday, now)),
            Month: CostTotal.Of(month),
            // Grouped through the model vocabulary, so a dated snapshot alias and its undated name are one row.
            ByModel: Group(month, call => CostModelVocabulary.Current(call.Entry.Model)),
            ByCaller: Group(month, call => call.Entry.Caller),
            RateCount: _rates.Count);
    }

    public static DateTimeOffset StartOfDay(DateTimeOffset now)
        => new(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);

    public static DateTimeOffset StartOfMonth(DateTimeOffset now)
        => new(now.Year, now.Month, 1, 0, 0, 0, now.Offset);

    // Inclusive at both ends, because every window ends at now and a call stamped this instant belongs to today.
    private static IReadOnlyList<PricedCost> InWindow(IReadOnlyList<PricedCost> priced, DateTimeOffset from, DateTimeOffset until)
        => priced
            .Where(call => call.Entry.Timestamp >= from && call.Entry.Timestamp <= until)
            .ToList();

    // Ordered by spend with ties broken on the name, so the order is stable between refreshes.
    // An unpriced group is still a row, because dropping it would hide the model that needs a rate.
    private static IReadOnlyList<CostGroup> Group(IReadOnlyList<PricedCost> priced, Func<PricedCost, string> key)
        => priced
            .GroupBy(call => string.IsNullOrWhiteSpace(key(call)) ? "(unattributed)" : key(call), StringComparer.Ordinal)
            .Select(group => new CostGroup(group.Key, CostTotal.Of([.. group])))
            .OrderByDescending(group => group.Total.Cost)
            .ThenByDescending(group => group.Total.CallCount)
            .ThenBy(group => group.Name, StringComparer.Ordinal)
            .ToList();
}

// A sum with its own honesty attached: UnpricedCount says how many calls could not be priced, so every display of Cost must show IsComplete beside it.
public sealed record CostTotal(decimal Cost, int CallCount, int UnpricedCount, int UnmeasuredCount, long TokenCount)
{
    public static CostTotal Zero { get; } = new(0m, 0, 0, 0, 0);

    public bool IsComplete => UnpricedCount == 0 && UnmeasuredCount == 0;

    public static CostTotal Of(IReadOnlyList<PricedCost> calls)
        => new(
            calls.Sum(call => call.Cost ?? 0m),
            calls.Count,
            calls.Count(call => !call.IsPriced),
            // A call with no usage block is unmeasured, not free, and is counted separately because it needs a provider that reports usage rather than a rate.
            calls.Count(call => !call.Entry.Measured),
            calls.Sum(call => (long)call.Entry.TotalTokens));

    // What a total shows when its read failed: unknown is never zero, so a failed read can never pass for a day with no calls.
    public const string Unread = "unknown";

    public string Display()
    {
        // CostMoney rather than $0.00, because two decimals would render a cheap call identically to a free or unpriced one.
        string money = CostMoney.Format(Cost);

        if (CallCount == 0)
            return "$0.00 (no calls)";

        string calls = CallCount == 1 ? "1 call" : $"{CallCount} calls";

        if (IsComplete)
            return $"{money}, {calls}";

        var caveats = new List<string>();
        if (UnpricedCount > 0)
            caveats.Add($"{UnpricedCount} unpriced");
        if (UnmeasuredCount > 0)
            caveats.Add($"{UnmeasuredCount} unmeasured");

        return $"at least {money}, {calls} ({string.Join(", ", caveats)})";
    }
}

public sealed record CostGroup(string Name, CostTotal Total);

public sealed record CostSummary(
    IReadOnlyList<PricedCost> Calls,
    CostTotal Today,
    CostTotal Month,
    IReadOnlyList<CostGroup> ByModel,
    IReadOnlyList<CostGroup> ByCaller,
    int RateCount)
{
    public static CostSummary Empty { get; } = new([], CostTotal.Zero, CostTotal.Zero, [], [], 0);

    // Shown when the rate table has never been filled in, because $0.00 with many calls behind it reads as a bug.
    public bool HasNoRates => RateCount == 0;
}
