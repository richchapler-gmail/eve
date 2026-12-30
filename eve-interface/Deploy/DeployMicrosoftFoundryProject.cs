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
using maas.Diagnostics;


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
            if (!project.Found)
                return project.Unread!;

            using var http = await DeployArmCredential.CreateClientAsync(_credentialFactory(context.TenantId), TimeSpan.FromSeconds(30), cancellationToken);
            return RetireFoundryAccounts.WithoutStanding(
                DeployStepPresence.Exists(context.FoundryProjectName), await RetireFoundryAccounts.ReadStandingAsync(http, context, cancellationToken));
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

            var project = await EnsureProjectAsync(credential, account.Value, projectName, context, log, cancellationToken);

            // Here and not on the account's row, since no other row waits on the project's, so a refused delete holds nothing up.
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
            await RetireFoundryAccounts.RunAsync(http, context, log, cancellationToken);

            return DeployStepResult.Ok(
                projectName,
                new Dictionary<string, string>
                {
                    ["Name"] = projectName,
                    ["Account"] = accountName,
                    ["ID"] = project.Id.ToString()
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"Microsoft Foundry Project {projectName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"Microsoft Foundry Project {projectName} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    // On a freshly created account the project create races the account's managed identity, so the
    // first attempts can fail transiently. Retry before giving up.
    private static async Task<CognitiveServicesProjectResource> EnsureProjectAsync(
        TokenCredential credential,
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

        // Created from its Bicep file, as the account's managed identity allows; a reused project is left as it is.
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
        var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(ProjectTemplate), TemplateParameters(context));

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await ArmTemplateDeployment.DeployAsync(http, context, $"{context.FoundryAccountName}-project", body, TimeSpan.FromMinutes(10), log, cancellationToken);
                var created = await projects.GetAsync(projectName, cancellationToken: cancellationToken);
                log.Success($"Foundry project ready: {projectName}");
                log.Detail(created.Value.Id.ToString());
                return created.Value;
            }
            catch (InvalidOperationException ex) when (attempt < RetryCount)
            {
                // The account's identity, or a model row deploying beside this one, can hold the account for a while after it is made.
                log.Detail($"Project create attempt {attempt} failed ({ex.Message.Split('\n')[0]}); the account may be busy or its identity not ready yet. Retrying in {RetryDelay.TotalSeconds:0}s.");
                await Task.Delay(RetryDelay, cancellationToken);
            }
        }
    }

    public const string ProjectTemplate = "eve.Deploy.microsoft-foundry-project.json";

    public static Dictionary<string, string> TemplateParameters(DeployContext context) => new()
    {
        ["accountName"] = context.FoundryAccountName,
        ["projectName"] = context.FoundryProjectName,
        ["location"] = context.Location
    };
}
