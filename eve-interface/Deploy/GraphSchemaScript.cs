using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using maas.Data;


namespace maas.Deploy;

// What the embedded eve-graph-schema.kql declares, read out of the script so Data Explorer's table and function rows are built from it.
// The schema lives in a .kql file so it is reviewed as a schema; nothing here applies it.
public static class GraphSchemaScript
{
    private const string NodesTableName = EveTables.Nodes;
    private const string NodesViewName = EveTables.NodeFirstAndLastSeen;
    public const string NodesViewQuery = "Nodes | extend Label = \"Noun\" | summarize FirstSeen = min(Created), LastSeen = max(Created) by Id = NodeId, Label";

    private const string SchemaResourceSuffix = "eve-graph-schema.kql";

    // How a live table differs from its declaration: the declared columns it lacks, the columns it has that nothing declares,
    // and whether the shared columns stand in another order. Writes match columns by position, so any of the three refuses them:
    // eve-documentation/DECISIONS.md#platform-kusto-create-merge-adds-a-renamed-column-at-the-end
    public static TableSchemaDifference SchemaDifference(string? liveSchema, IReadOnlyList<string> declaredColumns)
    {
        var live = (liveSchema ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
        var declared = declaredColumns ?? [];
        var liveSet = live.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var declaredSet = declared.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missing = declared.Where(column => !liveSet.Contains(column)).ToArray();
        var extra = live.Where(column => !declaredSet.Contains(column)).ToArray();
        var shared = live.Where(declaredSet.Contains).ToArray();
        bool reordered = !shared.SequenceEqual(declared.Where(liveSet.Contains), StringComparer.OrdinalIgnoreCase);
        return new TableSchemaDifference(missing, extra, reordered);
    }

    // The splitter lives in KustoScriptSplitter so a test can call the real one without reading the script.
    internal static IReadOnlyList<string> ParseCommands(string script)
        => KustoScriptSplitter.Split(script);

    // Every control command the embedded graph schema declares, in its own order.
    internal static IReadOnlyList<string> DeclaredScriptCommands()
        => ParseCommands(ReadEmbeddedScript());

    public static string DeclaredNodesViewCommand()
        => ParseCommands(ReadEmbeddedScript())
            .Single(command => command.StartsWith(".create async ifnotexists materialized-view", StringComparison.OrdinalIgnoreCase));

    public static string DeclaredFnParseFunctionCommand()
        => ParseCommands(ReadEmbeddedScript())
            .Single(command => command.StartsWith(".create-or-alter function", StringComparison.Ordinal)
                && command.Contains(" fnParse(text:string) {", StringComparison.Ordinal));

    internal static string DeclaredFnParseFunctionBody()
    {
        string command = DeclaredFnParseFunctionCommand();
        return command[command.IndexOf('{')..];
    }

    public static DeployStepPresence ReadNodesMaterializedView(string? response)
    {
        var view = ReadMaterializedViewDefinition(response, NodesViewName);
        if (view.Presence.State != DeployStepPresenceState.Exists)
            return view.Presence;
        return view.SourceTable == NodesTableName && SameKql(view.Query, NodesViewQuery)
            ? view.Presence
            : DeployStepPresence.Differs($"{NodesViewName} does not use the declared source and query.").Showing(".show materialized-views");
    }

    private sealed record MaterializedViewReadback(DeployStepPresence Presence, string? SourceTable, string? Query);

    private static MaterializedViewReadback ReadMaterializedViewDefinition(string? response, string viewName)
    {
        const string request = ".show materialized-views";
        if (string.IsNullOrWhiteSpace(response))
            return new(DeployStepPresence.Unknown("The materialized-view list could not be read.").Showing(request), null, null);
        try
        {
            using var document = JsonDocument.Parse(response);
            var table = document.RootElement.GetProperty("Tables")[0];
            var columns = table.GetProperty("Columns").EnumerateArray()
                .Select(column => column.GetProperty("ColumnName").GetString()).ToArray();
            int name = Array.IndexOf(columns, "Name");
            int source = Array.IndexOf(columns, "SourceTable");
            int query = Array.IndexOf(columns, "Query");
            if (name < 0 || source < 0 || query < 0)
                return new(DeployStepPresence.Unknown("The materialized-view list has no readable definitions." ).Showing(request), null, null);
            foreach (var row in table.GetProperty("Rows").EnumerateArray())
            {
                if (row[name].GetString() != viewName)
                    continue;
                return new(DeployStepPresence.Exists($"{viewName} materialized view is present.").Showing(request),
                    row[source].GetString(), row[query].GetString());
            }
            return new(DeployStepPresence.Missing($"{viewName} materialized view is absent.").Showing(request), null, null);
        }
        catch (JsonException)
        {
            return new(DeployStepPresence.Unknown("The materialized-view list was not JSON.").Showing(request), null, null);
        }
        catch (InvalidOperationException)
        {
            return new(DeployStepPresence.Unknown("The materialized-view list has an unreadable shape.").Showing(request), null, null);
        }
        catch (KeyNotFoundException)
        {
            return new(DeployStepPresence.Unknown("The materialized-view list is missing definition fields.").Showing(request), null, null);
        }
        catch (IndexOutOfRangeException)
        {
            return new(DeployStepPresence.Unknown("The materialized-view definition row is incomplete.").Showing(request), null, null);
        }
    }

    private static bool SameKql(string? actual, string expected)
        => actual is not null && Regex.Replace(actual, @"\s+", "") == Regex.Replace(expected, @"\s+", "");

    // Read out of the embedded .kql rather than listed in C#, so the table rows cannot drift from the file, in the script's own order.
    private static readonly Regex CreateTablePattern = new(
        @"^\s*\.create(?:-merge)?\s+table\s+(?<name>\w+)\b",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CreateMaterializedViewPattern = new(
        @"^\s*\.create(?:-or-alter)?(?:\s+async)?(?:\s+ifnotexists)?\s+materialized-view(?:\s+with\s+\([^)]*\))?\s+(?<name>\w+)\b",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ColumnPattern = new(
        @"^\s*(?<name>\w+)\s*:\s*(?<type>\w+)\s*,?\s*$",
        RegexOptions.Multiline | RegexOptions.Compiled);

    // Computed once, because the embedded script cannot change between calls.
    private static readonly Lazy<IReadOnlyList<string>> CreatedTables = new(ScanCreatedTableNames);

    public static IReadOnlyList<string> CreatedTableNames() => CreatedTables.Value;

    public static IReadOnlyList<string> DeclaredTableColumns(string tableName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        var commands = ParseCommands(ReadEmbeddedScript())
            .Where(value => value.StartsWith($".create-merge table {tableName} (", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith($".alter-merge table {tableName} (", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        return commands.SelectMany(command =>
            {
                int open = command.IndexOf('(');
                int close = command.LastIndexOf(')');
                return open < 0 || close <= open
                    ? []
                    : ColumnPattern.Matches(command[(open + 1)..close])
                        .Select(match => $"{match.Groups["name"].Value}:{match.Groups["type"].Value}");
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static IReadOnlyList<string> CreatedMaterializedViewNames()
        => CreateMaterializedViewPattern.Matches(ReadEmbeddedScript())
            .Select(match => match.Groups["name"].Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static IReadOnlyList<string> ScanCreatedTableNames()
    {
        var names = new List<string>();

        foreach (Match match in CreateTablePattern.Matches(ReadEmbeddedScript()))
        {
            string name = match.Groups["name"].Value;

            if (!names.Contains(name, StringComparer.Ordinal))
                names.Add(name);
        }

        return names;
    }

    private static string ReadEmbeddedScript()
    {
        var assembly = typeof(GraphSchemaScript).Assembly;

        // Matched by suffix rather than by a hardcoded resource name so renaming the folder does not
        // break the rows silently at deploy time.
        string? resourceName = Array.Find(
            assembly.GetManifestResourceNames(),
            name => name.EndsWith(SchemaResourceSuffix, StringComparison.OrdinalIgnoreCase));

        if (resourceName == null)
            throw new InvalidOperationException($"The embedded schema {SchemaResourceSuffix} was not found in the assembly. Confirm it is still an EmbeddedResource in eve-interface.csproj.");

        using Stream stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The embedded schema {resourceName} could not be opened.");

        using var reader = new StreamReader(stream);
        string script = reader.ReadToEnd();

        if (string.IsNullOrWhiteSpace(script))
            throw new InvalidOperationException($"The embedded schema {resourceName} is empty.");

        return script;
    }
}

// A live table against its declaration; Exact only when it has the declared columns, no others, in the declared order.
public sealed record TableSchemaDifference(IReadOnlyList<string> Missing, IReadOnlyList<string> Extra, bool Reordered)
{
    public bool Exact => Missing.Count == 0 && Extra.Count == 0 && !Reordered;

    // The name of each column nothing declares, without its type, for the queries that look inside it.
    public IReadOnlyList<string> ExtraNames => Extra.Select(column => column.Split(':', 2)[0].Trim()).ToArray();

    public string Describe()
    {
        var parts = new List<string>();
        if (Missing.Count > 0)
            parts.Add("lacks " + string.Join(", ", Missing));
        if (Extra.Count > 0)
            parts.Add("has columns nothing declares: " + string.Join(", ", Extra));
        if (Reordered)
            parts.Add("holds its columns in another order than declared");
        return parts.Count == 0 ? "matches its declaration exactly" : string.Join("; ", parts);
    }
}
