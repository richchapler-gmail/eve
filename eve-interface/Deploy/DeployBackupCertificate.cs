using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.ResourceManager;
using Azure.ResourceManager.AppService;
using maas.Diagnostics;


namespace maas.Deploy;

// The owner's public backup certificate put on the function app, which only his own settings file names; GitHub's deploy is given none and keeps
// the one held, so no merged setting can lock his copies to somebody else.
public sealed class DeployBackupCertificate(Func<string, TokenCredential> credentialFactory) : IDeployStep
{
    public const string StepId = "backup-certificate";
    public const string CertificateSetting = "backupCertificate";

    // The certificate alone as base64, which is what the app holds, and the thumbprint a person can compare.
    public sealed record Certificate(string Text, string Thumbprint);

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => FunctionAppSettingNames.BackupCertificate;

    // Read from the local file's own values, never the tracked file under it.
    public static string? Named(DeclaredSettings.Snapshot settings)
        => settings.Own is { } own ? DeclaredSettings.Text(own, CertificateSetting) : null;

    // Null for anything but an RSA certificate, and for text that holds a private key, which must never reach Azure.
    public static Certificate? PublicCertificate(string text)
    {
        if (text.Contains("PRIVATE KEY", StringComparison.Ordinal) || HearthDevice.KeyFromCertificate(text) is null)
            return null;
        try
        {
            string body = string.Concat(Array.FindAll(text.Split('\n', '\r'), line => !line.StartsWith("-----", StringComparison.Ordinal)));
            using var certificate = new X509Certificate2(Convert.FromBase64String(body));
            return certificate.HasPrivateKey ? null : new Certificate(Convert.ToBase64String(certificate.RawData), certificate.Thumbprint);
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return null;
        }
    }

    // The value to write, or null to keep the one held.
    public static string? ToWrite(string? held, Certificate? named)
        => named is not null && named.Text != held ? named.Text : null;

    // Which certificate stood there before is said with the new one, since every later copy opens with the new key alone.
    public static string Changed(string app, string? held, Certificate named)
        => string.IsNullOrWhiteSpace(held) ? $"{app} now holds the certificate {named.Thumbprint}"
            : $"{app} now holds the certificate {named.Thumbprint} in place of {PublicCertificate(held)?.Thumbprint ?? "one that could not be read"}; copies already made still open with the key of the one before";

    // What the row says before Azure is asked; null when there is a certificate to compare.
    public static string? NothingToWrite(DeployContext context)
        => context.SharesParents ? "a test copy is given no backup certificate"
            : context.BackupCertificate is null ? $"{CertificateSetting} is not in {context.OwnerSettingsFile ?? DeclaredSettings.LocalFileName}, so the app keeps what it holds"
            : null;

    private static string Unusable => $"{CertificateSetting} is not a public RSA certificate, so the app keeps what it holds";

    private async Task<WebSiteResource> SiteAsync(DeployContext context, CancellationToken cancellationToken)
    {
        var subscription = await new ArmClient(credentialFactory(context.TenantId), context.SubscriptionId).GetDefaultSubscriptionAsync(cancellationToken);
        var group = await subscription.GetResourceGroupAsync(context.PermanentResourceGroupName, cancellationToken);
        return (await group.Value.GetWebSites().GetAsync(context.CallHandlerName, cancellationToken)).Value;
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            if (NothingToWrite(context) is { } nothing)
                return DeployStepPresence.Exists(nothing);
            if (PublicCertificate(context.BackupCertificate!) is not { } named)
                return DeployStepPresence.Differs(Unusable);
            var settings = await (await SiteAsync(context, cancellationToken)).GetApplicationSettingsAsync(cancellationToken);
            settings.Value.Properties.TryGetValue(FunctionAppSettingNames.BackupCertificate, out string? held);
            return ToWrite(held, named) is null
                ? DeployStepPresence.Exists($"{context.CallHandlerName} holds the certificate {named.Thumbprint}")
                : DeployStepPresence.Differs($"{context.CallHandlerName} does not hold the certificate {named.Thumbprint} yet");
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        if (NothingToWrite(context) is { } nothing)
            return DeployStepResult.Skipped(nothing);
        if (PublicCertificate(context.BackupCertificate!) is not { } named)
            return DeployStepResult.Failed(Unusable);

        try
        {
            var site = await SiteAsync(context, cancellationToken);
            var settings = await site.GetApplicationSettingsAsync(cancellationToken);
            settings.Value.Properties.TryGetValue(FunctionAppSettingNames.BackupCertificate, out string? held);
            if (ToWrite(held, named) is not { } value)
                return DeployStepResult.SkippedAsAlreadyMatched($"{context.CallHandlerName} holds the certificate {named.Thumbprint}");

            settings.Value.Properties[FunctionAppSettingNames.BackupCertificate] = value;
            await site.UpdateApplicationSettingsAsync(settings.Value, cancellationToken);

            string summary = Changed(context.CallHandlerName, held, named);
            log.Success(summary);
            return DeployStepResult.Ok(summary, new Dictionary<string, string> { ["Setting"] = FunctionAppSettingNames.BackupCertificate });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error("The backup certificate was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"The backup certificate failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
