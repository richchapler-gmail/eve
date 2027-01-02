using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using maas.Data;


namespace maas.Deploy;

// What each table and function in Eve's Azure Data Explorer database is, and the commands that make it, one Deploy row apiece.
// decision-every-table-in-data-explorer-is-its-own-deploy-row
public enum DataExplorerTableKind
{
    // Declared by the graph schema script.
    Script,

    // The Event Hub's landing table: a mapping and a batching policy as well as columns.
    Records,

    // Transcripts, whose two vectors are stored as Vector16.
    Transcripts,

    // The treebank's word list, loaded from its embedded list by Import rather than declared by a command; "lexicon" names the combined view.
    TreebankWords,

    // WordNet's word list, read by fnParse with the other three, loaded the same way from its own embedded list.
    WordNetWords
}

public sealed record DataExplorerTableDefinition(
    string Name,
    DataExplorerTableKind Kind,
    IReadOnlyList<string> Columns,
    IReadOnlyList<(string Description, string Command)> Commands,
    IReadOnlyList<string> Requires,
    (string Source, string Function)? UpdatePolicy)
{
    // A second table this one is fed from, beside the first.
    public (string Source, string Function)? AlsoFedFrom { get; init; }

    public IReadOnlyList<(string Source, string Function)> UpdatePolicies => new[] { UpdatePolicy, AlsoFedFrom }.OfType<(string Source, string Function)>().ToList();
}

public sealed record DataExplorerFunctionDefinition(
    string Name,
    IReadOnlyList<(string Description, string Command)> Commands,
    IReadOnlyList<string> Requires);

public static class DataExplorerTables
{
    public const string RecordsTable = EveTables.EventHubRecords;
    public const string RecordsMapping = "EventHubRecordsMapping";

    // The shortest batch Kusto allows, so a turn is queryable within seconds of being sent.
    public const string BatchingTimeSpan = "00:00:10";

    public const string TranscriptsFunction = "fnTranscriptsFromEventHub";
    public const string LogsFunction = "fnLogsFromEventHub";
    public const string CostsFunction = "fnRouteCosts";
    public const string TurnConfigurationsFunction = "fnRouteTurnConfigurations";
    public const string JudgmentsFunction = "fnRouteJudgments";
    public const string ReportsFunction = "fnRouteReports";
    // A landed turn's entities are found in Data Explorer from what the hub delivered; their vectors are made by the function app's
    // embed_entity_vectors and only routed here. decision-every-embedding-is-made-in-the-function-app
    public const string TranscriptEntitiesFunction = "find_transcript_entities";
    // The same for a prompt kept before its answer, whose words stand in PackedPrompts until the turn has a row.
    public const string PromptEntitiesFunction = "find_prompt_entities";
    public const string PromptNodesFunction = EveTables.PromptNodesFunction;
    public const string EntityVectorsFunction = "route_entity_vectors";
    public const string PackedPromptsFunction = "route_packed_prompts";
    public const string ChunksFunction = "route_chunks";
    public const string SummaryCacheFunction = "route_summary_cache";
    public const string GoldChunksFunction = "route_gold_chunks";
    public const string GoldComparisonsFunction = "route_gold_comparisons";
    public const string SilverChunksFunction = "route_silver_chunks";
    public const string SilverQuarantineFunction = "route_silver_quarantine";
    public const string PhotosFunction = "route_photos";
    public const string NodeVerdictsFunction = "route_node_verdicts";
    public const string BronzeNodesFunction = "route_bronze_nodes";
    public const string BronzeEdgesFunction = "route_bronze_edges";
    public const string SilverNodesFunction = "route_silver_nodes";
    public const string SilverEdgesFunction = "route_silver_edges";
    public const string GoldNodesFunction = "route_gold_nodes";
    public const string GoldEdgesFunction = "route_gold_edges";
    public const string PromptStepsFunction = "route_prompt_steps";

    // Each table fed from the Event Hub: the function that takes its kind of record from EventHubRecords, typed by the table's own declared columns.
    private static readonly IReadOnlyDictionary<string, (string Function, string Kind, string Docstring)> RoutedTables = new Dictionary<string, (string, string, string)>(StringComparer.Ordinal)
    {
        [EveTables.Logs] = (LogsFunction, SendEvent.LogKind, "Log records from the Event Hub, typed by the Logs columns."),
        [EveTables.Costs] = (CostsFunction, SendEvent.CostKind, "Cost records from the Event Hub, typed by the Costs columns."),
        [EveTables.TurnConfigurations] = (TurnConfigurationsFunction, SendEvent.TurnConfigurationKind, "Turn configuration records from the Event Hub, typed by the TurnConfigurations columns."),
        [EveTables.Judgments] = (JudgmentsFunction, SendEvent.JudgmentKind, "Judgment records from the Event Hub, typed by the Judgments columns."),
        [EveTables.Reports] = (ReportsFunction, SendEvent.ReportKind, "Report parts from the Event Hub, typed by the Reports columns."),
        [EveTables.EntityVectors] = (EntityVectorsFunction, SendEvent.EntityVectorKind, "Entity text vectors embed_entity_vectors sent through the Event Hub, typed by the EntityVectors columns."),
        [EveTables.Chunks] = (ChunksFunction, SendEvent.ChunkKind, "Each chunk of each speaker's summary embed_turn sent through the Event Hub, typed by the Chunks columns."),
        [EveTables.SummaryCache] = (SummaryCacheFunction, SendEvent.SummaryKind, "A benchmark history turn's summary embed_turn sent through the Event Hub, kept by its checksum, typed by the SummaryCache columns."),
        [EveTables.SilverChunks] = (SilverChunksFunction, SendEvent.SilverChunkKind, "Each Silver chunk and read-through mark rechunk_chunks sent through the Event Hub, appended, typed by the SilverChunks columns."),
        [EveTables.SilverQuarantine] = (SilverQuarantineFunction, SendEvent.SilverQuarantineKind, "Each fact rechunk_chunks kept out of Silver, with the gate it failed, sent through the Event Hub, typed by the SilverQuarantine columns."),
        [EveTables.GoldChunks] = (GoldChunksFunction, SendEvent.GoldChunkKind, "Each Gold memory made or ended, sent through the Event Hub, appended, typed by the GoldChunks columns."),
        [EveTables.GoldComparisons] = (GoldComparisonsFunction, SendEvent.GoldComparisonKind, "Each look back Gold was made from sent through the Event Hub, appended, typed by the GoldComparisons columns."),
        [EveTables.NodeVerdicts] = (NodeVerdictsFunction, SendEvent.NodeVerdictKind, "Each verdict judge_nodes sent through the Event Hub, appended, typed by the NodeVerdicts columns."),
        [EveTables.BronzeNodes] = (BronzeNodesFunction, SendEvent.BronzeNodeKind, "Each thing the Bronze Node prompt named in a turn, sent through the Event Hub, appended, typed by the BronzeNodes columns."),
        [EveTables.BronzeEdges] = (BronzeEdgesFunction, SendEvent.BronzeEdgeKind, "Each join the Bronze Node prompt found in a turn, sent through the Event Hub, appended, typed by the BronzeEdges columns."),
        [EveTables.SilverNodes] = (SilverNodesFunction, SendEvent.SilverNodeKind, "Each Silver node sent through the Event Hub, appended, typed by the SilverNodes columns."),
        [EveTables.SilverEdges] = (SilverEdgesFunction, SendEvent.SilverEdgeKind, "Each Silver edge, and each join turned down, sent through the Event Hub, appended, typed by the SilverEdges columns."),
        [EveTables.GoldNodes] = (GoldNodesFunction, SendEvent.GoldNodeKind, "Each Gold node sent through the Event Hub, appended, typed by the GoldNodes columns."),
        [EveTables.GoldEdges] = (GoldEdgesFunction, SendEvent.GoldEdgeKind, "Each Gold edge sent through the Event Hub, appended, typed by the GoldEdges columns."),
        [EveTables.PromptSteps] = (PromptStepsFunction, SendEvent.PromptStepKind, "Each step of a prompt's work on a turn sent through the Event Hub, appended, typed by the PromptSteps columns."),
        [EveTables.Photos] = (PhotosFunction, SendEvent.PhotoKind, "Each photo's words add_photo sent through the Event Hub, appended, typed by the Photos columns."),
        [EveTables.PackedPrompts] = (PackedPromptsFunction, SendEvent.PackedPromptKind, "What enrich_prompt packed for each prompt, sent through the Event Hub, typed by the PackedPrompts columns."),
    };
    public const string RowParserFunction = "fnParseRows";
    public const string NodesFunction = EveTables.NodesFunction;
    public const string EdgesFunction = EveTables.EdgesFunction;
    // What reads every place source as one.
    public const string LocationsFunction = EveTables.Locations;
    public const string ParserFunction = "fnParse";
    public const string NounParserFunction = "parse_nouns";
    public const string NameParserFunction = maas.Data.NameWords.ParserFunction;
    public const string ExcludedWordsFunction = maas.Data.ExcludedWordsTable.StandingFunction;
    public const string LexiconFunction = EveTables.Lexicon;
    public const string CompoundsFunction = GraphFunctions.FindCompounds;
    public const string TriplesFunction = GraphFunctions.FindTriples;

    // The Event Hub's transcript records are typed into these columns, so the JSON the app sends is the row and property names match them.
    // One row per exchange, with Role as the discriminator and new columns only appended: decision-schema-changes-may-only-append.
    internal const string TranscriptsSchema =
        "TranscriptId:string, Timestamp:datetime, ConversationId:string, ExchangeId:string, Role:string, " +
        "Prompt:string, PromptEmbedding:dynamic, PackedPrompt:string, Response:string, ResponseEmbedding:dynamic, " +
        "PackerVersion:string, Payload:dynamic, UserId:string, PreviousTurnId:string, Answered:bool";

    // ---- the tables -----------------------------------------------------------------------------------

    // Built once, because every row asks for its definition on every check and the script cannot change while the app runs.
    private static readonly Lazy<IReadOnlyList<DataExplorerTableDefinition>> Built = new(Build);

    public static IReadOnlyList<DataExplorerTableDefinition> Tables() => Built.Value;

    private static IReadOnlyList<DataExplorerTableDefinition> Build()
    {
        var script = ScriptCommandsByOwner();
        var tables = new List<DataExplorerTableDefinition>
        {
            Table(RecordsTable, DataExplorerTableKind.Records, ["Record:dynamic"],
            [
                ($"creating {RecordsTable}", $".create-merge table {RecordsTable} (Record: dynamic)"),
                ($"keeping {RecordsTable} for one day", $".alter-merge table {RecordsTable} policy retention softdelete = 1d"),
                ($"mapping each record whole into {RecordsTable}", $".create-or-alter table {RecordsTable} ingestion json mapping \"{RecordsMapping}\" '[{{\"column\":\"Record\",\"Properties\":{{\"Path\":\"$\"}}}}]'"),
                ($"batching {RecordsTable} every ten seconds", $".alter table {RecordsTable} policy ingestionbatching '{{\"MaximumBatchingTimeSpan\":\"{BatchingTimeSpan}\",\"MaximumNumberOfItems\":500,\"MaximumRawDataSizeMB\":100}}'"),
                ($"describing {RecordsTable}", $".alter table {RecordsTable} docstring \"Every record the Event Hub delivers, kept a day, from which each table fed by it takes its own.\"")
            ], null),

            Table(EveTables.Transcripts, DataExplorerTableKind.Transcripts, TranscriptsColumns(),
            [
                ($"creating {EveTables.Transcripts}", $".create-merge table {EveTables.Transcripts} ({TranscriptsSchema})"),
                .. TranscriptsVectorEncoding.Commands().Select(command => ($"storing {command.Split(' ')[2]} as {TranscriptsVectorEncoding.EncodingType}", command)),
                PolicyFunction(TranscriptsFunction, "Transcript records from the Event Hub, typed by the Transcripts columns.", TranscriptsFunctionBody()),
                UpdatePolicyCommand(EveTables.Transcripts, RecordsTable, TranscriptsFunction),
                ($"describing {EveTables.Transcripts}", $".alter table {EveTables.Transcripts} docstring \"What was said, a row per turn, with its vectors.\"")
            ], (RecordsTable, TranscriptsFunction))
        };

        var created = GraphSchemaScript.CreatedTableNames().ToList();
        foreach (string name in created)
        {
            // Two tables whose seeds read each other, as Heuristics and HeuristicEntries do, are seeded together, in the script's order, by the row
            // the script creates first; the other only creates its table after it, because running the joint seeds twice side by side was throttled.
            var partners = Partners(name, script);
            string? seededBy = partners.FirstOrDefault(partner => created.IndexOf(partner) < created.IndexOf(name));
            var commands = seededBy is null
                ? script.Where(entry => entry.Owner == name || partners.Contains(entry.Owner)).Select(entry => (Describe(entry.Command), entry.Command)).ToList()
                : script.Where(entry => entry.Owner == name && entry.Command.StartsWith($".create-merge table {name} ", StringComparison.Ordinal)).Select(entry => (Describe(entry.Command), entry.Command)).ToList();
            (string, string)? policy = null, also = null;

            if (RoutedTables.TryGetValue(name, out var route))
            {
                commands.Add(PolicyFunction(route.Function, route.Docstring, RoutedBody(name, route.Kind)));
                commands.Add(UpdatePolicyCommand(name, RecordsTable, route.Function));
                policy = (RecordsTable, route.Function);
            }
            else if (name == EveTables.TranscriptEntities)
            {
                commands.Add(PolicyFunction(TranscriptEntitiesFunction, "Each new turn's nouns and places as it said them, a row each, found once a turn.", TranscriptEntitiesFromTranscriptsBody()));
                commands.Add(PolicyFunction(PromptEntitiesFunction, "The same of each prompt kept before its answer.", PromptEntitiesBody()));
                commands.Add(UpdatePolicyCommand(EveTables.TranscriptEntities, (EveTables.Transcripts, TranscriptEntitiesFunction), (EveTables.PackedPrompts, PromptEntitiesFunction)));
                (policy, also) = ((EveTables.Transcripts, TranscriptEntitiesFunction), (EveTables.PackedPrompts, PromptEntitiesFunction));
            }
            else if (name == EveTables.Prompts)
            {
                commands.Add(("giving each prompt it does not have its first version", PromptTable.SeedCommand));
                commands.Add(("giving each prompt nobody has turned on yet the words it was last tried with", PromptTable.BringUpToDateCommand));
            }
            else if (name == EveTables.NodeTypes)
            {
                commands.Add(("giving each type it does not have its first row", NodeTypeTable.SeedCommand));
            }
            else if (name == EveTables.Nodes)
            {
                commands.Add(PolicyFunction(NodesFunction, "The nouns of every new Exchange.", NodesBody()));
                commands.Add(PolicyFunction(PromptNodesFunction, "The nouns of every prompt kept before its answer.", PromptNodesBody()));
                commands.Add(UpdatePolicyCommand(EveTables.Nodes, (EveTables.Transcripts, NodesFunction), (EveTables.PackedPrompts, PromptNodesFunction)));
                (policy, also) = ((EveTables.Transcripts, NodesFunction), (EveTables.PackedPrompts, PromptNodesFunction));
            }
            else if (name == EveTables.Edges)
            {
                commands.Add(PolicyFunction(EdgesFunction, "The noun-verb-noun edges of every new Exchange.", EdgesBody()));
                commands.Add(UpdatePolicyCommand(EveTables.Edges, EveTables.Transcripts, EdgesFunction));
                policy = (EveTables.Transcripts, EdgesFunction);
            }

            var definition = Table(name, DataExplorerTableKind.Script, GraphSchemaScript.DeclaredTableColumns(name), commands, policy);
            tables.Add(definition with { AlsoFedFrom = also, Requires = seededBy is null ? definition.Requires.Where(required => !partners.Contains(required)).ToArray() : [.. definition.Requires, seededBy] });
        }

        tables.Add(Table(EveTables.LexiconTreebank, DataExplorerTableKind.TreebankWords, Split(WordListPublication.ExpectedWordSchema), [], null));
        tables.Add(Table(EveTables.LexiconWordNet, DataExplorerTableKind.WordNetWords, Split(WordListPublication.ExpectedWordSchema), [], null));
        return tables;
    }

    public static IReadOnlyList<DataExplorerFunctionDefinition> Functions(string foundryAccountName)
    {
        string parser = GraphSchemaScript.DeclaredFnParseFunctionCommand();
        var functions = new List<DataExplorerFunctionDefinition>
        {
            Function(LexiconFunction, [($"declaring {LexiconFunction}", $".create-or-alter function with (folder = \"graph\", docstring = \"The four lexicons as one, a row per word, type and source; a lexicon not loaded is absent.\", skipvalidation = true) {LexiconFunction}() {{\n{LexiconBody()}\n}}")]),
            Function(LocationsFunction,
            [
                ($"declaring {LocationsFunction}", $".create-or-alter function with (folder = \"graph\", docstring = \"Every place source as one, a row per name a place goes by, with the place, its level, what holds it and its source; a source not loaded is absent.\", skipvalidation = true) {LocationsFunction}() {{\n{LocationsBody()}\n}}")
            ]),
            Function(ExcludedWordsFunction, [($"declaring {ExcludedWordsFunction}", $".create-or-alter function with (folder = \"parse\", docstring = \"Private, run by an MCP tool: each word that stands on the stop list, its latest row, who excluded it, why and when.\", skipvalidation = true) {ExcludedWordsFunction}() {{\n{maas.Data.ExcludedWordsTable.StandingBody}\n}}")]),
            Function(ParserFunction, [("declaring fnParse", parser)]),
            Function(InstructionTable.InForceFunction, [($"declaring {InstructionTable.InForceFunction}", $".create-or-alter function with (folder = \"instructions\", docstring = \"The latest version of every instruction in force, in the order they are packed, with its Id, Version, SavedAt, SavedBy and Text.\", skipvalidation = true) {InstructionTable.InForceFunction}() {{\n{InstructionTable.InForceBody}\n}}")]),
            Function(TextCache.CheckFunction, [($"declaring {TextCache.CheckFunction}", $".create-or-alter function with (folder = \"cache\", docstring = \"Each text's cached vector, the newest if more than one; a text the cache does not hold has no row.\", skipvalidation = true) {TextCache.CheckFunction}(texts:dynamic) {{\n{TextCache.CheckBody}\n}}")]),
            Function(NameParserFunction, [($"declaring {NameParserFunction}", $".create-or-alter function with (folder = \"parse\", docstring = \"Private, run by an MCP tool: each name each text says, a row per time it is said: a capitalized word no lexicon knows as anything but a name and the stop list does not hold, a kind of noun.\", skipvalidation = true) {NameParserFunction}(Texts:(TranscriptId:string, Author:string, Text:string)) {NameParserBody()}")]),
            Function(NounParserFunction, [($"declaring {NounParserFunction}", $".create-or-alter function with (folder = \"parse\", docstring = \"Each noun each text says, a row per time it is said, with its Position within its TranscriptId and Author: a word some lexicon calls a noun and none calls a word of grammar, not on the stop list.\", skipvalidation = true) {NounParserFunction}(Texts:(TranscriptId:string, Author:string, Text:string)) {NounParserBody()}")]),
            Function(GeoNamesLocations.ParserFunction, [($"declaring {GeoNamesLocations.ParserFunction}", $".create-or-alter function with (folder = \"parse\", docstring = \"Each place each text names, once per TranscriptId and Author: the name as said, the place GeoNames calls it, its level, its country and its continent.\", skipvalidation = true) {GeoNamesLocations.ParserFunction}(Texts:(TranscriptId:string, Author:string, Text:string)) {GeoNamesLocations.ParserBody()}")]),
            Function(GeoNamesLocations.LookupFunction, [($"declaring {GeoNamesLocations.LookupFunction}", $".create-or-alter function with (folder = \"parse\", docstring = \"Each name given, as the name a place goes by or the place itself, lower-cased as Key, with the place GeoNames calls it, its level, its country and its continent.\", skipvalidation = true) {GeoNamesLocations.LookupFunction}(Names:(Name:string)) {GeoNamesLocations.LookupBody()}")]),
            Function(RowParserFunction, [($"declaring {RowParserFunction}", $".create-or-alter function with (folder = \"graph\", docstring = \"fnParse over many texts at once, positions numbered within each TranscriptId and Author.\", skipvalidation = true) {RowParserFunction}(Texts:(TranscriptId:string, Author:string, Text:string)) {RowParserBody()}")]),
            Function(CompoundsFunction, [($"declaring {CompoundsFunction}", $".create-or-alter function with (folder = \"graph\", docstring = \"Runs of two or more adjacent nouns or names in one sentence, read from fnParse, each with its words in order.\", skipvalidation = true) {CompoundsFunction}(text:string) {CompoundsBody()}")]),
            Function(TriplesFunction, [($"declaring {TriplesFunction}", $".create-or-alter function with (folder = \"graph\", docstring = \"Each verb with the nearest noun before and after it in its sentence, read from fnParse by the rule Edges is written by.\", skipvalidation = true) {TriplesFunction}(text:string) {TriplesBody()}")]),
            Function(EmbeddingFunction.Name,
            [
                ($"admitting {foundryAccountName} in the callout policy", EmbeddingFunction.CalloutPolicyCommand(foundryAccountName)),
                ("letting the cluster's identity call Azure OpenAI", EmbeddingFunction.ManagedIdentityPolicyCommand),
                ($"declaring {EmbeddingFunction.Name} on {EmbeddingFunction.Model}", EmbeddingFunction.Command(foundryAccountName))
            ])
        };
        return functions;
    }

    // Each lexicon's own table, whichever way it is made, so Deploy All's probe counts the rows of all four alike.
    public static bool IsLexiconTable(string name)
        => name is EveTables.LexiconTreebank or EveTables.LexiconWordNet or EveTables.LexiconWiktionary or EveTables.LexiconBrown or EveTables.LexiconGeoNames;

    // A lexicon's rows are Import's, never Deploy All's, so the probe says where they come from by the page's name.
    public static string LexiconRowsLine(string count) => $"{count} rows, loaded by Import on Sources";

    // The names of the functions, which do not depend on the Foundry account, for building the rows before any deployment is known.
    public static IReadOnlyList<string> FunctionNames() => [LexiconFunction, LocationsFunction, ExcludedWordsFunction, InstructionTable.InForceFunction, TextCache.CheckFunction, ParserFunction, NounParserFunction, NameParserFunction, GeoNamesLocations.ParserFunction, GeoNamesLocations.LookupFunction, RowParserFunction, CompoundsFunction, TriplesFunction, EmbeddingFunction.Name];

    // The tables whose script commands read this one while this one's read them.
    private static IReadOnlyList<string> Partners(string name, IReadOnlyList<(string Owner, string Command)> script)
    {
        IReadOnlyList<string> Reads(string owner) => Requires(owner, script.Where(entry => entry.Owner == owner).Select(entry => entry.Command));
        return Reads(name).Where(other => Reads(other).Contains(name)).ToArray();
    }

    private static DataExplorerTableDefinition Table(string name, DataExplorerTableKind kind, IReadOnlyList<string> columns, IReadOnlyList<(string, string)> commands, (string, string)? policy)
        => new(name, kind, columns, commands, Requires(name, commands.Select(command => command.Item2)), policy);

    private static DataExplorerFunctionDefinition Function(string name, IReadOnlyList<(string, string)> commands)
        => new(name, commands, Requires(name, commands.Select(command => command.Item2)));

    // What a row needs is read from its own commands: every other table or function they name, with string literals ignored so a docstring is not a dependency.
    private static IReadOnlyList<string> Requires(string self, IEnumerable<string> commands)
    {
        var known = GraphSchemaScript.CreatedTableNames()
            .Concat([RecordsTable, EveTables.Transcripts, EveTables.LexiconTreebank, EveTables.LexiconWordNet, EveTables.LexiconWiktionary, EveTables.LexiconBrown, EveTables.ExcludedWords])
            .Concat(FunctionNames()).Concat([TranscriptsFunction, NodesFunction, EdgesFunction]).Concat(RoutedTables.Values.Select(route => route.Function))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        string code = string.Join("\n", commands.Select(StripLiterals));
        // A policy function belongs to its table's row, so only the shared functions count; what a policy function reads is counted above.
        var policyFunctions = RoutedTables.Values.Select(route => route.Function).Concat([TranscriptsFunction, NodesFunction, EdgesFunction]).ToHashSet(StringComparer.Ordinal);
        var named = known.Where(name => name != self && Regex.IsMatch(code, $@"\b{Regex.Escape(name)}\b"))
            .Where(name => !policyFunctions.Contains(name) && (!name.StartsWith("fn", StringComparison.Ordinal) || FunctionNames().Contains(name)))
            .ToList();

        return named;
    }

    private static string StripLiterals(string command)
        => Regex.Replace(command, "@?\"(?:[^\"\\\\]|\\\\.)*\"|@?'(?:[^'\\\\]|\\\\.)*'", "\"\"");

    // ---- the graph script, divided by what each command makes --------------------------------------

    // Every command in the script names one table or one function; a command that names neither stops the build rather than going unrun.
    public static IReadOnlyList<(string Owner, string Command)> ScriptCommandsByOwner()
    {
        var owned = new List<(string, string)>();
        foreach (string command in GraphSchemaScript.DeclaredScriptCommands())
        {
            owned.Add((OwnerOf(command) ?? throw new InvalidOperationException($"The graph schema command names no table or function: {command.Split('\n')[0]}"), command));
        }
        return owned;
    }

    public static string? OwnerOf(string command)
    {
        string head = command.Split('\n')[0];
        foreach (string pattern in new[]
        {
            @"^\.create-merge table (?<name>\w+)",
            @"^\.rename tables (?<name>\w+)\s*=",
            @"^\.alter-merge table (?<name>\w+)",
            @"^\.alter table (?<name>\w+)",
            @"^\.set-or-append (?<name>\w+)",
            @"^\.delete table (?<name>\w+) records",
            @"^\.create(?:-or-alter)?(?:\s+async)?(?:\s+ifnotexists)?\s+materialized-view.*?\son table (?<name>\w+)",
            @"^\.create-or-alter function(?:\s+with\s*\((?:[^()""]|""[^""]*"")*\))?\s+(?<name>\w+)\s*\("
        })
        {
            var match = Regex.Match(head, pattern, RegexOptions.IgnoreCase);
            if (match.Success)
                return match.Groups["name"].Value;
        }
        return null;
    }

    private static string Describe(string command)
    {
        string head = command.Split('\n')[0];
        return head.Length > 80 ? head[..80] + "..." : head;
    }

    // ---- the Event Hub's records, typed by each table's own columns -------------------------------

    public static IReadOnlyList<string> TranscriptsColumns() => Split(TranscriptsSchema);

    private static IReadOnlyList<string> Split(string schema) => schema.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // Typed out of the whole record by the target table's declared columns, so the projection cannot drift from the schema.
    // A renamed column reads its new name first and its former name after, so a sender not yet updated still lands its field.
    public static string ProjectionFromRecord(IEnumerable<string> declaredColumns, IReadOnlyDictionary<string, string>? formerNames = null)
        => string.Join(", ", declaredColumns.Select(column =>
        {
            string[] parts = column.Split(':', StringSplitOptions.TrimEntries);
            string name = parts[0];
            string Typed(string field) => parts[1].ToLowerInvariant() switch
            {
                "string" => $"tostring({field})",
                "datetime" => $"todatetime({field})",
                "long" => $"tolong({field})",
                "int" => $"toint({field})",
                "real" => $"toreal({field})",
                "bool" => $"tobool({field})",
                "dynamic" => field,
                string other => throw new InvalidOperationException($"No conversion is declared for the column type {other} of {name}.")
            };
            string value = Typed($"Record[\"{name}\"]");
            if (formerNames is not null && formerNames.TryGetValue(name, out string? former))
                value = $"coalesce({value}, {Typed($"Record[\"{former}\"]")})";
            return $"{name} = {value}";
        }));

    // The hub's transcript records typed into Transcripts and nothing more: an update policy may not call out, so fnEmbed here refused every
    // row that came without a vector. platform-an-update-policy-cannot-call-out
    public static string TranscriptsFunctionBody()
    {
        string names = string.Join(", ", TranscriptsColumns().Select(column => column.Split(':')[0].Trim()));
        return "{\n"
            + $"{RecordsTable} | where tostring(Record[\"{SendEvent.RecordKindField}\"]) == \"{SendEvent.TranscriptKind}\" | project {ProjectionFromRecord(TranscriptsColumns())}\n"
            + $"| project {names}\n"
            + "}";
    }

    // A turn whose prompt's words were taken from PackedPrompts as it was said, so its own row gives eve's side alone.
    private const string PromptNotTaken = "not(coalesce(tobool(Payload.PromptKept), false))";

    // The prompts kept before their answers, as the texts nouns and places are found in.
    private static readonly string PromptTexts = $"let Texts = {EveTables.PackedPrompts} | where isnotempty(TranscriptId) | project TranscriptId, Author = \"{TranscriptLanes.UserAuthor}\", Text = Prompt;\n";

    // A new turn's nouns and places, found by the rules Nodes is written by, a side already found finding nothing.
    public static string TranscriptEntitiesFromTranscriptsBody()
        => EntitiesBody($"let Texts = union ({EveTables.Transcripts} | where {PromptNotTaken} | project TranscriptId, Author = \"{TranscriptLanes.UserAuthor}\", Text = Prompt), ({EveTables.Transcripts} | project TranscriptId, Author = \"{TranscriptLanes.EveAuthor}\", Text = Response);\n");

    public static string PromptEntitiesBody() => EntitiesBody(PromptTexts);

    private static string EntitiesBody(string texts)
        => "{\n"
            + texts
            + EntitiesFound()
            + "Found\n"
            + $"| join kind=leftanti ({EveTables.TranscriptEntities} | where TranscriptId in ((Texts | distinct TranscriptId)) | distinct TranscriptId, Author) on TranscriptId, Author\n"
            + "| project TranscriptId, Author, Entity, Kind, Created = now()\n"
            + "}";

    private static string RoutedBody(string table, string kind)
        => $"{{\n{RecordsTable}\n| where tostring(Record[\"{SendEvent.RecordKindField}\"]) == \"{kind}\"\n| project {ProjectionFromRecord(GraphSchemaScript.DeclaredTableColumns(table), DataExplorerSchemaScript.FormerNames(table))}\n}}";

    // Fuzzy, with an empty leg, so the view reads with any of the four loaded, or none, rather than failing.
    public static string LexiconBody()
        => "union isfuzzy=true\n" +
           $"    ({EveTables.LexiconTreebank} | extend Source = \"{LexiconSources.Treebank}\"),\n" +
           $"    ({EveTables.LexiconWordNet} | extend Source = \"{LexiconSources.WordNet}\"),\n" +
           $"    ({EveTables.LexiconWiktionary} | extend Source = \"{LexiconSources.Wiktionary}\"),\n" +
           $"    ({EveTables.LexiconBrown} | extend Source = \"{LexiconSources.Brown}\"),\n" +
           "    (datatable(Word:string, Tag:string, Count:long, Source:string) [])";

    // The place sources read as one, as LexiconBody reads the word sources.
    public static string LocationsBody()
        => "union isfuzzy=true\n" +
           $"    ({EveTables.LexiconGeoNames} | extend Source = \"GeoNames\"),\n" +
           "    (datatable(Name:string, Location:string, Level:string, Country:string, Continent:string, Source:string) [])";

    // What holds each place a turn names, as "in" edges up to its continent: a region in its country, a country in its continent, so a prompt that
    // names one level reaches a turn that names another.
    private const string PlaceEdges = """
        let PlaceEdges = union
            (PlacesNamed | where Level == "region" and isnotempty(Country) | project SourceId = tolower(Location), TargetId = tolower(Country), TranscriptId, Author),
            (PlacesNamed | where Level in ("region", "country") and isnotempty(Country) and isnotempty(Continent) | project SourceId = tolower(Country), TargetId = tolower(Continent), TranscriptId, Author)
            | distinct SourceId, TargetId, TranscriptId, Author
            | project SourceId, Type = "in", TargetId, TranscriptId, Author;
        """;

    // parse_nouns' body, every time each text says a noun, over many texts at once so a prompt and the update policies read nouns alike: fnParseRows' own tokens, so the two
    // cannot split a text differently, then only the lexicon rows the noun and name rules ask about, written new rather than wrapping fnParse.
    public static string NounParserBody()
    {
        string parser = RowParserBody();
        int start = parser.IndexOf("let Tokens = materialize(", StringComparison.Ordinal);
        const string said = "let Said = Tokens | distinct Lowered;";
        int end = parser.IndexOf(said, StringComparison.Ordinal);
        if (start < 0 || end < start)
            throw new InvalidOperationException("fnParse's body no longer holds the tokens parse_nouns reads.");
        string tokens = parser[start..(end + said.Length)];
        string parts = string.Join(", ", QuestionWords.KnownParts.Select(part => "\"" + part + "\""));
        return string.Join("\n",
            "{",
            tokens,
            $"let Tagged = {LexiconFunction} | where Word in~ (Said) and Tag in ({parts}) | summarize Tags = make_set(Tag) by Lowered = tolower(Word);",
            $"let Excluded = {ExcludedWordsFunction}() | project Lowered = Word;",
            $"let Leaning = {QuestionWords.LeaningQuery(LexiconFunction)};",
            "Tokens",
            "| sort by TranscriptId asc, Author asc, SentenceIndex asc, TokenIndex asc",
            "| serialize Position = toint(row_number(0, TranscriptId != prev(TranscriptId) or Author != prev(Author)))",
            "| join kind=leftouter Tagged on Lowered",
            "| join kind=leftanti Excluded on Lowered",
            "| lookup kind=leftouter Leaning on Lowered",
            $"| extend TaggedBy = {QuestionWords.TaggedByKql}, Tags = coalesce(Tags, dynamic([])), Leans = coalesce(Leans, \"\")",
            $"| where ({QuestionWords.IsNounKql}) or ({QuestionWords.IsNameKql})",
            "| project TranscriptId, Author, Noun = Lowered, Position",
            "}");
    }

    // parse_names' body: parse_nouns' rows that are names, so the two cannot disagree on what a name is.
    public static string NameParserBody()
        => ReplaceExactly(ReplaceExactly(NounParserBody(),
            $"| where ({QuestionWords.IsNounKql}) or ({QuestionWords.IsNameKql})", $"| where {QuestionWords.IsNameKql}", 1),
            "| project TranscriptId, Author, Noun = Lowered, Position", "| project TranscriptId, Author, Name = Lowered, Position", 1);

    // fnParse's own body, widened to tag many texts at once and number positions within each, so the update policy and fnParse cannot tag differently.
    public static string RowParserBody()
    {
        string body = GraphSchemaScript.DeclaredFnParseFunctionBody();
        body = ReplaceExactly(body, "print Text = text", "Texts", 1);
        body = ReplaceExactly(body, "| sort by SentenceIndex asc, TokenIndex asc", "| sort by TranscriptId asc, Author asc, SentenceIndex asc, TokenIndex asc", 1);
        body = ReplaceExactly(body, "| serialize Position = toint(row_number() - 1)", "| serialize Position = toint(row_number(0, TranscriptId != prev(TranscriptId) or Author != prev(Author)))", 1);
        body = ReplaceExactly(body, "| project Sentence = toint(SentenceIndex), Position, Word = tolower(Word), Tags, Leans, TaggedBy, Capitalized", "| project TranscriptId, Author, Sentence = toint(SentenceIndex), Position, Word = tolower(Word), Tags, Leans, TaggedBy, Capitalized", 1);
        return body;
    }

    private const string ExchangeTexts = $"""
        let Exchanges = Transcripts | where Role == "Exchange";
        let Texts = union
            (Exchanges | project TranscriptId, Author = "{TranscriptLanes.UserAuthor}", Text = Prompt),
            (Exchanges | project TranscriptId, Author = "{TranscriptLanes.EveAuthor}", Text = Response);
        """;

    // The per-turn edge query the row-wise body below is derived from; EdgesBody patches EdgeQuery by exact match counts, so its text is load-bearing.

    // A word the lexicons call both a noun and a verb is a noun to every verb but itself, since a source sits before its verb and a target after.
    private static readonly string EdgeQuery = $$"""
        let Prompt = base64_decode_tostring("__PROMPT_BASE64__");
        let Response = base64_decode_tostring("__RESPONSE_BASE64__");
        let Tagged = materialize(
            union (fnParse(Prompt) | extend Author = "User"),
                  (fnParse(Response) | extend Author = "Eve")
            | project Author, SentenceIndex = Sentence, TokenIndex = Position, Word, Tags, Leans, TaggedBy, Capitalized
        );
        let Verbs = Tagged
            | where {{QuestionWords.IsVerbKql}}
            | project Author, SentenceIndex, VerbIndex = TokenIndex, Verb = Word;
        let Nouns = Tagged
            | where ({{QuestionWords.IsNounKql}}) or ({{QuestionWords.IsNameKql}})
            | project Author, SentenceIndex, NounIndex = TokenIndex, Noun = Word;
        let Sources =
            Verbs
            | join kind=inner (Nouns | project Author, SentenceIndex, SourceIndex = NounIndex, Source = Noun) on Author, SentenceIndex
            | where SourceIndex < VerbIndex
            | summarize arg_max(SourceIndex, Source) by Author, SentenceIndex, VerbIndex, Verb;
        let Targets =
            Verbs
            | join kind=inner (Nouns | project Author, SentenceIndex, TargetIndex = NounIndex, Target = Noun) on Author, SentenceIndex
            | where TargetIndex > VerbIndex
            | summarize arg_min(TargetIndex, Target) by Author, SentenceIndex, VerbIndex, Verb;
        Sources
        | join kind=inner Targets on Author, SentenceIndex, VerbIndex, Verb
        | project SourceId = tolower(Source), Type = tolower(Verb), TargetId = tolower(Target), Author
        """;

    // A turn's nouns and places by the one rule TranscriptEntities is written by, a node per noun as said and per place by the name GeoNames knows
    // it by, as "European" is Europe; a word that is both is a node by each, and readers count a node's turns, so it is not weighed twice.
    public static string NodesBody()
    {
        return NodesOf(ReplaceExactly(ExchangeTexts, "(Exchanges | project TranscriptId, Author = \"" + TranscriptLanes.UserAuthor + "\"", $"(Exchanges | where {PromptNotTaken} | project TranscriptId, Author = \"{TranscriptLanes.UserAuthor}\"", 1) + "\n");
    }

    public static string PromptNodesBody() => NodesOf(PromptTexts);

    private static string NodesOf(string texts)
    {
        return "{\n" + texts + NounsAndPlacesNamed()
            + "union (NounsNamed | project NodeId = Noun, TranscriptId, Author),\n"
            + "    (PlacesNamed | project NodeId = tolower(Location), TranscriptId, Author | distinct NodeId, TranscriptId, Author)\n"
            + "| project NodeId, TranscriptId, Created = now(), Author\n}";
    }

    // The one extraction rule over a set of Texts: parse_nouns' nouns and parse_locations' places, each kept whatever the other finds.
    // decision-recall-is-a-scored-pile
    public static string NounsAndPlacesNamed()
        => maas.Data.RecallQueries.NounsAndPlacesNamed;

    // The lets that find a set of Texts' nouns and places, ending in Found, by the rule Nodes is written by; a word both find is kept as both.
    public static string EntitiesFound()
    {
        return NounsAndPlacesNamed()
            + $"let Places = PlacesNamed | project TranscriptId, Author, Entity = Name, Kind = \"{TranscriptEntities.LocationKind}\" | distinct TranscriptId, Author, Entity, Kind;\n"
            + $"let Nouns = NounsNamed | project TranscriptId, Author, Entity = Noun, Kind = \"{TranscriptEntities.NounKind}\" | distinct TranscriptId, Author, Entity, Kind;\n"
            + "let Found = materialize(union Nouns, Places);\n";
    }

    // The per-turn edge query with every grouping widened by TranscriptId, so many turns can be extracted in one batch.
    public static string EdgesBody()
    {
        string query = EdgeQuery;
        int tagged = query.IndexOf("let Verbs", StringComparison.Ordinal);
        if (tagged < 0)
            throw new InvalidOperationException("The edge query no longer declares Verbs, so the row-wise edge extraction cannot be derived from it.");

        string rest = query[tagged..];
        rest = ReplaceExactly(rest, "project Author, SentenceIndex", "project TranscriptId, Author, SentenceIndex", 4);
        rest = ReplaceExactly(rest, "on Author, SentenceIndex", "on TranscriptId, Author, SentenceIndex", 3);
        rest = ReplaceExactly(rest, "by Author, SentenceIndex", "by TranscriptId, Author, SentenceIndex", 2);
        rest = ReplaceExactly(rest, "TargetId = tolower(Target), Author", "TargetId = tolower(Target), TranscriptId, Author", 1);

        const string taggedRows = """
            let Tagged = materialize(
                fnParseRows(Texts)
                | project TranscriptId, Author, SentenceIndex = Sentence, TokenIndex = Position, Word, Tags, Leans, TaggedBy, Capitalized
            );
            """;
        // The noun-verb-noun edges become one let beside the places' "in" edges, both written as one table.
        int join = rest.IndexOf("| join kind=inner Targets", StringComparison.Ordinal);
        int final = rest.LastIndexOf('\n', join - 2) + 1;
        if (join < 0 || !rest[final..join].TrimEnd().EndsWith("Sources", StringComparison.Ordinal))
            throw new InvalidOperationException("The edge query no longer ends in Sources joined to Targets, so the noun edges cannot be named beside the place edges.");
        rest = rest[..final] + "let NounEdges = " + rest[final..].TrimEnd() + ";";
        return "{\n" + ExchangeTexts + "\n" + taggedRows + "\n" + rest + "\n" + $"let PlacesNamed = {GeoNamesLocations.ParserFunction}(Texts);" + "\n" + PlaceEdges
            + "\nunion NounEdges, PlaceEdges\n| project SourceId, Type, TargetId, TranscriptId, Author, Created = now()\n}";
    }

    // Adjacent nouns and names in one sentence, a run of two or more being one compound; the words are put back in order by position, since
    // make_list does not promise one.
    public static string CompoundsBody() => $$"""
        {
        fnParse(text)
        | order by Position asc
        | extend IsNoun = {{QuestionWords.IsNounKql}}
        | extend Run = row_cumsum(iff(IsNoun and prev(IsNoun) and prev(Sentence) == Sentence and prev(Position) == Position - 1, 0, 1))
        | where IsNoun
        | summarize Positions = make_list(Position), Words = make_list(Word), Sentence = take_any(Sentence) by Run
        | where array_length(Words) > 1
        | extend (SortedPositions, SortedWords) = array_sort_asc(Positions, Words)
        | project Sentence, Position = toint(SortedPositions[0]), Compound = strcat_array(SortedWords, " "), Words = SortedWords
        | order by Position asc
        }
        """;

    // The edge query for one text, so a triple and an edge are found by the same rule.
    public static string TriplesBody()
    {
        string query = EdgeQuery;
        int verbs = query.IndexOf("let Verbs", StringComparison.Ordinal);
        if (verbs < 0)
            throw new InvalidOperationException("The edge query no longer declares Verbs, so the triples cannot be derived from it.");

        string rest = ReplaceExactly(query[verbs..].TrimEnd(),
            "| project SourceId = tolower(Source), Type = tolower(Verb), TargetId = tolower(Target), Author",
            "| project Sentence = SentenceIndex, Position = VerbIndex, Source = tolower(Source), Verb = tolower(Verb), Target = tolower(Target)\n| order by Position asc", 1);
        const string tagged = """
            let Tagged = materialize(
                fnParse(text) | extend Author = "Text"
                | project Author, SentenceIndex = Sentence, TokenIndex = Position, Word, Tags, Leans, TaggedBy, Capitalized
            );
            """;
        return "{\n" + tagged + "\n" + rest + "\n}";
    }

    // The command that declares a table's routing function, so a column drop run before the script can bring the function level with it at once.
    public static string? RoutingFunctionCommand(string table)
        => Tables().FirstOrDefault(definition => definition.Name == table && definition.UpdatePolicy is not null) is { UpdatePolicy: { } policy } found
            ? found.Commands.Select(command => command.Command).FirstOrDefault(command => command.StartsWith(".create-or-alter function ", StringComparison.Ordinal) && command.Contains($" {policy.Function}()", StringComparison.Ordinal))
            : null;

    private static (string, string) PolicyFunction(string name, string docstring, string body)
        => ($"declaring {name}", $".create-or-alter function with (folder = \"ingestion\", docstring = \"{docstring}\", skipvalidation = true) {name}() {body}");

    private static (string, string) UpdatePolicyCommand(string table, string source, string function) => UpdatePolicyCommand(table, (source, function));

    private static (string, string) UpdatePolicyCommand(string table, params (string Source, string Function)[] fedFrom)
        => ($"feeding {table} from {string.Join(" and ", fedFrom.Select(each => $"{each.Source} through {each.Function}"))}",
            $".alter table {table} policy update @'[{string.Join(", ", fedFrom.Select(each => $"{{\"IsEnabled\": true, \"Source\": \"{each.Source}\", \"Query\": \"{each.Function}()\", \"IsTransactional\": false, \"PropagateIngestionProperties\": false}}"))}]'");

    // ---- reading what the database holds -----------------------------------------------------------

    public static bool PolicyRoutes(string? showResponse, string source, string function)
    {
        string policy = showResponse is null ? string.Empty : ReadCell(showResponse, "Policy");
        if (string.IsNullOrWhiteSpace(policy) || policy == "null")
            return false;
        using var document = JsonDocument.Parse(policy);
        return document.RootElement.ValueKind == JsonValueKind.Array && document.RootElement.EnumerateArray().Any(entry =>
            entry.TryGetProperty("IsEnabled", out var enabled) && enabled.ValueKind == JsonValueKind.True
            && string.Equals(entry.GetProperty("Source").GetString(), source, StringComparison.Ordinal)
            && string.Equals(entry.GetProperty("Query").GetString(), $"{function}()", StringComparison.Ordinal));
    }

    // The first row's value in the named column of a Kusto v1 response.
    // A count query's one Count cell, or -1 when the response holds none.
    public static long ReadCount(string response)
        => long.TryParse(ReadCell(response, "Count"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long count) ? count : -1;

    public static string ReadCell(string response, string column)
    {
        using var document = JsonDocument.Parse(response);
        var table = document.RootElement.GetProperty("Tables")[0];
        int index = table.GetProperty("Columns").EnumerateArray().Select(c => c.GetProperty("ColumnName").GetString()).ToList().IndexOf(column);
        var rows = table.GetProperty("Rows");
        if (index < 0 || rows.GetArrayLength() == 0)
            return string.Empty;
        var cell = rows[0][index];
        return cell.ValueKind == JsonValueKind.String ? cell.GetString() ?? string.Empty : cell.GetRawText();
    }

    // Spacing is how Kusto chooses to print a body, not part of it.
    public static bool BodiesMatch(string live, string declaredCommand)
        => Normalize(live) == Normalize(declaredCommand[declaredCommand.IndexOf('{')..]);

    // The function a declaring command names, read from the command itself.
    public static string FunctionNameOf(string command) => OwnerOf(command) ?? throw new InvalidOperationException("The command declares no function.");

    private static string Normalize(string body) => new(body.Where(c => !char.IsWhiteSpace(c)).ToArray());

    private static string ReplaceExactly(string text, string from, string to, int expected)
    {
        int count = 0;
        for (int index = text.IndexOf(from, StringComparison.Ordinal); index >= 0; index = text.IndexOf(from, index + from.Length, StringComparison.Ordinal))
            count++;
        if (count != expected)
            throw new InvalidOperationException($"Expected \"{from}\" {LogDetail.Plural(expected, "time")} in the declared query and found it {count}; the row-wise derivation no longer matches its source.");
        return text.Replace(from, to, StringComparison.Ordinal);
    }
}
