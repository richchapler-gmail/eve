using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// One kind of thing a node can be: how a line says it, "a place", the tint behind its icon and its shapes, drawn on a 48 square.
public sealed record GraphKind(string Name, string Words, string Tint, string Shapes)
{
    public string Svg => $"<svg xmlns='http://www.w3.org/2000/svg' width='128' height='128' viewBox='0 0 48 48'><circle cx='24' cy='24' r='23' fill='{Tint}'/>{Shapes}</svg>";
}

// What each node on the graph is, and the one set of icons that says so, on the node and in the side bar alike. Each is original.
// decision-each-node-shows-what-it-is
public static class GraphKinds
{
    public const string You = "You";
    public const string Eve = "eve";
    public const string Place = "Place";
    public const string Name = "Name";
    public const string Conversation = "Conversation";

    // The node eve is said by, as Nodes keeps it, lowercased.
    private const string EveNode = "eve";

    public static readonly IReadOnlyList<GraphKind> All =
    [
        new(You, "you", "#ffe9c7",
            "<circle cx='24' cy='18' r='8' fill='#c77f3a'/><path d='M9 39q2-12 15-12t15 12q-6 6-15 6t-15-6z' fill='#2f6fb5'/>"),
        new(Eve, "me, eve", "#e6f4d3",
            "<path d='M19 17q0-9-9-10M29 17q0-9 9-10' fill='none' stroke='#7a1f12' stroke-width='2.6' stroke-linecap='round'/><circle cx='9.500' cy='7' r='2.600' fill='#7a1f12'/><circle cx='38.500' cy='7' r='2.600' fill='#7a1f12'/><path d='M24 14q13 0 13 12 0 7-6 11-3 4-7 4t-7-4q-6-4-6-11 0-12 13-12z' fill='#d9482b'/><ellipse cx='17.500' cy='25' rx='4.600' ry='5.200' fill='#fff'/><ellipse cx='30.500' cy='25' rx='4.600' ry='5.200' fill='#fff'/><circle cx='18.500' cy='25.500' r='2.200' fill='#2b1a10'/><circle cx='29.500' cy='25.500' r='2.200' fill='#2b1a10'/><path d='M20 34q4 3 8 0' fill='none' stroke='#fff' stroke-width='2.200' stroke-linecap='round'/>"),
        new(Place, "a place", "#dcefff",
            "<path d='M24 43q-13-15-13-24a13 13 0 0126 0q0 9-13 24z' fill='#d93025'/><circle cx='24' cy='19' r='5.500' fill='#fff'/>"),
        new(Name, "a name", "#ece4fb",
            "<rect x='7' y='14' width='34' height='23' rx='4' fill='#7b4bd1'/><rect x='10' y='22' width='28' height='11' rx='1.500' fill='#fff'/><path d='M14 28.500q3-5 5 0t5-1 4 0 6-1' fill='none' stroke='#3a2f5c' stroke-width='2.200' stroke-linecap='round'/><circle cx='24' cy='11' r='3' fill='#4a2d8a'/>"),
        new(Conversation, "something you talked about", "#d9f3f5",
            "<path d='M20 27h16q4 0 4 4v4q0 4-4 4v4l-5-4H20q-4 0-4-4v-4q0-4 4-4z' fill='#f7b32b'/><path d='M12 9h17q5 0 5 5v7q0 5-5 5H19l-7 6v-6q-5 0-5-5v-7q0-5 5-5z' fill='#2a9d8f'/><g fill='#fff'><circle cx='14' cy='17.500' r='2'/><circle cx='20.500' cy='17.500' r='2'/><circle cx='27' cy='17.500' r='2'/></g>"),
    ];

    // Each of the person's nodes with its kind: a place, as their own turns named one, a word no lexicon knows, or a word they talked about.
    // Places are read as each turn said them, since "turkey" on a plate is not the country.
    public static string Query(string userId)
        => string.Join("\n",
            GraphUserScope.TurnsLet([userId], EveTables.Transcripts) + $"let Drawn = materialize({EveTables.Nodes} {GraphUserScope.SpokenByUser} {GraphUserScope.Where([userId])} | distinct Id = NodeId);",
            $"let Said = {TranscriptEntities.Table} | where Kind == {KustoText.Quote(TranscriptEntities.LocationKind)} {GraphUserScope.SpokenByUser} {GraphUserScope.Where([userId])} | distinct Name = Entity;",
            $"let Places = materialize({GeoNamesLocations.LookupFunction}(Said) | distinct Id = tolower(Location));",
            $"let Known = {EveTables.Lexicon} | where Word in~ (Drawn) | distinct Id = tolower(Word);",
            $"union (Places | extend Kind = {KustoText.Quote(Place)}),",
            $"    (Drawn | join kind=leftanti Places on Id | extend Kind = iff(Id matches regex \"^[a-z]+$\" and Id !in (Known), {KustoText.Quote(Name)}, {KustoText.Quote(Conversation)}))");

    public static IReadOnlyDictionary<string, string> Read(IEnumerable<KustoRow> rows)
        => (rows ?? []).Select(row => (Id: row.Text("Id") ?? string.Empty, Kind: row.Text("Kind") ?? string.Empty)).Where(row => row.Id.Length > 0)
            .GroupBy(row => row.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First().Kind, StringComparer.OrdinalIgnoreCase);

    public static string Of(string nodeId, IReadOnlyDictionary<string, string> read)
        => string.Equals(nodeId, GraphSpeaker.CanonicalKey, StringComparison.OrdinalIgnoreCase) ? You
            : string.Equals(nodeId, EveNode, StringComparison.OrdinalIgnoreCase) ? Eve
            : read.TryGetValue(nodeId, out string? kind) ? kind : Conversation;
}
