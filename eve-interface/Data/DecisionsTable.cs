using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One decision as one row of Decisions: a choice made, how Azure behaves where it surprises, or a mistake easily repeated, with one id for life.
public sealed record Decision(string DecisionId, DateTimeOffset SavedAt, string SavedBy, string Kind, string Title, string Decided, string Why,
    string ReopensIf, string Status, string ReplacedBy, string Subject, string ItemId);

// get_decisions' and set_decision's reading and writing of Decisions: a change is a new row for the same id, never an update, so a decision's
// history reads in order. decision-decisions-are-a-table-of-their-own
public static class DecisionsTable
{
    public const string GetFunctionName = "get_decisions";
    public const string SetFunctionName = "set_decision";

    public static readonly string[] Kinds = ["Decision", "Platform", "Incident"];
    public const string InForce = "In Force";
    public const string Replaced = "Replaced";
    public static readonly string[] Statuses = [InForce, Replaced];

    private const string Columns = "DecisionId, SavedAt, SavedBy, Kind, Title, Decided, Why, ReopensIf, Status, ReplacedBy, Subject, ItemId";

    // The kind an id's first word names, decision-, platform- or incident-, as DECISIONS.md has always named its sections; null for any other.
    public static string? KindOf(string decisionId)
    {
        string first = decisionId.Split('-', 2)[0];
        return Kinds.FirstOrDefault(kind => string.Equals(kind, first, StringComparison.OrdinalIgnoreCase));
    }

    // Each decision as its latest row, narrowed by kind, subject, status or words anywhere in it, newest first: every one
    // when no count is given. Total is how many match, on each row, so a list cut short says so.
    public static string LatestQuery(string? kind, string? subject, string? status, string? words, int? count)
    {
        var filters = new List<string>();
        if (!string.IsNullOrWhiteSpace(kind)) filters.Add($"Kind == {KustoText.Quote(kind.Trim())}");
        if (!string.IsNullOrWhiteSpace(subject)) filters.Add($"Subject == {KustoText.Quote(subject.Trim())}");
        if (!string.IsNullOrWhiteSpace(status)) filters.Add($"Status == {KustoText.Quote(status.Trim())}");
        if (!string.IsNullOrWhiteSpace(words)) filters.Add($"(DecisionId has {KustoText.Quote(words.Trim())} or Title has {KustoText.Quote(words.Trim())} or Decided has {KustoText.Quote(words.Trim())} or Why has {KustoText.Quote(words.Trim())})");
        string where = filters.Count == 0 ? string.Empty : " | where " + string.Join(" and ", filters);
        string newest = count is { } asked ? $"top {Math.Max(asked, 1).ToString(CultureInfo.InvariantCulture)} by SavedAt desc" : "order by SavedAt desc";
        return $"let Latest = materialize({EveTables.Decisions} | summarize arg_max(SavedAt, *) by DecisionId{where}); Latest | extend Total = toscalar(Latest | count) | {newest} | project {Columns}, Total";
    }

    // The latest row of each decision named.
    public static string NamedQuery(IReadOnlyList<string> decisionIds)
        => $"{EveTables.Decisions} | where DecisionId in ({string.Join(", ", decisionIds.Select(KustoText.Quote))}) | summarize arg_max(SavedAt, *) by DecisionId | project {Columns}";

    public static string HistoryQuery(string decisionId)
        => $"{EveTables.Decisions} | where DecisionId == {KustoText.Quote(decisionId)} | order by SavedAt asc | project {Columns}";

    public static IReadOnlyList<Decision> Read(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => !string.IsNullOrEmpty(row.Text("DecisionId")) && row.Time("SavedAt") is not null)
            .Select(row => new Decision(row.Text("DecisionId")!, row.Time("SavedAt")!.Value, row.Text("SavedBy") ?? "", row.Text("Kind") ?? "",
                row.Text("Title") ?? "", row.Text("Decided") ?? "", row.Text("Why") ?? "", row.Text("ReopensIf") ?? "", row.Text("Status") ?? "",
                row.Text("ReplacedBy") ?? "", row.Text("Subject") ?? "", row.Text("ItemId") ?? ""))
            .ToList();

    // A new row from a call and the decision's latest row, if it has one: a field left out keeps its value. A new decision needs its title and what
    // was decided; its kind is read from its id when not given; Replaced needs what replaced it, and In Force carries no ReplacedBy.
    public static (Decision? Decision, string? Refusal) Change(JsonObject body, Decision? latest, string savedBy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(body);
        string? Given(string name) => body[name] is JsonValue value && value.TryGetValue(out string? text) ? text?.Trim() : null;

        string decisionId = Given("decisionId") ?? "";
        if (decisionId.Length == 0)
            return (null, "Not saved: a decision needs its id, its name in lowercase words joined by hyphens.");
        if (!decisionId.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-') || !char.IsAsciiLetterLower(decisionId[0]))
            return (null, "Not saved: an id is lowercase letters, digits and hyphens, starting with a letter.");

        string kind = Given("kind") is { Length: > 0 } namedKind ? namedKind : latest?.Kind is { Length: > 0 } kept ? kept : KindOf(decisionId) ?? "";
        if (!Kinds.Contains(kind, StringComparer.Ordinal))
            return (null, $"Not saved: kind is one of {string.Join(", ", Kinds)}, or read from an id that starts with one.");

        string title = Given("title") ?? latest?.Title ?? "";
        string decided = Given("decided") ?? latest?.Decided ?? "";
        if (title.Length == 0 || decided.Length == 0)
            return (null, "Not saved: a decision needs its title and what was decided.");

        string status = Given("status") is { Length: > 0 } namedStatus ? namedStatus : latest?.Status ?? InForce;
        if (!Statuses.Contains(status, StringComparer.Ordinal))
            return (null, $"Not saved: status is {InForce} or {Replaced}.");
        string replacedBy = status == InForce ? "" : Given("replacedBy") ?? latest?.ReplacedBy ?? "";
        if (status == Replaced && replacedBy.Length == 0)
            return (null, "Not saved: a replaced decision names the one that replaced it.");

        return (new Decision(decisionId, now, savedBy, kind, title, decided, Given("why") ?? latest?.Why ?? "", Given("reopensIf") ?? latest?.ReopensIf ?? "",
            status, replacedBy, Given("subject") ?? latest?.Subject ?? "", Given("itemId") ?? latest?.ItemId ?? ""), null);
    }

    // Why one of eve's own may not save this, or null: find_answer has a run act on a decision without asking, so an agent writes no yes in one and
    // changes only a decision whose every row is its own. decision-eves-own-sign-in-with-the-least-each-needs
    public static string? AgentRefusal(JsonObject body, IReadOnlyList<Decision> history, string agent)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(history);
        if (QueueTable.WritesAYes(body, history.Count == 0 ? null : Json(history[^1])))
            return AgentsDoNotApprove;
        return history.All(row => row.SavedBy == agent) ? null : AgentsChangeTheirOwn;
    }

    public const string AgentsDoNotApprove = "Not saved: a yes is written by the owner or by eve, and a developer, a tester or a manager is neither. Say what was decided in other words.";
    public const string AgentsChangeTheirOwn = "Not saved: this decision was saved by somebody else, and a developer, a tester or a manager changes only its own. Say on the queue what should change and why.";

    public static string AppendCommand(IReadOnlyList<Decision> decisions)
    {
        ArgumentNullException.ThrowIfNull(decisions);
        if (decisions.Count == 0)
            throw new ArgumentException("An append with no rows would write nothing and still look like a write.", nameof(decisions));
        var rows = decisions.Select(decision => string.Join(", ",
            KustoText.Quote(decision.DecisionId), KustoText.Time(decision.SavedAt), KustoText.Quote(decision.SavedBy), KustoText.Quote(decision.Kind),
            KustoText.Quote(decision.Title), KustoText.Quote(decision.Decided), KustoText.Quote(decision.Why), KustoText.Quote(decision.ReopensIf),
            KustoText.Quote(decision.Status), KustoText.Quote(decision.ReplacedBy), KustoText.Quote(decision.Subject), KustoText.Quote(decision.ItemId)));
        return string.Join("\n",
            $".set-or-append {EveTables.Decisions} <|",
            "datatable(DecisionId: string, SavedAt: datetime, SavedBy: string, Kind: string, Title: string, Decided: string, Why: string, ReopensIf: string, Status: string, ReplacedBy: string, Subject: string, ItemId: string)",
            "[",
            "    " + string.Join(",\n    ", rows),
            "]",
            "| project " + Columns);
    }

    public static JsonObject Json(Decision decision)
        => new()
        {
            ["decisionId"] = decision.DecisionId,
            ["savedAt"] = decision.SavedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["savedBy"] = decision.SavedBy,
            ["kind"] = decision.Kind,
            ["title"] = decision.Title,
            ["decided"] = decision.Decided,
            ["why"] = decision.Why,
            ["reopensIf"] = decision.ReopensIf,
            ["status"] = decision.Status,
            ["replacedBy"] = decision.ReplacedBy,
            ["subject"] = decision.Subject,
            ["itemId"] = decision.ItemId,
        };
}
