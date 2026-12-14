using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;


namespace maas.Deploy;

// The Anthropic keys copied from this desktop's vault into the vault of the instance GitHub deploys, as the person, so nobody pastes a key and
// GitHub's identity never reads one. eve-documentation/DECISIONS.md#decision-github-deploys-a-second-instance-beside-the-desktops
public sealed class DeployGitHubDeployAnthropicKeys : IDeployStep
{
    public const string StepId = "github-deploy-anthropic-keys";
    private const string VaultScope = "https://vault.azure.net/.default";
    private const string VaultApiVersion = "7.4";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployGitHubDeployAnthropicKeys(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => $"{context.ForGitHubDeploy().KeyVaultName} from {context.KeyVaultName}";

    // Each key by its name in the desktop's vault and in the instance's; the admin key is optional, as it is on the desktop's own row.
    public static IReadOnlyList<(string From, string To, bool Required)> Keys(DeployContext context)
    {
        var instance = context.ForGitHubDeploy();
        return
        [
            (DeployAnthropicKey.SecretNameFor(context.PermanentPrefix), DeployAnthropicKey.SecretNameFor(instance.PermanentPrefix), true),
            (DeployAnthropicAdminKey.SecretNameFor(context.PermanentPrefix), DeployAnthropicAdminKey.SecretNameFor(instance.PermanentPrefix), false)
        ];
    }

    private static string SecretUri(string vaultName, string secretName)
        => $"https://{vaultName.ToLowerInvariant()}.vault.azure.net/secrets/{secretName}?api-version={VaultApiVersion}";

    // A secret's value and attributes, or null when the vault holds none by that name.
    private static async Task<JsonObject?> ReadAsync(string token, string vaultName, string secretName, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, SecretUri(vaultName, secretName));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await Http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"{secretName} in {vaultName} could not be read ({(int)response.StatusCode} {response.ReasonPhrase}): {DeployArm.Trim(body)}");
        return JsonNode.Parse(body) as JsonObject;
    }

    // What the instance's vault needs, by its name there: the copy is the same value with the same expiry, and only a key the desktop holds is copied.
    public static bool Matches(JsonObject? source, JsonObject? target)
        => source is null || (target is not null && (string?)target["value"] == (string?)source["value"]);

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            string token = (await _credentialFactory(context.TenantId).GetTokenAsync(new TokenRequestContext([VaultScope]), cancellationToken)).Token;
            string target = context.ForGitHubDeploy().KeyVaultName;
            var differing = new List<string>();

            foreach (var key in Keys(context))
            {
                var source = await ReadAsync(token, context.KeyVaultName, key.From, cancellationToken);
                var copy = await ReadAsync(token, target, key.To, cancellationToken);
                if (!Matches(source, copy))
                    differing.Add(key.To);
            }

            return differing.Count == 0
                ? DeployStepPresence.Exists($"{target} holds the keys {context.KeyVaultName} holds")
                : DeployStepPresence.Differs($"{target} does not yet hold {string.Join(" or ", differing)} as {context.KeyVaultName} does");
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        string target = context.ForGitHubDeploy().KeyVaultName;

        try
        {
            string token = (await _credentialFactory(context.TenantId).GetTokenAsync(new TokenRequestContext([VaultScope]), cancellationToken)).Token;
            int copied = 0;

            foreach (var key in Keys(context))
            {
                var source = await ReadAsync(token, context.KeyVaultName, key.From, cancellationToken);
                if (source is null)
                {
                    if (key.Required)
                        return Failed(log, $"{context.KeyVaultName} holds no {key.From} to copy; the Anthropic Key row puts it there.");
                    log.Detail($"{context.KeyVaultName} holds no {key.From}, so {target} gets none either.");
                    continue;
                }

                if (Matches(source, await ReadAsync(token, target, key.To, cancellationToken)))
                {
                    log.Detail($"{key.To} in {target} already matches {key.From}.");
                    continue;
                }

                // The value and its expiry and content type, so the instance's own key row reads the copy as the desktop's reads the original.
                var body = new JsonObject { ["value"] = (string?)source["value"] };
                if (source["contentType"] is JsonNode contentType)
                    body["contentType"] = contentType.DeepClone();
                if (source["attributes"]?["exp"] is JsonNode expires)
                    body["attributes"] = new JsonObject { ["exp"] = expires.DeepClone() };

                using var request = new HttpRequestMessage(HttpMethod.Put, SecretUri(target, key.To))
                {
                    Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await Http.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    return Failed(log, $"{key.To} could not be written to {target} ({(int)response.StatusCode} {response.ReasonPhrase}): {DeployArm.Trim(await response.Content.ReadAsStringAsync(cancellationToken))}");

                copied++;
                log.Detail($"Copied {key.From} from {context.KeyVaultName} to {key.To} in {target}.");
            }

            log.Success($"{target} holds the Anthropic keys {context.KeyVaultName} holds");
            return DeployStepResult.Ok($"{copied} copied to {target}", new Dictionary<string, string> { ["Vault"] = target });
        }
        catch (HttpRequestException ex)
        {
            return Failed(log, $"{target} could not be reached ({ex.Message}); GitHub's deploy makes it, and this row copies the keys on the Deploy All after.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Failed(log, ex.Message);
        }
    }

    private static DeployStepResult Failed(IDeployStepLog log, string reason)
    {
        log.Error(reason);
        return DeployStepResult.Failed(reason);
    }
}
