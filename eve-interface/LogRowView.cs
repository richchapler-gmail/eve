using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using maas.Diagnostics;

namespace maas;

// What the Logs tab draws and what Copy writes, decided here without a window so a test can make both decisions.
public static class LogRowView
{
    // The rows the tab draws from a read: newest run first and within a run in the order it did things, narrowed by
    // the selectors, with consecutive repeats collapsed into one. Copy calls it too, so a paste and the screen cannot disagree on order.
    public static List<LogRow> CollapseRepeats(IReadOnlyList<LogEntry> entries, string? typeFilter, string? levelFilter, TextFilter? search = null)
    {
        var rows = new List<LogRow>();
        LogRow? previous = null;

        // The timestamp alone is not enough, because the pipeline writes a run's detail rows on one instant, so the
        // tie-break is a stable sort and tied rows keep the order the query gave them.
        foreach (var entry in entries.OrderByDescending(entry => entry.Timestamp).ThenBy(entry => LogRow.ActivityRank(entry.Activity)))
        {
            if (!Admits(entry, typeFilter, levelFilter) || !Matches(entry, search))
                continue;

            LogRow row = LogRow.From(entry);

            if (previous != null && previous.CanAbsorb(row))
            {
                previous.Absorb(row);
                continue;
            }

            rows.Add(row);
            previous = row;
        }

        return rows;
    }

    // The local buffer is filtered here because it cannot be filtered in KQL, so the selectors mean the same on the fallback. Search reads what a row
    // says and what it carries, so a TurnId or an error's text finds its rows.
    public static bool Matches(LogEntry entry, TextFilter? search)
        => (search ?? TextFilter.None).MatchesAny(new[] { entry.Message, entry.Activity, entry.Outcome, entry.TurnId, entry.Detail, entry.Source });

    private static bool Admits(LogEntry entry, string? typeFilter, string? levelFilter)
        => (maas.Data.LogQuery.Choices(typeFilter) is not { Count: > 0 } types || types.Contains(entry.Type, StringComparer.Ordinal))
            && (maas.Data.LogQuery.Choices(levelFilter) is not { Count: > 0 } levels || levels.Contains(entry.Level, StringComparer.OrdinalIgnoreCase));

    // What Copy writes: the rows the tab holds, at once, with no second read. Oldest first, a run's rows on one instant in the order it did them, so
    // a pasted block reads top to bottom; the screen stays newest first. Copy's ceiling, so a range of Everything on a busy table cannot hold the app
    // on one read; fifty full pages.
    public const int CopyRowLimit = 50_000;

    // Every row a paged read holds, newest first, walking older by the oldest Timestamp read until a page comes back short.
    public static async Task<IReadOnlyList<LogEntry>> ReadAllAsync(
        Func<DateTimeOffset?, Task<IReadOnlyList<LogEntry>>> readOlderThan,
        int pageSize,
        int limit = CopyRowLimit)
    {
        var rows = new List<LogEntry>();
        DateTimeOffset? before = null;

        while (rows.Count < limit)
        {
            var page = await readOlderThan(before);
            rows.AddRange(page);

            if (page.Count < pageSize)
                break;

            before = page.Min(entry => entry.Timestamp);
        }

        return rows.Count > limit ? rows.GetRange(0, limit) : rows;
    }

    public static async Task<(string Text, int Count)> CopyAsync(Func<Task<IReadOnlyList<LogEntry>>> read, string? typeFilter, string? levelFilter, TextFilter? search = null)
    {
        var entries = (await read())
            .Where(entry => Admits(entry, typeFilter, levelFilter) && Matches(entry, search))
            .OrderBy(entry => entry.Timestamp)
            .ThenBy(entry => LogRow.ActivityRank(entry.Activity))
            .ToArray();

        var builder = new StringBuilder();
        foreach (var entry in entries)
            builder.Append(LogRow.From(entry).ToClipboardBlock()).Append('\n');
        return (builder.ToString(), entries.Length);
    }

    // An open collapsed line is followed by every row it counts, its own newest row included, so "[x22]" opens
    // onto twenty-two rows. Detail is drawn inside its row, not as a row.
    public static IReadOnlyList<LogRow> Flatten(IEnumerable<LogRow> rows)
    {
        var flattened = new List<LogRow>();

        foreach (var row in rows)
        {
            flattened.Add(row);

            if (!row.IsExpanded)
                continue;

            foreach (var instance in row.Instances)
            {
                instance.IsGroupMember = true;
                flattened.Add(instance);
            }
        }

        return flattened;
    }

    // Every row handed in, uncollapsed, each with its detail, independent of what is open on screen, so a paste
    // never silently drops what a collapsed line counted.
    public static string ToClipboard(IEnumerable<LogRow> rows)
    {
        var builder = new StringBuilder();

        foreach (var row in rows)
        {
            foreach (var instance in row.Instances)
                builder.Append(instance.ToClipboardBlock()).Append('\n');
        }

        return builder.ToString();
    }

    // How many lines ToClipboard will write, so the confirmation can say a number that matches the paste.
    public static int UncollapsedCount(IEnumerable<LogRow> rows)
    {
        int count = 0;

        foreach (var row in rows)
            count += row.Instances.Count;

        return count;
    }
}
