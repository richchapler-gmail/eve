using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace maas.Data;

// One model Eve may run on, as deploy-manifest.json's models declares it: the id sent, the name shown, who sells it, its family, and the list price.
// eve-documentation/DECISIONS.md#decision-the-model-catalog-declares-the-choices-and-their-prices
public sealed record CatalogModel(
    string Model,
    string DisplayName,
    string Vendor,
    string Family,
    string Purpose,
    ModelRatePrices ListPrices,
    DateTimeOffset EffectiveFrom,
    string Source,
    DateOnly PriceRead,
    string Reason,
    IReadOnlyList<string> NotExpressed);

// The four per-million prices the Rates table holds; the 5-minute cache write is the one it holds.
public sealed record ModelRatePrices(
    decimal InputPerMillion,
    decimal CacheWritePerMillion,
    decimal CacheReadPerMillion,
    decimal OutputPerMillion)
{
    public decimal Of(ModelRatePart part) => part switch
    {
        ModelRatePart.Input => InputPerMillion,
        ModelRatePart.CacheWrite => CacheWritePerMillion,
        ModelRatePart.CacheRead => CacheReadPerMillion,
        ModelRatePart.Output => OutputPerMillion,
        _ => throw new ArgumentOutOfRangeException(nameof(part), part, "That is not one of the four prices.")
    };

    public ModelRatePrices With(ModelRatePart part, decimal value) => part switch
    {
        ModelRatePart.Input => this with { InputPerMillion = value },
        ModelRatePart.CacheWrite => this with { CacheWritePerMillion = value },
        ModelRatePart.CacheRead => this with { CacheReadPerMillion = value },
        ModelRatePart.Output => this with { OutputPerMillion = value },
        _ => throw new ArgumentOutOfRangeException(nameof(part), part, "That is not one of the four prices.")
    };

    public CostRate ToRate(string model, DateTimeOffset effectiveFrom)
        => new(model, effectiveFrom, InputPerMillion, CacheWritePerMillion, CacheReadPerMillion, OutputPerMillion);

    // Rounded to six places because a live price arrives as a Kusto real and is parsed back into decimal.
    public bool SameAs(CostRate rate)
        => Same(InputPerMillion, rate.InputPerMillion)
           && Same(CacheWritePerMillion, rate.CacheWritePerMillion)
           && Same(CacheReadPerMillion, rate.CacheReadPerMillion)
           && Same(OutputPerMillion, rate.OutputPerMillion);

    private static bool Same(decimal left, decimal right) => Math.Round(left, 6) == Math.Round(right, 6);
}

public enum ModelRatePart
{
    Input,
    CacheWrite,
    CacheRead,
    Output
}

// The price a model is at now: Configure's edit when there is one, otherwise the catalog's list price, dated by when it last changed.
// Problem is set when a stored edit cannot be read, and the Model Rates row refuses to write while any entry has one.
public sealed record ModelRateSetting(
    CatalogModel Model,
    ModelRatePrices Prices,
    DateTimeOffset LastUpdated,
    bool IsEdited,
    string? Problem)
{
    public CostRate ToRate() => Prices.ToRate(Model.Model, LastUpdated);
}

// Configure's Models group: one local setting per model holding its four prices and when they last changed, so the stamp and the prices are written together.
public static class ModelRateSettings
{
    public const string KeyPrefix = "configure:modelRate:";

    // Read only when nothing is stored under KeyPrefix, so an edit made before the rename is not lost; never written.
    public const string LegacyKeyPrefix = "configure:claudeRate:";

    public static IReadOnlyList<ModelRatePart> Parts { get; } =
        [ModelRatePart.Input, ModelRatePart.CacheWrite, ModelRatePart.CacheRead, ModelRatePart.Output];

    public static string KeyFor(string model) => KeyPrefix + model.Trim();

    public static string LegacyKeyFor(string model) => LegacyKeyPrefix + model.Trim();

    public static string Label(ModelRatePart part) => part switch
    {
        ModelRatePart.Input => "input",
        ModelRatePart.CacheWrite => "cache write (5 minutes)",
        ModelRatePart.CacheRead => "cache read",
        ModelRatePart.Output => "output",
        _ => throw new ArgumentOutOfRangeException(nameof(part), part, "That is not one of the four prices.")
    };

    public static string Text(decimal price) => price.ToString(CultureInfo.InvariantCulture);

    public static ModelRateSetting Default(CatalogModel model)
        => new(model, model.ListPrices, model.EffectiveFrom, false, null);

    public static IReadOnlyList<ModelRateSetting> Defaults(IReadOnlyList<CatalogModel> catalog)
        => catalog.Select(Default).ToArray();

    // A non-negative decimal in invariant form, refused with a sentence otherwise; null when it is a price.
    public static string? RefusalForPrice(string? raw, string label, out decimal price)
    {
        price = 0m;
        string text = raw?.Trim() ?? string.Empty;

        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal parsed))
            return $"{label} must be dollars per million tokens, such as 2.5; \"{text}\" was not saved.";

        if (parsed < 0m)
            return $"{label} cannot be negative; \"{text}\" was not saved.";

        price = parsed;
        return null;
    }

    // Four prices and the UTC moment they last changed, separated by semicolons.
    public static string Format(ModelRatePrices prices, DateTimeOffset lastUpdated)
        => string.Join(";",
            Text(prices.InputPerMillion),
            Text(prices.CacheWritePerMillion),
            Text(prices.CacheReadPerMillion),
            Text(prices.OutputPerMillion),
            lastUpdated.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));

    // Nothing stored is the list price at its declared date; a stored value that does not read is the list price with a Problem, never a guess.
    public static ModelRateSetting Read(CatalogModel model, string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return Default(model);

        string[] parts = stored.Trim().Split(';');
        var prices = new decimal[4];

        bool readable = parts.Length == 5;
        for (int index = 0; readable && index < 4; index++)
            readable = RefusalForPrice(parts[index], "price", out prices[index]) is null;

        DateTimeOffset lastUpdated = default;
        readable = readable && DateTimeOffset.TryParse(
            parts[4],
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out lastUpdated);

        if (!readable)
            return Default(model) with
            {
                Problem = $"the stored Claude rate for {model.Model} is not four non-negative prices and a time: \"{stored.Trim()}\""
            };

        return new ModelRateSetting(model, new ModelRatePrices(prices[0], prices[1], prices[2], prices[3]), lastUpdated.ToUniversalTime(), true, null);
    }

    // An equal price changes nothing, so retyping a value cannot move Last updated; a different one stamps now, to the second, in UTC.
    public static ModelRateSetting Stamp(ModelRateSetting current, ModelRatePart part, decimal price, DateTimeOffset now)
    {
        if (current.Problem is null && current.Prices.Of(part) == price)
            return current;

        DateTime utc = now.UtcDateTime;
        var second = new DateTimeOffset(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

        return current with
        {
            Prices = current.Prices.With(part, price),
            LastUpdated = second,
            IsEdited = true,
            Problem = null
        };
    }
}

// What a Costs card shows beside its four price boxes, composed here so a test can call it.
public static class ModelRateCards
{
    public const string PriceUnit = "$ per million tokens";

    // The box headings, short enough for a narrow box; Label stays the longer form the log and refusals use.
    public static string ShortLabel(ModelRatePart part) => part switch
    {
        ModelRatePart.Input => "Input",
        ModelRatePart.CacheWrite => "Cache write (5 min)",
        ModelRatePart.CacheRead => "Cache read",
        ModelRatePart.Output => "Output",
        _ => throw new ArgumentOutOfRangeException(nameof(part), part, "That is not one of the four prices.")
    };

    // Cheapest first, by the price each card shows: output, then input, then the name. The seat dropdowns keep the catalog's order.
    public static IReadOnlyList<ModelRateSetting> CheapestFirst(IEnumerable<ModelRateSetting> settings)
        => settings
            .OrderBy(setting => setting.Prices.OutputPerMillion)
            .ThenBy(setting => setting.Prices.InputPerMillion)
            .ThenBy(setting => setting.Model.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    // The catalog's date is a calendar date, so it is printed as one; converting its UTC midnight to Central would show the day before at 18:00.
    // An edit is a real moment, so it keeps its time in the display zone.
    public static string LastUpdatedLine(ModelRateSetting setting, string? zone)
        => "Last updated " + (setting.IsEdited
            ? DisplayTimeZoneSettings.Format(setting.LastUpdated, zone, "yyyy-MM-dd HH:mm")
            : setting.LastUpdated.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    // Where the price shown came from: a stored edit that does not read, an edit, or the catalog's list price.
    public static string Origin(ModelRateSetting setting) => setting.Problem is { } problem
        ? $"Unreadable, so the list price is shown and Model Rates will refuse to write: {problem}."
        : setting.IsEdited
            ? "Edited here."
            : $"The list price, read {setting.Model.PriceRead:yyyy-MM-dd}; Last updated is the date it is taken to apply from.";

    // The minutiae behind the card's Details toggle, one line each.
    public static IReadOnlyList<string> Details(ModelRateSetting setting)
    {
        var model = setting.Model;
        var lines = new List<string>
        {
            Origin(setting),
            $"Source: {model.Source}",
            $"Price read: {model.PriceRead:yyyy-MM-dd}",
            $"Why it is in the catalog: {model.Reason}",
        };

        lines.AddRange(model.NotExpressed.Select(note => "Not in the table: " + note));
        return lines;
    }
}

// The catalog as deploy-manifest.json declares it: the models, each in a family, and the family an unset seat runs.
// A seat names a family and runs that family's newest model, resolved when the turn is sent or at Deploy All: eve-documentation/DECISIONS.md#decision-the-model-catalog-declares-the-choices-and-their-prices
public sealed class ModelCatalog
{
    public ModelCatalog(IReadOnlyList<CatalogModel> models, string defaultFamily, string? restateFamily = null, string? summarizeFamily = null)
    {
        ArgumentNullException.ThrowIfNull(models);

        Models = models;
        DefaultFamily = Families.FirstOrDefault(family => string.Equals(family, defaultFamily?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"The default family \"{defaultFamily}\" has no model in the catalog, so an unset seat would run on nothing and nothing would price it.");
        RestateFamily = SummaryFamily(restateFamily, "restate");
        SummarizeFamily = SummaryFamily(summarizeFamily, "summarize");
    }

    // The family a summary job runs on, the default family when none is named; one the catalog lacks stops the deploy rather than run unpriced.
    private string SummaryFamily(string? named, string job)
        => string.IsNullOrWhiteSpace(named)
            ? DefaultFamily
            : Families.FirstOrDefault(family => string.Equals(family, named.Trim(), StringComparison.OrdinalIgnoreCase))
              ?? throw new InvalidOperationException($"summaryFamilies names \"{named}\" for {job}, and the catalog has no such family.");

    public string RestateFamily { get; }
    public string SummarizeFamily { get; }
    public string RestateModel => Newest(RestateFamily).Model;
    public string SummarizeModel => Newest(SummarizeFamily).Model;

    public IReadOnlyList<CatalogModel> Models { get; }

    public string DefaultFamily { get; }

    // In the order the catalog first names each family.
    public IReadOnlyList<string> Families
        => Models.Select(model => model.Family).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    // The catalog lists a family's models oldest first, so the newest is the last one listed.
    public CatalogModel Newest(string family)
        => Models.LastOrDefault(model => string.Equals(model.Family, family?.Trim(), StringComparison.OrdinalIgnoreCase))
           ?? throw new ArgumentException($"The catalog has no family named \"{family}\".", nameof(family));

    public string DefaultModel => Newest(DefaultFamily).Model;

    public static string Label(string family) => family + " (latest)";

    // A stored seat's family: a family name, or an exact model id whose prefix a catalog model of that family shares,
    // so a seat remembered as "claude-sonnet-5" before seats named families still reads as Sonnet. Null when neither.
    public string? FamilyOf(string? seat)
    {
        if (string.IsNullOrWhiteSpace(seat))
            return null;

        string stored = seat.Trim();

        string? named = Families.FirstOrDefault(family => string.Equals(family, stored, StringComparison.OrdinalIgnoreCase));
        if (named is not null)
            return named;

        return Models
            .FirstOrDefault(model => IdPrefix(model) is { } prefix && stored.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            ?.Family;
    }

    // The exact model id a seat sends: nothing stored is the default family's newest, a family is its newest,
    // and a value the catalog cannot place is sent as stored, which Model Rates does not price.
    public string ModelFor(string? seat)
    {
        if (string.IsNullOrWhiteSpace(seat))
            return DefaultModel;

        return FamilyOf(seat) is { } family ? Newest(family).Model : seat.Trim();
    }

    // "claude-sonnet-" for claude-sonnet-5-5 in Sonnet: the id up to and including the family's name and the dash after it.
    private static string? IdPrefix(CatalogModel model)
    {
        string marker = "-" + model.Family.ToLowerInvariant() + "-";
        int at = model.Model.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : model.Model[..(at + marker.Length)];
    }

    // The manifest's defaultFamily and models; entries without a model are comments.
    // A malformed entry throws, because a model with a guessed price is worse than a deploy that stops.
    public static ModelCatalog Read(JsonElement manifest, string source)
    {
        string defaultFamily = Text(manifest, "defaultFamily").Trim();

        if (defaultFamily.Length == 0)
            throw new InvalidOperationException($"{source} names no defaultFamily, so an unset seat has no model to run on.");

        var models = manifest.GetProperty("models")
            .EnumerateArray()
            .Where(element => element.TryGetProperty("model", out _))
            .Select(element => ReadModel(element, source))
            .ToArray();

        string? restate = null, summarize = null;
        if (manifest.TryGetProperty("summaryFamilies", out JsonElement jobs) && jobs.ValueKind == JsonValueKind.Object)
        {
            restate = jobs.TryGetProperty("restate", out JsonElement r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            summarize = jobs.TryGetProperty("summarize", out JsonElement s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        }

        return new ModelCatalog(models, defaultFamily, restate, summarize);
    }

    private static CatalogModel ReadModel(JsonElement element, string source)
    {
        string model = Text(element, "model").Trim();

        if (model.Length == 0)
            throw new InvalidOperationException($"A models entry in {source} names no model.");

        decimal Price(string name)
        {
            if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out decimal price) || price < 0m)
                throw new InvalidOperationException($"models entry {model} in {source} has no non-negative {name}.");

            return price;
        }

        DateOnly Date(string name)
            => DateOnly.TryParseExact(Text(element, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date
                : throw new InvalidOperationException($"models entry {model} in {source} has no {name} in the form yyyy-MM-dd.");

        string Required(string name)
        {
            string value = Text(element, name).Trim();
            return value.Length > 0
                ? value
                : throw new InvalidOperationException($"models entry {model} in {source} names no {name}.");
        }

        var notExpressed = element.TryGetProperty("notExpressed", out var notes) && notes.ValueKind == JsonValueKind.Array
            ? notes.EnumerateArray().Select(note => note.GetString() ?? string.Empty).Where(note => note.Length > 0).ToArray()
            : Array.Empty<string>();

        return new CatalogModel(
            model,
            Text(element, "displayName"),
            Required("vendor"),
            Required("family"),
            Text(element, "purpose"),
            new ModelRatePrices(
                Price("inputPerMillion"),
                Price("cacheWritePerMillion"),
                Price("cacheReadPerMillion"),
                Price("outputPerMillion")),
            new DateTimeOffset(Date("effectiveFrom").ToDateTime(TimeOnly.MinValue), TimeSpan.Zero),
            Text(element, "source"),
            Date("priceRead"),
            Text(element, "reason"),
            notExpressed);
    }

    private static string Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;
}

// The choices every model seat offers: one per family, the default family first, each labelled "{family} (latest)" over the id it resolves to.
public static class ModelChoices
{
    public static IReadOnlyList<AnsweringModel> From(ModelCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        return catalog.Families
            .OrderBy(family => string.Equals(family, catalog.DefaultFamily, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Select(family =>
            {
                string resolved = catalog.Newest(family).Model;
                return new AnsweringModel(family, resolved, ModelCatalog.Label(family), resolved);
            })
            .ToArray();
    }

    // A remembered seat the catalog cannot place, or null; it stays selected and is shown as such rather than quietly moved to the default.
    public static string? StoredOutsideCatalog(ModelCatalog catalog, string? stored)
        => string.IsNullOrWhiteSpace(stored) || catalog.FamilyOf(stored) is not null ? null : stored.Trim();

    public static AnsweringModel OutsideCatalog(string modelId)
        => new(modelId, modelId, modelId + " (not in the catalog)", "not in the manifest's models, so Model Rates does not price it · choose a catalog family");
}
