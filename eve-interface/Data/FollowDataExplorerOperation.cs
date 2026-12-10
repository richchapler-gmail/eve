using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// Runs an asynchronous Data Explorer command, a bulk ingest or a set-or-replace over one, and waits for its operation to finish; the desktop's
// Import and the function app's lexicon jobs both run through it, each with its own way to send a command and to say how it is going.
// It answers at once with an operation id, so a long load is never cut off by the request's own timeout or resent by a retry.
public static class FollowDataExplorerOperation
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Longest = TimeSpan.FromHours(2);
    private static readonly TimeSpan ReportEvery = TimeSpan.FromSeconds(30);

    // show sends a command and answers its response text; detail is handed each line worth saying.
    public static async Task RunAsync(Func<string, CancellationToken, Task<string>> show, string description, string command, Action<string> detail, CancellationToken cancellationToken)
    {
        var waited = Stopwatch.StartNew();
        for (int throttled = 0; ; throttled++)
        {
            string state = await RunOnceAsync(show, description, command, waited, detail, cancellationToken).ConfigureAwait(false);
            if (state != "Throttled")
                return;

            // Stopped unrun at the ingestion limit, so sending the same command again cannot load anything twice.
            if (BulkIngestCommands.ThrottleWait(throttled + 1) is not { } wait)
                throw new InvalidOperationException(
                    $"{description} was throttled at Data Explorer's ingestion limit {throttled + 1} times over {waited.Elapsed.TotalMinutes:0} minutes; what loaded before it stays, so import again later.");
            detail(BulkIngestCommands.ThrottledLine(description, throttled + 1, wait, waited.Elapsed));
            await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string Cell(string response, string column) => KustoTable.Read(response).FirstOrDefault().Text(column) ?? string.Empty;

    // One sending of the command, followed until its operation ends; answers Completed or Throttled, and throws on any other end.
    private static async Task<string> RunOnceAsync(Func<string, CancellationToken, Task<string>> show, string description, string command, Stopwatch waited, Action<string> detail, CancellationToken cancellationToken)
    {
        string started = await show(command, cancellationToken).ConfigureAwait(false);
        string operationId = KustoTable.Read(started).Count > 0 ? Cell(started, "OperationId") : string.Empty;
        if (string.IsNullOrEmpty(operationId))
            throw new InvalidOperationException($"{description} returned no operation id: {BulkIngestCommands.RemoveSignatures(started)}");

        var sent = Stopwatch.StartNew();
        var lastReported = TimeSpan.Zero;
        while (true)
        {
            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
            string shown = await show(BulkIngestCommands.OperationQuery(operationId), cancellationToken).ConfigureAwait(false);
            string state = KustoTable.Read(shown).Count > 0 ? Cell(shown, "State") : string.Empty;

            switch (BulkIngestCommands.Outcome(state))
            {
                case OperationOutcome.Completed:
                    detail($"{description}: completed in {waited.Elapsed.TotalMinutes:0.0} min");
                    return state;
                case OperationOutcome.Throttled:
                    return state;
                case OperationOutcome.Failed:
                    throw new InvalidOperationException($"{description} ended {state}: {Cell(shown, "Status")}");
            }

            if (sent.Elapsed > Longest)
                throw new InvalidOperationException($"{description} was still {state} after {Longest.TotalMinutes:0} minutes; operation {operationId}.");

            // Every half minute, what Data Explorer says it is doing, so a long load reads as queued or running and not as stuck.
            if (waited.Elapsed - lastReported >= ReportEvery)
            {
                lastReported = waited.Elapsed;
                detail(BulkIngestCommands.WaitLine(description, state, Cell(shown, "Status"), waited.Elapsed));
            }
        }
    }
}
