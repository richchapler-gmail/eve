using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;


namespace maas.Deploy;

// Every table's and function's commands as one database script, applied by ARM in one call, so the cluster runs them in order itself and Deploy
// sends no command at a time to throttle. decision-the-database-schema-is-one-arm-script
public static class DataExplorerSchemaScript
{
    public static string ScriptName(DeployContext context) => $"{context.PermanentPrefix}schema";

    // The verbs an ARM database script accepts; a seed (.set-or-append), a .drop or a .rename it refuses.
    // platform-an-arm-database-script-takes-only-create-and-alter
    private static readonly HashSet<string> ScriptVerbs = new(StringComparer.Ordinal) { ".create", ".create-or-alter", ".create-merge", ".alter", ".alter-merge", ".enable", ".add", "let" };

    // A command the script cannot hold runs in its own row after the script: a verb it refuses, a cluster-level one, and an async one,
    // which returns an operation rather than finishing in order.
    public static bool RunsInItsRow(string command)
    {
        string text = command.TrimStart();
        string verb = text.Split([' ', '\t', '\r', '\n'], 2)[0];
        return !ScriptVerbs.Contains(verb)
            || IsOfTheWholeCluster(text)
            || Regex.IsMatch(text, @"^\.\S+(\s+\S+)?\s+async\s", RegexOptions.CultureInvariant);
    }

    // One that every database on the cluster answers to, the live eve's among them.
    public static bool IsOfTheWholeCluster(string command) => Regex.IsMatch(command.TrimStart(), @"^\.\S+\s+cluster\s", RegexOptions.CultureInvariant);

    // What each table and function owns, a table made only by Import declared by its columns, put in the order their reads require.
    public static IReadOnlyList<(string Owner, string Command)> Commands(string foundryAccountName)
    {
        var owners = new List<(string Name, IReadOnlyList<string> Requires, IReadOnlyList<string> Commands)>();
        foreach (var table in DataExplorerTables.Tables())
        {
            IReadOnlyList<string> commands = (table.Kind is DataExplorerTableKind.TreebankWords or DataExplorerTableKind.WordNetWords)
                ? [$".create-merge table {table.Name} ({string.Join(", ", table.Columns)})", $".alter table {table.Name} docstring \"{table.Name.Split('_')[1]}'s words and the parts it gives them, loaded by Import.\""]
                : table.Commands.Select(command => command.Command).ToArray();
            owners.Add((table.Name, table.Requires, commands));
        }
        foreach (var function in DataExplorerTables.Functions(foundryAccountName))
            owners.Add((function.Name, function.Requires, function.Commands.Select(command => command.Command).ToArray()));

        return Ordered(owners)
            .SelectMany(owner => owner.Commands.Where(command => !RunsInItsRow(command)).Select(command => (owner.Name, command)))
            .ToArray();
    }

    // Each command its own paragraph; a blank line inside one would end it early, so its blank lines go.
    public static string Content(IEnumerable<(string Owner, string Command)> commands)
        => string.Join("\n\n", commands.Select(entry => Regex.Replace(entry.Command.Replace("\r\n", "\n"), @"\n[ \t]*\n+", "\n").Trim()));

    // ARM applies the script again only when this changes, so a deploy with nothing new runs nothing.
    public static string Tag(string content)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..16].ToLowerInvariant();

    // A column a person has ordered renamed, run before the script so its create-merge finds the new name and adds no empty one beside the old.
    // decision-a-column-rename-runs-before-the-schema-script
    public static readonly IReadOnlyList<(string Table, string From, string To)> ColumnRenames =
    [
        ("TrialSteps", "TurnId", "TranscriptId"),
        ("TurnConfigurations", "TurnId", "TranscriptId"),
        ("Logs", "TurnId", "TranscriptId"),
        ("Costs", "TurnId", "TranscriptId")
    ];

    // A column a person has ordered dropped, with what it held, run before the script, since the script's update policy is checked against the
    // table and cannot be set while the table still has a column its function no longer writes. decision-schema-changes-may-only-append
    public static readonly IReadOnlyList<(string Table, string Column)> ColumnDrops =
    [
        ("Transcripts", "PromptSummary"),
        ("Transcripts", "PromptSummaryEmbedding"),
        ("Transcripts", "ResponseSummary"),
        ("Transcripts", "ResponseSummaryEmbedding")
    ];

    // The commands one table's ordered drops need against its live columns: none when the table is absent or already dropped, otherwise each
    // drop and then the table's routing function, so the update policy writes the columns the table has a moment later, not after the script.
    public static IReadOnlyList<string> DropCommands(string table, IReadOnlyCollection<string>? liveColumns, string? routingFunction)
    {
        if (liveColumns is null)
            return [];
        var drops = ColumnDrops.Where(drop => drop.Table == table && liveColumns.Contains(drop.Column, StringComparer.Ordinal))
            .Select(drop => $".drop column {drop.Table}.{drop.Column} ifexists").ToList();
        if (drops.Count > 0 && routingFunction is not null)
            drops.Add(routingFunction);
        return drops;
    }

    // On a test copy alone, whose rows are made up: a column another change's try left on a routed table goes before the script, since the script's update
    // policy is refused while it stands and every row after it is then not attempted. On the live eve a column nobody declares still waits for the owner.
    // incident-a-tried-column-turned-other-changes-back
    public static IReadOnlyList<string> LeftoverCommands(bool isTestCopy, DataExplorerTableDefinition table, IReadOnlyCollection<string>? liveColumns)
    {
        if (!isTestCopy || liveColumns is null || DataExplorerTables.RoutingFunctionCommand(table.Name) is not { } routingFunction)
            return [];
        var leftover = liveColumns.Except(ColumnNames(string.Join(',', table.Columns)), StringComparer.Ordinal).Select(column => $".drop column {table.Name}.{column} ifexists").ToList();
        return leftover.Count == 0 ? [] : [.. leftover, routingFunction];
    }

    // The one command a rename needs against the table's live columns: none when the table is absent or already renamed, and a refusal
    // when both names hold a column, since joining them is a person's decision, not a deploy's.
    public static string? RenameCommand((string Table, string From, string To) rename, IReadOnlyCollection<string>? liveColumns)
    {
        if (liveColumns is null)
            return null;
        bool hasFrom = liveColumns.Contains(rename.From, StringComparer.Ordinal);
        bool hasTo = liveColumns.Contains(rename.To, StringComparer.Ordinal);
        if (hasFrom && hasTo)
            throw new InvalidOperationException($"{rename.Table} holds both {rename.From} and {rename.To}, so neither is renamed; join them by hand first.");
        return hasFrom ? $".rename column {rename.Table}.{rename.From} to {rename.To}" : null;
    }

    // A rename's commands: the rename, then the table's routing function declared again at once, since the old one still writes the old name
    // and every Event Hub row routed before the schema script runs would otherwise be refused.
    public static IReadOnlyList<string> RenameCommands((string Table, string From, string To) rename, IReadOnlyCollection<string>? liveColumns, string? routingFunction)
    {
        if (RenameCommand(rename, liveColumns) is not { } command)
            return [];
        return routingFunction is null ? new[] { command } : new[] { command, routingFunction };
    }

    // The former name of each renamed column of a table, by its new name, so a sender not yet moved still lands its field.
    public static IReadOnlyDictionary<string, string> FormerNames(string table)
        => ColumnRenames.Where(rename => rename.Table == table).ToDictionary(rename => rename.To, rename => rename.From, StringComparer.Ordinal);

    // The column names of a schema as `.show table T cslschema` gives it, "Name:type, Name:type".
    public static IReadOnlyList<string> ColumnNames(string cslSchema)
        => cslSchema
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(column => column.Split(':', 2)[0].Trim())
            .Where(name => name.Length > 0)
            .ToArray();

    // Kahn's order: an owner after every owner it reads, the declared order kept among equals; a cycle keeps its declared order.
    private static IReadOnlyList<(string Name, IReadOnlyList<string> Requires, IReadOnlyList<string> Commands)> Ordered(
        IReadOnlyList<(string Name, IReadOnlyList<string> Requires, IReadOnlyList<string> Commands)> owners)
    {
        var names = owners.Select(owner => owner.Name).ToHashSet(StringComparer.Ordinal);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<(string, IReadOnlyList<string>, IReadOnlyList<string>)>();
        var waiting = owners.ToList();
        while (waiting.Count > 0)
        {
            int next = waiting.FindIndex(owner => owner.Requires.All(required => !names.Contains(required) || placed.Contains(required) || required == owner.Name));
            var chosen = waiting[next < 0 ? 0 : next];
            waiting.Remove(chosen);
            placed.Add(chosen.Name);
            ordered.Add(chosen);
        }
        return ordered;
    }
}
