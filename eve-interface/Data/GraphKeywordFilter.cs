using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// A keyword shows a neighbourhood of a stated radius, one hop by default, because the graph has a hub and an unbounded walk returns nearly all of it.
// The speaker is reached but never expanded through: decision-graph-traversal-reaches-the-speaker-but-never-expands-through-it.
public static class GraphKeywordFilter
{
    // Every node id within maxHops of a node whose text matches the keyword, following edges in both directions; the matched nodes are hop 0.
    // Null for an empty keyword means no filter and stays distinct from the empty set; maxHops below 1 becomes 1, with no upper clamp.
    public const int DefaultMaxHops = 1;

    // The seeds and the reach, kept apart, because the view draws a match large and red and needs to know which nodes the keyword named.
    public sealed record GraphKeywordReach(
        IReadOnlyCollection<string> Matched,
        IReadOnlyCollection<string> Reached);

    // The set of ids within maxHops, without saying which of them the keyword named. Kept because
    // most callers and most guards only ever ask the membership question.
    public static IReadOnlyCollection<string>? ReachableFrom(
        GraphSnapshot? snapshot,
        string? keyword,
        int maxHops = DefaultMaxHops,
        bool expandThroughSpeaker = false)
        => Reach(snapshot, keyword, maxHops, expandThroughSpeaker)?.Reached;

    public static GraphKeywordReach? Reach(
        GraphSnapshot? snapshot,
        string? keyword,
        int maxHops = DefaultMaxHops,
        bool expandThroughSpeaker = false)
    {
        if (snapshot is null)
            return null;

        if (Read(keyword) is not { } names)
            return null;

        var seeds = snapshot.Nodes.Where(names).Select(node => node.Id).ToList();

        if (seeds.Count == 0)
            return new GraphKeywordReach(Array.Empty<string>(), Array.Empty<string>());

        // Adjacency, built once per call because the snapshot is replaced wholesale on every read and a cache would draw a stale graph.
        var adjacency = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var edge in snapshot.Edges)
        {
            if (string.IsNullOrEmpty(edge.SourceNodeId) || string.IsNullOrEmpty(edge.TargetNodeId))
                continue;

            Link(adjacency, edge.SourceNodeId, edge.TargetNodeId);
            Link(adjacency, edge.TargetNodeId, edge.SourceNodeId);
        }

        // Breadth-first, a whole level at a time, so the count means hops rather than queue pops; iterative because maxHops has no upper clamp.
        var reached = new HashSet<string>(seeds, StringComparer.Ordinal);
        var frontier = new List<string>(seeds);
        int hops = Math.Max(1, maxHops);

        // The speaker is matched on the key as well as the id, because a Nodes row's id can be a hash while its NormalizedKey is `user`.
        var speakers = new HashSet<string>(StringComparer.Ordinal);

        if (!expandThroughSpeaker)
        {
            foreach (var node in snapshot.Nodes)
            {
                if (string.Equals(node.NormalizedKey, GraphSpeaker.CanonicalKey, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(node.Id, GraphSpeaker.CanonicalKey, StringComparison.OrdinalIgnoreCase))
                {
                    speakers.Add(node.Id);
                }
            }

            // A seed expands normally even when it is the speaker, since typing user asks for the speaker's neighbourhood.
            speakers.ExceptWith(seeds);
        }

        for (int hop = 1; hop <= hops && frontier.Count > 0; hop++)
        {
            var next = new List<string>();

            foreach (string current in frontier)
            {
                // Reached, not expanded through: the speaker is already in `reached`, so it is still drawn and only the walk out of it stops.
                if (speakers.Contains(current))
                    continue;

                if (!adjacency.TryGetValue(current, out var neighbours))
                    continue;

                foreach (string neighbour in neighbours)
                {
                    // The visited set keeps a cycle from putting a node in a later frontier at a worse distance than it was first found at.
                    if (reached.Add(neighbour))
                        next.Add(neighbour);
                }
            }

            frontier = next;
        }

        return new GraphKeywordReach(seeds, reached);
    }

    private static void Link(Dictionary<string, List<string>> adjacency, string from, string to)
    {
        if (!adjacency.TryGetValue(from, out var list))
        {
            list = [];
            adjacency[from] = list;
        }

        list.Add(to);
    }

    // What a search asks of a node, null when it asks nothing. A search's marks are read here and nowhere else, so another mark is another line:
    // +word is a node named that word, or made from it, and nothing that only holds it; no mark is any text of the node that holds the words.
    private static Func<GraphSnapshotNode, bool>? Read(string? keyword)
    {
        string said = (keyword ?? string.Empty).Trim();
        bool exact = said.StartsWith('+');
        string words = exact ? said[1..].Trim() : said;

        if (words.Length == 0)
            return null;

        return exact
            ? node => node.SaidAs.Prepend(node.NormalizedKey).Prepend(node.Label).Any(name => string.Equals(name, words, StringComparison.OrdinalIgnoreCase))
            : node => node.SaidAs.Concat([node.Label, node.NormalizedKey, node.NodeType, node.SearchText]).Any(text => !string.IsNullOrEmpty(text) && text.Contains(words, StringComparison.OrdinalIgnoreCase));
    }
}
