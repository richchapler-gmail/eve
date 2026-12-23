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
    // MCP tool: one kind of record emptied for whom the body names, an admin's alone, as the web's Purge tab and a chat call it.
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
            // Keyed by person and words, not by turn, so a purge for everyone empties it and a purge for one person does not reach it yet.
            EveTables.PackedPrompts
        ]);

    // Graph: the nouns, links and places taken from past turns, their vectors, and the view over them; emptied apart from Transcripts so it can be
    // rebuilt from them.
    public static readonly PurgeGroup Graph = new(
        "Graph",
        "the nouns, links and places taken from past turns, and their vectors",
        [EveTables.Nodes, EveTables.Edges, EveTables.TranscriptEntities, EveTables.EntityVectors]);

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
    // whoever asks, since the rule is everyone's. eve-documentation/DECISIONS.md#decision-a-changed-capture-rule-is-applied-to-the-graph-it-already-holds
    public static readonly PurgeGroup Rejected = new(
        "Rejected",
        "the nodes and edges the graph's capture rule would not take from the turns now",
        [],
        ByUser: false);

    // The reports scheduled runs recorded as turns before they logged instead: each copied to a Logs row first, then its turn and what stands
    // on it alone deleted, for everyone whoever asks. eve-documentation/DECISIONS.md#decision-a-scheduled-run-logs-and-never-writes-memory
    public static readonly PurgeGroup Scheduled = new(
        "Scheduled",
        "the reports scheduled runs recorded as turns, kept as Logs rows, and what was made from them alone",
        [],
        ByUser: false);

    // In the order they are emptied, Transcripts first so the landing table goes before anything it could route to.
    public static readonly IReadOnlyList<PurgeGroup> Groups = [Transcripts, Graph, Logs, Costs, Rejected, Scheduled];

    // One user's other rows are found through their Transcripts rows, so Transcripts goes last.
    public static readonly IReadOnlyList<PurgeGroup> UserGroups = [Graph, Logs, Costs, Transcripts];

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
    // eve-documentation/DECISIONS.md#decision-test-telemetry-survives-the-purge
    // ContestedQuestions among them, because a contest is a person's judgment of the benchmark and no run should erase it.
    public static readonly IReadOnlyList<string> AuthoredTables = [EveTables.Evaluations, EveTables.Runs, EveTables.Reports, EveTables.Trials, EveTables.TrialSteps, EveTables.Judgments, EveTables.Instructions, EveTables.AssistantNames, EveTables.ContestedQuestions, EveTables.ExcludedWords, EveTables.QueueItems, EveTables.Journal, EveTables.Decisions, EveTables.Thumbs];

    // A benchmark's questions made ready by Stage, and the summaries of their turns kept once, master data no purge box empties; Purge on
    // Benchmarks takes a set's with its questions. eve-documentation/DECISIONS.md#decision-a-benchmark-is-staged-once-and-copied-on-demand
    public static readonly IReadOnlyList<string> StagedTables = [EveTables.StagedBenchmarkTurns, EveTables.SummaryCache];

    // What Learn wrote, kept whole and unread until Learn comes back, so no box empties it.
    // eve-documentation/DECISIONS.md#decision-learn-is-buried-until-it-comes-back-with-a-purpose
    public static readonly IReadOnlyList<string> BuriedTables = [EveTables.Learnings, EveTables.LearnState, EveTables.HeuristicScores];

    // The view over Nodes keeps its own materialized rows, so the graph would still show the old nouns without this.
    public const string NodesView = EveTables.NodeFirstAndLastSeen;

    public static IReadOnlyList<string> TablesToClear(IReadOnlyCollection<PurgeGroup> chosen)
        => Groups.Where(chosen.Contains).SelectMany(group => group.Tables).ToArray();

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
    // a failure for that reason is a wait, not a fault. eve-documentation/DECISIONS.md#platform-a-materialized-view-holds-its-source-until-it-catches-up
    public static bool IsWaitingOnTheView(string failure)
        => failure.Contains("conflicts with materialized view", StringComparison.OrdinalIgnoreCase);

    // ---- one user's rows --------------------------------------------------------------------------------
    // Every other table names a turn and only Transcripts says whose it was, so a user's purge reads their turns first and deletes by them.
    // eve-documentation/DECISIONS.md#decision-a-user-purge-deletes-by-the-turns-transcripts-says-are-theirs

    // Soft delete names its rows by literal, because its predicate may read only the table it deletes from; this keeps each command short.
    public const int TurnsPerCommand = 500;

    // The turns a user spoke, as the single column Id.
    public static string UserTurnsQuery(string userId)
        => $"{EveTables.Transcripts} | where {TranscriptUser.Is(KustoText.Quote(userId))} | summarize by Id = TranscriptId";

    // The turns of every user whose id begins with the prefix, as the single column Id.
    public static string UsersStartingWithTurnsQuery(string prefix)
        => $"{EveTables.Transcripts} | where {TranscriptUser.Id} startswith {KustoText.Quote(prefix)} | summarize by Id = TranscriptId";

    // The view keeps a noun after its last Nodes row is gone, so the nouns only the purged user held are found after their Nodes rows go.
    public const string OrphanedNodesQuery =
        $"{NodesView} | project Id | join kind=leftanti ({EveTables.Nodes} | summarize by NodeId) on $left.Id == $right.NodeId";

    // Every person who has spoken, most recent first, for the Governance page's choice of whose rows go.
    public const string UsersQuery =
        $"{EveTables.Transcripts} | extend UserId = {TranscriptUser.Id}, UserDisplayName = tostring(Payload.UserDisplayName)" +
        " | where isnotempty(UserId) | summarize Turns = count(), Name = take_any(UserDisplayName), Last = max(Timestamp) by UserId | order by Last desc";

    // The predicate that picks a set of turns' rows from a table; null for a table whose rows belong to no turn.
    public static string? TurnPredicate(string table, string quotedIds) => table switch
    {
        EveTables.EventHubRecords => $"tostring(Record.TranscriptId) in ({quotedIds}) or tostring(Record.TurnId) in ({quotedIds})",
        EveTables.Transcripts or EveTables.Nodes or EveTables.Edges or EveTables.TranscriptEntities or EveTables.Chunks => $"TranscriptId in ({quotedIds})",
        EveTables.TurnConfigurations or EveTables.Logs or EveTables.Costs => $"TurnId in ({quotedIds})",
        // A Silver or Gold chunk goes when any turn behind it goes, since its words came from that turn too; it is made again from what is left.
        EveTables.SilverChunks or EveTables.SilverQuarantine or EveTables.GoldChunks => $"array_length(set_intersect(TranscriptIds, dynamic([{quotedIds}]))) > 0",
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
            EveTables.Transcripts or EveTables.Nodes or EveTables.Edges or EveTables.TranscriptEntities or EveTables.Chunks => "isnotempty(TranscriptId)" + (any ? $" and TranscriptId !in ({kept})" : string.Empty),
            EveTables.TurnConfigurations or EveTables.Logs or EveTables.Costs => "isnotempty(TurnId)" + (any ? $" and TurnId !in ({kept})" : string.Empty),
            EveTables.SilverChunks or EveTables.SilverQuarantine or EveTables.GoldChunks => any ? $"array_length(set_difference(TranscriptIds, dynamic([{kept}]))) > 0" : "true",
            _ => null
        };
    }

    // Everyone's rows but one user's: one command a table, keeping that user's turns by name.
    public static IReadOnlyList<(string Description, string Command)> ExceptUserCommands(IReadOnlyCollection<PurgeGroup> chosen, IReadOnlyList<string> keptTurnIds)
    {
        ArgumentNullException.ThrowIfNull(keptTurnIds);
        return TranscriptsLast(TablesToClear(chosen))
            .Select(table => (Table: table, Predicate: OtherTurnsPredicate(table, keptTurnIds)))
            .Where(item => item.Predicate is not null)
            .Select(item => ($"deleting every turn but {keptTurnIds.Count} kept from {item.Table}", $".delete table {item.Table} records <| {item.Table} | where {item.Predicate}"))
            .ToArray();
    }

    // ---- how many rows a purge would take -----------------------------------------------------------------.

    // One row a table, TableName and Records, of the rows a purge for these users would take: every row for everyone, else the rows of the
    // turns turnsQuery names, or with except every turn's rows but theirs. A table with nothing to take may be missing, and reads as none.
    public static string CountsQuery(string? turnsQuery, bool except)
    {
        if (turnsQuery is null)
            return string.Join(" | union ", PurgeableTables.Select((table, index) =>
                (index == 0 ? "" : "(") + $"{table} | summarize Records = count() | extend TableName = '{table}'" + (index == 0 ? "" : ")")));
        var counts = PurgeableTables
            .Where(table => Groups.First(group => group.Tables.Contains(table)).ByUser)
            .Select(table => (Table: table, Predicate: except
                ? $"{OtherTurnsPredicate(table, [])} and not({TurnPredicate(table, "turns")})"
                : TurnPredicate(table, "turns")))
            .Where(item => item.Predicate is not null)
            .Select(item => $"({item.Table} | where {item.Predicate} | summarize Records = count() | extend TableName = '{item.Table}')");
        return $"let turns = {turnsQuery} | project Id; union " + string.Join(", ", counts);
    }

    // Transcripts goes last, so a purge stopped part way still finds the user's turns when it is run again.
    private static IEnumerable<string> TranscriptsLast(IReadOnlyList<string> tables)
        => tables.Where(table => table != EveTables.Transcripts).Concat(tables.Where(table => table == EveTables.Transcripts));

    public static IReadOnlyList<(string Description, string Command)> UserCommands(IReadOnlyCollection<PurgeGroup> chosen, IReadOnlyList<string> turnIds)
    {
        ArgumentNullException.ThrowIfNull(turnIds);
        var commands = new List<(string, string)>();
        foreach (string table in TranscriptsLast(TablesToClear(chosen)))
            foreach (var chunk in turnIds.Chunk(TurnsPerCommand))
                if (TurnPredicate(table, QuotedList(chunk)) is { } predicate)
                    commands.Add(($"deleting {chunk.Length} turn(s) from {table}", $".delete table {table} records <| {table} | where {predicate}"));
        return commands;
    }

    // The nodes no turn would give now, read by running the Nodes update policy's own function over every turn, so the purge and the capture
    // cannot disagree; the edge labels likewise, by the Edges function.
    public static string RejectedNodesQuery
        => $"{EveTables.Nodes} | summarize by Id = NodeId | join kind=leftanti ({EveTables.NodesFunction}() | summarize by NodeId) on $left.Id == $right.NodeId";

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
            + $"Channel = tostring(Payload.Channel), TurnId = '', Source = '{ToolName}'";

    // The tables a report's turn left rows in, Transcripts last so a purge stopped part way still finds the turns when run again; Logs and Costs
    // keep theirs, since what ran and what it cost happened whatever is remembered.
    public static readonly IReadOnlyList<string> ScheduledTurnTables =
        [EveTables.EventHubRecords, EveTables.TurnConfigurations, EveTables.Chunks, EveTables.Nodes, EveTables.Edges, EveTables.TranscriptEntities, EveTables.Transcripts];

    // Silver and Gold made from these turns alone go; one that also stands on the person's words stays, for distilling again.
    public static readonly IReadOnlyList<string> ScheduledDistilledTables = [EveTables.SilverChunks, EveTables.SilverQuarantine, EveTables.GoldChunks];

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
    // then the view loses the nouns no remaining Nodes row holds. A user with no turns has nothing of their own to lose, so nothing is sent.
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
        var commands = whose.Except ? ExceptUserCommands(chosen, turnIds) : UserCommands(chosen, turnIds);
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
}

// One person the Governance page can empty the rows of: who, as the transcripts record them, and how many turns they have.
public sealed record PurgeUser(string UserId, string Name, int Turns)
{
    public static IReadOnlyList<PurgeUser> Read(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new PurgeUser(row.Text("UserId") ?? string.Empty, row.Text("Name") ?? string.Empty, row.Int("Turns")))
            .Where(user => user.UserId.Length > 0)
            .ToArray();

    // The name when there is one, else the id, so a user recorded without a name is still choosable.
    public string Label => $"{(Name.Length > 0 ? Name : UserId)} ({Turns} turn{(Turns == 1 ? "" : "s")})";

    // A person recorded without a name takes the one Entra holds, so a list reads "Alex Doe (adoe@…)" rather than an
    // object id.
    public static IReadOnlyList<PurgeUser> Named(IReadOnlyList<PurgeUser> users, IReadOnlyDictionary<string, string> names)
        => users.Select(user => (user.Name.Length == 0 || user.Name == user.UserId) && names.TryGetValue(user.UserId, out var name) ? user with { Name = name } : user).ToArray();
}

// One box on the Data page: what it is called, what is lost with it, and the tables it empties.
// ByUser false is a kind only emptied for everyone; a purge of it for one user is refused rather than widened.
public sealed record PurgeGroup(string Label, string Loses, IReadOnlyList<string> Tables, bool ByUser = true);
