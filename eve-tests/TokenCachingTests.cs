using Azure.Core;
using maas.Azure;

namespace maas.Tests;

// How often the token cache consults the credential it wraps, and when it must not answer from memory.
public sealed class TokenCachingTests
{
    // Counts calls and hands back a token with a controllable lifetime. Nothing here reaches the
    // network; the question these tests ask is only how often the inner credential is consulted.
    private sealed class CountingCredential(TimeSpan lifetime) : TokenCredential
    {
        public int Calls { get; private set; }
        public List<string> Scopes { get; } = [];
        public Exception? Throws { get; set; }

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Calls++;
            Scopes.Add(string.Join(",", requestContext.Scopes));

            if (Throws is not null)
                throw Throws;

            return new AccessToken($"token-{Calls}", DateTimeOffset.UtcNow + lifetime);
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(GetToken(requestContext, cancellationToken));
    }

    private static TokenRequestContext Context(string scope) => new([scope]);

    private const string Kusto = "https://kusto.kusto.windows.net/.default";
    private const string Foundry = "https://ai.azure.com/.default";

    // The whole point. Five requests, one fetch.
    [Fact]
    public async Task RepeatedRequestsForTheSameScopeFetchOnce()
    {
        var inner = new CountingCredential(TimeSpan.FromHours(1));
        var cache = new CachingTokenCredential(inner);

        for (int i = 0; i < 5; i++)
            await cache.GetTokenAsync(Context(Kusto), default);

        Assert.Equal(1, inner.Calls);
    }

    // A Kusto token presented to Foundry fails as an ordinary 401, which reads like a permissions
    // problem and would be debugged as one. Keying on scope is what stops that.
    [Fact]
    public async Task DifferentScopesAreDifferentTokens()
    {
        var inner = new CountingCredential(TimeSpan.FromHours(1));
        var cache = new CachingTokenCredential(inner);

        var kusto = await cache.GetTokenAsync(Context(Kusto), default);
        var foundry = await cache.GetTokenAsync(Context(Foundry), default);

        Assert.Equal(2, inner.Calls);
        Assert.NotEqual(kusto.Token, foundry.Token);
        Assert.Equal([Kusto, Foundry], inner.Scopes);
    }

    // Same reasoning as scope: two tenants are two tokens.
    [Fact]
    public async Task DifferentTenantsAreDifferentTokens()
    {
        var inner = new CountingCredential(TimeSpan.FromHours(1));
        var cache = new CachingTokenCredential(inner);

        await cache.GetTokenAsync(new TokenRequestContext([Kusto], tenantId: "tenant-a"), default);
        await cache.GetTokenAsync(new TokenRequestContext([Kusto], tenantId: "tenant-b"), default);

        Assert.Equal(2, inner.Calls);
    }

    // A token inside the refresh margin is not served. Otherwise the cache hands out a credential
    // that expires while the request it was fetched for is still in flight.
    [Fact]
    public async Task ATokenInsideTheRefreshMarginIsRefetched()
    {
        var inner = new CountingCredential(TimeSpan.FromMinutes(2));
        var cache = new CachingTokenCredential(inner);

        await cache.GetTokenAsync(Context(Kusto), default);
        await cache.GetTokenAsync(Context(Kusto), default);

        Assert.Equal(2, inner.Calls);
    }

    // A claims challenge means the service REFUSED the token we hold. Answering it from cache
    // returns the very token that provoked the challenge, which cannot terminate.
    [Fact]
    public async Task AClaimsChallengeBypassesTheCache()
    {
        var inner = new CountingCredential(TimeSpan.FromHours(1));
        var cache = new CachingTokenCredential(inner);

        await cache.GetTokenAsync(Context(Kusto), default);
        await cache.GetTokenAsync(new TokenRequestContext([Kusto], claims: "{\"access_token\":{\"nbf\":{}}}"), default);

        Assert.Equal(2, inner.Calls);
    }

    // A cache that swallows an auth failure turns an unauthorized deployment into an empty result,
    // and emptiness is a legitimate state in this app. So a failure has to surface.
    [Fact]
    public async Task AFailedFetchPropagatesAndIsNotCached()
    {
        var inner = new CountingCredential(TimeSpan.FromHours(1)) { Throws = new InvalidOperationException("no credential") };
        var cache = new CachingTokenCredential(inner);

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await cache.GetTokenAsync(Context(Kusto), default));

        inner.Throws = null;
        var recovered = await cache.GetTokenAsync(Context(Kusto), default);

        Assert.Equal("token-2", recovered.Token);
    }

    // Callers wrap unconditionally, so wrapping an already wrapped credential must not add another cache layer.
    [Fact]
    public void WrappingIsIdempotent()
    {
        var inner = new CountingCredential(TimeSpan.FromHours(1));

        var once = CachingTokenCredential.Wrap(inner);
        var twice = CachingTokenCredential.Wrap(once);

        Assert.IsType<CachingTokenCredential>(once);
        Assert.Same(once, twice);
    }
}
