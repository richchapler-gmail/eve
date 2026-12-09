using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;


namespace maas.Deploy;

// The half of DeployArm that needs a credential, split out because DeployArm is compiled into eve-tests, which has no Azure SDK reference.
internal static class DeployArmCredential
{
    // The timeout is the caller's because callers genuinely differ; everything else about the client is the same.
    public static async Task<HttpClient> CreateClientAsync(
        TokenCredential credential,
        TimeSpan timeout,
        CancellationToken cancellationToken)
        => DeployArm.CreateClient(await GetTokenAsync(credential, cancellationToken), timeout);

    public static async Task<string> GetTokenAsync(TokenCredential credential, CancellationToken cancellationToken)
    {
        var token = await credential.GetTokenAsync(new TokenRequestContext(new[] { DeployArm.Scope }), cancellationToken);
        return token.Token;
    }
}
