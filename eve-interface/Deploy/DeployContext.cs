using System;
using System.Collections.Generic;
using System.Linq;
using maas.Data;


namespace maas.Deploy;

// Everything a deploy step needs to target a deployment.
// Timestamp is a run identifier, not a name component: it identifies the deploy result file and which deployment a held value came from.
public sealed record DeployContext(
    string TenantId,
    string SubscriptionId,
    string Timestamp,
    string Location,
    string AppRegistrationPrefix,
    string FoundryAccountPrefix,
    string FoundryProjectName,

    // The prefix every resource is named from, read from appsettings.json so no name nobody chose reaches Azure.
    string PermanentPrefix)
{
    // Who is signed in, so the manifest can declare a setting whose expected value is a person; nullable because nobody is signed in when the tab first loads.
    // Left null rather than empty, so {signedInUser} stays unresolved instead of declaring that the administrator is nobody.
    public string? SignedInUser { get; init; }

    // Asks the person before a step discards data, with a title and the detail of what goes; null where nobody can be asked,
    // and then a step that would discard data stops instead.
    public Func<string, string, System.Threading.Tasks.Task<bool>>? ApproveDataLossAsync { get; init; }

    // The only resource group, permanent so that a resource in it keeps its id across deployments.
    public string PermanentResourceGroupName
        => DeclaredResourceGroupName ?? AzureResourceNaming.Compose(AzureResourceKind.ResourceGroup, PermanentPrefix);

    // The prefix of the second instance GitHub deploys, read from appsettings.json's gitHubDeploy, so the desktop can make what that deploy cannot make itself.
    // eve-documentation/DECISIONS.md#decision-github-deploys-a-second-instance-beside-the-desktops
    public string GitHubDeployPrefix { get; init; } = "eve";

    // The storage account name declared for that instance, since a storage name is unique across Azure and cannot be composed.
    public string? GitHubDeployStorageAccountName { get; init; }

    // The group's name when it is not the prefix, as for the GitHub deploy's instance, whose group is eve while names that are global take another prefix.
    public string? DeclaredResourceGroupName { get; init; }

    public string? GitHubDeployDeclaredResourceGroupName { get; init; }

    public string GitHubDeployResourceGroupName
        => GitHubDeployDeclaredResourceGroupName ?? AzureResourceNaming.Compose(AzureResourceKind.ResourceGroup, GitHubDeployPrefix);

    // The registration's client id and the Eve Users group's id when the caller knows them without the directory, as GitHub's run does from its group's tags;
    // null means each step asks the directory as the person it signs in as.
    public string? ApplicationClientId { get; init; }
    public string? EveUsersGroupId { get; init; }

    // This context aimed at the GitHub deploy's instance: every name composes from its prefix, and its group and storage are the ones declared for it.
    public DeployContext ForGitHubDeploy()
        => this with { PermanentPrefix = GitHubDeployPrefix, DeclaredStorageAccountName = GitHubDeployStorageAccountName, DeclaredResourceGroupName = GitHubDeployResourceGroupName };

    // Permanent: the Entra registration eve authenticates as, named without a timestamp so the principal, its grants and its secret do not change every deploy.
    // Composed from PermanentPrefix, matching {permanentPrefix}{appRegistrationPrefix} in deploy-manifest.json so the two cannot drift.
    public string ApplicationRegistrationName => $"{PermanentPrefix}{AppRegistrationPrefix}";

    // Permanent: the account the app and the models hang off, so the host, the model quota and the grants stay stable across deploys.
    // The project and the model deployments live on the account, so they follow it.
    public string FoundryAccountName => $"{PermanentPrefix}{FoundryAccountPrefix}";

    // Permanent, all five, and named for their type rather than their consumer, so no caller's route to the functions ever has to be repointed.
    // The storage account is named for what it is because it is shared: Functions keeps its own containers and anything added later brings its own.
    public string CallHandlerName => $"{PermanentPrefix}functionapp";

    public string CallHandlerPlanName => $"{PermanentPrefix}appserviceplan";

    // The private network the Function App reaches storage through, because tenant policy forces the storage account's publicNetworkAccess to Disabled.
    public string CallHandlerVnetName => $"{PermanentPrefix}virtualnetwork";

    // One endpoint, for blob, because the app runs without reaching queues or tables; so it needs no sub-resource suffix.
    public string CallHandlerPrivateEndpointName => $"{PermanentPrefix}privateendpoint";

    // Named evevault rather than evekeyvault, against the type-name convention, because that name is taken by another tenant.
    // eve-documentation/DECISIONS.md#decision-secrets-are-referenced-never-copied
    public string KeyVaultName
        => AzureResourceNaming.Compose(AzureResourceKind.KeyVault, PermanentPrefix, "vault");

    // The data-plane address, the name lowercased into a DNS label with one trailing slash because the Key Vault SDK is particular about it.
    // Derived, never declared, so the desktop and the functions cannot read different vaults.
    public string KeyVaultUri => $"https://{KeyVaultName.ToLowerInvariant()}.vault.azure.net/";

    // The factory the pipelines run in, permanent so its identity, and every grant and allow-list entry made to it, survive a deploy.
    // Globally unique like a vault; composed from the prefix like every other name, so a taken name is changed by changing the prefix.
    public string DataFactoryName
        => AzureResourceNaming.Compose(AzureResourceKind.DataFactory, PermanentPrefix, "datafactory");

    // The storage account the call handler uses, as declared by a person.
    // Empty rather than composed when nothing is declared, because a composed name can belong to a stranger; absent is better than a guess.
    public string CallHandlerStorageName => DeclaredStorageAccountName?.Trim() ?? string.Empty;

    // The one name this engine cannot compose: storage account names are unique across all of Azure, so a person declares it and the deploy creates or adopts it.
    // See eve-documentation/DECISIONS.md#decision-the-storage-account-is-created-under-the-declared-name. Null until declared, which the step reports as awaiting a person.
    public string? DeclaredStorageAccountName { get; init; }

    // API Management requires an owner's name and address; declared in the local settings file, never tracked, and the person deploying when not declared.
    public string? PublisherName { get; init; }
    public string? PublisherEmail { get; init; }

    // The catalog's default family's newest model at the time the context is built, which Deploy All writes for the function app,
    // because it does not read the manifest. eve-documentation/DECISIONS.md#decision-the-model-catalog-declares-the-choices-and-their-prices
    public string BaselineModel { get; init; } = DeployManifest.Catalog().DefaultModel;

    // The price each catalog model is at, from Configuration's Models group; null means none was read, and Model Rates uses the catalog's list prices.
    public IReadOnlyList<ModelRateSetting>? ModelRates { get; init; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(TenantId))
            throw new InvalidOperationException("Tenant is required. Set it in the Deploy header.");

        if (string.IsNullOrWhiteSpace(SubscriptionId))
            throw new InvalidOperationException("Subscription is required. Set it in the Deploy header.");

        if (string.IsNullOrWhiteSpace(Timestamp))
            throw new InvalidOperationException("Timestamp is required. Use Generate for a new deployment, or enter an existing timestamp to resume one.");

        if (string.IsNullOrWhiteSpace(Location))
            throw new InvalidOperationException("Location is required. Set azureRegion in appsettings.json.");
    }
}
