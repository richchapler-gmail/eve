using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.ResourceManager;
using Azure.ResourceManager.Resources;
using maas.Diagnostics;


namespace maas.Deploy;

// The resource group that does not move, holding the few resources whose ids must outlive a deploy.
// It reads state that predates the run, which is why it declares DeployTarget.Permanent.
public sealed class DeployPermanentResourceGroup : IDeployStep
{
    private readonly Func<string, TokenCredential> _credentialFactory;

    // Read through a function because the name comes from a configurable prefix and no DeployContext is in scope.
    private readonly Func<string> _groupName;

    public DeployPermanentResourceGroup(Func<string, TokenCredential> credentialFactory, Func<string> groupName)
    {
        _credentialFactory = credentialFactory;
        _groupName = groupName;
    }

    public string Id => "azure-permanent-resource-group";

    public DeployTarget Target => DeployTarget.Permanent;

    // Declared even though the row suppresses the mark for a wholly permanent step, so one grep finds all three prior-state readers.
    public string? PriorStateRead => _groupName();

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            var armClient = new ArmClient(_credentialFactory(context.TenantId), context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);

            return await subscription.GetResourceGroups().ExistsAsync(context.PermanentResourceGroupName, cancellationToken)
                ? DeployStepPresence.Exists(context.PermanentResourceGroupName)
                : DeployStepPresence.Missing(context.PermanentResourceGroupName);
        });

    public const string GroupTemplate = "eve.Deploy.azure-resource-group.json";

    public static Dictionary<string, string> TemplateParameters(string groupName, string location) => new()
    {
        ["resourceGroupName"] = groupName,
        ["location"] = location
    };

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        string groupName = context.PermanentResourceGroupName;

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var armClient = new ArmClient(credential, context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);
            var resourceGroups = subscription.GetResourceGroups();

            bool existed = await resourceGroups.ExistsAsync(groupName, cancellationToken);

            log.Step(existed
                ? $"Reusing permanent resource group {groupName}"
                : $"Creating permanent resource group {groupName}");

            if (!existed)
                log.Detail("First run against this subscription: the group does not exist yet and is being created. Every later run finds it and changes nothing.");

            // Made from its Bicep file at the subscription when missing; one that exists is read, never rewritten, so an identity that holds roles only
            // inside it can run this row. A group in another region is reported, not a divergence: decision-permanent-resources-are-reported-never-replaced.
            if (!existed)
            {
                using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
                var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(GroupTemplate), TemplateParameters(groupName, context.Location));
                await ArmTemplateDeployment.DeployAtSubscriptionAsync(http, context.SubscriptionId, context.Location, $"{groupName}-group", body, TimeSpan.FromMinutes(5), log, cancellationToken);
            }

            var group = await resourceGroups.GetAsync(groupName, cancellationToken);
            string location = group.Value.Data.Location.ToString();

            if (existed && !string.Equals(location, context.Location, StringComparison.OrdinalIgnoreCase))
                log.Detail($"The group's metadata lives in {location} rather than {context.Location}. That does not constrain where its resources live, so it is left as it is.");

            log.Success($"Permanent resource group ready: {groupName}");

            return DeployStepResult.Ok(
                groupName,
                new Dictionary<string, string>
                {
                    ["Name"] = groupName,
                    ["Region"] = location,
                    ["Holds"] = "resources whose ids must not change between deployments",
                    ["ID"] = $"{group.Value.Id} ({(existed ? "reused" : "created")})"
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"Permanent resource group {groupName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"Permanent resource group {groupName} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
