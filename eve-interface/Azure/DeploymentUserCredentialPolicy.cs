using System;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Azure;

public static class DeploymentUserCredentialPolicy
{
    public static async Task<TCredential> GetForActionAsync<TCredential>(
        Func<CancellationToken, Task<TCredential>> getCachedOrSignInUserCredential,
        CancellationToken cancellationToken)
        where TCredential : class
    {
        ArgumentNullException.ThrowIfNull(getCachedOrSignInUserCredential);
        return await getCachedOrSignInUserCredential(cancellationToken).ConfigureAwait(false);
    }
}
