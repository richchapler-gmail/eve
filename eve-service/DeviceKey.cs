using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace maas.Service;

// The device's own key, made in its TPM so the private half can never be copied off the machine; eve's gateway will know the device by it.
// `decision-a-device-proves-itself-with-a-token-signed-by-its-tpm-key`
public static class DeviceKey
{
    public const string KeyName = "eve-device";
    public const string PlatformProvider = "Microsoft Platform Crypto Provider";
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(5);

    // Opened when it exists, made otherwise; never exportable, so a copy of the disk or the account carries no usable key.
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static RSA OpenOrCreate(CngProvider provider, string keyName = KeyName)
    {
        // RSACng holds a copy of the key's handle, so the CngKey itself is let go here.
        if (CngKey.Exists(keyName, provider))
        {
            using var opened = CngKey.Open(keyName, provider);
            return new RSACng(opened);
        }
        var parameters = new CngKeyCreationParameters
        {
            Provider = provider,
            ExportPolicy = CngExportPolicies.None,
            KeyUsage = CngKeyUsages.Signing,
        };
        parameters.Parameters.Add(new CngProperty("Length", BitConverter.GetBytes(2048), CngPropertyOptions.None));
        using var made = CngKey.Create(CngAlgorithm.Rsa, keyName, parameters);
        return new RSACng(made);
    }

    // The public certificate alone, DER: what the gateway is given to recognise this device, with nothing secret in it.
    public static byte[] PublicCertificate(RSA key, string deviceName, DateTimeOffset now)
    {
        var request = new CertificateRequest($"CN=eve device {deviceName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(10));
        return certificate.Export(X509ContentType.Cert);
    }

    public static string Thumbprint(byte[] publicCertificate)
        => Convert.ToHexString(SHA1.HashData(publicCertificate));

    // A short-lived signed token, RS256, naming the certificate by its x5t; the gateway checks its signature against the certificate it was given,
    // so a token taken in transit is worthless after five minutes and a new one cannot be made off the machine. number is the one eve gave last, so
    // nobody can sign tokens ahead for a later day.
    public static string Token(RSA key, byte[] publicCertificate, string audience, DateTimeOffset now, string number)
    {
        string header = Encode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
        {
            ["alg"] = "RS256",
            ["typ"] = "JWT",
            ["x5t"] = Encode(SHA1.HashData(publicCertificate)),
        }));
        long issued = now.ToUnixTimeSeconds();
        string payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["aud"] = audience,
            ["iat"] = issued,
            ["nbf"] = issued,
            ["exp"] = issued + (long)TokenLifetime.TotalSeconds,
            ["jti"] = number,
        }));
        byte[] signature = key.SignData(Encoding.ASCII.GetBytes($"{header}.{payload}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{payload}.{Encode(signature)}";
    }

    public static string Encode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Decode(string text)
    {
        string padded = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '='));
    }
}
