using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;


namespace maas.Deploy;

// An ARM role assignment made from the Bicep file for its scope's resource type, deployed into the scope's own group, so every grant is a
// template like every resource. decision-infrastructure-is-bicep-one-file-per-resource
public static class RoleAssignmentTemplate
{
    // Each resource type a grant in the manifest is scoped to, and its file; a scope with no provider is its resource group.
    private static readonly IReadOnlyDictionary<string, string> Files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.KeyVault/vaults"] = "eve.Deploy.azure-role-assignment-key-vault.json",
        ["Microsoft.Storage/storageAccounts"] = "eve.Deploy.azure-role-assignment-storage-account.json",
        ["Microsoft.EventHub/namespaces"] = "eve.Deploy.azure-role-assignment-event-hub-namespace.json",
        ["Microsoft.EventHub/namespaces/eventhubs"] = "eve.Deploy.azure-role-assignment-event-hub.json",
        ["Microsoft.Kusto/clusters"] = "eve.Deploy.azure-role-assignment-data-explorer.json",
        ["Microsoft.Kusto/clusters/databases"] = "eve.Deploy.azure-role-assignment-data-explorer-database.json",
        ["Microsoft.Network/virtualNetworks"] = "eve.Deploy.azure-role-assignment-virtual-network.json",
        ["Microsoft.CognitiveServices/accounts"] = "eve.Deploy.azure-role-assignment-foundry.json",
        ["Microsoft.DataFactory/factories"] = "eve.Deploy.azure-role-assignment-data-factory.json",
        ["Microsoft.ApiManagement/service"] = "eve.Deploy.azure-role-assignment-api-management.json",
        ["Microsoft.Web/sites"] = "eve.Deploy.azure-role-assignment-function-app.json",
        ["Microsoft.Communication/communicationServices"] = "eve.Deploy.azure-role-assignment-communication-services.json"
    };

    public const string ResourceGroupFile = "eve.Deploy.azure-role-assignment-resource-group.json";

    public sealed record Deployment(string Template, string ResourceGroup, string Name, Dictionary<string, string> Parameters);

    // The file, group and parameters for one assignment, read from the scope's ARM id; a type no file covers is refused rather than PUT another way.
    public static Deployment For(string subscriptionId, string scope, string principalId, string roleId, string principalType)
    {
        string[] parts = scope.Trim('/').Split('/');
        if (parts.Length < 4 || !parts[0].Equals("subscriptions", StringComparison.OrdinalIgnoreCase) || !parts[2].Equals("resourceGroups", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{scope} is not a resource group or a resource in one, so no role assignment template is scoped to it.");

        string assignmentName = DeployArm.DeterministicGuid($"{scope}|{principalId}|{roleId}");
        var parameters = new Dictionary<string, string>
        {
            ["assignmentName"] = assignmentName,
            ["roleDefinitionId"] = $"/subscriptions/{subscriptionId}/providers/Microsoft.Authorization/roleDefinitions/{roleId}",
            ["principalId"] = principalId,
            ["principalType"] = principalType
        };

        if (parts.Length == 4)
            return new Deployment(ResourceGroupFile, parts[3], $"role-{assignmentName}", parameters);

        // One hub in a namespace, or one database on a cluster, is a child of it, whose id adds its own type and name.
        bool child = parts.Length == 10;
        if ((parts.Length != 8 && !child) || !parts[4].Equals("providers", StringComparison.OrdinalIgnoreCase)
            || !Files.TryGetValue($"{parts[5]}/{parts[6]}{(child ? $"/{parts[8]}" : string.Empty)}", out string? template))
            throw new InvalidOperationException($"No role assignment template is scoped to {scope}; add one beside the others for its resource type.");

        parameters["targetName"] = parts[7];
        if (child)
            parameters["childName"] = parts[9];
        return new Deployment(template, parts[3], $"role-{assignmentName}", parameters);
    }

    // Granted, or already held under another assignment's name, which ARM refuses as RoleAssignmentExists; otherwise the reason.
    public static async Task<RoleGrant> DeployAsync(
        HttpClient http,
        string subscriptionId,
        string scope,
        string principalId,
        string roleId,
        string principalType,
        CancellationToken cancellationToken)
    {
        var deployment = For(subscriptionId, scope, principalId, roleId, principalType);
        var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(deployment.Template), deployment.Parameters);

        try
        {
            await ArmTemplateDeployment.DeployAsync(http, subscriptionId, deployment.ResourceGroup, deployment.Name, body, TimeSpan.FromMinutes(5), SilentLog.Instance, cancellationToken);
            return new RoleGrant(RoleGrantOutcome.Granted, string.Empty);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            return ex.Message.Contains("RoleAssignmentExists", StringComparison.OrdinalIgnoreCase)
                ? new RoleGrant(RoleGrantOutcome.AlreadyHeld, string.Empty)
                : new RoleGrant(RoleGrantOutcome.Refused, DeployArm.Trim(ex.Message));
        }
    }

    // The grant's own row says what was granted; the deployment's polling lines would only repeat it.
    private sealed class SilentLog : IDeployStepLog
    {
        public static readonly SilentLog Instance = new();
        public void Step(string message) { }
        public void Detail(string message) { }
        public void Success(string message) { }
        public void Error(string message) { }
    }
}
