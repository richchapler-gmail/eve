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
// says what it is. One set, on the node and in the side bar alike. decision-each-node-shows-what-it-is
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

    // The plain one-colour icons the lists of work wear, from the same set, on one quiet ground: decision-each-change-says-what-it-is-about
    private const string Ground = "#e8eef6";
    private const string ConversationShapes = "<g fill='#23446e' transform='translate(12 12) scale(1.5)'><path d='M1.75 1h8.5c.966 0 1.75.784 1.75 1.75v5.5A1.75 1.75 0 0 1 10.25 10H7.061l-2.574 2.573A1.458 1.458 0 0 1 2 11.543V10h-.25A1.75 1.75 0 0 1 0 8.25v-5.5C0 1.784.784 1 1.75 1ZM1.5 2.75v5.5c0 .138.112.25.25.25h1a.75.75 0 0 1 .75.75v2.19l2.72-2.72a.749.749 0 0 1 .53-.22h3.5a.25.25 0 0 0 .25-.25v-5.5a.25.25 0 0 0-.25-.25h-8.5a.25.25 0 0 0-.25.25Zm13 2a.25.25 0 0 0-.25-.25h-.5a.75.75 0 0 1 0-1.5h.5c.966 0 1.75.784 1.75 1.75v5.5A1.75 1.75 0 0 1 14.25 12H14v1.543a1.458 1.458 0 0 1-2.487 1.03L9.22 12.28a.749.749 0 0 1 .326-1.275.749.749 0 0 1 .734.215l2.22 2.22v-2.19a.75.75 0 0 1 .75-.75h1a.25.25 0 0 0 .25-.25Z'/></g>";
    private const string PersonShapes = "<g fill='#23446e' transform='translate(12 12) scale(1.5)'><path d='M10.561 8.073a6.005 6.005 0 0 1 3.432 5.142.75.75 0 1 1-1.498.07 4.5 4.5 0 0 0-8.99 0 .75.75 0 0 1-1.498-.07 6.004 6.004 0 0 1 3.431-5.142 3.999 3.999 0 1 1 5.123 0ZM10.5 5a2.5 2.5 0 1 0-5 0 2.5 2.5 0 0 0 5 0Z'/></g>";

    public static readonly GraphKind Source = new(Conversation, "from your conversations", string.Empty, Ground, ConversationShapes);

    public static readonly IReadOnlyList<GraphKind> All =
    [
        new(You, "you", "name", Ground, PersonShapes),
        new(Eve, "me, eve", "name", "#ffffff",
            $"<image href='{EveIcon.Picture}' x='9' y='9' width='30' height='30'/>"),
        new(Noun, "something you talked about", "noun", Ground, ConversationShapes),
        new(Location, "a location", "location", Ground, ConversationShapes),
        new(Name, "a name", "name", Ground, ConversationShapes),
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
