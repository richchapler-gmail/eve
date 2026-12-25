using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Data;

// One rule a query meets badly: its number in the Query Optimizer's grounding, whether it breaks the rule or only may, its line, and what to write instead.
public sealed record QueryFinding(string Rule, bool Breaks, int Line, string Found, string Instead);

// validate_query's judging: the rules of .claude/skills/query-optimizer/SKILL.md a program can read from a query's own text, and Data Explorer's plan of it.
// What a query costs, and whether it gives the right rows, no text says, so a pass here is never the Query Optimizer's pass.
public static class QueryRules
{
    public const string FunctionName = "validate_query";
    public const string QueryField = "query";
    public const int LongestQuery = 65536;

    private const string PlanVerb = ".show queryplan";
    public const string NoRows = " | take 0";
    public static bool NeedsAValue(string error) => error.Contains("must be a constant", StringComparison.Ordinal);
    public static string PlanCommand(string query) => $"{PlanVerb} <| {WithNothingToRun(query.Trim())}";
    public static bool IsPlan(string command) => command.StartsWith(PlanVerb, StringComparison.Ordinal);

    private const RegexOptions Plain = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex Skipped = new("""
        ```.*?(?:```|\z)|~~~.*?(?:~~~|\z)|//[^\n]*|[hH]?@"(?:[^"]|"")*"?|[hH]?@'(?:[^']|'')*'?|[hH]?"(?:\\.|[^"\\\n])*"?|[hH]?'(?:\\.|[^'\\\n])*'?
        """.Trim(), Plain | RegexOptions.Singleline);

    // Every plugin is refused by the word that calls it, since a new one may reach out and none of eve's own queries needs one here.
    private static readonly Regex Outside = new(
        @"\bevaluate\b|\b(?:externaldata|external_data|external_table|cluster|database|workspace|app|http_request\w*|\w*sql_request|cosmosdb\w*|azure_digital_twins\w*|ai_\w+|python|r)\s*\(|\bexternaldata\b", Plain);

    private static readonly Regex Join = new(@"\bjoin\b(?<hints>[^(|;]*)", Plain);
    private static readonly Regex Kind = new(@"\bkind\s*=", Plain);
    private static readonly Regex ToScalar = new(@"\btoscalar\s*\(", Plain);
    private static readonly Regex MadeList = new(@"\bmake_(?:set|list|bag)(?:_if)?\s*\(", Plain);
    private static readonly Regex Bounded = new(@"\b(?:take|limit|top)\b", Plain);
    private static readonly Regex Constant = new(@"\bextend\s+(?<name>\w+)\s*=\s*\d+\s*(?=[|),])", Plain);
    private static readonly Regex SearchAll = new(@"(?:^|[;|(]\s*)search\b|\*\s*(?:has|contains)\b", Plain);
    private static readonly Regex Lowered = new(@"\bto(?:lower|upper)\s*\([^()]*\)\s*(?:==|!=|in\b)", Plain);
    private static readonly Regex Contains = new(@"!?\bcontains\b", Plain);
    private static readonly Regex InList = new(@"\b(?:in|has_any|has_all)~?\s*\(", Plain);
    private static readonly Regex Let = new(@"\blet\s+(?<name>\w+)\s*=(?<body>[^;]*)", Plain);
    private static readonly Regex Wrapped = new(@"^(?:materialize\s*)?\(", Plain);
    private static readonly Regex Kept = new(@"^\s*(?:materialize|toscalar|view)\s*\(|^\s*\([^()]*\)\s*\{|^\s*datatable\b|^\s*range\b|^\s*print\b", Plain);
    private static readonly Regex End = new(@"\b(?:take|limit|top|count|summarize|distinct|ago|between|datetime|print|datatable|getschema|make-series)\b", Plain);

    // Every string and comment made blank, its line breaks kept, so a word inside one is never read as the query's own and a line keeps its number.
    public static string WithoutText(string query)
        => Skipped.Replace(query, found => string.Concat(found.Value.Select(character => character == '\n' ? '\n' : ' ')));

    // The query with every toscalar, and every table looked in by an in, read to no rows: its names and types are checked all the same, and nothing is worked
    // out, since making a plan runs both of them whole. platform-a-query-plan-runs-what-stands-in-a-toscalar
    public static string WithNothingToRun(string query)
    {
        string code = WithoutText(query);
        var tables = Let.Matches(code).Where(each => HoldsRows(each.Groups["body"].Value)).Select(each => each.Groups["name"].Value).ToHashSet(StringComparer.Ordinal);
        var ends = new SortedSet<int>();
        void Close(Match opened, bool always)
        {
            int start = opened.Index + opened.Length;
            string inside = Inside(code, start);
            if (start + inside.Length < code.Length && (always || HoldsRows(inside) || tables.Contains(inside.Trim())))
                ends.Add(start + inside.Length);
        }
        foreach (Match each in ToScalar.Matches(code))
            Close(each, always: true);
        foreach (Match each in InList.Matches(code))
            Close(each, always: false);

        foreach (int end in ends.Reverse())
            query = query.Insert(end, NoRows);
        return query;
    }

    // Whether an expression is a table for certain, by a pipe of its own or one in its brackets or a materialize; a list of values or a single one has none.
    private static bool HoldsRows(string expression)
    {
        string inside = expression.Trim();
        while (Wrapped.Match(inside) is { Success: true } wrapped)
            inside = Inside(inside, wrapped.Length).Trim();
        int open = 0;
        foreach (char character in inside)
        {
            open += character switch { '(' or '{' or '[' => 1, ')' or '}' or ']' => -1, _ => 0 };
            if (open == 0 && character == '|')
                return true;
        }
        return false;
    }

    // Why a query is not sent for its plan at all, or null: a command, and one that would reach outside this database, which no check needs.
    public static string? Refusal(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return $"{FunctionName} needs a query.";
        if (query.Length > LongestQuery)
            return $"The query is longer than {LongestQuery:N0} characters.";
        string code = WithoutText(query);
        if (code.TrimStart().StartsWith('.') || code.TrimStart().StartsWith('#') || code.Contains("<|", StringComparison.Ordinal))
            return "Only a query is judged here, never a command.";
        return Outside.Match(code) is { Success: true } found ? $"A query that reaches outside this database is not judged here: {found.Value.TrimEnd('(', ' ')}." : null;
    }

    public static IReadOnlyList<QueryFinding> Read(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        string code = WithoutText(query);
        var found = new List<QueryFinding>();
        void Add(string rule, bool breaks, int at, string words, string instead)
            => found.Add(new QueryFinding(rule, breaks, code.AsSpan(0, at).Count('\n') + 1, words, instead));

        foreach (Match each in ToScalar.Matches(code))
            if (Inside(code, each.Index + each.Length) is var inside && MadeList.IsMatch(inside) && !Bounded.IsMatch(inside))
                Add("K1", true, each.Index, "A whole list is made once and then looked in for every row, so it grows as eve learns.",
                    "Join on the key, kind=leftouter or leftanti, and only for the rows already kept. A list meant to be short says so with a take or a top.");

        foreach (Match each in Join.Matches(code))
            if (!Kind.IsMatch(each.Groups["hints"].Value))
                Add("K7", true, each.Index, "A join without its kind is innerunique, which drops the left side's repeated keys without a word.", "Write the kind: join kind=inner, leftouter or leftanti.");

        foreach (Match each in Let.Matches(code))
        {
            string name = each.Groups["name"].Value;
            string body = each.Groups["body"].Value;
            int rest = each.Index + each.Length;
            if (body.Contains('|', StringComparison.Ordinal) && !Kept.IsMatch(body) && Regex.Count(code[rest..], $@"\b{Regex.Escape(name)}\b") > 1)
                Add("K4", false, each.Index, $"{name} is named more than once, and is worked out again each time.", $"let {name} = materialize(...), with every filter its readers share inside it, unless it costs next to nothing.");
        }

        foreach (Match each in Constant.Matches(code))
            if (Regex.IsMatch(code, $@"\bon\s+{Regex.Escape(each.Groups["name"].Value)}\b"))
                Add("K8", false, each.Index, "A join on a constant pairs every row with every row.", "Join on a key both sides share, or keep one side to a handful and say so.");

        foreach (Match each in SearchAll.Matches(code))
            Add("K9", false, each.Index, "Every column is searched.", "Name the column: where Column has \"word\".");
        foreach (Match each in Lowered.Matches(code))
            Add("K9", false, each.Index, "The case is changed on every row before it is compared.", "Column =~ \"word\", or in~ for a list.");
        foreach (Match each in Contains.Matches(code))
            Add("K9", false, each.Index, "contains looks inside every word and uses no index.", "has, for a whole word; contains only where part of a word is meant, with its reason.");

        if (!End.IsMatch(code))
            Add("K14", false, 0, "Nothing says where the answer ends.", "A time range, a top or a take.");

        return found.OrderByDescending(each => each.Breaks).ThenBy(each => each.Line).ToList();
    }

    // What stands between an opening bracket, already passed, and its own closing one.
    private static string Inside(string code, int from)
    {
        int open = 1;
        for (int at = from; at < code.Length; at++)
        {
            open += code[at] switch { '(' => 1, ')' => -1, _ => 0 };
            if (open == 0)
                return code[from..at];
        }
        return code[from..];
    }

    // The plan's rows are told by position, what each holds first and its content third, as Microsoft's own tool reads them.
    public static (bool Read, string? Error, long? RowsHeld) Plan(string reply)
    {
        bool read = false;
        string? error = null;
        long? held = null;
        foreach (var row in KustoTable.ReadObjects(reply))
        {
            var cells = row.Select(cell => cell.Value?.ToString() ?? string.Empty).ToArray();
            if (cells.Length < 3)
                continue;
            read |= cells[0] is "RelopTree" or "QueryPlan" or "Error";
            if (cells[0] == "Error")
                error = cells[2].Trim().Split('\n')[0].Trim();
            else if (cells[0] == "QueryPlan")
                held = RowsHeld(cells[2]);
        }
        return (read, error, held);
    }

    private static long? RowsHeld(string plan)
    {
        try
        {
            using var document = JsonDocument.Parse(plan);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("TotalRowCount", out var count) && count.TryGetInt64(out long rows) ? rows : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // notChecked is why Data Explorer's own reading is missing, so a pass by the text alone is never taken for both.
    public static JsonObject Answer(IReadOnlyList<QueryFinding> findings, string? error, long? rowsHeld, string? notChecked)
    {
        int broken = findings.Count(each => each.Breaks);
        return new JsonObject
        {
            ["passed"] = broken == 0 && error is null && notChecked is null,
            ["error"] = error,
            ["notChecked"] = notChecked,
            ["rowsHeld"] = rowsHeld,
            ["findings"] = new JsonArray(findings.Select(each => (JsonNode)new JsonObject
            {
                ["rule"] = each.Rule,
                ["verdict"] = each.Breaks ? "Breaks" : "Look",
                ["line"] = each.Line,
                ["found"] = each.Found,
                ["instead"] = each.Instead,
            }).ToArray()),
            ["message"] = $"Query: {(error is not null ? "Data Explorer refuses it" : notChecked is not null ? "not read by Data Explorer" : "read by Data Explorer")}, {broken} {(broken == 1 ? "rule" : "rules")} broken, {findings.Count - broken} to look at",
            ["notJudged"] = "What it costs, whether it gives the right rows, and every rule but K1, K4, K7, K8, K9 and K14. The Query Optimizer reads those.",
        };
    }
}
