using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace maas.Service;

// The device's TPM key made once and its public certificate kept beside the install, for the owner to carry to eve's settings by hand: nothing
// is sent, since a Logs row proves no machine's name. `decision-hearth-is-trusted-only-by-the-certificate-the-owner-names`
public sealed class MakeDeviceKey(string certificatePath, Func<DateTimeOffset> now) : IServiceJob
{
    public const string CertificateFile = "device-certificate.cer";

    public string Name => DeviceJobs.MakeDeviceKey;

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var key = DeviceKey.OpenOrCreate(new CngProvider(DeviceKey.PlatformProvider));
            KeptCertificate(key, certificatePath, Environment.MachineName, now());
        }
        catch (CryptographicException exception)
        {
            throw new InvalidOperationException($"No key could be made in this device's TPM: {exception.Message}");
        }
        return Task.CompletedTask;
    }

    // The certificate is kept on disk, since a new one each pass would change the thumbprint the gateway trusts; one whose key is no longer
    // this key, after the TPM was cleared, is made again.
    public static byte[] KeptCertificate(RSA key, string path, string deviceName, DateTimeOffset now)
    {
        if (File.Exists(path))
        {
            byte[] kept = File.ReadAllBytes(path);
            using var certificate = new X509Certificate2(kept);
            using var publicKey = certificate.GetRSAPublicKey();
            if (publicKey is not null && publicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(key.ExportSubjectPublicKeyInfo()))
                return kept;
        }
        byte[] made = DeviceKey.PublicCertificate(key, deviceName, now);
        File.WriteAllBytes(path, made);
        return made;
    }
}
