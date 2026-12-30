using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;
using maas.Diagnostics;

namespace maas.Deploy;

// Version zero of protecting Data Explorer: each table's rows exported every hour as Parquet into a private container of the storage
// account, as the cluster's own identity, reaching the account through a managed private endpoint of its own since tenant policy keeps the
// account closed to public networks. decision-data-explorer-is-exported-to-private-storage-every-hour
public sealed class DeployDataExplorerExport : IDeployStep
{
    public const string StepId = "data-explorer-export";
    public const string ContainerName = StorageContainers.Export;
    public const string ManagedPrivateEndpointName = "storage-blob";
    public const string RequestMessage = "maas data explorer export";
    public const int DeleteRetentionDays = 14;
    public const string ExportInterval = "1h";

    // Every table this repository makes but those EveTables names with a reason.
    public static IReadOnlyList<string> ExportedTables { get; } =
        DataExplorerTables.Tables().Select(table => table.Name).Concat(EveTables.MadeByImport).Where(table => !EveTables.NotExported.ContainsKey(table)).ToArray();

    // The ones only ever added to, which the hourly export suits; the rest are copied whole by WholeTableCopy.
    public static IReadOnlyList<string> HourlyTables { get; } = ExportedTables.Except(EveTables.ReplacedWholeTables).ToArray();

    private const string StorageApiVersion = "2023-05-01";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployDataExplorerExport(Func<string, TokenCredential> credentialFactory) => _credentialFactory = credentialFactory;

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => ContainerName;

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(120);

    // Each resource its own template and deployment, in order: the cluster's private endpoint, the blob service's soft delete, then the
    // container. decision-infrastructure-is-bicep-one-file-per-resource
    public static IReadOnlyList<(string Template, string DeploymentName, string ResourceId, string Type, Dictionary<string, System.Text.Json.Nodes.JsonNode?> Parameters)> Deployments(DeployContext context)
    {
        string cluster = DeployAzureDataExplorer.ClusterName(context);
        string providers = $"/subscriptions/{context.SubscriptionId}/resourceGroups/{context.PermanentResourceGroupName}/providers";
        string blobService = $"{providers}/Microsoft.Storage/storageAccounts/{context.CallHandlerStorageName}/blobServices/default";
        static System.Text.Json.Nodes.JsonNode? Value<T>(T value) => System.Text.Json.Nodes.JsonValue.Create(value);
        return
        [
            ("eve.Deploy.azure-data-explorer-private-endpoint.json", $"{cluster}-export",
                $"{providers}/Microsoft.Kusto/clusters/{cluster}/managedPrivateEndpoints/{ManagedPrivateEndpointName}", "Microsoft.Kusto/clusters/managedPrivateEndpoints", new()
            {
                ["clusterName"] = Value(cluster),
                ["storageAccountName"] = Value(context.CallHandlerStorageName),
                ["managedPrivateEndpointName"] = Value(ManagedPrivateEndpointName),
                ["requestMessage"] = Value(RequestMessage)
            }),
            ("eve.Deploy.azure-storage-blob-service.json", $"{context.CallHandlerStorageName}-blob-service",
                blobService, "Microsoft.Storage/storageAccounts/blobServices", new()
            {
                ["storageAccountName"] = Value(context.CallHandlerStorageName),
                ["deleteRetentionDays"] = Value(DeleteRetentionDays)
            }),
            ("eve.Deploy.azure-storage-container.json", $"{context.CallHandlerStorageName}-{ContainerName}",
                $"{blobService}/containers/{ContainerName}", "Microsoft.Storage/storageAccounts/blobServices/containers", new()
            {
                ["storageAccountName"] = Value(context.CallHandlerStorageName),
                ["containerName"] = Value(ContainerName)
            })
        ];
    }

    // What stands in Data Explorer that is neither copied nor named as left out, the checks' own tables aside, so nothing goes without a backup unsaid.
    public static IReadOnlyList<string> UnnamedTables(IEnumerable<string> standing)
        => standing.Where(table => !ExportedTables.Contains(table) && !EveTables.NotExported.ContainsKey(table) && !table.StartsWith(RestoreCheckPrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToArray();

    // A table's folder in the copy, letters alone, since the function app and Hearth take no other folder's name.
    public static string FolderName(string table) => table.Replace("_", "", StringComparison.Ordinal);

    public static string ExternalTableName(string table) => "Export" + table;

    // The cluster's own identity may write external tables and run continuous exports in this database.
    public static string ManagedIdentityPolicyCommand(string database)
        => $".alter-merge database ['{database}'] policy managed_identity \"[{{'ObjectId':'system','AllowedUsages':'ExternalTable, AutomatedFlows'}}]\"";

    // A table's Parquet copy in the export container, under a folder of its own, reached as the cluster's identity, and the job that fills it;
    // the job names no identity of its own, since the external table's connection already writes as the cluster: one that did was refused (520).
    public static IReadOnlyList<string> ExportCommands(string table, string schema, string storageAccount)
    {
        string external = ExternalTableName(table);
        return
        [
            ExternalTableCommand(table, schema, storageAccount),
            $".create-or-alter continuous-export {external} over ({table}) to table {external} with (intervalBetweenRuns={ExportInterval}) <| {table}"
        ];
    }

    public static string ExternalTableCommand(string table, string schema, string storageAccount)
        => $".create-or-alter external table {ExternalTableName(table)} ({schema}) kind=storage dataformat=parquet (h@'https://{storageAccount}.blob.core.windows.net/{ContainerName}/{FolderName(table)};managed_identity=system')";

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            // A test instance's data is its own and never kept, so it exports nothing and needs no endpoint on the shared cluster.
            if (context.SharesParents)
                return DeployStepPresence.Exists("a test instance exports nothing");
            var credential = _credentialFactory(context.TenantId);
            var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken);
            if (located is null)
                return DeployStepPresence.Missing("the Data Explorer database");
            var kusto = new DataExplorerClient(located.Value.QueryUri, located.Value.DatabaseName, credential, DeployProbe.SilentLog);
            string? exports = await kusto.TryShowAsync(".show continuous-exports | project Name", cancellationToken);
            var missing = HourlyTables.Select(ExternalTableName).Where(name => exports is null || !exports.Contains($"\"{name}\"", StringComparison.Ordinal)).ToList();
            return missing.Count == 0
                ? DeployStepPresence.Exists($"{HourlyTables.Count} tables export every {ExportInterval} to {ContainerName}")
                : DeployStepPresence.Missing(string.Join(", ", missing));
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        try
        {
            if (context.SharesParents)
                return await RehearseAsync(context, log, cancellationToken);
            if (string.IsNullOrWhiteSpace(context.CallHandlerStorageName))
                return DeployStepResult.Failed("No storage account is declared, so there is nowhere to export to.");
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);

            foreach (var (template, deploymentName, resourceId, type, parameters) in Deployments(context))
                await ArmTemplateDeployment.DeployIfDifferentAsync(http, context, deploymentName, resourceId, type, ArmTemplateDeployment.ReadEmbedded(template), parameters,
                    TimeSpan.FromMinutes(20), log, cancellationToken);

            int approved = await ApprovePendingAsync(http, context, log, cancellationToken);
            log.Detail(approved == 0 ? "the managed private endpoint was already approved" : $"approved {approved} managed private endpoint connection on the storage account");

            var found = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken)
                ?? throw new InvalidOperationException("The Data Explorer database could not be found.");
            var kusto = new DataExplorerClient(found.QueryUri, found.DatabaseName, credential, DeployProbe.SilentLog);
            await kusto.ExecuteAsync("the cluster's identity may export", ManagedIdentityPolicyCommand(found.DatabaseName), cancellationToken);
            foreach (string table in HourlyTables)
            {
                string schema = await kusto.ReadExistingSchemaAsync(table, cancellationToken)
                    ?? throw new InvalidOperationException($"{table} does not exist, so it cannot be exported.");
                foreach (string command in ExportCommands(table, schema, context.CallHandlerStorageName))
                    await kusto.ExecuteAsync($"{table} exports every {ExportInterval}", command, cancellationToken);
            }

            string summary = $"{HourlyTables.Count} tables export every {ExportInterval} as Parquet to {context.CallHandlerStorageName}/{ContainerName}, and {EveTables.ReplacedWholeTables.Count} whole when replaced, as the cluster's identity, through its managed private endpoint";
            summary += " | " + await CheckBackupAsync(kusto, context.CallHandlerStorageName, log, cancellationToken);
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string> { ["Container"] = ContainerName, ["Tables"] = string.Join(", ", ExportedTables) });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error("The export was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"The export failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    // A test instance exports nothing, but the check that says whether a backup is whole runs there on tables of its own before it judges a real one.
    private async Task<DeployStepResult> RehearseAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var credential = _credentialFactory(context.TenantId);
        var found = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken)
            ?? throw new InvalidOperationException("The Data Explorer database could not be found.");
        var kusto = new DataExplorerClient(found.QueryUri, found.DatabaseName, credential, DeployProbe.SilentLog);
        if (await BackupComparison.RehearseAsync(kusto, cancellationToken) is { } problem)
        {
            log.Error(problem);
            return DeployStepResult.Failed(problem);
        }

        const string summary = "a test instance exports nothing | Backup check rehearsed: four rows missing, one row missing and none missing all told apart, and the missing row written once";
        log.Success(summary);
        return DeployStepResult.Ok(summary, new Dictionary<string, string>());
    }

    public const string RestoreDrillTable = EveTables.QueueItems;
    public const string RestoreCheckPrefix = "RestoreCheck";

    // A restore lands in a table of its own, never over the live one it was copied from.
    public static string RestoreCheckTableName(string table) => RestoreCheckPrefix + table;

    public static string RestoreCommand(string table) => $".set-or-replace {RestoreCheckTableName(table)} <| external_table('{ExternalTableName(table)}')";

    public static string DropRestoreCommand(string table) => $".drop table {RestoreCheckTableName(table)} ifexists";

    public sealed record ExportRun(string Name, string? LastRunResult, DateTimeOffset? LastRunTime, bool IsDisabled, string? StartCursor = null);

    public static IReadOnlyList<ExportRun> ReadExportRuns(string showResponse)
        => KustoTable.Read(showResponse)
            .Select(row => new ExportRun(row.Text("Name") ?? "", row.Text("LastRunResult"), row.Time("LastRunTime"), row.Flag("IsDisabled"), row.Text("StartCursor")))
            .ToList();

    // What a never-run export's table holds: its row count and its oldest row's ingestion, the clock a first run is waited on by.
    public sealed record TableHolding(long Rows, DateTimeOffset? Oldest);

    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(2);

    // The cluster reports an export that has never run as the year 1.
    public static bool HasNeverRun(ExportRun run) => run.LastRunTime is null || run.LastRunTime.Value.Year == 1;

    // When an export was made, from the cursor it starts at, which is that moment in ticks; null for a cursor that reads as no such time.
    public static DateTimeOffset? MadeAt(ExportRun run)
        => long.TryParse(run.StartCursor, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long ticks)
            && ticks > new DateTime(2020, 1, 1).Ticks && ticks < new DateTime(2100, 1, 1).Ticks
                ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;

    public static string HoldingQuery(string table) => $"{table} | summarize Rows = count(), Oldest = min(ingestion_time())";

    public static TableHolding ReadHolding(string queryResponse)
    {
        var row = KustoTable.Read(queryResponse).First();
        return new TableHolding(long.Parse(row.Raw("Rows")), row.Time("Oldest"));
    }

    // Set up is not the same as running: each kept table's export is judged by its last run, and one that has not run for two intervals is as
    // failed as one that says so; one never run only waits while its table is empty, or its oldest row or the export itself is younger than those two intervals.
    public static (string Line, IReadOnlyList<string> Failing) DescribeExportRuns(IReadOnlyList<ExportRun> runs, DateTimeOffset now,
        IReadOnlyDictionary<string, TableHolding>? holdings = null)
    {
        var failing = new List<string>();
        var waiting = new List<string>();
        foreach (string table in HourlyTables)
        {
            var run = runs.FirstOrDefault(candidate => candidate.Name == ExternalTableName(table));
            if (run is null || run.IsDisabled || string.Equals(run.LastRunResult, "Failed", StringComparison.OrdinalIgnoreCase))
                failing.Add(table);
            else if (HasNeverRun(run))
            {
                if (holdings is not null && holdings.TryGetValue(table, out var holding) && holding.Rows > 0 && holding.Oldest is { } oldest && now - oldest > StaleAfter
                    && !(MadeAt(run) is { } made && now - made <= StaleAfter))
                    failing.Add(table);
                else
                    waiting.Add(table);
            }
            else if (now - run.LastRunTime!.Value > StaleAfter)
                failing.Add(table);
        }

        int clean = HourlyTables.Count - failing.Count - waiting.Count;
        var details = new List<string> { $"{clean} of {HourlyTables.Count} ran clean" };
        if (failing.Count > 0)
            details.Add("failing " + string.Join(", ", failing));
        if (waiting.Count > 0)
            details.Add("first run pending " + string.Join(", ", waiting));
        return ("Exports: " + string.Join(", ", details), failing);
    }

    // A failing export's own account of itself, its newest failure as the cluster keeps it, so the error row says why and not only which.
    public static string FailuresCommand(string table)
        => $".show continuous-export {ExternalTableName(table)} failures | top 1 by Timestamp desc | project Timestamp, FailureKind, Details";

    public const int FailureDetailLength = 300;

    public static string DescribeFailure(string table, ExportRun? run, string? failuresResponse, TableHolding? holding = null)
    {
        if (run is null)
            return $"{table}: no export";
        if (HasNeverRun(run) && holding is { Rows: > 0, Oldest: { } oldest } && !run.IsDisabled && !string.Equals(run.LastRunResult, "Failed", StringComparison.OrdinalIgnoreCase))
            return $"{table}: never run, table holds {holding.Rows} rows since {oldest.UtcDateTime:HH:mm}Z";
        string at = run.LastRunTime is { } time ? $" at {time.UtcDateTime:yyyy-MM-dd HH:mm}Z" : "";
        var parts = new List<string> { $"last run {run.LastRunResult ?? "none"}{at}" };
        if (run.IsDisabled)
            parts.Add("disabled");
        IReadOnlyList<KustoRow> failures = failuresResponse is null ? Array.Empty<KustoRow>() : KustoTable.Read(failuresResponse);
        if (failures.Count > 0)
        {
            var failure = failures[0];
            string details = (failure.Text("Details") ?? "").ReplaceLineEndings(" ").Trim();
            if (details.Length > FailureDetailLength)
                details = details[..FailureDetailLength];
            parts.Add($"newest failure {failure.Text("FailureKind") ?? "unknown"}: {details}");
        }
        else
        {
            parts.Add("no failure kept");
        }
        return $"{table}: {string.Join(", ", parts)}";
    }

    // The drill's verdict: a copy that restores no rows of a table that has them is a backup that would not have saved it.
    public static (string Line, bool Failed) DescribeRestore(string table, long restored, long live)
        => ($"Restore drill: {table} {restored} of {live} rows read back", restored == 0 && live > 0);

    // What each deploy proves about the backup, written where the deploy writes, since nothing else reads the hourly runs: each export's last run,
    // then every kept table compared with its copy and given what is missing from before its export began, then one restored from its Parquet into a table of its own and dropped. A failure is logged as an error so triage takes it.
    private static async Task<string> CheckBackupAsync(DataExplorerClient kusto, string storageAccount, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var parts = new List<string>();
        IReadOnlyList<ExportRun> runs = [];
        try
        {
            runs = ReadExportRuns(await kusto.ShowAsync(".show continuous-exports | project Name, LastRunResult, LastRunTime, IsDisabled, StartCursor", cancellationToken));
            var holdings = new Dictionary<string, TableHolding>();
            foreach (string table in HourlyTables)
            {
                var run = runs.FirstOrDefault(candidate => candidate.Name == ExternalTableName(table));
                if (run is null || !HasNeverRun(run))
                    continue;
                try
                {
                    holdings[table] = ReadHolding(await kusto.QueryAsync(HoldingQuery(table), cancellationToken));
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    log.Detail($"{table}'s rows could not be read, so its export is left waiting: {exception.Message}");
                }
            }

            var (line, failing) = DescribeExportRuns(runs, DateTimeOffset.UtcNow, holdings);
            parts.Add(line);
            if (failing.Count > 0)
            {
                var reasons = new List<string>();
                foreach (string table in failing)
                {
                    var run = runs.FirstOrDefault(candidate => candidate.Name == ExternalTableName(table));
                    string? failures = run is null ? null : await kusto.TryShowAsync(FailuresCommand(table), cancellationToken);
                    reasons.Add(DescribeFailure(table, run, failures, holdings.GetValueOrDefault(table)));
                }
                log.Error($"The backup is not running clean: {line} | {string.Join(" | ", reasons)}");
            }
            else
                log.Detail(line);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            parts.Add("Exports: unread");
            log.Error($"The exports' last runs could not be read: {exception.Message}");
        }

        parts.Add(await CompareCopiesAsync(kusto, storageAccount, runs, log, cancellationToken));

        try
        {
            await kusto.ExecuteAsync($"{RestoreDrillTable} restores from its export into {RestoreCheckTableName(RestoreDrillTable)}", RestoreCommand(RestoreDrillTable), cancellationToken);
            long restored = await CountRowsAsync(kusto, RestoreCheckTableName(RestoreDrillTable), cancellationToken);
            long live = await CountRowsAsync(kusto, RestoreDrillTable, cancellationToken);
            var (line, failed) = DescribeRestore(RestoreDrillTable, restored, live);
            parts.Add(line);
            if (failed)
                log.Error($"The backup restored nothing: {line}");
            else
                log.Detail(line);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            parts.Add("Restore drill: failed");
            log.Error($"The restore drill failed: {exception.Message}");
        }
        finally
        {
            try
            {
                await kusto.ExecuteAsync($"{RestoreCheckTableName(RestoreDrillTable)} is dropped", DropRestoreCommand(RestoreDrillTable), CancellationToken.None);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                log.Error($"The restore drill's table was left behind: {exception.Message}");
            }
        }

        return string.Join(" | ", parts);
    }

    // The hourly export takes only rows that came after it was made, so the ones before it are written once by hand, as Microsoft's page on it says.
    public static string AddToCopyCommand(string table) => $".export to table {ExternalTableName(table)}";

    // More rows than this are written as an operation that is followed, since a request waits a hundred seconds and is then given up on.
    public const long MostRowsAtOnce = 5000;

    private static Task FollowExportAsync(DataExplorerClient kusto, string description, string command, IDeployStepLog log, CancellationToken cancellationToken)
        => FollowDataExplorerOperation.RunAsync(kusto.ShowAsync, description, command.Replace(".export to table", ".export async to table", StringComparison.Ordinal), log.Detail, cancellationToken);

    private static async Task<string> CompareCopiesAsync(DataExplorerClient kusto, string storageAccount, IReadOnlyList<ExportRun> runs, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var gaps = new List<(string Table, BackupComparison.Gap? Gap)>();
        var unread = new List<string>();
        foreach (string table in ExportedTables)
        {
            try
            {
                if (!HourlyTables.Contains(table))
                {
                    if (await kusto.ReadExistingSchemaAsync(table, cancellationToken) is not { } schema)
                    {
                        gaps.Add((table, EveTables.MadeByImport.Contains(table) ? new BackupComparison.Gap(0, 0, 0, 0) : throw new InvalidOperationException($"{table} does not exist, so it cannot be copied.")));
                        continue;
                    }
                    gaps.Add((table, await WholeTableCopy.BringUpToDateAsync(kusto.QueryAsync, kusto.TryShowAsync,
                        (command, token) => kusto.ExecuteAsync($"{table}'s copy starts anew", command, token),
                        (command, token) => FollowExportAsync(kusto, $"{table} is copied whole", command, log, token),
                        table, schema, storageAccount, DateTimeOffset.UtcNow, cancellationToken)));
                    continue;
                }
                string? cursor = runs.FirstOrDefault(run => run.Name == ExternalTableName(table))?.StartCursor;
                gaps.Add((table, await BackupComparison.FillAsync(kusto, table, $"external_table('{ExternalTableName(table)}')",
                    (rows, query) => rows > MostRowsAtOnce
                        ? FollowExportAsync(kusto, $"{table}'s copy is given {rows} rows from before its export began", $"{AddToCopyCommand(table)} <| {query}", log, cancellationToken)
                        : kusto.ExecuteAsync($"{table}'s copy is given {rows} rows from before its export began", $"{AddToCopyCommand(table)} <| {query}", cancellationToken),
                    cursor, BackupComparison.SettledAfter, cancellationToken)));
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                gaps.Add((table, null));
                unread.Add($"{table}: {exception.Message}");
            }
        }

        var (line, failed) = BackupComparison.Describe(gaps);
        if (await kusto.TryShowAsync(".show tables | project TableName", cancellationToken) is { } shown
            && UnnamedTables(KustoTable.Read(shown).Select(row => row.Text("TableName") ?? "")) is { Count: > 0 } unnamed)
            line += $", not backed up {string.Join(", ", unnamed)}";
        if (failed)
            log.Error($"The backup is not whole: {string.Join(" | ", unread.Prepend(line))}");
        else
            log.Detail(line);
        return line;
    }

    private static async Task<long> CountRowsAsync(DataExplorerClient kusto, string table, CancellationToken cancellationToken)
        => long.Parse(KustoTable.Read(await kusto.QueryAsync($"{table} | count", cancellationToken)).First().Raw("Count"));

    // The managed private endpoint asks the storage account for a connection, and the account approves it here, so no one approves it by hand.
    private static async Task<int> ApprovePendingAsync(HttpClient http, DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string account = $"{DeployArm.BaseUri}/subscriptions/{context.SubscriptionId}/resourceGroups/{context.PermanentResourceGroupName}/providers/Microsoft.Storage/storageAccounts/{context.CallHandlerStorageName}";
        using var list = await http.GetAsync($"{account}/privateEndpointConnections?api-version={StorageApiVersion}", cancellationToken);
        string text = await list.Content.ReadAsStringAsync(cancellationToken);
        if (!list.IsSuccessStatusCode)
            throw new InvalidOperationException($"The storage account's private endpoint connections could not be read ({(int)list.StatusCode}): {text}");
        int approved = 0;
        foreach (string name in PendingExportConnections(text))
        {
            var approval = new { properties = new { privateLinkServiceConnectionState = new { status = "Approved", description = RequestMessage } } };
            using var put = await http.PutAsync($"{account}/privateEndpointConnections/{name}?api-version={StorageApiVersion}",
                new StringContent(JsonSerializer.Serialize(approval), Encoding.UTF8, "application/json"), cancellationToken);
            if (!put.IsSuccessStatusCode)
                throw new InvalidOperationException($"The connection {name} could not be approved ({(int)put.StatusCode}): {await put.Content.ReadAsStringAsync(cancellationToken)}");
            approved++;
        }

        return approved;
    }

    // The pending connections this step's endpoint asked for, known by the message it sends, so no other request is approved by it.
    public static IReadOnlyList<string> PendingExportConnections(string listJson)
    {
        using var document = JsonDocument.Parse(listJson);
        if (!document.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
            return [];
        return value.EnumerateArray()
            .Where(connection => connection.TryGetProperty("properties", out var properties)
                && properties.TryGetProperty("privateLinkServiceConnectionState", out var state)
                && state.TryGetProperty("status", out var status) && status.GetString() == "Pending"
                && state.TryGetProperty("description", out var description) && description.GetString() == RequestMessage)
            .Select(connection => connection.GetProperty("name").GetString() ?? "")
            .Where(name => name.Length > 0)
            .ToList();
    }
}
