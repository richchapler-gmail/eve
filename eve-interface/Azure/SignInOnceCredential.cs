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

    private InteractiveBrowserCredential _inner;
    private readonly Action<AuthenticationRecord> _saveRecord;
    private InteractiveBrowserCredential? _fallback;
    private readonly Action? _fellBack;

    // A fallback is the browser behind the Windows account broker, taken once when the broker's prompt fails and kept after:
    // eve-documentation/DECISIONS.md#platform-the-windows-account-broker-cannot-always-add-an-account.
    public SignInOnceCredential(InteractiveBrowserCredential inner, Action<AuthenticationRecord> saveRecord, InteractiveBrowserCredential? fallback = null, Action? fellBack = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _saveRecord = saveRecord ?? throw new ArgumentNullException(nameof(saveRecord));
        _fallback = fallback;
        _fellBack = fellBack;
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
            var record = await AuthenticateAsync(context, cancellationToken).ConfigureAwait(false);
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

            var record = await AuthenticateAsync(requestContext, cancellationToken).ConfigureAwait(false);
            Record = record;
            _saveRecord(record);
            return await _inner.GetTokenAsync(requestContext, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    // Called inside the gate.
    private async Task<AuthenticationRecord> AuthenticateAsync(TokenRequestContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await _inner.AuthenticateAsync(context, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthenticationFailedException) when (_fallback is not null && !cancellationToken.IsCancellationRequested)
        {
            _inner = _fallback;
            _fallback = null;
            _fellBack?.Invoke();
            return await _inner.AuthenticateAsync(context, cancellationToken).ConfigureAwait(false);
        }
    }
}
