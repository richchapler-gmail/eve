using System;
using System.Collections.Generic;
using System.Linq;


namespace maas.Deploy;

public static class DeployStepManifest
{
    private static readonly HashSet<string> ManifestlessStepIds = new(StringComparer.Ordinal)
    {
        "azure-call-handler-code",
        "data-explorer-event-hub-connection",
        // The export's parts are children of the cluster and the storage account, whose settings those rows declare.
        DeployDataExplorerExport.StepId,
        // A child of the database with no setting of its own: its check is its tag, the script's hash.
        DeployDataExplorerSchema.StepId,
        DeployModelRates.StepId,
        // Rows copied from another instance, whose tables and their policies the schema declares.
        DeployDataExplorerCopy.StepId,
        // Built on this machine, not deployed to Azure, so there is no Azure setting to declare.
        DeployDesktopPackage.StepId,
        // Copies the desktop vault's secrets, whose settings the vault's own rows declare.
        DeployGitHubDeployAnthropicKeys.StepId,
        // The desktop's own rows' work for the instance GitHub deploys, declared under that work's id.
        "github-deploy-application-registration",
        "github-deploy-key-vault",
        "github-deploy-eve-users"
    };

    private const string GitHubDeployRoleAssignmentStepPrefix = "github-deploy-role-assignment-";

    private const string FoundryModelStepPrefix = "microsoft-foundry-model-";

    private const string RoleAssignmentStepPrefix = "role-assignment-";

    public static IReadOnlyList<PermanentSetting> SettingsFor(string stepId, DeployContext context)
        => IsManifestless(stepId)
            ? Array.Empty<PermanentSetting>()
            : DeployManifest.SettingsFor(stepId, context);

    public static IReadOnlyList<PermanentGrant> GrantsFor(string stepId, DeployContext context)
        => IsManifestless(stepId)
            ? Array.Empty<PermanentGrant>()
            : DeployManifest.GrantsFor(stepId, context);

    public static bool IsManifestless(string stepId)
        => ManifestlessStepIds.Contains(stepId) ||
           stepId.StartsWith(FoundryModelStepPrefix, StringComparison.Ordinal) ||
           // A role assignment row's grants are declared on the resources they are made on, under its own id as grantedBy.
           stepId.StartsWith(RoleAssignmentStepPrefix, StringComparison.Ordinal) ||
           stepId.StartsWith(GitHubDeployRoleAssignmentStepPrefix, StringComparison.Ordinal) ||
           // A table or function row is declared by its own commands, which its check reads back.
           stepId.StartsWith(DeployDataExplorerTable.StepIdPrefix, StringComparison.Ordinal) ||
           stepId.StartsWith(DeployDataExplorerFunction.StepIdPrefix, StringComparison.Ordinal);

    public static IReadOnlyList<string> FindUndeclaredSteps(IEnumerable<string> stepIds, DeployContext context)
    {
        var undeclared = new List<string>();

        foreach (string stepId in stepIds.Distinct(StringComparer.Ordinal))
        {
            if (IsManifestless(stepId))
                continue;

            try
            {
                _ = DeployManifest.Resource(stepId, context);
            }
            catch (InvalidOperationException)
            {
                undeclared.Add(stepId);
            }
        }

        return undeclared;
    }
}
