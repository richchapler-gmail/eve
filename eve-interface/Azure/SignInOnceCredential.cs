using System;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.Identity;

namespace maas.Azure;

// The person's credential: when a token cannot be had silently it signs in once, behind one gate shared by every caller,
// so each client, scope and credential instance that misses the cache does not open its own sign-in dialog.
public sealed class SignInOnceCredential : TokenCredential
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private readonly InteractiveBrowserCredential _inner;
    private readonly Action<AuthenticationRecord> _saveRecord;

    public SignInOnceCredential(InteractiveBrowserCredential inner, Action<AuthenticationRecord> saveRecord)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _saveRecord = saveRecord ?? throw new ArgumentNullException(nameof(saveRecord));
    }

    // Who is signed in, once known; null until a sign-in or a saved record has named them.
    public AuthenticationRecord? Record { get; private set; }

    public SignInOnceCredential WithRecord(AuthenticationRecord? record)
    {
        Record = record;
        return this;
    }

    // Asks the person now, for a caller that knows a sign-in is needed.
    public async Task<AuthenticationRecord> SignInAsync(TokenRequestContext context, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var record = await _inner.AuthenticateAsync(context, cancellationToken).ConfigureAwait(false);
            Record = record;
            _saveRecord(record);
            return record;
        }
        finally
        {
            Gate.Release();
        }
    }

    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        => GetTokenAsync(requestContext, cancellationToken).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
    {
        try
        {
            return await _inner.GetTokenAsync(requestContext, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthenticationRequiredException)
        {
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another caller may have signed in while this one waited.
            try
            {
                return await _inner.GetTokenAsync(requestContext, cancellationToken).ConfigureAwait(false);
            }
            catch (AuthenticationRequiredException)
            {
            }

            var record = await _inner.AuthenticateAsync(requestContext, cancellationToken).ConfigureAwait(false);
            Record = record;
            _saveRecord(record);
            return await _inner.GetTokenAsync(requestContext, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }
}
