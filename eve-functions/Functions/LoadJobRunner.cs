using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Private: the job pattern every load from a published source shares, so a third kind of source is an entry and not a class. A tool's call
// puts its job on a hub and answers at once, since a step can outlast any call; the hub's function claims the source and runs the step.
public sealed class LoadJobRunner
{
    private readonly IDownloadStore _store;
    private readonly Func<string, CancellationToken, Task> _send;
    private readonly Action<string> _info;
    private readonly Action<string> _error;

    public LoadJobRunner(IDownloadStore store, Func<string, CancellationToken, Task> send, Action<string> info, Action<string> error)
    {
        _store = store;
        _send = send;
        _info = info;
        _error = error;
    }

    public static string Serialize<TJob>(TJob job) => JsonSerializer.Serialize(job);

    public static TJob? Parse<TJob>(string message) where TJob : class
    {
        try { return JsonSerializer.Deserialize<TJob>(message); }
        catch (JsonException) { return null; }
    }

    public async Task<JsonNode?> StartAsync(string functionName, string source, string? requestedBy, string message, string started, CancellationToken cancellationToken)
    {
        await _send(message, cancellationToken).ConfigureAwait(false);
        _info($"{functionName}: {source} sent to run{(requestedBy is { } by ? $" for {by}" : string.Empty)}");
        return JsonValue.Create(started);
    }

    // Steps of one source share a claim, since each reads what the one before it writes; a failure is written to Logs and not thrown,
    // so a long download is never run again unasked.
    public async Task RunAsync(string functionName, string title, string claimName, Func<CancellationToken, Task<string>> step, CancellationToken cancellationToken)
    {
        try
        {
            await using var claim = await _store.TryClaimAsync(claimName, cancellationToken).ConfigureAwait(false);
            if (claim is null)
            {
                _info($"{functionName}: {title} has a step running already, so this one was not started; ask again once it finishes");
                return;
            }

            string done = await step(cancellationToken).ConfigureAwait(false);
            _info($"{functionName}: {done}");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _error($"{functionName}: {title} failed: {BulkIngestCommands.RemoveSignatures(exception.Message)}");
        }
    }

    public void Dropped(string runJobFunctionName, string kind) => _error($"{runJobFunctionName}: a message that names no known {kind} step was dropped");
}
