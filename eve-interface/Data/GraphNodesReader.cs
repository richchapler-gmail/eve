using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using maas.Diagnostics;

namespace maas.Data;

public sealed record GraphNodeSummary(
    string Name,
    long Turns,
    long Occurrences,
    DateTimeOffset First,
    DateTimeOffset Last,
    string Author);

public sealed record GraphNodeTurn(string TurnId, string Prompt);

public sealed record GraphNodesSnapshot(
    GraphSnapshotState State,
    IReadOnlyList<GraphNodeSummary> Nodes,
    string? Reason,
    DateTimeOffset ReadAt)
{
    public static GraphNodesSnapshot NotConfigured(string reason) =>
        new(GraphSnapshotState.NotConfigured, [], reason, DateTimeOffset.UtcNow);

    public static GraphNodesSnapshot Failed(string reason) =>
        new(GraphSnapshotState.Failed, [], reason, DateTimeOffset.UtcNow);

    // What failed, kept for the log and never shown; the Reason is the one line a person reads.
    public Exception? Failure { get; init; }

    // The plurals counted under their singular, each with it.
    public IReadOnlyDictionary<string, string>? Joined { get; init; }

    public GraphSnapshot ToGraphSnapshot(GraphEdgesSnapshot? edgeSnapshot = null)
    {
        if (State == GraphSnapshotState.NotConfigured)
            return GraphSnapshot.NotConfigured(Reason ?? "Data Explorer is not configured.");

        if (State == GraphSnapshotState.Failed)
            return GraphSnapshot.Failed(Reason ?? "The nodes view read failed.");

        var nodes = Nodes.Select(node => new GraphSnapshotNode(
            node.Name,
            node.Name,
            "name",
            node.Name,
            string.Empty,
            0,
            node.Occurrences,
            node.First,
            node.Last,
            new Dictionary<string, string>(),
            new GraphRowAuthorship(node.Author),
            Turns: node.Turns,
            Occurrences: node.Occurrences)
        { SaidAs = PluralForms.SaidAs(node.Name, Joined) is { Count: > 1 } words ? words : [] }).ToArray();

        var edges = edgeSnapshot?.Trails.Select(trail => new GraphSnapshotEdge(
            trail.Id,
            trail.SourceId,
            trail.TargetId,
            trail.Label,
            string.Empty,
            0,
            trail.Weight,
            trail.Latest,
            new Dictionary<string, string>(),
            new GraphRowAuthorship(trail.Authors.Count == 2 ? GraphNodeAuthors.Both : trail.Authors[0]),
            trail.Weight)).ToArray() ?? [];

        var existingIds = nodes.Select(node => node.Id).ToHashSet(StringComparer.Ordinal);
        var missingIds = edges.SelectMany(edge => new[] { edge.SourceNodeId, edge.TargetNodeId })
            .Where(id => !existingIds.Contains(id)).Distinct(StringComparer.Ordinal).ToArray();
        var endpointNodes = missingIds.Select(id =>
        {
            var incidentEdges = edges.Where(edge => edge.SourceNodeId == id || edge.TargetNodeId == id).ToArray();
            var authors = incidentEdges.Select(edge => edge.Provenance.Author).Distinct(StringComparer.Ordinal).ToArray();
            string author = authors.Length > 1 || authors.Contains(GraphNodeAuthors.Both)
                ? GraphNodeAuthors.Both : authors[0];
            return new GraphSnapshotNode(id, id, "name", id, string.Empty, 0, 0,
                incidentEdges.Min(edge => edge.LastSeen), incidentEdges.Max(edge => edge.LastSeen),
                new Dictionary<string, string>(), new GraphRowAuthorship(author));
        });

        return GraphSnapshot.FromRead(nodes.Concat(endpointNodes).ToArray(), edges, truncated: false,
            edgeSnapshot is null ? ReadAt : edgeSnapshot.ReadAt) with
        {
            NodeOnlyMode = true,
            TrailMode = edgeSnapshot is not null,
            Relationships = edgeSnapshot?.Relationships ?? 0,
            SelfWalks = edgeSnapshot?.SelfWalks ?? 0,
            AddedEndpointNodes = missingIds.Length
        };
    }
}

public sealed record GraphNodeDetailRow(string? Label, string Text);

public sealed record GraphNodeDetail(string Title, IReadOnlyList<GraphNodeDetailRow> Rows);

public static class GraphNodeDetails
{
    public static GraphNodeDetail ForNode(
        GraphNodeSummary node,
        IReadOnlyList<GraphNodeTurn> turns,
        Func<DateTimeOffset, string> formatTime,
        IReadOnlyList<GraphSnapshotEdge>? trails = null,
        IReadOnlyList<string>? saidAs = null)
    {
        var rows = new List<GraphNodeDetailRow>();
        if (saidAs is { Count: > 1 })
            rows.Add(new("Said As", string.Join(", ", saidAs)));
        rows.AddRange(
        [
            new("Speaker", node.Author),
            new("Transcripts", node.Turns.ToString("N0", CultureInfo.CurrentCulture)),
            new("Occurrences", node.Occurrences.ToString("N0", CultureInfo.CurrentCulture)),
            new("First seen", formatTime(node.First)),
            new("Last seen", formatTime(node.Last)),
            new(null, "Transcripts that mention this name")
        ]);

        if (turns.Count == 0)
        {
            rows.Add(new(null, "No matching transcripts were found."));
        }
        else
        {
            foreach (var turn in turns)
            {
                rows.Add(new("TranscriptId", turn.TurnId));
                rows.Add(new("Prompt", turn.Prompt));
            }
        }

        var outgoing = (trails ?? []).Where(trail => string.Equals(trail.SourceNodeId, node.Name, StringComparison.Ordinal))
            .OrderBy(trail => trail.TargetNodeId, StringComparer.Ordinal);
        rows.Add(new(null, "Outgoing edges"));
        foreach (var trail in outgoing)
            rows.Add(new(null, $"{trail.TargetNodeId} - {trail.EdgeType} ({trail.Weight:N0})"));

        var incoming = (trails ?? []).Where(trail => string.Equals(trail.TargetNodeId, node.Name, StringComparison.Ordinal))
            .OrderBy(trail => trail.SourceNodeId, StringComparer.Ordinal);
        rows.Add(new(null, "Incoming edges"));
        foreach (var trail in incoming)
            rows.Add(new(null, $"{trail.SourceNodeId} - {trail.EdgeType} ({trail.Weight:N0})"));

        return new GraphNodeDetail(node.Name, rows);
    }
}

public static class GraphNodeSizing
{
    public static double ValueForTurns(long turns) => Math.Max(1, turns);
}

// How solid a node or trail is drawn, from how often it was walked against the most walked on the page.
// Log scale, because walk counts run from one to hundreds and a straight line would leave nearly everything faint.
public static class GraphStrength
{
    public const double Faintest = 0.15;

    public static double Opacity(long count, long mostWalked)
    {
        if (mostWalked <= 1 || count >= mostWalked)
            return 1;
        double share = Math.Log(1 + Math.Max(1, count)) / Math.Log(1 + mostWalked);
        return Math.Round(Faintest + (1 - Faintest) * share, 3);
    }
}

public sealed class GraphNodesReader
{
    private readonly Func<string, CancellationToken, Task<string>> _executeQuery;
    private readonly string _nodesView;
    private readonly string _nodesTable;
    private readonly string _transcriptsTable;
    private readonly IReadOnlyCollection<string>? _userIds;
    private readonly IReadOnlyDictionary<string, string>? _joined;

    // userIds narrows the graph to the turns those people spoke, one person or a run's trial users; null reads everyone's. joined counts each plural
    // under its singular, for named people alone.
    public GraphNodesReader(
        Func<string, CancellationToken, Task<string>> executeQuery,
        string nodesView = EveTables.NodeFirstAndLastSeen,
        string nodesTable = EveTables.Nodes,
        string transcriptsTable = EveTables.Transcripts,
        IReadOnlyCollection<string>? userIds = null,
        IReadOnlyDictionary<string, string>? joined = null)
    {
        _joined = joined;
        _executeQuery = executeQuery;
        _nodesView = nodesView;
        _nodesTable = nodesTable;
        _transcriptsTable = transcriptsTable;
        _userIds = userIds;
    }

    // One person's nodes are read from Nodes itself, since the view's first and last seen are everyone's.
    public string BuildNodesQuery() => _userIds is null ? BuildEveryonesNodesQuery() : $@"{GraphUserScope.TurnsLet(_userIds, _transcriptsTable)}{_nodesTable}
{GraphUserScope.SpokenByUser}
{GraphUserScope.Where(_userIds)}
{NodeJudging.LeaveOut("NodeId")}{GraphUserScope.Join(_joined, "NodeId")}
| summarize Turns = tolong(dcount(TranscriptId)), Occurrences = tolong(count()), HasUser = max(toint(isempty(Author) or tolower(Author) == ""user"")), HasEve = max(toint(tolower(Author) == ""eve"")), First = min(Created), Last = max(Created) by Id = NodeId
| extend Author = case(HasUser == 1 and HasEve == 1, ""Both"", HasEve == 1, ""Eve"", HasUser == 1, ""User"", ""Unknown"")
| project name = Id, Turns, Occurrences, First, Last, Author
| order by name asc";

    private string BuildEveryonesNodesQuery() => $@"let authors = {_nodesTable}
{GraphUserScope.SpokenByUser}
{NodeJudging.LeaveOut("NodeId")}
| summarize Turns = dcount(TranscriptId), Occurrences = count(), HasUser = max(toint(isempty(Author) or tolower(Author) == ""user"")), HasEve = max(toint(tolower(Author) == ""eve"")) by Id = NodeId;
{_nodesView}
| join kind=inner authors on Id
| extend Turns = tolong(coalesce(Turns, 0)), Occurrences = tolong(coalesce(Occurrences, 0))
| extend Author = case(HasUser == 1 and HasEve == 1, ""Both"", HasEve == 1, ""Eve"", HasUser == 1, ""User"", ""Unknown"")
| project name = Id, Turns, Occurrences, First = FirstSeen, Last = LastSeen, Author
| order by name asc";

    public string BuildNodeTurnsQuery(string name) => $@"{GraphUserScope.TurnsLet(_userIds, _transcriptsTable)}let turnIds = {_nodesTable}
| where NodeId in ({GraphUserScope.Words(name, _joined)})
{GraphUserScope.SpokenByUser}
{GraphUserScope.Where(_userIds)}
{NodeJudging.LeaveOut("NodeId")}
| distinct TurnId = TranscriptId;
turnIds
| join kind=leftouter ({_transcriptsTable}
    | where Role == ""Exchange""
    | project TurnId = TranscriptId, Prompt) on TurnId
| project TurnId, Prompt
| order by TurnId asc";

    public async Task<GraphNodesSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            string response = await _executeQuery(BuildNodesQuery(), cancellationToken).ConfigureAwait(false);
            var nodes = ReadNodes(response);
            return new GraphNodesSnapshot(
                nodes.Count == 0 ? GraphSnapshotState.Empty : GraphSnapshotState.Ready,
                nodes,
                null,
                DateTimeOffset.UtcNow) { Joined = _joined };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            // One line for the screen; the exception rides along so the window can log it whole and tell a stopped cluster from a broken query.
            return GraphNodesSnapshot.Failed(FailureChain.Describe(exception)) with { Failure = exception };
        }
    }

    public async Task<IReadOnlyList<GraphNodeTurn>> ReadNodeTurnsAsync(
        string name,
        CancellationToken cancellationToken = default)
    {
        string response = await _executeQuery(BuildNodeTurnsQuery(name), cancellationToken).ConfigureAwait(false);
        return KustoTable.Read(response).Select(row => new GraphNodeTurn(
            RequiredText(row, "TurnId"),
            row.Text("Prompt") ?? string.Empty)).ToArray();
    }

    private static IReadOnlyList<GraphNodeSummary> ReadNodes(string response)
        => KustoTable.Read(response).Select(row => new GraphNodeSummary(
            RequiredText(row, "name"),
            RequiredLong(row, "Turns"),
            RequiredLong(row, "Occurrences"),
            RequiredTime(row, "First"),
            RequiredTime(row, "Last"),
            GraphNodeAuthors.Normalize(row.Text("Author") ?? string.Empty))).ToArray();

    private static string RequiredText(KustoRow row, string column)
    {
        string? value = row.Text(column);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException($"The Graph nodes query returned no {column} value.")
            : value;
    }

    private static long RequiredLong(KustoRow row, string column)
    {
        string value = RequiredText(row, column);
        return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)
            ? parsed
            : throw new InvalidDataException($"The Graph nodes query returned an invalid {column} value: {value}");
    }

    private static DateTimeOffset RequiredTime(KustoRow row, string column)
    {
        string value = RequiredText(row, column);
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : throw new InvalidDataException($"The Graph nodes query returned an invalid {column} value: {value}");
    }
}

// Whose graph the page reads: one person's turns, by the user id every recorded turn carries, or everyone's when none is named.
public static class GraphUserScope
{
    public static string TurnsLet(IReadOnlyCollection<string>? userIds, string transcriptsTable)
        => (userIds is null ? string.Empty : userIds.Count == 1
            ? $"let userTurns = {transcriptsTable} | where {TranscriptUser.Is(KustoText.Quote(userIds.First()))} | distinct TranscriptId;\n"
            : $"let userTurns = {transcriptsTable} | where {TranscriptUser.IsAnyOf(string.Join(", ", userIds.Select(KustoText.Quote)))} | distinct TranscriptId;\n");

    public static string Where(IReadOnlyCollection<string>? userIds) => userIds is null ? string.Empty : "| where TranscriptId in (userTurns)";

    // Each named column's plurals read as the singular they are joined under, so what is counted after it is counted once for both.
    public static string Join(IReadOnlyDictionary<string, string>? joined, params string[] columns)
        => joined is not { Count: > 0 } ? string.Empty
            : string.Concat(columns.Select(column => $"\n| extend {column} = coalesce(tostring({Json(joined)}[{column}]), {column})"));

    private static string Json(IReadOnlyDictionary<string, string> joined)
        => $"dynamic({JsonSerializer.Serialize(joined.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value))})";

    // Every word a node was said by, quoted for an in().
    public static string Words(string node, IReadOnlyDictionary<string, string>? joined) => string.Join(", ", PluralForms.SaidAs(node, joined).Select(KustoText.Quote));

    // Only the words the person said: the model's words echo the person back to themselves.
    public const string SpokenByUser = "| where isempty(Author) or tolower(Author) == \"user\"";
}
