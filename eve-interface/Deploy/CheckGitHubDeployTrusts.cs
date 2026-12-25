using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Diagnostics;


namespace maas.Deploy;

// Reads who the live eve's deploy identity trusts before any other row runs, on every deploy, since the row that makes it runs only on the owner's device
// and a trust added meanwhile would sign somebody outside in. Azure Resource Group waits on it, so a name that does not belong stops the deploy.
// decision-the-live-deploy-identity-trusts-only-who-is-declared
public sealed class CheckGitHubDeployTrusts(Func<string, TokenCredential> credentialFactory, Func<string?>? repository = null) : IDeployStep
{
    public const string StepId = "github-deploy-trusts";

    private readonly Func<string?> _repository = repository ?? DeployGitHubDeployIdentity.RepositoryOfClone;

    public string Id => StepId;

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    // The live eve as a context of its own, so a copy's try asks for the trusts she declares and not the copy's.
    private static DeployContext LiveEve(DeployContext context)
        => context.SharedParentsHome() with { SharedParentsPrefix = null, SharedParentsResourceGroupName = null };

    // Whether the deploy may go on, and what is said. A list nobody could read stops the live eve's own deploy; a copy's try only says so, since a copy's
    // own identity is not to read the live eve's: decision-each-test-copy-signs-in-as-itself
    public static (bool MayGoOn, string Said) Judge(DeployContext context, int status, string credentialsJson, string mainSubject)
    {
        var live = LiveEve(context);
        string name = DeployGitHubDeployIdentity.IdentityName(live);
        return status is < 200 or > 299 ? (context.SharesParents, $"who {name} trusts could not be read: {status}")
            : DeployGitHubDeployIdentity.TrustsAsDeclared(live, credentialsJson, mainSubject) ? (true, $"{name} trusts main and test and nobody else")
            : (false, DeployGitHubDeployIdentity.NotAsDeclared(live, credentialsJson, mainSubject));
    }

    private async Task<(bool MayGoOn, string Said)> ReadAsync(DeployContext context, CancellationToken cancellationToken)
    {
        if (_repository() is not { } named)
            return (false, "no github.com remote named origin in .git/config, so nobody can say whom to trust");
        string subject = await DeployGitHubDeployIdentity.SubjectOfAsync(named, cancellationToken);
        using var http = await DeployArmCredential.CreateClientAsync(credentialFactory(context.TenantId), TimeSpan.FromSeconds(30), cancellationToken);
        using var response = await http.GetAsync(DeployGitHubDeployIdentity.CredentialsUri(LiveEve(context)), cancellationToken);
        return Judge(context, (int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken), subject);
    }

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            var (mayGoOn, said) = await ReadAsync(context, cancellationToken);
            return mayGoOn ? DeployStepPresence.Exists(said) : DeployStepPresence.Differs(said);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        try
        {
            var (mayGoOn, said) = await ReadAsync(context, cancellationToken);
            if (mayGoOn)
                log.Success(said);
            else
                log.Error(said);
            return mayGoOn ? DeployStepResult.SkippedAsAlreadyMatched(said) : DeployStepResult.Failed(said);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"Who the live deploy identity trusts could not be read: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
