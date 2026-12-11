using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Where downloaded files and what is made from them are kept between steps, and whether a kept copy is still the one its source serves.
public interface IDownloadStore
{
    Task<bool> ExistsAsync(string path, CancellationToken cancellationToken);

    // What the source says of the file without fetching it; neither tag nor time when it will not say.
    Task<ServedVersion> ReadServedAsync(string url, CancellationToken cancellationToken);

    // When the kept copy was written and the tag it was fetched at, or null when none is kept.
    Task<KeptVersion?> ReadKeptAsync(string path, CancellationToken cancellationToken);

    Task FetchAsync(string url, string path, string? tag, CancellationToken cancellationToken);

    Stream OpenRead(string path);

    Task<Stream> OpenWriteAsync(string path, CancellationToken cancellationToken);

    Task WriteLinesAsync(string path, IEnumerable<string> lines, CancellationToken cancellationToken);

    // One step at a time per set or lexicon, held until disposed, since the jobs hub can deliver a job twice while it runs; null when held.
    // eve-documentation/DECISIONS.md#platform-a-jobs-hub-delivers-a-long-job-again-while-it-runs
    Task<IAsyncDisposable?> TryClaimAsync(string name, CancellationToken cancellationToken);
}

// The one check before any fetch: a kept copy its source has not changed since is not fetched again.
public static class KeepDownloads
{
    // True when the file was fetched now, false when the kept copy was current; info is told which, and why when fetched.
    public static async Task<bool> FetchIfChangedAsync(IDownloadStore store, string url, string path, Action<string> info, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(info);
        var served = await store.ReadServedAsync(url, cancellationToken).ConfigureAwait(false);
        var kept = await store.ReadKeptAsync(path, cancellationToken).ConfigureAwait(false);
        if (DownloadFreshness.FetchReason(served, kept) is not { } reason)
            return false;
        info($"fetching {path} because {reason}");
        await store.FetchAsync(url, path, served.Name, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
