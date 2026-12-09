using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.ResourceManager;
using Azure.ResourceManager.Storage;
using Azure.ResourceManager.Storage.Models;


namespace maas.Deploy;

// The storage account the call handler publishes its package into, adopted and never created: eve-documentation/DECISIONS.md#decision-the-storage-account-is-adopted-never-created.
// This step reconciles settings and creates the package container; the role grants are the Role Assignment Call Handler Storage row, because the site's identity does not exist until the Call Handler step.
public sealed class DeployAzureCallHandlerStorage : IDeployStep
{
    // Flex Consumption reads its deployed package from this container and, unlike the classic plans,
    // does not create one for you.
    public const string DeploymentContainerName = "app-package";

    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<string?> _declaredReader;
    private readonly DeployCapture<string> _onAdopted;

    public DeployAzureCallHandlerStorage(
        Func<string, TokenCredential> credentialFactory,
        Func<string?> declaredReader,
        DeployCapture<string> onAdopted)
    {
        _credentialFactory = credentialFactory;
        _declaredReader = declaredReader;
        _onAdopted = onAdopted;
    }

    public string Id => "azure-call-handler-storage";

    public DeployStepKind Kind => DeployStepKind.Manual;

    // The constraints that cannot be fixed afterwards: name, region and group; redundancy and network access are reconciled by this step.
    public string? ManualInstruction =>
        "Create a Standard general-purpose v2 storage account by hand, then deploy this step to adopt it.\n\n" +
        "FIXED AT CREATION, so these are the ones to get right:\n" +
        "\u2022 Name: unique across ALL of Azure, 3-24 characters, lowercase letters and digits only. No dashes, no capitals. " +
        "The obvious names are taken, so expect to try a few.\n" +
        "\u2022 Resource group: it must be the permanent group, and it cannot be moved into one later without recreating it.\n" +
        "\u2022 Region: the same region as the rest of the deployment, and it cannot be changed afterwards.\n\n" +
        "RECONCILED BY THIS STEP, so they do not have to be right when you create it: redundancy, public network access, " +
        "secure transfer, minimum TLS version and blob public access.";

    // Blank when no account is declared, because then the step adopts whichever one it finds and there is nothing to expect.
    public string? ExpectedName(DeployContext context)
        => string.IsNullOrWhiteSpace(context.CallHandlerStorageName) ? null : context.CallHandlerStorageName;

    public string? DeployResultKey => "callHandlerStorageName";

    public string? PriorStateRead => "the storage account created by hand, and its settings";

    public DeployTarget Target => DeployTarget.Permanent;

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            string declared = context.CallHandlerStorageName;

            // Nothing declared is not the same as nothing there. The account may well exist; nobody
            // has said which one it is, and this step will not guess.
            if (string.IsNullOrWhiteSpace(declared))
                return DeployStepPresence
                    .Unknown("no storage account has been declared")
                    .Showing(
                        $"nothing is recorded in {DeclaredSettings.FileName} under storageAccountName",
                        "a storage account name is unique across all of Azure, so this engine cannot compose one",
                        "deploy this step: if the permanent group holds exactly one account it will adopt it, otherwise it will list what it found");

            var armClient = new ArmClient(_credentialFactory(context.TenantId), context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);

            string group = context.PermanentResourceGroupName;

            var resourceGroup = await DeployProbe.ReadAsync(
                () => subscription.GetResourceGroupAsync(group, cancellationToken),
                $"GET resourceGroups/{group}",
                $"resource group {group}",
                "deploy the permanent resource group step; the storage account is created inside it");

            if (!resourceGroup.Found)
                return resourceGroup.Unread!;

            var account = await DeployProbe.ReadAsync(
                () => resourceGroup.Value!.GetStorageAccounts().GetAsync(declared, cancellationToken: cancellationToken),
                $"GET {group}/storageAccounts/{declared}",
                declared,
                "create this storage account by hand, or correct the declared name; this step does not create one");

            if (!account.Found)
                return account.Unread!;

            var settings = DeployManifest.SettingsFor(Id, context);
            var observed = Observe(account.Value!.Data);
            var verdict = PermanentResourceCheck.Evaluate(observed, settings);

            bool hasContainer = await HasDeploymentContainerAsync(account.Value!, cancellationToken);

            string[] evidence = new[]
                {
                    $"GET {group}/storageAccounts/{declared} -> 200",
                    $"loaded {LogDetail.Plural(settings.Count, "manifest setting")} for {Id}",
                    hasContainer
                        ? $"the {DeploymentContainerName} container is present"
                        : $"the {DeploymentContainerName} container is MISSING, so Flex Consumption has nowhere to read its package from"
                }
                .Concat(PermanentResourceCheck.Explain(observed, settings))
                .ToArray();

            if (!hasContainer)
                return DeployStepPresence
                    .Differs($"{declared} has no {DeploymentContainerName} container")
                    .Showing(evidence);

            return (verdict.Outcome == PermanentResourceOutcome.PresentAndCorrect
                ? DeployStepPresence.Exists(declared)
                : DeployStepPresence.Differs($"{declared} - {verdict.Describe()}")).Showing(evidence);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            var armClient = new ArmClient(_credentialFactory(context.TenantId), context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);
            var resourceGroup = await subscription.GetResourceGroupAsync(context.PermanentResourceGroupName, cancellationToken);
            var accounts = resourceGroup.Value.GetStorageAccounts();

            string? declared = _declaredReader()?.Trim();

            if (string.IsNullOrWhiteSpace(declared))
            {
                var adopted = await AdoptAsync(accounts, context, log, cancellationToken);

                if (adopted == null)
                    return DeployStepResult.Failed("No storage account has been declared");

                declared = adopted;
            }

            log.Step($"Reading storage account {declared}");

            StorageAccountResource account;

            try
            {
                var read = await accounts.GetAsync(declared, cancellationToken: cancellationToken);
                account = read.Value;
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Not a create: this step cannot choose an available name, so falling through would fail on a collision or succeed under a name nobody picked.
                string missing =
                    $"The declared storage account {declared} does not exist in {context.PermanentResourceGroupName}. " +
                    "This step does not create storage accounts: the name is unique across all of Azure, so no name it picked " +
                    "could be guaranteed available. Create it by hand in that group, or correct storageAccountName in " +
                    $"{DeclaredSettings.FileName} if it was made under a different name.";

                log.Error(missing);
                return DeployStepResult.Failed(missing);
            }

            string reconciled = await ReconcileAsync(account, context, log, cancellationToken);

            await EnsureDeploymentContainerAsync(account, log, cancellationToken);

            // Recorded on every successful run so a name corrected in the portal is picked up, and the step fails if it cannot be recorded.
            // The name is declared, not discovered, so no later run can put it back.
            if (_onAdopted(declared!) is { } captureFailure)
            {
                log.Error(captureFailure);
                return DeployStepResult.Failed(captureFailure);
            }

            log.Success($"Storage account ready: {declared}");

            return DeployStepResult.Ok(
                declared!,
                new Dictionary<string, string>
                {
                    ["Name"] = declared!,
                    ["Resource group"] = context.PermanentResourceGroupName,
                    ["Region"] = account.Data.Location.ToString(),
                    ["Redundancy"] = account.Data.Sku?.Name.ToString() ?? "unknown",
                    ["Container"] = DeploymentContainerName,
                    ["Reconciled"] = reconciled,
                    ["ID"] = account.Id.ToString()
                });
        }
        catch (OperationCanceledException)
        {
            log.Error("Reading the storage account was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex)
        {
            log.Error($"The storage account step failed: {ex.Message}");
            return DeployStepResult.Failed(ex.Message);
        }
    }

    // A single account is adopted and named in the log; several are listed and the step stops, because picking the first would be a silent choice.
    private static async Task<string?> AdoptAsync(
        StorageAccountCollection accounts,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        log.Step($"No storage account is declared; looking in {context.PermanentResourceGroupName}");

        var found = new List<string>();

        await foreach (var candidate in accounts.GetAllAsync(cancellationToken))
        {
            if (candidate.Data.Name is { Length: > 0 } name)
                found.Add(name);
        }

        if (found.Count == 1)
        {
            log.Detail($"Adopting {found[0]}, the only storage account in {context.PermanentResourceGroupName}.");
            return found[0];
        }

        if (found.Count == 0)
        {
            log.Error(
                $"{context.PermanentResourceGroupName} holds no storage account, and this step does not create one. " +
                "A storage account name is unique across all of Azure, so no name this engine picked could be guaranteed " +
                "available. Create a Standard general-purpose v2 account in that group by hand, then run this step again — " +
                "it will adopt it without being told the name.");

            return null;
        }

        log.Error(
            $"{context.PermanentResourceGroupName} holds {found.Count} storage accounts ({string.Join(", ", found)}), " +
            $"so this step will not choose between them. Set storageAccountName in {DeclaredSettings.FileName} to the one the call handler " +
            "should publish into, then run this step again.");

        return null;
    }

    // Only the convergeable settings are written; guards are checked and never written, and region, kind and redundancy are recorded rather than imposed.
    private static async Task<string> ReconcileAsync(
        StorageAccountResource account,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var settings = DeployManifest.SettingsFor("azure-call-handler-storage", context);
        var verdict = PermanentResourceCheck.Evaluate(Observe(account.Data), settings);

        log.Detail($"Checking {LogDetail.Plural(settings.Count, "declared setting")}: {PermanentResourceCheck.Describe(settings)}");

        if (verdict.Outcome == PermanentResourceOutcome.PresentAndCorrect)
        {
            log.Detail("Every checked setting already matches; nothing was written.");
            return "nothing to change";
        }

        var convergeable = verdict.Divergences.Where(divergence => divergence.Setting.IsConvergeable).ToArray();
        var unconvergeable = verdict.Divergences.Where(divergence => !divergence.Setting.IsConvergeable).ToArray();

        foreach (var divergence in unconvergeable)
            log.Error($"Not converged, and cannot be: {divergence}");

        if (convergeable.Length == 0)
            return unconvergeable.Length == 0 ? "nothing to change" : $"{LogDetail.Plural(unconvergeable.Length, "difference")} reported, none convergeable";

        // Closing public network access here is safe though the private endpoint does not exist yet, because nothing in the deploy path writes blobs over the data plane.
        var patch = new StorageAccountPatch();

        foreach (var divergence in convergeable)
        {
            switch (divergence.Setting.Path)
            {
                case "properties.publicNetworkAccess":
                    patch.PublicNetworkAccess = StoragePublicNetworkAccess.Disabled;
                    break;

                case "properties.allowBlobPublicAccess":
                    patch.AllowBlobPublicAccess = false;
                    break;

                case "properties.supportsHttpsTrafficOnly":
                    patch.EnableHttpsTrafficOnly = true;
                    break;

                case "properties.minimumTlsVersion":
                    patch.MinimumTlsVersion = StorageMinimumTlsVersion.Tls1_2;
                    break;
            }

            log.Detail($"Converging {divergence}");
        }

        await account.UpdateAsync(patch, cancellationToken);

        return $"{LogDetail.Plural(convergeable.Length, "setting")} converged";
    }

    // A null observed value is how PermanentResourceCheck spells absent, so an unread property reports as unset rather than equal to nothing.
    internal static Dictionary<string, string?> Observe(StorageAccountData data)
        => new(StringComparer.OrdinalIgnoreCase)
        {
            ["kind"] = data.Kind?.ToString(),
            ["location"] = data.Location.ToString(),
            ["sku.name"] = data.Sku?.Name.ToString(),
            ["properties.publicNetworkAccess"] = data.PublicNetworkAccess?.ToString(),
            ["properties.allowBlobPublicAccess"] = data.AllowBlobPublicAccess?.ToString().ToLowerInvariant(),
            ["properties.allowSharedKeyAccess"] = data.AllowSharedKeyAccess?.ToString().ToLowerInvariant(),
            ["properties.supportsHttpsTrafficOnly"] = data.EnableHttpsTrafficOnly?.ToString().ToLowerInvariant(),
            ["properties.minimumTlsVersion"] = data.MinimumTlsVersion?.ToString()
        };

    private static async Task<bool> HasDeploymentContainerAsync(
        StorageAccountResource account,
        CancellationToken cancellationToken)
    {
        var containers = account.GetBlobService().GetBlobContainers();
        return await containers.ExistsAsync(DeploymentContainerName, cancellationToken: cancellationToken);
    }

    private static async Task EnsureDeploymentContainerAsync(
        StorageAccountResource account,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var containers = account.GetBlobService().GetBlobContainers();

        if (await containers.ExistsAsync(DeploymentContainerName, cancellationToken: cancellationToken))
        {
            log.Detail($"The {DeploymentContainerName} container already exists.");
            return;
        }

        log.Step($"Creating the {DeploymentContainerName} container");

        await containers.CreateOrUpdateAsync(
            WaitUntil.Completed,
            DeploymentContainerName,
            new BlobContainerData(),
            cancellationToken);
    }
}
