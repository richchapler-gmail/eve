using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Azure.ResourceManager.Resources;


namespace maas.Deploy;

// Ensures a resource provider is registered before a step creates something in it, and waits for Registered because a create issued while Registering fails intermittently.
// Silent on the common path where everything is already registered; it narrates only when it actually registers something.
internal static class DeployResourceProvider
{
    // Each namespace is registered by the step that creates the first resource in it; steps that build on that resource inherit the registration.
    public const string CognitiveServices = "Microsoft.CognitiveServices";

    // The call handler's. Storage and Web are commonly already registered on a subscription that has
    // ever hosted anything, which is why they cost nothing on the usual path.
    public const string Storage = "Microsoft.Storage";
    public const string Web = "Microsoft.Web";

    // Needed because the call handler's storage account is forced private by policy, so reaching it
    // takes a virtual network, private endpoints and a private DNS zone.
    public const string Network = "Microsoft.Network";

    // Registered though no Container App is created, because Flex Consumption runs on the Container Apps platform and its subnet link is refused without it.
    // The failure reads as a linking error and never names Microsoft.App.
    public const string App = "Microsoft.App";

    // Where the costs and trial pipelines run, registered by the factory's own step.
    public const string DataFactory = "Microsoft.DataFactory";

    // Registered by the Key Vault step, which writes the vault by REST and so gets no registration from a template.
    public const string KeyVault = "Microsoft.KeyVault";

    // Created from ARM templates or by their own steps, which do not register them; listed so the set below is complete.
    public const string Kusto = "Microsoft.Kusto";
    public const string EventHub = "Microsoft.EventHub";
    public const string ApiManagement = "Microsoft.ApiManagement";
    public const string ManagedIdentity = "Microsoft.ManagedIdentity";

    // Registered by the GitHub Deploy Resource Group row, since only a person may register one and GitHub's identity makes the first resource in it.
    public const string Communication = "Microsoft.Communication";

    // Microsoft.Resources and Microsoft.Authorization are absent because every subscription has them registered by definition.

    // Every namespace the deployment touches, in one place, because the failures do not name the missing provider and a deploy only finds one per attempt.
    // A step registers only the group it needs; this complete set is what the guarding test compares the manifest's resource types against.
    public static readonly string[] All =
    {
        CognitiveServices,
        Storage,
        Web,
        Network,
        App,
        DataFactory,
        Kusto,
        EventHub,
        KeyVault,
        ApiManagement,
        ManagedIdentity,
        Communication
    };

    // What has to exist before the Function App is created. All four are needed by the site create
    // itself, not by anything later, so they are registered together ahead of it.
    public static readonly string[] CallHandler = { Storage, Web, Network, App };

    private const string Registered = "Registered";
    private const string Registering = "Registering";

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);

    // Registration is normally seconds. The cap exists so a provider stuck in `Registering` fails
    // with something readable rather than hanging the deployment indefinitely.
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);

    // Registered serially, since registration is nearly always a no-op and a serial pass keeps the log readable.
    public static async Task EnsureRegisteredAsync(
        SubscriptionResource subscription,
        IEnumerable<string> providerNamespaces,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        foreach (string providerNamespace in providerNamespaces)
            await EnsureRegisteredAsync(subscription, providerNamespace, log, cancellationToken);
    }

    public static async Task EnsureRegisteredAsync(
        SubscriptionResource subscription,
        string providerNamespace,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var provider = await subscription.GetResourceProviderAsync(providerNamespace, cancellationToken: cancellationToken);
        string? state = provider.Value.Data.RegistrationState;

        // The overwhelmingly common case, and the one that stays quiet.
        if (IsRegistered(state))
            return;

        // Already in flight, most likely from a parallel step or another operator. Registering again
        // would be harmless but pointless; what is needed is the wait.
        if (!string.Equals(state, Registering, StringComparison.OrdinalIgnoreCase))
        {
            log.Step($"Registering resource provider {providerNamespace}");
            log.Detail($"The subscription has not used {providerNamespace} before. This is a one-time registration and usually takes under a minute.");

            try
            {
                await provider.Value.RegisterAsync(cancellationToken: cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Registering needs */register/action, which Reader and some custom roles lack, so the namespace and the command are stated.
                // Translated here rather than in each step, so a step added later cannot leave the operator with the raw error.
                throw new InvalidOperationException(
                    $"Could not register resource provider {providerNamespace}: {ex.Message} " +
                    $"Registering requires the */register/action permission, which the Reader role does not grant. " +
                    $"An owner can run: az provider register --namespace {providerNamespace}",
                    ex);
            }
        }
        else
        {
            log.Step($"Waiting for resource provider {providerNamespace}");
            log.Detail($"{providerNamespace} is already registering, most likely from another step running alongside this one.");
        }

        await WaitForRegistrationAsync(subscription, providerNamespace, log, cancellationToken);
    }

    private static async Task WaitForRegistrationAsync(
        SubscriptionResource subscription,
        string providerNamespace,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var lastReportedAt = startedAt;

        while (true)
        {
            await Task.Delay(PollInterval, cancellationToken);

            var provider = await subscription.GetResourceProviderAsync(providerNamespace, cancellationToken: cancellationToken);
            string? state = provider.Value.Data.RegistrationState;

            if (IsRegistered(state))
            {
                log.Success($"Resource provider registered: {providerNamespace}");
                return;
            }

            var elapsed = DateTimeOffset.UtcNow - startedAt;

            if (elapsed > Timeout)
                throw new InvalidOperationException(
                    $"Resource provider {providerNamespace} was still '{state ?? "unknown"}' after {Timeout.TotalMinutes:0} minutes. " +
                    $"Registration usually completes in under a minute. Check the subscription in the portal, or run: az provider register --namespace {providerNamespace}");

            // Progress rather than silence. A registration that takes a minute with nothing on
            // screen is indistinguishable from a hang, which is what this line exists to prevent.
            if (DateTimeOffset.UtcNow - lastReportedAt >= TimeSpan.FromSeconds(15))
            {
                log.Detail($"{providerNamespace} is still {state?.ToLowerInvariant() ?? "unregistered"} after {elapsed.TotalSeconds:0}s...");
                lastReportedAt = DateTimeOffset.UtcNow;
            }
        }
    }

    public static async Task<bool> IsRegisteredAsync(SubscriptionResource subscription, string providerNamespace, CancellationToken cancellationToken)
        => IsRegistered((await subscription.GetResourceProviderAsync(providerNamespace, cancellationToken: cancellationToken)).Value.Data.RegistrationState);

    private static bool IsRegistered(string? state)
        => string.Equals(state, Registered, StringComparison.OrdinalIgnoreCase);
}
