using System.Collections.Generic;
using System.Linq;

namespace maas.Controls;

// How a parent's badge is read from its own state and its children's, one set of rules for every page that badges a parent: Deploy's collapsed rows, a trial run, an evaluation.
// Trouble first, because a parent is often the only place trouble beneath it shows; then work in flight, then waiting; settled children leave the parent its own state.
public static class BadgeRollup
{
    public static BadgeState Parent(BadgeState own, IEnumerable<BadgeState> children)
        => Read(own, children).State;

    // A parent with no state of its own, such as a run, reads as its first child would with the rest beneath it.
    public static BadgeState Parent(IReadOnlyList<BadgeState> children)
        => children.Count == 0 ? BadgeState.Unconfirmed : Parent(children[0], children.Skip(1));

    // The parent's state and how many rows, itself included, put it there; 0 when nothing is busy and it keeps its own.
    // Part done and part waiting is running, because the work is under way between steps; its count is the rows still waiting.
    public static (BadgeState State, int Count) Read(BadgeState own, IEnumerable<BadgeState> children)
    {
        var rows = children.Prepend(own).ToArray();
        BadgeState busiest = rows.MaxBy(Rank);
        if (Rank(busiest) == 0)
            return (own, 0);
        if (busiest == BadgeState.Pending && rows.Contains(BadgeState.Confirmed))
            return (BadgeState.Running, rows.Count(state => state == BadgeState.Pending));
        return (busiest, rows.Count(state => state == busiest));
    }

    public static int Rank(BadgeState state)
        => state switch
        {
            _ when NeedsAttention(state) => 4,
            BadgeState.Running => 3,
            BadgeState.Confirming => 2,
            BadgeState.Pending => 1,
            _ => 0
        };

    // A verdict other than confirmed: the badges that ask a person to look.
    public static bool NeedsAttention(BadgeState badge)
        => badge is BadgeState.NotProven or BadgeState.FailedToConfirm or BadgeState.Divergent or BadgeState.Error or BadgeState.ConfigurationPending;

    public static bool IsBusy(BadgeState state) => state is BadgeState.Running or BadgeState.Confirming;

    // Each state among the rows with its count, busiest first, the one order every page's badge counts read in.
    public static IReadOnlyList<(BadgeState State, int Count)> Counts(IEnumerable<BadgeState> rows)
        => rows
            .GroupBy(state => state)
            .OrderByDescending(group => Rank(group.Key))
            .ThenBy(group => group.Key)
            .Select(group => (group.Key, group.Count()))
            .ToArray();

    // "SUCCEEDED: 1 · RUNNING: 1": each state's word, a colon and its count, on every page, the state in capitals.
    public static string CountsText(IEnumerable<(string Label, int Count)> counts)
        => string.Join(" · ", counts.Select(item => $"{item.Label}: {item.Count}"));
}
