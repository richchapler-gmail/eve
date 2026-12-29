using System;
using System.Collections.Generic;
using System.Linq;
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

    // Behind QueryRules.WithNothingToRun, for whatever else a plan may run: the cluster gives a plan up by itself, 30 seconds past this.
    // platform-a-query-plan-runs-what-stands-in-a-toscalar
    public static readonly TimeSpan PlanLimit = TimeSpan.FromSeconds(5);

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
            catch (TimeoutException failure) when (failure is not maas.Diagnostics.DataExplorerStoppedException && !token.IsCancellationRequested)
            {
                return await Send(call, token).ConfigureAwait(false);
            }
        }

        return new DataExplorerCalls(
            (command, token) => Send(attempt => kusto.PostAsync(NonRetryingKustoClient.CommandPath, command, KustoTimeout, attempt,
                QueryRules.IsPlan(command) ? PlanLimit : null), token),
            (query, token) => Read(attempt => kusto.QueryV1Async(query, KustoTimeout, attempt), token),
            token => Read(attempt => ingestion.CommandAsync(BulkIngestCommands.IngestionResourcesCommand, KustoTimeout, attempt), token));
    }

    // The function app's tools read and write their tables these ways and no other, so every path waits out a stopped cluster alike.
    private static readonly TimeSpan TableTimeout = TimeSpan.FromSeconds(60);

    public static Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> TableQuery(NonRetryingKustoClient kusto)
    {
        ArgumentNullException.ThrowIfNull(kusto);
        return async (csl, token) =>
        {
            var reply = await kusto.QueryV2Async(csl, TableTimeout, token).ConfigureAwait(false);
            if (!reply.IsSuccess)
                throw Refusal($"Azure Data Explorer answered {reply.Status}: {JsonKinds.Truncate(reply.Text, 400)}", reply.Status);
            return KustoTable.Read(reply.Finished().Text);
        };
    }

    // A throttled command sent again, since the cluster refused it before it ran.
    public static Func<string, CancellationToken, Task> TableCommand(NonRetryingKustoClient kusto)
    {
        ArgumentNullException.ThrowIfNull(kusto);
        return async (csl, token) =>
        {
            var reply = await KustoThrottle.SendAsync(attempt => kusto.CommandAsync(csl, TableTimeout, attempt), token).ConfigureAwait(false);
            if (!reply.IsSuccess)
                throw Refusal($"Azure Data Explorer refused the write ({reply.Status}): {JsonKinds.Truncate(reply.Text, 400)}", reply.Status);
        };
    }

    // Rows by the v1 endpoint, a throttled read sent again, as the purge and a trial's history read them.
    public static Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> RowQuery(NonRetryingKustoClient kusto)
    {
        ArgumentNullException.ThrowIfNull(kusto);
        return async (query, token) =>
        {
            var reply = await KustoThrottle.SendAsync(attempt => kusto.QueryV1Async(query, TableTimeout, attempt), token).ConfigureAwait(false);
            if (!reply.IsSuccess)
                throw Refusal($"Azure Data Explorer refused the query ({reply.Status}): {JsonKinds.Truncate(reply.Text, 400)}", reply.Status);
            return KustoTable.Read(reply.Text);
        };
    }

    // The Id column of a query's rows, empty ids left out.
    public static Func<string, CancellationToken, Task<IReadOnlyList<string>>> IdQuery(NonRetryingKustoClient kusto)
    {
        var rows = RowQuery(kusto);
        return async (query, token) => (await rows(query, token).ConfigureAwait(false))
            .Select(row => row.Text("Id") ?? string.Empty).Where(id => id.Length > 0).ToArray();
    }

    // The whole Rates table, as the judge and a turn price their calls.
    public static Func<CancellationToken, Task<CostRateTable>> Rates(NonRetryingKustoClient kusto)
    {
        ArgumentNullException.ThrowIfNull(kusto);
        return async token =>
        {
            var reply = await kusto.QueryV2Async(CostQuery.BuildRates(EveTables.Rates), GenerateEntryPoints.LedgerTimeout, token).ConfigureAwait(false);
            if (!reply.IsSuccess)
                throw Refusal($"Azure Data Explorer answered {reply.Status} to the Rates read: {JsonKinds.Truncate(reply.Text, 300)}", reply.Status);
            return CostRateTable.ParseRates(reply.Finished().Text);
        };
    }

    // The linked stores' reads (Analyze, transcript recall, Costs and Rates) on this one client, a transient status sent again by KustoRetry's rule.
    // Only reads come here; a write keeps its single send: decision-the-function-app-reads-data-explorer-through-one-client
    public static KustoQuery StoreQuery(NonRetryingKustoClient kusto)
    {
        // A whole month of Costs is the longest of these reads, and each waited this long on the desktop's client.
        var storeTimeout = TimeSpan.FromSeconds(100);
        ArgumentNullException.ThrowIfNull(kusto);
        return async (csl, token) =>
        {
            var reply = await KustoRetry.SendAsync(
                attempt => kusto.QueryV2Async(csl, storeTimeout, attempt),
                static answer => (System.Net.HttpStatusCode)answer.Status,
                KustoRetryPolicy.Runtime,
                cancellationToken: token).ConfigureAwait(false);
            return new KustoAnswer(reply.Status, ((System.Net.HttpStatusCode)reply.Status).ToString(), reply.Text);
        };
    }

    // A status a later ask may not get is its own refusal, so triage_errors can wait it out rather than have the function app restarted.
    private static InvalidOperationException Refusal(string message, int status)
        => KustoRetry.IsTransient((System.Net.HttpStatusCode)status) ? new DataExplorerUnavailableException(message) : new InvalidOperationException(message);
}
