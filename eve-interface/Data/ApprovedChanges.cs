using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// A pull request the owner said yes to by his own press, and when it was asked for: what GitHub had built by then is what he said yes to.
public sealed record ApprovedChange(int Pull, DateTimeOffset AskedAt, DateTimeOffset PressedAt, string ItemId);

// The presses on Approve that name a pull request, and the yeses taken from what he already said, read from the queue by whoever puts them live. Only the press
// and the clock's reading write such a row, and only the words he was shown name the pull request. decision-a-press-puts-its-pull-request-in-line
public static class ApprovedChanges
{
    // A press this old was put in line long ago, or cannot be.
    public static readonly TimeSpan Kept = TimeSpan.FromDays(1);
    // The clock ticks every five minutes and can run late, so a press is seen by two or three ticks and never by none.
    public static readonly TimeSpan JustPressed = TimeSpan.FromMinutes(12);

    private static readonly Regex GoesLive = new(@"\bpull request #?([1-9][0-9]{0,5}) goes live\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // The pull requests some words say go live, each once.
    public static IReadOnlyList<int> Named(string words) => GoesLive.Matches(words).Select(found => int.Parse(found.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().ToList();

    public static string Query(TimeSpan since)
        => $"let Pressed = {EveTables.QueueItems} | where SavedAt > ago({(int)since.TotalMinutes}m) and (Comment startswith {KustoText.Quote(QueueTable.PressedYesPrefix)} or Comment startswith {KustoText.Quote(QueueTable.FromWordsPrefix)}) | distinct ItemId;\n"
            + $"{EveTables.QueueItems} | where ItemId in (Pressed) | order by ItemId asc, SavedAt asc | project {QueueTable.Columns}";

    public static IReadOnlyList<ApprovedChange> Read(IReadOnlyList<KustoRow> rows)
        => QueueTable.Read(rows).GroupBy(row => row.ItemId).SelectMany(item =>
        {
            var history = item.OrderBy(row => row.SavedAt).ToList();
            int pressed = history.FindLastIndex(row => QueueTable.IsPressedYes(row) || ApprovedFromWords.Is(row));
            // A question is there before it can be pressed, so a press with nothing before it is no press.
            return pressed < 1 ? [] : Named(QueueTable.Words(history[pressed]))
                .Select(pull => new ApprovedChange(pull, history[pressed - 1].SavedAt, history[pressed].SavedAt, item.Key));
        }).GroupBy(change => change.Pull).Select(same => same.MaxBy(change => change.PressedAt)!).OrderBy(change => change.PressedAt).ToList();
}
