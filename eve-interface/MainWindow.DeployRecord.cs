using System;
using System.Collections.Generic;

namespace maas;

// What the desktop still holds of a deployment now that GitHub and eve-service run it: the tenant and subscription it reads eve's resources in,
// the run it reads them from, and one line in Logs when a store it connects to is first set up or moves.
public sealed partial class MainWindow
{
    private string _deployTenantId = string.Empty;
    private string _deploySubscriptionId = string.Empty;

    // The run the desktop's values come from, read back off the deploy record; never empty, because DeployContext.Validate refuses an empty one.
    private string _deployTimestamp = string.Empty;

    private string DeployTimestamp
        => _deployTimestamp.Length > 0
            ? _deployTimestamp
            : _deployTimestamp = GenerateDeployTimestamp();

    // Remembers what each store was pointed at when last announced, so it is announced once rather than on every reconnect.
    private readonly Dictionary<string, string> _storeTargetsAnnounced = new(StringComparer.Ordinal);

    private void NoteStoreReady(string store, string target)
    {
        if (_storeTargetsAnnounced.TryGetValue(store, out string? announced))
        {
            if (string.Equals(announced, target, StringComparison.Ordinal))
                return;

            _storeTargetsAnnounced[store] = target;
            _log.Info($"{store} moved: {target} (was {announced})");
            return;
        }

        _storeTargetsAnnounced[store] = target;
        _log.Info($"{store} initialized: {target}");
    }
}
