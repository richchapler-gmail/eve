using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// The types a node can be as they stand now, read from NodeTypes and handed to whoever makes, joins or shows a node. A node keeps its type's id, and the name is looked up when
// it is shown or asked about. decision-bronze-nodes-stand-beside-the-dictionaries-rows
public sealed class KnownNodeTypes
{
    private readonly IReadOnlyList<NodeTypeTable.NodeType> _all;

    public KnownNodeTypes(IReadOnlyList<NodeTypeTable.NodeType> all)
    {
        // A reply's type that eve doesn't know is kept as other, so other stands whatever the rows say.
        var other = all.FirstOrDefault(type => type.TypeId == NodeMaking.OtherType) ?? NodeTypeTable.First.Single(type => type.TypeId == NodeMaking.OtherType);
        _all = [.. all.Where(type => type.TypeId != NodeMaking.OtherType), other with { Retired = false }];
    }

    // The types eve was built with, which stand where the rows can't be read.
    public static KnownNodeTypes BuiltWith { get; } = new(NodeTypeTable.First);

    private NodeTypeTable.NodeType Other => _all[^1];

    private IReadOnlyList<NodeTypeTable.NodeType> Offered(string tier) => _all.Where(type => !type.Retired && type.OfferedTo.Contains(tier, StringComparer.Ordinal)).ToList();

    // Silver may say other, since it must type every word it is given; Bronze leaves out what is no thing.
    private IReadOnlyList<NodeTypeTable.NodeType> SaidBy(string tier) => tier == NodeTiers.SilverNodeTier ? [.. Offered(tier), Other] : Offered(tier);

    // The id of the type a reply names, other when the prompt was not offered it.
    public string IdOf(string given, string tier) => Offered(tier).FirstOrDefault(type => string.Equals(type.Name, given.Trim(), StringComparison.OrdinalIgnoreCase))?.TypeId ?? NodeMaking.OtherType;

    // What a node's type is called now, a retired one's too.
    public string NameOf(string typeId) => _all.FirstOrDefault(type => type.TypeId == typeId)?.Name ?? typeId;

    // The types that are not one of many of their kind, so the same common word is the same thing each time. Whether two kids or two meetings are one is Join Names' to say.
    public bool IsKindOfThing(string typeId) => _all.Any(type => type.SameWordSameThing && type.TypeId == typeId);

    // Those whose common words may be joined with no model asked: a kind of thing, and a word whose type eve could not tell, where another node of it shows what it is.
    public IReadOnlyList<string> Common => [.. _all.Where(type => type.SameWordSameThing).Select(type => type.TypeId), NodeMaking.OtherType];

    // A prompt that names types, with the types as they stand told beneath its words, unless its words hold that very list already.
    public ModelPrompt Told(ModelPrompt prompt)
    {
        if (prompt.TypesFor.Length == 0)
            return prompt;
        var types = SaidBy(prompt.TypesFor);
        string names = string.Join(", ", types.Select(type => type.Name));
        string lines = Regex.IsMatch(prompt.Words, $@"(?<!\w|, ?){Regex.Escape(names)}(?!\w|, ?\w| and | or )", RegexOptions.CultureInvariant) ? string.Empty
            : $"TYPES\nThese are all the types there are, in place of any other list of them: {names}." + string.Concat(types.Where(type => type.Means.Length > 0).Select(type => $"\n- {type.Name}: {type.Means}"));
        return prompt with
        {
            Adds = string.Join("\n\n", new[] { lines, prompt.Adds }.Where(part => part.Length > 0)),
            BeforeSaving = prompt.BeforeSaving.Length > 0 ? prompt.BeforeSaving : $"Eve knows these types: {names}. A thing given any other is kept as {Other.Name}.",
        };
    }
}
