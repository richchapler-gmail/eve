using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace maas.Data;

// A snapshot carries read state so an empty result cannot be mistaken for a query failure.
// See decision-a-failed-read-is-not-an-empty-result.
public enum GraphSnapshotState
{
    // The read succeeded and returned at least one node.
    Ready,

    // The read succeeded and the graph is genuinely empty. This is a legitimate state on every
    // fresh deployment, not a fault, and it must never be rendered as one.
    Empty,

    // There is no store to read from, so no read was attempted; the remedy is a deployment rather than a retry.
    NotConfigured,

    // A read was attempted and it threw. The reason carries what broke.
    Failed
}

// The four authorship columns as one value, so adding a fifth is one edit and the consumers cannot each pick a different subset.
// Unknown, not absent: empty means the store had no answer, and the renderer must not say "user" for it.
public sealed record GraphRowAuthorship(
    string Author = "",
    string Channel = "",
    string Claimed = "",
    string Origin = "")
{
    public static readonly GraphRowAuthorship Unknown = new();
}

public sealed record GraphSnapshotNode(
    string Id,
    string Label,
    string NodeType,
    string NormalizedKey,
    string State,
    double Confidence,
    long OccurrenceCount,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    IReadOnlyDictionary<string, string> Attributes,
    GraphRowAuthorship? Authorship = null,
    long Turns = 0,
    long Occurrences = 0)
{
    public GraphRowAuthorship Provenance => Authorship ?? GraphRowAuthorship.Unknown;

    // The words it was said by where they are more than its own, a plural beside its singular.
    public IReadOnlyList<string> SaidAs { get; init; } = [];
}

public sealed record GraphSnapshotEdge(
    string Id,
    string SourceNodeId,
    string TargetNodeId,
    string EdgeType,
    string State,
    double Confidence,
    long OccurrenceCount,
    DateTimeOffset LastSeen,
    IReadOnlyDictionary<string, string> Attributes,
    GraphRowAuthorship? Authorship = null,
    long Weight = 0)
{
    public GraphRowAuthorship Provenance => Authorship ?? GraphRowAuthorship.Unknown;
}

public sealed record GraphSnapshot(
    GraphSnapshotState State,
    IReadOnlyList<GraphSnapshotNode> Nodes,
    IReadOnlyList<GraphSnapshotEdge> Edges,
    string? Reason,
    DateTimeOffset ReadAt,
    bool Truncated)
{
    public bool NodeOnlyMode { get; init; }
    public bool TrailMode { get; init; }
    public long Relationships { get; init; }
    public long SelfWalks { get; init; }
    public int AddedEndpointNodes { get; init; }

    // The picture chosen for a node, by its id, as the page draws it.
    public IReadOnlyDictionary<string, string>? Portraits { get; init; }

    // Each node's kind where it was read, by its id; null draws no icon, so a kind that could not be read is never shown as a guess.
    public IReadOnlyDictionary<string, string>? Kinds { get; init; }

    // Ready and Empty are decided here rather than by the caller, so "succeeded with nothing" can
    // never be constructed as Ready with an empty list and then rendered as a blank Ready canvas.
    public static GraphSnapshot FromRead(
        IReadOnlyList<GraphSnapshotNode> nodes,
        IReadOnlyList<GraphSnapshotEdge> edges,
        bool truncated,
        DateTimeOffset readAt) =>
        nodes.Count == 0
            ? new GraphSnapshot(GraphSnapshotState.Empty, [], [], null, readAt, false)
            : new GraphSnapshot(GraphSnapshotState.Ready, nodes, edges, null, readAt, truncated);

    public static GraphSnapshot NotConfigured(string reason) =>
        new(GraphSnapshotState.NotConfigured, [], [], reason, DateTimeOffset.UtcNow, false);

    public static GraphSnapshot Failed(string reason) =>
        new(GraphSnapshotState.Failed, [], [], reason, DateTimeOffset.UtcNow, false);

    public IReadOnlyList<string> NodeTypes => Nodes
        .Select(node => node.NodeType)
        .Where(type => !string.IsNullOrWhiteSpace(type))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(type => type, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public IReadOnlyList<string> EdgeTypes => Edges
        .Select(edge => edge.EdgeType)
        .Where(type => !string.IsNullOrWhiteSpace(type))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(type => type, StringComparer.OrdinalIgnoreCase)
        .ToArray();
}

public sealed class GraphRenderState
{
    public const string FailureTitle = "Could not show the graph";
    public string? Error { get; private set; }
    public bool IsOverlayVisible { get; private set; } = true;

    public void Complete()
    {
        if (Error is null) IsOverlayVisible = false;
    }

    public void Fail(string error)
    {
        Error = error;
        IsOverlayVisible = true;
    }
}

// The wire format between host and WebView is a serializer, not string building, so model-authored labels cross as data rather than code.
// See decision-the-graph-view-receives-data-never-markup.
public sealed record GraphLegendEntry(string Bucket, string Color, string Meaning);

public static class GraphSnapshotJson
{
    private static readonly JsonSerializerOptions _options = new() { WriteIndented = false };

    // One list for the page's colours and the side bar's checkboxes, so the two cannot disagree.
    public static IReadOnlyList<GraphLegendEntry> LegendFor(GraphSnapshot snapshot)
        => snapshot.TrailMode || snapshot.NodeOnlyMode
            ? GraphNodeAuthors.Swatches.Select(swatch => new GraphLegendEntry(swatch.Author.ToLowerInvariant(), swatch.Color, swatch.Author)).ToArray()
            : GraphAuthorPalette.Swatches.Select(swatch => new GraphLegendEntry(swatch.Bucket, swatch.Color, swatch.Meaning)).ToArray();

    // A node's walk count is its turns; a trail's is its weight, and outside trail mode its occurrences.
    private static long NodeCount(GraphSnapshotNode node) => Math.Max(1, node.Turns);
    private static long EdgeCount(GraphSnapshot snapshot, GraphSnapshotEdge edge) => Math.Max(1, snapshot.TrailMode ? edge.Weight : edge.OccurrenceCount);

    public static string Serialize(GraphSnapshot snapshot)
    {
        long mostWalkedNode = snapshot.Nodes.Count == 0 ? 1 : snapshot.Nodes.Max(NodeCount);
        long mostWalkedEdge = snapshot.Edges.Count == 0 ? 1 : snapshot.Edges.Max(edge => EdgeCount(snapshot, edge));
        var payload = new
        {
            kind = "snapshot",

            // Lower-cased so the browser compares against a literal rather than an enum spelling
            // that changes if the C# member is ever renamed.
            state = snapshot.State.ToString().ToLowerInvariant(),
            reason = snapshot.Reason,
            readAt = snapshot.ReadAt.ToString("O"),
            truncated = snapshot.Truncated,
            nodeOnlyMode = snapshot.NodeOnlyMode,
            trailMode = snapshot.TrailMode,
            relationships = snapshot.Relationships,
            selfWalks = snapshot.SelfWalks,
            nodeTypes = snapshot.NodeTypes,
            edgeTypes = snapshot.EdgeTypes,

            // The Graph tab receives author swatches as plain data; the match swatch travels in matchHighlight.
            authorLegend = LegendFor(snapshot).Select(entry => new
            {
                bucket = entry.Bucket,
                color = entry.Color,
                meaning = entry.Meaning
            }).ToArray(),

            // Each kind the graph holds with its words and its icon, once, however many nodes are of it.
            kinds = snapshot.Kinds is not { } read ? [] : GraphKinds.All.Where(kind => snapshot.Nodes.Any(node => GraphKinds.Of(node.Id, read) == kind.Name))
                .Select(kind => new { name = kind.Name, words = kind.Words, badge = kind.Badge, svg = kind.Svg }).ToArray(),

            // Where every one of them came from, the heading they stand under in the side bar.
            source = snapshot.Kinds is null ? null : new { name = GraphKinds.Source.Name, words = GraphKinds.Source.Words, svg = GraphKinds.Source.Svg },

            portraits = snapshot.Portraits ?? new Dictionary<string, string>(),

            // The match highlight travels the same road, so the page and the host share one colour.
            // Sent on every snapshot rather than with the filter, so the legend is rebuilt from the payload and nothing else.
            matchHighlight = new
            {
                color = GraphMatchHighlight.Color,
                radiusMultiple = GraphMatchHighlight.RadiusMultiple
            },

            // Attributes cross as data through PostWebMessageAsJson and are drawn with textContent, so a label containing a script tag is drawn rather than run.
            // See decision-the-graph-view-receives-data-never-markup.
            nodes = snapshot.Nodes.Select(node => new
            {
                id = node.Id,
                label = string.IsNullOrWhiteSpace(node.Label) ? node.Id : node.Label,
                saidAs = node.SaidAs,
                type = node.NodeType,
                kind = snapshot.Kinds is null ? string.Empty : GraphKinds.Of(node.Id, snapshot.Kinds),
                occurrenceCount = node.OccurrenceCount,
                turns = node.Turns,
                occurrences = node.Occurrences,
                value = snapshot.NodeOnlyMode ? GraphNodeSizing.ValueForTurns(node.Turns) : 1,
                count = NodeCount(node),
                strength = GraphStrength.Opacity(NodeCount(node), mostWalkedNode),

                // Node-only snapshots use their read-time author group; the rest keep the row-level palette.
                author = snapshot.NodeOnlyMode
                    ? GraphNodeAuthors.BucketFor(node.Provenance.Author)
                    : GraphAuthorPalette.BucketFor(node.Provenance.Author, node.Provenance.Origin),

                attributes = node.Attributes
            }),

            links = snapshot.Edges.Where(edge => snapshot.TrailMode || !snapshot.NodeOnlyMode).Select(edge => new
            {
                id = edge.Id,
                source = edge.SourceNodeId,
                target = edge.TargetNodeId,
                type = edge.EdgeType,
                occurrenceCount = snapshot.TrailMode ? edge.Weight : edge.OccurrenceCount,
                weight = snapshot.TrailMode ? edge.Weight : edge.OccurrenceCount,
                width = 0,
                count = EdgeCount(snapshot, edge),
                strength = GraphStrength.Opacity(EdgeCount(snapshot, edge), mostWalkedEdge),
                author = snapshot.NodeOnlyMode
                    ? GraphNodeAuthors.BucketFor(edge.Provenance.Author)
                    : GraphAuthorPalette.BucketFor(edge.Provenance.Author, edge.Provenance.Origin)
            })
        };

        return JsonSerializer.Serialize(payload, _options);
    }
}
