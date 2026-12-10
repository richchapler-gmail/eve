using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;


namespace maas.Deploy;

// Composes the discovered section of the deployment state file: what a deployment actually produced, not what it set out to produce.
// A succeeded step writes its value, a failed one is omitted, and one that did not run carries the previous value forward: eve-documentation/DECISIONS.md#decision-one-key-one-home-in-the-deploy-state-file.
public static class DeployResultFile
{
    public static JsonObject Compose(
        DeployContext context,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> stepOutputs,
        IEnumerable<string> modelDeploymentNames,
        IReadOnlyCollection<string> failedStepIds,
        JsonObject previouslyDiscovered)
    {
        // A step appears in stepOutputs only when it succeeded, so presence is the test for whether
        // its resource exists.
        bool Deployed(string stepId) => stepOutputs.ContainsKey(stepId);

        bool Attempted(string stepId)
            => Deployed(stepId) || failedStepIds.Any(id => string.Equals(id, stepId, StringComparison.OrdinalIgnoreCase));

        JsonNode? Carried(string key)
            => previouslyDiscovered.TryGetPropertyValue(key, out var value) ? value?.DeepClone() : null;

        // The three-way rule, in one place so no key can implement it differently.
        JsonNode? Resolve(string stepId, string key, Func<string?> produced)
        {
            if (Deployed(stepId))
                return produced() is { } value && !string.IsNullOrWhiteSpace(value) ? JsonValue.Create(value) : null;

            return Attempted(stepId) ? null : Carried(key);
        }

        JsonNode? Name(string stepId, string key, string name) => Resolve(stepId, key, () => name);

        JsonNode? Output(string stepId, string key, string outputName)
            => Resolve(stepId, key, () => stepOutputs.TryGetValue(stepId, out var outputs) && outputs.TryGetValue(outputName, out string? value)
                ? value
                : null);

        var models = new JsonArray();
        foreach (string name in modelDeploymentNames.Where(name => !string.IsNullOrWhiteSpace(name)))
        {
            // Only the models that actually deployed. The step id convention is set by
            // DeployMicrosoftFoundryModel.
            if (!Deployed($"{DeployMicrosoftFoundryModel.StepIdPrefix}{name.ToLowerInvariant()}"))
                continue;

            // JsonValue.Create rather than Add(string): the generic overload produces a customized
            // value that needs a TypeInfoResolver to serialize, and throws at write time without one.
            models.Add(JsonValue.Create(name));
        }

        return new JsonObject
        {
            // True of the attempt regardless of which steps succeeded, so it is stated flat; the subscription and tenant are declared, not found out by a run.
            ["location"] = context.Location,

            ["resourceGroupName"] = Name("azure-permanent-resource-group", "resourceGroupName", context.PermanentResourceGroupName),

            ["foundryAccountName"] = Name("microsoft-foundry", "foundryAccountName", context.FoundryAccountName),
            ["foundryAccountId"] = Output("microsoft-foundry", "foundryAccountId", "ID"),
            ["foundryProjectName"] = Name("microsoft-foundry-project", "foundryProjectName", context.FoundryProjectName),
            ["foundryProjectId"] = Output("microsoft-foundry-project", "foundryProjectId", "ID"),

            // Models are all-or-nothing for the run, and an empty array from a run that attempted none would erase a real list, so it carries forward.
            ["foundryModelDeployments"] = models.Count > 0 ? models : Carried("foundryModelDeployments") ?? models,

            // Eve's Kusto database and the Event Hub that feeds it.
            ["dataExplorerName"] = Name(DeployAzureDataExplorer.StepId, "dataExplorerName", DeployAzureDataExplorer.ClusterName(context)),
            ["dataExplorerQueryUri"] = Output(DeployAzureDataExplorer.StepId, "dataExplorerQueryUri", "Query URI"),
            ["dataExplorerDatabase"] = Output(DeployAzureDataExplorer.StepId, "dataExplorerDatabase", "Database"),
            ["eventHubNamespace"] = Output(DeployAzureEventHub.StepId, "eventHubNamespace", "Namespace"),
            ["eventHubName"] = Output(DeployAzureEventHub.StepId, "eventHubName", "Event hub"),

            // The gateway, and the MCP endpoint behind it that Claude's custom connector is pointed at.
            ["apiManagementGateway"] = Output(DeployAzureApiManagement.StepId, "apiManagementGateway", "Gateway"),
            ["mcpServerEndpoint"] = Output(DeployApiManagementMcpServer.StepId, "mcpServerEndpoint", "Endpoint"),

            // Managed Grafana's address, which Azure assigns, read by a page that shows a Grafana panel.
            [maas.Data.GrafanaPanelAddress.EndpointKey] = Output(DeployManagedGrafanaDashboards.StepId, maas.Data.GrafanaPanelAddress.EndpointKey, "Grafana"),

            // The factory and its pipelines.
            ["dataFactoryName"] = Name(DeployAzureDataFactory.StepId, "dataFactoryName", context.DataFactoryName),
            ["dataFactoryCostsPipelineName"] = Name(DeployDataFactoryCostsPipeline.StepId, "dataFactoryCostsPipelineName", DeployDataFactoryCostsPipeline.PipelineName(context)),
            ["dataFactoryFoldPipelineName"] = Name(DeployDataFactoryFoldPipeline.StepId, "dataFactoryFoldPipelineName", DeployDataFactoryFoldPipeline.PipelineName(context)),
            ["dataFactoryTrialPipelineName"] = Name(DeployDataFactoryTrialPipeline.StepId, "dataFactoryTrialPipelineName", DeployDataFactoryTrialPipeline.PipelineName(context)),

            // Named here because the Deploy page reads it back to say what it is connected to.
            ["callHandlerName"] = Name("azure-call-handler", "callHandlerName", context.CallHandlerName),

            // The host the function app's routes are composed from, as the site reported it.
            ["callHandlerHost"] = Output("azure-call-handler", "callHandlerHost", "Host"),

            // The same consumer, for rows that declare a DeployResultKey, so an Unconfirmed row can quote what the last deployment recorded.
            ["keyVaultUri"] = Name("azure-key-vault", "keyVaultUri", context.KeyVaultUri),

            // From the step's own output rather than composed from context, because a storage account name is created by hand and adopted.
            ["callHandlerStorageName"] = Output("azure-call-handler-storage", "callHandlerStorageName", "Name")
        };
    }
}
