using System.Net.Http;
using Azure.Core;
using maas.Data;
using maas.Deploy;
using maas.Diagnostics;

namespace maas.DeployFromGitHub;

// Before any row runs, who the live eve's sign-in trusts is read whole, since a name added to it keeps somebody outside signing in with her rights;
// the person's row says so only when it runs. decision-the-live-sign-in-trusts-main-and-test-alone
public static class CheckTrusts
{
    public static async Task<int> RunAsync(TokenCredential credential, DeployContext context)
    {
        var live = LiveIdentity(context);
        // GitHub's own words for this repository, since its public description is refused past sixty reads an hour from one shared address.
        string subject = DeployGitHubDeployIdentity.Subject(DeployAll.Required("GITHUB_REPOSITORY"),
            long.Parse(DeployAll.Required("GITHUB_REPOSITORY_OWNER_ID"), System.Globalization.CultureInfo.InvariantCulture),
            long.Parse(DeployAll.Required("GITHUB_REPOSITORY_ID"), System.Globalization.CultureInfo.InvariantCulture));

        string? credentials = null;
        string unread;
        try
        {
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), CancellationToken.None);
            (var status, credentials) = await DeployGitHubDeployIdentity.ReadTrustsAsync(http, live, CancellationToken.None);
            unread = ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (FailureChain.IsConnectionFailure(exception))
        {
            unread = FailureChain.Describe(exception);
        }

        var (passes, said) = Verdict(live, credentials, unread, subject, onTestCopy: context.SharesParents);
        Console.WriteLine(passes ? said : $"::error title=Trusts::{said}");
        if (!passes)
            await DeployAll.SendToLogsAsync(credential, context, [DeployAll.Entry(LogLevels.Error, $"Nothing was deployed: {said}")]);
        return passes ? 0 : 1;
    }

    // The identity every run signs in as today, the live eve's own, whichever instance the run deploys.
    public static DeployContext LiveIdentity(DeployContext context)
        => context.SharedParentsHome() with { SharedParentsPrefix = null, SharedParentsResourceGroupName = null };

    // A list nobody could read stops the live eve's deploy; a try passes over it, since a copy's own identity may not read the live one's.
    public static (bool Passes, string Said) Verdict(DeployContext live, string? credentials, string unread, string mainSubject, bool onTestCopy)
    {
        string name = DeployGitHubDeployIdentity.IdentityName(live);
        if (credentials is null)
            return (onTestCopy, $"who {name} trusts could not be read: {unread}");
        return DeployGitHubDeployIdentity.TrustsAsDeclared(live, credentials, mainSubject)
            ? (true, $"Trusts: {name} trusts main and test and nobody else")
            : (false, DeployGitHubDeployIdentity.Mismatch(live, credentials, mainSubject));
    }
}
