using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// What each of a person's Silver and Gold nodes is, for the badge it wears wherever a node is drawn. decision-each-node-shows-what-it-is
public sealed class NodeTypeBadges
{
    private readonly IReadOnlyDictionary<(string Tier, string Node), string> _types;
    private readonly KnownNodeTypes _known;

    private NodeTypeBadges(IReadOnlyDictionary<(string Tier, string Node), string> types, KnownNodeTypes known) => (_types, _known) = (types, known);

    public static NodeTypeBadges None { get; } = new(new Dictionary<(string, string), string>(), KnownNodeTypes.BuiltWith);

    // The person's standing nodes, a row for each word, tier and type. InGold is true of a Silver node a Gold one is drawn in place of.
    public static string Query(string userId)
        => $"let Golds = materialize({Standing(EveTables.GoldNodes, "GoldNodeId", userId, ", SilverNodeIds")});\n"
            + "let Taken = Golds | mv-expand SilverNodeId = SilverNodeIds to typeof(string) | distinct SilverNodeId;\n"
            + $"union (Golds | project Tier = {KustoText.Quote(ChunkTiers.Gold)}, Words, Type, Made, InGold = false),\n"
            + $"    ({Standing(EveTables.SilverNodes, "SilverNodeId", userId)} | project Tier = {KustoText.Quote(ChunkTiers.Silver)}, Words, Type, Made, InGold = SilverNodeId in (Taken))\n"
            + "| summarize Nodes = count(), Newest = max(Made) by Tier, Words, Type, InGold";

    private static string Standing(string table, string id, string userId, string more = "")
        => $"{table} | where UserId == {KustoText.Quote(userId)} | summarize arg_max(Made, IsCurrent, Words, Type{more}) by {id} | where IsCurrent";

    // Nodes drawn together as one word wear the type most of them have, the newest on a tie; joined is each plural and the singular it is drawn under.
    // One eve could not type says nothing, and a Silver node in a Gold one is asked only where no other goes by the word.
    public static NodeTypeBadges Read(IEnumerable<KustoRow> rows, KnownNodeTypes known, IReadOnlyDictionary<string, string>? joined = null)
    {
        var types = rows.Select(row => (Tier: row.Text("Tier") ?? string.Empty, Node: Under(row.Text("Words") ?? string.Empty, joined), Type: row.Text("Type") ?? string.Empty,
                InGold: row.Flag("InGold"), Nodes: row.Int("Nodes"), Newest: row.Time("Newest")))
            .Where(row => row.Node.Length > 0 && row.Type.Length > 0 && row.Type != NodeMaking.OtherType)
            .GroupBy(row => (row.Tier, row.Node))
            .ToDictionary(word => word.Key, word => (word.Any(row => !row.InGold) ? word.Where(row => !row.InGold) : word).GroupBy(row => row.Type, StringComparer.Ordinal)
                .OrderByDescending(type => type.Sum(row => row.Nodes)).ThenByDescending(type => type.Max(row => row.Newest)).First().Key);
        return new(types, known);
    }

    private static string Under(string word, IReadOnlyDictionary<string, string>? joined)
    {
        string node = word.ToLowerInvariant();
        return joined?.GetValueOrDefault(node, node) ?? node;
    }

    // Empty for a Bronze node, which has no type, and for one nobody could type: it wears what it wore.
    public string Of(string tier, string node) => _types.TryGetValue((tier, node.ToLowerInvariant()), out string? type) ? _known.NameOf(type) : string.Empty;

    // The name of a type as a badge says it, for a node whose own type is at hand.
    public string Named(string typeId) => typeId.Length == 0 || typeId == NodeMaking.OtherType ? string.Empty : _known.NameOf(typeId);
}
