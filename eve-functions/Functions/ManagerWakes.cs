using System;
using System.Collections.Generic;
using System.Linq;
using maas.Data;

namespace maas.Functions;

// One thing that happened which is a manager's to look at: when, and a line naming it.
public sealed record Happening(DateTimeOffset At, string What);

// What wakes a manager: a plain query for what happened after one moment and by another, answering At and What, oldest first, and how long it gathers.
// Nothing is waited for when Quiet is zero; else a look begins once nothing new has come for that long, or the oldest has waited Longest.
// decision-a-manager-is-a-row-and-one-loop-runs-them-all
public sealed record ManagerWake(Func<DateTimeOffset, DateTimeOffset, string> Query, TimeSpan Quiet)
{
    public static readonly TimeSpan Longest = TimeSpan.FromHours(1);

    public bool IsReady(IReadOnlyList<Happening> happened, DateTimeOffset now)
        => happened.Count > 0 && (now - happened.Max(each => each.At) >= Quiet || now - happened.Min(each => each.At) >= Longest);
}

public static class ManagerWakes
{
    // A row is dated a moment before it can be read, so what is newer than this is left for the next tick and never passed over.
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(1);
    public const int MostHappenings = 200;

    // Read from what triage_errors files and not from Logs' rows, so an error met a hundred times wakes once, and wakes again only when it comes back mended.
    public static ManagerWake NewErrors { get; } = new(NewErrorsQuery, TimeSpan.Zero);

    public static string NewErrorsQuery(DateTimeOffset after, DateTimeOffset until)
        => string.Join("\n",
            EveTables.QueueItems,
            $"| where Subject == {KustoText.Quote(ErrorTriage.Subject)}",
            "| project ItemId, SavedAt, SavedBy, Status, Title",
            "| order by ItemId asc, SavedAt asc",
            "| extend Before = iff(prev(ItemId) == ItemId, prev(Status), '')",
            $"| where SavedAt > {KustoText.Time(after)} and SavedAt <= {KustoText.Time(until)}",
            $"| where SavedBy == {KustoText.Quote(ErrorTriage.SavedBy)} and Status == 'Open' and Before != 'Open'",
            "| project At = SavedAt, What = strcat(ItemId, ': ', Title, iff(Before == '', ' (new)', strcat(' (back; it was ', Before, ')')))",
            $"| top {MostHappenings} by At asc");

    public static IReadOnlyList<Happening> Read(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => row.Time("At") is not null).Select(row => new Happening(row.Time("At")!.Value, row.Text("What") ?? "")).ToList();
}
