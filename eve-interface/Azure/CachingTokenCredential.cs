using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;

namespace maas.Azure;

// Holds an access token in memory until it is close to expiring, so a per-request caller pays for the fetch once.
// A failed fetch propagates unchanged, because swallowing an auth failure would turn an unauthorized deployment into an empty result.
public sealed class CachingTokenCredential : TokenCredential
{
    // Far enough ahead that a token cannot expire between the check and the response arriving, and
    // short enough that the cache is still doing work on a token with the usual one-hour life.
    private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(5);

    private readonly TokenCredential _inner;
    private readonly Dictionary<string, AccessToken> _cache = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public CachingTokenCredential(TokenCredential inner)
        => _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    // Wrapping is idempotent, so callers that construct these per store and per provider never build a chain of caches.
    public static TokenCredential Wrap(TokenCredential credential)
        => credential is CachingTokenCredential ? credential : new CachingTokenCredential(credential);

    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        => GetTokenAsync(requestContext, cancellationToken).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
    {
        // A claims challenge means the service refused the last token, so it goes straight through and is not stored.
        if (!string.IsNullOrEmpty(requestContext.Claims))
            return await _inner.GetTokenAsync(requestContext, cancellationToken).ConfigureAwait(false);

        string key = KeyFor(requestContext);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(key, out var cached) && IsUsable(cached))
                return cached;

            var fresh = await _inner.GetTokenAsync(requestContext, cancellationToken).ConfigureAwait(false);
            _cache[key] = fresh;
            return fresh;
        }
        finally
        {
            _gate.Release();
        }
    }

    // Keyed on scopes, tenant and CAE, because a Kusto token handed to a Foundry call fails as a 401 that reads like a permissions problem.
    private static string KeyFor(TokenRequestContext context)
        => string.Join("\u001f", context.Scopes) +
           "\u001e" + (context.TenantId ?? string.Empty) +
           "\u001e" + (context.IsCaeEnabled ? "cae" : "nocae");

    // RefreshOn is the issuer's own advice about when to renew, and for managed identity it can be
    // long before expiry. Honour it when present and fall back to expiry when it is not.
    private static bool IsUsable(AccessToken token)
    {
        var now = DateTimeOffset.UtcNow;

        if (token.RefreshOn is { } refreshOn && now >= refreshOn)
            return false;

        return token.ExpiresOn > now + RefreshMargin;
    }
}
