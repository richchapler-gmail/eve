using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;


namespace maas.Deploy;

// Azure Data Explorer's reader on the Event Hub: the cluster's receiver grant and the data connection that lands every record in EventHubRecords.
// decision-records-reach-data-explorer-through-an-event-hub
public sealed class DeployDataExplorerEventHubConnection : IDeployStep
{
    public const string StepId = "data-explorer-event-hub-connection";
    public const string RecordsConnectionName = "eventhubrecords";

    // An instance sharing another's cluster names its connection for itself: Data Explorer refused the test database's "eventhubrecords" while the name was prod's.
    // platform-data-explorer-refuses-to-rewrite-a-matching-data-connection
    public static string DataConnectionName(DeployContext context)
        => context.SharesParents ? $"{context.PermanentPrefix}-{RecordsConnectionName}" : RecordsConnectionName;

    private const string TemplateResource = "eve.Deploy.azure-data-explorer-event-hub.json";
    private const string ClusterApiVersion = "2023-08-15";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployDataExplorerEventHubConnection(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => DataConnectionName(context);

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(120);

    private static string ClusterPath(DeployContext context)
        => $"{DeployArm.BaseUri}/subscriptions/{context.SubscriptionId}/resourceGroups/{context.ParentResourceGroupName}" +
           $"/providers/Microsoft.Kusto/clusters/{DeployAzureDataExplorer.ClusterName(context)}";

    private static string DataConnectionUri(DeployContext context)
        => $"{ClusterPath(context)}/databases/{DeployAzureDataExplorer.DatabaseName(context)}/dataConnections/{DataConnectionName(context)}?api-version={ClusterApiVersion}";

    public static Dictionary<string, string> TemplateParameters(DeployContext context) => new()
    {
        ["clusterName"] = DeployAzureDataExplorer.ClusterName(context),
        ["databaseName"] = DeployAzureDataExplorer.DatabaseName(context),
        ["dataConnectionName"] = DataConnectionName(context),
        ["location"] = context.Location,
        ["eventHubResourceId"] = DeployAzureEventHub.EventHubResourceId(context),
        ["consumerGroupName"] = DeployAzureEventHub.ConsumerGroupName,
        ["tableName"] = DataExplorerTables.RecordsTable,
        ["mappingRuleName"] = DataExplorerTables.RecordsMapping
    };

    // ---- what the destination holds ----------------------------------------------------------------

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
            var evidence = new List<string>();

            using var connection = await http.GetAsync(DataConnectionUri(context), cancellationToken);
            evidence.Add($"GET dataConnections/{DataConnectionName(context)} -> {(int)connection.StatusCode}");
            if (connection.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing(DataConnectionName(context)).Showing([.. evidence]);
            var differences = DataConnectionDifferences(await connection.Content.ReadAsStringAsync(cancellationToken), context);
            evidence.AddRange(differences.Count == 0 ? ["the data connection matches the template"] : differences);
            if (differences.Count > 0)
                return DeployStepPresence.Differs($"{DataConnectionName(context)}: {string.Join("; ", differences)}").Showing([.. evidence]);

            // Reported, not judged: a failure is a fact about a past record, and the row is about what is configured.
            var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken);
            var kusto = located is null ? null : new DataExplorerClient(located.Value.QueryUri, located.Value.DatabaseName, credential, DeployProbe.SilentLog);
            string? failures = kusto is null ? null : await kusto.TryShowAsync(".show ingestion failures | where FailedOn > ago(1d) | count", cancellationToken);
            evidence.Add($"ingestion failures in the last day: {(failures is null ? "unreadable" : DataExplorerTables.ReadCell(failures, "Count"))}");

            return DeployStepPresence.Exists($"{DataConnectionName(context)} reads {DeployAzureEventHub.RecordsHub(context)} into {DataExplorerTables.RecordsTable}").Showing([.. evidence]);
        });

    public static IReadOnlyList<string> DataConnectionDifferences(string body, DeployContext context)
    {
        using var document = JsonDocument.Parse(body);
        var properties = document.RootElement.TryGetProperty("properties", out var p) ? p : default;
        var expected = new Dictionary<string, string>
        {
            ["eventHubResourceId"] = DeployAzureEventHub.EventHubResourceId(context),
            ["consumerGroup"] = DeployAzureEventHub.ConsumerGroupName,
            ["tableName"] = DataExplorerTables.RecordsTable,
            ["mappingRuleName"] = DataExplorerTables.RecordsMapping,
            ["dataFormat"] = "MULTIJSON",
            ["managedIdentityResourceId"] = $"/subscriptions/{context.SubscriptionId}/resourceGroups/{context.ParentResourceGroupName}/providers/Microsoft.Kusto/clusters/{DeployAzureDataExplorer.ClusterName(context)}"
        };

        return expected
            .Select(pair => (pair.Key, pair.Value, Observed: properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(pair.Key, out var found) ? found.GetString() : null))
            .Where(item => !string.Equals(item.Value, item.Observed, StringComparison.OrdinalIgnoreCase))
            .Select(item => $"{item.Key} is {item.Observed ?? "absent"}, expected {item.Value}")
            .ToArray();
    }

    // Empty when the connection already matches; otherwise what the read found.
    private static async Task<string> WhyWrittenAsync(System.Net.Http.HttpResponseMessage existing, DeployContext context, CancellationToken cancellationToken)
    {
        string body = await existing.Content.ReadAsStringAsync(cancellationToken);
        if (!existing.IsSuccessStatusCode)
            return $"GET dataConnections/{DataConnectionName(context)} answered {(int)existing.StatusCode}{(existing.StatusCode == HttpStatusCode.NotFound ? "" : ": " + (body.Length > 300 ? body[..300] : body))}";
        var differences = DataConnectionDifferences(body, context);
        return differences.Count == 0 ? "" : string.Join("; ", differences);
    }

    // ---- creating -----------------------------------------------------------------------------------

    private static Task WriteAsync(System.Net.Http.HttpClient http, DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
        => ArmTemplateDeployment.DeployUnderParentsAsync(http, context, $"{DeployAzureDataExplorer.ClusterName(context)}-{DataConnectionName(context)}",
            ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(TemplateResource), TemplateParameters(context)), TimeSpan.FromMinutes(15), log, cancellationToken);

    // A connection reads as the cluster's own identity, which may read every hub, so whoever writes one could point a copy at the live eve's words:
    // this instance writes its copies'. decision-main-makes-every-copys-data-connection
    // A copy that is not whole yet holds up nothing here; its own try fails and says so.
    private static async Task WriteForCopyAsync(System.Net.Http.HttpClient http, DeployContext copy, IDeployStepLog log, CancellationToken cancellationToken)
    {
        try
        {
            using var database = await http.GetAsync($"{ClusterPath(copy)}/databases/{DeployAzureDataExplorer.DatabaseName(copy)}?api-version={ClusterApiVersion}", cancellationToken);
            if (database.StatusCode == HttpStatusCode.NotFound)
            {
                log.Detail($"{DeployAzureDataExplorer.DatabaseName(copy)} is not made yet, so it gets no data connection");
                return;
            }
            using var existing = await http.GetAsync(DataConnectionUri(copy), cancellationToken);
            string reason = await WhyWrittenAsync(existing, copy, cancellationToken);
            if (reason.Length == 0)
                return;
            log.Step($"{DataConnectionName(copy)} is written because {reason}");
            await WriteAsync(http, copy, log, cancellationToken);
            log.Success($"{DataConnectionName(copy)} reads {DeployAzureEventHub.RecordsHub(copy)} into {DataExplorerTables.RecordsTable}");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            log.Error($"{DataConnectionName(copy)} was not written, which holds up that copy alone: {FailureChain.Describe(ex)}");
        }
    }

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
            foreach (var copy in context.TestCopyContexts())
                await WriteForCopyAsync(http, copy, log, cancellationToken);

            // A connection that already matches is not written again: Data Explorer refuses a second PUT of the test database's connection by name.
            // platform-data-explorer-refuses-to-rewrite-a-matching-data-connection
            using (var existing = await http.GetAsync(DataConnectionUri(context), cancellationToken))
            {
                string reason = await WhyWrittenAsync(existing, context, cancellationToken);
                if (reason.Length == 0)
                {
                    string matched = $"{DataConnectionName(context)} already reads {DeployAzureEventHub.RecordsHub(context)} into {DataExplorerTables.RecordsTable}; not written again";
                    log.Success(matched);
                    return DeployStepResult.SkippedAsAlreadyMatched(matched);
                }
                // A copy without one keeps nothing it is told, so that fails; one that only differs waits for main, or the change that alters it could never pass.
                if (context.SharesParents)
                {
                    string left = $"{DataConnectionName(context)} is main's deploy to write, never a copy's: {reason}";
                    if (existing.IsSuccessStatusCode)
                    {
                        log.Detail(left);
                        return DeployStepResult.Skipped(left);
                    }
                    log.Error(left);
                    return DeployStepResult.Failed(left);
                }
                // Said before the write, so a refused write still shows what the read found.
                log.Step($"{DataConnectionName(context)} is written because {reason}");
            }

            await WriteAsync(http, context, log, cancellationToken);

            string summary = $"{DataConnectionName(context)} reads {DeployAzureEventHub.RecordsHub(context)} into {DataExplorerTables.RecordsTable}";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string>
            {
                ["Name"] = DataConnectionName(context),
                ["Table"] = DataExplorerTables.RecordsTable,
                ["Consumer group"] = DeployAzureEventHub.ConsumerGroupName
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{DataConnectionName(context)} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{DataConnectionName(context)} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
