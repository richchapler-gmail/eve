using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// What one model's tokens cost, per million tokens, from the date that price took effect, so a call is priced at the rate in force when it ran.
// Four rates because cache reads and writes are priced in opposite directions: eve-documentation/DECISIONS.md#decision-token-counts-split-input-and-output-with-cache-inside-input.
public sealed record CostRate(
    string Model,
    DateTimeOffset EffectiveFrom,
    decimal InputPerMillion,
    decimal CacheWritePerMillion,
    decimal CacheReadPerMillion,
    decimal OutputPerMillion)
{
    // Decimal rather than double, because money summed over many rows cannot be held in binary floating point.
    public decimal Price(int uncachedInputTokens, int cacheWriteTokens, int cacheReadTokens, int outputTokens)
        => PerMillion(uncachedInputTokens, InputPerMillion)
         + PerMillion(cacheWriteTokens, CacheWritePerMillion)
         + PerMillion(cacheReadTokens, CacheReadPerMillion)
         + PerMillion(outputTokens, OutputPerMillion);

    private static decimal PerMillion(int tokens, decimal rate)
        => tokens <= 0 ? 0m : tokens * rate / 1_000_000m;

    public string Describe()
        => $"{Model} from {EffectiveFrom.UtcDateTime:yyyy-MM-dd}: " +
           $"in {Format(InputPerMillion)}, write {Format(CacheWritePerMillion)}, " +
           $"read {Format(CacheReadPerMillion)}, out {Format(OutputPerMillion)} per Mtok";

    private static string Format(decimal rate) => rate.ToString("0.####", CultureInfo.InvariantCulture);
}

// Holds what the Rates table holds and nothing built in, so a model Model Rates has not priced reads as unpriced rather than as a plausible wrong total.
public sealed class CostRateTable
{
    private readonly List<CostRate> _rates;

    public CostRateTable(IEnumerable<CostRate>? rates = null)
    {
        // Sorted newest-first ONCE, so Resolve is a scan for the first match rather than a sort per
        // call. The ledger prices every row in a page, so "per call" means hundreds of times.
        _rates = (rates ?? []).OrderByDescending(rate => rate.EffectiveFrom).ToList();
    }

    public static CostRateTable Empty { get; } = new();

    // The Rates table as Data Explorer answers it, for the Costs tab and the Model Rates deploy row alike.
    public static CostRateTable ParseRates(string responseText) => FromRateRows(KustoTable.Read(responseText));

    // A row with no usable model or date is skipped, so its model stays visibly unpriced rather than priced at zero.
    public static CostRateTable FromRateRows(IEnumerable<KustoRow> rows)
    {
        var rates = new List<CostRate>();

        foreach (var row in rows)
        {
            string? model = row.Text("Model");
            DateTimeOffset? effective = row.Time("EffectiveFrom");

            if (string.IsNullOrWhiteSpace(model) || effective == null)
                continue;

            rates.Add(new CostRate(
                model.Trim(),
                effective.Value,
                row.Money("InputPerMillion"),
                row.Money("CacheWritePerMillion"),
                row.Money("CacheReadPerMillion"),
                row.Money("OutputPerMillion")));
        }

        return new CostRateTable(rates);
    }

    public IReadOnlyList<CostRate> Rates => _rates;

    public int Count => _rates.Count;

    // The rate in force when the call ran, or null, which must never become zero.
    // Exact match first, then longest prefix ending at a boundary, because the API resolves aliases to dated snapshots.
    public CostRate? Resolve(string? model, DateTimeOffset when)
    {
        if (string.IsNullOrWhiteSpace(model))
            return null;

        string id = model.Trim();

        var exact = _rates.FirstOrDefault(
            rate => rate.EffectiveFrom <= when && string.Equals(rate.Model, id, StringComparison.OrdinalIgnoreCase));

        if (exact != null)
            return exact;

        return _rates
            .Where(rate => rate.EffectiveFrom <= when && IsFamilyOf(rate.Model, id))
            .OrderByDescending(rate => rate.Model.Length)
            .ThenByDescending(rate => rate.EffectiveFrom)
            .FirstOrDefault();
    }

    private static bool IsFamilyOf(string rateModel, string calledModel)
    {
        if (string.IsNullOrWhiteSpace(rateModel) || calledModel.Length <= rateModel.Length)
            return false;

        if (!calledModel.StartsWith(rateModel, StringComparison.OrdinalIgnoreCase))
            return false;

        // The boundary. Without it `claude-opus-5` would match `claude-opus-50`.
        char next = calledModel[rateModel.Length];
        return next is '-' or '@' or ':' or '.';
    }
}
