using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;


namespace maas.Deploy;

// The key is issued by Anthropic's console, so a person puts it in the vault and this step only verifies it is present, enabled and unexpired.
// The value is never read: ARM exposes only the secret's attributes, so there is no field to leak.
public sealed class DeployAnthropicKey : IDeployStep
{
    // Asserted against the manifest by a test rather than read from it, because Title and Description are context-free and the manifest needs a DeployContext.
    // The deployment's prefix and its part, so the step, the manifest and the function app's setting name one secret under any prefix.
    public static string SecretNameFor(string prefix) => $"{prefix}-anthropic-key";
    private string SecretName => SecretNameFor(_prefix());

    public string? ExpectedName(DeployContext context) => SecretNameFor(context.PermanentPrefix);

    // The manifest entry this step reconciles.
    public const string ResourceId = "azure-anthropic-key";

    // Fourteen days leaves a person time to notice, mint a replacement and put it in the vault; internal so a test can drive the boundary.
    internal const int WarnWithinDays = 14;

    private readonly Func<string, TokenCredential> _credentialFactory;
    private readonly Func<string> _vaultName;
    private readonly Func<string> _prefix;

    public DeployAnthropicKey(Func<string, TokenCredential> credentialFactory, Func<string> vaultName, Func<string> prefix)
    {
        _credentialFactory = credentialFactory;
        _vaultName = vaultName;
        _prefix = prefix;
    }

    public string Id => ResourceId;

    // A person supplies the key, so this is Manual and the run does not report a failure for a step that did its whole job.
    public DeployStepKind Kind => DeployStepKind.Manual;

    // The click path names where the key comes from and where it goes, and the expiry, which the portal leaves blank by default.
    public string? ManualInstruction =>
        $"Put your Anthropic API key in {_vaultName()} as a secret named {SecretName}, then deploy this step to verify it.\n\n" +
        "GET THE KEY:\n" +
        "\u2022 platform.claude.com (the Claude Console) \u2192 API keys \u2192 Create key. Copy it now; Anthropic shows the value once.\n" +
        "\u2022 The key is billed to the Anthropic account that minted it, not to this Azure subscription.\n\n" +
        "PUT IT IN THE VAULT:\n" +
        $"\u2022 portal.azure.com \u2192 Key Vaults \u2192 {_vaultName()} \u2192 Objects \u2192 Secrets \u2192 Generate/Import.\n" +
        $"\u2022 Name: {SecretName}. Upload options: Manual. Secret value: the key.\n" +
        "\u2022 SET AN EXPIRATION DATE. The portal leaves it blank, which means the key never expires and this step can never warn you before it stops working.\n" +
        "\u2022 Leave Enabled set to Yes.\n\n" +
        $"CHECKED BY THIS STEP, AND IT CANNOT CHANGE ANY OF THEM: that the secret is there, that it is enabled, and that it has not expired. " +
        $"Inside {WarnWithinDays} days of expiry the row warns; past it, the step fails.";

    public string? PriorStateRead => $"{SecretName} in {_vaultName()}";

    // Nothing is recorded in the result file, because a result key exists to carry values later steps need.
    public string? DeployResultKey => null;

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            using var http = await DeployArmCredential.CreateClientAsync(
                _credentialFactory(context.TenantId),
                TimeSpan.FromSeconds(30),
                cancellationToken);

            string uri = SecretUri(context);

            using var response = await http.GetAsync(uri, cancellationToken);

            // NOT THERE IS AN ANSWER, and for a manual step it is the expected first answer rather
            // than a fault. The remedy is the click path above, which the badge shows on hover.
            if (response.StatusCode == HttpStatusCode.NotFound)
                return DeployStepPresence
                    .Missing($"{SecretName} is not in {context.KeyVaultName}")
                    .Showing(
                        $"GET {uri} -> 404",
                        "the vault answered, and holds no secret by that name",
                        "mint a key at platform.claude.com and add it to the vault; this step supplies nothing");

            string body = await response.Content.ReadAsStringAsync(cancellationToken);

            // A refusal is not a failure to confirm: a 403 arrives as an ordinary response here, and reporting it as a missing key would send someone to mint a second one.
            // See decision-a-probe-reports-what-it-saw-and-never-guesses.
            if (!response.IsSuccessStatusCode)
            {
                string detail = $"{(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}";

                return response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    || DeployStepPresence.ReadsAsDenial(body)
                    ? DeployStepPresence.Denied($"{SecretName} could not be read - {detail}")
                    : DeployStepPresence.Unknown(detail);
            }

            var settings = DeployManifest.SettingsFor(Id, context);
            var observed = Observe(body);
            var verdict = PermanentResourceCheck.Evaluate(observed, settings);

            var expiry = ReadExpiry(body);
            string expiryLine = DescribeExpiry(expiry, DateTimeOffset.UtcNow);

            string[] evidence = new[]
                {
                    $"GET {uri} -> {(int)response.StatusCode}",
                    $"loaded {LogDetail.Plural(settings.Count, "manifest setting")} for {Id}"
                }
                .Concat(PermanentResourceCheck.Explain(observed, settings))
                .Append(expiryLine)
                .ToArray();

            bool enabledIsRight = verdict.Outcome == PermanentResourceOutcome.PresentAndCorrect;
            bool expired = IsExpired(expiry, DateTimeOffset.UtcNow);

            // Expired is Differs rather than Missing, because the secret is there and its state is what is wrong.
            if (expired)
                return DeployStepPresence
                    .Differs($"{SecretName} {expiryLine}")
                    .Showing(evidence);

            if (!enabledIsRight)
                return DeployStepPresence
                    .Differs($"{SecretName} - {verdict.Describe()}")
                    .Showing(evidence);

            // Within the warning window is still Exists, because the key works today; the warning rides in the detail line.
            return DeployStepPresence
                .Exists(ExpiresSoon(expiry, DateTimeOffset.UtcNow)
                    ? $"{SecretName} - {expiryLine}"
                    : SecretName)
                .Showing(evidence);
        });

    // Written out rather than derived from the settings list, so a stale manifest entry shows as a missing key and not a silent null; internal for tests.
    internal static Dictionary<string, string?> Observe(string armBody)
    {
        using var document = JsonDocument.Parse(armBody);
        var root = document.RootElement;

        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            // An absent enabled attribute reads as true, because Key Vault does not write it for a secret created without attributes.
            ["properties.attributes.enabled"] = PermanentResourceCheck.ReadPath(root, "properties.attributes.enabled", "true")
        };
    }

    internal static DateTimeOffset? ReadExpiry(string armBody)
        => SecretExpiry.Read(armBody);

    internal static bool IsExpired(DateTimeOffset? expiry, DateTimeOffset now)
        => SecretExpiry.IsExpired(expiry, now);

    internal static bool ExpiresSoon(DateTimeOffset? expiry, DateTimeOffset now)
        => SecretExpiry.ExpiresWithin(expiry, now, WarnWithinDays);

    internal static string DescribeExpiry(DateTimeOffset? expiry, DateTimeOffset now)
        => SecretExpiry.Describe(expiry, now, WarnWithinDays);

    // Deploying this step verifies rather than supplies, and repeats the instruction at the moment a person is watching.
    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        try
        {
            using var http = await DeployArmCredential.CreateClientAsync(
                _credentialFactory(context.TenantId),
                TimeSpan.FromMinutes(2),
                cancellationToken);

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
                // NOT a skip. A skip says the step decided not to act; this says the thing it needs
                // does not exist, and the instruction names the one action that fixes it.
                string missing =
                    $"{context.KeyVaultName} holds no secret named {SecretName}, and this step does not create one. " +
                    "Mint a key at platform.claude.com (API keys \u2192 Create key), then add it to the vault " +
                    $"(Objects \u2192 Secrets \u2192 Generate/Import, name {SecretName}, set an expiration date), and deploy this step again. " +
                    "Until then every Generate call fails at the vault read.";

                log.Error(missing);
                return DeployStepResult.Failed(missing);
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                string refused =
                    $"The attributes of {SecretName} could not be read ({(int)response.StatusCode} {response.ReasonPhrase}): {DeployArm.Trim(body)}. " +
                    "This is a control-plane permission on the vault rather than a missing secret, and it is a different grant from the one the " +
                    "Generate function reads through.";

                log.Error(refused);
                return DeployStepResult.Failed(refused);
            }

            var settings = DeployManifest.SettingsFor(Id, context);
            var verdict = PermanentResourceCheck.Evaluate(Observe(body), settings);

            var expiry = ReadExpiry(body);
            var now = DateTimeOffset.UtcNow;
            string expiryLine = DescribeExpiry(expiry, now);

            // Expired is checked before enabled so the message names the thing most likely to be news.
            if (IsExpired(expiry, now))
            {
                string dead =
                    $"{SecretName} {expiryLine}. Anthropic will refuse every call made with it, so the Generate function cannot work until it is replaced. " +
                    "Mint a new key at platform.claude.com and write it into the same secret - a new VERSION of this secret, not a new name, " +
                    "or nothing that reads it will find it.";

                log.Error(dead);
                return DeployStepResult.Failed(dead);
            }

            if (verdict.Outcome != PermanentResourceOutcome.PresentAndCorrect)
            {
                string wrong =
                    $"{SecretName} is in {context.KeyVaultName} but {verdict.Describe()}. " +
                    "A disabled secret is refused on read exactly as a missing one is, and this step will not enable it: " +
                    "somebody disabled it deliberately, and re-enabling it here would override that decision silently.";

                log.Error(wrong);
                return DeployStepResult.Failed(wrong);
            }

            // The warning is not a failure, because the key works and a step that refused to pass here would teach people to stop reading.
            if (ExpiresSoon(expiry, now))
                log.Detail($"WARNING: {SecretName} {expiryLine}. Mint a replacement at platform.claude.com and write it into this same secret.");

            log.Success($"{SecretName} is in {context.KeyVaultName}, enabled, and usable. fnGenerate reads it as the function app's identity.");

            return DeployStepResult.Ok(
                SecretName,
                new Dictionary<string, string>
                {
                    ["Secret"] = SecretName,
                    ["Vault"] = context.KeyVaultName,
                    ["Enabled"] = "yes",
                    ["Expiry"] = expiryLine,
                    // Named because the key the functions reach is the same key only while they address the same vault; a test asserts they do.
                    ["Read by"] = "fnGenerate, as the function app's managed identity"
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

    // A child resource id, composed here because DeployManifest.ArmIdFor joins type and name and cannot interleave the parent vault.
    // The api version is the vault's, because the control-plane route for a secret is versioned by the provider.
    private static string SecretUri(DeployContext context)
        => $"{DeployArm.BaseUri}/subscriptions/{context.SubscriptionId}" +
           $"/resourceGroups/{context.PermanentResourceGroupName}" +
           $"/providers/Microsoft.KeyVault/vaults/{context.KeyVaultName}" +
           $"/secrets/{SecretNameFor(context.PermanentPrefix)}" +
           $"?api-version={DeployManifest.ApiVersion("azure-key-vault")}";
}
