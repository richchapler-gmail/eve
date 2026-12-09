using System;
using System.Collections.Generic;
using System.Linq;


namespace maas.Deploy;

// Where one row stands in the Deploy or Confirm run in progress.
public enum DeployRunRowPhase
{
    Queued,
    Running,
    Confirmed,

    // Ran to the end without a Confirmed verdict: deployed and not yet proven, skipped, or waiting on a person.
    NotConfirmed,

    Failed,
    NotAttempted
}

// The rows of the run in progress and where each stands, so the Deploy header can count them while the run goes on.
public sealed class DeployRunTally
{
    private readonly object _gate = new();
    private readonly Dictionary<string, DeployRunRowPhase> _phases = new(StringComparer.Ordinal);

    // Every row the run was given starts queued; rows not given are never counted.
    public void Begin(IEnumerable<string> stepIds)
    {
        lock (_gate)
        {
            _phases.Clear();
            foreach (string stepId in stepIds)
                _phases[stepId] = DeployRunRowPhase.Queued;
        }
    }

    public void Set(string stepId, DeployRunRowPhase phase)
    {
        lock (_gate)
        {
            if (_phases.ContainsKey(stepId))
                _phases[stepId] = phase;
        }
    }

    public DeployRunProgress Count(TimeSpan elapsed)
    {
        lock (_gate)
            return DeployRunProgress.Of(_phases.Values, elapsed);
    }
}

// A count of the run's rows by phase, and the header's words for it while it runs and once it has finished.
public sealed record DeployRunProgress(
    int Total,
    int Running,
    int Confirmed,
    int NotConfirmed,
    int Failed,
    int NotAttempted,
    TimeSpan Elapsed)
{
    public int Done => Confirmed + NotConfirmed + Failed + NotAttempted;

    public static DeployRunProgress Of(IEnumerable<DeployRunRowPhase> phases, TimeSpan elapsed)
    {
        var all = phases.ToArray();
        int Counted(DeployRunRowPhase phase) => all.Count(each => each == phase);

        return new DeployRunProgress(
            all.Length,
            Counted(DeployRunRowPhase.Running),
            Counted(DeployRunRowPhase.Confirmed),
            Counted(DeployRunRowPhase.NotConfirmed),
            Counted(DeployRunRowPhase.Failed),
            Counted(DeployRunRowPhase.NotAttempted),
            elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed);
    }

    // A finished row is Confirmed only on a Confirmed verdict, because a step that ran is not evidence the resource is there.
    public static DeployRunRowPhase Finished(bool failed, DeployStepState state)
        => failed
            ? DeployRunRowPhase.Failed
            : state == DeployStepState.Confirmed ? DeployRunRowPhase.Confirmed : DeployRunRowPhase.NotConfirmed;

    // The header while the run goes on, as "Deploying 23 of 61: 1 failed, elapsed 2:41s", short enough to share the status bar: what is running is on
    // the page, so only trouble is said beside the count.
    public string RunningLine(string operation)
    {
        var parts = new List<string>();
        if (Failed > 0)
            parts.Add($"{Failed} failed");
        if (NotAttempted > 0)
            parts.Add($"{NotAttempted} not attempted");

        parts.Add($"elapsed {ElapsedClock(Elapsed)}s");
        return $"{operation} {Done} of {Total}: {string.Join(", ", parts)}";
    }

    // The header once the run has ended, as "Deploy All finished 14:31:12 CDT: 60 confirmed, 1 failed"; it stays until the next read.
    public string FinishedLine(string run, string finishedAt, bool cancelled)
    {
        var parts = new List<string> { $"{Confirmed} confirmed" };
        if (NotConfirmed > 0)
            parts.Add($"{NotConfirmed} not confirmed");
        if (Failed > 0)
            parts.Add($"{Failed} failed");
        if (NotAttempted > 0)
            parts.Add($"{NotAttempted} not attempted");

        int unfinished = Total - Done;
        if (unfinished > 0)
            parts.Add($"{unfinished} unfinished");

        return $"{run} {(cancelled ? "cancelled" : "finished")} {finishedAt}: {string.Join(", ", parts)}";
    }

    // Minutes and seconds, with hours in front once there are any.
    public static string ElapsedClock(TimeSpan elapsed)
        => elapsed.TotalHours >= 1
            ? $"{(int)elapsed.TotalHours}:{elapsed.Minutes:00}:{elapsed.Seconds:00}"
            : $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
}
