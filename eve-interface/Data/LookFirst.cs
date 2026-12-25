using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// The first thing a scheduled job does: it looks whether an earlier run of itself is still at work, and stops when one is. Factory runs that cannot be read
// stop nothing, since a job that never ran would be worse than two at once. decision-one-clock-for-each-interval-and-every-job-looks-first
public static class LookFirst
{
    public const string RunIdField = "pipelineRunId";

    // What to answer in place of working, or null to go on; an earlier run past its longest time is said through stuck, once each time it is met.
    public static async Task<string?> StoppedByAsync(JsonObject body, Func<CancellationToken, Task<(IReadOnlyList<JobRun> Runs, string? Error)>> readRuns,
        Func<DateTimeOffset> now, Func<string, CancellationToken, Task> stuck, CancellationToken cancellationToken)
    {
        string own = body[RunIdField]?.ToString() ?? string.Empty;
        if (own.Length == 0)
            return null;
        IReadOnlyList<JobRun> runs;
        try
        {
            (runs, _) = await readRuns(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        if (QuietJobs.StillRunning(runs, own) is not { } earlier)
            return null;
        string stopped = QuietJobs.Stopped(earlier);
        if (QuietJobs.Overstayed(earlier, now()))
            await stuck($"{QuietJobs.Stuck}\n{stopped}", cancellationToken).ConfigureAwait(false);
        return stopped;
    }
}
