using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.ResourceManager;


namespace maas.Deploy;

// The factory the cost capture and the trial pipeline run in, with its own identity and the Azure Data Explorer linked service and dataset its pipelines read and write through.
// Its own row, with the pipelines after the code and the roles they call with: eve-documentation/DECISIONS.md#decision-the-data-factory-pipelines-come-after-the-code-and-the-roles-they-call-with.
public sealed class DeployAzureDataFactory : IDeployStep
{
    public const string StepId = "azure-data-factory";

    public const string TemplateResource = "eve.Deploy.azure-data-factory.json";

    // What the linked service reports when it names no service principal and no user-assigned credential.
    public const string SystemAssignedIdentityCredential = "system-assigned identity";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployAzureDataFactory(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public DeployTarget Target => DeployTarget.Permanent;

    public string? PriorStateRead => "the factory, its identity, and the Azure Data Explorer linked service and dataset inside it";

    public string? DeployResultKey => "dataFactoryName";

    public string? ExpectedName(DeployContext context) => context.DataFactoryName;

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public static string LinkedServiceName(DeployContext context) => $"{context.PermanentPrefix}linkedservice_dataexplorer";

    public static string DatasetName(DeployContext context) => $"{context.PermanentPrefix}dataset_dataexplorer";

    public static string LinkedServiceUri(string factoryId, string name)
        => $"{DeployArm.BaseUri}{factoryId}/linkedservices/{name}?api-version={DeployDataFactoryPipelines.ApiVersion}";

    public static string DatasetUri(string factoryId, string name)
        => $"{DeployArm.BaseUri}{factoryId}/datasets/{name}?api-version={DeployDataFactoryPipelines.ApiVersion}";

    // The parameters every deployment of the template sends; a pipeline row adds its own definition, and an absent one is not deployed.
    public static Dictionary<string, JsonNode?> TemplateParameters(DeployContext context, string queryUri, string databaseName) => new()
    {
        ["factoryName"] = context.DataFactoryName,
        ["location"] = context.Location,
        ["linkedServiceName"] = LinkedServiceName(context),
        ["datasetName"] = DatasetName(context),
        ["dataExplorerEndpoint"] = queryUri,
        ["dataExplorerDatabase"] = databaseName,
        ["costsPipelineName"] = DeployDataFactoryCostsPipeline.PipelineName(context),
        ["costsTriggerName"] = DeployDataFactoryCostsPipeline.TriggerName(context),
        ["foldPipelineName"] = DeployDataFactoryFoldPipeline.PipelineName(context),
        ["foldTriggerName"] = DeployDataFactoryFoldPipeline.TriggerName(context),
        ["trialPipelineName"] = DeployDataFactoryTrialPipeline.PipelineName(context)
    };

    // ---- what the destination holds -----------------------------------------------------------------

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);

            string factoryId = DeployDataFactoryPipelines.FactoryId(context);
            string? factory = await DeployDataFactoryPipelines.ReadAsync(http, $"{DeployArm.BaseUri}{factoryId}?api-version={DeployDataFactoryPipelines.ApiVersion}", cancellationToken);

            if (factory is null)
                return DeployStepPresence.Missing(context.DataFactoryName)
                    .Showing($"GET factories/{context.DataFactoryName} -> 404", "deploy this step to create the factory the pipelines run in");

            string? linkedService = await DeployDataFactoryPipelines.ReadAsync(http, LinkedServiceUri(factoryId, LinkedServiceName(context)), cancellationToken);
            string? dataset = await DeployDataFactoryPipelines.ReadAsync(http, DatasetUri(factoryId, DatasetName(context)), cancellationToken);

            var settings = DeployManifest.SettingsFor(StepId, context);
            var observed = Observe(factory, linkedService, dataset, settings);
            var verdict = PermanentResourceCheck.Evaluate(observed, settings);

            var faults = new List<string>();

            if (verdict.Outcome != PermanentResourceOutcome.PresentAndCorrect)
                faults.Add(verdict.Describe());

            // The address and database are this deployment's cluster, which no manifest token can name.
            var located = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken);

            if (located is { } cluster && linkedService is not null)
                faults.AddRange(EndpointDifferences(linkedService, cluster.QueryUri, cluster.DatabaseName));

            string[] evidence = new[]
                {
                    $"GET factories/{context.DataFactoryName} -> 200, principalId {DataFactoryIdentity.PrincipalIdIn(factory) ?? "absent"}",
                    $"GET linkedservices/{LinkedServiceName(context)} -> {(linkedService is null ? "404" : "200")}",
                    $"GET datasets/{DatasetName(context)} -> {(dataset is null ? "404" : "200")}",
                    $"loaded {LogDetail.Plural(settings.Count, "manifest setting")} for {StepId}"
                }
                .Concat(PermanentResourceCheck.Explain(observed, settings))
                .ToArray();

            return (faults.Count == 0
                ? DeployStepPresence.Exists(context.DataFactoryName)
                : DeployStepPresence.Differs($"{context.DataFactoryName} - {string.Join("; ", faults)}")).Showing(evidence);
        });

    // The factory's own paths read off its body, and the linked service's and dataset's under their own prefixes; an absent item reads as unset.
    public static Dictionary<string, string?> Observe(string factoryBody, string? linkedServiceBody, string? datasetBody, IReadOnlyList<PermanentSetting> settings)
    {
        var observed = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        using (var factory = JsonDocument.Parse(factoryBody))
        {
            foreach (var setting in settings.Where(setting => !setting.Path.StartsWith("linkedService.", StringComparison.Ordinal) && !setting.Path.StartsWith("dataset.", StringComparison.Ordinal)))
                observed[setting.Path] = PermanentResourceCheck.ReadPath(factory.RootElement, setting.Path, setting.Kind == PermanentSettingKind.Guard ? setting.Expected : null);
        }

        // ARM may report the region by display name; the manifest declares the short name.
        if (observed.TryGetValue("location", out var location) && location is not null)
            observed["location"] = location.Replace(" ", string.Empty).ToLowerInvariant();

        observed["linkedService.type"] = Read(linkedServiceBody, "properties.type");
        observed["linkedService.credential"] = linkedServiceBody is null ? null : CredentialOf(linkedServiceBody);
        observed["dataset.type"] = Read(datasetBody, "properties.type");
        observed["dataset.linkedService"] = Read(datasetBody, "properties.linkedServiceName.referenceName");

        return observed;
    }

    // How the linked service signs in: a service principal or a named credential when either is set, the factory's own identity otherwise.
    public static string CredentialOf(string linkedServiceBody)
    {
        using var document = JsonDocument.Parse(linkedServiceBody);

        if (PermanentResourceCheck.ReadPath(document.RootElement, "properties.typeProperties.servicePrincipalId") is { Length: > 0 })
            return "service principal";

        if (PermanentResourceCheck.ReadPath(document.RootElement, "properties.typeProperties.credential.referenceName") is { Length: > 0 })
            return "user-assigned identity";

        return SystemAssignedIdentityCredential;
    }

    public static IReadOnlyList<string> EndpointDifferences(string linkedServiceBody, string queryUri, string databaseName)
    {
        var differences = new List<string>();
        string? endpoint = Read(linkedServiceBody, "properties.typeProperties.endpoint");
        string? database = Read(linkedServiceBody, "properties.typeProperties.database");

        if (!string.Equals(endpoint?.Trim().TrimEnd('/'), queryUri.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            differences.Add($"the linked service's endpoint is {endpoint ?? "unset"}, expected {queryUri}");

        if (!string.Equals(database?.Trim(), databaseName, StringComparison.Ordinal))
            differences.Add($"the linked service's database is {database ?? "unset"}, expected {databaseName}");

        return differences;
    }

    private static string? Read(string? body, string path)
    {
        if (body is null)
            return null;

        using var document = JsonDocument.Parse(body);
        return PermanentResourceCheck.ReadPath(document.RootElement, path);
    }

    // ---- creating -----------------------------------------------------------------------------------

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        string name = context.DataFactoryName;

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var subscription = await new ArmClient(credential, context.SubscriptionId).GetDefaultSubscriptionAsync(cancellationToken);

            await DeployResourceProvider.EnsureRegisteredAsync(subscription, DeployResourceProvider.DataFactory, log, cancellationToken);

            var (queryUri, databaseName) = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken)
                ?? throw new InvalidOperationException(
                    $"The Azure Data Explorer cluster {DeployAzureDataExplorer.ClusterName(context)} does not exist, so the linked service has no database to reach. Run the Azure Data Explorer step first.");

            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);

            var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(TemplateResource), TemplateParameters(context, queryUri, databaseName));
            await ArmTemplateDeployment.DeployAsync(http, context, $"{name}-factory", body, TimeSpan.FromMinutes(15), log, cancellationToken);

            log.Step($"Reading {name}'s identity");
            var identity = await DataFactoryIdentity.ReadAsync(credential, context, cancellationToken, directoryAttempts: 6);
            log.Detail(identity.Detail);

            if (identity.State != DataFactoryIdentity.State.Held)
            {
                string unread =
                    $"{name} was deployed and its identity could not be read in full ({identity.Detail}), so the Data Factory Role Assignment rows have nothing to grant " +
                    "and the Call Handler cannot admit it. Run this step again in a minute.";

                log.Error(unread);
                return DeployStepResult.Failed(unread, Outputs(context, identity));
            }

            var verified = await VerifyAsync(http, context, queryUri, databaseName, cancellationToken);

            foreach (string line in verified)
                log.Detail(line);

            log.Success($"Data Factory ready: {name}");
            return DeployStepResult.Ok(name, Outputs(context, identity));
        }
        catch (OperationCanceledException)
        {
            log.Error($"{name} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex)
        {
            log.Error($"{name} failed: {ex.Message}");
            return DeployStepResult.Failed(ex.Message);
        }
    }

    private static async Task<IReadOnlyList<string>> VerifyAsync(
        System.Net.Http.HttpClient http,
        DeployContext context,
        string queryUri,
        string databaseName,
        CancellationToken cancellationToken)
    {
        string factoryId = DeployDataFactoryPipelines.FactoryId(context);

        string factory = await DeployDataFactoryPipelines.ReadAsync(http, $"{DeployArm.BaseUri}{factoryId}?api-version={DeployDataFactoryPipelines.ApiVersion}", cancellationToken)
            ?? throw new InvalidOperationException($"The template deployed and {context.DataFactoryName} reads back absent.");

        string? linkedService = await DeployDataFactoryPipelines.ReadAsync(http, LinkedServiceUri(factoryId, LinkedServiceName(context)), cancellationToken);
        string? dataset = await DeployDataFactoryPipelines.ReadAsync(http, DatasetUri(factoryId, DatasetName(context)), cancellationToken);

        var settings = DeployManifest.SettingsFor(StepId, context);
        var observed = Observe(factory, linkedService, dataset, settings);
        var verdict = PermanentResourceCheck.Evaluate(observed, settings);
        var explained = PermanentResourceCheck.Explain(observed, settings);

        var faults = new List<string>();

        if (verdict.Outcome != PermanentResourceOutcome.PresentAndCorrect)
            faults.Add(verdict.Describe());

        if (linkedService is not null)
            faults.AddRange(EndpointDifferences(linkedService, queryUri, databaseName));

        if (faults.Count > 0)
            throw new InvalidOperationException(
                $"The factory was written but does not verify: {string.Join("; ", faults)}. {string.Join("; ", explained)}");

        return explained;
    }

    private static Dictionary<string, string> Outputs(DeployContext context, DataFactoryIdentity.Read identity) => new()
    {
        ["Name"] = context.DataFactoryName,
        ["Principal"] = identity.PrincipalId ?? "unread",
        ["Application ID"] = identity.ApplicationId ?? "unread",
        ["Linked service"] = LinkedServiceName(context),
        ["Dataset"] = DatasetName(context),
        ["ID"] = DeployDataFactoryPipelines.FactoryId(context)
    };
}
