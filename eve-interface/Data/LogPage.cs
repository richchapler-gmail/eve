using System;
using System.Collections.Generic;
using System.Linq;
using eve.Diagnostics;

namespace eve.Data;

// What the Logs tab holds, kept so a refresh reads only rows newer than Newest and "Load older" only rows older than Oldest.
// Pure, with no store and no screen, so the merge and the footer can be tested by calling them.
public sealed class LogPage
{
    // Newest first, the order every reader is promised and the order the tab draws.
    private readonly List<LogEntry> _entries = [];

    public IReadOnlyList<LogEntry> Entries => _entries;

    public int Count => _entries.Count;

    public bool IsEmpty => _entries.Count == 0;

    // The cursor a catch-up read starts from. Null while nothing has been read, which is what makes
    // the first read a whole page rather than a top-up.
    public DateTimeOffset? Newest => _entries.Count == 0 ? null : _entries[0].Timestamp;

    // The cursor "Load older" starts from.
    public DateTimeOffset? Oldest => _entries.Count == 0 ? null : _entries[^1].Timestamp;

    // Rows land in batches and from more than one writer, so one stamped before Newest can arrive after it was read;
    // a top-up looks back this far and the key check drops what is already held.
    public static readonly TimeSpan LateArrival = TimeSpan.FromMinutes(1);

    // The cursor a top-up reads from: Newest less LateArrival.
    public DateTimeOffset? TopUpCursor => Newest - LateArrival;

    // A top-up reads the look-back minute as well as what is new, so it takes more than a screenful or a busy minute would hide the new rows.
    public const int TopUpRowCount = 500;

    // A filter change throws the page away, because depth was measured against a different set of rows
    // and a cursor into the old set would skip the start of the new one.
    public void Reset() => _entries.Clear();

    // The whole set, replacing whatever was held. This is how the local buffer arrives: it is handed
    // over complete every time, so merging it would show every line twice.
    public void Replace(IEnumerable<LogEntry> entries)
    {
        _entries.Clear();
        _entries.AddRange(entries);
    }

    // Rows from a top-up, which go on top, a late row among them in its place by time. Returns how many were actually added.
    public int AddNewer(IReadOnlyList<LogEntry> entries) => Add(entries, atTop: true);

    // Rows older than Oldest, which go underneath.
    public int AddOlder(IReadOnlyList<LogEntry> entries) => Add(entries, atTop: false);

    // A top-up overlaps what is held by LateArrival, and the key check is what keeps the overlap from being drawn twice.
    private int Add(IReadOnlyList<LogEntry> entries, bool atTop)
    {
        var held = _entries.Select(Key).ToHashSet();

        var fresh = entries.Where(entry => held.Add(Key(entry))).ToList();

        if (fresh.Count == 0)
            return 0;

        if (atTop)
        {
            var merged = fresh.Concat(_entries).OrderByDescending(entry => entry.Timestamp).ToList();
            _entries.Clear();
            _entries.AddRange(merged);
        }
        else
            _entries.AddRange(fresh);

        return fresh.Count;
    }

    private static (DateTimeOffset, string) Key(LogEntry entry) => (entry.Timestamp, entry.LogId);

    // The newest row's time is here because on an unchanging tab it is the only way to tell "nothing has happened"
    // from "nothing is reaching me"; it is a fact, and the verdict is LogSinkHealth's.
    public string Describe()
    {
        if (_entries.Count == 0)
            return "no rows";

        string newest = Newest is { } latest
            ? $", newest {DisplayClock.Clock(latest)}"
            : string.Empty;

        string oldest = Oldest is { } timestamp
            ? $", oldest {DisplayClock.Clock(timestamp)}"
            : string.Empty;

        return $"{_entries.Count:N0} rows{newest}{oldest}";
    }
}
