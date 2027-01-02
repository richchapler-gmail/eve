using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// Tin Node: what the prompt that names the things in somebody's words is handed beside them, and how its reply is read. enrich_prompt asks it alone, with nothing beside the words, while it is in use, and a try asks it every way.
public static class TinNaming
{
    // try_recall's field for a try of it: each way of helping it, side by side, in place of what recall brings back.
    public const string ThingsField = "things";

    // What its calls for a turn are called in Costs, apart from a try's.
    public const string Caller = "name-prompt-things";

    // More of a person's own nodes than this is a list to read and no longer a help.
    public const int MostOffered = 40;

    // A node's other names past this many are mostly one word's forms.
    public const int MostNames = 5;

    // Names alone need little room, and a reply that runs on is a wait.
    public const int MaxTokens = 400;

    // A longer line is a model talking, and not a name.
    public const int MostCharacters = 60;

    // A node already on the person's graph, by the number it is offered under.
    public sealed record Offered(int Number, string Node, string Tier, string Type, IReadOnlyList<string> Names);

    // One thing a reply named, with the node it picked where it gave a number.
    public sealed record Named(string Name, Offered? Picked);

    // One way to find the things: whether the prompt is asked, what it is shown, and whether the dictionaries' words are put beside its own by code.
    public sealed record Way(string Name, bool Asked, bool Words, bool Nodes, bool Joined = false);

    public static IReadOnlyList<Way> Ways { get; } =
    [
        new("Dictionaries", Asked: false, Words: true, Nodes: false),
        new("Tin Node Alone", Asked: true, Words: false, Nodes: false),
        new("Tin Node, Dictionaries Joined After", Asked: false, Words: true, Nodes: false, Joined: true),
        new("Tin Node Shown Dictionaries", Asked: true, Words: true, Nodes: false),
        new("Tin Node Shown Their Nodes", Asked: true, Words: false, Nodes: true),
        new("Tin Node Shown Both", Asked: true, Words: true, Nodes: true),
    ];

    // A turn's kept line that says why the dictionaries' words were used in place of its own.
    public const string StoodLabel = "the dictionaries' words stood";

    // What it did on one turn: the names its memories were found by, or why the dictionaries' words were used.
    public sealed record OnTurn(IReadOnlyList<string> Names, string Why);

    // Read from the text enrich_prompt keeps, which times it on every turn it was asked; null on one where it was off.
    public static OnTurn? Read(string? kept)
    {
        var lines = (kept ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()).ToList();
        string Value(string label) => lines.LastOrDefault(line => line.StartsWith($"• {label}: ", StringComparison.Ordinal)) is { } line ? line[(label.Length + 4)..].Trim() : string.Empty;
        if (!Regex.IsMatch(Value(BoxTimes.NameThingsStep), @"^\d+ ms \(", RegexOptions.CultureInvariant))
            return null;
        return Value(StoodLabel) is { Length: > 0 } why ? new([], why)
            : new([.. new[] { "nouns", "locations" }.SelectMany(label => Value(label).Split(" | ", StringSplitOptions.RemoveEmptyEntries)).Select(name => name.Split(" → ")[0].Trim()).Distinct(StringComparer.Ordinal)], string.Empty);
    }

    private const string MaybesHeading = "Maybes:";
    private const string OfferedHeading = "Talked about before:";

    // Said beneath the prompt's own words, for what it is handed this time alone.
    public static string Guidance(bool words, bool nodes)
        => string.Join("\n\n", new[]
        {
            words ? $"The list under \"{MaybesHeading.TrimEnd(':')}\" is every word of theirs that a dictionary calls a thing or a place, whatever it means here. Use it to check that you missed nothing. The sentence decides and not the list: leave out a word that names nothing in it, and give two words that are one name as one." : string.Empty,
            nodes ? $"The list under \"{OfferedHeading.TrimEnd(':')}\" is things they named in earlier conversations, each with its number and its other names. Where they mean one of those now, give its number, such as #7, on the line in place of the name. Most of the list has nothing to do with what they said, so give a number only for a thing they name or plainly point at now, never for one that is only alike or near. Whatever is not on the list you name as before." : string.Empty,
        }.Where(part => part.Length > 0));

    public static ModelPrompt Told(ModelPrompt prompt, bool words, bool nodes)
        => Guidance(words, nodes) is { Length: > 0 } guidance ? prompt with { Adds = prompt.Adds.Length == 0 ? guidance : $"{prompt.Adds}\n\n{guidance}" } : prompt;

    // What the prompt is asked about: the lists first, so the words themselves are the last thing read. Nobody is named, since it then named them as things said.
    public static string Given(string said, IReadOnlyList<string> words, IReadOnlyList<Offered> nodes)
        => string.Concat(
            nodes.Count == 0 ? string.Empty : $"{OfferedHeading}\n{string.Join("\n", nodes.Select(Line))}\n\n",
            words.Count == 0 ? string.Empty : $"{MaybesHeading} {string.Join(", ", words)}\n\n",
            $"Said now: \"{said}\"");

    private static string Line(Offered node)
        => $"#{node.Number.ToString(CultureInfo.InvariantCulture)} {node.Node}{(node.Names.Count == 0 ? string.Empty : $" (also {string.Join(", ", node.Names)})")}{(node.Type.Length == 0 ? string.Empty : $", {node.Type}")}";

    // A reply's names, each once in the order given. A number is a node only where one was offered by it, so a thing called 401 stays a thing.
    public static IReadOnlyList<Named> Read(string reply, IReadOnlyList<Offered> offered)
    {
        var named = new List<Named>();
        foreach (string line in reply.Split('\n').Select(line => line.Trim().TrimStart('-', '*').Trim().Trim('"').TrimEnd('.').Trim()).Where(line => line.Length is > 0 and <= MostCharacters && !string.Equals(line, TurnSummary.NoFacts, StringComparison.OrdinalIgnoreCase)))
        {
            var number = Regex.Match(line, @"^#(\d{1,4})\b", RegexOptions.CultureInvariant);
            var picked = number.Success ? offered.FirstOrDefault(node => node.Number == int.Parse(number.Groups[1].Value, CultureInfo.InvariantCulture)) : null;
            // A number nothing was offered by names nothing.
            if (number.Success && picked is null)
                continue;
            string name = picked?.Node ?? line;
            if (!named.Any(each => string.Equals(each.Name, name, StringComparison.OrdinalIgnoreCase)))
                named.Add(new(name, picked));
        }
        return named;
    }

    // The dictionaries' words put beside what was named, but for one that is part of a name already there.
    public static IReadOnlyList<Named> Joined(IReadOnlyList<Named> named, IReadOnlyList<string> words)
        => [.. named, .. words.Where(word => !named.Any(each => Regex.IsMatch(each.Name, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(word)}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)))
            .Select(word => new Named(word, null))];

    // The person's Gold and Silver nodes nearest the whole prompt, each by the closest of the names it goes by. No name is looked up by its letters.
    public static string NearestQuery(string userId, string promptVector)
        => string.Join("\n",
            $"let PromptVector = dynamic({promptVector});",
            $"let Golds = materialize({Standing(EveTables.GoldNodes, "GoldNodeId", userId, "Names, SilverNodeIds")});",
            "let Taken = Golds | mv-expand SilverNodeId = SilverNodeIds to typeof(string) | distinct SilverNodeId;",
            "let Called = materialize(union (Golds | project Tier = 0, Words, Type, Made, Names),",
            $"  ({Standing(EveTables.SilverNodes, "SilverNodeId", userId, "Forms")} and SilverNodeId !in (Taken) | project Tier = 1, Words, Type, Made, Names = Forms)",
            // A name's vector stands under it as it was said or in lowercase, by who named it first.
            "| mv-expand Name = array_concat(pack_array(Words), Names) to typeof(string) | mv-expand Entity = pack_array(Name, tolower(Name)) to typeof(string));",
            $"let Near = {EveTables.EntityVectors} | where Entity in ((Called | distinct Entity)) | project Entity, Score = coalesce(series_cosine_similarity(Embedding, PromptVector), 0.0) | summarize Score = max(Score) by Entity;",
            "Called | lookup kind=inner Near on Entity",
            $"| summarize Score = max(Score), Tier = min(Tier), arg_max(Made, Words, Type), Names = make_set_if(Name, tolower(Name) != tolower(Words), {MostNames.ToString(CultureInfo.InvariantCulture)}) by Node = tolower(Words)",
            $"| order by Score desc, Node asc | take {MostOffered.ToString(CultureInfo.InvariantCulture)} | project Words, Tier, Type, Names, Score");

    private static string Standing(string table, string id, string userId, string more)
        => $"{table} | where UserId == {KustoText.Quote(userId)} | summarize arg_max(Made, IsCurrent, Words, Type, {more}) by {id} | where IsCurrent";

    public static IReadOnlyList<Offered> ReadNearest(IReadOnlyList<KustoRow> rows, KnownNodeTypes types)
        => rows.Where(row => row.Text("Words") is { Length: > 0 }).Select((row, at) => new Offered(at + 1, row.Text("Words")!, row.Int("Tier") == 0 ? ChunkTiers.Gold : ChunkTiers.Silver,
            row.Text("Type") is { Length: > 0 } type && type != NodeMaking.OtherType ? types.NameOf(type) : string.Empty, row.Strings("Names"))).ToList();
}
