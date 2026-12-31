using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;

namespace maas.Functions;

// The backup signing key in Key Vault, which signs there and never leaves; the app asks only to sign and to read the public half, the two
// things its role allows, and checks a signature itself.
public sealed class KeyVaultBackupListKey : IBackupListKey
{
    private const string Api = "?api-version=7.4";
    private const string Scope = "https://vault.azure.net/.default";

    private readonly HttpClient _http;
    private readonly TokenCredential _credential;
    private readonly Uri _key;
    private (string Version, RSAParameters Public)? _read;

    public KeyVaultBackupListKey(HttpClient http, TokenCredential credential, string vaultUri, string keyName)
    {
        _http = http;
        _credential = credential;
        _key = new Uri(new Uri(vaultUri), $"keys/{keyName}");
    }

    public async Task<byte[]> SignAsync(byte[] digest, CancellationToken cancellationToken)
    {
        var (version, _) = await KeyAsync(cancellationToken).ConfigureAwait(false);
        var signed = await SendAsync(HttpMethod.Post, $"{version}/sign{Api}", new JsonObject { ["alg"] = "RS256", ["value"] = Encode(digest) }, cancellationToken).ConfigureAwait(false);
        return Decode(signed["value"]!.GetValue<string>());
    }

    public async Task<bool> VerifyAsync(byte[] digest, byte[] signature, CancellationToken cancellationToken)
    {
        using var rsa = RSA.Create((await KeyAsync(cancellationToken).ConfigureAwait(false)).Public);
        return rsa.VerifyHash(digest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    public async Task<string> PublicKeyAsync(CancellationToken cancellationToken)
    {
        using var rsa = RSA.Create((await KeyAsync(cancellationToken).ConfigureAwait(false)).Public);
        return rsa.ExportSubjectPublicKeyInfoPem();
    }

    // Read once, since the deploy never replaces the key; the version's address is taken only under this key's own.
    private async Task<(string Version, RSAParameters Public)> KeyAsync(CancellationToken cancellationToken)
    {
        if (_read is { } known)
            return known;
        var key = (await SendAsync(HttpMethod.Get, _key + Api, null, cancellationToken).ConfigureAwait(false))["key"]!;
        string version = key["kid"]!.GetValue<string>();
        if (!version.StartsWith(_key + "/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Key Vault answered with another key's address.");
        var read = (version, new RSAParameters { Modulus = Decode(key["n"]!.GetValue<string>()), Exponent = Decode(key["e"]!.GetValue<string>()) });
        _read = read;
        return read;
    }

    private async Task<JsonNode> SendAsync(HttpMethod method, string address, JsonObject? body, CancellationToken cancellationToken)
    {
        var token = await _credential.GetTokenAsync(new TokenRequestContext([Scope]), cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(method, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        string answer = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? JsonNode.Parse(answer)!
            : throw new InvalidOperationException($"Key Vault answered {(int)response.StatusCode} about the backup signing key: {answer}");
    }

    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Decode(string text)
        => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight(text.Length + (4 - text.Length % 4) % 4, '='));
}
