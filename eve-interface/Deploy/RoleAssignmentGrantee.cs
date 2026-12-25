using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.ResourceManager;
using Azure.ResourceManager.AppService;


namespace maas.Deploy;

// The principal a Role Assignment step grants to: the person signed in, or one of Eve's managed identities.
// ApplicationId is what a managed identity's token and Kusto's report carry; a person has none.
public sealed record RoleAssignmentPrincipal(string ObjectId, string? ApplicationId, string PrincipalType)
{
    public const string User = "User";
    public const string ServicePrincipal = "ServicePrincipal";

    public bool IsUser => PrincipalType == User;

    // Every form Kusto documents for this principal, object id first; a fresh managed identity may resolve under only one for a while.
    public string[] KustoIdentifiers(string tenantId)
        => IsUser
            ? [$"aaduser={ObjectId};{tenantId}"]
            : new[] { ObjectId, ApplicationId }
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(id => $"aadapp={id};{tenantId}")
                .ToArray();

    // The bare ids Kusto's principal report is matched against.
    public string[] KustoMatchIds
        => new[] { ObjectId, ApplicationId }.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!).ToArray();
}

// What reading a grantee established: a principal, or why there is none. Unreadable proves nothing about absence.
public sealed record RoleAssignmentGranteeRead(RoleAssignmentPrincipal? Principal, bool Unreadable, string Detail);

// Who a Role Assignment step grants to, named as the step title names it, and how its principal is read.
// The manifest names the same grantee by Key, so a grant and its grantee cannot drift apart.
public sealed class RoleAssignmentGrantee
{
    private readonly Func<TokenCredential, DeployContext, bool, CancellationToken, Task<RoleAssignmentGranteeRead>> _read;

    private RoleAssignmentGrantee(
        string key,
        string name,
        Func<TokenCredential, DeployContext, bool, CancellationToken, Task<RoleAssignmentGranteeRead>> read)
    {
        Key = key;
        Name = name;
        _read = read;
    }

    // The principal name the manifest's grants carry.
    public string Key { get; }

    // The word the step title uses: "Role Assignment {Name} {Resource}".
    public string Name { get; }

    // A run may wait for a just-created identity to reach the directory; a probe asks once.
    public Task<RoleAssignmentGranteeRead> ReadAsync(TokenCredential credential, DeployContext context, bool waitForDirectory, CancellationToken cancellationToken)
        => _read(credential, context, waitForDirectory, cancellationToken);

    // The grantee the manifest names by key; the person needs the reader for their object id.
    // A signed-in service principal, GitHub's identity on a headless run, names its application id, so its grants are made as one.
    public static RoleAssignmentGrantee ForKey(string key, Func<string?> signedInObjectId, Func<string?>? signedInApplicationId = null) => key switch
    {
        "signed-in-user" => SignedInUser(signedInObjectId, signedInApplicationId),
        "call-handler-identity" => CallHandler,
        "data-factory-identity" => DataFactory,
        "data-explorer-identity" => DataExplorer,
        "api-management-identity" => ApiManagement,
        "github-deploy-identity" => GitHubDeploy,
        TestCopyKey => TestCopy,
        _ => throw new InvalidOperationException($"deploy-manifest.json names a role assignment grantee '{key}' that no code reads a principal for.")
    };

    // A test copy's own identity, read in the copy's own group, where every other grantee of a test-only row is the shared instance's.
    public const string TestCopyKey = "test-copy-identity";

    // This grantee read in the instance a test row's instance shares its parents with, since the GitHub deploy identity is prod's and serves test too.
    public RoleAssignmentGrantee AtSharedParents()
        => new(Key, Name, (credential, context, waitForDirectory, cancellationToken) => _read(credential, context.SharedParentsHome(), waitForDirectory, cancellationToken));

    public static RoleAssignmentGrantee SignedInUser(Func<string?> objectIdReader, Func<string?>? applicationIdReader = null)
        => new("signed-in-user", "You", (_, _, _, _) =>
        {
            string? objectId = objectIdReader();
            string? applicationId = applicationIdReader?.Invoke();

            return Task.FromResult(string.IsNullOrWhiteSpace(objectId)
                ? new RoleAssignmentGranteeRead(null, true, "no object id has been captured for the signed-in person; sign in, then check again")
                : string.IsNullOrWhiteSpace(applicationId)
                    ? new RoleAssignmentGranteeRead(new RoleAssignmentPrincipal(objectId!, null, RoleAssignmentPrincipal.User), false, $"the signed-in person, object id {objectId}")
                    : new RoleAssignmentGranteeRead(new RoleAssignmentPrincipal(objectId!, applicationId, RoleAssignmentPrincipal.ServicePrincipal), false, $"the signed-in service principal, object id {objectId}"));
        });

    public static RoleAssignmentGrantee CallHandler { get; } = new("call-handler-identity", "Call Handler", async (credential, context, _, cancellationToken) =>
    {
        string where = $"GET sites/{context.CallHandlerName}";

        try
        {
            var armClient = new ArmClient(credential, context.SubscriptionId);
            var subscription = await armClient.GetDefaultSubscriptionAsync(cancellationToken);
            var resourceGroup = await subscription.GetResourceGroupAsync(context.PermanentResourceGroupName, cancellationToken);
            var site = await resourceGroup.Value.GetWebSites().GetAsync(context.CallHandlerName, cancellationToken);
            string? principalId = site.Value.Data.Identity?.PrincipalId?.ToString();

            return await WithApplicationIdAsync(credential, principalId, where, 1, cancellationToken, site.Value.Id.ToString());
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return new RoleAssignmentGranteeRead(null, false, $"{where} -> 404; deploy the Call Handler step");
        }
        catch (RequestFailedException ex)
        {
            return new RoleAssignmentGranteeRead(null, true, $"{where} -> {ex.Status} {ex.ErrorCode}: {ex.Message.Split('\n')[0].Trim()}");
        }
    });

    public static RoleAssignmentGrantee DataFactory { get; } = new("data-factory-identity", "Data Factory", async (credential, context, waitForDirectory, cancellationToken) =>
    {
        var identity = await DataFactoryIdentity.ReadAsync(credential, context, cancellationToken, directoryAttempts: waitForDirectory ? 3 : 1);

        return identity.PrincipalId is null
            ? new RoleAssignmentGranteeRead(null, identity.State == DataFactoryIdentity.State.Unreadable, $"{identity.Detail}; deploy the Azure Data Factory step")
            : new RoleAssignmentGranteeRead(new RoleAssignmentPrincipal(identity.PrincipalId, identity.ApplicationId, RoleAssignmentPrincipal.ServicePrincipal), false, identity.Detail);
    });

    public static RoleAssignmentGrantee DataExplorer { get; } = new("data-explorer-identity", "Data Explorer", async (credential, context, _, cancellationToken) =>
    {
        string clusterId = DeployManifest.ArmIdFor(DeployAzureDataExplorer.StepId, context);
        string where = $"GET clusters/{DeployAzureDataExplorer.ClusterName(context)}";

        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
        using var response = await http.GetAsync($"{DeployArm.BaseUri}{clusterId}?api-version=2023-08-15", cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return new RoleAssignmentGranteeRead(null, false, $"{where} -> 404; deploy the Azure Data Explorer step");

        if (!response.IsSuccessStatusCode)
            return new RoleAssignmentGranteeRead(null, true, $"{where} -> {(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}");

        return new RoleAssignmentGranteeRead(
            DataFactoryIdentity.PrincipalIdIn(body) is { Length: > 0 } principalId
                ? new RoleAssignmentPrincipal(principalId, null, RoleAssignmentPrincipal.ServicePrincipal)
                : null,
            false,
            $"{where} -> 200");
    });

    public static RoleAssignmentGrantee ApiManagement { get; } = new("api-management-identity", "API Management", async (credential, context, _, cancellationToken) =>
    {
        string serviceId = DeployAzureApiManagement.ServiceResourceId(context);
        string where = $"GET service/{DeployAzureApiManagement.ServiceName(context)}";

        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
        using var response = await http.GetAsync($"{DeployArm.BaseUri}{serviceId}?api-version={DeployAzureApiManagement.ApiVersion}", cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return new RoleAssignmentGranteeRead(null, false, $"{where} -> 404; deploy the Azure API Management step");

        if (!response.IsSuccessStatusCode)
            return new RoleAssignmentGranteeRead(null, true, $"{where} -> {(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}");

        return DataFactoryIdentity.PrincipalIdIn(body) is { Length: > 0 } principalId
            ? new RoleAssignmentGranteeRead(new RoleAssignmentPrincipal(principalId, null, RoleAssignmentPrincipal.ServicePrincipal), false, $"{where} -> 200, principalId {principalId}")
            : new RoleAssignmentGranteeRead(null, false, $"{where} -> 200, no system-assigned identity; deploy the Azure API Management step");
    });

    // The user-assigned identity GitHub signs in as; its clientId is the application id a token carries.
    public static RoleAssignmentGrantee GitHubDeploy { get; } = new("github-deploy-identity", "GitHub Deploy",
        (credential, context, _, cancellationToken) => DeployIdentityAsync(credential, context, "deploy the GitHub Deploy Identity step", cancellationToken));

    // The identity one test copy's tries sign in as, named the same way from the copy's own prefix. decision-each-test-copy-signs-in-as-itself
    public static RoleAssignmentGrantee TestCopy { get; } = new(TestCopyKey, "Test Copy",
        (credential, context, _, cancellationToken) => DeployIdentityAsync(credential, context, "deploy the Test Deploy Own Identity step", cancellationToken));

    private static async Task<RoleAssignmentGranteeRead> DeployIdentityAsync(TokenCredential credential, DeployContext context, string whenMissing, CancellationToken cancellationToken)
    {
        string where = $"GET userAssignedIdentities/{DeployGitHubDeployIdentity.IdentityName(context)}";

        using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
        using var response = await http.GetAsync($"{DeployArm.BaseUri}{DeployGitHubDeployIdentity.IdentityResourceId(context)}?api-version=2023-01-31", cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return new RoleAssignmentGranteeRead(null, false, $"{where} -> 404; {whenMissing}");

        if (!response.IsSuccessStatusCode)
            return new RoleAssignmentGranteeRead(null, true, $"{where} -> {(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}");

        return DeployGitHubDeployIdentity.PrincipalIdIn(body) is { Length: > 0 } principalId
            ? new RoleAssignmentGranteeRead(new RoleAssignmentPrincipal(principalId, DeployGitHubDeployIdentity.ClientIdIn(body), RoleAssignmentPrincipal.ServicePrincipal), false, $"{where} -> 200, principalId {principalId}")
            : new RoleAssignmentGranteeRead(null, false, $"{where} -> 200, no principal yet");
    }

    // A managed identity's application id, which the directory knows and ARM does not; asked once, because ARM and Kusto grants need only the object id.
    private static async Task<RoleAssignmentGranteeRead> WithApplicationIdAsync(
        TokenCredential credential,
        string? principalId,
        string detail,
        int attempts,
        CancellationToken cancellationToken,
        string? resourceId = null)
    {
        if (string.IsNullOrWhiteSpace(principalId))
            return new RoleAssignmentGranteeRead(null, false, $"{detail}; no system-assigned identity");

        string? applicationId = null;

        for (int attempt = 1; attempt <= attempts && applicationId is null; attempt++)
        {
            try
            {
                applicationId = await DeployAzureApplicationRegistration.ResolveServicePrincipalApplicationIdAsync(credential, principalId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                detail = $"{detail}; the directory did not name its application id ({ex.Message.Split('\n')[0].Trim()})";
            }
        }

        // A caller that may not read the directory asks ARM for the identity's client id instead.
        if (applicationId is null && resourceId is not null)
        {
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);
            applicationId = await DataFactoryIdentity.SystemAssignedClientIdAsync(http, resourceId, cancellationToken);
        }

        return new RoleAssignmentGranteeRead(new RoleAssignmentPrincipal(principalId, applicationId, RoleAssignmentPrincipal.ServicePrincipal), false, $"{detail}, principalId {principalId}");
    }
}
