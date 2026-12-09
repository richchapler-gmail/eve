using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;


namespace maas.Deploy;

// Keeps live discovery out of tab-load paths: callers get the last completed read and a background refresh.
public sealed class DeployLiveValueCache
{
    private readonly Func<CancellationToken, Task<DeployLiveDiscovery.Read>> _readAsync;
    private readonly TimeSpan _timeout;
    private readonly object _gate = new();

    private Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private Task? _refresh;

    public DeployLiveValueCache(Func<CancellationToken, Task<DeployLiveDiscovery.Read>> readAsync, TimeSpan timeout)
    {
        _readAsync = readAsync;
        _timeout = timeout;
    }

    public IReadOnlyDictionary<string, string> Values
    {
        get
        {
            lock (_gate)
                return new Dictionary<string, string>(_values, StringComparer.OrdinalIgnoreCase);
        }
    }

    public bool IsRefreshing
    {
        get
        {
            lock (_gate)
                return _refresh is { IsCompleted: false };
        }
    }

    public void Clear()
    {
        lock (_gate)
            _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public bool StartRefresh(Action<string> status, Action<IReadOnlyDictionary<string, string>> completed)
    {
        lock (_gate)
        {
            if (_refresh is { IsCompleted: false })
                return false;

            _refresh = RefreshAsync(status, completed);
            return true;
        }
    }

    private async Task RefreshAsync(Action<string> status, Action<IReadOnlyDictionary<string, string>> completed)
    {
        status($"Reading live deployment values, for up to {_timeout.TotalSeconds:0} seconds.");

        try
        {
            using var timeout = new CancellationTokenSource(_timeout);
            var read = await _readAsync(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            var values = ToDictionary(read.Values);

            lock (_gate)
                _values = values;

            completed(values);

            status(read.Problem is null
                ? $"Live deployment values read ({LogDetail.Plural(values.Count, "value")})."
                : $"Live deployment read finished with a warning: {read.Problem}");
        }
        catch (OperationCanceledException)
        {
            status($"Live deployment values not refreshed in {_timeout.TotalSeconds:0} seconds; showing the last values read.");
        }
        catch (Exception ex)
        {
            status($"Live deployment read failed: {ex.Message}");
        }
    }

    private static Dictionary<string, string> ToDictionary(JsonObject values)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pair in values)
        {
            if (pair.Value?.ToString() is { Length: > 0 } value && !string.IsNullOrWhiteSpace(value))
                result[pair.Key] = value;
        }

        return result;
    }
}
