using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// A small list by id in private storage that two copies of the app may change at once.
public static class KeptList
{
    public static async Task<Dictionary<string, T>> ReadAsync<T>(IReadingStore store, string listId, Func<T, bool> keep, CancellationToken cancellationToken)
        => Of(await store.ReadAsync(listId, cancellationToken).ConfigureAwait(false), keep);

    // The list read, changed and written back, again from the start when another wrote it meanwhile; `change` says whether there is anything to write.
    public static async Task ChangeAsync<T>(IReadingStore store, string listId, Func<T, bool> keep, Func<Dictionary<string, T>, bool> change, CancellationToken cancellationToken)
    {
        while (true)
        {
            var kept = await store.ReadAsync(listId, cancellationToken).ConfigureAwait(false);
            var list = Of(kept, keep);
            if (!change(list) || await store.WriteAsync(listId, JsonSerializer.Serialize(list), kept?.Version, cancellationToken).ConfigureAwait(false) is not null)
                return;
        }
    }

    private static Dictionary<string, T> Of<T>((string Text, string Version)? kept, Func<T, bool> keep)
        => (kept is { } list ? JsonSerializer.Deserialize<Dictionary<string, T>>(list.Text) ?? [] : [])
            .Where(each => keep(each.Value)).ToDictionary(each => each.Key, each => each.Value, StringComparer.Ordinal);
}
