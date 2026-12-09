using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;


namespace maas.Deploy;

// The Rates table's rows for the catalog's models, appended when a model's price in force differs from its latest live row and never updated or deleted.
// eve-documentation/DECISIONS.md#decision-costs-store-tokens-and-money-is-derived-on-read
public sealed class DeployModelRates : IDeployStep
{
    public const string StepId = "data-explorer-model-rates";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployModelRates(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => EveTables.Rates;

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    private static IReadOnlyList<ModelRateSetting> Wanted(DeployContext context)
        => context.ModelRates ?? ModelRateSettings.Defaults(DeployManifest.CatalogModels());

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            var credential = _credentialFactory(context.TenantId);
            var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken);
            if (located is null)
                return DeployStepPresence.Missing($"no Azure Data Explorer cluster {DeployAzureDataExplorer.ClusterName(context)}");

            var kusto = new DataExplorerClient(located.Value.QueryUri, located.Value.DatabaseName, credential, DeployProbe.SilentLog);
            if (await kusto.ReadExistingSchemaAsync(EveTables.Rates, cancellationToken) is null)
                return DeployStepPresence.Missing($"{EveTables.Rates} is absent").Showing($"{EveTables.Rates} is absent");

            var comparison = ModelRatesAppend.Compare(Wanted(context), await ReadLiveAsync(kusto, cancellationToken));
            string[] evidence = [.. comparison.Evidence()];

            if (comparison.Problems.Count > 0)
                return DeployStepPresence.Differs(comparison.Problems[0]).Showing(evidence);

            if (comparison.ToAppend.Count > 0)
                return DeployStepPresence.Missing($"{LogDetail.Plural(comparison.ToAppend.Count, "price")} not yet in {EveTables.Rates}: {string.Join(", ", comparison.ToAppend.Select(rate => rate.Model))}").Showing(evidence);

            if (comparison.Differences.Count > 0)
                return DeployStepPresence.Differs(comparison.Differences[0]).Showing(evidence);

            return DeployStepPresence.Exists($"every catalog model's price is in force in {EveTables.Rates}").Showing(evidence);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken)
                ?? throw new InvalidOperationException($"The Azure Data Explorer cluster {DeployAzureDataExplorer.ClusterName(context)} does not exist. Run the Azure Data Explorer step first.");
            var kusto = new DataExplorerClient(located.QueryUri, located.DatabaseName, credential, log);

            if (await kusto.ReadExistingSchemaAsync(EveTables.Rates, cancellationToken) is null)
                throw new InvalidOperationException($"{EveTables.Rates} does not exist in {located.DatabaseName}. Run the {EveTables.Rates} row first.");

            var wanted = Wanted(context);
            var comparison = ModelRatesAppend.Compare(wanted, await ReadLiveAsync(kusto, cancellationToken));

            foreach (string line in comparison.Evidence())
                log.Detail(line);

            // An unreadable Configure price stops the row before anything is written, because an append cannot be taken back.
            if (comparison.Problems.Count > 0)
            {
                string refused = "Nothing was written: " + string.Join("; ", comparison.Problems);
                log.Error(refused);
                return DeployStepResult.Failed(refused);
            }

            if (comparison.ToAppend.Count > 0)
            {
                log.Step($"Appending {LogDetail.Plural(comparison.ToAppend.Count, "row")} to {EveTables.Rates}");
                await kusto.ExecuteAsync(
                    $"appending {string.Join(", ", comparison.ToAppend.Select(rate => rate.Describe()))}",
                    ModelRatesAppend.AppendCommand(EveTables.Rates, comparison.ToAppend),
                    cancellationToken);
            }

            var readBack = ModelRatesAppend.Compare(wanted, await ReadLiveAsync(kusto, cancellationToken));
            if (readBack.ToAppend.Count > 0)
            {
                string unread = $"{EveTables.Rates} was read back without {string.Join(", ", readBack.ToAppend.Select(rate => rate.Describe()))}.";
                log.Error(unread);
                return DeployStepResult.Failed(unread);
            }

            if (readBack.Differences.Count > 0)
            {
                string differs = string.Join("; ", readBack.Differences);
                log.Error(differs);
                return DeployStepResult.Failed(differs);
            }

            log.Success($"{EveTables.Rates} holds the price in force for all {LogDetail.Plural(wanted.Count, "catalog model")}");
            return DeployStepResult.Ok($"{comparison.ToAppend.Count} appended, {comparison.Current.Count} already in force", new Dictionary<string, string>
            {
                ["Table"] = EveTables.Rates,
                ["Appended"] = comparison.ToAppend.Count.ToString(CultureInfo.InvariantCulture),
                ["Database"] = located.DatabaseName
            });
        }
        catch (OperationCanceledException)
        {
            log.Error("Model Rates was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex)
        {
            log.Error($"Model Rates failed: {ex.Message}");
            return DeployStepResult.Failed(ex.Message);
        }
    }

    // The same parse the Costs tab prices with.
    private static async Task<IReadOnlyList<CostRate>> ReadLiveAsync(DataExplorerClient kusto, CancellationToken cancellationToken)
        => CostRateTable.ParseRates(await kusto.QueryAsync(CostQuery.BuildRates(EveTables.Rates), cancellationToken)).Rates;
}

// What the live Rates table lacks against the prices in force, kept apart from the Kusto calls so a test can drive it.
public sealed record ModelRatesComparison(
    IReadOnlyList<CostRate> ToAppend,
    IReadOnlyList<string> Current,
    IReadOnlyList<string> Differences,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Undeclared)
{
    public IEnumerable<string> Evidence()
    {
        foreach (string model in Current)
            yield return $"{model}: the latest live row already holds its price";

        foreach (var rate in ToAppend)
            yield return $"to append: {rate.Describe()}";

        foreach (string difference in Differences)
            yield return difference;

        foreach (string problem in Problems)
            yield return problem;

        // Information, not a fault: a retired model's rows stay so its past calls stay priced.
        if (Undeclared.Count > 0)
            yield return $"live rows for models the catalog does not name, left as they are: {string.Join(", ", Undeclared)}";
    }
}

public static class ModelRatesAppend
{
    // Appends when the latest live row for a model has a different price, dated by the price's Last updated.
    // A date the table already holds, or one older than the latest live row, cannot be appended usefully and is a difference for a person.
    public static ModelRatesComparison Compare(IReadOnlyList<ModelRateSetting> wanted, IReadOnlyList<CostRate> live)
    {
        var toAppend = new List<CostRate>();
        var current = new List<string>();
        var differences = new List<string>();
        var problems = new List<string>();

        foreach (var setting in wanted)
        {
            string model = setting.Model.Model;

            if (setting.Problem is { } problem)
            {
                problems.Add(problem);
                continue;
            }

            var rows = live.Where(rate => string.Equals(rate.Model, model, StringComparison.Ordinal)).ToArray();
            var latest = rows.OrderByDescending(rate => rate.EffectiveFrom).FirstOrDefault();

            if (latest is not null && setting.Prices.SameAs(latest))
            {
                current.Add(model);
                continue;
            }

            var sameDate = rows.FirstOrDefault(rate => rate.EffectiveFrom.UtcDateTime == setting.LastUpdated.UtcDateTime);
            if (sameDate is not null)
            {
                differences.Add($"{model}: the live row {sameDate.Describe()} has the same EffectiveFrom as the price in force, {setting.ToRate().Describe()}. "
                    + "Rates is append-only, so the fix is a new EffectiveFrom: edit the price in Configuration's Models group, which stamps a new Last updated.");
                continue;
            }

            if (latest is not null && latest.EffectiveFrom > setting.LastUpdated)
            {
                differences.Add($"{model}: the live row {latest.Describe()} is newer than the price in force, {setting.ToRate().Describe()}, so an append would never take effect. "
                    + "Edit the price in Configuration's Models group to stamp a later Last updated.");
                continue;
            }

            toAppend.Add(setting.ToRate());
        }

        var named = wanted.Select(setting => setting.Model.Model).ToHashSet(StringComparer.Ordinal);
        var undeclared = live
            .Select(rate => rate.Model)
            .Where(model => !named.Contains(model))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(model => model, StringComparer.Ordinal)
            .ToArray();

        return new ModelRatesComparison(toAppend, current, differences, problems, undeclared);
    }

    // One `.append` of a datatable in the Rates column order; reals carry a decimal point so Kusto never reads one as an int.
    public static string AppendCommand(string table, IReadOnlyList<CostRate> rows)
    {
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

    private static string Real(decimal value)
        => value.ToString("0.0###########", CultureInfo.InvariantCulture);
}
