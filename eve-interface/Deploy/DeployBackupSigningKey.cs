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

// The Key Vault key that signs each night's backup list, made once and never replaced, since a new one would not check the lists already signed.
public sealed class DeployBackupSigningKey(Func<string, TokenCredential> credentialFactory) : IDeployStep
{
    public const string StepId = "backup-signing-key";

    private const string TemplateResource = "eve.Deploy.azure-key-vault-key.json";
    private const string ApiVersion = "2023-07-01";

    public string Id => StepId;

    public static string KeyName(DeployContext context) => maas.Data.BackupList.SigningKeyName(context.PermanentPrefix);

    public string? ExpectedName(DeployContext context) => KeyName(context);

    // A test copy gets no signing key.
    public static string? NotMadeHere(DeployContext context)
        => context.SharesParents ? "a test copy is given no signing key" : null;

    public static Dictionary<string, JsonNode?> TemplateParameters(DeployContext context) => new()
    {
        ["vaultName"] = context.KeyVaultName,
        ["keyName"] = KeyName(context)
    };

    // What is wrong with the key ARM describes, or null when it signs, cannot leave the vault and does nothing else. ARM leaves exportable out when false.
    public static string? Wrong(string body)
    {
        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("properties", out var properties))
            return "it could not be read";
        if (properties.TryGetProperty("attributes", out var attributes) && attributes.TryGetProperty("exportable", out var exportable) && exportable.ValueKind == JsonValueKind.True)
            return "it can be exported";
        if (properties.TryGetProperty("attributes", out attributes) && attributes.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.False)
            return "it is disabled";
        if (!properties.TryGetProperty("kty", out var kind) || kind.GetString() != "RSA")
            return "it is not a software-protected RSA key";
        var operations = properties.TryGetProperty("keyOps", out var listed) && listed.ValueKind == JsonValueKind.Array
            ? listed.EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToHashSet(StringComparer.Ordinal)
            : [];
        return operations.SetEquals(["sign", "verify"]) ? null : "it does more or less than sign and verify";
    }

    private static string KeyUri(DeployContext context)
        => $"{DeployArm.BaseUri}{DeployManifest.ArmIdFor("azure-key-vault", context)}/keys/{KeyName(context)}?api-version={ApiVersion}";

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            if (NotMadeHere(context) is { } nothing)
                return DeployStepPresence.Exists(nothing);
            using var http = await DeployArmCredential.CreateClientAsync(credentialFactory(context.TenantId), TimeSpan.FromSeconds(30), cancellationToken);
            using var response = await http.GetAsync(KeyUri(context), cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            string evidence = $"GET keys/{KeyName(context)} -> {(int)response.StatusCode}";
            if (response.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence.Missing(KeyName(context)).Showing(evidence);
            if (!response.IsSuccessStatusCode)
                return DeployStepPresence.Unknown($"{KeyName(context)} could not be read: {(int)response.StatusCode} {DeployArm.Trim(body)}").Showing(evidence);
            return (Wrong(body) is { } wrong ? DeployStepPresence.Differs($"{KeyName(context)}: {wrong}") : DeployStepPresence.Exists(KeyName(context))).Showing(evidence);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        if (NotMadeHere(context) is { } nothing)
            return DeployStepResult.Skipped(nothing);
        string name = KeyName(context);

        try
        {
            using var http = await DeployArmCredential.CreateClientAsync(credentialFactory(context.TenantId), TimeSpan.FromMinutes(2), cancellationToken);
            using (var existing = await http.GetAsync(KeyUri(context), cancellationToken))
            {
                if (existing.IsSuccessStatusCode)
                {
                    if (Wrong(await existing.Content.ReadAsStringAsync(cancellationToken)) is { } wrong)
                    {
                        string refused = $"{name}: {wrong}, and this row never replaces a key";
                        log.Error(refused);
                        return DeployStepResult.Failed(refused);
                    }
                    return DeployStepResult.SkippedAsAlreadyMatched($"{name} is in {context.KeyVaultName}");
                }
            }

            var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(TemplateResource), TemplateParameters(context));
            await ArmTemplateDeployment.DeployAsync(http, context, $"{context.KeyVaultName}-{name}", body, TimeSpan.FromMinutes(5), log, cancellationToken);

            string summary = $"{name} is made in {context.KeyVaultName} and cannot be exported";
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string> { ["Name"] = name });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"{name} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{name} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
