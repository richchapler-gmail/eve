using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;


namespace maas.Deploy;

// One role a principal the manifest names is given at one scope; OfLiveEve when it is her own factory or gateway and not the copy's that holds it.
public sealed record DeclaredRole(string Principal, string Role, string Scope, bool OfLiveEve = false);

// Names every managed identity and role assignment in the live eve's group and each test copy's that the manifest does not declare, since a try may make
// a second identity there, trusted from outside, that outlives its branch. It deletes nothing. decision-every-group-names-who-nobody-declared
public sealed class CheckGroupAccess(Func<string, TokenCredential> credentialFactory, Func<string?> administrator, Func<string?>? repository = null) : IDeployStep
{
    public const string StepId = "group-access";
    private const string IdentityApiVersion = "2023-01-31";

    private readonly Func<string?> _repository = repository ?? DeployGitHubDeployIdentity.RepositoryOfClone;

    public string Id => StepId;

    public TimeSpan ProbeTimeout => TimeSpan.FromMinutes(2);

    // The live eve first, then each copy: every instance whose group is read.
    public static IReadOnlyList<DeployContext> Instances(DeployContext context) => [context.LiveEve(), .. context.LiveEve().TestCopyContexts()];

    // The identities each group may hold: the live eve's holds the deploy identity of every instance, and a copy's holds none.
    public static IReadOnlyDictionary<string, DeployContext> DeclaredIdentities(DeployContext instance, IReadOnlyList<DeployContext> instances)
        => (instance.SharesParents ? [] : instances).ToDictionary(DeployGitHubDeployIdentity.IdentityName, StringComparer.OrdinalIgnoreCase);

    // Every Azure role the manifest gives in one instance, by the name it gives the principal; a copy's own identity is a copy's alone.
    public static IReadOnlyList<DeclaredRole> DeclaredRoles(DeployContext instance)
        => [.. DeployManifest.Resources(instance).SelectMany(resource => resource.Grants)
            .Where(grant => grant.Mechanism == GrantMechanisms.Arm && (instance.SharesParents || grant.Principal != RoleAssignmentGrantee.TestCopyKey))
            .Select(grant => (grant.GrantedBy, grant.Principal)).Distinct()
            .SelectMany(row => DeployAccess.GrantsFrom(row.GrantedBy, instance).Select(grant => new DeclaredRole(row.Principal, grant.Role, grant.Scope))),
            .. instance.SharesParents ? RolesOfLiveEveOn(instance) : []];

    // What the live eve's own identities hold on a copy, as her factory reads its bill: the test instance's rows with no twin. decision-test-copies-share-one-storage-account
    private static IEnumerable<DeclaredRole> RolesOfLiveEveOn(DeployContext copy)
        => DeployManifest.Steps()
            .Where(row => row.RoleAssignment is { } named && named.Grantee != RoleAssignmentGrantee.TestCopyKey && (row.EachCopy || !copy.SharesStorage)
                && DeployStepCatalog.IsTestOnly(row, DeployManifest.Steps()))
            .SelectMany(row => DeployAccess.GrantsFrom(DeployRoleAssignment.IdFor(RoleAssignmentGrantee.ForKey(row.RoleAssignment!.Grantee, () => null), row.RoleAssignment.Resource), copy)
                .Select(grant => new DeclaredRole(row.RoleAssignment!.Grantee, grant.Role, grant.Scope, OfLiveEve: true)));

    // One role held, as compared: Azure answers ids in whichever case they were sent.
    public static string Held(string principalId, string roleId, string scope) => $"{principalId}|{roleId}|{scope.TrimEnd('/')}".ToLowerInvariant();

    // The identities in a group that nobody declared, and the declared ones that trust somebody they should not.
    public static IReadOnlyList<string> UnknownIdentities(string group, IReadOnlyDictionary<string, string> trustsByIdentity, IReadOnlyDictionary<string, DeployContext> declared, string mainSubject)
        => [.. trustsByIdentity.Select(identity => !declared.TryGetValue(identity.Key, out var owner)
                ? $"{group} holds the identity {identity.Key}, which is not declared and trusts {(DeployGitHubDeployIdentity.EveryTrust(identity.Value) is { Count: > 0 } every ? string.Join(", ", every) : "nobody outside")}"
                : DeployGitHubDeployIdentity.TrustsAsDeclared(owner, identity.Value, mainSubject) ? null : DeployGitHubDeployIdentity.NotAsDeclared(owner, identity.Value, mainSubject))
            .OfType<string>()];

    // Whether the resource a role was given on is gone, so the role reaches nothing: Azure keeps an assignment after what it was on is deleted. A role on
    // the group itself, or a list of resources nobody could read, is never taken as gone.
    public static bool IsGone(string groupId, string scope, IReadOnlyCollection<string>? resourceIds)
        => resourceIds is not null && scope.StartsWith($"{groupId}/providers/", StringComparison.OrdinalIgnoreCase)
            && !resourceIds.Any(id => $"{scope}/".StartsWith($"{id}/", StringComparison.OrdinalIgnoreCase));

    // The assignments made in a group, not above it, that match no declared role. Each is named by its own id, which finds it in Azure, and never by the
    // principal's, since a run's log is public.
    public static IReadOnlyList<(string Said, bool Gone)> UnknownAssignments(string group, string groupId, IEnumerable<JsonElement> assignments, IReadOnlySet<string> declared, IReadOnlyCollection<string>? resourceIds = null)
        => [.. assignments.Select(assignment =>
            {
                var properties = assignment.GetProperty("properties");
                string Text(string name) => properties.TryGetProperty(name, out var value) ? value.GetString() ?? string.Empty : string.Empty;
                string scope = Text("scope").TrimEnd('/');
                string roleId = Text("roleDefinitionId").Split('/').Last();
                if (!$"{scope}/".StartsWith($"{groupId}/", StringComparison.OrdinalIgnoreCase) || declared.Contains(Held(Text("principalId"), roleId, scope)))
                    return ((string Said, bool Gone)?)null;
                bool gone = IsGone(groupId, scope, resourceIds);
                string role = DeployManifest.Roles().FirstOrDefault(known => string.Equals(known.Id, roleId, StringComparison.OrdinalIgnoreCase))?.Name ?? $"the role {roleId}";
                return ($"{group}: a {Text("principalType")} holds {role} on {scope.Split('/').Last()}, {(gone ? "which is gone" : "which is not declared")}, assignment {assignment.GetProperty("name").GetString()}", gone);
            })
            .Where(found => found is not null).Select(found => found!.Value)];

    // Main's deploy fails on anybody unknown and on a list it could not read, never on a role left on something gone; a copy's try only says so, since one branch's leftover is not the next one's fault.
    public static (bool MayGoOn, string Said) Judge(DeployContext context, IReadOnlyList<string> unread, IReadOnlyList<string> unknown, IReadOnlyList<string> gone, int groups)
        => unread.Count + unknown.Count == 0
            ? (true, string.Join("; ", gone.Prepend($"every identity and role in {groups} groups is declared")))
            : (context.SharesParents, string.Join("; ", unknown.Concat(unread).Concat(gone)));

    private async Task<(bool MayGoOn, string Said)> ReadAsync(DeployContext context, CancellationToken cancellationToken)
    {
        if (_repository() is not { } named)
            return (false, "no github.com remote named origin in .git/config, so nobody can say whom to trust");
        string subject = await DeployGitHubDeployIdentity.SubjectOfAsync(named, cancellationToken);
        var credential = credentialFactory(context.TenantId);
        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);

        var instances = Instances(context);
        var unread = new List<string>();
        var unknown = new List<string>();
        var gone = new List<string>();
        var declared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var instance in instances)
            declared.UnionWith(await DeclaredAsync(credential, http, instance, unread, cancellationToken));

        foreach (var instance in instances)
        {
            string group = instance.PermanentResourceGroupName;
            string groupId = $"/subscriptions/{instance.SubscriptionId}/resourceGroups/{group}";

            var (identities, identitiesSaid) = await DeployArm.ListAsync(http, $"{groupId}/providers/Microsoft.ManagedIdentity/userAssignedIdentities?api-version={IdentityApiVersion}", cancellationToken);
            var trusts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (identities is null)
                unread.Add($"the identities in {group} could not be read: {identitiesSaid}");
            foreach (var identity in identities ?? [])
            {
                using var response = await http.GetAsync($"{DeployArm.BaseUri}{identity.GetProperty("id").GetString()}/federatedIdentityCredentials?api-version={IdentityApiVersion}", cancellationToken);
                trusts[identity.GetProperty("name").GetString()!] = await response.Content.ReadAsStringAsync(cancellationToken);
            }
            unknown.AddRange(UnknownIdentities(group, trusts, DeclaredIdentities(instance, instances), subject));

            var (assignments, assignmentsSaid) = await DeployArm.ListAsync(http, $"{groupId}/providers/Microsoft.Authorization/roleAssignments?api-version={DeployArm.RoleAssignmentApiVersion}", cancellationToken);
            if (assignments is null)
                unread.Add($"the roles in {group} could not be read: {assignmentsSaid}");
            var (resources, _) = await DeployArm.ListAsync(http, $"{groupId}/resources?api-version=2021-04-01", cancellationToken);
            string[]? resourceIds = resources?.Select(resource => resource.GetProperty("id").GetString()!).ToArray();
            foreach (var found in UnknownAssignments(group, groupId, assignments ?? [], declared, resourceIds))
                (found.Gone ? gone : unknown).Add(found.Said);
        }

        return Judge(context, unread, unknown, gone, instances.Count);
    }

    // The declared roles of one instance with each principal read; one not made yet holds nothing and is passed over.
    private async Task<IReadOnlyList<string>> DeclaredAsync(TokenCredential credential, HttpClient http, DeployContext instance, List<string> unread, CancellationToken cancellationToken)
    {
        var held = new List<string>();
        foreach (var byPrincipal in DeclaredRoles(instance).GroupBy(role => (role.Principal, role.OfLiveEve)))
        {
            var principals = new List<string>();
            // GitHub's identity runs the person's rows too, so it holds the roles declared for the person beside them.
            if (byPrincipal.Key.Principal == "signed-in-user")
                principals.AddRange(new[] { administrator() }.OfType<string>());
            var grantee = byPrincipal.Key.Principal switch
            {
                "signed-in-user" or "github-deploy-identity" => RoleAssignmentGrantee.GitHubDeploy.AtSharedParents(),
                var key => RoleAssignmentGrantee.ForKey(key, () => null)
            };
            if (byPrincipal.Key.OfLiveEve)
                grantee = grantee.AtSharedParents();
            var read = await grantee.ReadAsync(credential, instance, waitForDirectory: false, cancellationToken);
            if (read.Unreadable)
                unread.Add($"{grantee.Name} of {instance.PermanentPrefix} could not be read");
            if (read.Principal is { } principal)
                principals.Add(principal.ObjectId);

            foreach (var role in byPrincipal)
            {
                if (await DeployAccess.ResolveRoleIdAsync(http, instance.SubscriptionId, role.Role, cancellationToken) is { } roleId)
                    held.AddRange(principals.Select(principalId => Held(principalId, roleId, role.Scope)));
            }
        }
        return held;
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            var (mayGoOn, said) = await ReadAsync(context, cancellationToken);
            return mayGoOn ? DeployStepPresence.Exists(said) : DeployStepPresence.Differs(said);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        try
        {
            // Scratch, never to go live: whether the two replaced Foundry accounts were used.
            using (var http = await DeployArmCredential.CreateClientAsync(credentialFactory(context.TenantId), TimeSpan.FromSeconds(60), cancellationToken))
                foreach (string account in new[] { "eveaif", "eveif", "evef" })
                {
                    string id = $"/subscriptions/{context.SubscriptionId}/resourceGroups/everg/providers/Microsoft.CognitiveServices/accounts/{account}";
                    async Task<(int Status, JsonElement Root)> Ask(string path)
                    {
                        using var response = await http.GetAsync($"{DeployArm.BaseUri}{id}{path}", cancellationToken);
                        string body = await response.Content.ReadAsStringAsync(cancellationToken);
                        using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                        return ((int)response.StatusCode, document.RootElement.Clone());
                    }
                    var (status, _) = await Ask("?api-version=2024-10-01");
                    var (deployedStatus, deployed) = await Ask("/deployments?api-version=2024-10-01");
                    string models = deployed.TryGetProperty("value", out var list) ? $"{list.GetArrayLength()} [{string.Join(", ", list.EnumerateArray().Select(item => item.GetProperty("name").GetString()))}]" : "unread";
                    var said30 = new List<string>();
                    foreach (string metric in new[] { "TotalCalls", "SuccessfulCalls", "AzureOpenAIRequests", "ModelRequests" })
                    {
                        var (metricStatus, metrics) = await Ask($"/providers/Microsoft.Insights/metrics?api-version=2018-01-01&metricnames={metric}&aggregation=Total&interval=P1D&timespan={DateTime.UtcNow.AddDays(-30):yyyy-MM-ddTHH:mm:ssZ}/{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}");
                        var totals = metrics.TryGetProperty("value", out var series)
                            ? series.EnumerateArray().SelectMany(one => one.GetProperty("timeseries").EnumerateArray()).SelectMany(one => one.GetProperty("data").EnumerateArray())
                                .Select(point => point.TryGetProperty("total", out var total) ? total.GetDouble() : (double?)null).ToArray() : [];
                        said30.Add($"{metric} {metricStatus}: {totals.Sum() ?? 0} over {totals.Count(total => total is not null)} of {totals.Length} days");
                    }
                    foreach (string dimension in new[] { "ApiName", "OperationName" })
                    {
                        var (splitStatus, split) = await Ask($"/providers/Microsoft.Insights/metrics?api-version=2018-01-01&metricnames=TotalCalls&aggregation=Total&interval=P1D&$filter={Uri.EscapeDataString($"{dimension} eq '*'")}&timespan={DateTime.UtcNow.AddDays(-30):yyyy-MM-ddTHH:mm:ssZ}/{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}");
                        var days = split.TryGetProperty("value", out var parts)
                            ? parts.EnumerateArray().SelectMany(one => one.GetProperty("timeseries").EnumerateArray()).SelectMany(one =>
                                one.GetProperty("data").EnumerateArray().Where(point => point.TryGetProperty("total", out var total) && total.GetDouble() > 0)
                                    .Select(point => $"{string.Join("/", one.GetProperty("metadatavalues").EnumerateArray().Select(value => value.GetProperty("value").GetString()))} {point.GetProperty("timeStamp").GetString()![..10]} x{point.GetProperty("total").GetDouble()}")) : [];
                        if (account != "evef") log.Success($"OLD ACCOUNT {account} by {dimension} {splitStatus}: {string.Join(", ", days)}");
                    }
                    log.Success($"OLD ACCOUNT {account}: account {status}; deployments {deployedStatus}: {models}; {string.Join("; ", said30)}");
                }
            var (mayGoOn, said) = await ReadAsync(context, cancellationToken);
            if (mayGoOn)
                log.Success(said);
            else
                log.Error(said);
            return mayGoOn ? DeployStepResult.SkippedAsAlreadyMatched(said) : DeployStepResult.Failed(said);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"Who holds what in the groups could not be read: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
