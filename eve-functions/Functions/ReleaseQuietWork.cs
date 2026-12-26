using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Private, run by run_waiting_jobs: release_quiet_work reads the queue and what was written on it lately, and frees each item whose run went quiet.
public sealed class ReleaseQuietWork
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<JsonObject, CancellationToken, Task<JsonNode?>> _setItem;
    private readonly Func<DateTimeOffset> _now;

    public ReleaseQuietWork(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<JsonObject, CancellationToken, Task<JsonNode?>> setItem, Func<DateTimeOffset>? now = null)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _setItem = setItem ?? throw new ArgumentNullException(nameof(setItem));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    // The titles it freed.
    public async Task<IReadOnlyList<string>> RunAsync(CancellationToken cancellationToken)
    {
        var latest = QueueTable.Read(await _query(QueueTable.LatestQuery(null, null, null), cancellationToken).ConfigureAwait(false));
        var lately = QueueTable.Read(await _query(QuietWork.LatelyQuery(), cancellationToken).ConfigureAwait(false));
        var freed = new List<string>();
        foreach (var item in QuietWork.Find(latest, lately, _now()))
        {
            var change = QuietWork.Release(item, ManagerLooks.Moment(item.SavedAt));
            change[NameAskingUser.UserIdField] = "eve";
            // One refused was saved again since it was read, so somebody has it.
            if ((await _setItem(change, cancellationToken).ConfigureAwait(false))?["saved"]?.GetValue<bool>() == true)
                freed.Add(item.Title);
        }
        return freed;
    }
}
