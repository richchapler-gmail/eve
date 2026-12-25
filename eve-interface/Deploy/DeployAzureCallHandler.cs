using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.ResourceManager;
using Azure.ResourceManager.AppService;
using Azure.ResourceManager.AppService.Models;
using Azure.ResourceManager.Models;
using Azure.ResourceManager.Resources;
using Azure.ResourceManager.Storage;
using Azure.ResourceManager.Storage.Models;
using maas.Diagnostics;


namespace maas.Deploy;

// Hosts the function app that runs Prepare, Enrich, fnGenerate and Transcribe as its own identity, still named the Call Handler from when it also answered calls.
// Flex Consumption scales to zero, and it is Linux-only, hence the linux site kind.
public sealed class DeployAzureCallHandler : IDeployStep
{
    // Flex Consumption's SKU. FC1 is the only tier it offers.
    private const string PlanSkuName = "FC1";
    private const string PlanSkuTier = "FlexConsumption";

    // Matches eve-functions.csproj. A mismatch here does not fail the deployment; it fails at runtime
    // when the host cannot load the worker, which is far less obvious.
    private const string RuntimeName = "dotnet-isolated";
    private const string RuntimeVersion = "8.0";

    // Where Flex Consumption keeps the deployed package, owned by the storage step which creates it.
    // Named here only to compose the package URI, so the two cannot disagree about the container.
    private const string DeploymentContainerName = DeployAzureCallHandlerStorage.DeploymentContainerName;

    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly DeployCapture<CallHandlerConnection> _onConnection;

    public DeployAzureCallHandler(
        Func<string, TokenCredential> credentialFactory,
        DeployCapture<CallHandlerConnection> onConnection)
    {
        _credentialFactory = credentialFactory;
        _onConnection = onConnection;
    }

    public string Id => "azure-call-handler";

    public string? DeployResultKey => "callHandlerName";

    // Permanent with the whole stack behind it: a timestamped app would change host name every deploy, and every client composes its routes from the host.
    // The five resources move together because the app runs on the plan and reaches storage through the endpoint in the network.
    public DeployTarget Target => DeployTarget.Permanent;

    public string? PriorStateRead => "the Function App, its plan, storage account, network and private endpoint";

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            var armClient = new ArmClient(_credentialFactory(context.TenantId), context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);

            // The permanent group, where the app, plan, storage account, network and private endpoint all live.
            // Reading the timestamped group would report the whole stack absent on every run.
            string group = context.PermanentResourceGroupName;

            // Read the group rather than ask whether it exists, so a refusal here does not read as never created.
            // This is the first link of the call chain the reader is sent to fix.
            var resourceGroupRead = await DeployProbe.ReadAsync(
                () => subscription.GetResourceGroupAsync(group, cancellationToken),
                $"GET resourceGroups/{group}",
                $"resource group {group}",
                "deploy the permanent resource group step; the Function App is created inside it");

            if (!resourceGroupRead.Found)
                return resourceGroupRead.Unread!;

            var site = await DeployProbe.ReadAsync(
                () => resourceGroupRead.Value!.GetWebSites().GetAsync(context.CallHandlerName, cancellationToken),
                $"GET {group}/sites/{context.CallHandlerName}",
                context.CallHandlerName,
                "deploy this step to create the Function App that runs Prepare, Enrich, fnGenerate and Transcribe");

            if (!site.Found)
                return site.Unread!;

            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(1), cancellationToken);

            var authentication = await ReadAuthenticationAsync(http, site.Value!.Id.ToString(), cancellationToken);
            string? clientId = (context.ApplicationClientId ?? await DeployAzureApplicationRegistration.ResolveApplicationIdAsync(credential, context.ApplicationRegistrationName, cancellationToken));

            var settings = DeployManifest.SettingsFor(Id, context);
            var observed = Observe(site.Value!.Data, settings, authentication.Body);
            var verdict = PermanentResourceCheck.Evaluate(observed, settings);

            // The registration-bound half of Easy Auth, which no manifest token can name.
            var faults = new List<string>();
            string authenticationEvidence;

            if (string.IsNullOrWhiteSpace(clientId))
            {
                faults.Add($"the application registration {context.ApplicationRegistrationName} was not found, so Easy Auth's client id, issuer and audiences cannot be compared");
                authenticationEvidence = $"authsettingsV2: {authentication.Detail}; no application registration to compare it against";
            }
            else
            {
                var differences = FunctionAppAuthentication.Differences(authentication.Body, context.TenantId, clientId);
                faults.AddRange(differences.Select(difference => "authsettingsV2 " + difference));
                authenticationEvidence = differences.Count == 0
                    ? $"authsettingsV2: {authentication.Detail}; validates tokens for {clientId} from {FunctionAppAuthentication.Issuer(context.TenantId)}"
                    : $"authsettingsV2: {authentication.Detail}; {LogDetail.Plural(differences.Count, "difference")} from what this step writes";
            }

            if (verdict.Outcome != PermanentResourceOutcome.PresentAndCorrect)
                faults.Insert(0, verdict.Describe());

            string[] evidence = new[]
                {
                    $"GET {group}/sites/{context.CallHandlerName} -> 200",
                    $"loaded {LogDetail.Plural(settings.Count, "manifest setting")} for {Id}",
                    authenticationEvidence
                }
                .Concat(PermanentResourceCheck.Explain(observed, settings))
                .ToArray();

            return (faults.Count == 0
                ? DeployStepPresence.Exists(context.CallHandlerName)
                : DeployStepPresence.Differs($"{context.CallHandlerName} - {string.Join("; ", faults)}")).Showing(evidence);
        });

    // The observed values, read out of the site and its authsettingsV2 read-back.
    // A null value is how PermanentResourceCheck spells absent and prints as unset.
    private static Dictionary<string, string?> Observe(WebSiteData data, IReadOnlyList<PermanentSetting> settings, JsonElement? authentication)
    {
        var observed = ObserveSite(data);

        foreach (var pair in FunctionAppAuthentication.Observe(settings.Select(setting => setting.Path), authentication))
            observed[pair.Key] = pair.Value;

        return observed;
    }

    private static Dictionary<string, string?> ObserveSite(WebSiteData data)
        => new(StringComparer.OrdinalIgnoreCase)
        {
            ["identity.type"] = data.Identity?.ManagedServiceIdentityType.ToString(),
            ["properties.httpsOnly"] = data.IsHttpsOnly?.ToString().ToLowerInvariant(),
            ["properties.virtualNetworkSubnetId"] = data.VirtualNetworkSubnetId?.ToString()
        };

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        string siteName = context.CallHandlerName;

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var armClient = new ArmClient(credential, context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);

            // Any of these can be unregistered on a fresh subscription and the site create needs all of them.
            // Registered as a set so a missing one is not discovered one deployment at a time.
            await DeployResourceProvider.EnsureRegisteredAsync(subscription, DeployResourceProvider.CallHandler, log, cancellationToken);

            var resourceGroup = await subscription.GetResourceGroupAsync(context.PermanentResourceGroupName, cancellationToken);

            var home = context.StorageHome();
            var storageGroup = context.SharesStorage ? await subscription.GetResourceGroupAsync(home.PermanentResourceGroupName, cancellationToken) : resourceGroup;
            var storage = await ReadStorageAsync(storageGroup.Value, home, log, cancellationToken);

            // Before the site, because the app reads its package out of this storage account on start.
            // Policy leaves the account unreachable until the private endpoints exist.
            // A copy that shares the account joins the network its endpoint is in, which only the copy they belong to may change.
            var appSubnetId = context.SharesStorage
                ? new ResourceIdentifier($"{DeployManifest.ArmIdFor("azure-call-handler-network", context)}/subnets/{DeployCallHandlerNetwork.AppSubnetName}")
                : await DeployCallHandlerNetwork.EnsureAsync(resourceGroup.Value, storage, context, log, cancellationToken);

            var plan = await EnsurePlanAsync(resourceGroup.Value, context, log, cancellationToken);

            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(10), cancellationToken);

            var functions = await ResolveFunctionSettingsAsync(credential, context, log, cancellationToken);

            var eventHub = await ResolveEventHubAsync(context, log, cancellationToken);

            var site = await EnsureSiteAsync(resourceGroup.Value, plan, storage, appSubnetId, eventHub, functions, context, log, cancellationToken);

            // Authentication first and settings second, so the caller role never reaches an app whose principal header nobody vouches for.
            bool authenticationValidated = await EnsureAuthenticationAsync(http, site, context, functions.ClientId, log, cancellationToken);

            await ReconcileAppSettingsAsync(site, context, siteName, eventHub, functions, authenticationValidated, log, cancellationToken);

            string host = site.Data.DefaultHostName ?? string.Empty;

            if (host.Length == 0)
                log.Error($"Function App {siteName} reported no default host name, so no client can compose a route to it. Re-run this step once it finishes provisioning.");

            log.Step("Capturing the function app's connection");

            if (_onConnection(new CallHandlerConnection(siteName, host, site.Id.ToString())) is { } captureFailure)
            {
                log.Error(captureFailure);
                return DeployStepResult.Failed(captureFailure);
            }

            // Failed rather than green: every model function refuses every caller until the role is written.
            if (!authenticationValidated)
            {
                string unprotected =
                    $"App Service authentication on {siteName} is not validating the application registration's tokens, so {FunctionAppSettingNames.CallerRole} was not written " +
                    "and the function app's routes refuse every caller. Deploy the Azure Application Registration step, then this one again.";

                log.Error(unprotected);
                return DeployStepResult.Failed(unprotected);
            }

            return DeployStepResult.Ok(
                siteName,
                new Dictionary<string, string>
                {
                    ["Name"] = siteName,
                    ["Host"] = host,
                    ["Storage"] = context.CallHandlerStorageName,
                    ["Network"] = $"{context.StorageHome().CallHandlerVnetName}, storage reached by private endpoint",
                    ["Plan"] = $"{PlanSkuTier} ({PlanSkuName}), Linux",
                    ["Identity"] = site.Data.Identity?.PrincipalId?.ToString() ?? "none",
                    ["Authentication"] = $"Easy Auth for {functions.ClientId}, a token required",
                    ["Caller role"] = maas.Providers.FunctionAppRoutes.InvokeRole,
                    ["ID"] = site.Id.ToString()
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"Call handler {siteName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"Call handler {siteName} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    // Read, not created: the Storage Account step before this one owns its creation: decision-the-storage-account-is-created-under-the-declared-name.
    private static async Task<StorageAccountResource> ReadStorageAsync(
        ResourceGroupResource resourceGroup,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        string storageName = context.CallHandlerStorageName;

        if (string.IsNullOrWhiteSpace(storageName))
        {
            throw new InvalidOperationException(
                "No storage account has been declared, so the Function App has nowhere to publish its package. " +
                "Run the Storage Account step: it adopts the account in the permanent group, or tells you what it found.");
        }

        log.Step($"Reading storage account {storageName}");

        try
        {
            var existing = await resourceGroup.GetStorageAccounts().GetAsync(storageName, cancellationToken: cancellationToken);

            log.Detail($"Using {storageName}; its settings and container belong to the Storage Account step.");
            return existing.Value;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            throw new InvalidOperationException(
                $"The declared storage account {storageName} does not exist in {context.PermanentResourceGroupName}. " +
                "This step does not create one; run the Storage Account step, which explains why and what to do.");
        }
    }

    private static async Task<AppServicePlanResource> EnsurePlanAsync(
        ResourceGroupResource resourceGroup,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        string planName = context.CallHandlerPlanName;
        var plans = resourceGroup.GetAppServicePlans();

        if (await plans.ExistsAsync(planName, cancellationToken))
        {
            log.Step($"Reusing {PlanSkuTier} plan {planName}");

            var existing = await plans.GetAsync(planName, cancellationToken);

            // Nothing here is convergeable, since a plan cannot be moved to Flex Consumption in place, and the check still runs.
            // A plan on the wrong tier cannot integrate through a delegated subnet, and the app then fails to reach storage without naming the tier.
            PermanentResourceCheck.Report(
                "azure-call-handler-plan",
                new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["sku.tier"] = existing.Value.Data.Sku?.Tier
                },
                context,
                log);

            return existing.Value;
        }

        log.Step($"Creating {PlanSkuTier} plan {planName}");
        var data = new AppServicePlanData(new AzureLocation(context.Location))
        {
            Sku = new AppServiceSkuDescription
            {
                Name = PlanSkuName,
                Tier = PlanSkuTier
            },

            // Linux. Flex Consumption offers nothing else, and the flag is what makes the plan Linux
            // rather than the kind string.
            IsReserved = true
        };

        var operation = await plans.CreateOrUpdateAsync(WaitUntil.Completed, planName, data, cancellationToken);
        log.Success($"Plan ready: {planName}");
        return operation.Value;
    }

    private async Task<WebSiteResource> EnsureSiteAsync(
        ResourceGroupResource resourceGroup,
        AppServicePlanResource plan,
        StorageAccountResource storage,
        ResourceIdentifier appSubnetId,
        (string Namespace, string EventHubName)? eventHub,
        FunctionSettingValues functions,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        string siteName = context.CallHandlerName;
        var sites = resourceGroup.GetWebSites();

        if (await sites.ExistsAsync(siteName, cancellationToken))
        {
            log.Step($"Reusing Function App {siteName}");

            var existing = await sites.GetAsync(siteName, cancellationToken);
            return await ReconcileSiteAsync(existing.Value, context, log, cancellationToken);
        }

        log.Step($"Creating Function App {siteName}");

        string packageUri = $"{storage.Data.PrimaryEndpoints?.BlobUri?.ToString().TrimEnd('/')}/{context.ContainerName(DeploymentContainerName)}";

        var data = new WebSiteData(new AzureLocation(context.Location))
        {
            // Both halves matter: functionapp makes it a Function App, linux is required by Flex.
            Kind = "functionapp,linux",
            AppServicePlanId = plan.Id,

            // Declared in the manifest; set here too, since a new app left on http until the next run's reconcile answered eve's first run in plaintext.
            IsHttpsOnly = true,

            // System-assigned, so the app reaches its storage, the vault, the hub and the database without a stored secret.
            // The hub and the storage account already refuse keys, so a key-based path would be inconsistent.
            Identity = new ManagedServiceIdentity(global::Azure.ResourceManager.Models.ManagedServiceIdentityType.SystemAssigned),

            // The storage account is private, so the app has to be on the network that can see it.
            VirtualNetworkSubnetId = appSubnetId,

            FunctionAppConfig = new FunctionAppConfig
            {
                Runtime = new FunctionAppRuntime
                {
                    Name = new FunctionAppRuntimeName(RuntimeName),
                    Version = RuntimeVersion
                },
                ScaleAndConcurrency = new FunctionAppScaleAndConcurrency
                {
                    MaximumInstanceCount = 40,
                    InstanceMemoryMB = 2048
                },
                DeploymentStorage = new FunctionAppStorage
                {
                    StorageType = FunctionAppStorageType.BlobContainer,
                    Value = new Uri(packageUri),
                    Authentication = new FunctionAppStorageAuthentication
                    {
                        AuthenticationType = FunctionAppStorageAccountAuthenticationType.SystemAssignedIdentity
                    }
                }
            },

            SiteConfig = new SiteConfigProperties
            {
                // Created without the caller role: authentication is not on yet, and the reconcile after it adds the role.
                AppSettings = BuildAppSettings(context, siteName, eventHub, functions)
                    .Where(setting => FunctionAppCallers.MayWrite(setting.Name, authenticationValidated: false))
                    .ToList()

                // Route-all is not set: it would force outbound traffic through the app subnet, which has no internet path of its own and would cut off Anthropic, the vault, the hub and the database.
                // The blob private endpoint is an RFC 1918 address that integration routes anyway, and the linked private DNS zone resolves the public host name to it.
            }
        };

        var operation = await sites.CreateOrUpdateAsync(WaitUntil.Completed, siteName, data, cancellationToken);
        log.Success($"Function App ready: {siteName}");
        log.Detail("The app is created but holds no code. The Call Handler Code step publishes eve-functions into it.");
        return operation.Value;
    }

    // ---- what a reused app is reconciled against --------------------------------------------------

    // The declared settings, written on the app that exists. A key setting is written back whenever it drifts, since a divergence that Deploy cannot fix is a probe attached to nothing.
    // The other two are recorded and never written, because a new identity voids existing grants and subnet integration restarts a running app.
    private static async Task<WebSiteResource> ReconcileSiteAsync(
        WebSiteResource site,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        // The authsettingsV2 paths are written and read back by EnsureAuthenticationAsync, not by a site patch.
        var settings = DeployManifest.SettingsFor("azure-call-handler", context)
            .Where(setting => !FunctionAppAuthentication.OwnsManifestPath(setting.Path))
            .ToList();

        var verdict = PermanentResourceCheck.Evaluate(ObserveSite(site.Data), settings);

        log.Detail($"Checking {LogDetail.Plural(settings.Count, "declared setting")}: {PermanentResourceCheck.Describe(settings)}");

        if (verdict.Outcome == PermanentResourceOutcome.PresentAndCorrect)
        {
            log.Detail("Every checked setting already matches; nothing was written.");
            return site;
        }

        var convergeable = verdict.Divergences.Where(divergence => divergence.Setting.IsConvergeable).ToArray();

        foreach (var divergence in verdict.Divergences.Where(divergence => !divergence.Setting.IsConvergeable))
            log.Error($"Not converged, and cannot be: {divergence}");

        if (convergeable.Length == 0)
            return site;

        var patch = new SitePatchInfo();

        foreach (var divergence in convergeable)
        {
            switch (divergence.Setting.Path)
            {
                case "properties.httpsOnly":
                    patch.IsHttpsOnly = true;
                    break;
            }

            log.Detail($"Converging {divergence}");
        }

        var updated = await site.UpdateAsync(patch, cancellationToken);
        log.Detail($"{LogDetail.Plural(convergeable.Length, "setting")} converged on {site.Data.Name}.");
        return updated.Value;
    }

    // ---- what a reused app's configuration is reconciled against ----------------------------------

    // The app holds only declared settings: every key this step or Call Handler Code composes is kept, every other is removed unless Azure writes it.
    // An unresolved value is null and leaves the existing one alone, because it means unknown and not empty.
    private async Task ReconcileAppSettingsAsync(
        WebSiteResource site,
        DeployContext context,
        string siteName,
        (string Namespace, string EventHubName)? eventHub,
        FunctionSettingValues functions,
        bool authenticationValidated,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var existing = await site.GetApplicationSettingsAsync(cancellationToken);
        var owned = BuildAppSettings(context, siteName, eventHub, functions);

        if (!authenticationValidated && owned.Any(setting => !FunctionAppCallers.MayWrite(setting.Name, authenticationValidated)))
            log.Error($"{FunctionAppSettingNames.CallerRole} was not written, because App Service authentication was not confirmed on; without it anyone could forge the roles it is checked against.");

        owned = owned.Where(setting => FunctionAppCallers.MayWrite(setting.Name, authenticationValidated)).ToList();

        var changed = new List<string>();

        foreach (string name in FunctionAppSettingRemoval.NamesToRemove(existing.Value.Properties.Keys, FunctionAppSettingRemoval.DeclaredSettingNames))
        {
            existing.Value.Properties.Remove(name);
            changed.Add($"{name} removed");
            log.Detail($"Removing {name}: no deploy step declares it and Azure does not write it.");
        }

        foreach (var setting in owned)
        {
            if (existing.Value.Properties.TryGetValue(setting.Name, out string? current) &&
                string.Equals(current, setting.Value, StringComparison.Ordinal))
                continue;

            changed.Add(current == null
                ? $"{setting.Name} set"
                : $"{setting.Name} changed");

            existing.Value.Properties[setting.Name] = setting.Value;
        }

        // Named so the log says which of the two happened.
        // A value this run could not resolve is reported and the app keeps what it had.
        foreach (string name in FunctionAppSettingRemoval.OwnedSettingNames)
        {
            if (!owned.Any(setting => string.Equals(setting.Name, name, StringComparison.Ordinal)))
                log.Detail($"{name} was not resolved this run, so whatever the app already holds is left in place.");
        }

        if (changed.Count == 0)
        {
            log.Detail($"All {owned.Count} owned application setting(s) already match and none is undeclared; nothing was written.");
            return;
        }

        // Writing application settings restarts the app, so nothing is sent when nothing differs.
        await site.UpdateApplicationSettingsAsync(existing.Value, cancellationToken);
        log.Detail($"Application settings reconciled: {string.Join(", ", changed)}.");
    }

    // ---- the app's settings ------------------------------------------------------------------------

    private List<AppServiceNameValuePair> BuildAppSettings(
        DeployContext context,
        string siteName,
        (string Namespace, string EventHubName)? eventHub,
        FunctionSettingValues functions)
    {
        // No FUNCTIONS_EXTENSION_VERSION: Flex Consumption runs only 4.x, takes the runtime from functionAppConfig, and does not support the setting.
        var settings = new List<AppServiceNameValuePair>
        {
            // The host's own storage, separate from the deployment container: leases, locks and scale state live here and the host will not start without it.
            // Named rather than connection-stringed because policy disables shared key access, and the paired __credential tells the host to use the app's identity.
            new() { Name = "AzureWebJobsStorage__accountName", Value = context.CallHandlerStorageName },
            new() { Name = "AzureWebJobsStorage__credential", Value = "managedidentity" }
        };

        // Leads the app's own containers where the account is another copy's too.
        if (context.SharesStorage)
            settings.Add(new AppServiceNameValuePair { Name = maas.Data.StorageContainers.PrefixSetting, Value = context.ContainerPrefix });

        // Where the app's own narration goes, because Logs is the one place a query by TranscriptId reads across components.
        // A namespace and an entity, never a key: the handler sends under its own managed identity.
        if (eventHub is not null)
        {
            settings.Add(new AppServiceNameValuePair
            {
                Name = "EVENT_HUB_NAMESPACE",
                Value = eventHub.Value.Namespace
            });

            settings.Add(new AppServiceNameValuePair
            {
                Name = maas.Data.SendEvent.RecordsHubSetting,
                Value = eventHub.Value.EventHubName
            });

            // The job hubs' names, which run_lexicon_job's and run_benchmark_job's triggers read as %setting%, so a sharing instance reads its own.
            settings.Add(new AppServiceNameValuePair { Name = maas.Data.SendEvent.LexiconJobsHubSetting, Value = DeployAzureEventHub.LexiconJobsHub(context) });
            settings.Add(new AppServiceNameValuePair { Name = maas.Data.SendEvent.BenchmarkJobsHubSetting, Value = DeployAzureEventHub.BenchmarkJobsHub(context) });

            // embed_turn's trigger connects by this prefix as the app's own identity, which holds Azure Event Hubs Data Receiver on the hub.
            settings.Add(new AppServiceNameValuePair
            {
                Name = FunctionAppSettingRemoval.EmbedTurnNamespaceSetting,
                Value = eventHub.Value.Namespace
            });
        }

        // What fnGenerate, enrich_prompt, Transcribe and Prepare read: the database, the vault and the key's name, all reached as the app's own identity.
        // The vault and secret name are this deployment's own names, so they are always known; the database is known once the cluster is.
        settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.KeyVaultUri, Value = context.KeyVaultUri });
        settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.AnthropicSecretName, Value = DeployAnthropicKey.SecretNameFor(context.PermanentPrefix) });

        // The default family's newest model, resolved now, because the function app does not read the manifest and a turn naming no model runs on it.
        settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.BaselineModel, Value = context.BaselineModel });

        // The summary jobs' models, from the manifest's summaryFamilies, so moving a job to another model is a change in the repository.
        settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.RestateModel, Value = context.RestateModel });
        settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.SummarizeModel, Value = context.SummarizeModel });

        // embed_text's model route, a name this deployment always knows, called as the app's identity, which holds Cognitive Services OpenAI User.
        settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.FoundryEmbeddingsUri, Value = EmbeddingFunction.DirectEndpoint(context.FoundryAccountName) });

        // Every test copy's group, by commas, so get_cost tells each bill from the live one's; the function app does not read appsettings.json, where they are declared.
        if (context.TestCopyGroups() is { Count: > 0 } testGroups)
            settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.TestResourceGroup, Value = string.Join(",", testGroups.Select(copy => copy.Group)) });

        // Where add_user makes an account and the group it puts it in, so the app needs no permission to read the directory for either.
        if (context.DefaultDomain is { Length: > 0 } domain)
            settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.DefaultDomain, Value = domain });
        if (context.EveUsersGroupId is { Length: > 0 } eveUsersGroupId)
            settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.EveUsersGroupId, Value = eveUsersGroupId });

        settings.AddRange(EmailSettings(context, functions.Email).Select(setting => new AppServiceNameValuePair { Name = setting.Name, Value = setting.Value }));

        if (functions.DataExplorer is { } dataExplorer)
        {
            settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.KustoQueryUri, Value = dataExplorer.QueryUri });
            settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.KustoDatabase, Value = dataExplorer.DatabaseName });

            // Prepare reads and starts the cluster by its ARM id, so it is written only once the cluster is known to exist.
            settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.DataExplorerClusterId, Value = DeployAzureDataExplorer.ClusterResourceId(context) });
        }

        // Who may call is decided by app role assignments, not by this setting; the gate in the reconcile decides whether it may be written at all.
        settings.Add(new AppServiceNameValuePair { Name = FunctionAppSettingNames.CallerRole, Value = maas.Providers.FunctionAppRoutes.InvokeRole });

        return settings;
    }

    // ---- the model functions -----------------------------------------------------------------------

    // What the model functions' settings are composed from, each null when this run could not resolve it.
    private sealed record FunctionSettingValues(
        string? ClientId,
        (string QueryUri, string DatabaseName)? DataExplorer,
        EmailSender? Email);

    // Where reports are emailed from and to, all three or none: the live eve's alone, so a practice copy has nobody to write to. The address is the
    // owner's, which API Management asks for too, and lives in no tracked file.
    public static IReadOnlyList<(string Name, string Value)> EmailSettings(DeployContext context, EmailSender? email)
        => email is null || !context.RunsSchedules || context.PublisherEmail is not { Length: > 0 } recipient ? []
            : [(FunctionAppSettingNames.EmailEndpoint, email.Endpoint), (FunctionAppSettingNames.EmailSender, email.Address), (FunctionAppSettingNames.EmailRecipient, recipient)];

    // Each lookup is reported and survived on its own, so a missing cluster does not cost the function app its configuration.
    private static async Task<FunctionSettingValues> ResolveFunctionSettingsAsync(
        TokenCredential credential,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        string? clientId = null;

        try
        {
            clientId = (context.ApplicationClientId ?? await DeployAzureApplicationRegistration.ResolveApplicationIdAsync(credential, context.ApplicationRegistrationName, cancellationToken));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Error($"The application registration {context.ApplicationRegistrationName} could not be read ({ex.Message.Split('\n')[0].Trim()}).");
        }

        if (string.IsNullOrWhiteSpace(clientId))
            log.Error($"No application registration named {context.ApplicationRegistrationName} was found, so App Service authentication cannot name whose tokens it accepts. Deploy the Azure Application Registration step.");

        (string QueryUri, string DatabaseName)? dataExplorer = null;

        try
        {
            dataExplorer = await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Error($"The Azure Data Explorer cluster could not be read ({ex.Message.Split('\n')[0].Trim()}).");
        }

        if (dataExplorer is null)
            log.Error($"The Azure Data Explorer cluster {DeployAzureDataExplorer.ClusterName(context)} was not found, so {FunctionAppSettingNames.KustoQueryUri} and {FunctionAppSettingNames.KustoDatabase} keep whatever the app holds. Deploy the Azure Data Explorer step.");

        EmailSender? email = null;

        try
        {
            email = await DeployAzureCommunicationServices.ReadAsync(credential, context, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Error($"What emails each job's report could not be read ({ex.Message.Split('\n')[0].Trim()}).");
        }

        if (email is null)
            log.Detail($"{context.CommunicationServiceName} is not ready, so no report is emailed until the deploy after it is.");

        return new FunctionSettingValues(clientId, dataExplorer, email);
    }

    // ---- App Service authentication ----------------------------------------------------------------

    private sealed record AuthenticationRead(JsonElement? Body, string Detail);

    // The configuration as the platform holds it, or no body with the reason; a refused read is not an absent configuration.
    private static async Task<AuthenticationRead> ReadAuthenticationAsync(HttpClient http, string siteId, CancellationToken cancellationToken)
    {
        string uri = $"{DeployArm.BaseUri}{siteId}/config/authsettingsV2?api-version={FunctionAppAuthentication.ApiVersion}";

        using var response = await http.GetAsync(uri, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            return new AuthenticationRead(null, $"GET authsettingsV2 -> {(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}");

        try
        {
            using var document = JsonDocument.Parse(body);
            return new AuthenticationRead(document.RootElement.Clone(), $"GET authsettingsV2 -> {(int)response.StatusCode}");
        }
        catch (JsonException)
        {
            return new AuthenticationRead(null, $"GET authsettingsV2 -> {(int)response.StatusCode}, and the answer was not JSON");
        }
    }

    // Writes Easy Auth when the read-back differs, then reads it back again; true only when that last read matches what was written.
    private static async Task<bool> EnsureAuthenticationAsync(
        HttpClient http,
        WebSiteResource site,
        DeployContext context,
        string? clientId,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            log.Error("App Service authentication was not configured, because there is no application registration whose tokens it should accept.");
            return false;
        }

        log.Step($"Configuring App Service authentication on {site.Data.Name}");

        string siteId = site.Id.ToString();

        try
        {
            var before = await ReadAuthenticationAsync(http, siteId, cancellationToken);
            var differences = FunctionAppAuthentication.Differences(before.Body, context.TenantId, clientId);

            if (differences.Count == 0)
            {
                log.Detail($"Easy Auth already validates tokens for {clientId}; nothing was written.");
                return true;
            }

            foreach (string difference in differences)
                log.Detail($"Converging authsettingsV2 {difference}");

            string uri = $"{DeployArm.BaseUri}{siteId}/config/authsettingsV2?api-version={FunctionAppAuthentication.ApiVersion}";

            // Written twice at most: the first write to a new app's authentication reads back with an empty client application list
            // Azure filled in, and the same write again clears it. platform-a-new-apps-first-authentication-write-adds-an-empty-client-list
            for (int write = 1; ; write++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Put, uri)
                {
                    Content = new StringContent(
                        FunctionAppAuthentication.Body(context.TenantId, clientId).ToJsonString(),
                        Encoding.UTF8,
                        "application/json")
                };

                using var response = await http.SendAsync(request, cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    string body = await response.Content.ReadAsStringAsync(cancellationToken);
                    log.Error($"App Service authentication could not be written: {(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}");
                    return false;
                }

                // A 200 says the request was accepted, not what the platform now enforces, so the decision is made on the read-back.
                var after = await ReadAuthenticationAsync(http, siteId, cancellationToken);
                var remaining = FunctionAppAuthentication.Differences(after.Body, context.TenantId, clientId);

                if (remaining.Count == 0)
                    break;

                if (write >= 2)
                {
                    log.Error($"App Service authentication was written twice and reads back differently ({after.Detail}): {string.Join("; ", remaining)}.");
                    return false;
                }

                log.Detail($"Writing authsettingsV2 again, since it reads back {string.Join("; ", remaining)}");
            }

            log.Detail($"Easy Auth validates tokens for {clientId} from {FunctionAppAuthentication.Issuer(context.TenantId)}, and answers a request without one 401.");
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Error($"App Service authentication could not be configured: {ex.Message.Split('\n')[0].Trim()}");
            return false;
        }
    }

    // The records hub every writer sends to, composed rather than read so this step does not wait on the Event Hub row.
    private Task<(string Namespace, string EventHubName)?> ResolveEventHubAsync(
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        log.Detail($"Narration reaches Logs through {DeployAzureEventHub.FullyQualifiedNamespace(context)}, sent under the app's own managed identity.");
        return Task.FromResult<(string Namespace, string EventHubName)?>((DeployAzureEventHub.FullyQualifiedNamespace(context), DeployAzureEventHub.RecordsHub(context)));
    }
}

public sealed record CallHandlerConnection(string SiteName, string Host, string SiteId);
