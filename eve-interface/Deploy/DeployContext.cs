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
    // decision-github-deploys-a-second-instance-beside-the-desktops
    public string GitHubDeployPrefix { get; init; } = "eve";

    // The storage account name declared for that instance, since a storage name is unique across Azure and cannot be composed.
    public string? GitHubDeployStorageAccountName { get; init; }

    // The group's name when it is not the prefix, as for the GitHub deploy's instance, whose group is eve while names that are global take another prefix.
    public string? DeclaredResourceGroupName { get; init; }

    public string? GitHubDeployDeclaredResourceGroupName { get; init; }

    // The instance this one replaces, as appsettings.json's copyFrom names it, whose keys and tables the person's rows copy in; null when there is none.
    // Its names are declared, not composed, since an older instance can be named by an older rule. decision-an-instance-is-filled-by-one-copy-from-the-one-it-replaces
    public CopySource? CopyFrom { get; init; }

    public string GitHubDeployResourceGroupName
        => GitHubDeployDeclaredResourceGroupName ?? AzureResourceNaming.Compose(AzureResourceKind.ResourceGroup, GitHubDeployPrefix);

    // The test instance a dated branch deploys to, read from appsettings.json's testDeploy, so the desktop can make for it what only a person can,
    // as it does for the GitHub deploy's. decision-a-test-instance-shares-prods-billed-parents
    public string TestDeployPrefix { get; init; } = "evetest";
    public string? TestDeployStorageAccountName { get; init; }
    public string? TestDeployDeclaredResourceGroupName { get; init; }
    public string? TestDeploySharedParentsPrefix { get; init; }
    public string? TestDeploySharedParentsResourceGroupName { get; init; }

    // The further test copies, each a name such as test02 in appsettings.json's testCopies: its prefix, group and database are its own, and it uses the
    // first copy's storage account, network and endpoint, which are billed by the account. decision-test-copies-share-one-storage-account
    public IReadOnlyList<string> TestCopies { get; init; } = [];

    // This context as that further copy, or null for a name nobody declared, so a mistyped one never deploys over another.
    public DeployContext? AsTestCopy(string name)
        => !TestCopies.Contains(name, StringComparer.Ordinal) || string.IsNullOrWhiteSpace(TestDeployDeclaredResourceGroupName) ? null : AsTestDeploy() with
        {
            GitHubDeployPrefix = TestCopyPrefix(name),
            GitHubDeployDeclaredResourceGroupName = $"{TestCopyPrefix(name)}rg",
            SharedStoragePrefix = TestDeployPrefix,
            SharedStorageResourceGroupName = TestDeployDeclaredResourceGroupName
        };

    // Every test copy's group, the first unnamed and then each further one by its name, for what reads their bills; empty where there is none.
    // Only the live eve names the further ones, since a copy would lead their names with its own.
    public IReadOnlyList<(string? Name, string Group)> TestCopyGroups()
        => TestDeployDeclaredResourceGroupName?.Trim() is { Length: > 0 } first
            ? [(null, first), .. SharesParents ? [] : TestCopies.Select(name => ((string?)name, AsTestCopy(name)!.GitHubDeployDeclaredResourceGroupName!))]
            : [];

    // Every test copy whose parents are this instance's, each as its own deploy sees itself, for what only this instance may write for them; none on a copy.
    public IReadOnlyList<DeployContext> TestCopyContexts()
        => SharesParents ? [] : TestCopyGroups()
            .Select(copy => (copy.Name is null ? AsTestDeploy() : AsTestCopy(copy.Name)!).ForGitHubDeploy())
            .Where(copy => copy.ParentPrefix == PermanentPrefix)
            .ToArray();

    // eve before the copy's name, as evetest is, since a key vault's name is every customer's.
    private string TestCopyPrefix(string name) => $"{GitHubDeployPrefix}{name}";

    // This context with the test instance in the GitHub deploy's place, so a GitHub Deploy row's work run against it makes the test instance's
    // piece; its parents are the instance it shares, prod's unless testDeploy names another.
    public DeployContext AsTestDeploy()
        => this with
        {
            GitHubDeployPrefix = TestDeployPrefix,
            GitHubDeployStorageAccountName = TestDeployStorageAccountName,
            GitHubDeployDeclaredResourceGroupName = TestDeployDeclaredResourceGroupName,
            SharedParentsStorageAccountName = GitHubDeployStorageAccountName,
            SharedParentsPrefix = TestDeploySharedParentsPrefix ?? GitHubDeployPrefix,
            SharedParentsResourceGroupName = TestDeploySharedParentsResourceGroupName ?? GitHubDeployResourceGroupName
        };

    // The registration's client id and the Eve Users group's id when the caller knows them without the directory, as GitHub's run does from its group's tags;
    // null means each step asks the directory as the person it signs in as.
    public string? ApplicationClientId { get; init; }
    public string? EveUsersGroupId { get; init; }

    // The tenant's default domain, from the same tags, where add_user makes an account's address; null until the person's run has written it.
    public string? DefaultDomain { get; init; }

    // Whether the test copy already added its one pretend person and had them deleted, from the same tags.
    public bool AddUserTried { get; init; }

    // The instance whose hourly-billed parents this one shares, the gateway, the Event Hub namespace and the Data Explorer cluster, and the group
    // they live in; null when this instance owns its own, as prod does. decision-a-test-instance-shares-prods-billed-parents
    public string? SharedParentsPrefix { get; init; }
    public string? SharedParentsResourceGroupName { get; init; }
    public string? SharedParentsStorageAccountName { get; init; }

    public bool SharesParents => !string.IsNullOrWhiteSpace(SharedParentsPrefix);

    // Set only by main's own deploy, which writes a test copy's front door for it.
    public bool MainWritesFrontDoor { get; init; }

    // Whoever may write one policy on a gateway acts as that gateway, so a copy never writes its own APIs, tools, policies or named values on the
    // shared one. decision-main-writes-every-copys-front-door
    public bool WritesFrontDoor => !SharesParents || MainWritesFrontDoor;

    // A test instance starts no trigger, so it runs no job and costs nothing until a person asks it something.
    public bool RunsSchedules => !SharesParents;

    // The test copy whose storage account and network this one uses, and its group; null when they are its own.
    public string? SharedStoragePrefix { get; init; }
    public string? SharedStorageResourceGroupName { get; init; }

    public bool SharesStorage => !string.IsNullOrWhiteSpace(SharedStoragePrefix);

    // The instance the storage account and the network belong to, this one unless it shares another's.
    public DeployContext StorageHome()
        => SharesStorage ? this with { PermanentPrefix = SharedStoragePrefix!.Trim(), DeclaredResourceGroupName = SharedStorageResourceGroupName, SharedStoragePrefix = null, SharedStorageResourceGroupName = null } : this;

    // A container in the storage account: its plain name where the account is this instance's own, led by the prefix where it is shared, or one
    // copy would run another's code. decision-test-copies-share-one-storage-account
    public string ContainerPrefix => SharesStorage ? PermanentPrefix : string.Empty;
    public string ContainerName(string name) => maas.Data.StorageContainers.Named(name, ContainerPrefix);

    // The prefix and group the three parents are named from and found in: the sharing instance's when this one shares, otherwise its own.
    public string ParentPrefix => SharesParents ? SharedParentsPrefix!.Trim() : PermanentPrefix;
    public string ParentResourceGroupName => SharesParents && !string.IsNullOrWhiteSpace(SharedParentsResourceGroupName) ? SharedParentsResourceGroupName!.Trim() : PermanentResourceGroupName;

    // The sharing instance as this context, where what both instances use lives, as the one GitHub deploy identity does; itself when it shares nothing.
    public DeployContext SharedParentsHome()
        => SharesParents ? this with { PermanentPrefix = ParentPrefix, DeclaredResourceGroupName = ParentResourceGroupName } : this;

    // The live eve whole, whichever instance this is, so a copy's try can ask what she declares and not what the copy does.
    public DeployContext LiveEve()
        => !SharesParents ? this : (this with
        {
            GitHubDeployPrefix = ParentPrefix,
            GitHubDeployDeclaredResourceGroupName = ParentResourceGroupName,
            GitHubDeployStorageAccountName = SharedParentsStorageAccountName,
            SharedParentsPrefix = null,
            SharedParentsResourceGroupName = null,
            SharedStoragePrefix = null,
            SharedStorageResourceGroupName = null
        }).ForGitHubDeploy();

    // This context aimed at the GitHub deploy's instance: every name composes from its prefix, and its group and storage are the ones declared for it.
    public DeployContext ForGitHubDeploy()
        => this with { PermanentPrefix = GitHubDeployPrefix, DeclaredStorageAccountName = GitHubDeployStorageAccountName, DeclaredResourceGroupName = GitHubDeployResourceGroupName };

    // Permanent: the Entra registration eve authenticates as, named for the instance's prefix, since directory names are not global and are not Azure resources.
    // Matches {permanentPrefix}{appRegistrationPrefix} in deploy-manifest.json so the two cannot drift.
    public string ApplicationRegistrationName => $"{PermanentPrefix}{AppRegistrationPrefix}";

    // Permanent: the account the app and the models hang off, so the host, the model quota and the grants stay stable across deploys.
    // The project and the model deployments live on the account, so they follow it.
    public string FoundryAccountName => $"{PermanentPrefix}{FoundryAccountPrefix}";

    // Permanent, all five, and named for their type rather than their consumer, so no caller's route to the functions ever has to be repointed.
    // The storage account is named for what it is because it is shared: Functions keeps its own containers and anything added later brings its own.
    public string CallHandlerName => $"{PermanentPrefix}{AzureResourceCodes.FunctionApp}";

    public string CallHandlerPlanName => $"{PermanentPrefix}{AzureResourceCodes.AppServicePlan}";

    // The private network the Function App reaches storage through, because tenant policy forces the storage account's publicNetworkAccess to Disabled.
    public string CallHandlerVnetName => $"{PermanentPrefix}{AzureResourceCodes.VirtualNetwork}";

    // One endpoint, for blob, because the app runs without reaching queues or tables; so it needs no sub-resource suffix.
    public string CallHandlerPrivateEndpointName => $"{PermanentPrefix}{AzureResourceCodes.PrivateEndpoint}";

    // decision-secrets-are-referenced-never-copied
    public string KeyVaultName
        => AzureResourceNaming.Compose(AzureResourceKind.KeyVault, PermanentPrefix, AzureResourceCodes.KeyVault);

    // The data-plane address, the name lowercased into a DNS label with one trailing slash because the Key Vault SDK is particular about it.
    // Derived, never declared, so the desktop and the functions cannot read different vaults.
    public string KeyVaultUri => $"https://{KeyVaultName.ToLowerInvariant()}.vault.azure.net/";

    // The factory the pipelines run in, permanent so its identity, and every grant and allow-list entry made to it, survive a deploy.
    // Globally unique like a vault; composed from the prefix like every other name, so a taken name is changed by changing the prefix.
    public string DataFactoryName
        => AzureResourceNaming.Compose(AzureResourceKind.DataFactory, PermanentPrefix, AzureResourceCodes.DataFactory);

    // The storage account the call handler uses, as declared by a person.
    // Empty rather than composed when nothing is declared, because a composed name can belong to a stranger; absent is better than a guess.
    public string CallHandlerStorageName => DeclaredStorageAccountName?.Trim() ?? string.Empty;

    // The one name this engine cannot compose: storage account names are unique across all of Azure, so a person declares it and the deploy creates or adopts it.
    // See decision-the-storage-account-is-created-under-the-declared-name. Null until declared, which the step reports as awaiting a person.
    public string? DeclaredStorageAccountName { get; init; }

    // API Management requires an owner's name and address; declared in the local settings file, never tracked, and the person deploying when not declared.
    public string? PublisherName { get; init; }
    public string? PublisherEmail { get; init; }

    // Hearth's certificate, base64, the only key its door trusts; declared by the owner alone, in the local settings file.
    public string? TrustedDeviceCertificate { get; init; }

    // The owner's public backup certificate, base64, which his nightly copy is locked to; declared by him alone, in the local settings file.
    public string? BackupCertificate { get; init; }

    // The settings file of the owner's own clone when a person's run read a certificate from it, so its row can say where it looked.
    public string? OwnerSettingsFile { get; init; }

    // The catalog's default family's newest model at the time the context is built, which Deploy All writes for the function app,
    // because it does not read the manifest. decision-the-model-catalog-declares-the-choices-and-their-prices
    public string BaselineModel { get; init; } = DeployManifest.Catalog().DefaultModel;

    // The models the summary jobs run on, from the catalog's summaryFamilies, which Deploy All writes for the function app for the same reason.
    public string RestateModel { get; init; } = DeployManifest.Catalog().RestateModel;
    public string SummarizeModel { get; init; } = DeployManifest.Catalog().SummarizeModel;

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

// An older instance named by its prefix, which names its secrets, and its vault and Data Explorer as they are.
public sealed record CopySource(string Prefix, string? KeyVault, string? DataExplorerUri, string? Database);
