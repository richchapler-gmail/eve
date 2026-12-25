using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.ResourceManager;
using Azure.ResourceManager.Resources;
using maas.Diagnostics;


namespace maas.Deploy;

// The empty resource group GitHub deploys its instance into, made by the person because the GitHub identity holds no role above it, and tagged with
// the directory ids that instance reads, since the identity holds no directory permission either, and the publisher API Management requires,
// which lives in the untracked settings file GitHub never sees.
// decision-github-deploys-a-second-instance-beside-the-desktops
public sealed class DeployGitHubDeployResourceGroup : IDeployStep
{
    public const string StepId = "github-deploy-resource-group";

    // The tags GitHub's run reads instead of asking the directory.
    public const string ApplicationClientIdTag = "maas-application-registration-client-id";
    public const string EveUsersGroupIdTag = "maas-eve-users-group-id";
    public const string DefaultDomainTag = "maas-default-domain";
    public const string PublisherNameTag = "maas-publisher-name";
    public const string PublisherEmailTag = "maas-publisher-email";

    // The person who made the group, so the instance's gateway lists them, not GitHub's identity, as its first administrator.
    public const string AdministratorTag = "maas-administrator-object-id";

    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<string?> _signedInObjectId;

    public DeployGitHubDeployResourceGroup(Func<string, TokenCredential> credentialFactory, Func<string?> signedInObjectId)
    {
        _credentialFactory = credentialFactory;
        _signedInObjectId = signedInObjectId;
    }

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => context.GitHubDeployResourceGroupName;

    // The tags, from the directory as the person sees it and the publisher declared here; null for what is not known yet.
    private async Task<IReadOnlyDictionary<string, string?>> WantedTagsAsync(TokenCredential credential, DeployContext context, CancellationToken cancellationToken)
    {
        var instance = context.ForGitHubDeploy();
        var wanted = new Dictionary<string, string?>
        {
            [ApplicationClientIdTag] = await DeployAzureApplicationRegistration.ResolveApplicationIdAsync(credential, instance.ApplicationRegistrationName, cancellationToken),
            [EveUsersGroupIdTag] = await DeployEveUsers.ResolveGroupIdAsync(credential, instance, cancellationToken),
            [PublisherNameTag] = context.PublisherName,
            [PublisherEmailTag] = context.PublisherEmail,
            [AdministratorTag] = _signedInObjectId()
        };

        // Only add_user reads the domain, so a tenant that will not say it leaves the tag out rather than stopping the instance's deploy.
        if (await DeployEveUsers.ResolveDefaultDomainAsync(credential, cancellationToken) is { } domain)
            wanted[DefaultDomainTag] = domain;
        return wanted;
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            var credential = _credentialFactory(context.TenantId);
            var subscription = await new ArmClient(credential, context.SubscriptionId).GetDefaultSubscriptionAsync(cancellationToken);
            string name = context.GitHubDeployResourceGroupName;

            if (!await subscription.GetResourceGroups().ExistsAsync(name, cancellationToken))
                return DeployStepPresence.Missing(name);

            var group = await subscription.GetResourceGroupAsync(name, cancellationToken);
            var wanted = await WantedTagsAsync(credential, context, cancellationToken);
            string[] differing = Differing(group.Value.Data.Tags, wanted);

            if (!await DeployResourceProvider.IsRegisteredAsync(subscription, DeployResourceProvider.Communication, cancellationToken))
                return DeployStepPresence.Differs($"{DeployResourceProvider.Communication} is not registered, so GitHub cannot make what emails each job's report");

            return differing.Length == 0
                ? DeployStepPresence.Exists(name).Showing(wanted.Keys.Select(key => $"{key} carried").ToArray())
                : DeployStepPresence.Differs($"{name} does not carry {string.Join(", ", differing)}");
        });

    // The tag names whose value is missing or not the directory's; an id the directory does not hold yet is reported too, since GitHub cannot deploy without it.
    public static string[] Differing(IDictionary<string, string> tags, IReadOnlyDictionary<string, string?> wanted)
        => wanted.Where(tag => tag.Value is null || !tags.TryGetValue(tag.Key, out string? value) || value != tag.Value)
            .Select(tag => tag.Key)
            .ToArray();

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        string name = context.GitHubDeployResourceGroupName;

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var subscription = await new ArmClient(credential, context.SubscriptionId).GetDefaultSubscriptionAsync(cancellationToken);
            var groups = subscription.GetResourceGroups();
            bool existed = await groups.ExistsAsync(name, cancellationToken);

            // Here because this row runs as the person, and GitHub's identity may register nothing on the subscription.
            await DeployResourceProvider.EnsureRegisteredAsync(subscription, DeployResourceProvider.Communication, log, cancellationToken);

            // Made from the group's Bicep file, as the desktop's own group is.
            if (!existed)
            {
                using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
                var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(DeployPermanentResourceGroup.GroupTemplate), DeployPermanentResourceGroup.TemplateParameters(name, context.Location));
                await ArmTemplateDeployment.DeployAtSubscriptionAsync(http, context.SubscriptionId, context.Location, $"{name}-group", body, TimeSpan.FromMinutes(5), log, cancellationToken);
            }

            ResourceGroupResource group = (await groups.GetAsync(name, cancellationToken)).Value;
            log.Step($"{(existed ? "Reusing" : "Created")} resource group {name} for the instance GitHub deploys");

            var wanted = await WantedTagsAsync(credential, context, cancellationToken);
            string[] missing = wanted.Where(tag => tag.Value is null).Select(tag => tag.Key).ToArray();
            if (missing.Length > 0)
            {
                string reason = $"No {string.Join(" or ", missing)} is known for {context.GitHubDeployPrefix} yet; deploy GitHub Deploy Application Registration and GitHub Deploy Eve Users first, and declare apiManagementPublisherName and apiManagementPublisherEmail.";
                log.Error(reason);
                return DeployStepResult.Failed(reason);
            }

            // Merged one at a time, so a tag a tenant policy put on the group stays.
            foreach (var tag in wanted.Where(tag => !group.Data.Tags.TryGetValue(tag.Key, out string? value) || value != tag.Value))
            {
                group = (await group.AddTagAsync(tag.Key, tag.Value!, cancellationToken)).Value;
                log.Detail($"Tagged {name} {tag.Key}");
            }

            log.Success($"Resource group {name} is ready for GitHub's deploy");
            return DeployStepResult.Ok(name, new Dictionary<string, string>
            {
                ["Name"] = name,
                ["Region"] = group.Data.Location.ToString(),
                ["Application Client ID"] = wanted[ApplicationClientIdTag]!,
                ["Eve Users Group ID"] = wanted[EveUsersGroupIdTag]!
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"Resource group {name} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"Resource group {name} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
