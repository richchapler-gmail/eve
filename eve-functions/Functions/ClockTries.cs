using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// How often each piece of the clock's work has failed, a small list a job in the private storage readings are kept in, so what fails every time is let go after a few
// tries and never paid for without end. Only ids and counts are in it, and one is forgotten once it is too old to be due.
public sealed class ClockTries
{
    // How long what failed is left before it is tried again, by how often it has: a model that is down is back before the last try, and is not asked every tick meanwhile.
    private static readonly TimeSpan[] Rests = [TimeSpan.FromMinutes(30), TimeSpan.FromHours(6)];

    public static int Most => Rests.Length + 1;

    private sealed record Tried(int Times, DateTimeOffset Last);

    private readonly IReadingStore _store;
    private readonly string _job;
    private readonly TimeSpan _kept;
    private readonly Func<DateTimeOffset> _now;

    public ClockTries(IReadingStore store, string job, TimeSpan kept, Func<DateTimeOffset>? now = null)
    {
        _store = store;
        _job = job;
        _kept = kept;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    private async Task<(Dictionary<string, Tried> Tried, string? Version)> LoadAsync(CancellationToken cancellationToken)
    {
        if (await _store.ReadAsync(Name, cancellationToken).ConfigureAwait(false) is not { } held)
            return ([], null);
        var tried = JsonSerializer.Deserialize<Dictionary<string, Tried>>(held.Text) ?? [];
        return (tried.Where(each => _now() - each.Value.Last < _kept).ToDictionary(each => each.Key, each => each.Value, StringComparer.Ordinal), held.Version);
    }

    private string Name => $"tries-{_job}";

    // What has failed: the ids left alone now, let go or resting, those whose next try has come, and which of them have no other after it.
    public async Task<GoldMaking.Failed> ReadAsync(CancellationToken cancellationToken)
    {
        var again = (await LoadAsync(cancellationToken).ConfigureAwait(false)).Tried.ToLookup(each => each.Value.Times < Most && _now() - each.Value.Last >= Rests[each.Value.Times - 1]);
        return new GoldMaking.Failed(again[false].Select(each => each.Key).ToList(), again[true].Select(each => each.Key).ToList(), again[true].Where(each => each.Value.Times == Most - 1).Select(each => each.Key).ToList());
    }

    // One failure more for each, and how many of them have now had their last.
    public async Task<int> FailedAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return 0;
        var (tried, version) = await LoadAsync(cancellationToken).ConfigureAwait(false);
        foreach (string id in ids)
            tried[id] = new Tried((tried.TryGetValue(id, out var before) ? before.Times : 0) + 1, _now());
        await _store.WriteAsync(Name, JsonSerializer.Serialize(tried), version, cancellationToken).ConfigureAwait(false);
        return ids.Count(id => tried[id].Times == Most);
    }

    // What a run says of those that failed: that they come back, or that they were let go.
    public static string Told(int failed, int letGo, string why)
        => failed == 0 ? string.Empty : $"; {failed} failed{(letGo == failed ? string.Empty : ", to be tried again later")}{(letGo == 0 ? string.Empty : $", {letGo} let go after {Most} tries")}: {why}";
}
