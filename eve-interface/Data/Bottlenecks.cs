using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// One thing held up: who holds it, what it is, since when, and whether eve has approved it, so only putting it in line is left.
public sealed record Holdup(string Holder, string Key, string What, DateTimeOffset Since, bool Approved = false);

// A pull request as GitHub's row in Logs tells it: its number, its title, and the state it has been in since the first row that said so.
public sealed record OpenChange(int Number, string Title, string State, DateTimeOffset Since);

// Private, run by run_waiting_jobs on the five-minute clock: find_bottlenecks reads the queue and the open pull requests, and puts each one who
// holds work up on one queue item with what waits on them, eve and the owner included. No model. decision-a-holdup-is-named-by-who-holds-it
public static class Bottlenecks
{
    public const string FunctionName = "find_bottlenecks";
    public const string Subject = "bottlenecks";
    public const string TitlePrefix = "Bottleneck: ";
    public const string SavedBy = "eve";

    public const string Eve = "eve";
    public const string TheOwner = "The Owner";
    public const string TheLine = "The Line";
    public const string Developers = "Developers";

    // How long each may take before it holds work up; a manager's reading takes about six minutes and a try about twenty.
    public static readonly TimeSpan EveMayTake = TimeSpan.FromMinutes(20);
    public static readonly TimeSpan ManagerMayTake = TimeSpan.FromMinutes(75);
    public static readonly TimeSpan LineMayTake = TimeSpan.FromMinutes(90);
    public static readonly TimeSpan ClaimMayBeQuiet = TimeSpan.FromHours(3);
    public static readonly TimeSpan OwnerMayTake = TimeSpan.FromHours(4);
    public static readonly TimeSpan ReadyMayWait = TimeSpan.FromHours(2);
    public const int ReadyLookedAt = 3;

    public const string PullRequestsOpen = "Pull requests open";
    public const string Draft = "draft";
    public const string InLine = "in line";
    public const string Passed = "passed";

    private static readonly Regex Change = new(@"^#(?<number>\d+) (?<state>[^:]*): (?<title>.*)$", RegexOptions.Compiled);
    private static readonly Regex Named = new(@"#(?<number>\d+)\b", RegexOptions.Compiled);
    private static readonly Regex OnEve = new(@"\bwait(?:s|ing)? (?:for|on) (?:eve|my)\b|\beve(?:'s)? approv|\bonce I(?:'ve)? approve|\bmy own (?:final look|approval)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ApprovedByEve = new(@"\b(?<!\bnot )(?<!\bnot yet )approved by (?:me|eve)\b|\bapproved,? (?:and |but )?not (?:yet )?in line\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex OnManager = new(
        @"\bwait(?:s|ing)? (?:for|on) (?:the )?(?<name>(?:[A-Z][A-Za-z]* )+Manager)\b|\b(?<name>(?:[A-Z][A-Za-z]* )+Manager) (?:reads|judges|clears|looks at|checks|answers)\b", RegexOptions.Compiled);

    // Every item's latest row, with when its Progress began to read as it does, so a note added to an item does not make it look newly held.
    public static string SinceQuery()
        => $"{EveTables.QueueItems} | where SavedAt > ago({QueueTable.InFlightHistoryDays}d) | summarize Since = min(SavedAt) by ItemId, Progress, WaitingOn, Status";

    public static string ChangesQuery()
        => $"{EveTables.Logs} | where Timestamp > ago(1d) and Message startswith {KustoText.Quote(PullRequestsOpen)} | project Timestamp, Message | order by Timestamp asc";

    // The changes open in the newest row, each with the first row of the unbroken run that gave it the same state.
    public static IReadOnlyList<OpenChange> ReadChanges(IReadOnlyList<KustoRow> rows)
    {
        var open = new Dictionary<int, OpenChange>();
        foreach (var row in rows.Where(row => row.Time("Timestamp") is not null).OrderBy(row => row.Time("Timestamp")))
        {
            var next = new Dictionary<int, OpenChange>();
            foreach (var match in (row.Text("Message") ?? "").Split(" | ").Skip(1).Select(part => Change.Match(part)).Where(match => match.Success))
            {
                int number = int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture);
                string state = match.Groups["state"].Value;
                var since = open.TryGetValue(number, out var before) && Alike(before.State, state) ? before.Since : row.Time("Timestamp")!.Value;
                next[number] = new OpenChange(number, match.Groups["title"].Value, state, since);
            }
            open = next;
        }
        return open.Values.OrderBy(change => change.Number).ToList();
    }

    // In line, a build runs again with each turn, so only being in line is compared; out of it, every word is.
    private static bool Alike(string before, string now)
        => before == now || (before.Contains(InLine, StringComparison.Ordinal) && now.Contains(InLine, StringComparison.Ordinal));

    public static IReadOnlyList<Holdup> Find(IReadOnlyList<QueueItem> latest, IReadOnlyList<KustoRow> sinceRows, IReadOnlyList<OpenChange> changes, DateTimeOffset now)
    {
        var began = sinceRows.Where(row => row.Time("Since") is not null)
            .GroupBy(row => (row.Text("ItemId") ?? "", row.Text("Progress") ?? "", row.Text("WaitingOn") ?? "", row.Text("Status") ?? ""))
            .ToDictionary(group => group.Key, group => group.Min(row => row.Time("Since")!.Value));
        DateTimeOffset Since(QueueItem item) => began.TryGetValue((item.ItemId, item.Progress, item.WaitingOn, item.Status), out var since) ? since : item.SavedAt;

        // A recurring item is a job, not work that waits, and a holdup's own item would find itself.
        var work = latest.Where(item => !QueueTable.IsSettled(item.Status) && item.Recurrence.Length == 0 && item.Subject != Subject).ToList();
        var held = new List<Holdup>();
        void Hold(string holder, QueueItem item, TimeSpan may, bool approved = false)
        {
            if (now - Since(item) >= may)
                held.Add(new Holdup(holder, item.ItemId, $"{item.Title} ({item.ItemId})", Since(item), approved));
        }

        var said = new Dictionary<int, string>();
        var told = new HashSet<string>(StringComparer.Ordinal);
        // The changes an item names wait on one holder; a second item that names the same ones on the same holder adds nothing.
        void HoldChanges(string holder, QueueItem item, IReadOnlyList<OpenChange> open, TimeSpan may, bool approved = false)
        {
            if (open.Count > 0 && open.All(change => said.GetValueOrDefault(change.Number) == holder))
            {
                told.Add(item.ItemId);
                return;
            }
            foreach (var change in open)
                said.TryAdd(change.Number, holder);
            Hold(holder, item, may, approved);
        }

        // Oldest first, so a change several items name is told by the one that has waited longest.
        foreach (var item in work.OrderBy(Since))
        {
            string words = $"{item.Progress}\n{item.WaitingOn}";
            var numbers = Named.Matches(words).Select(match => int.Parse(match.Groups["number"].Value, CultureInfo.InvariantCulture)).ToList();
            var open = changes.Where(change => numbers.Contains(change.Number)).ToList();
            bool inLine = open.Any(change => change.State.Contains(InLine, StringComparison.Ordinal));
            // One in line has every yes it needs, whatever its item still says.
            if (inLine)
                continue;
            if (OnManager.Match(words) is { Success: true } manager)
                HoldChanges(AgentNames.Current(WithoutThe(manager.Groups["name"].Value)), item, open, ManagerMayTake);
            else if (ApprovedByEve.IsMatch(words) && !QueueTable.IsInFlight(item.Progress))
            {
                // With no change open it has gone live, or speaks of others' approvals, whatever its item says.
                if (open.Count > 0)
                    HoldChanges(Eve, item, open, EveMayTake, approved: true);
            }
            else if (OnEve.IsMatch(words))
                HoldChanges(Eve, item, open, EveMayTake);
            else if (QueueTable.IsInFlight(item.Progress))
            {
                // A change somebody is at work on is theirs until they give it back, however its build stands.
                foreach (var change in open)
                    said.TryAdd(change.Number, item.Owner);
                // Quiet is measured from the last word anybody wrote on it, not from when its Progress began.
                if (now - item.SavedAt >= ClaimMayBeQuiet)
                    held.Add(new Holdup(AgentNames.IsNumbered(item.Owner) ? AgentNames.Current(item.Owner) : Eve, item.ItemId, $"{item.Title} ({item.ItemId})", item.SavedAt));
            }
            // His own open question holds work up as surely as an item marked Blocked, once work of eve's waits on it. What sits beneath a heading of
            // his does not wait on it; a question of eve's sits beneath the work it holds up.
            else if ((item.Status == "Blocked" || (item.Status == "Open" && !QueueTable.IsEves(item.Owner)))
                && work.Any(other => QueueTable.IsEves(other.Owner) && (other.WaitsOnIds.Contains(item.ItemId) || (item.Subject == QueueTable.ApprovalsSubject && other.ItemId == item.ParentId))))
                Hold(TheOwner, item, OwnerMayTake);
        }

        foreach (var change in changes.Where(change => !said.ContainsKey(change.Number)))
        {
            string what = $"#{change.Number.ToString(CultureInfo.InvariantCulture)} {change.Title}";
            if (change.State.Contains(InLine, StringComparison.Ordinal))
            {
                if (now - change.Since >= LineMayTake)
                    held.Add(new Holdup(TheLine, what, what, change.Since));
            }
            else if (change.State.Contains(Passed, StringComparison.Ordinal) && !change.State.Contains(Draft, StringComparison.Ordinal) && now - change.Since >= EveMayTake)
                held.Add(new Holdup(Eve, what, what, change.Since));
        }

        foreach (var item in QueueTable.Next(latest, ReadyLookedAt, now).Select(next => next.Item).Where(item => item.Recurrence.Length == 0 && item.Approved && item.Subject != Subject && !told.Contains(item.ItemId) && !held.Any(one => one.Key == item.ItemId)))
            Hold(Developers, item, ReadyMayWait);

        // Work that waited on something now settled is free with nobody told, however far down the list it stands, so it is told from when the last of it settled.
        var settled = latest.Where(item => QueueTable.IsSettled(item.Status)).ToDictionary(item => item.ItemId, Since, StringComparer.Ordinal);
        foreach (var item in QueueTable.Next(latest, int.MaxValue, now).Select(next => next.Item).Where(item => item.Recurrence.Length == 0 && !told.Contains(item.ItemId) && !held.Any(one => one.Key == item.ItemId)))
        {
            var ends = item.WaitsOnIds.Where(settled.ContainsKey).Select(id => settled[id]).ToList();
            if (ends.Count > 0 && ends.Append(Since(item)).Max() is var free && now - free >= ReadyMayWait)
                held.Add(new Holdup(Developers, item.ItemId, $"{item.Title} ({item.ItemId}), free now that what it waited on is done", free));
        }
        return held.OrderBy(one => one.Since).ToList();
    }

    private static string WithoutThe(string name) => name.StartsWith("The ", StringComparison.Ordinal) ? name[4..] : name;

    public static string Title(string holder) => TitlePrefix + holder;

    // The first sentence is for a person, the rest for whoever clears it; no clock that moves by itself, so the same holdups read the same and nothing is saved.
    public static string Describe(string holder, IReadOnlyList<Holdup> held)
        => $"{Said(holder)} holding up {held.Count.ToString(CultureInfo.InvariantCulture)} {(held.Count == 1 ? "thing" : "things")}{Ready(held)}.\n\nFor the developers:\n"
           + $"- eve clears this herself: {Clears(holder)}\n- What waits, oldest first:\n"
           + string.Join("\n", held.Select(one => $"  - {(one.Approved ? "Approved, not in line: " : "")}{one.What}, since {one.Since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)}"))
           + $"\n- {FunctionName} closes this item once nothing waits";

    private static string Ready(IReadOnlyList<Holdup> held)
        => held.Count(one => one.Approved) is > 0 and var approved ? $", {(approved == held.Count ? "all" : approved.ToString(CultureInfo.InvariantCulture))} approved and waiting to be put in line" : "";

    private static string Said(string holder) => holder switch
    {
        Eve => "I am",
        TheOwner => "You are",
        TheLine => "The line that puts changes live is",
        Developers => "Nobody has taken work that is ready, so my developers are",
        _ when holder.EndsWith(" Manager", StringComparison.Ordinal) => $"The {holder} is",
        _ => $"{holder} is",
    };

    private static string Clears(string holder) => holder switch
    {
        Eve => "put what is approved in line, and read the rest against what was asked, then approve it or say what is missing",
        TheOwner => "look for the answer he already gave, and act on it; only what he has never answered is asked, once",
        TheLine => "find the change at its head and why it does not move",
        Developers => "see whether they are running, and whether these are truly ready",
        _ when holder.EndsWith(" Manager", StringComparison.Ordinal) => "have it run now, and have it run as often as work reaches it",
        _ => "see whether its run died, and free the item for the next one",
    };

    // One change a holder: a new item at the top of Priority, an open one told what waits now, a closed one opened again, and one whose holdups cleared closed.
    public static IReadOnlyList<JsonObject> Changes(IReadOnlyList<Holdup> held, IReadOnlyList<QueueItem> latest)
    {
        var items = latest.Where(item => item.Subject == Subject && item.Title.StartsWith(TitlePrefix, StringComparison.Ordinal))
            .GroupBy(item => item.Title, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.OrderByDescending(item => item.SavedAt).First(), StringComparer.Ordinal);
        double top = latest.Where(item => !QueueTable.IsSettled(item.Status) && item.Recurrence.Length == 0).Select(item => item.Priority).DefaultIfEmpty(0).Min() - 0.001;

        var changes = new List<JsonObject>();
        var holders = held.GroupBy(one => one.Holder, StringComparer.Ordinal).ToDictionary(group => Title(group.Key), group => (group.Key, Held: (IReadOnlyList<Holdup>)group.ToList()), StringComparer.Ordinal);
        foreach (var (title, (holder, waiting)) in holders)
        {
            string description = Describe(holder, waiting);
            if (!items.TryGetValue(title, out var item))
                changes.Add(new JsonObject { ["title"] = title, ["subject"] = Subject, ["description"] = description, ["priority"] = top });
            else if (QueueTable.IsSettled(item.Status))
                changes.Add(new JsonObject { ["itemId"] = item.ItemId, ["description"] = description, ["status"] = "Open", ["priority"] = top, ["progress"] = "" });
            else if (item.Description != description)
                changes.Add(new JsonObject { ["itemId"] = item.ItemId, ["description"] = description });
        }
        changes.AddRange(items.Where(pair => !holders.ContainsKey(pair.Key) && !QueueTable.IsSettled(pair.Value.Status))
            .Select(pair => new JsonObject { ["itemId"] = pair.Value.ItemId, ["status"] = "Done", ["progress"] = "Cleared: nothing waits here now" }));
        return changes;
    }
}

// find_bottlenecks' run: the queue, since when each item reads as it does, and the open pull requests, then each holder's item saved when what waits on them changed.
public sealed class FindBottlenecks
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<DateTimeOffset> _now;

    public FindBottlenecks(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command, Func<DateTimeOffset>? now = null)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<JsonNode?> RunAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var reads = await Task.WhenAll(
            _query(QueueTable.LatestQuery(null, null, null), cancellationToken),
            _query(Bottlenecks.SinceQuery(), cancellationToken),
            _query(Bottlenecks.ChangesQuery(), cancellationToken)).ConfigureAwait(false);
        var latest = QueueTable.Read(reads[0]);
        DateTimeOffset now = _now();
        var held = Bottlenecks.Find(latest, reads[1], Bottlenecks.ReadChanges(reads[2]), now);

        var items = new List<QueueItem>();
        foreach (var change in Bottlenecks.Changes(held, latest))
        {
            var before = change["itemId"]?.ToString() is { } id ? latest.First(item => item.ItemId == id) : null;
            var (item, _) = QueueTable.Change(change, before, Bottlenecks.SavedBy, now, () => "q-" + Guid.NewGuid().ToString("N")[..10]);
            if (item is not null)
                items.Add(item);
        }
        if (items.Count > 0)
            await _command(QueueTable.AppendCommand(items), cancellationToken).ConfigureAwait(false);

        return new JsonObject
        {
            ["heldUp"] = held.Count,
            ["changed"] = items.Count,
            ["holders"] = new JsonArray(held.GroupBy(one => one.Holder, StringComparer.Ordinal).Select(group => (JsonNode)new JsonObject { ["holder"] = group.Key, ["heldUp"] = group.Count() }).ToArray()),
            ["message"] = held.Count == 0 ? "Bottlenecks: none" : $"Bottlenecks: {held.Count} held up, {items.Count} items saved",
        };
    }
}
