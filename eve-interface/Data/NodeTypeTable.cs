using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// The types a node can be, each a row of NodeTypes a person can add to, rename or retire. These are the rows a deploy gives a table that lacks them;
// who reads them goes by KnownNodeTypes. decision-bronze-nodes-stand-beside-the-dictionaries-rows
public static class NodeTypeTable
{
    // SameWordSameThing is whether one common word is the same thing each time, so Gold joins it with no model asked; false only leaves two apart.
    public sealed record NodeType(string TypeId, string Name, string Means, bool SameWordSameThing, IReadOnlyList<string> OfferedTo)
    {
        // No longer offered; a node that has it keeps it.
        public bool Retired { get; init; }
    }

    // Each type's newest row, in the order the prompts name them.
    public static string Query { get; } = $"{EveTables.NodeTypes} | summarize arg_max(SavedAt, *) by TypeId | order by Position asc, TypeId asc";

    public static IReadOnlyList<NodeType> Read(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new NodeType(row.Text("TypeId") ?? string.Empty, (row.Text("Name") ?? string.Empty).Trim(), (row.Text("Means") ?? string.Empty).Trim(), row.Bool("SameWordSameThing") ?? false, row.Strings("OfferedTo")) { Retired = row.Bool("Retired") ?? false })
            .Where(type => type.TypeId.Length > 0 && type.Name.Length > 0).ToList();

    private static readonly DateTimeOffset Written = new(2027, 1, 1, 15, 0, 0, TimeSpan.Zero);

    // Bronze is not offered amount, which its prompt calls a detail; other is offered to nobody, and is what a thing of no known type is kept as.
    public static IReadOnlyList<NodeType> First { get; } =
    [
        Both("person"), Both("animal"), Both("place"), Both("organization"),
        Both("object", "a program, a machine, a book, a show or a bill", sameWordSameThing: true),
        Both("event"), Both("idea", sameWordSameThing: true),
        new("amount", "amount", string.Empty, true, [NodeTiers.SilverNodeTier]),
        new(NodeMaking.OtherType, NodeMaking.OtherType, string.Empty, false, []),
    ];

    // Each type the table does not have; one it has is never written over. Column order is the table's, because .set-or-append matches by position.
    public static string SeedCommand { get; } = $".set-or-append {EveTables.NodeTypes} <|\n"
        + "datatable(TypeId: string, Name: string, Means: string, SameWordSameThing: bool, OfferedTo: dynamic, Position: int, Retired: bool, SavedAt: datetime, SavedBy: string, Because: string)\n[\n"
        + string.Join(",\n", First.Select((type, at) => "    " + string.Join(", ", KustoText.Quote(type.TypeId), KustoText.Quote(type.Name), KustoText.Quote(type.Means), type.SameWordSameThing ? "true" : "false",
            $"dynamic([{string.Join(", ", type.OfferedTo.Select(KustoText.Quote))}])", KustoText.Int(at + 1), "false", KustoText.Time(Written), KustoText.Quote(PromptTable.Deploy), KustoText.Quote("The types eve was built with"))))
        + $"\n]\n| where TypeId !in (({EveTables.NodeTypes} | distinct TypeId))";

    private static NodeType Both(string name, string means = "", bool sameWordSameThing = false) => new(name, name, means, sameWordSameThing, [NodeTiers.BronzeNodeTier, NodeTiers.SilverNodeTier]);
}
