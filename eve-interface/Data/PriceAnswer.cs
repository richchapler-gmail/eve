using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// get_prices' and set_prices' answers over the Rates table, so a chat and the web interface's Prices tab read and change one price list.
public static class PriceAnswer
{
    public const string GetFunctionName = "get_prices";
    public const string SetFunctionName = "set_prices";

    public const string ModelField = "model";
    public static readonly string[] RateFields = ["inputPerMillion", "cacheWritePerMillion", "cacheReadPerMillion", "outputPerMillion"];

    // Each model with its price in force and every price it has had, oldest first, so a page can draw a model's cost over time.
    public static JsonObject Answer(CostRateTable rates)
    {
        ArgumentNullException.ThrowIfNull(rates);
        var models = new JsonArray();
        foreach (var model in rates.Rates.GroupBy(rate => rate.Model, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var history = model.OrderBy(rate => rate.EffectiveFrom).ToList();
            models.Add(new JsonObject
            {
                ["model"] = model.Key,
                ["current"] = Price(history[^1]),
                ["history"] = new JsonArray(history.Select(rate => (JsonNode?)Price(rate)).ToArray())
            });
        }

        return new JsonObject { ["currency"] = "USD", ["unit"] = "per million tokens", ["models"] = models };
    }

    // A new price for a model Rates already prices, in force from now: a field left out keeps the price in force, and a negative or unreadable
    // one is refused, so a typo cannot price a model at nothing. A model Rates does not hold is refused, since Deploy All names the models.
    public static (CostRate? Rate, string? Refusal) NewPrice(JsonObject body, CostRateTable rates, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(rates);
        string? model = body[ModelField] is JsonValue named && named.TryGetValue(out string? text) ? text?.Trim() : null;
        if (string.IsNullOrEmpty(model))
            return (null, "Not saved: name the model to price.");
        var latest = rates.Rates.Where(rate => string.Equals(rate.Model, model, StringComparison.Ordinal)).OrderByDescending(rate => rate.EffectiveFrom).FirstOrDefault();
        if (latest is null)
            return (null, $"Not saved: Rates holds no price for {model}; Deploy All adds a model before it can be priced here.");

        var values = new decimal[4];
        decimal[] inForce = [latest.InputPerMillion, latest.CacheWritePerMillion, latest.CacheReadPerMillion, latest.OutputPerMillion];
        for (int index = 0; index < RateFields.Length; index++)
        {
            var node = body[RateFields[index]];
            if (node is null)
            {
                values[index] = inForce[index];
                continue;
            }

            if (node is not JsonValue value || !value.TryGetValue(out decimal given) || given < 0m)
                return (null, $"Not saved: {RateFields[index]} must be a number of dollars per million tokens, zero or more.");
            values[index] = given;
        }

        if (values.SequenceEqual(inForce))
            return (null, $"Not saved: {model} already costs that.");
        return (new CostRate(model, now, values[0], values[1], values[2], values[3]), null);
    }

    // One `.append` of a datatable in the Rates column order; reals carry a decimal point so Kusto never reads one as an int.
    public static string AppendCommand(string table, IReadOnlyList<CostRate> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
            throw new ArgumentException("An append with no rows would write nothing and still look like a write.", nameof(rows));

        var values = rows.Select(rate => string.Join(", ",
            KustoText.Quote(rate.Model),
            $"datetime({rate.EffectiveFrom.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)})",
            Real(rate.InputPerMillion),
            Real(rate.CacheWritePerMillion),
            Real(rate.CacheReadPerMillion),
            Real(rate.OutputPerMillion)));

        return string.Join("\n",
            $".append {table} <|",
            "datatable(Model: string, EffectiveFrom: datetime, InputPerMillion: real, CacheWritePerMillion: real, CacheReadPerMillion: real, OutputPerMillion: real)",
            "[",
            "    " + string.Join(",\n    ", values),
            "]");
    }

    private static string Real(decimal value) => value.ToString("0.0###########", CultureInfo.InvariantCulture);

    private static JsonObject Price(CostRate rate)
        => new()
        {
            ["effectiveFrom"] = rate.EffectiveFrom.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["inputPerMillion"] = rate.InputPerMillion,
            ["cacheWritePerMillion"] = rate.CacheWritePerMillion,
            ["cacheReadPerMillion"] = rate.CacheReadPerMillion,
            ["outputPerMillion"] = rate.OutputPerMillion
        };
}
