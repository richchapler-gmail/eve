using System;
using System.Collections.Generic;
using System.Linq;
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

// The Foundry account that holds the embedding model fnEmbed calls.
// Permanent: its name carries no timestamp, and the project and model deployments follow it.
public sealed class DeployMicrosoftFoundry : IDeployStep
{
    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly DeployCapture<FoundryConnection> _onConnection;

    // No signed-in object id: the Role Assignment You Foundry row owns that grant, and an unused constructor parameter would describe a dependency the step does not have.
    public DeployMicrosoftFoundry(
        Func<string, TokenCredential> credentialFactory,
        DeployCapture<FoundryConnection> onConnection)
    {
        _credentialFactory = credentialFactory;
        _onConnection = onConnection;
    }

    public string Id => "microsoft-foundry";

    public DeployTarget Target => DeployTarget.Permanent;

    public string? DeployResultKey => "foundryAccountName";

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            var armClient = new ArmClient(_credentialFactory(context.TenantId), context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);

            string group = context.PermanentResourceGroupName;

            var resourceGroup = await DeployProbe.ReadAsync(
                () => subscription.GetResourceGroupAsync(group, cancellationToken),
                $"GET resourceGroups/{group}",
                $"resource group {group}",
                "deploy the permanent resource group step; the Foundry account lives inside it");

            if (!resourceGroup.Found)
                return resourceGroup.Unread!;

            var account = await DeployProbe.ReadAsync(
                () => resourceGroup.Value!.GetCognitiveServicesAccounts().GetAsync(context.FoundryAccountName, cancellationToken: cancellationToken),
                $"GET {group}/accounts/{context.FoundryAccountName}",
                context.FoundryAccountName,
                "deploy this step to create the Foundry account; every embedding fnEmbed asks for goes through it");

            if (!account.Found)
                return account.Unread!;

            var settings = DeployManifest.SettingsFor(Id, context);
            var observed = Observe(account.Value!.Data);
            var verdict = PermanentResourceCheck.Evaluate(observed, settings);

            string[] evidence = new[]
                {
                    $"GET {group}/accounts/{context.FoundryAccountName} -> 200",
                    $"loaded {LogDetail.Plural(settings.Count, "manifest setting")} for {Id}"
                }
                .Concat(PermanentResourceCheck.Explain(observed, settings))
                .ToArray();

            return (verdict.Outcome == PermanentResourceOutcome.PresentAndCorrect
                ? DeployStepPresence.Exists(context.FoundryAccountName)
                : DeployStepPresence.Differs($"{context.FoundryAccountName} - {verdict.Describe()}")).Showing(evidence);
        });

    // The observed values, read out of the typed resource, so the same observation feeds both the
    // verdict and the evidence rather than being read twice and possibly differently.
    private static Dictionary<string, string?> Observe(CognitiveServicesAccountData data)
        => new(StringComparer.Ordinal)
        {
            ["kind"] = data.Kind,
            ["properties.allowProjectManagement"] = Flag(data.Properties?.AllowProjectManagement),
            ["properties.customSubDomainName"] = data.Properties?.CustomSubDomainName,
            ["properties.disableLocalAuth"] = Flag(data.Properties?.DisableLocalAuth),
            ["properties.publicNetworkAccess"] = data.Properties?.PublicNetworkAccess?.ToString()
        };

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        string accountName = context.FoundryAccountName;

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var armClient = new ArmClient(credential, context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);

            // The account is the first resource in this namespace, so registration belongs here; the project and model steps inherit it.
            await DeployResourceProvider.EnsureRegisteredAsync(subscription, DeployResourceProvider.CognitiveServices, log, cancellationToken);

            // The permanent group. A resource whose host every part of the app resolves through
            // cannot sit in the group the next deployment abandons.
            var resourceGroup = await subscription.GetResourceGroupAsync(context.PermanentResourceGroupName, cancellationToken);

            var accounts = resourceGroup.Value.GetCognitiveServicesAccounts();
            var (account, failure) = await EnsureAccountAsync(credential, accounts, accountName, context, log, cancellationToken);

            if (failure != null)
                return DeployStepResult.Failed(failure);

            // The host is captured though it is composed, because each turn records it as its Foundry host and a value nothing writes cannot be shown to hold.
            string host = $"https://{accountName}.services.ai.azure.com";
            log.Step("Capturing Foundry connection");

            if (_onConnection(new FoundryConnection(host, accountName, account!.Id.ToString(), context.FoundryProjectName)) is { } captureFailure)
            {
                log.Error(captureFailure);
                return DeployStepResult.Failed(captureFailure);
            }

            return DeployStepResult.Ok(
                accountName,
                new Dictionary<string, string>
                {
                    ["Name"] = accountName,
                    ["Region"] = account.Data.Location.ToString(),
                    ["Host"] = host,
                    ["ID"] = account.Id.ToString()
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"Microsoft Foundry {accountName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"Microsoft Foundry {accountName} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }


    // Reused and reconciled in place, never recreated: decision-permanent-resources-are-reported-never-replaced.
    // Returns the reason rather than only logging it, so a step that cannot produce a usable account fails rather than reporting success.
    private static async Task<(CognitiveServicesAccountResource? Account, string? Failure)> EnsureAccountAsync(
        TokenCredential credential,
        CognitiveServicesAccountCollection accounts,
        string accountName,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        if (await accounts.ExistsAsync(accountName, cancellationToken: cancellationToken))
        {
            var existing = await accounts.GetAsync(accountName, cancellationToken: cancellationToken);
            var properties = existing.Value.Data.Properties;

            log.Step($"Reusing Foundry account {accountName}");
            log.Detail(
                $"kind={existing.Value.Data.Kind ?? "unset"}; " +
                $"allowProjectManagement={Flag(properties?.AllowProjectManagement) ?? "unset"}; " +
                $"disableLocalAuth={Flag(properties?.DisableLocalAuth) ?? "unset"}; " +
                $"publicNetworkAccess={properties?.PublicNetworkAccess?.ToString() ?? "unset"}");

            if (properties?.AllowProjectManagement != true)
                return (null, $"Account {accountName} was created without allowProjectManagement, which is immutable, so it can never host a Foundry project. It has not been changed. Rename the account in appsettings.json or delete and recreate it by hand once you are sure nothing depends on it.");

            return (await ConvergeAsync(accounts, existing.Value, accountName, log, cancellationToken), null);
        }

        log.Step($"Creating Foundry account {accountName}");

        // Created from its Bicep file; reused accounts are converged in place below, never redeployed.
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
        var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(AccountTemplate), TemplateParameters(context));
        await ArmTemplateDeployment.DeployAsync(http, context, $"{accountName}-account", body, TimeSpan.FromMinutes(15), log, cancellationToken);

        var created = await accounts.GetAsync(accountName, cancellationToken: cancellationToken);
        log.Success($"Foundry account ready: {accountName}");
        log.Detail(created.Value.Id.ToString());
        return (created.Value, null);
    }

    public const string AccountTemplate = "eve.Deploy.microsoft-foundry.json";

    public static Dictionary<string, string> TemplateParameters(DeployContext context) => new()
    {
        ["accountName"] = context.FoundryAccountName,
        ["location"] = context.Location
    };

    // The one declared setting written back is disableLocalAuth, a mutable deliberate move off the default.
    // publicNetworkAccess is a guard, so a difference is reported and left alone rather than overriding whoever turned it off.
    private static async Task<CognitiveServicesAccountResource> ConvergeAsync(
        CognitiveServicesAccountCollection accounts,
        CognitiveServicesAccountResource existing,
        string accountName,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        if (existing.Data.Properties?.DisableLocalAuth == true)
            return existing;

        log.Step($"Disabling local authentication on {accountName}");

        var data = new CognitiveServicesAccountData(existing.Data.Location)
        {
            Properties = new CognitiveServicesAccountProperties { DisableLocalAuth = true }
        };

        var operation = await accounts.CreateOrUpdateAsync(WaitUntil.Completed, accountName, data, cancellationToken);
        log.Detail($"{accountName} no longer accepts key authentication.");
        return operation.Value;
    }

    private static string? Flag(bool? value) => value?.ToString().ToLowerInvariant();
}

public sealed record FoundryConnection(string Host, string AccountName, string AccountId, string ProjectName);
