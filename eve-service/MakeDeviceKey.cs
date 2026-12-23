using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace maas.Service;

// The device's TPM key made once and its public certificate sent to eve's Logs, Type service, so the gateway can be told which device to trust
// without anyone at its screen; sent at start and once a day, as the reading is not news otherwise. Hearth names no eve-deploy, since sending
// needs the owner's Azure sign-in, so it only makes and keeps its key and certificate, which the owner carries at the sitting.
public sealed class MakeDeviceKey(string? deployExecutable, string? tenantId, string? subscriptionId, string certificatePath, Func<DateTimeOffset> now) : IServiceJob
{
    private string? _lastMessage;
    private DateTimeOffset? _lastSent;

    public const string CertificateFile = "device-certificate.cer";

    public string Name => DeviceJobs.MakeDeviceKey;

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        byte[] certificate;
        try
        {
            using var key = DeviceKey.OpenOrCreate(new CngProvider(DeviceKey.PlatformProvider));
            certificate = KeptCertificate(key, certificatePath, Environment.MachineName, now());
        }
        catch (CryptographicException exception)
        {
            throw new InvalidOperationException($"No key could be made in this device's TPM: {exception.Message}");
        }
        if (deployExecutable is not { } executable || tenantId is not { } tenant || subscriptionId is not { } subscription)
            return;
        string message = Message(certificate);
        if (!ReadDeviceLocks.IsDue(_lastMessage, message, _lastSent, now()))
            return;
        var finished = await RunDeploy.RunAsync(executable, tenant, subscription, ["service-info", message], cancellationToken);
        if (finished.ExitCode != 0)
            throw new InvalidOperationException($"eve-deploy service-info exited {finished.ExitCode}: {DeployPersonRows.Reason(finished.Error) ?? DeployPersonRows.Reason(finished.Output)}");
        _lastMessage = message;
        _lastSent = now();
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

    public static string Message(byte[] certificate)
        => $"Device key: thumbprint {DeviceKey.Thumbprint(certificate)}, held by the TPM, certificate {Convert.ToBase64String(certificate)}";
}
