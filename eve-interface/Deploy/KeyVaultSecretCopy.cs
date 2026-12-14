using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;


namespace maas.Deploy;

// One secret copied from another vault as the person, value, content type and expiry alike, so an instance that replaces another takes its keys
// without anyone pasting one. eve-documentation/DECISIONS.md#decision-an-instance-is-filled-by-one-copy-from-the-one-it-replaces
public static class KeyVaultSecretCopy
{
    private const string VaultScope = "https://vault.azure.net/.default";
    private const string VaultApiVersion = "7.4";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static string SecretUri(string vaultName, string secretName)
        => $"https://{vaultName.ToLowerInvariant()}.vault.azure.net/secrets/{secretName}?api-version={VaultApiVersion}";

    // What is written: the value, and the content type and expiry when the source has them.
    public static JsonObject Body(JsonObject source)
    {
        var body = new JsonObject { ["value"] = (string?)source["value"] };
        if (source["contentType"] is JsonNode contentType)
            body["contentType"] = contentType.DeepClone();
        if (source["attributes"]?["exp"] is JsonNode expires)
            body["attributes"] = new JsonObject { ["exp"] = expires.DeepClone() };
        return body;
    }

    // True when the secret was copied, false when the source vault holds none by that name; a refusal on either side throws with the vault's answer.
    public static async Task<bool> CopyAsync(TokenCredential credential, string fromVault, string fromName, string toVault, string toName, CancellationToken cancellationToken)
    {
        string token = (await credential.GetTokenAsync(new TokenRequestContext([VaultScope]), cancellationToken)).Token;

        using var read = new HttpRequestMessage(HttpMethod.Get, SecretUri(fromVault, fromName));
        read.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var source = await Http.SendAsync(read, cancellationToken);
        if (source.StatusCode == HttpStatusCode.NotFound)
            return false;
        string sourceBody = await source.Content.ReadAsStringAsync(cancellationToken);
        if (!source.IsSuccessStatusCode)
            throw new InvalidOperationException($"{fromName} in {fromVault} could not be read ({(int)source.StatusCode} {source.ReasonPhrase}): {DeployArm.Trim(sourceBody)}");

        using var write = new HttpRequestMessage(HttpMethod.Put, SecretUri(toVault, toName))
        {
            Content = new StringContent(Body((JsonNode.Parse(sourceBody) as JsonObject)!).ToJsonString(), Encoding.UTF8, "application/json")
        };
        write.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var written = await Http.SendAsync(write, cancellationToken);
        if (!written.IsSuccessStatusCode)
            throw new InvalidOperationException($"{toName} could not be written to {toVault} ({(int)written.StatusCode} {written.ReasonPhrase}): {DeployArm.Trim(await written.Content.ReadAsStringAsync(cancellationToken))}");
        return true;
    }
}
