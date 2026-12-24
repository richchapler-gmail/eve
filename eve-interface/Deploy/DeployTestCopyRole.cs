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

// The one custom role a test copy's identity holds in the live eve's group, since every built-in role that may record a deployment there may also
// write what the deployment names. Made once by the person, for every copy. decision-each-test-copy-signs-in-as-itself
public sealed class DeployTestCopyRole : IDeployStep
{
    public const string StepId = "test-deploy-role-definition";
    public const string RoleName = "eve Test Copy";

    private const string TemplateResource = "eve.Deploy.test-copy-role.json";
    private const string ApiVersion = "2022-04-01";

    // No delete and no cancel, which would let a try stop a deploy of the live eve.
    public static IReadOnlyList<string> Actions { get; } =
    [
        "Microsoft.Resources/subscriptions/resourceGroups/read",
        "Microsoft.Resources/deployments/read",
        "Microsoft.Resources/deployments/write",
        "Microsoft.Resources/deployments/validate/action",
        "Microsoft.Resources/deployments/operations/read",
        "Microsoft.Resources/deployments/operationstatuses/read",
        "Microsoft.Kusto/clusters/start/action"
    ];

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployTestCopyRole(Func<string, TokenCredential> credentialFactory) => _credentialFactory = credentialFactory;

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => RoleName;

    public static Dictionary<string, JsonNode?> TemplateParameters() => new()
    {
        ["roleId"] = DeployManifest.RoleId(RoleName),
        ["roleName"] = RoleName,
        ["actions"] = new JsonArray(Actions.Select(action => (JsonNode?)JsonValue.Create(action)).ToArray())
    };

    // The actions the live role gives, from ARM's {"properties":{"permissions":[{"actions":[…]}]}}, with any refusal or data action named too, so a
    // role widened by hand never reads as this one.
    public static bool Matches(string body)
    {
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("properties", out var properties) || !properties.TryGetProperty("permissions", out var permissions))
            return false;
        string[] Listed(string name) => permissions.EnumerateArray()
            .SelectMany(permission => permission.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(item => item.GetString() ?? string.Empty) : [])
            .ToArray();
        return Listed("dataActions").Length == 0 && Listed("actions").ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(Actions);
    }

    private static string RoleUri(DeployContext context)
        => $"{DeployArm.BaseUri}/subscriptions/{context.SubscriptionId}/resourceGroups/{context.ParentResourceGroupName}/providers/Microsoft.Authorization/roleDefinitions/{DeployManifest.RoleId(RoleName)}?api-version={ApiVersion}";

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            using var http = await DeployArmCredential.CreateClientAsync(_credentialFactory(context.TenantId), TimeSpan.FromSeconds(30), cancellationToken);
            using var response = await http.GetAsync(RoleUri(context), cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            string evidence = $"GET roleDefinitions -> {(int)response.StatusCode}";
            if (response.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing(RoleName).Showing(evidence);
            if (!response.IsSuccessStatusCode)
                return DeployStepPresence.Unknown($"{RoleName} could not be read: {(int)response.StatusCode} {DeployArm.Trim(body)}").Showing(evidence);
            return (Matches(body) ? DeployStepPresence.Exists($"{RoleName}, {Actions.Count} actions") : DeployStepPresence.Differs($"{RoleName} gives other actions than declared")).Showing(evidence);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            using var http = await DeployArmCredential.CreateClientAsync(_credentialFactory(context.TenantId), TimeSpan.FromMinutes(2), cancellationToken);
            using (var existing = await http.GetAsync(RoleUri(context), cancellationToken))
            {
                if (existing.IsSuccessStatusCode && Matches(await existing.Content.ReadAsStringAsync(cancellationToken)))
                {
                    string matched = $"{RoleName} already gives its {Actions.Count} actions";
                    log.Success(matched);
                    return DeployStepResult.SkippedAsAlreadyMatched(matched);
                }
            }

            var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(TemplateResource), TemplateParameters());
            await ArmTemplateDeployment.DeployUnderParentsAsync(http, context, "test-copy-role", body, TimeSpan.FromMinutes(5), log, cancellationToken);

            string summary = $"{RoleName} gives {Actions.Count} actions, on {context.ParentResourceGroupName} alone";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string> { ["Name"] = RoleName });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{RoleName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{RoleName} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
