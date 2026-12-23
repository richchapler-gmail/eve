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

// The Event Hub every channel sends its transcript and log records to.
// eve-documentation/DECISIONS.md#decision-records-reach-data-explorer-through-an-event-hub
public sealed class DeployAzureEventHub : IDeployStep
{
    public const string StepId = "azure-event-hub";
    public const string EventHubName = maas.Data.SendEvent.RecordsHubName;
    public const string ConsumerGroupName = "dataexplorer";
    public const string EmbedTurnConsumerGroupName = maas.Data.SendEvent.EmbedTurnConsumerGroup;
    public const string LexiconJobsHubName = maas.Data.SendEvent.LexiconJobsHubName;
    public const string BenchmarkJobsHubName = maas.Data.SendEvent.BenchmarkJobsHubName;

    public const string NamespaceTemplate = "eve.Deploy.azure-event-hub-namespace.json";
    public const string HubTemplate = "eve.Deploy.azure-event-hub.json";
    public const string ConsumerGroupTemplate = "eve.Deploy.azure-event-hub-consumer-group.json";
    private const string ApiVersion = "2024-01-01";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployAzureEventHub(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public string? DeployResultKey => "eventHubNamespace";

    public string? ExpectedName(DeployContext context) => NamespaceName(context);

    public static string NamespaceName(DeployContext context) => $"{context.ParentPrefix}{AzureResourceCodes.EventHubsNamespace}";

    public static string FullyQualifiedNamespace(DeployContext context) => $"{NamespaceName(context)}.servicebus.windows.net";

    public static string NamespaceResourceId(DeployContext context) => DeployManifest.ArmIdFor(StepId, context);

    public static string EventHubResourceId(DeployContext context) => $"{NamespaceResourceId(context)}/eventhubs/{RecordsHub(context)}";

    // Each hub's name in this instance: prod's as declared, a sharing instance's with its own prefix before it, so it never reads or writes prod's.
    public static string RecordsHub(DeployContext context) => maas.Data.SendEvent.HubIn(EventHubName, Sharing(context));
    public static string LexiconJobsHub(DeployContext context) => maas.Data.SendEvent.HubIn(LexiconJobsHubName, Sharing(context));
    public static string BenchmarkJobsHub(DeployContext context) => maas.Data.SendEvent.HubIn(BenchmarkJobsHubName, Sharing(context));
    private static string? Sharing(DeployContext context) => context.SharesParents ? context.PermanentPrefix : null;

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
            var evidence = new List<string>();
            string namespaceUri = $"{DeployArm.BaseUri}{NamespaceResourceId(context)}?api-version={ApiVersion}";
            using var response = await http.GetAsync(namespaceUri, cancellationToken);
            evidence.Add($"GET {namespaceUri} -> {(int)response.StatusCode}");
            if (response.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing(NamespaceName(context)).Showing([.. evidence]);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                return DeployStepPresence.Unknown($"{NamespaceName(context)} could not be read: {(int)response.StatusCode}").Showing([.. evidence]);

            var settings = DeployManifest.SettingsFor(StepId, context);
            var observed = DeployAzureDataExplorer.ObserveCluster(body, settings);
            var verdict = PermanentResourceCheck.Evaluate(observed, settings);
            evidence.AddRange(PermanentResourceCheck.Explain(observed, settings));
            if (verdict.Outcome != PermanentResourceOutcome.PresentAndCorrect)
                return DeployStepPresence.Differs($"{NamespaceName(context)}: {verdict.Describe()}").Showing([.. evidence]);

            // The hub and the consumer group, compared with what the template declares for them.
            foreach (var (type, path) in new[]
            {
                ("Microsoft.EventHub/namespaces/eventhubs", $"/eventhubs/{RecordsHub(context)}"),
                ("Microsoft.EventHub/namespaces/eventhubs/consumergroups", $"/eventhubs/{RecordsHub(context)}/consumergroups/{ConsumerGroupName}"),
                ("Microsoft.EventHub/namespaces/eventhubs/consumergroups", $"/eventhubs/{RecordsHub(context)}/consumergroups/{EmbedTurnConsumerGroupName}"),
                ("Microsoft.EventHub/namespaces/eventhubs", $"/eventhubs/{LexiconJobsHub(context)}"),
                ("Microsoft.EventHub/namespaces/eventhubs", $"/eventhubs/{BenchmarkJobsHub(context)}")
            })
            {
                using var child = await http.GetAsync($"{DeployArm.BaseUri}{NamespaceResourceId(context)}{path}?api-version={ApiVersion}", cancellationToken);
                evidence.Add($"GET {path} -> {(int)child.StatusCode}");
                if (child.StatusCode == HttpStatusCode.NotFound)
                    return DeployStepPresence.Missing($"{NamespaceName(context)}{path}").Showing([.. evidence]);
                string template = ArmTemplateDeployment.ReadEmbedded(type.EndsWith("/consumergroups", StringComparison.Ordinal) ? ConsumerGroupTemplate : HubTemplate);
                var differences = TemplateDifferences(template, type, await child.Content.ReadAsStringAsync(cancellationToken));
                evidence.AddRange(differences.Count == 0 ? [$"{path} matches the template"] : differences);
                if (differences.Count > 0)
                    return DeployStepPresence.Differs($"{path}: {string.Join("; ", differences)}").Showing([.. evidence]);
            }

            return DeployStepPresence.Exists($"{FullyQualifiedNamespace(context)}/{RecordsHub(context)}, consumer groups {ConsumerGroupName} and {EmbedTurnConsumerGroupName}, {LexiconJobsHub(context)} and {BenchmarkJobsHub(context)}").Showing([.. evidence]);
        });

    // Each property the template declares for a resource type that the live resource does not carry, named with both values.
    public static IReadOnlyList<string> TemplateDifferences(string template, string type, string liveBody)
    {
        using var templateDocument = JsonDocument.Parse(template);
        var declared = templateDocument.RootElement.GetProperty("resources").EnumerateArray()
            .First(resource => resource.GetProperty("type").GetString() == type)
            .GetProperty("properties");

        using var liveDocument = JsonDocument.Parse(liveBody);
        var live = liveDocument.RootElement.TryGetProperty("properties", out var properties) ? properties : default;

        return declared.EnumerateObject()
            .Select(property => (property.Name, Expected: property.Value.ToString(),
                Observed: live.ValueKind == JsonValueKind.Object && live.TryGetProperty(property.Name, out var found) ? found.ToString() : null))
            .Where(pair => !string.Equals(pair.Expected, pair.Observed, StringComparison.OrdinalIgnoreCase))
            .Select(pair => $"{pair.Name} is {pair.Observed ?? "absent"}, expected {pair.Expected}")
            .ToArray();
    }

    // Each resource its own template and deployment, in the order each needs the one before: the namespace, its three hubs, then the
    // records hub's two consumer groups. eve-documentation/DECISIONS.md#decision-infrastructure-is-bicep-one-file-per-resource
    public static IReadOnlyList<(string Template, string DeploymentName, Dictionary<string, string> Parameters)> Deployments(DeployContext context)
    {
        string ns = NamespaceName(context);
        var deployments = new List<(string, string, Dictionary<string, string>)>
        {
            (NamespaceTemplate, ns, new() { ["namespaceName"] = ns, ["location"] = context.Location })
        };
        foreach (string hub in new[] { RecordsHub(context), LexiconJobsHub(context), BenchmarkJobsHub(context) })
            deployments.Add((HubTemplate, $"{ns}-{hub}", new() { ["namespaceName"] = ns, ["eventHubName"] = hub }));
        foreach (string group in new[] { ConsumerGroupName, EmbedTurnConsumerGroupName })
            deployments.Add((ConsumerGroupTemplate, $"{ns}-{RecordsHub(context)}-{group}", new() { ["namespaceName"] = ns, ["eventHubName"] = RecordsHub(context), ["consumerGroupName"] = group }));
        return deployments;
    }

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);

            // A shared namespace is prod's; a test instance writes only its own hubs and consumer groups under it.
            foreach (var (template, deploymentName, parameters) in Deployments(context).Where(deployment => !context.SharesParents || deployment.Template != NamespaceTemplate))
            {
                var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(template), parameters);
                await ArmTemplateDeployment.DeployUnderParentsAsync(http, context, deploymentName, body, TimeSpan.FromMinutes(15), log, cancellationToken);
            }

            string summary = $"{FullyQualifiedNamespace(context)}/{RecordsHub(context)} is ready";
            log.Success(summary);
            return DeployStepResult.Ok(summary, Outputs(context));
        }
        catch (OperationCanceledException)
        {
            log.Error($"{NamespaceName(context)} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{NamespaceName(context)} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    private static Dictionary<string, string> Outputs(DeployContext context) => new()
    {
        ["Name"] = NamespaceName(context),
        ["Namespace"] = FullyQualifiedNamespace(context),
        ["Event hub"] = RecordsHub(context),
        ["Consumer groups"] = $"{ConsumerGroupName}, {EmbedTurnConsumerGroupName}"
    };
}
