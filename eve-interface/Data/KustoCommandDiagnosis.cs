using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// The read-only checks KustoStore runs after Data Explorer refuses a command with 400, so the log says why when the response alone does not.
// Each check is one query or .show; none writes, so a check can never add a stray row to the table the command was writing.
public static class KustoCommandDiagnosis
{
    // The longest stretch of one check's result kept in the log.
    public const int ResultCharacters = 4000;

    private static readonly Regex IngestFromQuery = new(
        @"^\s*\.(?<verb>set-or-append|set-or-replace|append|set)\s+(?:async\s+)?(?<table>[A-Za-z_][A-Za-z0-9_]*)\b[^<]*<\|(?<query>.*)$",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    // The table an ingest-from-query command writes to, or null for any other command.
    public static string? TableOf(string command)
        => IngestFromQuery.Match(command ?? string.Empty) is { Success: true } match ? match.Groups["table"].Value : null;

    // The query after <|, or null for any other command; run alone, it fails with the parser's own message if the rows are what is wrong.
    public static string? QueryOf(string command)
        => IngestFromQuery.Match(command ?? string.Empty) is { Success: true } match ? match.Groups["query"].Value.Trim() : null;

    public static IReadOnlyList<KustoCommandCheck> Checks(string command, string clientRequestId, string database)
    {
        var checks = new List<KustoCommandCheck>
        {
            // Data Explorer records every command it refused with the full reason, under the request id the app sent.
            new("Data Explorer's own reason for the refusal", KustoCommandCheckKind.Management,
                $".show commands | where StartedOn > ago(1h) and ClientActivityId == {KustoText.Quote(clientRequestId)} | project StartedOn, CommandType, State, FailureReason"),

            // A command refused before it ran may be recorded under another id, or not at all; the last few failures say which.
            new("The last five commands that failed in the past fifteen minutes", KustoCommandCheckKind.Management,
                ".show commands | where StartedOn > ago(15m) and State != 'Completed' | top 5 by StartedOn desc | project StartedOn, ClientActivityId, CommandType, State, FailureReason"),
            new("Which roles the signed-in identity holds on the database", KustoCommandCheckKind.Management, $".show database {database} principal roles")
        };

        if (QueryOf(command) is { Length: > 0 } query)
            checks.Add(new("The rows alone, as a query that writes nothing", KustoCommandCheckKind.Query, query + "\n| count"));

        if (TableOf(command) is { } table)
        {
            checks.Add(new($"{table}'s columns as Data Explorer holds them", KustoCommandCheckKind.Query, $"{table} | getschema | project ColumnName, ColumnType"));
            checks.Add(new($"{table}'s update policy, which runs on every write to it", KustoCommandCheckKind.Management, $".show table {table} policy update"));
            checks.Add(new($"{table}'s ingestion and restriction settings", KustoCommandCheckKind.Management, $".show table {table} details"));
        }

        return checks;
    }

    private static readonly Regex DatatableCommand = new(
        @"^(?<head>\s*\.[a-z-]+\s+(?:async\s+)?[A-Za-z_][A-Za-z0-9_]*\b[^<]*<\|\s*)datatable\((?<schema>[^)]*)\)\s*\[(?<rows>.*)\](?<tail>.*)$",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    // The refused one-row ingest again ending "| take 0", so Data Explorer checks the write but stores nothing, once as it was and once per value
    // held plain; the value whose hold turns a refusal into an acceptance is the one it rejects.
    public static IReadOnlyList<KustoCommandProbe> ZeroRowProbes(string command)
    {
        var match = DatatableCommand.Match(command ?? string.Empty);
        if (!match.Success)
            return [];

        var columns = SplitTopLevel(match.Groups["schema"].Value)
            .Select(column => column.Split(':', 2))
            .Where(parts => parts.Length == 2)
            .Select(parts => (Name: parts[0].Trim(), Type: parts[1].Trim().ToLowerInvariant()))
            .ToArray();
        var values = SplitTopLevel(match.Groups["rows"].Value).Select(value => value.Trim()).ToArray();
        if (columns.Length == 0 || columns.Length != values.Length)
            return [];

        string Compose(IReadOnlyList<string> row)
            => $"{match.Groups["head"].Value}datatable({match.Groups["schema"].Value})\n[\n    {string.Join(", ", row)}\n]{match.Groups["tail"].Value.TrimEnd()}\n| take 0";

        var probes = new List<KustoCommandProbe> { new("the whole write, storing no row", Compose(values)) };
        for (int index = 0; index < columns.Length; index++)
        {
            string plain = PlainValue(columns[index].Type);
            if (string.Equals(values[index], plain, StringComparison.Ordinal))
                continue;

            var held = values.ToArray();
            held[index] = plain;
            probes.Add(new($"{columns[index].Name} held at {plain}", Compose(held)));
        }

        return probes;
    }

    // What the probes say together: which holds turned the refusal into an acceptance.
    public static string ProbeSummary(IReadOnlyList<(KustoCommandProbe Probe, bool Accepted)> results)
    {
        if (results.Count == 0)
            return "No probe could be built from this command.";
        if (results[0].Accepted)
            return "The whole write is accepted when it stores no row, so Data Explorer refuses the row itself as it is stored, not the command's text; the held values below cannot separate that.";

        var cured = results.Skip(1).Where(result => result.Accepted).Select(result => result.Probe.Name).ToArray();
        return cured.Length == 0
            ? "The write is refused with every single value held plain, so the refusal is in the command's shape (its schema, its project or the table), not in one value."
            : "The refusal stops only when " + string.Join("; or when ", cured) + ".";
    }

    private static string PlainValue(string type) => type switch
    {
        "int" => "int(0)",
        "long" => "long(0)",
        "real" or "double" => "real(0)",
        "bool" or "boolean" => "false",
        "datetime" or "date" => "datetime(2000-01-01)",
        "timespan" or "time" => "timespan(0)",
        "dynamic" => "dynamic(null)",
        "guid" => "guid(00000000-0000-0000-0000-000000000000)",
        _ => "\"\""
    };

    // Splits on commas outside quotes and brackets, honouring backslash escapes inside a quoted string.
    public static IReadOnlyList<string> SplitTopLevel(string text)
    {
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        int depth = 0;
        char? quote = null;
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (quote is not null)
            {
                current.Append(character);
                if (character == '\\' && index + 1 < text.Length)
                    current.Append(text[++index]);
                else if (character == quote)
                    quote = null;
                continue;
            }

            switch (character)
            {
                case '"' or '\'':
                    quote = character;
                    break;
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}':
                    depth--;
                    break;
                case ',' when depth == 0:
                    parts.Add(current.ToString());
                    current.Clear();
                    continue;
            }

            current.Append(character);
        }

        if (current.ToString().Trim().Length > 0)
            parts.Add(current.ToString());
        return parts;
    }

    // One check's line for the log: its number, its name, then what came back or why it could not be read, cut to ResultCharacters.
    public static string Line(int number, int count, string subject, KustoCommandCheck check, string? result, string? failure)
    {
        string said = failure is null ? "returned " + Cut(result ?? string.Empty) : "could not run: " + Cut(failure);
        return $"Diagnose {subject} {number}/{count}: {check.Name}. {said} csl={check.Text}";
    }

    public static string Cut(string text)
        => text.Length <= ResultCharacters ? text : text[..ResultCharacters] + $"… ({text.Length - ResultCharacters} more characters)";
}

public enum KustoCommandCheckKind
{
    Query,
    Management
}

// One read-only check: what it asks, and whether it goes to the query or the management endpoint.
public sealed record KustoCommandCheck(string Name, KustoCommandCheckKind Kind, string Text);

// One zero-row probe: what it holds plain, and the command it sends.
public sealed record KustoCommandProbe(string Name, string Command);
