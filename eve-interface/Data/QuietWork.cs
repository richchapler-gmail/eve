using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Data;

// Private, run by run_waiting_jobs on the five-minute clock: release_quiet_work takes a run's name off an item once it has gone quiet, so a run that was
// stopped never holds one from the next, whatever woke it. No model. decision-a-quiet-run-loses-its-items
public static class QuietWork
{
    public const string FunctionName = "release_quiet_work";
    public const string LeftOff = "Left off";

    // A run writes at least every ten minutes, so three of those in a row missed is a run that is gone.
    public static readonly TimeSpan MayBeQuiet = TimeSpan.FromMinutes(30);

    private static readonly Regex Change = new(@"#\d+\b", RegexOptions.CultureInvariant);

    // Every row saved lately and every line a run sent to Logs, since a run says its steps there or on its own job's item and not on the one it is building.
    public static string LatelyQuery()
    {
        string since = $"ago({(int)MayBeQuiet.TotalMinutes}m)";
        return $"union ({EveTables.QueueItems} | where SavedAt > {since} | project ItemId, SavedAt, Comment, Progress), "
            + $"({EveTables.Logs} | where Timestamp > {since} and Type == {KustoText.Quote(LogTypes.Run)} | project ItemId = LogId, SavedAt = Timestamp, Comment = Message, Progress = '')";
    }

    // The items under way that nobody has written on, or named by id or by change in a note's last words, within that time.
    public static IReadOnlyList<QueueItem> Find(IReadOnlyList<QueueItem> latest, IReadOnlyList<QueueItem> lately, DateTimeOffset now)
    {
        var said = lately.Where(row => now - row.SavedAt < MayBeQuiet).Select(row => $"{Newest(row.Comment)}\n{row.Progress}").ToList();
        return latest.Where(item => !QueueTable.IsSettled(item.Status) && item.Recurrence.Length == 0 && QueueTable.IsEves(item.Owner) && QueueTable.IsInFlight(item.Progress)
                && now - item.SavedAt >= MayBeQuiet && !said.Any(words => Names(words, item)))
            .ToList();
    }

    // What is saved for one: its Progress no longer says anybody is at work, and names the change it got as far as, which is where the next run starts.
    public static JsonObject Release(QueueItem item, string since)
    {
        ArgumentNullException.ThrowIfNull(item);
        string got = Change.Match(item.Progress).Value;
        return new JsonObject
        {
            ["itemId"] = item.ItemId,
            ["progress"] = got.Length > 0 ? $"{LeftOff} at {got}" : LeftOff,
            ["readAt"] = QueueTable.Moment(item.SavedAt),
            ["addComment"] = $"eve, by the clock: nobody working on this has written since {since}, when it read \"{item.Progress}\", so it is free to take. "
                + (got.Length > 0 ? $"It got as far as {got}; go on from there." : "Go on from whatever was pushed for it."),
        };
    }

    // A comment grows beneath itself, so only its last paragraph is new.
    private static string Newest(string comment) => Regex.Split(comment.Trim(), @"\r?\n[ \t]*\r?\n")[^1];

    private static bool Names(string words, QueueItem item)
        => words.Contains(item.ItemId, StringComparison.Ordinal) || (Change.Match(item.Progress) is { Success: true } change && Regex.IsMatch(words, $@"{change.Value}\b"));
}
