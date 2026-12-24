using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;


namespace maas.Deploy;

// The Anthropic Admin API key the costs pipeline reads at run time to ask for Anthropic's cost report; a person puts it in the vault and this step only verifies it.
// Optional: without it the Azure half of the capture still runs, so an unset key is a state the row reports, not a failed deploy.
public sealed class DeployAnthropicAdminKey : IDeployStep
{
    // Asserted against the manifest by a test, for the reason DeployAnthropicKey.SecretNameFor is.
    // The deployment's prefix and its part, so the step, the manifest and the function app's setting name one secret under any prefix.
    public static string SecretNameFor(string prefix) => $"{prefix}-anthropic-admin-key";
    private string SecretName => SecretNameFor(_prefix());

    public const string ResourceId = "azure-anthropic-admin-key";

    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<string> _vaultName;
    private readonly Func<string> _prefix;

    public DeployAnthropicAdminKey(Func<string, TokenCredential> credentialFactory, Func<string> vaultName, Func<string> prefix)
    {
        _credentialFactory = credentialFactory;
        _vaultName = vaultName;
        _prefix = prefix;
    }

    public string Id => ResourceId;

    public DeployStepKind Kind => DeployStepKind.Manual;

    public string? ExpectedName(DeployContext context) => SecretNameFor(context.PermanentPrefix);

    public string? ManualInstruction =>
        $"Put an Anthropic Admin API key in {_vaultName()} as a secret named {SecretName}, then deploy this step to verify it. Until then the costs pipeline captures Azure cost only.\n\n" +
        "GET THE KEY:\n" +
        "• Admin keys exist only for a team organization, and only an organization admin can create one. An individual organization is converted in place, keeping its id and credits: platform.claude.com → Settings → Organization → Convert to team.\n" +
        "• platform.claude.com (the Claude Console) → Settings → Admin keys → Create admin key. Copy it now; it starts sk-ant-admin and is shown once.\n" +
        $"• It is not the API key eve answers with; that one is {DeployAnthropicKey.SecretNameFor(_prefix())}.\n\n" +
        "PUT IT IN THE VAULT:\n" +
        $"• portal.azure.com → Key Vaults → {_vaultName()} → Objects → Secrets → Generate/Import.\n" +
        $"• Name: {SecretName}. Secret value: the admin key. SET AN EXPIRATION DATE, and leave Enabled set to Yes.\n\n" +
        $"CHECKED BY THIS STEP: that the secret is there, enabled and unexpired. Inside {DeployAnthropicKey.WarnWithinDays} days of expiry the row warns.";

    public string? PriorStateRead => $"{SecretName} in {_vaultName()}";

    public string? DeployResultKey => null;

    // A child resource id, composed here for the reason DeployAnthropicKey composes its own.
    internal static string SecretUri(DeployContext context)
        => $"{DeployArm.BaseUri}/subscriptions/{context.SubscriptionId}" +
           $"/resourceGroups/{context.PermanentResourceGroupName}" +
           $"/providers/Microsoft.KeyVault/vaults/{context.KeyVaultName}" +
           $"/secrets/{SecretNameFor(context.PermanentPrefix)}" +
           $"?api-version={DeployManifest.ApiVersion("azure-key-vault")}";

    // Whether the secret is in the vault, read from its attributes and never its value; null when the vault would not say.
    internal static async Task<bool?> IsSetAsync(HttpClient http, DeployContext context, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(SecretUri(context), cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
            return false;

        return response.IsSuccessStatusCode ? true : null;
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            using var http = await DeployArmCredential.CreateClientAsync(_credentialFactory(context.TenantId), TimeSpan.FromSeconds(30), cancellationToken);
            string uri = SecretUri(context);

            using var response = await http.GetAsync(uri, cancellationToken);

            // Unset is the clear state an optional key starts in, so it reads as waiting on a person rather than as an error.
            if (response.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence
                    .NotProven($"{SecretName} is not in {context.KeyVaultName}, so the costs pipeline captures Azure cost and not Anthropic's")
                    .Awaiting("an Anthropic Admin API key in the vault")
                    .Showing($"GET {uri} -> 404", "the vault answered, and holds no secret by that name");

            string body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                string detail = $"{(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}";

                return response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || DeployStepPresence.ReadsAsDenial(body)
                    ? DeployStepPresence.Denied($"{SecretName} could not be read - {detail}")
                    : DeployStepPresence.Unknown(detail);
            }

            var verdict = Judge(body, context, DateTimeOffset.UtcNow);

            return (verdict.Fault is null
                    ? DeployStepPresence.Exists(verdict.ExpiresSoon ? $"{SecretName} - {verdict.ExpiryLine}" : SecretName)
                    : DeployStepPresence.Differs($"{SecretName} {verdict.Fault}"))
                .Showing([$"GET {uri} -> {(int)response.StatusCode}", .. verdict.Evidence]);
        });

    // What the attributes say: expired is named before disabled, as DeployAnthropicKey names it, because it is the more likely news.
    internal static (string? Fault, bool ExpiresSoon, string ExpiryLine, IReadOnlyList<string> Evidence) Judge(string armBody, DeployContext context, DateTimeOffset now)
    {
        var settings = DeployManifest.SettingsFor(ResourceId, context);
        var observed = DeployAnthropicKey.Observe(armBody);
        var outcome = PermanentResourceCheck.Evaluate(observed, settings);
        var expiry = SecretExpiry.Read(armBody);
        string expiryLine = SecretExpiry.Describe(expiry, now, DeployAnthropicKey.WarnWithinDays);
        var evidence = PermanentResourceCheck.Explain(observed, settings).Append(expiryLine).ToArray();

        string? fault = SecretExpiry.IsExpired(expiry, now)
            ? expiryLine
            : outcome.Outcome != PermanentResourceOutcome.PresentAndCorrect ? $"- {outcome.Describe()}" : null;

        return (fault, SecretExpiry.ExpiresWithin(expiry, now, DeployAnthropicKey.WarnWithinDays), expiryLine, evidence);
    }

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            using var http = await DeployArmCredential.CreateClientAsync(_credentialFactory(context.TenantId), TimeSpan.FromMinutes(2), cancellationToken);

            log.Step($"Reading the attributes of {SecretName} in {context.KeyVaultName}");

            using var response = await http.GetAsync(SecretUri(context), cancellationToken);

            if (response.StatusCode == HttpStatusCode.NotFound && context.CopyFrom is { KeyVault: { } fromVault } from
                && await KeyVaultSecretCopy.CopyAsync(_credentialFactory(context.TenantId), fromVault, SecretNameFor(from.Prefix), context.KeyVaultName, SecretName, cancellationToken))
            {
                log.Detail($"Copied {SecretNameFor(from.Prefix)} from {fromVault} into {context.KeyVaultName} as {SecretName}.");
                return await RunAsync(context with { CopyFrom = null }, log, cancellationToken);
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                string unset =
                    $"the Anthropic Admin Key is unset: {context.KeyVaultName} holds no secret named {SecretName}, so the costs pipeline captures Azure cost only. " +
                    "Create an Admin API key at platform.claude.com, which needs a team organization, and add it to the vault under that name to capture Anthropic's cost too.";

                log.Detail(unset);
                return DeployStepResult.Skipped(unset);
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                string refused = $"The attributes of {SecretName} could not be read ({(int)response.StatusCode} {response.ReasonPhrase}): {DeployArm.Trim(body)}.";
                log.Error(refused);
                return DeployStepResult.Failed(refused);
            }

            var verdict = Judge(body, context, DateTimeOffset.UtcNow);

            if (verdict.Fault is { } fault)
            {
                string wrong =
                    $"{SecretName} {fault}. The costs pipeline skips its Anthropic branch until it is replaced or re-enabled; this step changes neither, " +
                    "and a replacement goes in as a new version of this same secret.";

                log.Error(wrong);
                return DeployStepResult.Failed(wrong);
            }

            if (verdict.ExpiresSoon)
                log.Detail($"WARNING: {SecretName} {verdict.ExpiryLine}. Create a replacement admin key and write it into this same secret.");

            log.Success($"{SecretName} is in {context.KeyVaultName}, enabled, and usable. The costs pipeline reads it at run time as the Data Factory's identity.");

            return DeployStepResult.Ok(
                SecretName,
                new Dictionary<string, string>
                {
                    ["Secret"] = SecretName,
                    ["Vault"] = context.KeyVaultName,
                    ["Expiry"] = verdict.ExpiryLine,
                    ["Read by"] = "the costs pipeline, as the Data Factory's managed identity, with its output kept out of run history"
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"Reading {SecretName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"{SecretName} could not be checked: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
