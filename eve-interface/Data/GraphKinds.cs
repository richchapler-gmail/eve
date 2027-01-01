using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// One kind of thing a node can be: how a line says it, "a place", the word on its badge and its icon's shapes, on a 16 square.
public sealed record GraphKind(string Name, string Words, string Badge, string Shapes)
{
    // Where eve got a node of this kind, which the side bar shows and hides by.
    public string Source { get; init; } = GraphKinds.Conversation;

    // Whether a tier's metal is what it is drawn on; the person's own node and what a photo made keep the quiet ground.
    public bool OnMetal { get; init; }

    // The plain one-colour icon the lists of work wear, on one quiet ground: decision-each-change-says-what-it-is-about
    public string Svg => Picture("<circle cx='24' cy='24' r='23' fill='#e8eef6'/>", "fill='#23446e'");

    // White on the metal, with a thin edge of the metal's own dark, since white alone is lost on silver and gold.
    public string SvgOn(TierMetal metal) => !OnMetal ? Svg : Picture(
        "<defs><radialGradient id='metal' cx='.34' cy='.26' r='.82'>"
        + $"<stop offset='0' stop-color='{metal.Light}'/><stop offset='.42' stop-color='{metal.Colour}'/><stop offset='1' stop-color='{metal.Dark}'/></radialGradient></defs>"
        + "<circle cx='24' cy='24' r='23.5' fill='url(#metal)'/>",
        $"fill='#ffffff' stroke='{metal.Dark}' stroke-width='1.3' stroke-linejoin='round' paint-order='stroke'");

    private string Picture(string ground, string ink)
        => $"<svg xmlns='http://www.w3.org/2000/svg' width='128' height='128' viewBox='0 0 48 48'>{ground}<g {ink} transform='translate(12 12) scale(1.5)'>{Shapes}</g></svg>";
}

// What each node on the graph is: its icon says where eve got it, a conversation or a photo, the person's own node apart, and its badge
// says what it is. One set, on the node and in the side bar alike. decision-each-node-shows-what-it-is
public static class GraphKinds
{
    public const string You = "You";
    public const string Noun = "Noun";
    public const string Location = "Location";
    public const string Name = "Name";

    public const string Photo = "Photo";
    public const string PhotoName = "PhotoName";
    public const string PhotoLocation = "PhotoLocation";

    // Where eve got a node, which is what the side bar shows and hides.
    public const string Conversation = "Conversations";
    public const string Photographs = "Photos";

    // The node eve is said by, as Nodes keeps it, lowercased: a name like any other, whatever a lexicon calls the word.
    private const string EveNode = "eve";

    private const string ConversationShapes = "<path d='M1.75 1h8.5c.966 0 1.75.784 1.75 1.75v5.5A1.75 1.75 0 0 1 10.25 10H7.061l-2.574 2.573A1.458 1.458 0 0 1 2 11.543V10h-.25A1.75 1.75 0 0 1 0 8.25v-5.5C0 1.784.784 1 1.75 1ZM1.5 2.75v5.5c0 .138.112.25.25.25h1a.75.75 0 0 1 .75.75v2.19l2.72-2.72a.749.749 0 0 1 .53-.22h3.5a.25.25 0 0 0 .25-.25v-5.5a.25.25 0 0 0-.25-.25h-8.5a.25.25 0 0 0-.25.25Zm13 2a.25.25 0 0 0-.25-.25h-.5a.75.75 0 0 1 0-1.5h.5c.966 0 1.75.784 1.75 1.75v5.5A1.75 1.75 0 0 1 14.25 12H14v1.543a1.458 1.458 0 0 1-2.487 1.03L9.22 12.28a.749.749 0 0 1 .326-1.275.749.749 0 0 1 .734.215l2.22 2.22v-2.19a.75.75 0 0 1 .75-.75h1a.25.25 0 0 0 .25-.25Z'/>";
    private const string PersonShapes = "<path d='M10.561 8.073a6.005 6.005 0 0 1 3.432 5.142.75.75 0 1 1-1.498.07 4.5 4.5 0 0 0-8.99 0 .75.75 0 0 1-1.498-.07 6.004 6.004 0 0 1 3.431-5.142 3.999 3.999 0 1 1 5.123 0ZM10.5 5a2.5 2.5 0 1 0-5 0 2.5 2.5 0 0 0 5 0Z'/>";

    private const string PictureShapes = "<path d='M16 13.25A1.75 1.75 0 0 1 14.25 15H1.75A1.75 1.75 0 0 1 0 13.25V2.75C0 1.784.784 1 1.75 1h12.5c.966 0 1.75.784 1.75 1.75ZM1.75 2.5a.25.25 0 0 0-.25.25v10.5c0 .138.112.25.25.25h.94l.03-.03 6.077-6.078a1.75 1.75 0 0 1 2.412-.06L14.5 10.31V2.75a.25.25 0 0 0-.25-.25Zm12.5 11a.25.25 0 0 0 .25-.25v-.917l-4.298-3.889a.25.25 0 0 0-.344.009L4.81 13.5ZM7 6a2 2 0 1 1-3.999.001A2 2 0 0 1 7 6ZM5.5 6a.5.5 0 1 0-1 0 .5.5 0 0 0 1 0Z'/>";

    // The side bar's headings, in the order it lists them, each worn as the icon of its own nodes.
    public static readonly IReadOnlyList<GraphKind> Sources =
    [
        new(Conversation, "from your conversations", string.Empty, ConversationShapes) { OnMetal = true },
        new(Photographs, "from your photos", string.Empty, PictureShapes),
    ];

    public static readonly IReadOnlyList<GraphKind> All =
    [
        new(You, "you", "name", PersonShapes),
        new(Noun, "something you talked about", "noun", ConversationShapes) { OnMetal = true },
        new(Location, "a location", "location", ConversationShapes) { OnMetal = true },
        new(Name, "a name", "name", ConversationShapes) { OnMetal = true },
        new(Photo, "a photo", "photo", PictureShapes) { Source = Photographs },
        new(PhotoName, "a name in your photos", "name", PictureShapes) { Source = Photographs },
        new(PhotoLocation, "a location in your photos", "location", PictureShapes) { Source = Photographs },
    ];

    // Each of the person's nodes with its kind: a place, as their own turns named one, a word no lexicon knows, or a word they talked about.
    // Places are read as each turn said them, since "turkey" on a plate is not the country.
    public static string Query(string userId, BronzeRows? rows = null)
        => string.Join("\n",
            GraphUserScope.TurnsLet([userId], EveTables.Transcripts) + $"let Drawn = materialize({(rows ?? BronzeRows.Dictionaries).Nodes()} {GraphUserScope.SpokenByUser} {GraphUserScope.Where([userId])}{NodeJudging.Standing} | distinct Id = NodeId);",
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

    // The kinds once some words are drawn under another: the person's node is still the person, whatever it is drawn as now.
    public static IReadOnlyDictionary<string, string>? DrawnUnder(IReadOnlyDictionary<string, string> under, IReadOnlyDictionary<string, string>? read)
        => read?.FirstOrDefault(pair => pair.Value == You).Key is { } person && under.TryGetValue(person, out string? node)
            ? new Dictionary<string, string>(read, StringComparer.OrdinalIgnoreCase) { [node] = You } : read;

    // Whether a word is a name, from the lexicons alone: eve, or letters no lexicon holds as a word.
    public static bool IsName(string word, IReadOnlySet<string> lexicon) => word == EveNode || (word.All(char.IsAsciiLetterLower) && !lexicon.Contains(word));

    public static string Of(string nodeId, IReadOnlyDictionary<string, string> read)
        => string.Equals(nodeId, EveNode, StringComparison.OrdinalIgnoreCase) ? Name : read.TryGetValue(nodeId, out string? kind) ? kind : Noun;
}
