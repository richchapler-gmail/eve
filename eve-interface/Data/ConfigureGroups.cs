using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// A bar of groups rather than more columns, because a group costs one entry here where a column runs below the fold.
// Groups follow their use in a turn and in its settings, not alphabetic order.
public static class ConfigureGroups
{
    // The Id is what each bar button's Tag carries, so changing a display label does not rewire anything.
    public const string Overview = "overview";
    public const string Models = "models";
    public const string Channels = "channels";
    public const string Data = "data";

    // Purpose is what the Overview pane says about the group: why it exists and what changing it changes.
    public sealed record Group(string Id, string Label, string Purpose);

    public static readonly IReadOnlyList<Group> All =
    [
        new(Overview, "Overview", "Every group on this tab, why it exists and what it changes."),
        new(Models, "Models", "Which model writes the app's answers and which grades benchmark answers, side by side, and what each catalog model costs per million tokens. A changed price reaches the Rates table at the next Deploy All, so past calls keep the price they ran at."),
        new(Channels, "Channels", "How the app answers. Shared: where the person talking is, so \"tonight\" means their evening. App: whether it thinks, and the clock the desktop draws, each on the next turn."),
        new(Data, "Purge", "The purge that empties what turns have recorded, for everyone or for the users chosen, with how many rows each kind would lose, so MaaS starts over; it cannot be undone.")
    ];

    // The groups the Overview pane lists, which is every group but itself.
    public static IReadOnlyList<Group> Listed { get; } = All.Where(group => group.Id != Overview).ToArray();

    // Where Configure opens every time the tab is chosen: the Overview, so the tab never lands on a group like Data that changes things.
    public const string Default = Overview;

    public static bool IsKnown(string? id)
        => id is not null && All.Any(group => string.Equals(group.Id, id, StringComparison.Ordinal));

    // A stored id that no longer names a group falls back rather than opening Configure on nothing.
    public static string Opening(string? lastOpened)
        => IsKnown(lastOpened) ? lastOpened! : Default;

    public static Group For(string? id)
        => All.First(group => string.Equals(group.Id, Opening(id), StringComparison.Ordinal));
}
