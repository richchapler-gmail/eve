using System;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Data Explorer as the long-running jobs send to it, the lexicon's and the benchmark's alike: a command, a query and the ingestion endpoint's
// loan of temporary storage, each answering its response text and throwing when the cluster refuses, with any signature taken out.
public sealed record DataExplorerCalls(
    Func<string, CancellationToken, Task<string>> Command,
    Func<string, CancellationToken, Task<string>> Query,
    Func<CancellationToken, Task<string>> IngestionResources)
{
    private static readonly TimeSpan KustoTimeout = TimeSpan.FromMinutes(2);

    // As the function app's identity, a throttled call sent again.
    public static DataExplorerCalls Over(NonRetryingKustoClient kusto, NonRetryingKustoClient ingestion)
    {
        ArgumentNullException.ThrowIfNull(kusto);
        ArgumentNullException.ThrowIfNull(ingestion);
        async Task<string> Send(Func<CancellationToken, Task<KustoReply>> call, CancellationToken token)
        {
            var reply = await KustoThrottle.SendAsync(call, token).ConfigureAwait(false);
            return reply.IsSuccess ? reply.Text
                : throw new InvalidOperationException($"Azure Data Explorer refused it ({reply.Status}): {BulkIngestCommands.RemoveSignatures(JsonKinds.Truncate(reply.Text, 400))}");
        }

        // A read asks again once when a busy cluster lets it pass the time-out; a command does not, since one that timed out may still have run.
        async Task<string> Read(Func<CancellationToken, Task<KustoReply>> call, CancellationToken token)
        {
            try
            {
                return await Send(call, token).ConfigureAwait(false);
            }
            catch (TimeoutException) when (!token.IsCancellationRequested)
            {
                return await Send(call, token).ConfigureAwait(false);
            }
        }

        return new DataExplorerCalls(
            (command, token) => Send(attempt => kusto.CommandAsync(command, KustoTimeout, attempt), token),
            (query, token) => Read(attempt => kusto.QueryV1Async(query, KustoTimeout, attempt), token),
            token => Read(attempt => ingestion.CommandAsync(BulkIngestCommands.IngestionResourcesCommand, KustoTimeout, attempt), token));
    }
}
