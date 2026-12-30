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

// What add_user needs and nothing wider: the function app's identity may make an account, and owns its own instance's Eve Users, so it may change that one
// group. The live eve keeps both. On the test copy, once the one pretend person it made is there, they are deleted, both are taken away and neither is given
// again, since the copy runs any pushed branch before anyone reads it.
// decision-eve-adds-people-as-her-own-identity
public sealed class DeployAddUserPermission : IDeployStep
{
    public const string StepId = "github-deploy-add-user-permission";
    public const string Permission = "User.Create";

    // Microsoft Graph's own application id, the same in every tenant.
    public const string GraphApplicationId = "00000003-0000-0000-c000-000000000000";
    private const string GraphScope = "https://graph.microsoft.com/.default";

    // The pretend person the copy adds once; the tag on its group says they were added and deleted, so they are not added again.
    public const string PretendPerson = "eve-pretend-person";
    public const string TriedTag = "maas-add-user-tried";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployAddUserPermission(Func<string, TokenCredential> credentialFactory) => _credentialFactory = credentialFactory;

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => context.CallHandlerName;

    // What the identity holds, read from the directory: whether it may make accounts and owns the group, and anything it holds past those two.
    public sealed record Holding(bool MayCreate, bool OwnsGroup, IReadOnlyList<string> Beyond, string? AssignmentId = null);

    public enum Work { Grant, Own, Tag, Delete, TakeBack, Disown }

    // What a run does, in order. The try is over once the person is there or the tag says so; from then on holding nothing is what is right. The tag goes
    // on first, so a run that fails after it never gives anything again, and what it left undone is done by the next. The live eve's lasts: she has no try, so
    // nothing there is ever taken back and nobody deleted.
    public static IReadOnlyList<Work> Next(bool lasts, bool tried, bool personThere, Holding holding)
    {
        if (lasts || (!tried && !personThere))
            return [.. holding.MayCreate ? Array.Empty<Work>() : [Work.Grant], .. holding.OwnsGroup ? Array.Empty<Work>() : [Work.Own]];
        return [.. tried ? Array.Empty<Work>() : [Work.Tag], .. holding.MayCreate ? [Work.TakeBack] : Array.Empty<Work>(),
            .. holding.OwnsGroup ? [Work.Disown] : Array.Empty<Work>(), .. personThere ? [Work.Delete] : Array.Empty<Work>()];
    }

    // The permission's id in this tenant, from Microsoft Graph's own list of what an application may be given.
    public static string? PermissionId(JsonElement graph)
        => Values(graph, "appRoles").FirstOrDefault(role => Text(role, "value") == Permission) is { ValueKind: JsonValueKind.Object } found ? Text(found, "id") : null;

    public static Holding Read(JsonElement assignments, JsonElement owned, string graphId, string permissionId, string groupId)
    {
        var onGraph = Values(assignments, "value").Where(item => Text(item, "resourceId") == graphId).Select(item => Text(item, "appRoleId") ?? "unnamed").ToArray();
        var owns = Values(owned, "value").Select(item => Text(item, "id") ?? "unnamed").ToArray();
        return new Holding(onGraph.Contains(permissionId), owns.Contains(groupId),
            [.. onGraph.Where(id => id != permissionId).Select(id => $"the Microsoft Graph permission {id}"), .. owns.Where(id => id != groupId).Select(id => $"owning {id}")],
            Values(assignments, "value").Where(item => Text(item, "resourceId") == graphId && Text(item, "appRoleId") == permissionId).Select(item => Text(item, "id")).FirstOrDefault());
    }

    private static IEnumerable<JsonElement> Values(JsonElement page, string name)
        => page.ValueKind == JsonValueKind.Object && page.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    private static string? Text(JsonElement item, string name) => DeployAzureApplicationRegistration.GetString(item, name);

    private sealed record Found(string Token, string PrincipalId, string GroupId, string GraphId, string PermissionId, Holding Holding, string? PretendPersonId, bool Tried, bool Lasts)
    {
        public IReadOnlyList<Work> Next => DeployAddUserPermission.Next(Lasts, Tried, PretendPersonId is not null, Holding);

        public bool Over => !Lasts && (Tried || PretendPersonId is not null);
    }

    private static async Task<JsonElement> GetAsync(string token, string path, CancellationToken cancellationToken)
    {
        using var page = await DeployAzureApplicationRegistration.SendAsync(HttpMethod.Get, path, token, null, cancellationToken);
        return page?.RootElement.Clone() ?? default;
    }

    private async Task<Found> FindAsync(DeployContext context, CancellationToken cancellationToken)
    {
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
        bool tried = (await GroupAsync(context, cancellationToken)).Data.Tags.ContainsKey(TriedTag);
        return new Found(token, principal, group, graphId, permission, holding, person, tried, !context.SharesParents);
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            var found = await FindAsync(context, cancellationToken);
            string name = context.CallHandlerName;
            if (found.Holding.Beyond.Count > 0)
                return DeployStepPresence.Differs($"{name} holds more than it was given: {string.Join(", ", found.Holding.Beyond)}");
            if (found.Next.Count > 0)
                return DeployStepPresence.Differs($"{name} is not as it should be yet: {string.Join(", ", found.Next.Select(Words))}");
            return DeployStepPresence.Exists(found.Over ? $"{name} | the try is over and it holds nothing in the directory" : $"{name} | {Permission}, owner of {DeployEveUsers.Name(context)}, nothing more{UntilTried(context)}");
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        string group = DeployEveUsers.Name(context), name = context.CallHandlerName;
        try
        {
            var found = await FindAsync(context, cancellationToken);
            foreach (var work in found.Next)
            {
                log.Step($"{name}: {Words(work)}");
                await DoAsync(work, found, context, cancellationToken);
            }
            if (found.Holding.Beyond.Count > 0)
            {
                string more = $"{name} holds more than it was given: {string.Join(", ", found.Holding.Beyond)}. Take it away in the Entra admin center.";
                log.Error(more);
                return DeployStepResult.Failed(more);
            }

            string summary = found.Over
                ? $"{name}'s try is over: {(found.PretendPersonId is null ? "nobody was left to delete" : $"{PretendPerson} is deleted")}, and it holds nothing in the directory"
                : $"{name} may make an account and change who is in {group}, and nothing more{UntilTried(context)}";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string> { ["Name"] = name, ["Permission"] = Permission, ["Group"] = group });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{name}'s permission to add people was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{name}'s permission to add people failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    private static string UntilTried(DeployContext context) => context.SharesParents ? $", until it has added {PretendPerson}" : string.Empty;

    private static string Words(Work work) => work switch
    {
        Work.Grant => $"given {Permission} and nothing wider",
        Work.Own => "made an owner of its own users group alone",
        Work.Tag => "the try marked over, so nothing is given again",
        Work.TakeBack => $"{Permission} taken back",
        Work.Disown => "no longer an owner of its users group",
        _ => $"{PretendPerson} deleted",
    };

    private async Task DoAsync(Work work, Found found, DeployContext context, CancellationToken cancellationToken)
    {
        if (work == Work.Tag)
        {
            await (await GroupAsync(context, cancellationToken)).AddTagAsync(TriedTag, "yes", cancellationToken);
            return;
        }
        var (method, path, body) = work switch
        {
            Work.Grant => (HttpMethod.Post, $"servicePrincipals/{found.GraphId}/appRoleAssignedTo",
                (object?)new Dictionary<string, object> { ["principalId"] = found.PrincipalId, ["resourceId"] = found.GraphId, ["appRoleId"] = found.PermissionId }),
            Work.Own => (HttpMethod.Post, $"groups/{found.GroupId}/owners/$ref", DeployEveUsers.MemberReference(found.PrincipalId)),
            Work.TakeBack => (HttpMethod.Delete, $"servicePrincipals/{found.PrincipalId}/appRoleAssignments/{found.Holding.AssignmentId}", null),
            Work.Disown => (HttpMethod.Delete, $"groups/{found.GroupId}/owners/{found.PrincipalId}/$ref", null),
            _ => (HttpMethod.Delete, $"users/{found.PretendPersonId}", null),
        };
        using var _ = await DeployAzureApplicationRegistration.SendAsync(method, path, found.Token, body, cancellationToken);
    }

    private async Task<global::Azure.ResourceManager.Resources.ResourceGroupResource> GroupAsync(DeployContext context, CancellationToken cancellationToken)
    {
        var subscription = await new global::Azure.ResourceManager.ArmClient(_credentialFactory(context.TenantId), context.SubscriptionId).GetDefaultSubscriptionAsync(cancellationToken);
        return (await subscription.GetResourceGroupAsync(context.PermanentResourceGroupName, cancellationToken)).Value;
    }
}
