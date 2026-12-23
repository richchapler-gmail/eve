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

    // A device's key as a "Device key:" row carries it: the modulus validate-jwt checks, base64url, and the certificate's thumbprint Hearth shows.
    public sealed record LoggedKey(string Modulus, string Thumbprint);

    // The modulus of the certificate a "Device key:" row carries, base64url as validate-jwt's key n takes it; null for a row that holds no RSA
    // certificate, so a damaged row never becomes the trusted key.
    public static string? ModulusFromMessage(string? message) => KeyFromMessage(message)?.Modulus;

    public static LoggedKey? KeyFromMessage(string? message)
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
            return modulus is { Length: > 0 } ? new LoggedKey(Base64Url(modulus), certificate.Thumbprint) : null;
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return null;
        }
    }

    // The tag a held key carries once it is a device's real key, so it is told apart from the unmatchable one and never followed to another.
    public const string PinnedTag = "pinned";

    // The setting that trusts a new key in place of the pinned one, its certificate's thumbprint, which the owner reads off Hearth's own screen.
    public const string TrustedKeySetting = "trustedDeviceKey";

    public enum KeyChoice { Take, Keep, Refuse, MakeUnmatchable }

    // The first real key is taken and pinned, then kept: another, however it reached Logs, is refused until the setting names its thumbprint,
    // so a machine that calls itself Hearth cannot become it. `decision-hearth-s-first-key-is-pinned-and-a-new-one-takes-the-owner-s-word`
    public static KeyChoice Choose(string? held, bool pinned, LoggedKey? latest, string? trustedThumbprint)
    {
        if (latest is null)
            return held is null ? KeyChoice.MakeUnmatchable : KeyChoice.Keep;
        if (latest.Modulus == held && pinned)
            return KeyChoice.Keep;
        if (!pinned)
            return KeyChoice.Take;
        return string.Equals(trustedThumbprint?.Trim(), latest.Thumbprint, StringComparison.OrdinalIgnoreCase) ? KeyChoice.Take : KeyChoice.Refuse;
    }

    // A short fingerprint of a held key, since the gateway keeps only its modulus and not the certificate's thumbprint.
    public static string ModulusFingerprint(string modulus)
        => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(modulus)))[..16];

    // What the door trusts before Hearth has sent its key: the modulus of a key made here and thrown away, so no token anywhere matches it.
    public static string UnmatchableModulus()
    {
        using var thrownAway = RSA.Create(2048);
        return Base64Url(thrownAway.ExportParameters(false).Modulus!);
    }

    public static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // Admits only a token signed by the trusted key for this door, unexpired, then calls the function app as the gateway; whatever person,
    // channel or admin the caller claims is taken away, so the door can name no one and reach no person's memory.
    public static string Policy(DeployContext context, string clientId)
        => "<policies><inbound><base />"
            + "<validate-jwt header-name=\"Authorization\" failed-validation-httpcode=\"401\" failed-validation-error-message=\"Unauthorized\" require-expiration-time=\"true\" require-scheme=\"Bearer\">"
            + $"<issuer-signing-keys><key n=\"{{{{{KeyNamedValueName(context)}}}}}\" e=\"AQAB\" /></issuer-signing-keys>"
            + $"<audiences><audience>{RouteUrl(context)}</audience></audiences>"
            + "</validate-jwt>"
            + $"<set-header name=\"{maas.Providers.TranscribeClient.UserHeader}\" exists-action=\"delete\" />"
            + $"<set-header name=\"{maas.Providers.TranscribeClient.UserNameHeader}\" exists-action=\"delete\" />"
            + $"<set-header name=\"{maas.Providers.TranscribeClient.AdminHeader}\" exists-action=\"delete\" />"
            + $"<set-header name=\"{maas.Providers.TranscribeClient.ChannelHeader}\" exists-action=\"delete\" />"
            + $"<{DeployApiManagementMcpServer.IdentityPolicy} resource=\"{ApplicationApiExposure.IdentifierUri(clientId)}\" />"
            + "</inbound><backend><base /></backend><outbound><base /></outbound><on-error><base /></on-error></policies>";

    // The door's policy must check the device's token against the trusted key and call as the gateway, or anyone reaching the address takes work.
    public static bool PolicyRequiresDeviceKey(string? policyBody, DeployContext context)
        => policyBody is not null && policyBody.Contains("validate-jwt", StringComparison.Ordinal)
            && policyBody.Contains(KeyNamedValueName(context), StringComparison.Ordinal)
            && policyBody.Contains(DeployApiManagementMcpServer.IdentityPolicy, StringComparison.Ordinal);

    private static string NamedValueUri(DeployContext context)
        => $"{DeployArm.BaseUri}{DeployAzureApiManagement.ServiceResourceId(context)}/namedValues/{KeyNamedValueName(context)}?api-version={DeployAzureApiManagement.ApiVersion}";

    // Hearth's first key pinned and kept; with none sent yet, or Data Explorer unreadable, the key held is kept, and an unmatchable one made when
    // none is held, so the policy always has a key to name and a deploy never fails for a device that is off.
    public static async Task EnsureKeyAsync(HttpClient http, TokenCredential credential, DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var (held, pinned) = await ReadAsync(http, context, cancellationToken);
        LoggedKey? latest = null;
        try
        {
            if (await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken) is { } located)
            {
                var kusto = new DataExplorerClient(located.QueryUri, located.DatabaseName, credential, DeployProbe.SilentLog);
                latest = KeyFromMessage(KustoTable.Read(await kusto.QueryAsync(KeyQuery(), cancellationToken)).FirstOrDefault().Raw("Message"));
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException or System.Text.Json.JsonException)
        {
            log.Detail($"{HearthWork.DeviceName}'s key could not be read from Logs, so the door keeps the key it holds: {exception.Message}");
        }

        switch (Choose(held, pinned, latest, context.TrustedDeviceKey))
        {
            case KeyChoice.Take:
                await WriteAsync(http, context, latest!.Modulus, pinned: true, cancellationToken);
                log.Detail(pinned
                    ? $"{KeyNamedValueName(context)} now trusts {HearthWork.DeviceName}'s new key, thumbprint {latest.Thumbprint}, named by the {TrustedKeySetting} setting"
                    : $"{KeyNamedValueName(context)} now trusts {HearthWork.DeviceName}'s first key, thumbprint {latest.Thumbprint}, and keeps it");
                break;
            case KeyChoice.Refuse:
                log.Error($"{HearthWork.DeviceName}'s door refused a new key, thumbprint {latest!.Thumbprint}, and keeps the key it holds, fingerprint {ModulusFingerprint(held!)}: "
                    + $"if Hearth was rebuilt, match the thumbprint to the one on Hearth's own screen and set {TrustedKeySetting} to it; otherwise another machine is calling itself Hearth");
                break;
            case KeyChoice.MakeUnmatchable:
                await WriteAsync(http, context, UnmatchableModulus(), pinned: false, cancellationToken);
                log.Detail($"{KeyNamedValueName(context)} made with no device's key, since {HearthWork.DeviceName} has sent none; nothing is admitted until it does");
                break;
            default:
                log.Detail($"{KeyNamedValueName(context)} kept as it is");
                break;
        }
    }

    public static async Task<bool> HeldAsync(HttpClient http, DeployContext context, CancellationToken cancellationToken)
        => (await ReadAsync(http, context, cancellationToken)).Value is not null;

    private static async Task<(string? Value, bool Pinned)> ReadAsync(HttpClient http, DeployContext context, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(NamedValueUri(context), cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
            return (null, false);
        using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        return HeldFromNamedValue(document.RootElement);
    }

    // The held key and whether it is pinned, from the named value as the gateway returns it; one with no pinned tag, the unmatchable key or
    // one written before keys were pinned, is not yet any device's.
    public static (string? Value, bool Pinned) HeldFromNamedValue(System.Text.Json.JsonElement namedValue)
    {
        if (!namedValue.TryGetProperty("properties", out var properties))
            return (null, false);
        string? value = properties.TryGetProperty("value", out var held) ? held.GetString() : null;
        bool pinned = properties.TryGetProperty("tags", out var tags) && tags.ValueKind == System.Text.Json.JsonValueKind.Array
            && tags.EnumerateArray().Any(tag => tag.ValueKind == System.Text.Json.JsonValueKind.String && tag.GetString() == PinnedTag);
        return (value, pinned);
    }

    // Written and then waited for, since a named value is made asynchronously and a policy naming one before it exists is refused.
    private static async Task WriteAsync(HttpClient http, DeployContext context, string modulus, bool pinned, CancellationToken cancellationToken)
    {
        string body = System.Text.Json.JsonSerializer.Serialize(new { properties = new { displayName = KeyNamedValueName(context), value = modulus, secret = false, tags = pinned ? new[] { PinnedTag } : Array.Empty<string>() } });
        using (var written = await http.PutAsync(NamedValueUri(context), new StringContent(body, System.Text.Encoding.UTF8, "application/json"), cancellationToken))
        {
            if (!written.IsSuccessStatusCode)
                throw new InvalidOperationException($"Writing {KeyNamedValueName(context)} failed with {(int)written.StatusCode}: {await written.Content.ReadAsStringAsync(cancellationToken)}");
        }
        for (int attempt = 0; attempt < 30; attempt++)
        {
            if ((await ReadAsync(http, context, cancellationToken)).Value == modulus)
                return;
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
        throw new InvalidOperationException($"{KeyNamedValueName(context)} was written but never appeared.");
    }
}
