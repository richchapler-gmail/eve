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

    // Who a row copied from DECISIONS.md was saved by, so the file's later edits follow it into the table and a change made with set_decision is never
    // written over by the file.
    public const string FileSavedBy = "DECISIONS.md";

    // Each section of DECISIONS.md, its name and its body as written; a heading that is not a decision-, platform- or incident- name is an index of
    // links, not a section, and ends the one before it.
    public static IReadOnlyList<(string DecisionId, string Body)> Sections(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var sections = new List<(string, string)>();
        string? name = null;
        var body = new List<string>();
        void Close()
        {
            if (name is not null && sections.All(section => section.Item1 != name))
                sections.Add((name, SectionBody(body)));
            name = null;
            body.Clear();
        }
        foreach (string line in markdown.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Close();
                string heading = line[3..].Trim();
                if (KindOf(heading) is not null && heading.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-'))
                    name = heading;
                continue;
            }
            if (name is not null)
                body.Add(line);
        }
        Close();
        return sections;
    }

    // A section's text without the blank lines around it or the rule that parts it from the next.
    private static string SectionBody(List<string> lines)
    {
        string text = string.Join("\n", lines).Trim();
        return text.EndsWith("\n---", StringComparison.Ordinal) ? text[..^4].TrimEnd() : text == "---" ? "" : text;
    }

    // The claim a section's name makes, as words: decision-a-failed-read-is-not-an-empty-result reads "A failed read is not an empty result".
    public static string TitleOf(string decisionId)
    {
        string words = decisionId.Split('-', 2) is [_, var rest] ? rest.Replace('-', ' ') : decisionId;
        return words.Length == 0 ? decisionId : char.ToUpperInvariant(words[0]) + words[1..];
    }

    // The rows that bring the table level with the file: a section it lacks, and a section edited in the file while its latest row is still the file's.
    public static IReadOnlyList<Decision> FromFile(IReadOnlyList<(string DecisionId, string Body)> sections, IReadOnlyDictionary<string, Decision> latest, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(latest);
        var rows = new List<Decision>();
        foreach (var (decisionId, body) in sections.Where(section => section.Body.Length > 0))
        {
            if (!latest.TryGetValue(decisionId, out var row))
                rows.Add(new Decision(decisionId, now, FileSavedBy, KindOf(decisionId)!, TitleOf(decisionId), body, "", "", InForce, "", "", ""));
            else if (row.SavedBy == FileSavedBy && row.Decided != body)
                rows.Add(row with { SavedAt = now, Decided = body });
        }
        return rows;
    }

    // Whether the table holds the file: sections whose latest row says the same text, sections it lacks or holds differently, and sections changed in
    // the table since with set_decision, which the table now owns.
    public static (int Same, IReadOnlyList<string> Missing, IReadOnlyList<string> ChangedInTable) Compare(IReadOnlyList<(string DecisionId, string Body)> sections, IReadOnlyDictionary<string, Decision> latest)
    {
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(latest);
        int same = 0;
        var missing = new List<string>();
        var changed = new List<string>();
        foreach (var (decisionId, body) in sections.Where(section => section.Body.Length > 0))
        {
            if (latest.TryGetValue(decisionId, out var row) && row.Decided == body)
                same++;
            else if (row is not null && row.SavedBy != FileSavedBy)
                changed.Add(decisionId);
            else
                missing.Add(decisionId);
        }
        return (same, missing, changed);
    }

    public const string EveryLatestQuery = $"{EveTables.Decisions} | summarize arg_max(SavedAt, *) by DecisionId | project {Columns}";

    // A query's reply, as Data Explorer's REST API gives it, read into decisions by each column's name.
    public static IReadOnlyList<Decision> FromQueryReply(string reply)
    {
        var table = JsonNode.Parse(reply)?["Tables"]?[0] ?? throw new InvalidOperationException("Data Explorer's reply held no table.");
        var names = table["Columns"]!.AsArray().Select(column => column!["ColumnName"]!.GetValue<string>()).ToList();
        var decisions = new List<Decision>();
        foreach (var row in table["Rows"]!.AsArray())
        {
            string Cell(string name)
            {
                int index = names.IndexOf(name);
                return index >= 0 && row![index] is JsonValue value ? value.TryGetValue(out string? text) ? text : value.ToJsonString() : "";
            }
            if (Cell("DecisionId").Length == 0 || !DateTimeOffset.TryParse(Cell("SavedAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var savedAt))
                continue;
            decisions.Add(new Decision(Cell("DecisionId"), savedAt, Cell("SavedBy"), Cell("Kind"), Cell("Title"), Cell("Decided"), Cell("Why"),
                Cell("ReopensIf"), Cell("Status"), Cell("ReplacedBy"), Cell("Subject"), Cell("ItemId")));
        }
        return decisions;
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
