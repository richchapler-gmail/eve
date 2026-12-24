using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;

namespace maas.Deploy;

// Hearth's key put on the gateway's device door as the owner, whose own settings file alone names it; GitHub's deploy is given none and keeps the
// one held. `decision-hearth-is-trusted-only-by-the-certificate-the-owner-names`
public sealed class DeployHearthKey(Func<string, TokenCredential> credentialFactory) : IDeployStep
{
    public const string StepId = "hearth-key";

    public string Id => StepId;

    public string? ExpectedName(DeployContext context) => HearthDevice.KeyNamedValueName(context);

    // What the row says of the setting before the gateway is asked; null when it names a key to compare.
    public static string? NothingToWrite(DeployContext context)
        => context.TrustedDeviceCertificate is null
            ? $"{HearthDevice.TrustedCertificateSetting} is not in {context.OwnerSettingsFile ?? DeclaredSettings.LocalFileName}, so the door keeps the key it holds"
            : null;

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();
            if (NothingToWrite(context) is { } nothing)
                return DeployStepPresence.Exists(nothing);
            if (HearthDevice.KeyFromCertificate(context.TrustedDeviceCertificate!) is not { } named)
                return DeployStepPresence.Differs($"{HearthDevice.TrustedCertificateSetting} is not a certificate");
            using var http = await DeployArmCredential.CreateClientAsync(credentialFactory(context.TenantId), TimeSpan.FromSeconds(30), cancellationToken);
            return await HearthDevice.ReadAsync(http, context, cancellationToken) == named.Modulus
                ? DeployStepPresence.Exists($"{HearthDevice.KeyNamedValueName(context)} trusts the certificate {named.Thumbprint}")
                : DeployStepPresence.Differs($"{HearthDevice.KeyNamedValueName(context)} does not trust the certificate {named.Thumbprint} yet");
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();
        if (NothingToWrite(context) is { } nothing)
            return DeployStepResult.SkippedAsAlreadyMatched(nothing);
        if (HearthDevice.KeyFromCertificate(context.TrustedDeviceCertificate!) is not { } named)
            return DeployStepResult.Failed($"{HearthDevice.TrustedCertificateSetting} is not a certificate, so the door keeps the key it holds; only the owner sets it, from {maas.Data.HearthWork.DeviceName}'s own disk");
        using var http = await DeployArmCredential.CreateClientAsync(credentialFactory(context.TenantId), TimeSpan.FromMinutes(2), cancellationToken);
        await HearthDevice.EnsureKeyAsync(http, context, log, cancellationToken);
        return DeployStepResult.Ok($"{HearthDevice.KeyNamedValueName(context)} trusts the certificate {named.Thumbprint}",
            new Dictionary<string, string> { ["Named Value"] = HearthDevice.KeyNamedValueName(context) });
    }
}
