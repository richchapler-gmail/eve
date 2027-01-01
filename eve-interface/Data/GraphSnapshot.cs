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

    // The tier the node stands in, which is the metal it is drawn in; empty for what a photo made, and where tiers were not read.
    public string Tier { get; init; } = string.Empty;

    // The kind of a node a photo made, which is known whatever the other nodes' kinds could be read as; empty for every other.
    public string Kind { get; init; } = string.Empty;

    // More words a search finds it by, such as a photo's.
    public string SearchText { get; init; } = string.Empty;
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

    // The photos drawn and how many are held, which differ only past the most the graph draws.
    public int PhotosDrawn { get; init; }
    public long PhotosHeld { get; init; }

    // The picture chosen for a node, by its id, as the page draws it.
    public IReadOnlyDictionary<string, string>? Portraits { get; init; }

    // Each node's kind where it was read, by its id; null draws no icon, so a kind that could not be read is never shown as a guess.
    public IReadOnlyDictionary<string, string>? Kinds { get; init; }

    // What each node is, where a Silver or Gold node has a type; one left out wears its kind's word.
    public NodeTypeBadges Types { get; init; } = NodeTypeBadges.None;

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
        string KindOf(GraphSnapshotNode node) => node.Kind.Length > 0 ? node.Kind : snapshot.Kinds is { } read ? GraphKinds.Of(node.Id, read) : string.Empty;
        // The person's own node and what a photo made keep their own word.
        string BadgeOf(GraphSnapshotNode node) => node.Tier.Length > 0 && KindOf(node) != GraphKinds.You ? snapshot.Types.Of(node.Tier, node.Id) : string.Empty;
        var drawnKinds = snapshot.Nodes.Select(KindOf).ToHashSet(StringComparer.Ordinal);
        var kinds = GraphKinds.All.Where(kind => drawnKinds.Contains(kind.Name)).ToArray();
        var metals = TierMetals.All.Where(metal => snapshot.Nodes.Any(node => node.Tier == metal.Tier)).ToArray();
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
            // A conversation's node is one many turns can say, so its hover counts them; a photo's is not.
            // Each also in every metal drawn, by its tier.
            kinds = kinds.Select(kind => new { name = kind.Name, words = kind.Words, badge = kind.Badge, svg = kind.Svg, onMetal = kind.OnMetal, counted = kind.Source == GraphKinds.Conversation,
                metals = metals.ToDictionary(metal => metal.Tier, kind.SvgOn) }).ToArray(),
            metals = metals.Select(metal => new { tier = metal.Tier, color = metal.Colour, light = metal.Light, dark = metal.Dark }).ToArray(),

            // Where they came from, the headings they stand under in the side bar, each with its kinds, and under conversations every tier in its
            // metal, one that holds nothing yet too, where tiers were read.
            sources = GraphKinds.Sources.Where(source => kinds.Any(kind => kind.Source == source.Name))
                .Select(source => new { name = source.Name, words = source.Words, svg = source.Svg, kinds = kinds.Where(kind => kind.Source == source.Name).Select(kind => kind.Name).ToArray(),
                    tiers = (source.OnMetal && metals.Length > 0 ? TierMetals.All : []).Select(metal => new { name = metal.Tier, svg = source.SvgOn(metal) }).ToArray() }).ToArray(),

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
                kind = KindOf(node),
                badge = BadgeOf(node),
                tier = node.Tier,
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
                count = EdgeCount(snapshot, edge),
                author = snapshot.NodeOnlyMode
                    ? GraphNodeAuthors.BucketFor(edge.Provenance.Author)
                    : GraphAuthorPalette.BucketFor(edge.Provenance.Author, edge.Provenance.Origin)
            })
        };

        return JsonSerializer.Serialize(payload, _options);
    }
}
