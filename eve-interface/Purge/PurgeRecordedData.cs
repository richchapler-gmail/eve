using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Purge;

// Empties what a person ticks, one box per kind of record, and leaves what a deploy seeds, so nothing goes that was not chosen and no redeploy is needed.
// The tables, functions, policies and the materialized view all stay; only rows go.
public static class PurgeRecordedData
{
    // MCP tool: one kind of record emptied for whom the body names, an admin's alone, as the web's Purge page and a chat call it.
    public const string ToolName = "purge_data";

    // The kinds purge_data takes, each its group by name, lowercase as a tool argument is.
    public static PurgeGroup? GroupNamed(string? kind)
        => Groups.FirstOrDefault(group => string.Equals(group.Label, kind?.Trim(), StringComparison.OrdinalIgnoreCase));

    // Transcripts: what each turn said and ran on. The Event Hub's landing table goes first, so a record still in its ten-second batch
    // has nowhere to be routed from once the rest are empty.
    public static readonly PurgeGroup Transcripts = new(
        "Transcripts",
        "every past turn: what was said and what it ran on",
        [
            EveTables.EventHubRecords,
            EveTables.Transcripts,
            EveTables.TurnConfigurations,
            EveTables.Chunks,
            EveTables.SilverChunks,
            EveTables.SilverQuarantine,
            EveTables.GoldChunks,
            EveTables.GoldComparisons,
            EveTables.PromptSteps,
            // Says whose each row is and no turn, so one person's go by PersonPredicate.
            EveTables.PackedPrompts
        ]);

    // Graph: the nouns, links and places taken from past turns, their vectors, and the view over them; emptied apart from Transcripts so it can be
    // rebuilt from them.
    public static readonly PurgeGroup Graph = new(
        "Graph",
        "the nouns, links and places taken from past turns, and their vectors",
        [EveTables.Nodes, EveTables.NodeVerdicts, EveTables.BronzeNodes, EveTables.BronzeEdges, EveTables.SilverNodes, EveTables.SilverEdges, EveTables.GoldNodes, EveTables.GoldEdges, EveTables.Edges, EveTables.TranscriptEntities, EveTables.EntityVectors]);

    public static readonly PurgeGroup Logs = new(
        "Logs",
        "the record of what went wrong",
        [EveTables.Logs]);

    // Costs are everyone's, so they are only ever emptied whole:
    public static readonly PurgeGroup Costs = new(
        "Costs",
        "what each turn cost",
        [EveTables.Costs],
        ByUser: false);

    // What the graph holds that its capture rule would not take from the turns now: deleted row by row rather than emptied, for everyone
    // whoever asks, since the rule is everyone's. decision-a-changed-capture-rule-is-applied-to-the-graph-it-already-holds
    public static readonly PurgeGroup Rejected = new(
        "Rejected",
        "the nodes and edges the graph's capture rule would not take from the turns now",
        [],
        ByUser: false);

    // The reports scheduled runs recorded as turns before they logged instead: each copied to a Logs row first, then its turn and what stands
    // on it alone deleted, for everyone whoever asks. decision-a-scheduled-run-logs-and-never-writes-memory
    public static readonly PurgeGroup Scheduled = new(
        "Scheduled",
        "the reports scheduled runs recorded as turns, kept as Logs rows, and what was made from them alone",
        [],
        ByUser: false);

    // In the order they are emptied, Transcripts first so the landing table goes before anything it could route to.
    public static readonly IReadOnlyList<PurgeGroup> Groups = [Transcripts, Graph, Logs, Costs, Rejected, Scheduled];

    // Said wherever a kind the backup copies is erased: the export only ever adds, so its copy outlives the erase. Null for a kind it does not copy; a group
    // that names no table of its own deletes rows from those that are copied.
    public static string? KeptInBackup(PurgeGroup group)
        => group.Tables.Count == 0 || group.Tables.Any(table => !EveTables.NotExported.ContainsKey(table))
            ? "The hourly backup keeps its copy until somebody removes it, and restoring it would bring them back"
            : null;

    // Every table a box can empty.
    public static IReadOnlyList<string> PurgeableTables => Groups.SelectMany(group => group.Tables).ToArray();

    // Written by a deploy rather than by a turn; emptying one would leave Eve without her heuristics, prices or lexicon until the next deploy.
    public static readonly IReadOnlyList<string> SeededTables =
    [
        EveTables.Heuristics,
        EveTables.HeuristicEntries,
        EveTables.Rates,
        EveTables.LexiconTreebank,
        EveTables.LexiconWordNet,
        EveTables.LexiconWiktionary,
        EveTables.LexiconBrown,
        EveTables.LexiconGeoNames
    ];

    // Captured from Azure's and Anthropic's billing by the costs pipeline rather than recorded by a turn; the bills were paid whatever Eve remembers, so a purge never empties them.
    public static readonly IReadOnlyList<string> CapturedTables = [EveTables.AzureCosts, EveTables.AnthropicCosts];

    // Written by a person on the Testing tab or on Enrich's Instructions page, or by a run started there; a purge isolates one run from the next, so the cases, the measurements and the instructions must outlive it.
    // decision-test-telemetry-survives-the-purge
    // ContestedQuestions among them, because a contest is a person's judgment of the benchmark and no run should erase it.
    public static readonly IReadOnlyList<string> AuthoredTables = [EveTables.Evaluations, EveTables.Runs, EveTables.Reports, EveTables.Trials, EveTables.TrialSteps, EveTables.Judgments, EveTables.Instructions, EveTables.Prompts, EveTables.NodeTypes, EveTables.AssistantNames, EveTables.DictionaryWords, EveTables.ContestedQuestions, EveTables.ExcludedWords, EveTables.QueueItems, EveTables.Journal, EveTables.Decisions, EveTables.Thumbs, EveTables.Photos];

    // Code is made from the repository by every deploy; a benchmark's questions made ready by Stage, and the summaries of their turns kept once, master data no purge box empties; Purge on
    // Benchmarks takes a set's with its questions. decision-a-benchmark-is-staged-once-and-copied-on-demand
    public static readonly IReadOnlyList<string> StagedTables = [EveTables.StagedBenchmarkTurns, EveTables.SummaryCache, EveTables.Code];

    // The view over Nodes keeps its own materialized rows, so the graph would still show the old nouns without this.
    public const string NodesView = EveTables.NodeFirstAndLastSeen;

    // Vectors kept by the text alone, which no row says anyone's of, so a purge for fewer than everyone takes them by UnheldTextsQuery instead.
    public static readonly IReadOnlyList<string> SharedTables = [EveTables.EntityVectors];

    // A group Groups does not list comes last rather than being left out, so nothing chosen is skipped in silence.
    public static IReadOnlyList<string> TablesToClear(IReadOnlyCollection<PurgeGroup> chosen)
        => Groups.Where(chosen.Contains).Concat(chosen.Except(Groups)).SelectMany(group => group.Tables).ToArray();

    // Data Explorer refuses .clear table data on a materialized view's source with a 400, so Nodes drops its extents instead.
    public static string ClearCommand(string table)
        => table == EveTables.Nodes ? $".drop extents from {table}" : $".clear table {table} data";

    // The view is emptied with Graph, because it is built from Nodes.
    public static IReadOnlyList<(string Description, string Command)> Commands(IReadOnlyCollection<PurgeGroup> chosen)
        => TablesToClear(chosen)
            .Select(table => ($"emptying {table}", ClearCommand(table)))
            .Concat(chosen.Contains(Graph)
                ? new[] { ($"emptying the materialized view {NodesView}", $".clear materialized-view {NodesView} data") }
                : Array.Empty<(string, string)>())
            .ToArray();

    // Data Explorer will not drop Nodes extents that NodeFirstAndLastSeen has not yet processed, which is the case for a few seconds after a turn lands;
    // a failure for that reason is a wait, not a fault. platform-a-materialized-view-holds-its-source-until-it-catches-up
    public static bool IsWaitingOnTheView(string failure)
        => failure.Contains("conflicts with materialized view", StringComparison.OrdinalIgnoreCase);

    // ---- one user's rows --------------------------------------------------------------------------------
    // Every other table names a turn and only Transcripts says whose it was, so a user's purge reads their turns first and deletes by them.
    // decision-a-user-purge-deletes-by-the-turns-transcripts-says-are-theirs

    // Soft delete names its rows by literal, because its predicate may read only the table it deletes from; this keeps each command short.
    public const int TurnsPerCommand = 500;

    // The turns a user spoke, as the single column Id.
    public static string UserTurnsQuery(string userId)
        // A prompt kept before its answer has chunks and nodes and may never have a row in Transcripts.
        => $"union ({EveTables.Transcripts} | where {TranscriptUser.Is(KustoText.Quote(userId))} | project TranscriptId), ({EveTables.PackedPrompts} | where UserId == {KustoText.Quote(userId)} and isnotempty(TranscriptId) | project TranscriptId) | summarize by Id = TranscriptId";

    // The turns of every user whose id begins with the prefix, as the single column Id.
    public static string UsersStartingWithTurnsQuery(string prefix)
        => $"union ({EveTables.Transcripts} | where {TranscriptUser.Id} startswith {KustoText.Quote(prefix)} | project TranscriptId), ({EveTables.PackedPrompts} | where UserId startswith {KustoText.Quote(prefix)} and isnotempty(TranscriptId) | project TranscriptId) | summarize by Id = TranscriptId";

    // The view keeps a noun after its last Nodes row is gone, so the nouns only the purged user held are found after their Nodes rows go.
    public const string OrphanedNodesQuery =
        $"{NodesView} | project Id | join kind=leftanti ({EveTables.Nodes} | summarize by NodeId) on $left.Id == $right.NodeId";

    // The predicate that picks a set of turns' rows from a table; null for a table whose rows belong to no turn.
    public static string? TurnPredicate(string table, string quotedIds) => table switch
    {
        EveTables.EventHubRecords => $"tostring(Record.TranscriptId) in ({quotedIds}) or tostring(Record.TurnId) in ({quotedIds})",
        EveTables.Transcripts or EveTables.Nodes or EveTables.NodeVerdicts or EveTables.BronzeNodes or EveTables.BronzeEdges or EveTables.Edges or EveTables.TranscriptEntities or EveTables.Chunks or EveTables.TurnConfigurations or EveTables.Logs => $"TranscriptId in ({quotedIds})",
        // A call that made memory from several turns goes when any of them goes, as that memory does.
        EveTables.Costs => $"TranscriptId in ({quotedIds}) or array_length(set_intersect(TranscriptIds, dynamic([{quotedIds}]))) > 0",
        // A Silver or Gold chunk or node goes when any turn behind it goes, since its words came from that turn too; it is made again from what is left.
        EveTables.SilverChunks or EveTables.SilverQuarantine or EveTables.GoldChunks or EveTables.GoldComparisons or EveTables.SilverNodes or EveTables.SilverEdges or EveTables.GoldNodes or EveTables.GoldEdges or EveTables.PromptSteps => $"array_length(set_intersect(TranscriptIds, dynamic([{quotedIds}]))) > 0",
        _ => null
    };

    // The rows of every turn but the given ones; a row tied to no turn is no one's, so it stays.
    public static string? OtherTurnsPredicate(string table, IReadOnlyList<string> keptIds)
    {
        string kept = QuotedList(keptIds);
        bool any = keptIds.Count > 0;
        return table switch
        {
            EveTables.EventHubRecords => "(isnotempty(tostring(Record.TranscriptId)) or isnotempty(tostring(Record.TurnId)))"
                + (any ? $" and not(tostring(Record.TranscriptId) in ({kept}) or tostring(Record.TurnId) in ({kept}))" : string.Empty),
            EveTables.Transcripts or EveTables.Nodes or EveTables.NodeVerdicts or EveTables.BronzeNodes or EveTables.BronzeEdges or EveTables.Edges or EveTables.TranscriptEntities or EveTables.Chunks or EveTables.TurnConfigurations or EveTables.Logs => "isnotempty(TranscriptId)" + (any ? $" and TranscriptId !in ({kept})" : string.Empty),
            EveTables.Costs => any ? $"(isnotempty(TranscriptId) and TranscriptId !in ({kept})) or array_length(set_difference(TranscriptIds, dynamic([{kept}]))) > 0"
                : "isnotempty(TranscriptId) or array_length(TranscriptIds) > 0",
            EveTables.SilverChunks or EveTables.SilverQuarantine or EveTables.GoldChunks or EveTables.GoldComparisons or EveTables.SilverNodes or EveTables.SilverEdges or EveTables.GoldNodes or EveTables.GoldEdges or EveTables.PromptSteps => any ? $"array_length(set_difference(TranscriptIds, dynamic([{kept}]))) > 0" : "true",
            _ => null
        };
    }

    // The rows a table keeps by person rather than by turn: PackedPrompts, and the same records in the Event Hub's landing table, which holds
    // them a day; null for every other table.
    public static string? PersonPredicate(string table, PurgeWhose whose)
    {
        ArgumentNullException.ThrowIfNull(whose);
        string user = KustoText.Quote(whose.UserId ?? string.Empty);
        string IsTheirs(string column)
            => whose.Except ? $"isnotempty({column}) and {column} != {user}"
                : whose.StartsWith ? $"{column} startswith {user}"
                : $"{column} == {user}";
        return table switch
        {
            EveTables.PackedPrompts => IsTheirs("UserId"),
            EveTables.EventHubRecords => $"tostring(Record.{SendEvent.RecordKindField}) == '{SendEvent.PackedPromptKind}' and {IsTheirs("tostring(Record.UserId)")}",
            _ => null
        };
    }

    private static IEnumerable<(string Description, string Command)> PersonCommands(string table, PurgeWhose whose)
        => PersonPredicate(table, whose) is { } predicate
            ? [($"deleting the packed prompts from {table}", $".delete table {table} records <| {table} | where {predicate}")]
            : [];

    // Each chosen table a purge for fewer than everyone cannot reach, said by name, so rows that stay are never reported as gone.
    public static IReadOnlyList<string> UnreachedTables(IReadOnlyCollection<PurgeGroup> chosen, PurgeWhose whose)
        => TablesToClear(chosen)
            .Where(table => !SharedTables.Contains(table) && TurnPredicate(table, string.Empty) is null && PersonPredicate(table, whose) is null)
            .Select(table => $"{table}: nothing says whose its rows are, so none of them were erased")
            .ToArray();

    // Everyone's rows but one user's: one command a table, keeping that user's turns by name.
    public static IReadOnlyList<(string Description, string Command)> ExceptUserCommands(IReadOnlyCollection<PurgeGroup> chosen, PurgeWhose whose, IReadOnlyList<string> keptTurnIds)
    {
        ArgumentNullException.ThrowIfNull(keptTurnIds);
        var commands = new List<(string, string)>();
        foreach (string table in TranscriptsLast(TablesToClear(chosen)))
        {
            if (OtherTurnsPredicate(table, keptTurnIds) is { } predicate)
                commands.Add(($"deleting every turn but {keptTurnIds.Count} kept from {table}", $".delete table {table} records <| {table} | where {predicate}"));
            commands.AddRange(PersonCommands(table, whose));
        }

        return commands;
    }

    // The cached texts no turn's nouns or places and no Silver or Gold memory or node hold, as their hashes, so no command and no Logs row carries the words: every sentence and piece
    // of one, whoever typed it, since a piece is kept with its spelling corrected and so cannot be found by the prompt it came from. A Bronze node's vector stands under its lowercase name.
    // decision-an-erase-empties-the-cache-of-every-text-the-graph-does-not-hold
    public static string UnheldTextsQuery =>
        $"{EveTables.EntityVectors} | distinct Entity | join kind=leftanti (union ({EveTables.TranscriptEntities} | project Entity), ({maas.Data.MemoryVectors.TextsQuery} | project Entity), ({EveTables.BronzeNodes} | project Entity = Words), ({EveTables.BronzeNodes} | project Entity = NodeId), ({EveTables.SilverNodes} | project Entity = Words), ({EveTables.GoldNodes} | project Entity = Words) | distinct Entity) on Entity | project Id = hash_sha256(Entity)";

    // The landing table's copies go whole, since each was routed as it landed.
    public static IReadOnlyList<(string Description, string Command)> UnheldTextCommands(IReadOnlyList<string> hashes)
        => hashes.Chunk(TurnsPerCommand)
            .Select(chunk => ($"deleting {chunk.Length} text(s) kept for speed from {EveTables.EntityVectors}",
                $".delete table {EveTables.EntityVectors} records <| {EveTables.EntityVectors} | where hash_sha256(Entity) in ({QuotedList(chunk)})"))
            .Prepend(($"deleting the texts kept for speed from {EveTables.EventHubRecords}",
                $".delete table {EveTables.EventHubRecords} records <| {EveTables.EventHubRecords} | where tostring(Record.{SendEvent.RecordKindField}) == '{SendEvent.EntityVectorKind}'"))
            .ToArray();

    // The two that say whose a turn is go last, so a purge stopped part way still finds the user's turns when it is run again.
    private static IEnumerable<string> TranscriptsLast(IReadOnlyList<string> tables)
        => tables.OrderBy(table => table == EveTables.Transcripts ? 2 : table == EveTables.PackedPrompts ? 1 : 0);

    public static IReadOnlyList<(string Description, string Command)> UserCommands(IReadOnlyCollection<PurgeGroup> chosen, PurgeWhose whose, IReadOnlyList<string> turnIds)
    {
        ArgumentNullException.ThrowIfNull(turnIds);
        var commands = new List<(string, string)>();
        foreach (string table in TranscriptsLast(TablesToClear(chosen)))
        {
            foreach (var chunk in turnIds.Chunk(TurnsPerCommand))
                if (TurnPredicate(table, QuotedList(chunk)) is { } predicate)
                    commands.Add(($"deleting {chunk.Length} turn(s) from {table}", $".delete table {table} records <| {table} | where {predicate}"));
            commands.AddRange(PersonCommands(table, whose));
        }

        return commands;
    }

    // The nodes no turn would give now, read by running the Nodes update policy's own function over every turn, so the purge and the capture
    // cannot disagree; the edge labels likewise, by the Edges function.
    public static string RejectedNodesQuery
        => $"{EveTables.Nodes} | summarize by Id = NodeId | join kind=leftanti (union ({EveTables.NodesFunction}()), ({EveTables.PromptNodesFunction}()) | summarize by NodeId) on $left.Id == $right.NodeId";

    public static string RejectedEdgeTypesQuery
        => $"{EveTables.Edges} | summarize by Id = Type | join kind=leftanti ({EveTables.EdgesFunction}() | summarize by Type) on $left.Id == $right.Type";

    // Soft delete reads only the table it deletes from, so the rejected are named by literal, a node with every edge that touches it.
    public static IReadOnlyList<(string Description, string Command)> RejectedCommands(IReadOnlyList<string> nodeIds, IReadOnlyList<string> edgeTypes)
        => nodeIds.Chunk(TurnsPerCommand).SelectMany(chunk => new[]
            {
                ($"deleting {chunk.Length} rejected noun(s) from {EveTables.Nodes}", $".delete table {EveTables.Nodes} records <| {EveTables.Nodes} | where NodeId in ({QuotedList(chunk)})"),
                ($"deleting the edges of {chunk.Length} rejected noun(s) from {EveTables.Edges}", $".delete table {EveTables.Edges} records <| {EveTables.Edges} | where SourceId in ({QuotedList(chunk)}) or TargetId in ({QuotedList(chunk)})"),
            })
            .Concat(edgeTypes.Chunk(TurnsPerCommand).Select(chunk =>
                ($"deleting the edges of {chunk.Length} rejected label(s) from {EveTables.Edges}", $".delete table {EveTables.Edges} records <| {EveTables.Edges} | where Type in ({QuotedList(chunk)})")))
            .ToArray();

    // Everyone's rows the rule rejects, then the view's nouns no remaining Nodes row holds; every command is tried, and the failures come back.
    public static async Task<IReadOnlyList<string>> RunRejectedAsync(
        Func<string, string, CancellationToken, Task> execute,
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> readIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(readIds);
        var failures = new List<string>();
        IReadOnlyList<string> nodes, types;
        try
        {
            nodes = await readIds(RejectedNodesQuery, cancellationToken).ConfigureAwait(false);
            types = await readIds(RejectedEdgeTypesQuery, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [$"reading what the capture rule rejects: {ex.Message}"];
        }

        await SendEachAsync(execute, RejectedCommands(nodes, types), failures, cancellationToken).ConfigureAwait(false);
        if (nodes.Count > 0)
        {
            try
            {
                var orphaned = await readIds(OrphanedNodesQuery, cancellationToken).ConfigureAwait(false);
                await SendEachAsync(execute, OrphanedNodeCommands(orphaned), failures, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add($"finding the nouns no remaining node holds: {ex.Message}");
            }
        }

        return failures;
    }

    public static IReadOnlyList<(string Description, string Command)> OrphanedNodeCommands(IReadOnlyList<string> nodeIds)
        => nodeIds.Chunk(TurnsPerCommand)
            .Select(chunk => ($"deleting {chunk.Length} noun(s) no one else said from {NodesView}",
                $".delete materialized-view {NodesView} records <| {NodesView} | where Id in ({QuotedList(chunk)})"))
            .ToArray();

    // ---- the old reports of scheduled runs --------------------------------------------------------------------

    // A report's Exchange row, matched at the start alone as ScheduledRun.Is matches, since one of the person's own messages quotes the prefix mid-sentence.
    private static string ScheduledReports
        => $"{EveTables.Transcripts} | where Role == '{TranscriptRoles.Exchange}' and Prompt startswith {KustoText.Quote(ScheduledRun.Prefix)}";

    // Every turn of a report's exchange, as the single column Id; an empty ExchangeId names no exchange, so it never widens the match.
    public static string ScheduledTurnsQuery
        => $"let reports = {ScheduledReports}; let exchanges = reports | where isnotempty(ExchangeId) | distinct ExchangeId; "
            + $"union (reports | project TranscriptId), ({EveTables.Transcripts} | where isnotempty(ExchangeId) and ExchangeId in (exchanges) | project TranscriptId) "
            + "| summarize by Id = TranscriptId";

    // Each report as the Logs row send_event now writes for one, keyed by its TranscriptId so a purge run twice copies nothing twice. Written
    // straight to Logs rather than through the hub, since the delete that follows must find every report already kept.
    public static string CopyScheduledToLogsCommand
        => $".set-or-append {EveTables.Logs} <| {ScheduledReports} "
            + $"| join kind=leftanti ({EveTables.Logs} | where Type == '{LogTypes.Scheduled}' | project LogId) on $left.TranscriptId == $right.LogId "
            + $"| project LogId = TranscriptId, Timestamp, Type = '{LogTypes.Scheduled}', "
            + "Activity = trim(@\"[\\s:]+\", tostring(extract(@\"^\\s*\\(scheduled task([^)]*)\\)\", 1, Prompt))), "
            + $"Outcome = '', Level = '{LogLevels.Info}', ConversationId = '', ExchangeId = '', SourceTranscriptIds = dynamic(null), "
            + "Message = trim(@\"\\s+\", Response), Reason = '', DurationMs = long(0), Detail = dynamic(null), "
            + $"Channel = tostring(Payload.Channel), TranscriptId = '', Source = '{ToolName}'";

    // The tables a report's turn left rows in, Transcripts last so a purge stopped part way still finds the turns when run again; Logs and Costs
    // keep theirs, since what ran and what it cost happened whatever is remembered.
    public static readonly IReadOnlyList<string> ScheduledTurnTables =
        [EveTables.EventHubRecords, EveTables.TurnConfigurations, EveTables.Chunks, EveTables.Nodes, EveTables.NodeVerdicts, EveTables.BronzeNodes, EveTables.BronzeEdges, EveTables.Edges, EveTables.TranscriptEntities, EveTables.Transcripts];

    // Silver and Gold made from these turns alone go; one that also stands on the person's words stays, for distilling again.
    public static readonly IReadOnlyList<string> ScheduledDistilledTables = [EveTables.SilverChunks, EveTables.SilverQuarantine, EveTables.GoldChunks, EveTables.GoldComparisons, EveTables.SilverNodes, EveTables.SilverEdges, EveTables.GoldNodes, EveTables.GoldEdges, EveTables.PromptSteps];

    // A distilled row whose every turn is among these, named in one command so no row is judged against part of the list.
    public static string WhollyFromPredicate(IReadOnlyList<string> turnIds)
        => $"array_length(TranscriptIds) > 0 and array_length(set_difference(TranscriptIds, dynamic([{QuotedList(turnIds)}]))) == 0";

    public static IReadOnlyList<(string Description, string Command)> ScheduledCommands(IReadOnlyList<string> turnIds)
    {
        ArgumentNullException.ThrowIfNull(turnIds);
        var commands = new List<(string, string)>();
        if (turnIds.Count == 0)
            return commands;
        foreach (string table in ScheduledDistilledTables)
            commands.Add(($"deleting what {turnIds.Count} scheduled run turn(s) alone made from {table}", $".delete table {table} records <| {table} | where {WhollyFromPredicate(turnIds)}"));
        foreach (string table in ScheduledTurnTables)
            foreach (var chunk in turnIds.Chunk(TurnsPerCommand))
                if (TurnPredicate(table, QuotedList(chunk)) is { } predicate)
                    commands.Add(($"deleting {chunk.Length} scheduled run turn(s) from {table}", $".delete table {table} records <| {table} | where {predicate}"));
        return commands;
    }

    // The reports are copied to Logs first and nothing is deleted unless that succeeded, then the turns and what stands on them alone go, then
    // the view's nouns no remaining Nodes row holds. No report left means nothing is sent.
    public static async Task<IReadOnlyList<string>> RunScheduledAsync(
        Func<string, string, CancellationToken, Task> execute,
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> readIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(readIds);
        IReadOnlyList<string> turnIds;
        try
        {
            turnIds = await readIds(ScheduledTurnsQuery, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [$"reading the scheduled runs' transcripts: {ex.Message}"];
        }

        if (turnIds.Count == 0)
            return [];

        try
        {
            await execute($"copying the scheduled runs' reports to {EveTables.Logs}", CopyScheduledToLogsCommand, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [$"copying the scheduled runs' reports to {EveTables.Logs}: {ex.Message}; nothing was deleted, so no report was lost"];
        }

        var failures = new List<string>();
        await SendEachAsync(execute, ScheduledCommands(turnIds), failures, cancellationToken).ConfigureAwait(false);
        try
        {
            var orphaned = await readIds(OrphanedNodesQuery, cancellationToken).ConfigureAwait(false);
            await SendEachAsync(execute, OrphanedNodeCommands(orphaned), failures, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failures.Add($"finding the nouns only the scheduled runs said: {ex.Message}");
        }

        return failures;
    }

    private static string QuotedList(IEnumerable<string> values) => string.Join(", ", values.Select(KustoText.Quote));

    // One user's rows, or everyone's but one user's: that user's turns are read, then every chosen table loses the rows the choice names,
    // then the view loses the nouns no remaining Nodes row holds. A user with no turns may still have packed prompts, a chat that never
    // called send_event, so those are asked for whatever the turns say.
    public static async Task<IReadOnlyList<string>> RunForUserAsync(
        Func<string, string, CancellationToken, Task> execute,
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> readIds,
        IReadOnlyCollection<PurgeGroup> chosen,
        PurgeWhose whose,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(readIds);
        ArgumentNullException.ThrowIfNull(whose);
        string userId = whose.UserId ?? string.Empty;
        var failures = new List<string>();

        if (chosen.FirstOrDefault(group => !group.ByUser) is { } everyonesOnly)
            return [$"{everyonesOnly.Label} is only emptied for all users, so nothing was purged for fewer"];

        IReadOnlyList<string> turnIds;
        try
        {
            turnIds = await readIds(whose.StartsWith ? UsersStartingWithTurnsQuery(userId) : UserTurnsQuery(userId), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [$"reading {userId}'s turns: {ex.Message}"];
        }

        bool anythingGoes = whose.Except || turnIds.Count > 0;
        var commands = whose.Except ? ExceptUserCommands(chosen, whose, turnIds) : UserCommands(chosen, whose, turnIds);
        failures.AddRange(UnreachedTables(chosen, whose));
        await SendEachAsync(execute, commands, failures, cancellationToken).ConfigureAwait(false);

        if (chosen.Contains(Graph) && anythingGoes)
        {
            try
            {
                var orphaned = await readIds(OrphanedNodesQuery, cancellationToken).ConfigureAwait(false);
                await SendEachAsync(execute, OrphanedNodeCommands(orphaned), failures, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add($"finding the nouns only {userId} said: {ex.Message}");
            }
        }

        // After the rows, so a noun only this user said is no longer held. A trial's users typed a benchmark's words, asked again every run, so theirs stay.
        if (!whose.StartsWith && (chosen.Contains(Transcripts) || chosen.Contains(Graph)))
        {
            try
            {
                var unheld = await readIds(UnheldTextsQuery, cancellationToken).ConfigureAwait(false);
                await SendEachAsync(execute, UnheldTextCommands(unheld), failures, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add($"finding the sentences kept for speed: {ex.Message}");
            }
        }

        return failures;
    }

    // Every command is attempted even after one fails, so one refused table does not leave the rest full; the failures come back by name.
    public static async Task<IReadOnlyList<string>> RunAsync(
        Func<string, string, CancellationToken, Task> execute,
        IReadOnlyCollection<PurgeGroup> chosen,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execute);
        var failures = new List<string>();
        await SendEachAsync(execute, Commands(chosen), failures, cancellationToken).ConfigureAwait(false);
        return failures;
    }

    private static async Task SendEachAsync(
        Func<string, string, CancellationToken, Task> execute,
        IEnumerable<(string Description, string Command)> commands,
        List<string> failures,
        CancellationToken cancellationToken)
    {
        foreach (var (description, command) in commands)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await execute(description, command, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures.Add($"{description}: {ex.Message}");
            }
        }
    }
}

// Whose rows a purge empties: everyone's, one user's, (Except) everyone's but one user's, or (StartsWith) every user whose id begins with UserId,
// which is how a trial names its users: the trial id, and the trial id and question for each benchmark question.
public sealed record PurgeWhose(string? UserId, bool Except, bool StartsWith = false)
{
    public static readonly PurgeWhose Everyone = new(null, false);

    public static PurgeWhose Only(string userId) => new(userId, false);

    public static PurgeWhose AllBut(string userId) => new(userId, true);

    public static PurgeWhose UsersStartingWith(string prefix) => new(prefix, false, StartsWith: true);

    public bool IsEveryone => string.IsNullOrWhiteSpace(UserId);

    // Whether a person's rows are among those named.
    public bool Names(string userId)
        => IsEveryone || (StartsWith ? userId.StartsWith(UserId!, StringComparison.Ordinal) : string.Equals(userId, UserId, StringComparison.Ordinal) != Except);
}

// One box on the Data page: what it is called, what is lost with it, and the tables it empties.
// ByUser false is a kind only emptied for everyone; a purge of it for one user is refused rather than widened.
public sealed record PurgeGroup(string Label, string Loses, IReadOnlyList<string> Tables, bool ByUser = true);
