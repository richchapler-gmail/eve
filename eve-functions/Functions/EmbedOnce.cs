using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// embed_text behind the cache: a text EntityVectors already holds is not embedded again, and a new one is sent there for next time. A cache that cannot
// be read or written costs only the embedding, and says so. decision-one-embedding-cache-for-every-text
public static class EmbedOnce
{
    public static EmbedTexts Over(EnrichPrompt.QueryRows kusto, EmbedTexts embed, Func<IReadOnlyList<byte[]>, CancellationToken, Task> send, Action<string> warn, Func<DateTimeOffset>? now = null)
    {
        ArgumentNullException.ThrowIfNull(kusto);
        ArgumentNullException.ThrowIfNull(embed);
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(warn);
        return async (texts, cancellationToken) =>
        {
            var (kept, unread) = await EnrichPrompt.CheckCacheAsync(kusto, texts, cancellationToken).ConfigureAwait(false);
            if (unread is not null)
                warn($"The embedding cache could not be read, so {texts.Count} texts were embedded again: {unread}");
            var missing = texts.Where(text => !kept.ContainsKey(text)).Distinct(StringComparer.Ordinal).ToArray();
            var embedded = missing.Length == 0 ? [] : await embed(missing, cancellationToken).ConfigureAwait(false);
            var made = missing.Zip(embedded).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal);

            var fresh = made.Where(pair => pair.Value.Vector is { Count: > 0 }).Select(pair => (pair.Key, (IReadOnlyList<double>)pair.Value.Vector!)).ToArray();
            if (await EnrichPrompt.AppendCacheAsync(send, fresh, (now ?? (() => DateTimeOffset.UtcNow))(), cancellationToken).ConfigureAwait(false) is { } unkept)
                warn($"The embedding cache did not take {fresh.Length} new texts, so they are embedded again next time: {unkept}");
            return texts.Select(text => kept.TryGetValue(text, out var vector) ? new TextEmbedding(vector, string.Empty) : made[text]).ToArray();
        };
    }
}
