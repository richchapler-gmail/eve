using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tool: get_queue_items, the queue's items, eve's and the owner's, each as its latest row or as it stood at a moment, What's Next, In Flight, Burndown, or one item's whole history; and MCP tool:
// set_queue_item, a new item or a change to one, appended as a new row so nothing about an item is ever lost, one that ends freeing what waited on it alone; and MCP tool: enter_queue_asks,
// the queue manager's one turn, each ask the person made in it entered on its item or as a new one.
public sealed class QueueItems
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<string, string, string, CancellationToken, Task<(string Text, string Error, long InputTokens, long OutputTokens)>> _ask;
    private readonly Func<CancellationToken, Task<string>> _askModel;
    private readonly Action<string> _warn;
    private readonly Action<string> _fail;

    public QueueItems(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command, Func<DateTimeOffset>? now = null,
        Func<string, string, string, CancellationToken, Task<(string Text, string Error, long InputTokens, long OutputTokens)>>? ask = null, Func<CancellationToken, Task<string>>? askModel = null,
        Action<string>? warn = null, Action<string>? fail = null)
    {
        _fail = fail ?? (_ => { });
        _warn = warn ?? (_ => { });
        _askModel = askModel ?? (_ => Task.FromResult(EvaluationTools.EmbeddedCatalog().RestateModel));
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _ask = ask ?? ((_, _, _, _) => Task.FromResult((string.Empty, "no model is known to the function app", 0L, 0L)));
    }

    // MCP tool: the person asking's newest turn, or the newest holding search, read by a small model beside the open items' titles; each ask in it, in their
    // own words, is appended to the item it belongs to or added as a new item, and the answer says what was entered and what the call used.
    public async Task<JsonNode?> EnterAsksAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Text(body, NameAskingUser.UserIdField) is not { } person)
            return new JsonObject { ["entered"] = 0, ["message"] = "No person was named, so no turn is read." };
        var rows = await _query(QueueAsks.TurnQuery(person, Text(body, "search")), cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0 || rows[0].Text("Prompt") is not { Length: > 0 } prompt)
            return new JsonObject { ["entered"] = 0, ["message"] = "No transcript of yours was found, so nothing was entered." };
        var turn = new QueueAsks.Turn(rows[0].Text("ExchangeId") ?? string.Empty, prompt, (rows[0].Time("Timestamp") ?? _now()).UtcDateTime);

        var open = QueueTable.Read(await _query(QueueTable.LatestQuery(null, null, null), cancellationToken).ConfigureAwait(false))
            .Where(item => item.Status is not ("Done" or "Dropped")).ToList();
        string model = await _askModel(cancellationToken).ConfigureAwait(false);
        var (text, error, inputTokens, outputTokens) = await _ask(model, QueueAsks.Instruction, QueueAsks.Prompt(turn, open), cancellationToken).ConfigureAwait(false);
        var usage = new JsonObject { ["model"] = model, ["inputTokens"] = inputTokens, ["outputTokens"] = outputTokens, ["costsCaller"] = QueueAsks.Caller };
        if (error.Length > 0)
            return new JsonObject { ["entered"] = 0, ["turn"] = turn.ExchangeId, ["usage"] = usage, ["message"] = "The queue manager's call failed: " + error };

        var outcome = QueueAsks.Entries(turn, QueueAsks.Parse(text), open.ToDictionary(item => item.ItemId, StringComparer.Ordinal));
        var items = new List<QueueItem>();
        var refused = outcome.Refused.Select(pair => (JsonNode)new JsonObject { ["words"] = pair.Ask.Words, ["reason"] = pair.Reason }).ToList();
        DateTimeOffset now = _now();
        foreach (var entry in outcome.Entries)
        {
            var latest = entry.ItemId is null ? null : open.First(item => item.ItemId == entry.ItemId);
            var (item, refusal) = QueueTable.Change(entry.Change, latest, person, now, () => "q-" + Guid.NewGuid().ToString("N")[..10]);
            if (item is null)
                refused.Add(new JsonObject { ["words"] = entry.Change["description"]?.ToString() ?? entry.Change["comment"]?.ToString(), ["reason"] = refusal });
            else
                items.Add(item);
        }
        if (items.Count > 0)
            await _command(QueueTable.AppendCommand(items), cancellationToken).ConfigureAwait(false);

        return new JsonObject
        {
            ["entered"] = items.Count,
            ["turn"] = turn.ExchangeId,
            ["said"] = turn.Prompt,
            ["items"] = new JsonArray(items.Select(item => (JsonNode)new JsonObject
            {
                ["itemId"] = item.ItemId,
                ["title"] = item.Title,
                ["new"] = open.All(existing => existing.ItemId != item.ItemId),
            }).ToArray()),
            ["refused"] = new JsonArray(refused.ToArray()),
            ["usage"] = usage,
            ["message"] = $"Queue manager: {items.Count} entered, {refused.Count} refused, {inputTokens} tokens in, {outputTokens} out",
        };
    }

    // Private: get_approvals, the yes-or-no questions waiting on the person asking, read by eve-service's panel as that person, signed in as themselves.
    public async Task<JsonNode?> GetApprovalsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string person = Text(body, NameAskingUser.UserIdField) ?? "";
        var latest = QueueTable.Read(await _query(QueueTable.LatestQuery(person, QueueTable.ApprovalsSubject, null), cancellationToken).ConfigureAwait(false));
        return new JsonObject { ["questions"] = new JsonArray(QueueTable.Approvals(latest, person).Select(item => (JsonNode?)QueueTable.ApprovalJson(item)).ToArray()) };
    }

    // Private: answer_approval, the person's own Yes or No on one of those questions, pressed in eve-service's panel; the id is their token's, never the body's.
    public async Task<JsonNode?> AnswerApprovalAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string person = Text(body, NameAskingUser.UserIdField) ?? "";
        var latest = Text(body, "itemId") is { } itemId
            ? QueueTable.LatestWithItsComment(QueueTable.Read(await _query(QueueTable.HistoryQuery(itemId), cancellationToken).ConfigureAwait(false)))
            : null;
        var (item, refusal) = QueueTable.Answer(body, latest, person, _now());
        if (item is null)
            return new JsonObject { ["saved"] = false, ["message"] = refusal };
        string answer = item.Approved ? "answered Yes" : "answered No, so what it asked is not to be done";
        await SaveEndedAsync(item, person, answer, cancellationToken).ConfigureAwait(false);
        if (ApprovedChanges.Lost(item) is { } lost)
            _fail(lost);
        return new JsonObject { ["saved"] = true };
    }

    // Private, run by the clock's reading alone: the question's row with the yes taken from what he said, kept only while the question stands as it was read.
    // Answers why it was not saved, or nothing. decision-what-he-asked-for-goes-live-without-a-press
    public async Task<string> PutLiveAsync(QueueItem asked, IReadOnlyList<SaidByTheOwner> said, string commit, string why, CancellationToken cancellationToken)
    {
        var latest = QueueTable.Latest(QueueTable.Read(await _query(QueueTable.HistoryQuery(asked.ItemId), cancellationToken).ConfigureAwait(false)));
        if (latest is null || QueueTable.Approvals([latest], asked.Owner).Count == 0)
            return QueueTable.AlreadyAnswered;
        if (latest.SavedAt != asked.SavedAt)
            return QueueTable.Reworded;
        await SaveEndedAsync(ApprovedFromWords.Row(latest, said, commit, why, _now()), "eve", "answered Yes, by what the owner had asked for", cancellationToken).ConfigureAwait(false);
        return "";
    }

    // An item that ends and what waited on it alone, read only then and written in the one append, so it is never Done with what waited left behind.
    private async Task<IReadOnlyList<QueueItem>> SaveEndedAsync(QueueItem item, string savedBy, string? how, CancellationToken cancellationToken)
    {
        var freed = QueueTable.Freed(QueueTable.Read(await _query(QueueTable.LatestQuery(null, null, null), cancellationToken).ConfigureAwait(false)), item, savedBy, item.SavedAt, how);
        await _command(QueueTable.AppendCommand([item, .. freed.Where(each => each.SavedAt == item.SavedAt)]), cancellationToken).ConfigureAwait(false);
        return freed;
    }

    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Text(body, "itemId") is { Length: > 0 } itemId)
        {
            string asking = await PersonAsync(body, cancellationToken).ConfigureAwait(false);
            var history = QueueTable.Read(await _query(QueueTable.HistoryQuery(itemId), cancellationToken).ConfigureAwait(false)).Select(item => item with { Owner = QueueTable.OwnerFor(item.Owner, asking) });
            return new JsonObject { ["you"] = asking, ["itemId"] = itemId, ["history"] = new JsonArray(history.Select(item => (JsonNode?)QueueTable.Json(item)).ToArray()) };
        }

        if (Count(body, "next") is int next and > 0)
        {
            string asking = await PersonAsync(body, cancellationToken).ConfigureAwait(false);
            var changes = ChangedAsync(null, cancellationToken);
            var all = QueueTable.Read(await _query(QueueTable.LatestQuery(null, null, null), cancellationToken).ConfigureAwait(false));
            var changed = await changes.ConfigureAwait(false);
            var everyones = all.Select(item => item with { Owner = QueueTable.OwnerFor(item.Owner, asking) }).ToList();
            string whose = QueueTable.OwnerFor(Text(body, "owner")?.Trim() ?? QueueTable.Eve, asking);
            return new JsonObject { ["you"] = asking, ["items"] = new JsonArray(QueueTable.Next(everyones, next, _now(), whose).Select(each =>
            {
                var json = QueueTable.Json(each.Item, changed);
                json["because"] = each.Because;
                return (JsonNode?)json;
            }).ToArray()) };
        }

        if (body["inFlight"] is JsonValue flag && flag.TryGetValue(out bool inFlight) && inFlight)
        {
            string asking = await PersonAsync(body, cancellationToken).ConfigureAwait(false);
            var changes = ChangedAsync(null, cancellationToken);
            var all = QueueTable.Read(await _query(QueueTable.LatestQuery(null, null, null), cancellationToken).ConfigureAwait(false));
            var progress = await _query(QueueTable.ProgressHistoryQuery(), cancellationToken).ConfigureAwait(false);
            var changed = await changes.ConfigureAwait(false);
            return new JsonObject { ["you"] = asking, ["now"] = _now().ToString("o"), ["items"] = new JsonArray(QueueTable.InFlight(all, progress).Select(working =>
            {
                var json = QueueTable.Json(working.Item with { Owner = QueueTable.OwnerFor(working.Item.Owner, asking) }, changed);
                json["since"] = working.Since.ToString("o");
                json["usualMinutes"] = working.UsualMinutes is double usual ? (JsonNode?)Math.Round(usual, 1) : null;
                return (JsonNode?)json;
            }).ToArray()) };
        }

        if (Count(body, "burndown") is int days and > 0)
        {
            string asking = await PersonAsync(body, cancellationToken).ConfigureAwait(false);
            var zone = Zone(Text(body, "timeZone"));
            var burndown = QueueTable.Burndown(await _query(QueueTable.BurndownQuery(), cancellationToken).ConfigureAwait(false), days, _now(), zone);
            return new JsonObject { ["you"] = asking, ["timeZone"] = zone.Id, ["days"] = new JsonArray(burndown.Select(day => (JsonNode?)new JsonObject
            {
                ["date"] = day.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                ["owner"] = QueueTable.OwnerFor(day.Owner, asking),
                ["opened"] = day.Opened,
                ["completed"] = day.Completed,
                ["closed"] = day.Closed,
                ["open"] = day.Open,
            }).ToArray()) };
        }

        // Owner, the value before sign-ins were named, is read as the person asking, so their queue holds what was theirs before.
        string person = await PersonAsync(body, cancellationToken).ConfigureAwait(false);
        string? owner = Text(body, "owner") is { } named ? (QueueTable.OwnerFor(named, person) == person && QueueTable.IsPerson(person) ? $"{person},{QueueTable.OwnerAlias}" : named) : null;
        if (Text(body, "asOf") is { } asOfText && !DateTimeOffset.TryParse(asOfText, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out _))
            return new JsonObject { ["you"] = person, ["items"] = new JsonArray(), ["message"] = "asOf is a moment written as ISO 8601, such as 2026-12-21T15:00:00Z." };
        DateTimeOffset? asOf = Text(body, "asOf") is { } given ? DateTimeOffset.Parse(given, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal) : null;
        var listChanges = ChangedAsync(asOf, cancellationToken);
        var items = QueueTable.Read(await _query(QueueTable.LatestQuery(owner, Text(body, "subject"), Text(body, "status"), asOf), cancellationToken).ConfigureAwait(false))
            .Select(item => item with { Owner = QueueTable.OwnerFor(item.Owner, person) });
        var listChanged = await listChanges.ConfigureAwait(false);
        var answer = new JsonObject { ["you"] = person, ["items"] = new JsonArray(items.Select(item => (JsonNode?)QueueTable.Json(item, listChanged)).ToArray()) };
        if (asOf is { } moment) answer["asOf"] = moment.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        return answer;
    }

    // Asked beside the items and awaited after them, so the list is no slower for it.
    private async Task<IReadOnlyDictionary<string, DateTimeOffset>> ChangedAsync(DateTimeOffset? asOf, CancellationToken cancellationToken)
        => QueueTable.Changed(await _query(QueueTable.ChangedQuery(asOf), cancellationToken).ConfigureAwait(false));

    // The tool as it is called from outside; the clock's own saves go straight to SetAsync, since only they may write as one of eve's own.
    public async Task<JsonNode?> SetAskedAsync(JsonObject body, CancellationToken cancellationToken)
        => ManagerAsks.OutsideRefusal(body, (ListIn(body["items"]) ?? []).OfType<JsonObject>()) is { } refusal ? new JsonObject { ["saved"] = false, ["message"] = refusal }
            : await SetAsync(body, cancellationToken).ConfigureAwait(false);

    public async Task<JsonNode?> SetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string savedBy = NameAskingUser.SavedBy(body);
        bool agent = AgentAccess.Asking(body) is not null;
        string person = agent ? await PersonAsync(body, cancellationToken).ConfigureAwait(false) : savedBy;
        var many = ListIn(body["items"]);
        if (many is null && body["items"] is not null)
            return new JsonObject { ["saved"] = false, ["message"] = "Not saved: items is a JSON list of objects." };
        if (many is not null)
        {
            if (agent && many.OfType<JsonObject>().Any(one => QueueTable.AgentApprovalRefusal(one, null) is not null))
                return RefusedYes(savedBy, null, QueueTable.AgentsDoNotApprove);
            if (many.Count > 0 && many.All(one => one is JsonObject change && Text(change, "itemId") is not null))
                return await ChangeManyAsync(many, savedBy, person, agent, cancellationToken).ConfigureAwait(false);
            var (added, manyRefusal) = QueueTable.AddMany(many, savedBy, _now(), () => "q-" + Guid.NewGuid().ToString("N")[..10], person);
            manyRefusal ??= added!.Select(each => QueueTable.TitleRefusal(each, null)).FirstOrDefault(why => why is not null);
            if (added is null || manyRefusal is not null)
                return new JsonObject { ["saved"] = false, ["message"] = manyRefusal };
            await _command(QueueTable.AppendCommand(added), cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["saved"] = true, ["added"] = added.Count, ["itemIds"] = new JsonArray(added.Select(item => (JsonNode?)item.ItemId).ToArray()) };
        }

        QueueItem? latest = null;
        if (Text(body, "itemId") is { Length: > 0 } itemId)
        {
            var history = QueueTable.Read(await _query(QueueTable.HistoryQuery(itemId), cancellationToken).ConfigureAwait(false));
            latest = Text(body, "addComment") is null ? QueueTable.Latest(history) : QueueTable.LatestWithItsComment(history);
            if (latest is null)
                return new JsonObject { ["saved"] = false, ["message"] = $"Not saved: no item {itemId}; leave itemId out to add a new one." };
            if (QueueTable.StaleRefusal(body, latest) is { } stale)
                return new JsonObject { ["saved"] = false, ["message"] = stale, ["item"] = QueueTable.Json(latest) };
        }

        if (agent && QueueTable.AgentApprovalRefusal(body, latest) is { } notTheirs)
            return RefusedYes(savedBy, latest, notTheirs);
        var (item, refusal) = QueueTable.Change(body, latest, savedBy, _now(), () => "q-" + Guid.NewGuid().ToString("N")[..10], person);
        if (item is null || (refusal = QueueTable.TitleRefusal(item, latest)) is not null)
            return new JsonObject { ["saved"] = false, ["message"] = refusal };
        IReadOnlyList<QueueItem> freed = [];
        if (QueueTable.IsSettled(item.Status) && latest is not null && !QueueTable.IsSettled(latest.Status))
            freed = await SaveEndedAsync(item, savedBy, null, cancellationToken).ConfigureAwait(false);
        else
            await _command(QueueTable.AppendCommand([item]), cancellationToken).ConfigureAwait(false);
        var answer = new JsonObject { ["saved"] = true, ["item"] = QueueTable.Json(item) };
        if (QueueTable.CameRound(body, item) is { } round)
            answer["message"] = round;
        if (item.Comment != latest?.Comment && ApprovalProof.Reminder(item.Comment) is { } reminder)
            answer["message"] = reminder;
        if (freed.Count > 0)
            answer["freed"] = new JsonArray(freed.Select(each => (JsonNode)new JsonObject { ["itemId"] = each.ItemId, ["title"] = each.Title, ["owner"] = QueueTable.OwnerFor(each.Owner, person) }).ToArray());
        return answer;
    }

    // items as a list, or as the text of one, since a chat offers no field that is a list of objects.
    private static JsonArray? ListIn(JsonNode? items)
    {
        if (items is JsonArray list)
            return list;
        try
        {
            return items is JsonValue value && value.TryGetValue(out string? text) ? JsonNode.Parse(text) as JsonArray : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    // Several items changed at once: the list is read once and written once, and nothing is saved unless every change can be.
    private async Task<JsonNode> ChangeManyAsync(JsonArray many, string savedBy, string person, bool agent, CancellationToken cancellationToken)
    {
        var read = QueueTable.Read(await _query(QueueTable.LatestQuery(null, null, null), cancellationToken).ConfigureAwait(false));
        if (agent && many.OfType<JsonObject>().Select(one => (One: one, Before: read.FirstOrDefault(item => item.ItemId == Text(one, "itemId")))).FirstOrDefault(one => QueueTable.AgentApprovalRefusal(one.One, one.Before) is not null) is { One: not null } theirs)
            return RefusedYes(savedBy, theirs.Before, QueueTable.AgentsDoNotApprove);
        var (changed, refusal) = QueueTable.ChangeMany(many, read, savedBy, _now(), person);
        if (changed is null)
            return new JsonObject { ["saved"] = false, ["message"] = refusal };
        await _command(QueueTable.AppendCommand(changed), cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["saved"] = true, ["changed"] = many.Count, ["freed"] = new JsonArray(changed.Skip(many.Count).Select(item => (JsonNode?)item.ItemId).ToArray()) };
    }

    // The items whose notes have outgrown their use, written again with the newest alone and all of them left in the item's history; how many, some each time,
    // since every row travels in one command. decision-an-item-carries-its-newest-note-and-its-history-the-rest
    public async Task<int> ShortenNotesAsync(CancellationToken cancellationToken)
    {
        var rows = await _query(QueueNotes.Query(ManagerAsks.AskOpening), cancellationToken).ConfigureAwait(false);
        var shortened = QueueNotes.Shortened(QueueTable.Read(rows)).Take(QueueNotes.MostAtOnce).ToList();
        if (shortened.Count > 0)
            await _command(QueueTable.AppendCommand(shortened), cancellationToken).ConfigureAwait(false);
        return shortened.Count;
    }

    // A yes somebody who may not give one tried to write: said in Logs by who and where, never in the words it sent, which would put them in front of a reader.
    private JsonObject RefusedYes(string agent, QueueItem? latest, string refusal)
    {
        _warn($"{QueueTable.SetFunctionName} refused an approval written by {agent} on {latest?.ItemId ?? "a new item"}");
        return new JsonObject { ["saved"] = false, ["message"] = refusal };
    }

    // Whose queue is being read: the person asking, or for a developer, a tester or a manager the person it works for, since "you" and Owner are never the developer.
    private async Task<string> PersonAsync(JsonObject body, CancellationToken cancellationToken)
        => AgentAccess.Asking(body) is null ? Text(body, NameAskingUser.UserIdField) ?? ""
            : (await _query(QueueTable.PersonQuery, cancellationToken).ConfigureAwait(false)).Select(row => row.Text("Owner")).FirstOrDefault() ?? "";

    // A zone the host does not know is read as UTC, so a page in an unusual zone still gets its days rather than an error.
    private static TimeZoneInfo Zone(string? id)
    {
        if (id is null) return TimeZoneInfo.Utc;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    private static int? Count(JsonObject body, string name) => body[name] is JsonValue value
        ? value.TryGetValue(out int number) ? number : value.TryGetValue(out string? text) && int.TryParse(text, out int parsed) ? parsed : null
        : null;

    private static string? Text(JsonObject body, string name)
        => body[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}
