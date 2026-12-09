using System;
using System.Collections.Generic;
using System.Linq;
using maas.Data;
using maas.Diagnostics;

namespace maas;

public sealed class LogRow
{
    private readonly LogEntry _entry;

    // The older rows this one absorbed, newest first. Kept as entries so expanding builds fresh rows and a
    // collapsed line can be opened and closed any number of times without accumulating state.
    private readonly List<LogEntry> _collapsed = [];

    private LogRow(LogEntry entry)
    {
        _entry = entry;
        Timestamp = entry.Timestamp;
        Type = entry.Type;
        Source = entry.Source;
        Level = entry.Level;
        Message = entry.Message;
        Activity = entry.Activity;
        Outcome = entry.Outcome;
        LogId = entry.LogId;
        Detail = entry.Detail;
        OldestTimestamp = entry.Timestamp;
        RepeatCount = 1;
    }

    // The newest instant this row stands for. Rows arrive newest first, so the row is created from
    // the newest of the group and only ever absorbs older ones.
    public DateTimeOffset Timestamp { get; }

    // Milliseconds are dropped because nothing in this tab is read at that resolution; a collapsed row
    // shows both ends of its window in this full format.
    private const string StampFormat = "yyyy-MM-dd HH:mm:ss";

    public string DisplayTimestamp => DisplayClock.Format(Timestamp, StampFormat);

    // Carried on the row as well as in the filter, because a copied line is read away from the control that filtered it.
    public string Type { get; }

    // The computer, phone or service that wrote the line; empty on rows from before Logs carried it.
    public string Source { get; }

    public string Level { get; }
    public string Message { get; }

    // A run ('extraction') or one of the things a run did ('read-transcript', 'node', 'edge', 'discarded'), so a run's rows can be told apart.
    public string Activity { get; }

    // Never a boolean: a newly asserted node and a reinforced one are different findings and must be separable without parsing the sentence.
    public string Outcome { get; }

    public string LogId { get; }

    // The row's per-Type payload as the table holds it. Raw here; formatted by LogDetail where it is shown.
    public string Detail { get; }

    public bool HasDetail => !LogDetail.IsEmpty(Detail);

    public string DetailText => LogDetail.Format(Detail);

    // A collapsed row is a claim about N rows and expanding is how it is checked; a row that stands
    // only for itself never expands.
    public bool IsExpanded { get; private set; }

    public bool CanExpand => RepeatCount > 1;

    // Detail is opened per row rather than for the tab, because most rows carry none and a tab-wide
    // toggle would push the rows that do matter off the screen behind the rows that do not.
    public bool IsDetailOpen { get; private set; }

    public bool ShowsDetail => IsDetailOpen && HasDetail;

    // The message is one line until its row is opened, so a long message never stands a word to a line in a narrow column.
    public bool ShowsWholeMessage => IsDetailOpen;

    public bool ShowsMessageLine => !IsDetailOpen;

    // One click. A collapsed line answers it by showing its rows; any other row answers it by showing
    // its Detail. Clicking again puts back what was there, which is why nothing here is one-way.
    public void ToggleOpen()
    {
        if (CanExpand)
            IsExpanded = !IsExpanded;
        else
            IsDetailOpen = !IsDetailOpen;
    }

    // Every row this line stands for, newest first, each as a row of its own. A row that stands only
    // for itself returns itself, so a caller never has to ask which kind it is holding.
    public IReadOnlyList<LogRow> Instances
    {
        get
        {
            if (RepeatCount <= 1)
                return [this];

            var rows = new List<LogRow> { new(_entry) };
            rows.AddRange(_collapsed.Select(entry => new LogRow(entry)));
            return rows;
        }
    }

    // The run id is the LogId up to the first pipe, and the presence of a pipe is what makes a row a detail.
    // That needs no list of Activity values, so a new pipeline that follows the LogId convention groups correctly without this file changing.
    public string RunId
    {
        get
        {
            int pipe = LogId.IndexOf('|');
            return pipe < 0 ? LogId : LogId[..pipe];
        }
    }

    // Consecutive identical rows collapse into one line with a count and a time range, because hiding them would make the tab lie by omission.
    // Only consecutive rows collapse, and identity is Type + Level + Message, with Timestamp and LogId excluded.
    public int RepeatCount { get; private set; }

    public DateTimeOffset OldestTimestamp { get; private set; }

    // Detail rows sit under their run row, indented with leading space in the message so a copied block keeps its shape.
    // Derived from the LogId, so the row cannot disagree with the data.
    public bool IsDetail => LogId.Contains('|');

    // A boolean rather than a brush, because this file is linked into eve-tests, which targets plain net8.0 and cannot see WinUI.
    // Set by the rebuild, since a row cannot know its own position in the rendered list.
    public bool IsAlternate { get; set; }

    // True inside an open group, so the tab can box what a count counted; set by Flatten because membership is a
    // fact about the rendered list. A boolean for the same reason as IsAlternate.
    public bool IsGroupMember { get; set; }

    // A collapsed row gains a suffix rather than a rewrite, so the sentence the pipeline wrote is still the sentence on screen.
    public string DisplayMessage
    {
        get
        {
            string body = IsDetail ? "    " + Message : Message;

            if (RepeatCount <= 1)
                return body;

            // The count only, because the window is already in the timestamp column beside this.
            return $"{body}   [x{RepeatCount}]";
        }
    }

    // Shows the range when collapsed, so a single instant beside a count of ninety does not suggest ninety things happened at once.
    public string DisplayTimestampRange
    {
        get
        {
            if (RepeatCount <= 1)
                return DisplayTimestamp;

            string from = DisplayClock.Format(OldestTimestamp, StampFormat);
            string to = DisplayClock.Format(Timestamp, StampFormat);
            return TimestampRange(from, to);
        }
    }

    // A range within one day says the day and the zone once, "2026-12-06 14:20:49–14:27:55 CST"; one across days says both ends whole.
    public static string TimestampRange(string from, string to)
    {
        int fromZone = from.LastIndexOf(' ');
        int toDay = to.IndexOf(' ');
        bool sameDay = fromZone > 10 && toDay == 10 && string.Equals(from[..10], to[..10], StringComparison.Ordinal)
            && string.Equals(from[(fromZone + 1)..], to[(to.LastIndexOf(' ') + 1)..], StringComparison.Ordinal);
        return sameDay ? $"{from[..fromZone]}\u2013{to[(toDay + 1)..]}" : $"{from} to {to}";
    }

    // True when the two are the same sentence of the same type from the same source; Level is included so a failing idle pass does not vanish into the passing count.
    // Detail rows never collapse, because a count in place of a second node would understate what the run did.
    public bool CanAbsorb(LogRow other) =>
        !IsDetail
        && !other.IsDetail
        && string.Equals(Type, other.Type, StringComparison.Ordinal)
        && string.Equals(Source, other.Source, StringComparison.Ordinal)
        && string.Equals(Level, other.Level, StringComparison.Ordinal)
        && string.Equals(Message, other.Message, StringComparison.Ordinal);

    // The absorbed row is always the OLDER one, because rows are collapsed in display order and
    // display order is newest first. The window therefore only ever extends backwards.
    public void Absorb(LogRow older)
    {
        RepeatCount += older.RepeatCount;
        _collapsed.Add(older._entry);
        _collapsed.AddRange(older._collapsed);

        if (older.OldestTimestamp < OldestTimestamp)
            OldestTimestamp = older.OldestTimestamp;
    }

    public static LogRow From(LogEntry entry) => new(entry);

    // Restores the order a run happened in (read, nodes, edges, then what was discarded), since a run's detail rows share one instant.
    // An unknown activity sorts after the known ones and the sort is stable, so a new pipeline lands in a consistent place.
    public static int ActivityRank(string activity) => activity switch
    {
        "read-transcript" => 0,
        "node" => 1,
        "edge" => 2,
        "discarded" => 3,
        _ => 4
    };

    // Tab separated form used by the Copy command: timestamp, type, source, level, message. The COLLAPSED
    // forms are used rather than the raw ones, so what lands on the clipboard is what was read.
    public string ToClipboardLine() => $"{DisplayTimestampRange}\t{Type}\t{Source}\t{Level}\t{DisplayMessage}";

    // The row and everything under it. Copy uses this rather than ToClipboardLine, because the Detail
    // is the half of the row that was not on screen and is therefore the half worth pasting somewhere.
    public string ToClipboardBlock()
    {
        string line = ToClipboardLine();
        return HasDetail ? line + "\n" + DetailText : line;
    }
}