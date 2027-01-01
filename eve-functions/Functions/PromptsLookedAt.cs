using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// The version of each prompt the person last marked as looked at, in one small list in storage, so To Review is the same on every screen. It holds ids, numbers and times, and no words.
public sealed class PromptsLookedAt(IReadingStore store, Func<DateTimeOffset>? now = null)
{
    private const string ListId = "prompts-looked-at";

    public sealed record Mark(int Version, DateTimeOffset At);

    public static int? Of(IReadOnlyDictionary<string, int> marks, string promptId) => marks.TryGetValue(promptId, out int version) ? version : null;

    // By prompt id.
    public async Task<IReadOnlyDictionary<string, int>> ReadAsync(CancellationToken cancellationToken)
        => (await KeptList.ReadAsync<Mark>(store, ListId, _ => true, cancellationToken).ConfigureAwait(false)).ToDictionary(each => each.Key, each => each.Value.Version, StringComparer.Ordinal);

    public Task MarkAsync(string promptId, int version, CancellationToken cancellationToken)
        => KeptList.ChangeAsync<Mark>(store, ListId, _ => true, marks =>
        {
            if (marks.TryGetValue(promptId, out var last) && last.Version >= version)
                return false;
            marks[promptId] = new Mark(version, (now ?? (() => DateTimeOffset.UtcNow))());
            return true;
        }, cancellationToken);
}
