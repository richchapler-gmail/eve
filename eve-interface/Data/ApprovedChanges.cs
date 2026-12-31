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

    // The pull requests a question says go live where a press does not count them: in its title, or beneath the words he is shown.
    public static IReadOnlyList<int> Uncounted(QueueItem question) => Named($"{question.Title}\n{question.Description}").Except(Named(QueueTable.Words(question))).ToList();

    // Why a question that would lose his yes is not saved, or null. One worded before this rule still takes a note, and the press on it is what tells.
    public static string? Refusal(QueueItem question, QueueItem? latest)
        => question.Subject != QueueTable.ApprovalsSubject || QueueTable.IsSettled(question.Status)
            || (latest is not null && question.Subject == latest.Subject && question.Title == latest.Title && question.Description == latest.Description)
            || Uncounted(question) is not { Count: > 0 } lost ? null
            : $"Not saved: his Yes would not put {Each(lost)} live. Move \"pull request {lost[0]} goes live\" up into the words he is shown, above \"For the workers:\", or word it another way if this question is not about it.";

    // What Logs says of a Yes that puts nothing live for a pull request the question named, or null.
    public static string? Lost(QueueItem pressed)
        => pressed.Approved && Uncounted(pressed) is { Count: > 0 } lost
            ? $"The owner's Yes on {pressed.ItemId} does not put {Each(lost)} live, since the words he was shown do not say so; ask him again with the line among them." : null;

    private static string Each(IReadOnlyList<int> pulls) => string.Join(" or ", pulls.Select(pull => $"pull request {pull}"));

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
