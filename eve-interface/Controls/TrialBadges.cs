using System.Collections.Generic;
using System.Linq;
using maas.Data;

namespace maas.Controls;

// A trial's status as the one badge shows it, and a run's badge read from its trials by the rule every parent badge follows.
// Not in Data, because every file there is also compiled into eve-functions, which has no badges.
public static class TrialBadges
{
    public static BadgeState State(string? status)
        => status switch
        {
            TrialStatuses.Queued or TrialStatuses.Resumed => BadgeState.Pending,
            TrialStatuses.Running => BadgeState.Running,
            TrialStatuses.Succeeded => BadgeState.Confirmed,
            TrialStatuses.Failed => BadgeState.Error,
            TrialStatuses.StoppedCap => BadgeState.Divergent,
            // Pending, not "not run": a trial with no run yet is waiting to be run, never ruled out.
            _ => BadgeState.Unconfirmed
        };

    // The Trials page's own words for the shared states, so a trial reads SUCCEEDED where a deploy step reads CONFIRMED.
    public static string Word(BadgeState state)
        => state switch
        {
            BadgeState.Pending => "QUEUED",
            BadgeState.Running => "RUNNING",
            BadgeState.Confirmed => "SUCCEEDED",
            BadgeState.Error => "FAILED",
            BadgeState.Divergent => "STOPPED: CAP",
            _ => "PENDING"
        };

    // An unfinished run counts each memory whose trial has not started yet as waiting, since its row is written only when its turn comes.
    public static BadgeState Run(string runStatus, IEnumerable<string> trialStatuses, int memoriesNotYetStarted)
        => BadgeRollup.Parent(States(runStatus, trialStatuses, memoriesNotYetStarted));

    // A parent's words: its children's states with their counts when they differ, "SUCCEEDED: 1 · RUNNING: 1", else the one word they share. Every
    // level reads its badge from the level below, a run from its trials and a pass from its own.
    public static string RunText(string runStatus, IEnumerable<string> trialStatuses, int memoriesNotYetStarted)
        => ParentText(States(runStatus, trialStatuses, memoriesNotYetStarted));

    public static string ParentText(IReadOnlyList<BadgeState> states)
    {
        var counts = BadgeRollup.Counts(states);
        return counts.Count > 1
            ? BadgeRollup.CountsText(counts.Select(item => (Word(item.State), item.Count)))
            : Word(BadgeRollup.Parent(states));
    }

    private static List<BadgeState> States(string runStatus, IEnumerable<string> trialStatuses, int memoriesNotYetStarted)
    {
        var states = trialStatuses.Select(State).ToList();
        if (!TrialStatuses.IsFinished(runStatus))
            states.AddRange(Enumerable.Repeat(BadgeState.Pending, memoriesNotYetStarted));
        return states;
    }
}
