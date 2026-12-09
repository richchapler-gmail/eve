using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

using maas.Deploy;

namespace maas.Import;

// Runs an asynchronous Data Explorer command, a bulk ingest or a set-or-replace over one, and waits for its operation to finish.
// It answers at once with an operation id, so a long load is never cut off by the request's own timeout or resent by a retry.
public static class IngestInBulk
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Longest = TimeSpan.FromHours(2);
    private static readonly TimeSpan ReportEvery = TimeSpan.FromSeconds(30);

    public static async Task RunAsync(DataExplorerClient kusto, string description, string command, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var waited = Stopwatch.StartNew();
        for (int throttled = 0; ; throttled++)
        {
            string state = await RunOnceAsync(kusto, description, command, waited, log, cancellationToken);
            if (state != "Throttled")
                return;

            // Stopped unrun at the ingestion limit, so sending the same command again cannot load anything twice.
            if (BulkIngestCommands.ThrottleWait(throttled + 1) is not { } wait)
                throw new InvalidOperationException(
                    $"{description} was throttled at Data Explorer's ingestion limit {throttled + 1} times over {waited.Elapsed.TotalMinutes:0} minutes; what loaded before it stays, so import again later.");
            log.Detail(BulkIngestCommands.ThrottledLine(description, throttled + 1, wait, waited.Elapsed));
            await Task.Delay(wait, cancellationToken);
        }
    }

    // One sending of the command, followed until its operation ends; answers Completed or Throttled, and throws on any other end.
    private static async Task<string> RunOnceAsync(DataExplorerClient kusto, string description, string command, Stopwatch waited, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string started = await kusto.ShowAsync(command, cancellationToken);
        string operationId = DataExplorerTables.ReadCell(started, "OperationId");
        if (string.IsNullOrEmpty(operationId))
            throw new InvalidOperationException($"{description} returned no operation id: {started}");

        var sent = Stopwatch.StartNew();
        var lastReported = TimeSpan.Zero;
        while (true)
        {
            await Task.Delay(PollInterval, cancellationToken);
            string shown = await kusto.ShowAsync(BulkIngestCommands.OperationQuery(operationId), cancellationToken);
            string state = DataExplorerTables.ReadCell(shown, "State");

            switch (BulkIngestCommands.Outcome(state))
            {
                case OperationOutcome.Completed:
                    log.Detail($"{description}: completed in {waited.Elapsed.TotalMinutes:0.0} min");
                    return state;
                case OperationOutcome.Throttled:
                    return state;
                case OperationOutcome.Failed:
                    throw new InvalidOperationException($"{description} ended {state}: {DataExplorerTables.ReadCell(shown, "Status")}");
            }

            if (sent.Elapsed > Longest)
                throw new InvalidOperationException($"{description} was still {state} after {Longest.TotalMinutes:0} minutes; operation {operationId}.");

            // Every half minute, what Data Explorer says it is doing, so a long load reads as queued or running and not as stuck.
            if (waited.Elapsed - lastReported >= ReportEvery)
            {
                lastReported = waited.Elapsed;
                log.Detail(BulkIngestCommands.WaitLine(description, state, DataExplorerTables.ReadCell(shown, "Status"), waited.Elapsed));
            }
        }
    }
}
