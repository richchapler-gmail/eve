using System.Globalization;

namespace maas.Data;

// The chat bubble's Cost line under Deliver: this turn's model calls, said as unpriced rather than $0 when no rate is known.
public static class TurnCostLine
{
    public const string Label = "Cost";

    public const string ModelUnpriced = "model unpriced";

    // The model's cost, then the turn's token reduction once its user's history is read: "model $0.0084 · 312 of 9,840 tokens packed, 3% of
    // full context".
    public static string Compose(decimal? model, string? reduction = null)
        => (model is decimal priced ? $"model {Money(priced)}" : ModelUnpriced) + (string.IsNullOrEmpty(reduction) ? string.Empty : " · " + reduction);

    // Four places, since a turn costs fractions of a cent and two places would read as $0.00; below that, CostMoney's smallest form.
    public static string Money(decimal amount)
        => amount != 0m && System.Math.Abs(amount) < 0.00005m
            ? CostMoney.Format(amount)
            : amount.ToString("$0.0000;-$0.0000", CultureInfo.InvariantCulture);
}
