using System;
using System.Collections.Generic;
using System.Linq;
using Azure.Core;


namespace maas.Deploy;

// What a caller supplies so a step can do its work: the desktop passes its sign-in and its saved settings, eve-deploy a workflow's sign-in and nothing saved.
public sealed record DeployStepServices(
    Func<string, TokenCredential> Credential,
    Func<string?> SignedInObjectId,
    Func<DeployContext> Context,
    Func<IReadOnlyList<FoundryModelSpec>> FoundryModels)
{
    public Action<ApplicationRegistration> SaveApplicationRegistration { get; init; } = _ => { };
    public DeployCapture<FoundryConnection> SaveFoundryConnection { get; init; } = _ => null;
    public DeployCapture<CallHandlerConnection> SaveCallHandlerConnection { get; init; } = _ => null;
    public DeployCapture<string> SaveDeclaredStorageAccountName { get; init; } = _ => null;
    public Func<string?> DeclaredStorageAccountName { get; init; } = () => null;
    public Func<string?> RunningBuild { get; init; } = () => null;
    public Func<IReadOnlyList<WhatsNewRelease>> WhatsNew { get; init; } = () => [];

    // Who the gateway lists as its first administrator when that is not who is signed in, as on a GitHub run; null means the signed-in person.
    public Func<string?>? Administrator { get; init; }

    // The signed-in principal's application id, set only when it is a service principal, as GitHub's identity is; a person has none.
    public Func<string?> SignedInApplicationId { get; init; } = () => null;
}

// One manifest row and the steps that do its work: one for a declared row, one per table, function or model for a generated one.
public sealed record DeployCatalogEntry(DeployManifestStep Declared, IReadOnlyList<IDeployStep> Steps);

// Which class does each row's work, declared once so every eve-deploy run, on GitHub or the owner's device, builds the same steps.
// decision-the-deploy-manifest-declares-every-row
public static class DeployStepCatalog
{
    public static IReadOnlyList<DeployCatalogEntry> Build(DeployStepServices services)
    {
        var credential = services.Credential;
        var work = new Dictionary<string, Func<IDeployStep>>(StringComparer.Ordinal)
        {
            ["azure-application-registration"] = () => new DeployAzureApplicationRegistration(credential, services.SaveApplicationRegistration),
            [DeployEveUsers.StepId] = () => new DeployEveUsers(credential, services.SignedInObjectId),
            ["azure-permanent-resource-group"] = () => new DeployPermanentResourceGroup(credential, () => services.Context().PermanentResourceGroupName),
            ["azure-key-vault"] = () => new DeployKeyVault(credential, () => services.Context().KeyVaultName),
            ["azure-anthropic-key"] = () => new DeployAnthropicKey(credential, () => services.Context().KeyVaultName, () => services.Context().PermanentPrefix),
            ["azure-anthropic-admin-key"] = () => new DeployAnthropicAdminKey(credential, () => services.Context().KeyVaultName, () => services.Context().PermanentPrefix),
            ["azure-data-explorer"] = () => new DeployAzureDataExplorer(credential),
            [DeployDataExplorerCopy.StepId] = () => new DeployDataExplorerCopy(credential),
            ["data-explorer-event-hub-connection"] = () => new DeployDataExplorerEventHubConnection(credential),
            [DeployDataExplorerExport.StepId] = () => new DeployDataExplorerExport(credential),
            [DeployTestCopyLimits.StepId] = () => new DeployTestCopyLimits(credential),
            [DeployModelRates.StepId] = () => new DeployModelRates(credential),
            ["azure-data-factory"] = () => new DeployAzureDataFactory(credential),
            ["data-factory-costs-pipeline"] = () => new DeployDataFactoryCostsPipeline(credential),
            [DeployDataFactoryTrialPipeline.StepId] = () => new DeployDataFactoryTrialPipeline(credential),
            [DeployDataFactoryWakePipeline.StepId] = () => new DeployDataFactoryWakePipeline(credential),
            [DeployDataFactoryErrorsPipeline.StepId] = () => new DeployDataFactoryErrorsPipeline(credential),
            [DeployDataFactoryMedallionPipeline.StepId] = () => new DeployDataFactoryMedallionPipeline(credential),
            [DeployDataFactoryRedoPipeline.StepId] = () => new DeployDataFactoryRedoPipeline(credential),
            [DeployDataFactoryAskPipeline.StepId] = () => new DeployDataFactoryAskPipeline(credential),
            [DeployDataFactoryDeployPipeline.StepId] = () => new DeployDataFactoryDeployPipeline(credential),
            [DeployDataFactoryNightlyPipeline.StepId] = () => new DeployDataFactoryNightlyPipeline(credential),
            [DeployDataExplorerSchema.StepId] = () => new DeployDataExplorerSchema(credential),
            ["azure-event-hub"] = () => new DeployAzureEventHub(credential),
            [CheckGitHubDeployTrusts.StepId] = () => new CheckGitHubDeployTrusts(credential),
            [CheckGroupAccess.StepId] = () => new CheckGroupAccess(credential, () => services.Administrator?.Invoke()),
            [DeployGitHubDeployIdentity.StepId] = () => new DeployGitHubDeployIdentity(credential),
            [DeployGitHubDeployIdentity.TestCopyStepId] = () => new DeployGitHubDeployIdentity(credential),
            [DeployCustomRole.SharedGroupStepId] = () => new DeployCustomRole(credential, DeployCustomRole.SharedGroupStepId, DeployCustomRole.SharedGroup),
            [DeployCustomRole.DatabaseStepId] = () => new DeployCustomRole(credential, DeployCustomRole.DatabaseStepId, DeployCustomRole.Database),
            [DeployCustomRole.BackupSignerStepId] = () => new DeployCustomRole(credential, DeployCustomRole.BackupSignerStepId, DeployCustomRole.BackupSigner),
            [DeployBackupSigningKey.StepId] = () => new DeployBackupSigningKey(credential),
            [DeployBackupCertificate.StepId] = () => new DeployBackupCertificate(credential),
            [DeployGitHubDeployResourceGroup.StepId] = () => new DeployGitHubDeployResourceGroup(credential, services.SignedInObjectId),

            // The instance GitHub deploys gets what only a person may make; nothing of its is saved as the caller's own.
            ["github-deploy-application-registration"] = () => new DeployAzureApplicationRegistration(credential, _ => { }),
            ["github-deploy-eve-users"] = () => new DeployEveUsers(credential, services.SignedInObjectId),
            [DeployGitHubDeployAnthropicKeys.StepId] = () => new DeployGitHubDeployAnthropicKeys(credential),
            ["github-deploy-key-vault"] = () => new DeployKeyVault(credential, () => services.Context().ForGitHubDeploy().KeyVaultName),
            ["test-deploy-key-vault"] = () => new DeployKeyVault(credential, () => services.Context().AsTestDeploy().ForGitHubDeploy().KeyVaultName),
            [DeployAddUserPermission.StepId] = () => new DeployAddUserPermission(credential),
            [DeployAzureApiManagement.StepId] = () => new DeployAzureApiManagement(credential),
            [DeployApiManagementJobServer.StepId] = () => new DeployApiManagementJobServer(credential),
            [DeployApiManagementMcpServer.StepId] = () => new DeployApiManagementMcpServer(credential, services.Administrator ?? services.SignedInObjectId, services.RunningBuild, services.WhatsNew),
            ["microsoft-foundry"] = () => new DeployMicrosoftFoundry(credential, services.SaveFoundryConnection),
            ["microsoft-foundry-project"] = () => new DeployMicrosoftFoundryProject(credential),
            ["azure-call-handler-storage"] = () => new DeployAzureCallHandlerStorage(credential, services.DeclaredStorageAccountName, services.SaveDeclaredStorageAccountName),
            ["azure-call-handler"] = () => new DeployAzureCallHandler(credential, services.SaveCallHandlerConnection),
            ["azure-call-handler-code"] = () => new DeployAzureCallHandlerCode(credential),
            [DeployHearthKey.StepId] = () => new DeployHearthKey(credential),
            [DeployDesktopPackage.StepId] = () => new DeployDesktopPackage()
        };

        // Rows built from data rather than declared one by one: each table, each shared function, each configured model.
        var generated = new Dictionary<string, Func<IReadOnlyList<IDeployStep>>>(StringComparer.Ordinal)
        {
            ["data-explorer-tables"] = () => DataExplorerTables.Tables().Select(table => (IDeployStep)new DeployDataExplorerTable(credential, table.Name)).ToArray(),
            ["data-explorer-functions"] = () => DataExplorerTables.FunctionNames().Select(name => (IDeployStep)new DeployDataExplorerFunction(credential, name)).ToArray(),
            ["foundry-models"] = () => services.FoundryModels().Select(spec => (IDeployStep)new DeployMicrosoftFoundryModel(credential, spec)).ToArray()
        };

        var declared = DeployManifest.Steps();
        var rows = DeployManifest.StepsWithCopies(services.Context().TestCopies);
        var generatedSteps = declared
            .Where(step => step.Generate is not null)
            .ToDictionary(step => step.Id, step => generated.TryGetValue(step.Generate!, out var build)
                ? build()
                : throw new InvalidOperationException($"deploy-manifest.json asks to generate '{step.Generate}' and no code builds it."), StringComparer.Ordinal);

        var entries = new List<DeployCatalogEntry>();
        foreach (var (step, original, copy) in rows)
        {
            if (step.Generate is not null)
            {
                entries.Add(new DeployCatalogEntry(step, generatedSteps[step.Id]));
                continue;
            }

            // A row that the generated rows wait on names them by their titles here, because their titles come from data.
            var row = step.RequiredByGenerated.Count == 0
                ? step
                : step with { RequiredBy = [.. step.RequiredBy, .. step.RequiredByGenerated.SelectMany(id => generatedSteps[id]).Select(generatedStep => generatedStep.Title)] };

            // A test instance's row does its GitHub Deploy twin's work, so the two instances are made by one piece of code, and a further copy's row its first's.
            bool testOnly = IsTestOnly(original, declared);
            var twin = step.Instance == DeployManifestStep.TestDeployInstance && !testOnly ? TwinOf(original, declared) : null;
            var grantee = step.RoleAssignment is { } named ? RoleAssignmentGrantee.ForKey(named.Grantee, services.SignedInObjectId, services.SignedInApplicationId) : null;

            IDeployStep inner = step.RoleAssignment is { } assignment
                ? new DeployRoleAssignment(credential, testOnly && grantee!.Key != RoleAssignmentGrantee.TestCopyKey ? grantee.AtSharedParents() : grantee!, assignment.Resource)
                : work.TryGetValue(original.Id, out var build) || (twin is not null && work.TryGetValue(twin.Id, out build))
                    ? build()
                    : throw new InvalidOperationException($"deploy-manifest.json declares the row '{step.Id}' and no code does its work.");

            // A row for the instance GitHub deploys does its work against that instance, under its own id.
            if (step.Instance == DeployManifestStep.GitHubDeployInstance)
                inner = DeployInstanceStep.ForGitHubDeploy(step.Id, inner);
            else if (testOnly)
                inner = DeployInstanceStep.ForTestDeploy(step.Id, inner, asInstance: true, copy);
            else if (twin is not null)
                inner = DeployInstanceStep.ForTestDeploy(step.Id, inner, twin.Instance == DeployManifestStep.GitHubDeployInstance, copy);

            entries.Add(new DeployCatalogEntry(step, [new ManifestDeployStep(inner, row)]));
        }

        return entries;
    }

    // A test instance's row with no GitHub Deploy twin works on test alone, as the deploy identity's invoke role, which prod's registration must never hold.
    public static bool IsTestOnly(DeployManifestStep step, IReadOnlyList<DeployManifestStep> declared)
        => step.Instance == DeployManifestStep.TestDeployInstance
           && (step.RoleAssignment is not null || step.Id is DeployGitHubDeployIdentity.TestCopyStepId or DeployCustomRole.SharedGroupStepId or DeployCustomRole.DatabaseStepId)
           && declared.All(candidate => candidate.Id != TwinId(step));

    private static string TwinId(DeployManifestStep step) => step.Id.Replace("test-deploy", "github-deploy", StringComparison.Ordinal);

    // The GitHub Deploy row a test instance's row stands in for, named the same with test-deploy where it says github-deploy.
    public static DeployManifestStep TwinOf(DeployManifestStep step, IReadOnlyList<DeployManifestStep> declared)
    {
        string twinId = TwinId(step);
        return declared.FirstOrDefault(candidate => candidate.Id == twinId)
            ?? throw new InvalidOperationException($"deploy-manifest.json declares the test row '{step.Id}' and no row '{twinId}' does its work.");
    }

    // Every step in manifest order, generated ones in place, as a run selects them.
    public static IReadOnlyList<IDeployStep> Steps(IReadOnlyList<DeployCatalogEntry> entries)
        => entries.SelectMany(entry => entry.Steps).ToArray();
}
