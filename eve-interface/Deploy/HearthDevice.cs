using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;

namespace maas.Deploy;

// The gateway's device door, Eve Functions' take_hearth_work and complete_hearth_work offered to Hearth's service alone: a token signed by the key
// in Hearth's TPM is the only way through, and the gateway's own identity calls the function app behind it.
// `decision-a-device-proves-itself-with-a-token-signed-by-its-tpm-key`
public static class HearthDevice
{
    public static string ApiName(DeployContext context) => $"{context.PermanentPrefix}-device";

    public static string Path(DeployContext context) => HearthWork.DevicePath(context.PermanentPrefix);

    // The door's address, which is also the audience a device's token must name, so a token made for another door is refused here.
    public static string RouteUrl(DeployContext context) => $"{DeployAzureApiManagement.GatewayUrl(context)}/{Path(context)}";

    // The trusted key's modulus, base64url, held on the gateway so the policy names it and a new key on Hearth needs no republish.
    public static string KeyNamedValueName(DeployContext context) => $"{context.PermanentPrefix}-device-key-n";

    public const string KeyMessageStart = "Device key: ";
    private const string CertificateMarker = "certificate ";

    // Hearth's latest key, from the row its service writes at start and daily, read from Hearth by its machine name alone, so the owner's
    // laptop, which writes the same row, is never trusted.
    public static string KeyQuery()
        => $"{EveTables.Logs} | where Type == {KustoText.Quote(LogTypes.Service)} and Source =~ {KustoText.Quote(HearthWork.DeviceName)}"
            + $" and Message startswith {KustoText.Quote(KeyMessageStart)} | top 1 by Timestamp desc | project Message";

    // The modulus of the certificate a "Device key:" row carries, base64url as validate-jwt's key n takes it; null for a row that holds no RSA
    // certificate, so a damaged row never becomes the trusted key.
    public static string? ModulusFromMessage(string? message)
    {
        if (message is null || !message.StartsWith(KeyMessageStart, StringComparison.Ordinal))
            return null;
        int at = message.LastIndexOf(CertificateMarker, StringComparison.Ordinal);
        if (at < 0)
            return null;
        try
        {
            using var certificate = new X509Certificate2(Convert.FromBase64String(message[(at + CertificateMarker.Length)..].Trim()));
            using var key = certificate.GetRSAPublicKey();
            byte[]? modulus = key?.ExportParameters(false).Modulus;
            return modulus is { Length: > 0 } ? Base64Url(modulus) : null;
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return null;
        }
    }

    // What the door trusts before Hearth has sent its key: the modulus of a key made here and thrown away, so no token anywhere matches it.
    public static string UnmatchableModulus()
    {
        using var thrownAway = RSA.Create(2048);
        return Base64Url(thrownAway.ExportParameters(false).Modulus!);
    }

    public static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // The longest a token may still have to run at the door, twice what Hearth's service signs one for, so one made to last for years by someone who
    // once ran code on Hearth is refused.
    public static readonly TimeSpan LongestTokenLeft = TimeSpan.FromMinutes(10);

    private const string TokenVariable = "deviceToken";

    // Measured from now rather than from the token's own nbf, which whoever signs it writes; a token with no expiry is refused too, since a
    // comparison with null is false.
    private static string TokenLifetimeCheck()
        => $"<choose><when condition=\"@(!(((Jwt)context.Variables[&quot;{TokenVariable}&quot;]).ExpirationTime &lt;= DateTime.UtcNow.AddMinutes({(int)LongestTokenLeft.TotalMinutes})))\">"
            + "<return-response><set-status code=\"401\" reason=\"Unauthorized\" /></return-response></when></choose>";

    // Admits only a token signed by the trusted key for this door, unexpired and soon to expire, then calls the function app as the gateway; whatever person,
    // channel or admin the caller claims is taken away, so the door can name no one and reach no person's memory.
    public static string Policy(DeployContext context, string clientId)
        => "<policies><inbound><base />"
            + $"<validate-jwt header-name=\"Authorization\" failed-validation-httpcode=\"401\" failed-validation-error-message=\"Unauthorized\" require-expiration-time=\"true\" require-scheme=\"Bearer\" output-token-variable-name=\"{TokenVariable}\">"
            + $"<issuer-signing-keys><key n=\"{{{{{KeyNamedValueName(context)}}}}}\" e=\"AQAB\" /></issuer-signing-keys>"
            + $"<audiences><audience>{RouteUrl(context)}</audience></audiences>"
            + "</validate-jwt>"
            + TokenLifetimeCheck()
            + $"<set-header name=\"{maas.Providers.TranscribeClient.UserHeader}\" exists-action=\"delete\" />"
            + $"<set-header name=\"{maas.Providers.TranscribeClient.UserNameHeader}\" exists-action=\"delete\" />"
            + $"<set-header name=\"{maas.Providers.TranscribeClient.AdminHeader}\" exists-action=\"delete\" />"
            + $"<set-header name=\"{maas.Providers.TranscribeClient.ChannelHeader}\" exists-action=\"delete\" />"
            + $"<{DeployApiManagementMcpServer.IdentityPolicy} resource=\"{ApplicationApiExposure.IdentifierUri(clientId)}\" />"
            + "</inbound><backend><base /></backend><outbound><base /></outbound><on-error><base /></on-error></policies>";

    // The door's policy must check the device's token against the trusted key, limit how long it has left, and call as the gateway, or anyone reaching the address takes work.
    public static bool PolicyRequiresDeviceKey(string? policyBody, DeployContext context)
        => policyBody is not null && policyBody.Contains("validate-jwt", StringComparison.Ordinal)
            && policyBody.Contains(KeyNamedValueName(context), StringComparison.Ordinal)
            && policyBody.Contains(TokenVariable, StringComparison.Ordinal)
            && policyBody.Contains(DeployApiManagementMcpServer.IdentityPolicy, StringComparison.Ordinal);

    private static string NamedValueUri(DeployContext context)
        => $"{DeployArm.BaseUri}{DeployAzureApiManagement.ServiceResourceId(context)}/namedValues/{KeyNamedValueName(context)}?api-version={DeployAzureApiManagement.ApiVersion}";

    // Hearth's latest key made the trusted one; with none sent yet, or Data Explorer unreadable, the key held is kept, and an unmatchable one
    // made when none is held, so the policy always has a key to name and a deploy never fails for a device that is off.
    public static async Task EnsureKeyAsync(HttpClient http, TokenCredential credential, DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string? held = await ReadAsync(http, context, cancellationToken);
        string? latest = null;
        try
        {
            if (await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken) is { } located)
            {
                var kusto = new DataExplorerClient(located.QueryUri, located.DatabaseName, credential, DeployProbe.SilentLog);
                latest = ModulusFromMessage(KustoTable.Read(await kusto.QueryAsync(KeyQuery(), cancellationToken)).FirstOrDefault().Raw("Message"));
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException or System.Text.Json.JsonException)
        {
            log.Detail($"{HearthWork.DeviceName}'s key could not be read from Logs, so the door keeps the key it holds: {exception.Message}");
        }

        if (latest is not null && latest != held)
        {
            await WriteAsync(http, context, latest, cancellationToken);
            log.Detail($"{KeyNamedValueName(context)} now trusts {HearthWork.DeviceName}'s latest key");
        }
        else if (held is null)
        {
            await WriteAsync(http, context, UnmatchableModulus(), cancellationToken);
            log.Detail($"{KeyNamedValueName(context)} made with no device's key, since {HearthWork.DeviceName} has sent none; nothing is admitted until it does");
        }
        else
            log.Detail($"{KeyNamedValueName(context)} kept as it is");
    }

    public static async Task<bool> HeldAsync(HttpClient http, DeployContext context, CancellationToken cancellationToken)
        => await ReadAsync(http, context, cancellationToken) is not null;

    private static async Task<string?> ReadAsync(HttpClient http, DeployContext context, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(NamedValueUri(context), cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
            return null;
        using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return document.RootElement.TryGetProperty("properties", out var properties) && properties.TryGetProperty("value", out var value) ? value.GetString() : null;
    }

    // Written and then waited for, since a named value is made asynchronously and a policy naming one before it exists is refused.
    private static async Task WriteAsync(HttpClient http, DeployContext context, string modulus, CancellationToken cancellationToken)
    {
        string body = System.Text.Json.JsonSerializer.Serialize(new { properties = new { displayName = KeyNamedValueName(context), value = modulus, secret = false } });
        using (var written = await http.PutAsync(NamedValueUri(context), new StringContent(body, System.Text.Encoding.UTF8, "application/json"), cancellationToken))
        {
            if (!written.IsSuccessStatusCode)
                throw new InvalidOperationException($"Writing {KeyNamedValueName(context)} failed with {(int)written.StatusCode}: {await written.Content.ReadAsStringAsync(cancellationToken)}");
        }
        for (int attempt = 0; attempt < 30; attempt++)
        {
            if (await ReadAsync(http, context, cancellationToken) == modulus)
                return;
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
        throw new InvalidOperationException($"{KeyNamedValueName(context)} was written but never appeared.");
    }
}
