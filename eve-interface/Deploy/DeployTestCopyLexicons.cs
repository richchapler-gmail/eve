using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;
using maas.Diagnostics;

namespace maas.Deploy;

// The live eve's four lexicons and her places in each test copy's database, so a question's words are read there as she reads them. Her own deploy writes them, since a
// copy may read nothing of hers. decision-main-gives-every-copy-its-lexicons
public sealed class DeployTestCopyLexicons : IDeployStep
{
    public const string StepId = "data-explorer-test-copy-lexicons";
    private const string Name = "Test Copy Lexicons";

    // Named one by one, never by a pattern, so no table of what anybody said can ever join them.
    public static readonly IReadOnlyList<string> Tables = [EveTables.LexiconTreebank, EveTables.LexiconBrown, EveTables.LexiconWordNet, EveTables.LexiconWiktionary, EveTables.LexiconGeoNames];

    // A table a new copy has yet to make is left out of the answer rather than failing it.
    public static string HeldQuery { get; } = "union isfuzzy=true "
        + string.Join(", ", Tables.Select(table => $"({table} | summarize Held = count() | project Table = \"{table}\", Held)"));

    public static IReadOnlyDictionary<string, long> ReadHeld(string response)
        => KustoTable.Read(response).ToDictionary(row => row.Text("Table") ?? string.Empty,
            row => long.TryParse(row.Text("Held"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long held) ? held : 0, StringComparer.Ordinal);

    // The lexicons a copy must be given: those whose count differs from the live eve's, never one she has not loaded and never one the copy has no table for.
    public static IReadOnlyList<string> Wanting(IReadOnlyDictionary<string, long> live, IReadOnlyDictionary<string, long> copy)
        => Tables.Where(table => live.GetValueOrDefault(table) > 0 && copy.TryGetValue(table, out long held) && held != live[table]).ToList();

    public static bool HeldWhole(IReadOnlyDictionary<string, long> held) => Tables.All(table => held.GetValueOrDefault(table) > 0);

    // Whole or not at all, so a try under way never reads half a lexicon.
    public static string CopyCommand(string table, string liveDatabase)
        => $".set-or-replace {table} <| database(\"{liveDatabase}\").{table} | project {(table == EveTables.LexiconGeoNames ? "Name, Location, Level, Country, Continent" : "Word, Tag, Count")}";

    // What a copy's own deploy says. None at all is a copy the live eve's deploy has not reached; some without the others is a copy gone wrong.
    public static DeployStepResult JudgeCopy(IReadOnlyDictionary<string, long> held)
        => HeldWhole(held) ? DeployStepResult.Skipped($"The live eve's deploy gives a copy its lexicons; this one holds {Said(held)}")
            : Tables.All(table => held.GetValueOrDefault(table) == 0) ? DeployStepResult.Skipped("This copy holds no lexicons yet, so it reads a question's words otherwise than the live eve; her next deploy gives it them")
            : DeployStepResult.Failed($"This copy holds only part of the lexicons, {Said(held)}; the live eve's deploy, run again, gives it the rest");

    private static string Said(IReadOnlyDictionary<string, long> held)
        => string.Join(", ", Tables.Select(table => $"{table} {held.GetValueOrDefault(table).ToString(CultureInfo.InvariantCulture)}"));

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployTestCopyLexicons(Func<string, TokenCredential> credentialFactory) => _credentialFactory = credentialFactory;

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => Name;

    // The database this deploy is for, and, for the live eve alone, each copy's that is there.
    private async Task<(string Database, DataExplorerClient Own, IReadOnlyList<(string Database, DataExplorerClient Client)> Copies)?> OpenAsync(
        DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var credential = _credentialFactory(context.TenantId);
        if (await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken) is not { } located)
            return null;
        var own = new DataExplorerClient(located.QueryUri, located.DatabaseName, credential, log);
        if (context.SharesParents)
            return (located.DatabaseName, own, []);
        var there = KustoTable.Read(await own.ShowAsync(".show databases | project DatabaseName", cancellationToken)).Select(row => row.Text("DatabaseName")).ToHashSet(StringComparer.Ordinal);
        return (located.DatabaseName, own, DeployTestCopyLimits.Databases(context).Where(there.Contains)
            .Select(database => (database, new DataExplorerClient(located.QueryUri, database, credential, log))).ToList());
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            if (context.SharesParents)
                return DeployStepPresence.Exists("the live eve's deploy gives a copy its lexicons");
            if (await OpenAsync(context, DeployProbe.SilentLog, cancellationToken) is not { } open)
                return DeployStepPresence.Missing(Name);

            var live = ReadHeld(await open.Own.QueryAsync(HeldQuery, cancellationToken));
            var differing = new List<string>();
            foreach (var (database, client) in open.Copies)
                if (Wanting(live, ReadHeld(await client.QueryAsync(HeldQuery, cancellationToken))) is { Count: > 0 } wanting)
                    differing.Add($"{database} lacks {string.Join(", ", wanting)}");
            return differing.Count == 0 ? DeployStepPresence.Exists($"{open.Copies.Count} copies hold {Said(live)}") : DeployStepPresence.Differs(string.Join("; ", differing));
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        try
        {
            var open = await OpenAsync(context, log, cancellationToken)
                ?? throw new InvalidOperationException("The Data Explorer database could not be found.");
            var held = ReadHeld(await open.Own.QueryAsync(HeldQuery, cancellationToken));
            if (context.SharesParents)
                return JudgeCopy(held);

            int given = 0;
            foreach (var (database, client) in open.Copies)
            {
                var wanting = Wanting(held, ReadHeld(await client.QueryAsync(HeldQuery, cancellationToken)));
                foreach (string table in wanting)
                    await client.ExecuteAsync($"giving {database} {table}, {held[table]} rows", CopyCommand(table, open.Database), cancellationToken);
                if (wanting.Count > 0 && Wanting(held, ReadHeld(await client.QueryAsync(HeldQuery, cancellationToken))) is { Count: > 0 } still)
                    return DeployStepResult.Failed($"{database} was given {string.Join(", ", still)} and holds another count than the live eve");
                given += wanting.Count;
            }
            return given == 0
                ? DeployStepResult.SkippedAsAlreadyMatched($"{open.Copies.Count} copies already hold {Said(held)}")
                : DeployStepResult.Ok($"{given} lexicons given to {open.Copies.Count} copies: {Said(held)}", new Dictionary<string, string> { ["Name"] = Name });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{Name} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
