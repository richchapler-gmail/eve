using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;


namespace maas.Deploy;

// One grantee's roles on one resource, as its own row, so a missing permission is named on the row that grants it.
// The grants are the manifest's, declared with grantedBy set to this step's Id; every plane reads first and writes only what is absent.
public sealed class DeployRoleAssignment : IDeployStep
{
    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly RoleAssignmentGrantee _grantee;
    private readonly string _resourceName;
    private readonly bool _onceMade;

    // resourceName is the word the row's id and title end with; the title, edges and description are the manifest's.
    public DeployRoleAssignment(
        Func<string, TokenCredential> credentialFactory,
        RoleAssignmentGrantee grantee,
        string resourceName,
        bool onceMade = false)
    {
        _onceMade = onceMade;
        _credentialFactory = credentialFactory;
        _grantee = grantee;
        _resourceName = resourceName;
    }

    public static string IdFor(RoleAssignmentGrantee grantee, string resourceName)
        => $"role-assignment-{Slug(grantee.Name)}-{Slug(resourceName)}";

    private static string Slug(string words)
        => string.Join("-", words.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    public string Id => IdFor(_grantee, _resourceName);

    // How the row names itself in its own log lines; the tab shows the manifest's title, which says the same.
    private string Name => $"Role Assignment {_grantee.Name} {_resourceName}";

    // The Name column says who is granted and on what, because the resource alone left three rows reading "Key Vault".
    public string? ExpectedName(DeployContext context) => $"{_grantee.Name} on {_resourceName}";

    // A row may read a factory, the directory, a cold cluster and two principal lists in turn, which the default thirty seconds does not cover.
    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(120);

    // A new ARM or Graph assignment can take a minute to be listed, so the read-back is asked again before a row calls a written grant missing.
    private const int ReadBackAttempts = 6;
    private static readonly TimeSpan ReadBackDelay = TimeSpan.FromSeconds(10);

    public IReadOnlyList<AccessGrant> GrantsFor(DeployContext context)
        => DeployAccess.Declared(Id, context);

    public static bool WaitsForFirstDeploy(DeployContext context, RoleAssignmentGranteeRead grantee)
        => context.SharesStorage && grantee is { Principal: null, Unreadable: false };

    // Said of a resource that is not there, so there is nothing to hold a role on; null when it is, or when Azure answers anything but not found.
    private async Task<string?> NotMadeAsync(TokenCredential credential, IReadOnlyList<AccessGrant> grants, CancellationToken cancellationToken)
    {
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(1), cancellationToken);
        foreach (string scope in grants.Select(grant => grant.Scope).Distinct())
        {
            using var response = await http.GetAsync($"{DeployArm.BaseUri}{scope}?api-version={DeployAzureCommunicationServices.ApiVersion}", cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return $"{scope.Split('/')[^1]} is not made yet, and {_grantee.Name} gets its role on the run after it is";
        }
        return null;
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            var credential = _credentialFactory(context.TenantId);
            var grantee = await _grantee.ReadAsync(credential, context, waitForDirectory: false, cancellationToken);

            if (grantee.Principal is null)
                return (grantee.Unreadable
                        ? DeployStepPresence.Unknown($"{_grantee.Name} could not be read")
                        : DeployStepPresence.Missing($"{_grantee.Name} has no identity to grant to"))
                    .Showing(grantee.Detail);

            var reads = await RoleAssignmentPlanes.ReadAsync(credential, context, grantee.Principal, GrantsFor(context), cancellationToken);

            return DeployAccess.Describe($"{_grantee.Name} on {_resourceName}", reads).Showing([grantee.Detail, .. reads.Select(read => read.ToString())]);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            var credential = _credentialFactory(context.TenantId);
            var grantee = await _grantee.ReadAsync(credential, context, waitForDirectory: true, cancellationToken);

            // A further test copy's own factory is made by its first deploy, which needs this run's other rows first, so its grant waits for the next run.
            if (WaitsForFirstDeploy(context, grantee))
            {
                log.Detail(grantee.Detail);
                return DeployStepResult.Skipped($"{_grantee.Name} of {context.PermanentPrefix} is made by its first deploy, and gets its role on the run after it");
            }

            if (grantee.Principal is not { } principal)
            {
                string missing = $"{_grantee.Name} has no principal to grant to ({grantee.Detail}).";
                log.Error(missing);
                return DeployStepResult.Failed(missing);
            }

            var grants = GrantsFor(context);

            if (_onceMade && await NotMadeAsync(credential, grants, cancellationToken) is { } notMade)
            {
                log.Detail(notMade);
                return DeployStepResult.Skipped(notMade);
            }

            log.Step($"Granting {_grantee.Name} {LogDetail.Plural(grants.Count, "role")} on {_resourceName}");

            // Read first where a grant stands in for one on a whole shared parent, since that one goes only once these were already held.
            var replaced = grants.Any(grant => grant.InPlaceOf is not null)
                ? DeployAccess.Replaced(await RoleAssignmentPlanes.ReadAsync(credential, context, principal, grants, cancellationToken))
                : [];

            var failures = await RoleAssignmentPlanes.ApplyAsync(credential, context, principal, grants, log, cancellationToken);

            if (failures.Count > 0)
            {
                foreach (string failure in failures)
                    log.Error(failure);

                return DeployStepResult.Failed(string.Join(" ", failures));
            }

            // Read back, because a write that answered 200 has not yet proved the role is held.
            var reads = await RoleAssignmentPlanes.ReadAsync(credential, context, principal, grants, cancellationToken);
            var notHeld = reads.Where(read => read.Grant.Required && read.State != AccessGrantState.Held).ToArray();

            for (int attempt = 2; attempt <= ReadBackAttempts && notHeld.Length > 0; attempt++)
            {
                log.Detail($"{string.Join(", ", notHeld.Select(read => read.Grant.Role))} not listed yet; reading again in {ReadBackDelay.TotalSeconds:0} seconds");
                await Task.Delay(ReadBackDelay, cancellationToken);
                reads = await RoleAssignmentPlanes.ReadAsync(credential, context, principal, grants, cancellationToken);
                notHeld = reads.Where(read => read.Grant.Required && read.State != AccessGrantState.Held).ToArray();
            }

            if (notHeld.Length > 0)
            {
                string unconfirmed = $"{_grantee.Name} does not yet show {string.Join(", ", notHeld.Select(read => $"{read.Grant.Role} on {read.ScopeName} ({read.State})"))} after granting.";
                log.Error(unconfirmed);
                foreach (var read in notHeld)
                    log.Detail($"{read.Grant.Role} on {read.ScopeName}: {read.Detail}");
                return DeployStepResult.Failed(unconfirmed);
            }

            if (replaced.Count > 0)
            {
                using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);
                var refused = await DeployAccess.RemoveAsync(http, context.SubscriptionId, principal.ObjectId, replaced, log, cancellationToken);
                if (refused.Count > 0)
                {
                    foreach (string refusal in refused)
                        log.Error(refusal);
                    return DeployStepResult.Failed(string.Join(" ", refused));
                }
            }

            log.Success($"{_grantee.Name} holds {reads.Count(read => read.State == AccessGrantState.Held)} of {LogDetail.Plural(grants.Count, "role")} on {_resourceName}.");

            return DeployStepResult.Ok(
                Name,
                new Dictionary<string, string>
                {
                    ["Principal"] = principal.ObjectId,
                    ["Roles"] = string.Join(", ", reads.Select(read => $"{read.Grant.Role} on {read.ScopeName}: {read.State}"))
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{Name} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{Name} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
