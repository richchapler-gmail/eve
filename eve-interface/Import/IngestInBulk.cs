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
        string started = await kusto.ShowAsync(command, cancellationToken);
        string operationId = DataExplorerTables.ReadCell(started, "OperationId");
        if (string.IsNullOrEmpty(operationId))
            throw new InvalidOperationException($"{description} returned no operation id: {started}");

        var waited = Stopwatch.StartNew();
        var lastReported = TimeSpan.Zero;
        while (true)
        {
            await Task.Delay(PollInterval, cancellationToken);
            string shown = await kusto.ShowAsync(BulkIngestCommands.OperationQuery(operationId), cancellationToken);
            string state = DataExplorerTables.ReadCell(shown, "State");

            switch (BulkIngestCommands.OperationSucceeded(state))
            {
                case true:
                    log.Detail($"{description}: completed in {waited.Elapsed.TotalMinutes:0.0} min");
                    return;
                case false:
                    throw new InvalidOperationException($"{description} ended {state}: {DataExplorerTables.ReadCell(shown, "Status")}");
            }

            if (waited.Elapsed > Longest)
                throw new InvalidOperationException($"{description} was still {state} after {Longest.TotalMinutes:0} minutes; operation {operationId}.");

            // Every half minute, what Data Explorer says it is doing and why, so a wait reads as queued, throttled or running and not as stuck.
            if (waited.Elapsed - lastReported >= ReportEvery)
            {
                lastReported = waited.Elapsed;
                log.Detail(BulkIngestCommands.WaitLine(description, state, DataExplorerTables.ReadCell(shown, "Status"), waited.Elapsed));
            }
        }
    }
}
