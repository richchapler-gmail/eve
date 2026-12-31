using System;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What the web interface's Graph tab draws, the desktop's drawn graph through the same readers: the snapshot its renderer reads, the nodes a
// search reaches within its hops, the line saying what the search found, and a node's or an edge's detail when one is pressed.
public static class GraphDrawing
{
    public const string GetDrawingFunctionName = "get_graph_drawing";
    public const string GetSelectionFunctionName = "get_graph_selection";

    public static int Hops(JsonObject body) => body["hops"] is JsonValue value && value.TryGetValue(out int hops) ? Math.Max(1, hops) : GraphKeywordFilter.DefaultMaxHops;

    public static string Text(JsonObject body, string name)
        => body[name] is JsonValue value && value.TryGetValue(out string? text) ? text?.Trim() ?? string.Empty : string.Empty;

    // The snapshot as the renderer receives it, the status line over the graph, and the filter the side bar's search makes of it.
    public static JsonObject Answer(GraphSnapshot snapshot, string search, int hops)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var reach = GraphKeywordFilter.Reach(snapshot, search, hops);
        return new JsonObject
        {
            ["snapshot"] = JsonNode.Parse(GraphSnapshotJson.Serialize(snapshot)),
            ["status"] = Status(snapshot),
            ["overlay"] = Overlay(snapshot),
            ["nodeTypes"] = new JsonArray(snapshot.NodeTypes.Select(type => (JsonNode?)type).ToArray()),
            ["edgeTypes"] = new JsonArray(snapshot.EdgeTypes.Select(type => (JsonNode?)type).ToArray()),
            ["filter"] = new JsonObject
            {
                ["kind"] = "filter",
                ["nodeIds"] = reach is null ? null : new JsonArray(reach.Reached.Select(id => (JsonNode?)id).ToArray()),
                ["matchedIds"] = reach is null ? null : new JsonArray(reach.Matched.Select(id => (JsonNode?)id).ToArray()),
                ["hiddenAuthors"] = new JsonArray(),
                ["authorStrength"] = new JsonObject()
            },
            ["searchLine"] = SearchLine(reach, search, hops)
        };
    }

    // Photos left off are said, so a graph that draws the newest is never read as all there are.
    private static string Status(GraphSnapshot snapshot)
    {
        string status = GraphTrailStatus.Format(snapshot.Nodes.Count, snapshot.Relationships, snapshot.SelfWalks, snapshot.ReadAt);
        return snapshot.PhotosHeld > snapshot.PhotosDrawn
            ? string.Create(CultureInfo.InvariantCulture, $"{status} | Photos: newest {snapshot.PhotosDrawn:N0} of {snapshot.PhotosHeld:N0}")
            : status;
    }

    // Over the graph only when there is nothing to draw, said as an answer when the graph is empty and as a fault when the read failed.
    private static JsonObject? Overlay(GraphSnapshot snapshot) => snapshot.State switch
    {
        GraphSnapshotState.Empty => new JsonObject { ["title"] = "Nothing remembered yet", ["detail"] = "The nodes view was read and it holds no names. Have a conversation in a chat with eve's tools; the KQL extractor writes its nouns." },
        GraphSnapshotState.Failed => new JsonObject { ["title"] = "Could not read the graph", ["detail"] = snapshot.Reason ?? "The graph query did not complete." },
        GraphSnapshotState.NotConfigured => new JsonObject { ["title"] = "No graph store", ["detail"] = snapshot.Reason ?? "Data Explorer is not configured." },
        _ => null
    };

    // The line under the search, so an empty box, a match on everything and a match on nothing never look alike; the speaker rule is said only
    // when the walk met the speaker.
    public static string SearchLine(GraphKeywordFilter.GraphKeywordReach? reach, string search, int hops)
    {
        if (reach is null)
            return string.Empty;
        string keyword = search.Trim();
        bool metSpeaker = reach.Reached.Any(id => string.Equals(id, GraphSpeaker.CanonicalKey, StringComparison.OrdinalIgnoreCase))
            && !reach.Matched.Any(id => string.Equals(id, GraphSpeaker.CanonicalKey, StringComparison.OrdinalIgnoreCase));
        return reach.Reached.Count == 0
            ? $"Nothing in this graph is named “{keyword}”."
            : string.Create(CultureInfo.InvariantCulture, $"{reach.Matched.Count:N0} match{(reach.Matched.Count == 1 ? "" : "es")}, {reach.Reached.Count:N0} nodes within {hops} hop{(hops == 1 ? "" : "s")} of “{keyword}”.")
              + (metSpeaker ? " The walk stops at “user” rather than crossing it." : string.Empty);
    }

    public static JsonObject Detail(GraphNodeDetail detail)
        => new()
        {
            ["title"] = detail.Title,
            ["rows"] = new JsonArray(detail.Rows.Where(row => row.Label is null || !string.IsNullOrWhiteSpace(row.Text))
                .Select(row => (JsonNode?)new JsonObject { ["label"] = row.Label, ["text"] = row.Text }).ToArray())
        };

    public static string Time(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
}
