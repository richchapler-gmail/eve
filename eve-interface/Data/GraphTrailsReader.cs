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

public sealed record GraphTrailTypeCount(string Type, long Count, DateTimeOffset Latest);

public sealed record GraphTrailSummary(
    string SourceId,
    string TargetId,
    string Label,
    long Weight,
    IReadOnlyList<string> Authors,
    IReadOnlyList<GraphTrailTypeCount> Types,
    DateTimeOffset Latest)
{
    public string Id => GraphTrailIdentity.ForPair(SourceId, TargetId);
}

public sealed record GraphEdgesSnapshot(
    GraphSnapshotState State,
    IReadOnlyList<GraphTrailSummary> Trails,
    long Relationships,
    long SelfWalks,
    string? Reason,
    DateTimeOffset ReadAt)
{
    public static GraphEdgesSnapshot Failed(string reason) =>
        new(GraphSnapshotState.Failed, [], 0, 0, reason, DateTimeOffset.UtcNow);

    // What failed, kept for the log and never shown; the Reason is the one line a person reads.
    public Exception? Failure { get; init; }
}

public static class GraphTrailIdentity
{
    public static string ForPair(string sourceId, string targetId) =>
        JsonSerializer.Serialize(new[] { sourceId, targetId });
}

public sealed record GraphTrailOccurrence(
    string Type,
    string Author,
    string TurnId,
    string Prompt,
    DateTimeOffset WalkedAt);

public static class GraphTrailDetails
{
    public static GraphNodeDetail ForTrail(GraphTrailSummary trail, IReadOnlyList<GraphTrailOccurrence> occurrences)
    {
        var rows = new List<GraphNodeDetailRow>
        {
            new("Source", trail.SourceId),
            new("Target", trail.TargetId),
            new("Weight", trail.Weight.ToString("N0", CultureInfo.CurrentCulture)),
            new(null, "Verbs")
        };

        var types = occurrences
            .GroupBy(occurrence => occurrence.Type, StringComparer.Ordinal)
            .Select(group => new GraphTrailTypeCount(group.Key, group.LongCount(), group.Max(item => item.WalkedAt)))
            .OrderByDescending(type => type.Count)
            .ThenByDescending(type => type.Latest)
            .ThenBy(type => type.Type, StringComparer.Ordinal)
            .ToArray();

        if (types.Length == 0)
            rows.Add(new(null, "No edge rows were returned for this edge."));
        else
            rows.AddRange(types.Select(type => new GraphNodeDetailRow(type.Type, type.Count.ToString("N0", CultureInfo.CurrentCulture))));

        rows.Add(new("Authors", string.Join(", ", trail.Authors)));
        rows.Add(new(null, "Transcripts"));

        var turns = occurrences
            .GroupBy(occurrence => occurrence.TurnId, StringComparer.Ordinal)
            .Select(group => group.OrderByDescending(item => item.WalkedAt).First())
            .OrderByDescending(item => item.WalkedAt)
            .ThenByDescending(item => item.TurnId, StringComparer.Ordinal)
            .ToArray();

        if (turns.Length == 0)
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

        return new GraphNodeDetail($"{trail.SourceId} -> {trail.TargetId}", rows);
    }
}

public static class GraphTrailStatus
{
    public static string Format(int nodeCount, long edgeCount, long selfEdges, DateTimeOffset readAt)
    {
        string status = $"{nodeCount:N0} nodes, {edgeCount:N0} edges, current as of {DisplayTimeZoneSettings.FormatClock(readAt, DisplayTimeZoneSettings.DefaultZone)}";
        return selfEdges > 0 ? $"{status}, {selfEdges:N0} self-edges not drawn" : status;
    }
}

public sealed class GraphTrailsReader
{
    private readonly Func<string, CancellationToken, Task<string>> _executeQuery;
    private readonly string _edgesTable;
    private readonly string _transcriptsTable;
    private readonly IReadOnlyCollection<string>? _userIds;
    private readonly IReadOnlyDictionary<string, string>? _joined;

    // userIds narrows the trails to the turns those people spoke; null reads everyone's. joined moves a plural's trails to its singular.
    public GraphTrailsReader(
        Func<string, CancellationToken, Task<string>> executeQuery,
        string edgesTable = EveTables.Edges,
        string transcriptsTable = "Transcripts",
        IReadOnlyCollection<string>? userIds = null,
        IReadOnlyDictionary<string, string>? joined = null)
    {
        _joined = joined;
        _executeQuery = executeQuery;
        _edgesTable = edgesTable;
        _transcriptsTable = transcriptsTable;
        _userIds = userIds;
    }

    public string BuildTrailsQuery() => $@"{GraphUserScope.TurnsLet(_userIds, _transcriptsTable)}{GraphTiers.TakenLet(_userIds)}{_edgesTable}
{GraphUserScope.SpokenByUser}
{GraphUserScope.Where(_userIds)}{ExcludedWordsTable.LeaveOutEdges}{DrawAs}
| summarize RelationshipCount = count(), Latest = max(Created), HasUser = max(toint(isempty(Author) or tolower(Author) == ""user"")), HasEve = max(toint(tolower(Author) == ""eve"")), HasUnknown = max(toint(not(isempty(Author) or tolower(Author) == ""user"" or tolower(Author) == ""eve""))) by SourceId, TargetId, Type
| project SourceId, TargetId, Type, RelationshipCount, Latest, HasUser, HasEve, HasUnknown
| order by SourceId asc, TargetId asc, Type asc";

    // A line between two words now drawn as one node leads nowhere.
    private const string OneNode = "\n| where SourceId != TargetId";

    // An edge goes with the node each of its ends is drawn as, and leaves with an end judged no thing.
    private string DrawAs => (_userIds is null ? string.Empty
        : NodeJudging.LeaveOut("SourceId") + NodeJudging.LeaveOut("TargetId") + GraphTiers.DrawAs("SourceId") + GraphTiers.DrawAs("TargetId") + OneNode) + GraphUserScope.Join(_joined, "SourceId", "TargetId");

    // The words each end was said by find the rows, its own when left out, and only those drawn between the two nodes are kept.
    public string BuildTrailOccurrencesQuery(string sourceId, string targetId, IReadOnlyList<string>? sourceWords = null, IReadOnlyList<string>? targetWords = null)
        => $@"{GraphUserScope.TurnsLet(_userIds, _transcriptsTable)}{GraphTiers.TakenLet(_userIds)}{_edgesTable}
| where SourceId in ({GraphUserScope.Words(sourceWords ?? [sourceId])}) and TargetId in ({GraphUserScope.Words(targetWords ?? [targetId])})
{GraphUserScope.SpokenByUser}
{GraphUserScope.Where(_userIds)}{DrawAs}
| where SourceId == {KustoText.Quote(sourceId)} and TargetId == {KustoText.Quote(targetId)}
| join kind=leftouter (
    {_transcriptsTable}
    | where Role == ""Exchange""
    | project TurnId = TranscriptId, Prompt, TurnTimestamp = Timestamp
) on $left.TranscriptId == $right.TurnId
| project Type, Author, TurnId = TranscriptId, Prompt, WalkedAt = coalesce(TurnTimestamp, Created)
| order by WalkedAt desc, TurnId desc";

    public async Task<GraphEdgesSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            string response = await _executeQuery(BuildTrailsQuery(), cancellationToken).ConfigureAwait(false);
            var rows = KustoTable.Read(response).Select(ReadTypeCount).ToArray();
            var trails = new List<GraphTrailSummary>();
            long relationships = 0;
            long selfWalks = 0;

            foreach (var pair in rows.GroupBy(row => (row.SourceId, row.TargetId)))
            {
                long weight = pair.Sum(row => row.Count);
                relationships = checked(relationships + weight);
                var authors = new[] { GraphNodeAuthors.User, GraphNodeAuthors.Eve }
                    .Where(author => pair.Any(row => row.Authors.Contains(author, StringComparer.Ordinal)))
                    .ToArray();
                var types = pair.Select(row => new GraphTrailTypeCount(row.Type, row.Count, row.Latest))
                    .OrderByDescending(type => type.Count)
                    .ThenByDescending(type => type.Latest)
                    .ThenBy(type => type.Type, StringComparer.Ordinal)
                    .ToArray();

                if (string.Equals(pair.Key.SourceId, pair.Key.TargetId, StringComparison.Ordinal))
                {
                    selfWalks = checked(selfWalks + weight);
                    continue;
                }

                trails.Add(new GraphTrailSummary(
                    pair.Key.SourceId,
                    pair.Key.TargetId,
                    types[0].Type,
                    weight,
                    authors,
                    types,
                    pair.Max(row => row.Latest)));
            }

            return new GraphEdgesSnapshot(
                rows.Length == 0 ? GraphSnapshotState.Empty : GraphSnapshotState.Ready,
                trails.OrderBy(trail => trail.SourceId, StringComparer.Ordinal).ThenBy(trail => trail.TargetId, StringComparer.Ordinal).ToArray(),
                relationships,
                selfWalks,
                null,
                DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            // One line for the screen; the exception rides along so the window can log it whole and tell a stopped cluster from a broken query.
            return GraphEdgesSnapshot.Failed(FailureChain.Describe(exception)) with { Failure = exception };
        }
    }

    public async Task<IReadOnlyList<GraphTrailOccurrence>> ReadTrailOccurrencesAsync(
        string sourceId,
        string targetId,
        IReadOnlyList<string>? sourceWords = null,
        IReadOnlyList<string>? targetWords = null,
        CancellationToken cancellationToken = default)
    {
        string response = await _executeQuery(BuildTrailOccurrencesQuery(sourceId, targetId, sourceWords, targetWords), cancellationToken).ConfigureAwait(false);
        return KustoTable.Read(response).Select(row => new GraphTrailOccurrence(
            RequiredText(row, "Type"),
            GraphNodeAuthors.Normalize(row.Text("Author") ?? string.Empty),
            RequiredText(row, "TurnId"),
            row.Text("Prompt") ?? string.Empty,
            RequiredTime(row, "WalkedAt"))).ToArray();
    }

    private static TypeCountRow ReadTypeCount(KustoRow row)
    {
        string sourceId = RequiredText(row, "SourceId");
        string targetId = RequiredText(row, "TargetId");
        string type = RequiredText(row, "Type");
        long count = RequiredLong(row, "RelationshipCount");
        bool hasUser = RequiredFlag(row, "HasUser");
        bool hasEve = RequiredFlag(row, "HasEve");
        bool hasUnknown = RequiredFlag(row, "HasUnknown");

        if (hasUnknown || (!hasUser && !hasEve))
            throw new InvalidDataException($"The edges query returned an unsupported author for {sourceId} -> {targetId}.");

        var authors = new List<string>(2);
        if (hasUser) authors.Add(GraphNodeAuthors.User);
        if (hasEve) authors.Add(GraphNodeAuthors.Eve);

        return new TypeCountRow(sourceId, targetId, type, count, RequiredTime(row, "Latest"), authors);
    }

    private static string RequiredText(KustoRow row, string column)
    {
        string? value = row.Text(column);
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException($"The Graph edges query returned no {column} value.")
            : value;
    }

    private static long RequiredLong(KustoRow row, string column)
    {
        string value = RequiredText(row, column);
        return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) && parsed >= 0
            ? parsed
            : throw new InvalidDataException($"The Graph edges query returned an invalid {column} value: {value}");
    }

    private static bool RequiredFlag(KustoRow row, string column) =>
        row.Text(column) switch
        {
            "1" or "true" or "True" => true,
            "0" or "false" or "False" => false,
            string value => throw new InvalidDataException($"The Graph edges query returned an invalid {column} value: {value}"),
            _ => throw new InvalidDataException($"The Graph edges query returned no {column} value.")
        };

    private static DateTimeOffset RequiredTime(KustoRow row, string column)
    {
        string value = RequiredText(row, column);
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : throw new InvalidDataException($"The Graph edges query returned an invalid {column} value: {value}");
    }

    private sealed record TypeCountRow(
        string SourceId,
        string TargetId,
        string Type,
        long Count,
        DateTimeOffset Latest,
        IReadOnlyList<string> Authors);
}
