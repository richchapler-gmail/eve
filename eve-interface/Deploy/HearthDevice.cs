using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Deploy;

// The gateway's device door, Eve Functions' take_hearth_work, complete_hearth_work, list_backup_files, read_backup_file and send_device_log offered to Hearth's service alone: a token signed by the key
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

    // The one way a key comes to be trusted: the certificate Hearth keeps beside its service, base64, which the owner carries over by hand.
    // `decision-hearth-is-trusted-only-by-the-certificate-the-owner-names`
    public const string TrustedCertificateSetting = "trustedDeviceCertificate";

    // A device's key as its certificate gives it: the modulus validate-jwt checks, base64url, and the thumbprint a person can compare.
    public sealed record CertificateKey(string Modulus, string Thumbprint);

    // Null for text that is no RSA certificate, so a damaged setting never becomes the trusted key; a certificate's BEGIN and END lines may stay.
    public static CertificateKey? KeyFromCertificate(string text)
    {
        try
        {
            string body = string.Concat(text.Split('\n', '\r').Where(line => !line.StartsWith("-----", StringComparison.Ordinal)));
            using var certificate = new X509Certificate2(Convert.FromBase64String(body));
            using var key = certificate.GetRSAPublicKey();
            byte[]? modulus = key?.ExportParameters(false).Modulus;
            return modulus is { Length: > 0 } ? new CertificateKey(Base64Url(modulus), certificate.Thumbprint) : null;
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return null;
        }
    }

    // The tag a key written under this rule carries. One without it came from a Logs row, which proves nothing, so it is not kept.
    public const string OwnerTag = "named-by-owner-or-nobody";

    // The modulus to write, or null to keep the one held: the certificate named when it is not the key held, and with none named an
    // unmatchable key when none is held, so the policy always has a key to name and nobody is admitted.
    public static string? ToWrite(string? held, CertificateKey? named)
        => named is not null ? (named.Modulus == held ? null : named.Modulus) : held is null ? UnmatchableModulus() : null;

    // What the door trusts before the owner names Hearth's key: the modulus of a key made here and thrown away, so no token anywhere matches it.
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
    // channel or admin the caller claims is taken away, so the door can name no one and reach no person's memory. The number handed on is the one inside
    // the checked token, its jti, never a header the caller sent.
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
            + $"<set-header name=\"{maas.Providers.TranscribeClient.AgentHeader}\" exists-action=\"delete\" />"
            + $"<set-header name=\"{OwnerPress.SignedInFromHeader}\" exists-action=\"delete\" />"
            + $"<set-header name=\"{maas.Providers.TranscribeClient.ChannelHeader}\" exists-action=\"delete\" />"
            + $"<set-header name=\"{HearthWork.SignedNumberHeader}\" exists-action=\"override\"><value>@(((Jwt)context.Variables[&quot;{TokenVariable}&quot;]).Id ?? &quot;&quot;)</value></set-header>"
            + $"<{DeployApiManagementMcpServer.IdentityPolicy} resource=\"{ApplicationApiExposure.IdentifierUri(clientId)}\" />"
            + "</inbound><backend><base /></backend><outbound><base /></outbound><on-error><base /></on-error></policies>";

    // The door's policy must check the device's token against the trusted key, limit how long it has left, hand on the number it signed, and call as the gateway, or anyone reaching the address takes work.
    public static bool PolicyRequiresDeviceKey(string? policyBody, DeployContext context)
        => policyBody is not null && policyBody.Contains("validate-jwt", StringComparison.Ordinal)
            && policyBody.Contains(KeyNamedValueName(context), StringComparison.Ordinal)
            && policyBody.Contains("ExpirationTime", StringComparison.Ordinal)
            && policyBody.Contains(HearthWork.SignedNumberHeader, StringComparison.Ordinal)
            && policyBody.Contains(DeployApiManagementMcpServer.IdentityPolicy, StringComparison.Ordinal);

    private static string NamedValueUri(DeployContext context)
        => $"{DeployArm.BaseUri}{DeployAzureApiManagement.ServiceResourceId(context)}/namedValues/{KeyNamedValueName(context)}?api-version={DeployAzureApiManagement.ApiVersion}";

    // Every deploy, before the policy that names the key is written. A certificate that cannot be read keeps the key held, so a slip in the
    // setting never lets anyone in or stops the deploy.
    public static async Task EnsureKeyAsync(HttpClient http, DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string name = KeyNamedValueName(context);
        var named = context.TrustedDeviceCertificate is { } text ? KeyFromCertificate(text) : null;
        if (context.TrustedDeviceCertificate is not null && named is null)
            log.Error($"{TrustedCertificateSetting} is not a certificate, so {name} is kept as it is. Only the owner sets it, from {HearthWork.DeviceName}'s own disk; a worker leaves it alone and puts this to him.");

        if (ToWrite(await ReadAsync(http, context, cancellationToken), named) is not { } modulus)
        {
            log.Detail($"{name} kept as it is");
            return;
        }
        await WriteAsync(http, context, modulus, cancellationToken);
        log.Detail(named is null
            ? $"{name} made with no device's key; nobody is admitted until the owner names {HearthWork.DeviceName}'s certificate in {TrustedCertificateSetting}"
            : $"{name} now trusts the certificate the owner named, thumbprint {named.Thumbprint}");
    }

    public static async Task<string?> ReadAsync(HttpClient http, DeployContext context, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(NamedValueUri(context), cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
            return null;
        using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return HeldFromNamedValue(document.RootElement);
    }

    // The held key from the named value as the gateway returns it; one without the tag counts as none held.
    public static string? HeldFromNamedValue(System.Text.Json.JsonElement namedValue)
        => namedValue.TryGetProperty("properties", out var properties)
            && properties.TryGetProperty("tags", out var tags) && tags.ValueKind == System.Text.Json.JsonValueKind.Array
            && tags.EnumerateArray().Any(tag => tag.ValueKind == System.Text.Json.JsonValueKind.String && tag.GetString() == OwnerTag)
            && properties.TryGetProperty("value", out var held) ? held.GetString() : null;

    // Written and then waited for, since a named value is made asynchronously and a policy naming one before it exists is refused.
    private static async Task WriteAsync(HttpClient http, DeployContext context, string modulus, CancellationToken cancellationToken)
    {
        string body = System.Text.Json.JsonSerializer.Serialize(new { properties = new { displayName = KeyNamedValueName(context), value = modulus, secret = false, tags = new[] { OwnerTag } } });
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
