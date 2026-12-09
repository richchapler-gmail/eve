using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// The Anthropic key, read from Key Vault per warm worker, re-read on demand and once it is older than MaxAge, so a rotated key is picked up even while the old one still works.
// eve-documentation/DECISIONS.md#decision-the-anthropic-key-is-reread-on-a-timer-not-only-on-refusal
public sealed class AnthropicKeyCache
{
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromMinutes(15);

    private readonly Func<CancellationToken, Task<string>> _readFromVault;
    private readonly Func<DateTime> _utcNow;
    private readonly TimeSpan _maxAge;
    private volatile CachedKey? _cached;

    public AnthropicKeyCache(Func<CancellationToken, Task<string>> readFromVault, Func<DateTime>? utcNow = null, TimeSpan? maxAge = null)
    {
        _readFromVault = readFromVault ?? throw new ArgumentNullException(nameof(readFromVault));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _maxAge = maxAge ?? DefaultMaxAge;
    }

    public async Task<AnthropicKeyRead> GetAsync(bool forceReread, CancellationToken cancellationToken)
    {
        var cached = _cached;
        if (cached is not null && !string.IsNullOrEmpty(cached.Key) && !forceReread && _utcNow() - cached.ReadAt < _maxAge)
            return new AnthropicKeyRead(cached.Key, SecretCached: true, SecretReread: false, VaultMs: 0);

        var clock = Stopwatch.StartNew();
        string key = await _readFromVault(cancellationToken).ConfigureAwait(false) ?? string.Empty;
        _cached = new CachedKey(key, _utcNow());
        return new AnthropicKeyRead(key, SecretCached: false, SecretReread: forceReread, VaultMs: clock.ElapsedMilliseconds);
    }

    // diagnose_key reads past the cache, so it proves the vault answers now rather than that it once did.
    public Task<string> ReadFromVaultAsync(CancellationToken cancellationToken) => _readFromVault(cancellationToken);

    private sealed record CachedKey(string Key, DateTime ReadAt);
}

public sealed record AnthropicKeyRead(string Key, bool SecretCached, bool SecretReread, long VaultMs);
