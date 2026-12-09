using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.ResourceManager;
using Azure.ResourceManager.CognitiveServices;
using Azure.ResourceManager.CognitiveServices.Models;
using Azure.ResourceManager.Models;


namespace maas.Deploy;

// The Foundry project the model calls go through; permanent, and its own step so it can be created, reused or repaired independently.
public sealed class DeployMicrosoftFoundryProject : IDeployStep
{
    private const int RetryCount = 5;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployMicrosoftFoundryProject(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => "microsoft-foundry-project";

    public DeployTarget Target => DeployTarget.Permanent;

    public string? DeployResultKey => "foundryProjectName";

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            var armClient = new ArmClient(_credentialFactory(context.TenantId), context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);

            string groupName = context.PermanentResourceGroupName;

            var group = await DeployProbe.ReadAsync(
                () => subscription.GetResourceGroupAsync(groupName, cancellationToken),
                $"GET resourceGroups/{groupName}",
                $"resource group {groupName}",
                "deploy the permanent resource group step; the Foundry project lives inside it");

            if (!group.Found)
                return group.Unread!;

            var account = await DeployProbe.ReadAsync(
                () => group.Value!.GetCognitiveServicesAccounts().GetAsync(context.FoundryAccountName, cancellationToken: cancellationToken),
                $"GET {groupName}/accounts/{context.FoundryAccountName}",
                $"account {context.FoundryAccountName}",
                "deploy the Microsoft Foundry step; the project is created on that account");

            if (!account.Found)
                return account.Unread!;

            var project = await DeployProbe.ReadAsync(
                () => account.Value!.GetCognitiveServicesProjects().GetAsync(context.FoundryProjectName, cancellationToken: cancellationToken),
                $"GET {context.FoundryAccountName}/projects/{context.FoundryProjectName}",
                context.FoundryProjectName,
                "deploy this step to create the Foundry project");

            // The project is fetched as a child of evefoundry, so its parentage is established by the lookup.
            return project.Found
                ? DeployStepPresence.Exists(context.FoundryProjectName)
                : project.Unread!;
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        string accountName = context.FoundryAccountName;
        string projectName = context.FoundryProjectName;

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var armClient = new ArmClient(credential, context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);
            var resourceGroup = await subscription.GetResourceGroupAsync(context.PermanentResourceGroupName, cancellationToken);

            var accounts = resourceGroup.Value.GetCognitiveServicesAccounts();
            if (!await accounts.ExistsAsync(accountName, cancellationToken: cancellationToken))
                throw new InvalidOperationException($"Foundry account {accountName} does not exist in {context.PermanentResourceGroupName}. Run the Microsoft Foundry step first.");

            var account = await accounts.GetAsync(accountName, cancellationToken: cancellationToken);

            // allowProjectManagement is immutable, so an account created without it can never host a
            // project. Say so plainly instead of failing on an opaque service error.
            if (account.Value.Data.Properties?.AllowProjectManagement != true)
                throw new InvalidOperationException($"Account {accountName} was created without allowProjectManagement, which is immutable, so it cannot host Foundry projects.");

            var project = await EnsureProjectAsync(account.Value, projectName, context, log, cancellationToken);

            return DeployStepResult.Ok(
                projectName,
                new Dictionary<string, string>
                {
                    ["Name"] = projectName,
                    ["Account"] = accountName,
                    ["ID"] = project.Id.ToString()
                });
        }
        catch (OperationCanceledException)
        {
            log.Error($"Microsoft Foundry Project {projectName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex)
        {
            log.Error($"Microsoft Foundry Project {projectName} failed: {ex.Message}");
            return DeployStepResult.Failed(ex.Message);
        }
    }

    // On a freshly created account the project create races the account's managed identity, so the
    // first attempts can fail transiently. Retry before giving up.
    private static async Task<CognitiveServicesProjectResource> EnsureProjectAsync(
        CognitiveServicesAccountResource account,
        string projectName,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        log.Step($"Creating Foundry project {projectName}");

        var projects = account.GetCognitiveServicesProjects();

        if (await projects.ExistsAsync(projectName, cancellationToken: cancellationToken))
        {
            var existing = await projects.GetAsync(projectName, cancellationToken: cancellationToken);
            log.Detail($"Project {projectName} already exists; reusing it.");
            return existing.Value;
        }

        var data = new CognitiveServicesProjectData(new AzureLocation(context.Location))
        {
            Identity = new ManagedServiceIdentity(ManagedServiceIdentityType.SystemAssigned),
            Properties = new CognitiveServicesProjectProperties
            {
                DisplayName = projectName,
                Description = "Eve Microsoft Foundry project."
            }
        };

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                var operation = await projects.CreateOrUpdateAsync(WaitUntil.Completed, projectName, data, cancellationToken);
                log.Success($"Foundry project ready: {projectName}");
                log.Detail(operation.Value.Id.ToString());
                return operation.Value;
            }
            catch (RequestFailedException ex) when (DeployMicrosoftFoundryModel.IsAccountBusy(ex) && attempt < DeployMicrosoftFoundryModel.AccountBusyAttempts)
            {
                // A model row deploying beside this one holds the account; it waits as long as a model row would.
                log.Detail($"The Foundry account is busy with another change; trying the project again in {DeployMicrosoftFoundryModel.AccountBusyWait.TotalSeconds:0}s.");
                await Task.Delay(DeployMicrosoftFoundryModel.AccountBusyWait, cancellationToken);
            }
            catch (RequestFailedException ex) when (attempt < RetryCount)
            {
                log.Detail($"Project create attempt {attempt} failed ({ex.Status} {ex.ErrorCode}); the account identity may not be ready yet. Retrying in {RetryDelay.TotalSeconds:0}s.");
                await Task.Delay(RetryDelay, cancellationToken);
            }
        }
    }
}
