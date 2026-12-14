using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;


namespace maas.Deploy;

// Deploy All's order, shared by the desktop's Deploy page and eve-deploy's headless run: a row starts once every row it depends on has finished,
// up to a few at once, and the declared edges are the whole of the order. eve-documentation/DECISIONS.md#decision-the-deploy-tree-is-the-execution-plan
public static class DeployScheduler
{
    // What the caller does at each turn of the loop; the scheduler holds only which rows are pending and which are running.
    public sealed record Hooks<TRow, TOutcome>(
        Func<TRow, string> IdOf,

        // Asked as a row is released; a reason keeps it from running and it is reported not attempted with that reason.
        Func<TRow, string?> BlockingReason,
        Func<TRow, Task<TOutcome>> Run,
        Action<TRow, string> NotAttempted,
        Action<TRow, TOutcome> Finished)
    {
        // Rows still pending when a cancel is seen, all at once, so the caller can say which were never started.
        public Action<IReadOnlyList<TRow>>? Cancelled { get; init; }

        // After every change to what is running, so a progress bar can redraw.
        public Action? Progress { get; init; }

        // How many rows are running, each time it changes.
        public Action<int>? Running { get; init; }
    }

    public static async Task RunAsync<TRow, TOutcome>(
        IReadOnlyList<TRow> selected,
        IReadOnlyDictionary<string, IReadOnlyList<string>> dependencies,
        int parallelSteps,
        Hooks<TRow, TOutcome> hooks,
        CancellationToken cancellationToken)
        where TRow : class
    {
        var pending = selected.ToList();
        var running = new Dictionary<Task<TOutcome>, TRow>();
        parallelSteps = Math.Max(1, parallelSteps);

        while (pending.Count > 0 || running.Count > 0)
        {
            if (cancellationToken.IsCancellationRequested && pending.Count > 0)
            {
                hooks.Cancelled?.Invoke(pending.ToArray());
                pending.Clear();
                hooks.Progress?.Invoke();
            }

            bool released;
            do
            {
                released = false;
                var unfinishedIds = pending.Concat(running.Values).Select(hooks.IdOf).ToHashSet(StringComparer.Ordinal);

                foreach (TRow row in pending.ToArray())
                {
                    if (running.Count >= parallelSteps)
                        break;
                    if (DeploySelection.WaitsOnUnfinished(hooks.IdOf(row), dependencies, unfinishedIds))
                        continue;

                    pending.Remove(row);

                    if (hooks.BlockingReason(row) is { } blocker)
                    {
                        unfinishedIds.Remove(hooks.IdOf(row));
                        released = true;
                        hooks.NotAttempted(row, $"Not attempted: {blocker}");
                        continue;
                    }

                    running[hooks.Run(row)] = row;
                }
            }
            while (released && pending.Count > 0);

            hooks.Progress?.Invoke();

            if (running.Count == 0)
            {
                // Only rows that wait on each other are left, which declared edges should never allow; they are reported rather than waited on forever.
                foreach (TRow row in pending)
                    hooks.NotAttempted(row, "Not attempted: its dependencies wait on each other");
                break;
            }

            hooks.Running?.Invoke(running.Count);
            var finished = await Task.WhenAny(running.Keys);
            TRow finishedRow = running[finished];
            running.Remove(finished);
            hooks.Finished(finishedRow, await finished);
        }

        hooks.Running?.Invoke(0);
    }
}
