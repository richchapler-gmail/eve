using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;


namespace maas.Deploy;

// One custom role: its name, what it is for, and every action and data action it gives.
public sealed record CustomRole(string Name, string Description, IReadOnlyList<string> Actions)
{
    public IReadOnlyList<string> DataActions { get; init; } = [];

    // Made by the instance that shares no parents alone, so a test copy gets no role that could reach the live eve's.
    public bool LiveOnly { get; init; }
}

// A custom role, made once by the person, since every built-in role that gives what its holder needs gives more.
// decision-each-test-copy-signs-in-as-itself
public sealed class DeployCustomRole : IDeployStep
{
    public const string SharedGroupStepId = "test-deploy-role-definition";
    public const string DatabaseStepId = "test-deploy-database-role-definition";
    public const string BackupSignerStepId = "backup-signer-role-definition";

    // Signing and reading the public half, held by the function app on the one backup signing key.
    public static CustomRole BackupSigner { get; } = new("eve Backup Signer", "Signs with a Key Vault key and reads its public half, and nothing else.", [])
    {
        DataActions = ["Microsoft.KeyVault/vaults/keys/read", "Microsoft.KeyVault/vaults/keys/sign/action"],
        LiveOnly = true
    };

    // In the live eve's group. No delete and no cancel, which would let a try stop a deploy of the live eve.
    public static CustomRole SharedGroup { get; } = new("eve Test Copy", "Lets a test copy of eve record its deployments under the parents it shares, and start their cluster.",
    [
        "Microsoft.Resources/subscriptions/resourceGroups/read",
        "Microsoft.Resources/deployments/read",
        "Microsoft.Resources/deployments/write",
        "Microsoft.Resources/deployments/validate/action",
        "Microsoft.Resources/deployments/operations/read",
        "Microsoft.Resources/deployments/operationstatuses/read",
        "Microsoft.Kusto/clusters/start/action"
    ]);

    // On its own database. No data connection, by either of the names Azure has for one, since a connection reads every hub as the cluster, and no
    // script, since one may ask to run on the whole cluster; the schema is written as the database's admin instead.
    public static CustomRole Database { get; } = new("eve Test Copy Database", "Lets a test copy of eve write its own Data Explorer database, and no data connection or script on it.",
    [
        "Microsoft.Kusto/clusters/databases/read",
        "Microsoft.Kusto/clusters/databases/write"
    ]);

    private const string TemplateResource = "eve.Deploy.custom-role.json";
    private const string ApiVersion = "2022-04-01";

    private readonly CustomRole _role;
    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployCustomRole(Func<string, TokenCredential> credentialFactory, string id, CustomRole role)
    {
        _credentialFactory = credentialFactory;
        Id = id;
        _role = role;
    }

    public string Id { get; }

    public string? ExpectedName(DeployContext context) => _role.Name;

    public static Dictionary<string, JsonNode?> TemplateParameters(CustomRole role) => new()
    {
        ["roleId"] = DeployManifest.RoleId(role.Name),
        ["roleName"] = role.Name,
        ["roleDescription"] = role.Description,
        ["actions"] = Array(role.Actions),
        ["dataActions"] = Array(role.DataActions)
    };

    private static JsonArray Array(IReadOnlyList<string> actions) => new(actions.Select(action => (JsonNode?)JsonValue.Create(action)).ToArray());

    private static string Gives(CustomRole role) => $"{role.Actions.Count + role.DataActions.Count} actions";

    // Why this run makes no role; null when it does.
    public static string? NotMadeHere(CustomRole role, DeployContext context)
        => role.LiveOnly && context.SharesParents ? $"a test copy is given no {role.Name}" : null;

    // The actions the live role gives, from ARM's {"properties":{"permissions":[{"actions":[…],"dataActions":[…]}]}}, so a role widened by hand never
    // reads as this one.
    public static bool Matches(CustomRole role, string body)
    {
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("properties", out var properties) || !properties.TryGetProperty("permissions", out var permissions))
            return false;
        string[] Listed(string name) => permissions.EnumerateArray()
            .SelectMany(permission => permission.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(item => item.GetString() ?? string.Empty) : [])
            .ToArray();
        return Listed("dataActions").ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(role.DataActions) && Listed("actions").ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(role.Actions);
    }

    private string RoleUri(DeployContext context)
        => $"{DeployArm.BaseUri}/subscriptions/{context.SubscriptionId}/resourceGroups/{context.ParentResourceGroupName}/providers/Microsoft.Authorization/roleDefinitions/{DeployManifest.RoleId(_role.Name)}?api-version={ApiVersion}";

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            if (NotMadeHere(_role, context) is { } nothing)
                return DeployStepPresence.Exists(nothing);
            using var http = await DeployArmCredential.CreateClientAsync(_credentialFactory(context.TenantId), TimeSpan.FromSeconds(30), cancellationToken);
            using var response = await http.GetAsync(RoleUri(context), cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            string evidence = $"GET roleDefinitions -> {(int)response.StatusCode}";
            if (response.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing(_role.Name).Showing(evidence);
            if (!response.IsSuccessStatusCode)
                return DeployStepPresence.Unknown($"{_role.Name} could not be read: {(int)response.StatusCode} {DeployArm.Trim(body)}").Showing(evidence);
            return (Matches(_role, body) ? DeployStepPresence.Exists($"{_role.Name}, {Gives(_role)}") : DeployStepPresence.Differs($"{_role.Name} gives other actions than declared")).Showing(evidence);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        if (NotMadeHere(_role, context) is { } nothing)
            return DeployStepResult.Skipped(nothing);

        try
        {
            using var http = await DeployArmCredential.CreateClientAsync(_credentialFactory(context.TenantId), TimeSpan.FromMinutes(2), cancellationToken);
            using (var existing = await http.GetAsync(RoleUri(context), cancellationToken))
            {
                if (existing.IsSuccessStatusCode && Matches(_role, await existing.Content.ReadAsStringAsync(cancellationToken)))
                {
                    string matched = $"{_role.Name} already gives its {Gives(_role)}";
                    log.Success(matched);
                    return DeployStepResult.SkippedAsAlreadyMatched(matched);
                }
            }

            var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(TemplateResource), TemplateParameters(_role));
            await ArmTemplateDeployment.DeployUnderParentsAsync(http, context, Id, body, TimeSpan.FromMinutes(5), log, cancellationToken);

            string summary = $"{_role.Name} gives {Gives(_role)}, on {context.ParentResourceGroupName} alone";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string> { ["Name"] = _role.Name });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{_role.Name} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{_role.Name} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
