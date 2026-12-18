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

namespace maas.Deploy;

// Version zero of protecting Data Explorer: each kept table's rows exported every hour as Parquet into a private container of the storage
// account, as the cluster's own identity, reaching the account through a managed private endpoint of its own since tenant policy keeps the
// account closed to public networks. eve-documentation/DECISIONS.md#decision-data-explorer-is-exported-to-private-storage-every-hour
public sealed class DeployDataExplorerExport : IDeployStep
{
    public const string StepId = "data-explorer-export";
    public const string ContainerName = "export";
    public const string ManagedPrivateEndpointName = "storage-blob";
    public const string RequestMessage = "maas data explorer export";
    public const int DeleteRetentionDays = 14;
    public const string ExportInterval = "1h";

    // What a person or eve wrote and a purge keeps, the tables a loss would cost most.
    public static IReadOnlyList<string> ExportedTables { get; } =
        [EveTables.QueueItems, EveTables.Journal, EveTables.Transcripts, EveTables.Evaluations, EveTables.Runs, EveTables.Instructions,
         EveTables.AssistantNames, EveTables.ContestedQuestions, EveTables.ExcludedWords, EveTables.Rates, EveTables.Thumbs];

    private const string StorageApiVersion = "2023-05-01";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployDataExplorerExport(Func<string, TokenCredential> credentialFactory) => _credentialFactory = credentialFactory;

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => ContainerName;

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(120);

    // Each resource its own template and deployment, in order: the cluster's private endpoint, the blob service's soft delete, then the
    // container. eve-documentation/DECISIONS.md#decision-infrastructure-is-bicep-one-file-per-resource
    public static IReadOnlyList<(string Template, string DeploymentName, Dictionary<string, System.Text.Json.Nodes.JsonNode?> Parameters)> Deployments(DeployContext context)
    {
        string cluster = DeployAzureDataExplorer.ClusterName(context);
        static System.Text.Json.Nodes.JsonNode? Value<T>(T value) => System.Text.Json.Nodes.JsonValue.Create(value);
        return
        [
            ("eve.Deploy.azure-data-explorer-private-endpoint.json", $"{cluster}-export", new()
            {
                ["clusterName"] = Value(cluster),
                ["storageAccountName"] = Value(context.CallHandlerStorageName),
                ["managedPrivateEndpointName"] = Value(ManagedPrivateEndpointName),
                ["requestMessage"] = Value(RequestMessage)
            }),
            ("eve.Deploy.azure-storage-blob-service.json", $"{context.CallHandlerStorageName}-blob-service", new()
            {
                ["storageAccountName"] = Value(context.CallHandlerStorageName),
                ["deleteRetentionDays"] = Value(DeleteRetentionDays)
            }),
            ("eve.Deploy.azure-storage-container.json", $"{context.CallHandlerStorageName}-{ContainerName}", new()
            {
                ["storageAccountName"] = Value(context.CallHandlerStorageName),
                ["containerName"] = Value(ContainerName)
            })
        ];
    }

    public static string ExternalTableName(string table) => "Export" + table;

    // The cluster's own identity may write external tables and run continuous exports in this database.
    public static string ManagedIdentityPolicyCommand(string database)
        => $".alter-merge database ['{database}'] policy managed_identity \"[{{'ObjectId':'system','AllowedUsages':'ExternalTable, AutomatedFlows'}}]\"";

    // A table's Parquet copy in the export container, under a folder of its own, reached as the cluster's identity, and the job that fills it;
    // the job names no identity of its own, since the external table's connection already writes as the cluster: one that did was refused (520).
    public static IReadOnlyList<string> ExportCommands(string table, string schema, string storageAccount)
    {
        string external = ExternalTableName(table);
        string uri = $"https://{storageAccount}.blob.core.windows.net/{ContainerName}/{table};managed_identity=system";
        return
        [
            $".create-or-alter external table {external} ({schema}) kind=storage dataformat=parquet (h@'{uri}')",
            $".create-or-alter continuous-export {external} over ({table}) to table {external} with (intervalBetweenRuns={ExportInterval}) <| {table}"
        ];
    }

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
            var missing = ExportedTables.Select(ExternalTableName).Where(name => exports is null || !exports.Contains($"\"{name}\"", StringComparison.Ordinal)).ToList();
            return missing.Count == 0
                ? DeployStepPresence.Exists($"{ExportedTables.Count} tables export every {ExportInterval} to {ContainerName}")
                : DeployStepPresence.Missing(string.Join(", ", missing));
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        if (context.SharesParents)
            return DeployStepResult.Ok("a test instance exports nothing", new Dictionary<string, string>());
        try
        {
            if (string.IsNullOrWhiteSpace(context.CallHandlerStorageName))
                return DeployStepResult.Failed("No storage account is declared, so there is nowhere to export to.");
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);

            foreach (var (template, deploymentName, parameters) in Deployments(context))
            {
                var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(template), parameters);
                await ArmTemplateDeployment.DeployAsync(http, context, deploymentName, body, TimeSpan.FromMinutes(20), log, cancellationToken);
            }

            int approved = await ApprovePendingAsync(http, context, log, cancellationToken);
            log.Detail(approved == 0 ? "the managed private endpoint was already approved" : $"approved {approved} managed private endpoint connection on the storage account");

            var found = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken)
                ?? throw new InvalidOperationException("The Data Explorer database could not be found.");
            var kusto = new DataExplorerClient(found.QueryUri, found.DatabaseName, credential, DeployProbe.SilentLog);
            await kusto.ExecuteAsync("the cluster's identity may export", ManagedIdentityPolicyCommand(found.DatabaseName), cancellationToken);
            foreach (string table in ExportedTables)
            {
                string schema = await kusto.ReadExistingSchemaAsync(table, cancellationToken)
                    ?? throw new InvalidOperationException($"{table} does not exist, so it cannot be exported.");
                foreach (string command in ExportCommands(table, schema, context.CallHandlerStorageName))
                    await kusto.ExecuteAsync($"{table} exports every {ExportInterval}", command, cancellationToken);
            }

            string summary = $"{ExportedTables.Count} tables export every {ExportInterval} as Parquet to {context.CallHandlerStorageName}/{ContainerName}, as the cluster's identity, through its managed private endpoint";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string> { ["Container"] = ContainerName, ["Tables"] = string.Join(", ", ExportedTables) });
        }
        catch (OperationCanceledException)
        {
            log.Error("The export was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex)
        {
            log.Error($"The export failed: {ex.Message}");
            return DeployStepResult.Failed(ex.Message);
        }
    }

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
