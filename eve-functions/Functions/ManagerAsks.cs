using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using maas.Data;

namespace maas.Functions;

// One reading a manager was asked for on a queue item: the pull request, the size of model, or its family, where one was named, and which such ask on the item it is.
public sealed record ManagerAsk(string ItemId, int Pull, string Family, int Number, string Words, DateTimeOffset AskedAt)
{
    // Names the reading in storage and on its Costs rows, so letters, digits and hyphens alone.
    public string Id => string.Create(CultureInfo.InvariantCulture, $"{ItemId}-{Pull}-{(Family.Length == 0 ? "chosen" : Family.ToLowerInvariant())}-{Number}");
}

// How a manager whose job runs from the factory's clock is asked and how it answers, a line of an item's comment each, so who waits is found by a plain
// query and no model: "Ask Security Manager: read #744", or "Ask Security Manager with Large: read #744" for another size's reading of the same change.
public static class ManagerAsks
{
    public const string SecurityManager = "Security Manager";
    public const string AskOpening = "Ask " + SecurityManager;

    private static readonly Regex Asked = new($@"^{AskOpening}(?: with (?<family>[A-Za-z]+))?: read #(?<pull>[1-9][0-9]{{0,6}})\b(?<words>[^\r\n]*)", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex Answered = new($@"^{SecurityManager}(?: with (?<family>[A-Za-z]+))? answers #(?<pull>[1-9][0-9]{{0,6}})\b", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex ReadAt = new($@"\A{SecurityManager}(?: with (?<family>[A-Za-z]+))? answers #(?<pull>[1-9][0-9]{{0,6}}): (?<verdict>[a-z ]+)\. Read at (?<commit>[0-9a-f]{{40}})\.", RegexOptions.CultureInvariant);
    private static readonly Regex Finding = new(@"^  [1-9]\. \(", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    private static readonly Regex LeftUnread = new("^  Not read: ", RegexOptions.Multiline | RegexOptions.CultureInvariant);
    // Whatever parts the words, bold marks or a dash, a run reading them takes them for a yes, so only letters and digits keep them apart.
    private static readonly Regex ApprovalWords = new(@"(?<![^\W_])(approved|sniffed)[\W_]+by(?![^\W_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // The open items whose comment holds an ask at all, so an empty check reads no other item's words.
    public static string Query()
        => QueueTable.LatestQuery(null, null, null) + $" | where Status !in ('Done', 'Dropped') and Comment contains {KustoText.Quote(AskOpening)}";

    // The asks of one item no answer below them settles, oldest first; the item's own last save stands for when each was asked until its history is read.
    public static IReadOnlyList<ManagerAsk> Waiting(QueueItem item)
    {
        var answers = Answered.Matches(item.Comment).ToList();
        var seen = new Dictionary<(int, string), int>();
        var waiting = new List<ManagerAsk>();
        foreach (Match ask in Asked.Matches(item.Comment))
        {
            int pull = int.Parse(ask.Groups["pull"].Value, CultureInfo.InvariantCulture);
            string family = ask.Groups["family"].Value;
            var key = (pull, family.ToLowerInvariant());
            int number = seen[key] = seen.GetValueOrDefault(key) + 1;
            if (!answers.Any(answer => answer.Index > ask.Index && int.Parse(answer.Groups["pull"].Value, CultureInfo.InvariantCulture) == pull
                    && string.Equals(answer.Groups["family"].Value, family, StringComparison.OrdinalIgnoreCase)))
                waiting.Add(new ManagerAsk(item.ItemId, pull, family, number, ask.Groups["words"].Value.Trim(), item.SavedAt));
        }
        return waiting;
    }

    // When the ask first stood on the item, from its history, so the wait told is the asker's and not the clock's.
    public static DateTimeOffset FirstAsked(ManagerAsk ask, IReadOnlyList<QueueItem> history)
        => history.OrderBy(row => row.SavedAt).FirstOrDefault(row => Asked.Matches(row.Comment).Count(match =>
                match.Groups["pull"].Value == ask.Pull.ToString(CultureInfo.InvariantCulture) && string.Equals(match.Groups["family"].Value, ask.Family, StringComparison.OrdinalIgnoreCase)) >= ask.Number)?.SavedAt
            ?? ask.AskedAt;

    public static string AnswerOpening(ManagerAsk ask) => $"{SecurityManager}{(ask.Family.Length == 0 ? "" : $" with {ask.Family}")} answers #{ask.Pull.ToString(CultureInfo.InvariantCulture)}";

    // Every row of each item that holds an answer on one pull request, wherever it was asked, so what a row added is told from what stood on it.
    public static string ReadingsQuery(int pull)
        => $"let Answered = {EveTables.QueueItems} | where SavedBy == {KustoText.Quote(SecurityManager)} and Comment contains {KustoText.Quote($"answers #{pull.ToString(CultureInfo.InvariantCulture)}:")} | distinct ItemId;\n"
            + $"{EveTables.QueueItems} | where ItemId in (Answered) | project ItemId, SavedAt, SavedBy, Comment | order by ItemId asc, SavedAt asc";

    // Why a call from outside is not saved, or null: only the clock saves a reading, so nobody may write as one of eve's own by naming it in the body, nor may
    // the Security Manager's own sign-in write one by hand.
    public static string? OutsideRefusal(JsonObject body, IEnumerable<JsonObject> changes)
    {
        string by = NameAskingUser.SavedBy(body);
        if (AgentAccess.Asking(body) is null)
            return by != QueueTable.Eve && QueueTable.IsEves(by) ? $"Not saved: {by} is one of eve's own and writes only through its own sign-in." : null;
        return by == SecurityManager && changes.Prepend(body).SelectMany(each => new[] { each["comment"], each["addComment"] }).Any(note => Answered.IsMatch(note?.ToString() ?? ""))
                ? "Not saved: a reading's answer is written only by the clock that made it. Ask for one with \"" + AskOpening + ": read #\" and the number." : null;
    }

    // Why this commit's reading is not clean, or nothing when it is: a plain yes, from the model the owner chose, with nothing found by any reading of that commit
    // and nothing left unread by the newest. decision-the-owner-says-yes-to-a-kind-once
    public static string NotClean(IReadOnlyList<QueueItem> rows, int pull, string commit)
    {
        // Only the last note, on a row that added one, is its saver's own; what stood there already may be anybody's.
        var readings = rows.GroupBy(row => row.ItemId).SelectMany(item => item.OrderBy(row => row.SavedAt).Aggregate((Stood: "", Added: new List<QueueItem>()), (so, row) =>
            {
                if (row.SavedBy == SecurityManager && LastNote(row) != so.Stood)
                    so.Added.Add(row with { Comment = LastNote(row) });
                return (LastNote(row), so.Added);
            }).Added).OrderBy(row => row.SavedAt).Select(row => row.Comment)
            .Select(note => (Note: note, Opening: ReadAt.Match(note)))
            .Where(each => each.Opening.Success && each.Opening.Groups["pull"].Value == pull.ToString(CultureInfo.InvariantCulture) && each.Opening.Groups["commit"].Value == commit).ToList();
        if (readings.Any(each => each.Opening.Groups["verdict"].Value != "yes" || Finding.IsMatch(each.Note)))
            return "the security reading found something in it";
        return readings.LastOrDefault(each => !each.Opening.Groups["family"].Success) is not { Note: not null } newest ? "no security reading was made of its newest version"
            : LeftUnread.IsMatch(newest.Note) ? "the security reading left part of it unread" : "";
    }

    private static string LastNote(QueueItem row) => row.Comment.Split("\n\n")[^1];

    // What a model wrote, as it may stand on the queue: each line set in, so none reads as an ask or an answer, and no words of approval, which are
    // never a model's to write.
    public static string Quoted(string? written)
        => string.Join("\n", ApprovalWords.Replace(written ?? string.Empty, "[an approval is not mine to write]").Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).Select(line => "  " + line));
}
