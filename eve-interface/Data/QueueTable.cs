using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One queue item as one row of QueueItems: a definite thing, a task, an idea or a photo to review, with one id for life.
public sealed record QueueItem(string ItemId, DateTimeOffset SavedAt, string SavedBy, string Owner, string Subject, string Title, string Description,
    double Priority, string Status, string WaitingOn, string Recurrence, string ParentId = "", IReadOnlyList<string>? WaitsOn = null)
{
    public IReadOnlyList<string> WaitsOnIds => WaitsOn ?? [];

    // What was said with this change, a comment or an approval's reason, on this row alone and never carried to the next.
    public string Comment { get; init; } = "";

    // The day it is due, written yyyy-MM-dd, or empty when it has none; carried from row to row like every other field.
    public string Due { get; init; } = "";

    // A recurring item with no day due is a job something else runs, or an agent, so nobody takes it up; one with a day is work when that day comes.
    public bool IsStandingJob => Recurrence.Length > 0 && Due.Length == 0;

    // Where the item stands now, in a few words a run writes as it goes, "Building #420", carried from row to row so What's Next is current.
    public string Progress { get; init; } = "";

    // The owner's own place for it on the Queue page, set only by his drags, so arranging items to see them his way never changes Priority, the
    // build order eve's runs keep; null until he first moves it. decision-priority-is-the-build-order-position-is-the-owners
    public double? Position { get; init; }

    // Whether any row of the item's history carries the owner's approval, read from its comments rather than stored, so no column changes.
    public bool Approved { get; init; }
}

// get_queue_items' and set_queue_item's reading and writing of QueueItems: a change is a new row for the same item, never an update, so an
// item's whole history reads in order. decision-the-queue-is-a-table-of-items-each-kept-whole
public static class QueueTable
{
    public const string GetFunctionName = "get_queue_items";
    public const string SetFunctionName = "set_queue_item";

    // Blocked is Waiting that only the owner himself can end, a sign-in, a payment or his decision, so the Blockers tab asks nothing else of him.
    public static readonly string[] Statuses = ["Open", "Waiting", "Blocked", "Done", "Dropped"];

    // The words a comment opens with when it records the owner's yes, the one mark every run and the Queue read as approved.
    public const string ApprovalPrefix = "Approved by the owner";

    // The words his own press on the panel's Yes or No opens with, which answer_approval alone writes: decision-a-pressed-answer-is-written-by-the-press-alone
    public const string PressedPrefix = "Pressed by the owner";
    public const string PressedYesPrefix = PressedPrefix + ": Yes";

    // The words a yes taken from what he already said opens with, which the clock's own reading alone writes. decision-what-he-asked-for-goes-live-without-a-press
    public const string FromWordsPrefix = "Put live by eve";

    // Read as the latest query's countif reads it, Kusto's startswith ignoring case, so a save answers approved as the next read will.
    public static bool CarriesApproval(string? comment)
        => new[] { ApprovalPrefix, PressedYesPrefix, FromWordsPrefix }.Any(mark => comment?.StartsWith(mark, StringComparison.OrdinalIgnoreCase) == true);

    // An item's latest row from its history, approved when any row's comment carries the mark, since the history query returns no Approved.
    public static QueueItem? Latest(IReadOnlyList<QueueItem> history)
        => history.LastOrDefault() is { } latest ? latest with { Approved = history.Any(row => CarriesApproval(row.Comment)) } : null;

    // The words eve's own final yes opens with, which the next run reads as leave to set a change live.
    public const string EveApprovalPrefix = "Approved by eve";

    // Every character a page or a model may show as a new line, so a mark cannot stand behind one the check does not know.
    private static readonly char[] LineBreaks = ['\n', '\r', '\v', '\f', '\u0085', '\u2028', '\u2029'];

    // Text copied into another item's words, kept to the line it is put on.
    private static string OnOneLine(string text) => string.Join(' ', text.Split(LineBreaks, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    // Whether words sent to be saved open any line with a mark only somebody else may write, apart from what the field already held.
    // Read by letters alone and on past the line's end, since a bullet, a second space or a break inside the mark reads the same to whoever comes next.
    public static bool OpensALineWith(string? sent, string? standing, params string[] marks)
    {
        if (sent is null || sent == standing)
            return false;
        // Only a new line beneath it is an addition, or a comment left at half the mark could be finished by the next save.
        bool kept = standing is { Length: > 0 } && sent.StartsWith(standing + "\n", StringComparison.Ordinal);
        var letters = new System.Text.StringBuilder();
        var lineStarts = new List<int> { 0 };
        int standingLetters = 0;
        for (int at = 0; at < sent.Length; at++)
        {
            if (kept && at == standing!.Length)
                standingLetters = letters.Length;
            if (char.IsLetter(sent[at]))
                letters.Append(sent[at]);
            else if (LineBreaks.Contains(sent[at]))
                lineStarts.Add(letters.Length);
        }
        string read = letters.ToString();
        // A mark that ends inside what stood was there already; one begun there and finished by this save was not.
        return marks.Select(mark => string.Concat(mark.Where(char.IsLetter))).Any(mark => lineStarts.Any(start =>
            start + mark.Length > standingLetters && string.Compare(read, start, mark, 0, mark.Length, StringComparison.OrdinalIgnoreCase) == 0));
    }

    // A yes is the owner's or eve's to give, so one of her own may write neither in any field, since the next run reads them all, and keeps one
    // already there only by leaving that field whole. decision-eves-own-sign-in-with-the-least-each-needs
    public const string AgentsDoNotApprove = "Not saved: a yes is written by the owner or by eve, and a developer, a tester or a manager is neither. Say what is ready for approval in other words, and send a note as addComment.";

    public static string? AgentApprovalRefusal(JsonObject body, QueueItem? latest) => WritesAYes(body, latest is null ? null : Json(latest)) ? AgentsDoNotApprove : null;

    // Whether any field sent, one value or a list, opens a line with the owner's yes or eve's that the same field did not already hold.
    public static bool WritesAYes(JsonObject body, JsonNode? standing)
    {
        ArgumentNullException.ThrowIfNull(body);
        // A note is read beneath the comment it is added to, or two notes could make one mark between them.
        string? comment = standing?["comment"]?.ToString().Trim();
        return body.Any(field => (field.Value is JsonArray list ? list.Select(each => each?.ToString()) : [field.Value?.ToString()])
            .Any(sent => OpensALineWith(sent?.Trim(), standing?[field.Key]?.ToString().Trim(), ApprovalPrefix, EveApprovalPrefix)
                || (field.Key == "addComment" && OpensALineWith($"{comment}\n\n{sent?.Trim()}", comment, ApprovalPrefix, EveApprovalPrefix))));
    }

    // The latest row holding the last comment its history has, what an added note goes beneath, since a save with no comment once left its own row blank.
    public static QueueItem? LatestWithItsComment(IReadOnlyList<QueueItem> history)
        => Latest(history) is { } latest ? latest with { Comment = history.LastOrDefault(row => row.Comment.Length > 0)?.Comment ?? "" } : null;

    // Why a whole new comment is not saved: the item was saved again after the row its writer read, so it would cover a note they never saw.
    // Read to the second, as the answer gives savedAt.
    public static string? StaleRefusal(JsonObject body, QueueItem? latest)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (latest is null || body["comment"] is null || body["readAt"]?.ToString().Trim() is not { Length: > 0 } given)
            return null;
        if (!DateTimeOffset.TryParse(given, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var read))
            return "Not saved: readAt is the item's savedAt as it was read, such as 2026-12-21T15:00:00Z.";
        return latest.SavedAt.ToUnixTimeSeconds() > read.ToUnixTimeSeconds()
            ? $"Not saved: the item was saved again at {Moment(latest.SavedAt)}, after it was read. Read item, then send the note as addComment, or the whole comment with the new readAt."
            : null;
    }

    // Whose move it is, Eve's, one of her developers', testers' or managers' by name, or a person's by their sign-in id, so an item is passed on by changing its
    // owner and each empties their own; Owner, the value before sign-ins were named, stands for the person asking. A new item is Eve's unless named.
    public const string Eve = "Eve";
    public const string OwnerAlias = "Owner";
    public static readonly string[] Owners = [Eve, OwnerAlias];
    public const string DefaultOwner = Eve;

    // The owner a call names, as stored: Owner becomes the person asking when one is known.
    public static string OwnerFor(string owner, string person) => owner == OwnerAlias && IsPerson(person) ? person : AgentNames.Current(owner);

    // The person eve's own work for: the sign-in most of the queue's rows in a person's name carry.
    public static string PersonQuery { get; } =
        $"{EveTables.QueueItems} | where Owner matches regex '^[0-9a-f]{{8}}-[0-9a-f]{{4}}-' | summarize Rows = count() by Owner | top 1 by Rows desc | project Owner";

    // One of eve's own, by name until each signs in as itself: Developer 1, or a manager such as Cost Manager or Devil's Advocate. Kusto and the page read
    // the same pattern, so it holds only what all three read alike. decision-everyone-has-a-queue-and-eves-holds-her-workers-and-managers
    public const string AgentPattern = $"^({AgentNames.NumberedPattern}|{AgentNames.Worker}|{AgentNames.ManagerPattern})$";

    // Eve's work, whether still hers or handed to a developer, a tester or a manager, so a name on an item never hides it from what she builds next.
    public static bool IsEves(string owner) => owner == Eve || System.Text.RegularExpressions.Regex.IsMatch(owner, AgentPattern);

    public static bool IsPerson(string id) => id.Length > 0 && !string.Equals(id, "eve", StringComparison.OrdinalIgnoreCase);
    // A subject is written as resources are, lowercase words joined by hyphens, such as web-interface; two words is a guide, not a rule.
    public static string SubjectFor(string named) => string.Join('-', named.ToLowerInvariant().Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    // A row from before Owner was written takes it from its old Queue, the owner's queue as Owner's and the rest as Eve's; Queue and Tab are
    // no longer written. decision-the-queue-is-a-table-of-items-each-kept-whole
    public const string Columns = "ItemId, SavedAt, SavedBy, Owner = iff(isnotempty(Owner), Owner, iff(Queue == 'owner', 'Owner', 'Eve')), Subject, Title, Description, Priority, Status, WaitingOn, Recurrence, ParentId, WaitsOn = tostring(WaitsOn), Comment, Due, Progress, Position";

    // Each item's latest row, narrowed by owner, subject and status when given, most important first: the lowest priority number, then oldest. Eve's
    // are her developers', testers' and managers' too, so a run reading her list still sees what another has taken.
    // Given asOf, rows saved after it are left out before each item's latest is taken, so the queue reads as it stood at that moment.
    public static string LatestQuery(string? owner, string? subject, string? status, DateTimeOffset? asOf = null)
    {
        var filters = new List<string>();
        if (!string.IsNullOrWhiteSpace(owner))
            filters.Add(owner.Trim() == Eve ? $"(Owner == {KustoText.Quote(Eve)} or Owner matches regex {KustoText.Quote(AgentPattern)})"
                : $"Owner in ({string.Join(", ", owner.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).SelectMany(name => new[] { AgentNames.Current(name), AgentNames.Earlier(AgentNames.Current(name)) }).OfType<string>().Select(KustoText.Quote))})");
        if (!string.IsNullOrWhiteSpace(subject)) filters.Add($"replace_regex(tolower(trim(@'[\\s_-]+', Subject)), @'[\\s_-]+', '-') == {KustoText.Quote(SubjectFor(subject))}");
        if (!string.IsNullOrWhiteSpace(status)) filters.Add($"Status == {KustoText.Quote(status.Trim())}");
        string where = filters.Count == 0 ? string.Empty : " | where " + string.Join(" and ", filters);
        string before = asOf is { } moment ? $" | where SavedAt <= {KustoText.Time(moment)}" : string.Empty;
        return $"{EveTables.QueueItems}{before} | summarize arg_max(SavedAt, *), Approved = countif(Comment startswith {KustoText.Quote(ApprovalPrefix)} or Comment startswith {KustoText.Quote(PressedYesPrefix)} or Comment startswith {KustoText.Quote(FromWordsPrefix)}) > 0 by ItemId | project {Columns}, Approved{where} | order by Priority asc, SavedAt asc";
    }

    // When each item last really changed, for its Last Updated badge: a move in the order or beneath another item is no change, nor is triage_errors counting
    // an error again. Only what is compared is sorted, each long text as its hash, since a row carries its whole comment.
    public static string ChangedQuery(DateTimeOffset? asOf = null)
    {
        string before = asOf is { } moment ? $" | where SavedAt <= {KustoText.Time(moment)}" : string.Empty;
        string counted = KustoText.Quote($@"(^|\n){ErrorTriage.FunctionName}: [^\n]*$");
        return $"{EveTables.QueueItems}{before} | project ItemId, SavedAt, Said = hash(Comment), Silent = isempty(Comment), Words = hash(Description), "
            + $"Counted = SavedBy == {KustoText.Quote(ErrorTriage.SavedBy)} and Comment matches regex {counted}, "
            + "Stands = hash(strcat_delim('\\n', Owner, Queue, Subject, Title, Status, WaitingOn, Recurrence, tostring(WaitsOn), Due, Progress)) "
            + "| order by ItemId asc, SavedAt asc "
            + "| extend Changed = ItemId != prev(ItemId) or Stands != prev(Stands) or (not(Counted) and (Words != prev(Words) or (not(Silent) and Said != prev(Said)))) "
            + "| summarize ChangedAt = maxif(SavedAt, Changed) by ItemId";
    }

    public static IReadOnlyDictionary<string, DateTimeOffset> Changed(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => !string.IsNullOrEmpty(row.Text("ItemId")) && row.Time("ChangedAt") is not null)
            .GroupBy(row => row.Text("ItemId")!, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First().Time("ChangedAt")!.Value, StringComparer.Ordinal);

    // The subject of an epic, one of the owner's priorities: never work itself, its Priority his order and its tasks beneath it to any depth.
    // decision-his-priorities-are-epics-and-eve-works-their-tasks
    public const string EpicSubject = "epic";

    public static IReadOnlyList<QueueItem> Epics(IReadOnlyList<QueueItem> latest)
        => latest.Where(item => item.Subject == EpicSubject && !IsSettled(item.Status)).OrderBy(item => item.Priority).ToList();

    // The epic an item sits beneath, or null: the first found going up, and none in a ring of parents.
    public static QueueItem? EpicOf(QueueItem item, IReadOnlyDictionary<string, QueueItem> byId)
    {
        var passed = new HashSet<string>(StringComparer.Ordinal);
        for (var at = item; at.ParentId.Length > 0 && passed.Add(at.ParentId) && byId.TryGetValue(at.ParentId, out var above); at = above)
        {
            if (above.Subject == EpicSubject)
                return above;
        }
        return null;
    }

    // Whether nothing an item waits on is still undone; an id the list doesn't hold keeps nobody waiting.
    public static Func<QueueItem, bool> CanStart(IReadOnlyList<QueueItem> latest)
    {
        var unsettled = latest.Where(item => !IsSettled(item.Status)).Select(item => item.ItemId).ToHashSet(StringComparer.Ordinal);
        return item => !item.WaitsOnIds.Any(unsettled.Contains);
    }

    // Why an item stands where it does on What's Next, in the words the page shows; one of his priorities is said by its place and name.
    public const string StopsEve = "Stops eve";
    public const string DueNow = "Due Now";

    // What's Next: the items eve takes up next, or one name's own, open, not in flight, with nothing open beneath them and nothing they wait on still
    // undone, each with why it stands where it does: what stops eve, what is due, the owner's priorities in his order, then the rest, and within each the most
    // important first. A person's leaves out what isn't due yet, and is what is due, oldest day first, then the rest by where they dragged it.
    // The one list the Dashboard, the Queue page and the hourly run read.
    // decision-whats-next-is-due-then-his-priorities, decision-finished-work-that-waits-on-proof-is-waiting
    public static IReadOnlyList<(QueueItem Item, string Because)> Next(IReadOnlyList<QueueItem> latest, int count, DateTimeOffset now, string owner = Eve)
    {
        var canStart = CanStart(latest);
        var open = latest.Where(item => item.Status == "Open" && (owner == Eve ? IsEves(item.Owner) : item.Owner == owner)).ToList();
        var parents = open.Select(item => item.ParentId).Where(id => id.Length > 0).ToHashSet();
        var byId = latest.GroupBy(item => item.ItemId).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var epics = Epics(latest);
        var order = epics.Select((epic, place) => (epic.ItemId, place)).ToDictionary(pair => pair.ItemId, pair => pair.place, StringComparer.Ordinal);
        int Priority(QueueItem item) => EpicOf(item, byId) is { } epic && order.TryGetValue(epic.ItemId, out int place) ? place : epics.Count;
        // What is broken goes with the first of his priorities it sits beneath or whose work waits on it, and is no more urgent than that.
        int HoldsUp(QueueItem item) => latest.Where(other => !IsSettled(other.Status) && other.WaitsOnIds.Contains(item.ItemId)).Select(Priority).Append(Priority(item)).Min();
        (int Place, string Due, string Because) Stand(QueueItem item)
        {
            if (!IsEves(item.Owner))
                return QueueRecurrence.IsDue(item, now) ? (-1, item.Due, "") : (0, "", "");
            if (ErrorTriage.StopsEve(item))
                return (-2, "", StopsEve);
            if (QueueRecurrence.IsDue(item, now))
                return (-1, item.Due, DueNow);
            int place = item.Subject == ErrorTriage.Subject ? HoldsUp(item) : Priority(item);
            return (place, "", place < epics.Count ? $"Priority {place + 1}: {epics[place].Title.Replace("Epic: ", "", StringComparison.Ordinal)}" : "");
        }
        return open.Where(item => item.Subject != EpicSubject && !parents.Contains(item.ItemId) && canStart(item) && !IsInFlight(item.Progress)
                && (item.Recurrence.Length == 0 || (IsEves(item.Owner) && QueueRecurrence.IsDue(item, now)))
                && (IsEves(item.Owner) || item.Due.Length == 0 || QueueRecurrence.IsDue(item, now))
                // A holdup is eve's own to clear, never a piece of work for a developer to take.
                && item.Subject != Bottlenecks.Subject)
            .Select(item => (Item: item, Stand: Stand(item)))
            .OrderBy(each => each.Stand.Place).ThenBy(each => each.Stand.Due, StringComparer.Ordinal)
            .ThenBy(each => IsEves(each.Item.Owner) ? each.Item.Priority : each.Item.Position ?? each.Item.Priority)
            .ThenBy(each => each.Item.Due.Length == 0 ? "9999" : each.Item.Due, StringComparer.Ordinal).ThenBy(each => each.Item.SavedAt)
            .Take(Math.Max(0, count)).Select(each => (each.Item, each.Stand.Because)).ToList();
    }

    // The words a run's Progress opens with while it is at work on an item, as the Hourly writes them; "Merged as #423" or "Waiting on your test"
    // is not at work, so In Flight reads the same words every run writes rather than a column of its own.
    public static readonly string[] InFlightWords = ["Building", "Testing", "Fixing", "Deploying", "Merging", "Running", "Writing"];

    public static bool IsInFlight(string progress) => InFlightWords.Any(word => progress.StartsWith(word, StringComparison.OrdinalIgnoreCase));

    // Every row's Progress over the days In Flight learns from, so the time a stretch of work usually takes comes from the queue's own history.
    public const int InFlightHistoryDays = 30;
    public static string ProgressHistoryQuery()
        => $"{EveTables.QueueItems} | where SavedAt > ago({InFlightHistoryDays}d) | project ItemId, SavedAt, Progress | order by ItemId asc, SavedAt asc";

    // In Flight: each open item a run is at work on now, most important first, with when this stretch of work began and the median minutes a
    // finished stretch took, so a page says how long it has to go. A standing job is who works rather than work, so it is left out.
    public static IReadOnlyList<(QueueItem Item, DateTimeOffset Since, double? UsualMinutes)> InFlight(IReadOnlyList<QueueItem> latest, IReadOnlyList<KustoRow> progressRows)
    {
        var started = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var finished = new List<double>();
        foreach (var rows in progressRows.Where(row => row.Time("SavedAt") is not null && !string.IsNullOrEmpty(row.Text("ItemId")))
            .GroupBy(row => row.Text("ItemId")!, StringComparer.Ordinal))
        {
            DateTimeOffset? since = null;
            foreach (var row in rows.OrderBy(row => row.Time("SavedAt")))
            {
                bool working = IsInFlight(row.Text("Progress") ?? "");
                if (working && since is null) since = row.Time("SavedAt");
                else if (!working && since is not null) { finished.Add((row.Time("SavedAt")!.Value - since.Value).TotalMinutes); since = null; }
            }
            if (since is not null) started[rows.Key] = since.Value;
        }
        double? usual = finished.Count == 0 ? null : Median(finished);
        return latest.Where(item => item.Status is not ("Done" or "Dropped") && !item.IsStandingJob && IsInFlight(item.Progress))
            .OrderBy(item => item.Priority).ThenBy(item => item.SavedAt)
            .Select(item => (item, started.TryGetValue(item.ItemId, out var since) ? since : item.SavedAt, usual)).ToList();
    }

    // Burndown reads each item once: when it was opened, when it was first Done and first closed, and whose it is and where it stands now, so a
    // day's counts come from the queue's own history and an item reopened since is counted open. A recurring item never finishes, so it is left out.
    public static string BurndownQuery()
        => $"{EveTables.QueueItems} | extend Owner = iff(isnotempty(Owner), Owner, iff(Queue == 'owner', 'Owner', 'Eve')) | summarize arg_max(SavedAt, Owner, Status, Recurrence), "
            + "Opened = min(SavedAt), Completed = minif(SavedAt, Status == 'Done'), Closed = minif(SavedAt, Status in ('Done', 'Dropped')) by ItemId "
            + "| where isempty(Recurrence) | project ItemId, Owner, Status, Opened, Completed, Closed";

    public const int BurndownMostDays = 90;

    // Each of the last days, oldest first, for each owner: the items opened that day, those completed, those closed, which is completed or dropped,
    // and those open at its end, so opened less closed is the day's change in open; each day read in the zone given, ending at the person's midnight.
    public static IReadOnlyList<(DateOnly Date, string Owner, int Opened, int Completed, int Closed, int Open)> Burndown(IReadOnlyList<KustoRow> rows, int days, DateTimeOffset now, TimeZoneInfo zone)
    {
        var items = rows.Where(row => row.Time("Opened") is not null).Select(row =>
        {
            string status = row.Text("Status") ?? "";
            DateOnly Day(DateTimeOffset moment) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, zone).DateTime);
            DateOnly? completed = status == "Done" && row.Time("Completed") is { } done ? Day(done) : null;
            DateOnly? closed = status is "Done" or "Dropped" && row.Time("Closed") is { } shut ? Day(shut) : null;
            // A developer's, a tester's or a manager's work is eve's here, so finished work is not split over a dozen lines.
            return (Owner: row.Text("Owner") is { Length: > 0 } named && !IsEves(named) ? named : Eve, Opened: Day(row.Time("Opened")!.Value), Completed: completed, Closed: closed);
        }).ToList();
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var owners = items.Select(item => item.Owner).Distinct(StringComparer.Ordinal).OrderBy(owner => owner == Eve ? 0 : 1).ThenBy(owner => owner, StringComparer.Ordinal).ToList();
        var result = new List<(DateOnly Date, string Owner, int Opened, int Completed, int Closed, int Open)>();
        for (int back = Math.Clamp(days, 1, BurndownMostDays) - 1; back >= 0; back--)
        {
            DateOnly date = today.AddDays(-back);
            foreach (string owner in owners)
            {
                var mine = items.Where(item => item.Owner == owner).ToList();
                result.Add((date, owner, mine.Count(item => item.Opened == date), mine.Count(item => item.Completed == date), mine.Count(item => item.Closed == date),
                    mine.Count(item => item.Opened <= date && (item.Closed is null || item.Closed > date))));
            }
        }
        return result;
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(value => value).ToList();
        int middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    // Every row of one item, oldest first, so its history reads in the order it happened.
    public static string HistoryQuery(string itemId)
        => $"{EveTables.QueueItems} | where ItemId == {KustoText.Quote(itemId)} | order by SavedAt asc | project {Columns}";

    // Who holds an item and who its title names read as they are called now; what was said in its words, its comments and its Progress stays as written.
    public static IReadOnlyList<QueueItem> Read(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => !string.IsNullOrEmpty(row.Text("ItemId")) && row.Time("SavedAt") is not null)
            .Select(row => new QueueItem(row.Text("ItemId")!, row.Time("SavedAt")!.Value, row.Text("SavedBy") ?? "", AgentNames.Current(row.Text("Owner") ?? ""),
                SubjectFor(row.Text("Subject") ?? ""), AgentNames.Current(row.Text("Title") ?? ""), row.Text("Description") ?? "", row.Number("Priority") ?? 0, row.Text("Status") ?? "",
                row.Text("WaitingOn") ?? "", row.Text("Recurrence") ?? "", row.Text("ParentId") ?? "", Ids(row.Text("WaitsOn"))) { Comment = row.Text("Comment") ?? "", Due = row.Text("Due") ?? "", Progress = row.Text("Progress") ?? "", Position = row.Number("Position"), Approved = row.Bool("Approved") ?? false })
            .ToList();

    private static IReadOnlyList<string> Ids(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonNode.Parse(json) is JsonArray array ? array.Select(node => node?.ToString() ?? "").Where(id => id.Length > 0).ToList() : []; }
        catch (System.Text.Json.JsonException) { return []; }
    }

    // A run claims an item with a Progress that says it is at work and a note that opens with its name, refused while another's work on it was written
    // within ClaimHours, so one thing is not built twice. The one who has it goes through; eve, a manager and any other Progress are WipeRefusal's:
    // decision-a-claim-is-known-by-the-name-its-note-opens-with
    public const int ClaimHours = 2;

    private static readonly System.Text.RegularExpressions.Regex Opener = new($@"^({AgentNames.NumberedPattern})\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex AnyName = new($@"\b({AgentNames.NumberedPattern})\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // The numbered name a text holds last, as it is now, or null.
    private static string? NameIn(System.Text.RegularExpressions.Regex names, string text)
        => names.Matches(text) is { Count: > 0 } found ? AgentNames.Current(found[^1].Groups[1].Value) : null;

    public static string? ClaimRefusal(string? progress, string note, string? owner, QueueItem? latest, DateTimeOffset now)
    {
        if (latest is null || progress is null || !IsInFlight(progress) || latest.Recurrence.Length > 0 || IsSettled(latest.Status) || !IsEves(latest.Owner))
            return null;
        // A note that opens otherwise is eve's or a manager's, who may change an item somebody has.
        string? claimer = NameIn(Opener, note) ?? (note.Length > 0 ? null : owner is not null && AgentNames.IsNumbered(owner) ? owner : NameIn(AnyName, progress));
        if (claimer is null)
            return note.Length > 0 || owner is not null ? null : "Not saved: a claim says whose it is. Send it again with an addComment that opens with your name, such as Developer 1.";
        return !IsClaimed(latest, now) || Holder(latest) == claimer ? null : HeldBy(latest) + " Take the next one.";
    }

    // Why a save that would take a claim's name off its item is not made: somebody other than its holder changes the Progress or the owner without having
    // read the claim, which readAt, the claim's own savedAt, shows. A note alone always goes through, and so does a change to work that names nobody.
    public static string? WipeRefusal(string? progress, string note, string? owner, string? readAt, QueueItem? latest, DateTimeOffset now)
    {
        if (latest is null || !((progress is not null && progress != latest.Progress) || (owner is not null && owner != latest.Owner))
            || latest.Recurrence.Length > 0 || IsSettled(latest.Status) || !IsEves(latest.Owner) || !IsClaimed(latest, now) || Holder(latest) is not { } holder)
            return null;
        if ((note.Length > 0 ? NameIn(Opener, note) : NameIn(AnyName, progress ?? "")) == holder)
            return null;
        if (DateTimeOffset.TryParse(readAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var read) && read.ToUnixTimeSeconds() == latest.SavedAt.ToUnixTimeSeconds())
            return null;
        return HeldBy(latest) + $" To add a note, send addComment without progress or owner. To change it all the same, send this again with readAt {Moment(latest.SavedAt)}. {holder} itself opens addComment with its name.";
    }

    private static bool IsClaimed(QueueItem latest, DateTimeOffset now) => IsInFlight(latest.Progress) && now - latest.SavedAt < TimeSpan.FromHours(ClaimHours);

    private static string? Holder(QueueItem latest) => AgentNames.IsNumbered(latest.Owner) ? AgentNames.Current(latest.Owner) : NameIn(AnyName, latest.Progress);

    private static string HeldBy(QueueItem latest) => $"Not saved: {Holder(latest) ?? "another run"} has this item, \"{latest.Progress}\", written {Moment(latest.SavedAt)}.";

    public static string Moment(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    // Whose queue a run's Progress moves an item to: whoever its note opens with while work is under way, and back to eve's when a developer's or tester's own
    // work on it stops short of done. Null leaves it: a recurring item is its owner's standing job, and a person's item is only passed on by name.
    private static string? OwnerByClaim(string? progress, string? note, string owner, string status, string recurrence)
    {
        if (progress is null || recurrence.Length > 0 || IsSettled(status) || !(owner == Eve || AgentNames.IsNumbered(owner)))
            return null;
        if (!IsInFlight(progress))
            return AgentNames.IsNumbered(owner) ? Eve : null;
        var claims = System.Text.RegularExpressions.Regex.Matches(note ?? "", $@"^({AgentNames.NumberedPattern})\b", System.Text.RegularExpressions.RegexOptions.Multiline);
        return claims.Count > 0 ? AgentNames.Current(claims[^1].Groups[1].Value) : null;
    }

    // Why a title set_queue_item was sent will not do, or null: eve's own items open with a category and a few words. The owner's list is his to word, and a
    // failure's or a job's item is found again by the title it was given.
    public static string? TitleRefusal(QueueItem item, QueueItem? latest)
        => item.Title == latest?.Title || !IsEves(item.Owner) || item.Recurrence.Length > 0 || item.Subject is ErrorTriage.Subject or ScheduledJobItems.Subject ? null
            : ShortTitle.Refusal(item.Title) is { } why ? "Not saved: " + why : null;

    // A change from a call: a field it names replaces the item's latest, a field it leaves out keeps it, and an item with no id is a new one,
    // which must have a title and a subject. A status or owner outside its list is refused, so a typo cannot hide an item.
    public static (QueueItem? Item, string? Refusal) Change(JsonObject body, QueueItem? latest, string savedBy, DateTimeOffset now, Func<string> newId, string? person = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        // Whom Owner stands for, who is not the one saving when a developer saves.
        person ??= savedBy;
        string? Field(string name) => body[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
        string? title = Field("title")?.Trim();
        if (latest is null && string.IsNullOrEmpty(title))
            return (null, "Not saved: a new item needs a title.");
        string? status = Field("status")?.Trim();
        if (status is not null && !Statuses.Contains(status, StringComparer.Ordinal))
            return (null, $"Not saved: status is one of {string.Join(", ", Statuses)}.");
        string? owner = Field("owner")?.Trim() is { Length: > 0 } ownerNamed ? OwnerFor(ownerNamed, person) : null;
        if (owner is not null && !Owners.Contains(owner, StringComparer.Ordinal) && !IsEves(owner) && owner != person && owner != latest?.Owner)
            return (null, "Not saved: owner is Eve, a developer, tester or manager by name, such as Developer 1 or Cost Manager, or the person asking, named as Owner or by their sign-in.");
        // Left out, the comment stays as every other field does, or a word of Progress would hide each note, and the owner's yes, from whoever reads next.
        string? sent = Field("comment")?.Trim();
        string comment = sent ?? latest?.Comment ?? "";
        if (OpensALineWith(sent, latest?.Comment, PressedPrefix) || OpensALineWith(Field("addComment"), null, PressedPrefix))
            return (null, $"Not saved: \"{PressedPrefix}\" is written only by the owner's own press. A yes said in a chat opens with \"{ApprovalPrefix}:\".");
        if (OpensALineWith(sent, latest?.Comment, FromWordsPrefix) || OpensALineWith(Field("addComment"), null, FromWordsPrefix))
            return (null, $"Not saved: \"{FromWordsPrefix}\" is written only by the clock's own reading of what the owner asked for. To have a change read by it, write under \"For the workers:\" on its question: Asked for: \"his exact words\"");
        if (Field("addComment")?.Trim() is { Length: > 0 } note)
        {
            if (sent is { Length: > 0 })
                return (null, "Not saved: send comment to replace what is there or addComment to add to it, not both.");
            // An approval counts only where a comment starts with it, so an added one would read as recorded and count for nothing, or start an empty log.
            if (CarriesApproval(note))
                return (null, "Not saved: an approval is sent as comment, never added.");
            // On a line of its own, or an ask of the Security Manager's would take it for part of the question.
            note += $"\n(saved {Moment(now)})";
            comment = latest is { Comment.Length: > 0 } ? latest.Comment + "\n\n" + note : note;
        }
        // The whole comment sent again holds the older notes first, so only what it adds is read for a name.
        string said = Field("addComment")?.Trim() ?? (latest is { Comment.Length: > 0 } && sent?.StartsWith(latest.Comment, StringComparison.Ordinal) == true ? sent[latest.Comment.Length..].Trim() : sent ?? "");
        if ((ClaimRefusal(Field("progress")?.Trim(), said, owner, latest, now) ?? WipeRefusal(Field("progress")?.Trim(), said, owner, Field("readAt"), latest, now)) is { } taken)
            return (null, taken);
        string? subject = Field("subject") is { } named && SubjectFor(named) is { Length: > 0 } words ? words : null;
        if (latest is null && string.IsNullOrEmpty(subject))
            return (null, "Not saved: a new item needs a subject, such as web-interface.");
        IReadOnlyList<string>? waitsOn = body["waitsOn"] is JsonArray links ? links.Select(node => node?.ToString().Trim() ?? "").Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToList() : null;
        double? priority = body["priority"] is JsonValue number && number.TryGetValue(out double given) ? given : null;
        string? due = Field("due")?.Trim();
        double? position = body["position"] is JsonValue place && place.TryGetValue(out double at) ? at : null;
        if (due is { Length: > 0 } && !DateOnly.TryParseExact(due, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return (null, "Not saved: due is a day written yyyy-MM-dd, such as 2026-12-18, or empty to clear it.");

        string recurrence = Field("recurrence") ?? latest?.Recurrence ?? "";
        owner ??= OwnerByClaim(Field("progress")?.Trim(), Field("addComment")?.Trim() ?? comment, latest?.Owner ?? DefaultOwner, status ?? latest?.Status ?? "Open", recurrence);
        var item = new QueueItem(
            latest?.ItemId ?? newId(),
            now,
            savedBy,
            owner ?? latest?.Owner ?? DefaultOwner,
            subject ?? latest!.Subject,
            string.IsNullOrEmpty(title) ? latest!.Title : title,
            Field("description") ?? latest?.Description ?? "",
            priority ?? latest?.Priority ?? 1000,
            status ?? latest?.Status ?? "Open",
            Field("waitingOn") ?? latest?.WaitingOn ?? "",
            recurrence,
            Field("parentId")?.Trim() ?? latest?.ParentId ?? "",
            waitsOn ?? latest?.WaitsOnIds ?? []) { Comment = comment, Due = due ?? latest?.Due ?? "", Progress = Field("progress")?.Trim() ?? latest?.Progress ?? "", Position = position ?? latest?.Position,
            Approved = latest?.Approved == true || CarriesApproval(comment) };
        if (ComesRound(item, latest))
        {
            // The day is the rule's to work out from the one it was due, never the run's, so a round is neither skipped nor done twice.
            if (QueueRecurrence.Next(item.Recurrence, QueueRecurrence.Day(latest!.Due)!.Value, QueueRecurrence.Today(now)) is not { } next)
                return (null, $"Not saved: \"{item.Recurrence}\" does not say what day it comes back. Send recurrence as daily, weekly on Sunday, every 2 weeks, monthly or yearly with this, or status Dropped to end it.");
            item = item with
            {
                Status = "Open", WaitingOn = "", Due = next.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Progress = item.Progress == latest.Progress || IsInFlight(item.Progress) ? $"Last done {QueueRecurrence.Today(now).ToString("MMMM d", CultureInfo.InvariantCulture)}" : item.Progress,
            };
        }
        if (item.ParentId == item.ItemId || item.WaitsOnIds.Contains(item.ItemId))
            return (null, "Not saved: an item cannot be its own parent or wait on itself.");
        if (ApprovedChanges.Refusal(item, latest) is { } lost)
            return (null, lost);
        if (latest is not null && comment == latest.Comment && Same(item, latest))
            return (null, $"Not saved: {latest.Title} already reads that way.");
        return (item, null);
    }

    // Whether a save finishes one round of a recurring item rather than the item; without a day due it ends like any other, which is how a job is stopped.
    private static bool ComesRound(QueueItem item, QueueItem? latest)
        => item.Status == "Done" && latest is not null && !IsSettled(latest.Status) && item.Recurrence.Length > 0 && item.Due.Length > 0 && QueueRecurrence.Day(latest.Due) is not null;

    // What the answer to such a save says, or null.
    public static string? CameRound(JsonObject body, QueueItem item)
        => body["status"]?.ToString().Trim() == "Done" && item.Status == "Open" ? $"Done for this round, and due again {item.Due}." : null;

    // get_approvals: the yes-or-no questions waiting on a person, each an open item of theirs under this subject, one that holds up a developer first.
    public const string GetApprovalsFunctionName = "get_approvals";
    public const string ApprovalsSubject = "approvals";
    private const string HoldingUp = "Holding up:";

    public static IReadOnlyList<QueueItem> Approvals(IReadOnlyList<QueueItem> latest, string person)
        => !IsPerson(person) ? [] : latest.Where(item => item.Owner == person && item.Subject == ApprovalsSubject && !IsSettled(item.Status) && !item.Approved)
            .OrderBy(item => Words(item).Contains(HoldingUp, StringComparison.Ordinal) ? 0 : 1).ThenBy(item => item.Priority).ThenBy(item => item.SavedAt).ToList();

    // A question as a person reads it, without what the developers need; savedAt is when its words were last set, for an answer to be held to.
    public static JsonObject ApprovalJson(QueueItem item)
        => new()
        {
            ["itemId"] = item.ItemId,
            ["savedAt"] = Moment(item.SavedAt),
            ["question"] = item.Title,
            ["words"] = Words(item),
        };

    // answer_approval: the owner's own yes or no on one of those questions, kept on the question alone as the words he was shown.
    public const string AnswerApprovalFunctionName = "answer_approval";
    public const string AlreadyAnswered = "Not saved: this question is not waiting on you any more.";
    public const string Reworded = "Not saved: the question changed after you read it. Read it again, then answer.";

    // The question's row with his answer on it, or why it is not saved. Each check is made here and none is passed over because a field was left out,
    // since a yes must be to the words on his screen. What stands beneath "For the developers:" is never shown to him, so it is never recorded as approved.
    public static (QueueItem? Item, string? Refusal) Answer(JsonObject body, QueueItem? latest, string person, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(body);
        string? Field(string name) => body[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
        if (Field("answer") is not ("Yes" or "No"))
            return (null, "Not saved: answer is Yes or No.");
        if (latest is null || Approvals([latest], person).Count == 0)
            return (null, AlreadyAnswered);
        if (!DateTimeOffset.TryParse(Field("readAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var read))
            return (null, "Not saved: readAt is the savedAt the question was read with.");
        if (read.ToUnixTimeSeconds() != latest.SavedAt.ToUnixTimeSeconds() || Field("question") != latest.Title || Field("words") != Words(latest))
            return (null, Reworded);
        string record = $"{PressedPrefix}: {Field("answer")}, {Moment(now)}, to these words and no others:\n{latest.Title}\n{Words(latest)}".TrimEnd();
        return (latest with
        {
            SavedAt = now, SavedBy = person, Status = "Done", WaitingOn = "", Progress = "", Approved = CarriesApproval(record),
            Comment = latest.Comment.Length > 0 ? record + "\n\n" + latest.Comment : record,
        }, null);
    }

    // The very row Answer writes for a Yes: his words, pressed at that moment on his own question. A later change to the item is another moment, so it is not one.
    public static bool IsPressedYes(QueueItem item)
        => item.Subject == ApprovalsSubject && item.Status == "Done" && IsPerson(item.Owner) && item.SavedBy == item.Owner
            && item.Comment.StartsWith($"{PressedYesPrefix}, {Moment(item.SavedAt)}, to these words and no others:\n{item.Title}\n{Words(item)}".TrimEnd(), StringComparison.Ordinal);

    public static string Words(QueueItem item) => AgentNames.ForThePerson(item.Description);

    public static bool IsSettled(string status) => status is "Done" or "Dropped";

    // What one item's end frees: each open item that waited on it and on nothing else still undone. A Waiting one becomes Open, so eve takes it up,
    // with what it waited on kept in its comment for her to judge, each on its one line so neither can open a line there; Blocked waits on the owner himself, so only he ends it.
    // how says how it ended where Done alone would mislead, as a question answered No.
    public static IReadOnlyList<QueueItem> Freed(IReadOnlyList<QueueItem> latest, QueueItem ended, string savedBy, DateTimeOffset now, string? how = null)
    {
        var unsettled = latest.Where(item => !IsSettled(item.Status) && item.ItemId != ended.ItemId).ToList();
        var undone = unsettled.Select(item => item.ItemId).ToHashSet(StringComparer.Ordinal);
        return unsettled.Where(item => item.WaitsOnIds.Contains(ended.ItemId) && !item.WaitsOnIds.Any(undone.Contains))
            .Select(item => item.Status != "Waiting" ? item : item with
            {
                SavedAt = now, SavedBy = savedBy, Status = "Open", WaitingOn = "",
                Comment = $"Free to take up: {OnOneLine(ended.Title)} ({ended.ItemId}) is {how ?? ended.Status}."
                    + (item.WaitingOn.Length > 0 ? $" It said it waited on: {OnOneLine(item.WaitingOn)}" : "") + (item.Comment.Length > 0 ? "\n\n" + item.Comment : ""),
            }).ToList();
    }

    // Several items changed in one call, each read as the ones before it left the list, then what their ends free. None changes unless all can, and none twice,
    // since two rows of one moment would leave either standing.
    public static (IReadOnlyList<QueueItem>? Items, string? Refusal) ChangeMany(JsonArray many, IReadOnlyList<QueueItem> latest, string savedBy, DateTimeOffset now, string? person = null)
    {
        ArgumentNullException.ThrowIfNull(many);
        if (many.Count == 0 || many.Count > MostAddedAtOnce)
            return (null, $"Not saved: change between 1 and {MostAddedAtOnce} items at once.");
        var byId = latest.ToDictionary(item => item.ItemId, StringComparer.Ordinal);
        var changed = new List<QueueItem>();
        foreach (var node in many)
        {
            if (node is not JsonObject one || one["itemId"]?.ToString().Trim() is not { Length: > 0 } id)
                return (null, "Not saved: each of items is an object naming its itemId.");
            if (!byId.TryGetValue(id, out var before))
                return (null, $"Not saved: no item {id}.");
            if (changed.Any(item => item.ItemId == id))
                return (null, $"Not saved: {id} is in this call twice.");
            if (StaleRefusal(one, before) is { } stale)
                return (null, $"{id}: {stale}");
            var (item, refusal) = Change(one, before, savedBy, now, () => id, person);
            if (item is null)
                return (null, $"{id}: {refusal}");
            changed.Add(item);
            byId[id] = item;
        }
        var ended = changed.Where(item => IsSettled(item.Status) && latest.First(before => before.ItemId == item.ItemId) is var before && !IsSettled(before.Status)).ToList();
        foreach (var end in ended)
            foreach (var free in Freed([.. byId.Values], end, savedBy, now).Where(item => item.SavedAt == now && byId[item.ItemId].SavedAt != now))
            {
                changed.Add(free);
                byId[free.ItemId] = free;
            }
        return (changed, null);
    }

    private static bool Same(QueueItem item, QueueItem latest)
        => item with { SavedAt = latest.SavedAt, SavedBy = latest.SavedBy, WaitsOn = latest.WaitsOn, Comment = latest.Comment } == latest && item.WaitsOnIds.SequenceEqual(latest.WaitsOnIds);

    // Many new items in one call, as a list moved in from elsewhere arrives: each must be new and have a title, and an item may name its
    // parent by the key another in the same call gives itself, so a nested list keeps its shape. Nothing is added unless all of it can be.
    public const int MostAddedAtOnce = 500;

    public static (IReadOnlyList<QueueItem>? Items, string? Refusal) AddMany(JsonArray many, string savedBy, DateTimeOffset now, Func<string> newId, string? person = null)
    {
        ArgumentNullException.ThrowIfNull(many);
        if (many.Count == 0 || many.Count > MostAddedAtOnce)
            return (null, $"Not saved: add between 1 and {MostAddedAtOnce} items at once.");
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in many)
            if (node is JsonObject one && one["key"] is JsonValue key && key.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text))
                ids[text.Trim()] = newId();
        var added = new List<QueueItem>();
        foreach (var node in many)
        {
            if (node is not JsonObject one)
                return (null, "Not saved: each of items is an object.");
            if (one["itemId"] is not null)
                return (null, "Not saved: items adds new items only; change one with itemId alone.");
            var copy = (JsonObject)one.DeepClone();
            string? key = copy["key"]?.ToString().Trim();
            string? parentKey = copy["parentKey"]?.ToString().Trim();
            if (!string.IsNullOrEmpty(parentKey))
            {
                if (!ids.TryGetValue(parentKey, out string? parentId))
                    return (null, $"Not saved: no item in this call has the key {parentKey}.");
                copy["parentId"] = parentId;
            }

            string id = !string.IsNullOrEmpty(key) ? ids[key] : newId();
            var (item, refusal) = Change(copy, null, savedBy, now, () => id, person);
            if (item is null)
                return (null, refusal);
            added.Add(item);
        }

        return (added, null);
    }

    // One `.set-or-append` in the table's column order, WaitsOn travelling as JSON text that parse_json makes an array, and the retired Queue
    // and Tab written empty.
    public static string AppendCommand(IReadOnlyList<QueueItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            throw new ArgumentException("An append with no rows would write nothing and still look like a write.", nameof(items));
        var rows = items.Select(item => string.Join(", ",
            KustoText.Quote(item.ItemId),
            $"{KustoText.Time(item.SavedAt)}",
            KustoText.Quote(item.SavedBy), KustoText.Quote(item.Owner), KustoText.Quote(item.Subject), KustoText.Quote(item.Title),
            KustoText.Quote(item.Description), $"real({item.Priority.ToString("R", CultureInfo.InvariantCulture)})",
            KustoText.Quote(item.Status), KustoText.Quote(item.WaitingOn), KustoText.Quote(item.Recurrence), KustoText.Quote(item.ParentId),
            KustoText.Quote(System.Text.Json.JsonSerializer.Serialize(item.WaitsOnIds)), KustoText.Quote(item.Comment), KustoText.Quote(item.Due), KustoText.Quote(item.Progress),
            item.Position is { } position ? $"real({position.ToString("R", CultureInfo.InvariantCulture)})" : "real(null)"));
        return string.Join("\n",
            $".set-or-append {EveTables.QueueItems} <|",
            "datatable(ItemId: string, SavedAt: datetime, SavedBy: string, Owner: string, Subject: string, Title: string, Description: string, Priority: real, Status: string, WaitingOn: string, Recurrence: string, ParentId: string, WaitsOnJson: string, Comment: string, Due: string, Progress: string, Position: real)",
            "[",
            "    " + string.Join(",\n    ", rows),
            "]",
            "| project ItemId, SavedAt, SavedBy, Queue = \"\", Tab = \"\", Title, Description, Priority, Status, WaitingOn, Recurrence, ParentId, WaitsOn = parse_json(WaitsOnJson), Owner, Subject, Comment, Due, Progress, Position");
    }

    // The item as a list gives it, with when it last really changed where that was read.
    public static JsonObject Json(QueueItem item, IReadOnlyDictionary<string, DateTimeOffset> changed)
    {
        var json = Json(item);
        if (changed.TryGetValue(item.ItemId, out var at))
            json["changedAt"] = Moment(at);
        return json;
    }

    public static JsonObject Json(QueueItem item)
        => new()
        {
            ["itemId"] = item.ItemId,
            ["savedAt"] = Moment(item.SavedAt),
            ["savedBy"] = item.SavedBy,
            ["owner"] = item.Owner,
            ["subject"] = item.Subject,
            ["title"] = item.Title,
            ["description"] = item.Description,
            ["priority"] = item.Priority,
            ["status"] = item.Status,
            ["waitingOn"] = item.WaitingOn,
            ["recurrence"] = item.Recurrence,
            ["parentId"] = item.ParentId,
            ["waitsOn"] = new JsonArray(item.WaitsOnIds.Select(id => (JsonNode?)id).ToArray()),
            ["comment"] = item.Comment,
            ["due"] = item.Due,
            ["progress"] = item.Progress,
            ["position"] = item.Position,
            ["approved"] = item.Approved,
            ["approvalMissing"] = new JsonArray(ApprovalProof.Missing(item.Comment).Select(piece => (JsonNode?)piece).ToArray())
        };
}

// A Data Factory job's own recurring queue item, found by subject and title rather than id, since one pipeline definition is deployed to
// instances whose queues hold different ids. decision-a-data-factory-job-runs-while-its-queue-item-is-open
public static class ScheduledJobItems
{
    public const string Subject = "scheduled-jobs";
    public const string OpenStatus = "Open";
    public const string SavedBy = "Data Factory";

    private static string Latest(string title)
        => $"{EveTables.QueueItems} | where Subject == {KustoText.Quote(Subject)} and Title == {KustoText.Quote(title)} | top 1 by SavedAt desc";

    // One row, the status the job's item holds now, or none when the queue has no such item.
    public static string StatusQuery(string title) => $"{Latest(title)} | project Status";

    // The item's latest row saved again by Data Factory with what the run did, every other column carried, so its comment and place stay;
    // written straight to the table as set_queue_item writes, since the queue is read back at once.
    public static string RecordRunCommand(string title, string status, string runId)
        => $".set-or-append {EveTables.QueueItems} <| {Latest(title)} | extend SavedAt = now(), SavedBy = {KustoText.Quote(SavedBy)}, "
           + $"Progress = strcat(\"Last run \", format_datetime(now(), \"yyyy-MM-dd HH:mm\"), \" UTC: \", {KustoText.Quote(status)}, \", run \", {KustoText.Quote(runId)})";
}
