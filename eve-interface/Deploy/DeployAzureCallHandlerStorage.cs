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
using maas.Diagnostics;


namespace maas.Deploy;

// The storage account the call handler publishes its package into, created under the declared name when it is missing and adopted when it is there:
// decision-the-storage-account-is-created-under-the-declared-name.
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

    public DeployStepKind Kind => DeployStepKind.Automated;

    // Only the name is a person's: unique across all of Azure, so it is declared, and a name someone else holds is reported rather than guessed around.
    public string? ManualInstruction => null;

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

            string group = context.StorageHome().PermanentResourceGroupName;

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

            string container = context.ContainerName(DeploymentContainerName);
            var settings = DeployManifest.SettingsFor(Id, context);
            var observed = Observe(account.Value!.Data);
            var verdict = PermanentResourceCheck.Evaluate(observed, settings);

            bool hasContainer = await HasDeploymentContainerAsync(account.Value!, container, cancellationToken);

            string[] evidence = new[]
                {
                    $"GET {group}/storageAccounts/{declared} -> 200",
                    $"loaded {LogDetail.Plural(settings.Count, "manifest setting")} for {Id}",
                    hasContainer
                        ? $"the {container} container is present"
                        : $"the {container} container is MISSING, so Flex Consumption has nowhere to read its package from"
                }
                .Concat(PermanentResourceCheck.Explain(observed, settings))
                .ToArray();

            if (!hasContainer)
                return DeployStepPresence
                    .Differs($"{declared} has no {container} container")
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

            // The account is the first Microsoft.Storage resource, and an unregistered subscription answers its reads with SubscriptionNotFound.
            await DeployResourceProvider.EnsureRegisteredAsync(subscription, DeployResourceProvider.Storage, log, cancellationToken);
            var resourceGroup = await subscription.GetResourceGroupAsync(context.StorageHome().PermanentResourceGroupName, cancellationToken);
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
            catch (RequestFailedException ex) when (ex.Status == 404 && !context.SharesStorage)
            {
                // Created under the declared name only; a name another subscription holds is said plainly, so a person picks the next one.
                // Asking needs a subscription-wide read, which a deploy scoped to its group lacks; the create then says plainly if the name is taken.
                StorageAccountNameAvailabilityResult? availability = null;
                try
                {
                    availability = (await subscription.CheckStorageAccountNameAvailabilityAsync(new StorageAccountNameAvailabilityContent(declared!), cancellationToken)).Value;
                }
                catch (RequestFailedException refused) when (refused.Status == 403)
                {
                    log.Detail($"Whether {declared} is free could not be asked ({refused.ErrorCode}); creating it will say.");
                }

                if (availability is { IsNameAvailable: false })
                {
                    string taken =
                        $"The storage account name {declared} cannot be used: {availability.Message ?? availability.Reason?.ToString() ?? "it is not available"}. " +
                        $"Storage names are unique across all of Azure, so set storageAccountName in {DeclaredSettings.FileName} to another, " +
                        "3 to 24 lowercase letters and digits, and run this step again.";
                    log.Error(taken);
                    return DeployStepResult.Failed(taken);
                }

                log.Step($"Creating storage account {declared} in {context.PermanentResourceGroupName}");
                using var http = await DeployArmCredential.CreateClientAsync(_credentialFactory(context.TenantId), TimeSpan.FromMinutes(2), cancellationToken);
                var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(AccountTemplate), TemplateParameters(context, declared!));
                await ArmTemplateDeployment.DeployAsync(http, context, $"{declared}-account", body, TimeSpan.FromMinutes(10), log, cancellationToken);
                account = (await accounts.GetAsync(declared, cancellationToken: cancellationToken)).Value;
                log.Detail($"Created {declared}, Standard LRS general-purpose v2 in {context.Location}");
            }

            // Its settings are kept by the copy it belongs to; one that shares it makes a container there and changes nothing else.
            string reconciled = context.SharesStorage ? $"shared with {context.SharedStoragePrefix}" : await ReconcileAsync(account, context, log, cancellationToken);

            await EnsureDeploymentContainerAsync(account, context.ContainerName(DeploymentContainerName), log, cancellationToken);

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
                    ["Resource group"] = context.StorageHome().PermanentResourceGroupName,
                    ["Region"] = account.Data.Location.ToString(),
                    ["Redundancy"] = account.Data.Sku?.Name.ToString() ?? "unknown",
                    ["Container"] = context.ContainerName(DeploymentContainerName),
                    ["Reconciled"] = reconciled,
                    ["ID"] = account.Id.ToString()
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error("Reading the storage account was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"The storage account step failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    public const string AccountTemplate = "eve.Deploy.azure-storage-account.json";

    public static Dictionary<string, string> TemplateParameters(DeployContext context, string name) => new()
    {
        ["storageAccountName"] = name,
        ["location"] = context.Location
    };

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
        string container,
        CancellationToken cancellationToken)
    {
        var containers = account.GetBlobService().GetBlobContainers();
        return await containers.ExistsAsync(container, cancellationToken: cancellationToken);
    }

    private static async Task EnsureDeploymentContainerAsync(
        StorageAccountResource account,
        string container,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var containers = account.GetBlobService().GetBlobContainers();

        if (await containers.ExistsAsync(container, cancellationToken: cancellationToken))
        {
            log.Detail($"The {container} container already exists.");
            return;
        }

        log.Step($"Creating the {container} container");

        await containers.CreateOrUpdateAsync(
            WaitUntil.Completed,
            container,
            new BlobContainerData(),
            cancellationToken);
    }
}
