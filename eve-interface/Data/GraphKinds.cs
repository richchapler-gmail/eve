using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// One kind of thing a node can be: how a line says it, "a place", the word on its badge, the tint behind its icon and its shapes, on a 48 square.
public sealed record GraphKind(string Name, string Words, string Badge, string Tint, string Shapes)
{
    public string Svg => $"<svg xmlns='http://www.w3.org/2000/svg' width='128' height='128' viewBox='0 0 48 48'><circle cx='24' cy='24' r='23' fill='{Tint}'/>{Shapes}</svg>";
}

// What each node on the graph is: its icon says where eve got it, a conversation for every node so far but the person's and her own, and its badge
// says what it is. One set, on the node and in the side bar alike; each drawing is original. decision-each-node-shows-what-it-is
public static class GraphKinds
{
    public const string You = "You";
    public const string Eve = "eve";
    public const string Noun = "Noun";
    public const string Location = "Location";
    public const string Name = "Name";

    // Where eve got a node, the heading its kinds stand under in the side bar.
    public const string Conversation = "Conversation";

    // The node eve is said by, as Nodes keeps it, lowercased.
    private const string EveNode = "eve";

    private const string ConversationTint = "#d9f3f5";
    private const string ConversationShapes = "<path d='M20 27h16q4 0 4 4v4q0 4-4 4v4l-5-4H20q-4 0-4-4v-4q0-4 4-4z' fill='#f7b32b'/><path d='M12 9h17q5 0 5 5v7q0 5-5 5H19l-7 6v-6q-5 0-5-5v-7q0-5 5-5z' fill='#2a9d8f'/><g fill='#fff'><circle cx='14' cy='17.500' r='2'/><circle cx='20.500' cy='17.500' r='2'/><circle cx='27' cy='17.500' r='2'/></g>";

    public static readonly GraphKind Source = new(Conversation, "from your conversations", string.Empty, ConversationTint, ConversationShapes);

    public static readonly IReadOnlyList<GraphKind> All =
    [
        new(You, "you", "name", "#ffe9c7",
            "<circle cx='24' cy='18' r='8' fill='#c77f3a'/><path d='M9 39q2-12 15-12t15 12q-6 6-15 6t-15-6z' fill='#2f6fb5'/>"),
        new(Eve, "me, eve", "name", "#ffffff",
            $"<image href='{EveIcon.Picture}' x='9' y='9' width='30' height='30'/>"),
        new(Noun, "something you talked about", "noun", ConversationTint, ConversationShapes),
        new(Location, "a location", "location", ConversationTint, ConversationShapes),
        new(Name, "a name", "name", ConversationTint, ConversationShapes),
    ];

    // Each of the person's nodes with its kind: a place, as their own turns named one, a word no lexicon knows, or a word they talked about.
    // Places are read as each turn said them, since "turkey" on a plate is not the country.
    public static string Query(string userId)
        => string.Join("\n",
            GraphUserScope.TurnsLet([userId], EveTables.Transcripts) + $"let Drawn = materialize({EveTables.Nodes} {GraphUserScope.SpokenByUser} {GraphUserScope.Where([userId])} | distinct Id = NodeId);",
            $"let Said = {TranscriptEntities.Table} | where Kind == {KustoText.Quote(TranscriptEntities.LocationKind)} {GraphUserScope.SpokenByUser} {GraphUserScope.Where([userId])} | distinct Name = Entity;",
            $"let Places = materialize({GeoNamesLocations.LookupFunction}(Said) | distinct Id = tolower(Location));",
            $"let Known = {EveTables.Lexicon} | where Word in~ (Drawn) | distinct Id = tolower(Word);",
            $"union (Places | extend Kind = {KustoText.Quote(Location)}),",
            $"    (Drawn | join kind=leftanti Places on Id | extend Kind = iff(Id matches regex \"^[a-z]+$\" and Id !in (Known), {KustoText.Quote(Name)}, {KustoText.Quote(Noun)}))");

    public static IReadOnlyDictionary<string, string> Read(IEnumerable<KustoRow> rows)
        => (rows ?? []).Select(row => (Id: row.Text("Id") ?? string.Empty, Kind: row.Text("Kind") ?? string.Empty)).Where(row => row.Id.Length > 0)
            .GroupBy(row => row.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First().Kind, StringComparer.OrdinalIgnoreCase);

    // The person asking as well: the node of their own name whole, or failing that of its first word, and none where nothing they said made one.
    // The word "user" is only ever a word.
    public static IReadOnlyDictionary<string, string>? WithPerson(IReadOnlyDictionary<string, string>? read, string? personName)
    {
        string name = (personName ?? string.Empty).Trim().ToLowerInvariant();
        if (read is null || name.Length == 0)
            return read;
        string first = name.Split(' ', 2)[0];
        string? node = read.ContainsKey(name) ? name : read.ContainsKey(first) && first != EveNode ? first : null;
        return node is null ? read : new Dictionary<string, string>(read, StringComparer.OrdinalIgnoreCase) { [node] = You };
    }

    public static string Of(string nodeId, IReadOnlyDictionary<string, string> read)
        => string.Equals(nodeId, EveNode, StringComparison.OrdinalIgnoreCase) ? Eve : read.TryGetValue(nodeId, out string? kind) ? kind : Noun;
}
