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
using Azure.ResourceManager.Resources;
using maas.Diagnostics;


namespace maas.Deploy;

// One model deployment on the permanent Foundry account, configured by foundryModelDeployments, with one step per model so each can be deployed or retried alone.
// The version is resolved once at first create and preserved after; see ResolveVersionAsync.
public sealed class DeployMicrosoftFoundryModel : IDeployStep
{
    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly FoundryModelSpec _spec;

    public DeployMicrosoftFoundryModel(Func<string, TokenCredential> credentialFactory, FoundryModelSpec spec)
    {
        _credentialFactory = credentialFactory;
        _spec = spec;
    }

    // The step id prefix is minted here, and reconstructed by DeployResultFile, so the two must agree.
    public const string StepIdPrefix = "microsoft-foundry-model-";

    public string Id => $"{StepIdPrefix}{_spec.Name.ToLowerInvariant()}";

    public string Title => $"Microsoft Foundry Model: {_spec.Name}";

    // Foundry's own word for this is a DEPLOYMENT, which is also this application's word for the
    // whole run. The parenthesised deployment name is what tells the two apart on the row.
    public string ResourceType => $"Model Deployment ({_spec.Name})";

    public string Description => $"Deploys {_spec.ModelFormat}:{_spec.ModelName} as {_spec.Name} at {_spec.SkuName} capacity {_spec.Capacity}.";

    public DeployTarget Target => DeployTarget.Permanent;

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
                "deploy the permanent resource group step; the model deployment lives inside it");

            if (!group.Found)
                return group.Unread!;

            var account = await DeployProbe.ReadAsync(
                () => group.Value!.GetCognitiveServicesAccounts().GetAsync(context.FoundryAccountName, cancellationToken: cancellationToken),
                $"GET {groupName}/accounts/{context.FoundryAccountName}",
                $"account {context.FoundryAccountName}",
                "deploy the Microsoft Foundry step; the model is deployed onto that account");

            if (!account.Found)
                return account.Unread!;

            // Reads the deployment rather than testing for it, because capacity is reconciled here anyway and a refusal must not read as never deployed.
            var deployment = await DeployProbe.ReadAsync(
                () => account.Value!.GetCognitiveServicesAccountDeployments().GetAsync(_spec.Name, cancellationToken: cancellationToken),
                $"GET {context.FoundryAccountName}/deployments/{_spec.Name}",
                _spec.Name,
                $"deploy this step to deploy {_spec.ModelName} as {_spec.Name}");

            if (!deployment.Found)
                return deployment.Unread!;

            var data = deployment.Value!.Data;
            var model = data.Properties?.Model;

            int? capacity = data.Sku?.Capacity;
            string? format = model?.Format;
            string? name = model?.Name;
            string version = model?.Version ?? "unknown";

            // The declared intent is appsettings.json's foundryModelDeployments, not the manifest, which would have to restate a per-model list.
            // The version is reported rather than compared, because a blank one was resolved at first create and a pin near retirement is otherwise invisible.
            var differences = new List<string>();

            if (!string.Equals(format, _spec.ModelFormat, StringComparison.OrdinalIgnoreCase))
                differences.Add($"format is {format ?? "unset"}, configured {_spec.ModelFormat}");

            if (!string.Equals(name, _spec.ModelName, StringComparison.OrdinalIgnoreCase))
                differences.Add($"model is {name ?? "unset"}, configured {_spec.ModelName}");

            if (capacity != _spec.Capacity)
                differences.Add($"capacity is {capacity?.ToString() ?? "unknown"}, configured {_spec.Capacity}");

            string[] evidence =
            [
                $"GET {context.FoundryAccountName}/deployments/{_spec.Name} -> 200",
                $"format={format ?? "unset"}, configured {_spec.ModelFormat}",
                $"model={name ?? "unset"}, configured {_spec.ModelName}",
                $"capacity={capacity?.ToString() ?? "unknown"}, configured {_spec.Capacity}",
                $"version={version}, {(string.IsNullOrWhiteSpace(_spec.ModelVersion) ? "resolved at first create and preserved since" : $"pinned to {_spec.ModelVersion.Trim()} in appsettings.json")}"
            ];

            return (differences.Count == 0
                ? DeployStepPresence.Exists($"{_spec.Name} at capacity {_spec.Capacity}, version {version}")
                : DeployStepPresence.Differs($"{_spec.Name} - {string.Join("; ", differences)}")).Showing(evidence);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var armClient = new ArmClient(credential, context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);

            try
            {
                return await DeployWhenTheAccountIsFreeAsync(subscription, context, log, cancellationToken);
            }
            catch (RequestFailedException ex) when (IsInsufficientQuota(ex))
            {
                // Quota is per model per region and survives deleting the resource group until the soft-deleted account is purged, so reclaim it and retry.
                log.Detail($"Not enough {_spec.ModelName} quota for capacity {_spec.Capacity}; looking for soft-deleted Foundry resources holding it.");

                int purged = await PurgeSoftDeletedAccountsAsync(subscription, context, log, cancellationToken);
                if (purged == 0)
                    return QuotaFailure(ex, log, purgedAny: false);

                log.Step($"Retrying {_spec.Name} now that {Plural(purged, "soft-deleted Foundry resource")} released quota");

                try
                {
                    return await DeployWhenTheAccountIsFreeAsync(subscription, context, log, cancellationToken);
                }
                catch (RequestFailedException retry) when (IsInsufficientQuota(retry))
                {
                    return QuotaFailure(retry, log, purgedAny: true);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"Model deployment {_spec.Name} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"Model deployment {_spec.Name} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    // Deploy All runs the model rows and Foundry Project together, and the account takes one change at a time;
    // the others are refused with RequestConflict, which clears when the change in flight finishes.
    internal const int AccountBusyAttempts = 8;

    internal static readonly TimeSpan AccountBusyWait = TimeSpan.FromSeconds(15);

    internal static bool IsAccountBusy(RequestFailedException ex)
        => ex.Status == 409 && string.Equals(ex.ErrorCode, "RequestConflict", StringComparison.OrdinalIgnoreCase);

    private async Task<DeployStepResult> DeployWhenTheAccountIsFreeAsync(
        SubscriptionResource subscription, DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await DeployAsync(subscription, context, log, cancellationToken);
            }
            catch (RequestFailedException ex) when (IsAccountBusy(ex) && attempt < AccountBusyAttempts)
            {
                log.Detail($"The Foundry account is busy with another change; trying {_spec.Name} again in {AccountBusyWait.TotalSeconds:0}s (attempt {attempt + 1} of {AccountBusyAttempts}).");
                await Task.Delay(AccountBusyWait, cancellationToken);
            }
        }
    }

    private async Task<DeployStepResult> DeployAsync(
        SubscriptionResource subscription,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        string accountName = context.FoundryAccountName;
        var resourceGroup = await subscription.GetResourceGroupAsync(context.PermanentResourceGroupName, cancellationToken);

        var accounts = resourceGroup.Value.GetCognitiveServicesAccounts();
        if (!await accounts.ExistsAsync(accountName, cancellationToken: cancellationToken))
            throw new InvalidOperationException($"Foundry account {accountName} does not exist in {context.PermanentResourceGroupName}. Run the Microsoft Foundry step first.");

        var account = await accounts.GetAsync(accountName, cancellationToken: cancellationToken);
        var deployments = account.Value.GetCognitiveServicesAccountDeployments();

        if (await deployments.ExistsAsync(_spec.Name, cancellationToken: cancellationToken))
        {
            var existing = await deployments.GetAsync(_spec.Name, cancellationToken: cancellationToken);
            return await ReconcileCapacityAsync(deployments, existing.Value, log, cancellationToken);
        }

        string version = await ResolveVersionAsync(account.Value, log, cancellationToken);

        log.Step($"Creating model deployment {_spec.Name} ({_spec.ModelFormat}:{_spec.ModelName}:{version})");

        var data = new CognitiveServicesAccountDeploymentData
        {
            Sku = new CognitiveServicesSku(_spec.SkuName) { Capacity = _spec.Capacity },
            Properties = new CognitiveServicesAccountDeploymentProperties
            {
                Model = new CognitiveServicesAccountDeploymentModel
                {
                    Format = _spec.ModelFormat,
                    Name = _spec.ModelName,
                    Version = version
                }
            }
        };

        var operation = await deployments.CreateOrUpdateAsync(WaitUntil.Completed, _spec.Name, data, cancellationToken);

        log.Success($"Model deployment ready: {_spec.Name}");
        log.Detail(operation.Value.Id.ToString());

        return Describe(
            operation.Value.Id.ToString(),
            $"{_spec.ModelFormat}:{_spec.ModelName}:{version}",
            _spec.Capacity,
            "created");
    }

    // Kept as a guard that should stop firing: the account is permanent, so this is reached only from an InsufficientQuota failure.
    // Purging is irreversible, so it is scoped to accounts this app named itself by prefix and never the account being deployed to.
    private static async Task<int> PurgeSoftDeletedAccountsAsync(
        SubscriptionResource subscription,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        string prefix = context.FoundryAccountPrefix;
        if (string.IsNullOrWhiteSpace(prefix))
        {
            log.Detail("No Foundry account prefix is configured, so no soft-deleted resource can be identified as ours to purge.");
            return 0;
        }

        var candidates = new List<CognitiveServicesDeletedAccountResource>();

        log.Step($"Scanning the subscription for soft-deleted Foundry resources named '{prefix}*'");

        await foreach (var deleted in subscription.GetDeletedAccountsAsync(cancellationToken))
        {
            string name = deleted.Id.Name;

            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            if (string.Equals(name, context.FoundryAccountName, StringComparison.OrdinalIgnoreCase))
                continue;

            candidates.Add(deleted);
        }

        if (candidates.Count == 0)
        {
            log.Detail($"No soft-deleted Foundry resources named '{prefix}*' are holding quota.");
            return 0;
        }

        log.Step($"Purging {Plural(candidates.Count, "soft-deleted Foundry resource")} to reclaim quota");

        int purged = 0;
        int index = 0;
        foreach (var deleted in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            index++;

            // Announced before each purge because it is a long-running operation and this is the audit trail for an irreversible delete.
            log.Step($"Purging {deleted.Id.Name} ({index} of {candidates.Count})");

            try
            {
                await deleted.DeleteAsync(WaitUntil.Completed, cancellationToken);
                purged++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // One resource refusing to purge should not stop the others from freeing quota.
                log.Detail($"Could not purge {deleted.Id.Name}: {ex.Message}");
            }
        }

        return purged;
    }

    private DeployStepResult QuotaFailure(RequestFailedException ex, IDeployStepLog log, bool purgedAny)
    {
        string message = purgedAny
            ? $"Not enough {_spec.ModelName} quota for capacity {_spec.Capacity}, even after purging soft-deleted Foundry resources. Lower the capacity in appsettings.json and raise it later, or request a quota increase."
            : $"Not enough {_spec.ModelName} quota for capacity {_spec.Capacity}, and no soft-deleted Foundry resources of ours were holding any to reclaim. Lower the capacity in appsettings.json and raise it later, or request a quota increase.";

        log.Error(message);
        log.Detail(ex.Message);
        return DeployStepResult.Failed(message);
    }

    private static bool IsInsufficientQuota(RequestFailedException ex)
        => string.Equals(ex.ErrorCode, "InsufficientQuota", StringComparison.OrdinalIgnoreCase);

    private static string Plural(int count, string noun)
        => count == 1 ? $"{count} {noun}" : $"{count} {noun}s";

    // An existing deployment is reconciled rather than left alone, so capacity can be raised later:
    // deploy small while quota is tight, then re-run the step once quota frees up.
    private async Task<DeployStepResult> ReconcileCapacityAsync(
        CognitiveServicesAccountDeploymentCollection deployments,
        CognitiveServicesAccountDeploymentResource existing,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var model = existing.Data.Properties?.Model;
        int? currentCapacity = existing.Data.Sku?.Capacity;
        string modelText = $"{model?.Format}:{model?.Name}:{model?.Version}";

        if (currentCapacity == _spec.Capacity)
        {
            log.Detail($"Model deployment {_spec.Name} already exists at capacity {_spec.Capacity}; reusing it.");
            return Describe(existing.Id.ToString(), modelText, _spec.Capacity, "unchanged");
        }

        log.Step($"Updating {_spec.Name} capacity from {currentCapacity?.ToString() ?? "unknown"} to {_spec.Capacity}");

        var data = new CognitiveServicesAccountDeploymentData
        {
            Sku = new CognitiveServicesSku(_spec.SkuName) { Capacity = _spec.Capacity },
            Properties = new CognitiveServicesAccountDeploymentProperties
            {
                Model = new CognitiveServicesAccountDeploymentModel
                {
                    Format = model?.Format ?? _spec.ModelFormat,
                    Name = model?.Name ?? _spec.ModelName,
                    Version = model?.Version
                }
            }
        };

        var operation = await deployments.CreateOrUpdateAsync(WaitUntil.Completed, _spec.Name, data, cancellationToken);
        log.Success($"Model deployment capacity updated: {_spec.Name} is now {_spec.Capacity}");

        return Describe(
            operation.Value.Id.ToString(),
            modelText,
            _spec.Capacity,
            currentCapacity is null ? "set" : $"raised from {currentCapacity}");
    }

    private DeployStepResult Describe(string id, string model, int capacity, string capacityNote)
        => DeployStepResult.Ok(
            _spec.Name,
            new Dictionary<string, string>
            {
                ["Name"] = _spec.Name,
                ["Model"] = model,
                ["Capacity"] = $"{capacity} ({capacityNote})",
                ["ID"] = id
            });

    // A blank modelVersion means whatever the account offers when the deployment is first created, then preserved by ReconcileCapacityAsync.
    // It is deliberately not a pin, which would need hand-maintenance against Azure's retirement schedule; the probe reports the deployed version instead.
    private async Task<string> ResolveVersionAsync(CognitiveServicesAccountResource account, IDeployStepLog log, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_spec.ModelVersion))
            return _spec.ModelVersion.Trim();

        log.Detail($"No modelVersion configured for {_spec.Name}; resolving the newest available version.");

        var candidates = new List<CognitiveServicesAccountModel>();
        await foreach (var model in account.GetModelsAsync(cancellationToken))
        {
            if (string.Equals(model.Format, _spec.ModelFormat, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(model.Name, _spec.ModelName, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(model.Version))
                candidates.Add(model);
        }

        string? version = candidates
            .OrderByDescending(model => model.Version, StringComparer.OrdinalIgnoreCase)
            .Select(model => model.Version)
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(version))
            throw new InvalidOperationException($"No available model matched format '{_spec.ModelFormat}' and name '{_spec.ModelName}'. Set foundryModelDeployments.modelVersion in appsettings.json to an available version.");

        log.Detail($"Resolved {_spec.ModelName} version {version}.");
        return version;
    }
}

public sealed record FoundryModelSpec(
    string Name,
    string ModelFormat,
    string ModelName,
    string? ModelVersion,
    string SkuName,
    int Capacity);
