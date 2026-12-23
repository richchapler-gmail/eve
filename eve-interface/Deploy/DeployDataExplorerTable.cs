using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;
using maas.Diagnostics;


namespace maas.Deploy;

// One table in Eve's Azure Data Explorer database: its own commands applied, and every column, policy and view it declares read back.
// eve-documentation/DECISIONS.md#decision-every-table-in-data-explorer-is-its-own-deploy-row
public sealed class DeployDataExplorerTable : IDeployStep
{
    public const string StepIdPrefix = "data-explorer-table-";

    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly string _name;

    public DeployDataExplorerTable(Func<string, TokenCredential> credentialFactory, string name)
    {
        _credentialFactory = credentialFactory;
        _name = name;
    }

    private DataExplorerTableDefinition Definition
        => DataExplorerTables.Tables().Single(table => table.Name == _name);

    public static string StepIdFor(string name) => StepIdPrefix + name.ToLowerInvariant();

    public string Id => StepIdFor(_name);

    public string Title => _name;

    public string ResourceType => "Table";

    public string Description => Definition.Kind switch
    {
        DataExplorerTableKind.TreebankWords or DataExplorerTableKind.WordNetWords
            => $"Confirms {_name}, which the schema script makes, has its columns; its rows are loaded only by Import on Sources, so what Eve tags with is the owner's choice.",
        _ => $"Confirms {_name}, which the schema script makes, has exactly its declared columns, in order: {string.Join(", ", Definition.Columns)}" +
             (Definition.UpdatePolicy is { } policy ? $" and the update policy that fills it from {policy.Source}." : ".")
    };

    // After the schema script, which made it.
    public string? AlsoRequires => string.Join(", ", [DeployDataExplorerSchema.Title, .. Definition.Requires]);

    public string? ExpectedName(DeployContext context) => _name;

    public string? Publishes(DeployContext context) => string.Join("\n", Definition.Commands.Select(command => command.Command));

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            var credential = _credentialFactory(context.TenantId);
            var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken);
            if (located is null)
                return DeployStepPresence.Missing($"no Azure Data Explorer cluster {DeployAzureDataExplorer.ClusterName(context)}");

            var kusto = new DataExplorerClient(located.Value.QueryUri, located.Value.DatabaseName, credential, DeployProbe.SilentLog);
            return await InspectAsync(kusto, Definition, cancellationToken);
        });

    private static async Task<DeployStepPresence> InspectAsync(DataExplorerClient kusto, DataExplorerTableDefinition table, CancellationToken cancellationToken)
    {
        var evidence = new List<string>();

        string? live = await kusto.ReadExistingSchemaAsync(table.Name, cancellationToken);
        if (live is null)
            return DeployStepPresence.Missing(table.Name).Showing($"{table.Name} is absent");

        // CONFIRMED means the live columns are the declared ones exactly, in order, because every write matches them by position.
        var difference = GraphSchemaScript.SchemaDifference(live, table.Columns);
        evidence.Add(difference.Exact ? $"exactly the declared columns, in order: {string.Join(", ", table.Columns)}" : difference.Describe());
        if (!difference.Exact)
            return DeployStepPresence.Differs($"{table.Name} {difference.Describe()}").Showing([.. evidence]);

        if (table.Kind == DataExplorerTableKind.Transcripts)
        {
            foreach (string column in TranscriptsVectorEncoding.VectorColumns)
            {
                string? encoding = await kusto.TryShowAsync($".show column {table.Name}.{column} policy encoding", cancellationToken);
                bool encoded = encoding?.Contains(TranscriptsVectorEncoding.EncodingType, StringComparison.OrdinalIgnoreCase) == true;
                evidence.Add($"{column} {(encoding is null ? "encoding unreadable" : encoded ? "stored as " + TranscriptsVectorEncoding.EncodingType : "not stored as " + TranscriptsVectorEncoding.EncodingType)}");
                if (!encoded)
                    return DeployStepPresence.Differs($"{column} is not stored as {TranscriptsVectorEncoding.EncodingType}").Showing([.. evidence]);
            }
        }

        if (table.Kind == DataExplorerTableKind.Records)
        {
            string? mapping = await kusto.TryShowAsync($".show table {table.Name} ingestion json mappings", cancellationToken);
            bool mapped = mapping?.Contains(DataExplorerTables.RecordsMapping, StringComparison.Ordinal) == true;
            evidence.Add($"{DataExplorerTables.RecordsMapping} {(mapping is null ? "unreadable" : mapped ? "present" : "absent")}");
            if (!mapped)
                return DeployStepPresence.Missing(DataExplorerTables.RecordsMapping).Showing([.. evidence]);

            string? batching = await kusto.TryShowAsync($".show table {table.Name} policy ingestionbatching", cancellationToken);
            bool batched = batching?.Contains(DataExplorerTables.BatchingTimeSpan, StringComparison.Ordinal) == true;
            evidence.Add($"batching {(batching is null ? "unreadable" : batched ? "every " + DataExplorerTables.BatchingTimeSpan : "not every " + DataExplorerTables.BatchingTimeSpan)}");
            if (!batched)
                return DeployStepPresence.Differs($"{table.Name} does not batch every ten seconds").Showing([.. evidence]);
        }

        // Its rows are Import's, never Deploy All's: eve-documentation/DECISIONS.md#decision-lexicons-are-loaded-only-by-import
        if (DataExplorerTables.IsLexiconTable(table.Name))
            evidence.Add(DataExplorerTables.LexiconRowsLine(DataExplorerTables.ReadCell(await kusto.QueryAsync($"{table.Name} | count", cancellationToken), "Count")));

        if (table.Name == EveTables.Nodes)
        {
            var view = GraphSchemaScript.ReadNodesMaterializedView(await kusto.TryShowAsync(".show materialized-views", cancellationToken));
            evidence.AddRange(view.Evidence);
            if (view.State != DeployStepPresenceState.Exists)
                return view.Showing([.. evidence]);
        }

        if (table.UpdatePolicy is { } policy)
        {
            var declared = table.Commands.Single(command => command.Command.StartsWith(".create-or-alter function", StringComparison.Ordinal)
                && DataExplorerTables.FunctionNameOf(command.Command) == policy.Function);
            string? function = await kusto.TryShowAsync($".show function {policy.Function}", cancellationToken);
            bool matches = function is not null && DataExplorerTables.BodiesMatch(DataExplorerTables.ReadCell(function, "Body"), declared.Command);
            evidence.Add($"{policy.Function} {(function is null ? "absent" : matches ? "matches its declaration" : "differs from its declaration")}");
            if (!matches)
                return (function is null ? DeployStepPresence.Missing(policy.Function) : DeployStepPresence.Differs($"{policy.Function} differs from its declaration")).Showing([.. evidence]);

            string? update = await kusto.TryShowAsync($".show table {table.Name} policy update", cancellationToken);
            bool routes = DataExplorerTables.PolicyRoutes(update, policy.Source, policy.Function);
            evidence.Add($"update policy {(update is null ? "unreadable" : routes ? $"reads {policy.Source} through {policy.Function}" : "does not read " + policy.Source)}");
            if (!routes)
                return DeployStepPresence.Differs($"{table.Name} has no update policy reading {policy.Source}").Showing([.. evidence]);
        }

        return DeployStepPresence.Exists(table.Name).Showing([.. evidence]);
    }

    // create-merge only ever adds, so a column left by a rename or removal stays and every positional write is refused.
    // The row conforms the table itself with .alter table, which keeps every declared column's data and drops the rest;
    // a dropped column that holds values is shown to the owner and dropped only on his yes.
    private static async Task<DeployStepResult?> ConformAsync(DataExplorerClient kusto, DataExplorerTableDefinition table, Func<string, string, Task<bool>>? approve, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var difference = GraphSchemaScript.SchemaDifference(await kusto.ReadExistingSchemaAsync(table.Name, cancellationToken), table.Columns);
        if (difference.Exact)
            return null;
        if (difference.Missing.Count > 0)
        {
            log.Error($"{table.Name} still {difference.Describe()} after its commands ran.");
            return DeployStepResult.Failed($"{table.Name} {difference.Describe()}");
        }

        var holding = new List<string>();
        foreach (string column in difference.ExtraNames)
        {
            string count = DataExplorerTables.ReadCell(await kusto.QueryAsync($"{table.Name} | where isnotempty(tostring(['{column}'])) | count", cancellationToken), "Count");
            log.Detail($"{table.Name}.{column}, which nothing declares, holds {count} {(count == "1" ? "value" : "values")}");
            if (count != "0")
                holding.Add($"{column}: {count} {(count == "1" ? "value" : "values")}");
        }

        // An empty leftover or a reorder loses nothing and goes ahead; a leftover holding values is dropped only once the owner says
        // yes.
        if (holding.Count > 0)
        {
            string detail = $"{table.Name} has columns nothing declares, and they hold data:\n\n{string.Join("\n", holding)}\n\n" +
                $"Conforming the table drops these columns and what they hold. Every declared column and every row stays.";
            bool approved = approve is not null && await approve($"Discard data in {table.Name}?", detail);
            if (!approved)
            {
                string reason = $"{table.Name} was left as it is: dropping {string.Join(", ", holding)} was not approved.";
                log.Error(reason);
                return DeployStepResult.Failed(reason);
            }

            log.Detail($"Approved: dropping {string.Join(", ", holding)} from {table.Name}");
        }

        log.Step($"{table.Name} {difference.Describe()}; altering it to exactly the declared columns, which keeps their data");
        await kusto.ExecuteAsync($"conforming {table.Name} to its declaration", $".alter table {table.Name} ({string.Join(", ", table.Columns)})", cancellationToken);

        var after = GraphSchemaScript.SchemaDifference(await kusto.ReadExistingSchemaAsync(table.Name, cancellationToken), table.Columns);
        if (after.Exact)
            return null;

        log.Error($"{table.Name} still {after.Describe()} after .alter table.");
        return DeployStepResult.Failed($"{table.Name} {after.Describe()}");
    }

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken)
                ?? throw new InvalidOperationException($"The Azure Data Explorer cluster {DeployAzureDataExplorer.ClusterName(context)} does not exist. Run the Azure Data Explorer step first.");
            var kusto = new DataExplorerClient(located.QueryUri, located.DatabaseName, credential, log);
            var table = Definition;

            // The schema script made the table; what a database script cannot hold, its seeds, drops, renames and async view, runs here in order.
            foreach (var (description, command) in table.Commands.Where(command => DataExplorerSchemaScript.RunsInItsRow(command.Command)))
                await kusto.ExecuteAsync(description, command, cancellationToken);

            if (table.Kind is not (DataExplorerTableKind.TreebankWords or DataExplorerTableKind.WordNetWords))
            {
                var failed = await ConformAsync(kusto, table, context.ApproveDataLossAsync, log, cancellationToken);
                if (failed is not null)
                    return failed;
            }

            log.Success($"{table.Name} is ready");
            return DeployStepResult.Ok(table.Name, new Dictionary<string, string>
            {
                ["Name"] = table.Name,
                ["Columns"] = string.Join(", ", table.Columns),
                ["Database"] = located.DatabaseName
            });
        }
        catch (OperationCanceledException)
        {
            log.Error($"{_name} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{_name} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
