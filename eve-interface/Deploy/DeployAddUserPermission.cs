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

// What add_user needs on the test copy alone: its function app's identity may make an account, and owns the copy's own Eve Users, so it may change that one
// group. Then the one pretend person the copy made with it is deleted. Refused for any other instance, since the owner's yes was for the copy.
// decision-eve-adds-people-as-her-own-identity
public sealed class DeployAddUserPermission : IDeployStep
{
    public const string StepId = "test-deploy-add-user-permission";
    public const string Permission = "User.Create";

    // Microsoft Graph's own application id, the same in every tenant.
    public const string GraphApplicationId = "00000003-0000-0000-c000-000000000000";
    private const string GraphScope = "https://graph.microsoft.com/.default";

    // The pretend person the copy adds once; the tag on its group says they were added and deleted, so they are not added again.
    public const string PretendPerson = "eve-pretend-person";
    public const string TriedTag = "maas-add-user-tried";

    public const string OnlyTheTestCopy = "Only the test copy may be given this, since the live eve's is a yes of its own";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployAddUserPermission(Func<string, TokenCredential> credentialFactory) => _credentialFactory = credentialFactory;

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => context.CallHandlerName;

    // What the identity holds, read from the directory: whether it may make accounts and owns the group, and anything it holds past those two.
    public sealed record Holding(bool MayCreate, bool OwnsGroup, IReadOnlyList<string> Beyond);

    // The permission's id in this tenant, from Microsoft Graph's own list of what an application may be given.
    public static string? PermissionId(JsonElement graph)
        => Values(graph, "appRoles").FirstOrDefault(role => Text(role, "value") == Permission) is { ValueKind: JsonValueKind.Object } found ? Text(found, "id") : null;

    public static Holding Read(JsonElement assignments, JsonElement owned, string graphId, string permissionId, string groupId)
    {
        var onGraph = Values(assignments, "value").Where(item => Text(item, "resourceId") == graphId).Select(item => Text(item, "appRoleId") ?? "unnamed").ToArray();
        var owns = Values(owned, "value").Select(item => Text(item, "id") ?? "unnamed").ToArray();
        return new Holding(onGraph.Contains(permissionId), owns.Contains(groupId),
            [.. onGraph.Where(id => id != permissionId).Select(id => $"the Microsoft Graph permission {id}"), .. owns.Where(id => id != groupId).Select(id => $"owning {id}")]);
    }

    private static IEnumerable<JsonElement> Values(JsonElement page, string name)
        => page.ValueKind == JsonValueKind.Object && page.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    private static string? Text(JsonElement item, string name) => DeployAzureApplicationRegistration.GetString(item, name);

    private sealed record Found(string Token, string PrincipalId, string GroupId, string GraphId, string PermissionId, Holding Holding, string? PretendPersonId);

    private static async Task<JsonElement> GetAsync(string token, string path, CancellationToken cancellationToken)
    {
        using var page = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Get, path, token, null, cancellationToken);
        return page?.RootElement.Clone() ?? default;
    }

    private async Task<Found> FindAsync(DeployContext context, CancellationToken cancellationToken)
    {
        if (!context.SharesParents)
            throw new InvalidOperationException(OnlyTheTestCopy);
        var credential = _credentialFactory(context.TenantId);
        var identity = await RoleAssignmentGrantee.CallHandler.ReadAsync(credential, context, waitForDirectory: true, cancellationToken);
        string principal = identity.Principal?.ObjectId ?? throw new InvalidOperationException($"{context.CallHandlerName}'s identity was not found: {identity.Detail}");
        string token = (await credential.GetTokenAsync(new TokenRequestContext([GraphScope]), cancellationToken)).Token;
        string group = await DeployEveUsers.ResolveGroupIdAsync(credential, context, cancellationToken)
            ?? throw new InvalidOperationException($"{DeployEveUsers.Name(context)} does not exist yet; deploy Test Deploy Eve Users first.");

        var graph = Values(await GetAsync(token, $"servicePrincipals?$filter=appId eq '{GraphApplicationId}'&$select=id,appRoles", cancellationToken), "value").FirstOrDefault();
        string permission = PermissionId(graph) ?? throw new InvalidOperationException($"Microsoft Graph offers no {Permission} in this tenant.");
        string graphId = Text(graph, "id")!;
        var holding = Read(await GetAsync(token, $"servicePrincipals/{principal}/appRoleAssignments", cancellationToken),
            await GetAsync(token, $"servicePrincipals/{principal}/ownedObjects?$select=id", cancellationToken), graphId, permission, group);

        string? person = null;
        if (await DeployEveUsers.ResolveDefaultDomainAsync(credential, cancellationToken) is { } domain)
            person = Values(await GetAsync(token, $"users?$filter=userPrincipalName eq '{PretendPerson}@{domain}'&$select=id", cancellationToken), "value").Select(item => Text(item, "id")).FirstOrDefault();
        return new Found(token, principal, group, graphId, permission, holding, person);
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            var found = await FindAsync(context, cancellationToken);
            string name = context.CallHandlerName;
            if (found.Holding.Beyond.Count > 0)
                return DeployStepPresence.Differs($"{name} holds more than it was given: {string.Join(", ", found.Holding.Beyond)}");
            if (!found.Holding.MayCreate || !found.Holding.OwnsGroup)
                return DeployStepPresence.Differs($"{name} may not yet {(found.Holding.MayCreate ? "change who is in" : "make an account for")} {DeployEveUsers.Name(context)}");
            return found.PretendPersonId is null
                ? DeployStepPresence.Exists($"{name} | {Permission}, owner of {DeployEveUsers.Name(context)}, nothing more")
                : DeployStepPresence.Differs($"{PretendPerson} is there and is deleted when this row runs");
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        string group = DeployEveUsers.Name(context), name = context.CallHandlerName;
        try
        {
            var found = await FindAsync(context, cancellationToken);
            if (!found.Holding.MayCreate)
            {
                log.Step($"Letting {name} make an account, with {Permission} and nothing wider");
                using var _ = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Post, $"servicePrincipals/{found.GraphId}/appRoleAssignedTo", found.Token,
                    new Dictionary<string, object> { ["principalId"] = found.PrincipalId, ["resourceId"] = found.GraphId, ["appRoleId"] = found.PermissionId }, cancellationToken);
            }
            if (!found.Holding.OwnsGroup)
            {
                log.Step($"Making {name} an owner of {group}, its own group alone");
                using var _ = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Post, $"groups/{found.GroupId}/owners/$ref", found.Token,
                    DeployEveUsers.MemberReference(found.PrincipalId), cancellationToken);
            }
            if (found.PretendPersonId is { } person)
            {
                // The tag first: a deletion that then fails is tried again on the next run, and nobody is added twice.
                await TagAsync(context, cancellationToken);
                log.Step($"Deleting {PretendPerson}, the one pretend person the copy added");
                using var _ = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Delete, $"users/{person}", found.Token, null, cancellationToken);
            }
            if (found.Holding.Beyond.Count > 0)
            {
                string more = $"{name} holds more than it was given: {string.Join(", ", found.Holding.Beyond)}. Take it away in the Entra admin center.";
                log.Error(more);
                return DeployStepResult.Failed(more);
            }

            string summary = $"{name} may make an account and change who is in {group}, and holds nothing more in the directory"
                + (found.PretendPersonId is null ? string.Empty : $"; {PretendPerson} was there and is deleted");
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string> { ["Name"] = name, ["Permission"] = Permission, ["Group"] = group });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{Id} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{Id} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    private async Task TagAsync(DeployContext context, CancellationToken cancellationToken)
    {
        var subscription = await new global::Azure.ResourceManager.ArmClient(_credentialFactory(context.TenantId), context.SubscriptionId).GetDefaultSubscriptionAsync(cancellationToken);
        var group = await subscription.GetResourceGroupAsync(context.PermanentResourceGroupName, cancellationToken);
        await group.Value.AddTagAsync(TriedTag, "yes", cancellationToken);
    }
}
