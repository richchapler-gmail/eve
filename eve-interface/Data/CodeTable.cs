using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace maas.Data;

// One piece of eve's code as a node of her graph: what it is called, the comment above it, where it stands, and what it calls, which are its edges.
public sealed record CodeCard(string Name, string Kind, string Path, int FromLine, int ToLine, string Says, IReadOnlyList<string> Calls);

// A card found, with who calls it.
public sealed record CodeFound(CodeCard Card, IReadOnlyList<string> CalledBy);

// The index of eve's own code: a card for each type and function and never its words, which are read from the repository at the lines the card names.
// Written whole by every deploy, so it is always the code that runs. decision-the-code-index-is-made-from-the-code-at-every-deploy
public static class CodeTable
{
    public const int MostFound = 8;
    private const int MostNeighbors = 12;
    // Each packed part stays well inside the megabyte Data Explorer lets one text hold.
    private const int CardsAPart = 1_000;

    private static readonly Regex Word = new("[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+", RegexOptions.CultureInvariant);
    // A name of one plain word, as Next is, is only that word when a person writes it.
    private static readonly Regex WrittenAsCode = new("[._]|[a-z][A-Z]", RegexOptions.CultureInvariant);
    // Said on nearly every item, so they find nothing.
    private static readonly HashSet<string> Common = new(("about above after again always before being below could does doing done each else ever every from have having here into item items just keep live made make "
        + "makes more most must never none only other over owner said same says should some such than that their them then there these they thing things this those through time today under until very want wants what when where "
        + "which while will with without would yes your eve eves code all and any are but can did for get had has how its not now one our out she the too two use was way who why you").Split(' '), StringComparer.Ordinal);

    // Lowercase words, a name in the code taken apart at its capitals, so "What's Next" and QueueTable.Next meet.
    public static IReadOnlyList<string> Words(string text)
        => Word.Matches(text).Select(match => match.Value.ToLowerInvariant()).Where(word => word.Length > 2 && !Common.Contains(word)).Distinct(StringComparer.Ordinal).ToList();

    // The table as this build's code has it, in one command, so a reader sees the old index or the new one and never a part. Packed, since the cards are
    // past what a command may hold.
    public static string ReplaceCommand(IReadOnlyList<CodeCard> cards, string commit, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(cards);
        if (cards.Count == 0)
            throw new ArgumentException("An index with no cards would empty the table and still look like a write.", nameof(cards));
        var parts = cards.Chunk(CardsAPart).Select(part => KustoText.Quote(Packed(JsonSerializer.Serialize(part.Select(card => new
        {
            n = card.Name, k = card.Kind, p = card.Path, f = card.FromLine, t = card.ToLine, s = card.Says, c = card.Calls,
            w = string.Join(' ', Words($"{card.Name} {card.Path} {card.Says}")),
        })))));
        return string.Join("\n",
            $".set-or-replace {EveTables.Code} <|",
            "datatable(Packed: string) [", "    " + string.Join(",\n    ", parts), "]",
            "| mv-expand Card = parse_json(gzip_decompress_from_base64_string(Packed)) limit 100000",
            $"| project Name = tostring(Card.n), Kind = tostring(Card.k), Path = tostring(Card.p), FromLine = toint(Card.f), ToLine = toint(Card.t), Says = tostring(Card.s), Calls = Card.c, SearchText = tostring(Card.w), Commit = {KustoText.Quote(commit)}, IndexedAt = {KustoText.Time(now)}");
    }

    private static string Packed(string text)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
            gzip.Write(Encoding.UTF8.GetBytes(text));
        return Convert.ToBase64String(packed.ToArray());
    }

    // Every card holding any of the words, or null when no word is worth a search.
    public static string? FindQuery(string text)
        => Words(text) is { Count: > 0 } words
            ? $"{EveTables.Code} | where SearchText has_any ({string.Join(", ", words.Select(KustoText.Quote))}) | project Name, Kind, Path, FromLine, ToLine, Says, Calls, SearchText"
            : null;

    // MCP tool: find_code, the index read by a person or a page.
    public const string FunctionName = "find_code";
    public const string WordsField = "words";
    public const int MostShown = 100;

    // The pieces most others call, for a reader who has not said what to look for.
    public static string MostCalledQuery()
        => $"{EveTables.Code} | mv-expand Called = Calls to typeof(string) | summarize Callers = count() by Called | top {MostShown} by Callers desc "
            + $"| join kind=inner {EveTables.Code} on $left.Called == $right.Name | order by Callers desc, Name asc | project Name, Kind, Path, FromLine, ToLine, Says, Calls, SearchText";

    public static string CountQuery() => $"{EveTables.Code} | count";

    // What find_code answers: the pieces nearest to some words, ranked against them, or the most called in their own order.
    public static async System.Threading.Tasks.Task<System.Text.Json.Nodes.JsonObject> FindAsync(Func<string, System.Threading.CancellationToken, System.Threading.Tasks.Task<IReadOnlyList<KustoRow>>> query,
        string? asked, System.Threading.CancellationToken cancellationToken)
    {
        string words = asked?.Trim() ?? "";
        string? find = words.Length == 0 ? MostCalledQuery() : FindQuery(words);
        var count = query(CountQuery(), cancellationToken);
        IReadOnlyList<KustoRow> rows = find is null ? [] : await query(find, cancellationToken).ConfigureAwait(false);
        var cards = words.Length == 0 ? InOrder(rows) : Best(words, rows, MostShown);
        IReadOnlyList<KustoRow> callers = cards.Count == 0 ? [] : await query(CallersQuery(cards.Select(card => card.Name).Distinct()), cancellationToken).ConfigureAwait(false);
        return Answer(WithCallers(cards, callers), (long)((await count.ConfigureAwait(false)).Select(row => row.Number("Count")).FirstOrDefault() ?? 0));
    }

    public static System.Text.Json.Nodes.JsonObject Answer(IReadOnlyList<CodeFound> found, long pieces)
        => new()
        {
            ["pieces"] = pieces,
            ["cards"] = JsonSerializer.SerializeToNode(found.Select(each => new
            {
                name = each.Card.Name, kind = each.Card.Kind, path = each.Card.Path, fromLine = each.Card.FromLine, toLine = each.Card.ToLine, says = each.Card.Says, calls = each.Card.Calls,
                calledBy = each.CalledBy, calledByCount = each.CalledBy.Count < MostNeighbors ? each.CalledBy.Count.ToString(CultureInfo.InvariantCulture) : $"{MostNeighbors}+",
            })),
        };

    // Who calls each of these.
    public static string CallersQuery(IEnumerable<string> names)
        => $"{EveTables.Code} | mv-expand Called = Calls to typeof(string) | where Called in ({string.Join(", ", names.Select(KustoText.Quote))}) | summarize CalledBy = make_set(Name, {MostNeighbors}) by Name = Called";

    public static IReadOnlyList<CodeCard> InOrder(IReadOnlyList<KustoRow> rows) => rows.Select(Card).Take(MostShown).ToList();

    public sealed record CodeGraphNode(string Name, string Kind);
    public sealed record CodeGraphEdge(string From, string To);
    public sealed record CodeGraph(IReadOnlyList<CodeGraphNode> Nodes, IReadOnlyList<CodeGraphEdge> Edges);

    // The graph a reader starts from: the most called pieces, and every piece within the hops of them, following calls both ways, with an edge only where both ends are kept.
    public static CodeGraph Neighborhood(IReadOnlyList<CodeCard> cards, int most, int hops)
    {
        ArgumentNullException.ThrowIfNull(cards);
        // Overloads and partial types give one name several cards, so their calls are read together.
        var byName = cards.GroupBy(card => card.Name, StringComparer.Ordinal).ToDictionary(group => group.Key,
            group => group.First() with { Calls = group.SelectMany(card => card.Calls).Distinct(StringComparer.Ordinal).ToList() }, StringComparer.Ordinal);
        // Who calls each name, built once so each count and each step is a lookup rather than a scan of every card.
        var callersOf = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var card in byName.Values)
            foreach (var called in card.Calls)
            {
                if (!callersOf.TryGetValue(called, out var callers))
                    callersOf[called] = callers = new List<string>();
                callers.Add(card.Name);
            }
        var calledBy = byName.Keys.ToDictionary(name => name, name => callersOf.TryGetValue(name, out var callers) ? callers.Count : 0, StringComparer.Ordinal);
        var frontier = byName.Keys.OrderByDescending(name => calledBy[name]).ThenBy(name => name, StringComparer.Ordinal).Take(most).ToList();
        var kept = new HashSet<string>(frontier, StringComparer.Ordinal);
        for (int step = 0; step < hops; step++)
        {
            var next = new List<string>();
            foreach (var name in frontier)
            {
                var neighbors = byName[name].Calls.Concat(callersOf.TryGetValue(name, out var callers) ? callers : new List<string>());
                foreach (var neighbor in neighbors)
                    if (byName.ContainsKey(neighbor) && kept.Add(neighbor))
                        next.Add(neighbor);
            }
            frontier = next;
        }
        var nodes = kept.OrderBy(name => name, StringComparer.Ordinal).Select(name => new CodeGraphNode(name, byName[name].Kind)).ToList();
        var edges = kept.SelectMany(name => byName[name].Calls.Where(called => called != name && kept.Contains(called)).Distinct(StringComparer.Ordinal).Select(called => new CodeGraphEdge(name, called)))
            .OrderBy(edge => edge.From, StringComparer.Ordinal).ThenBy(edge => edge.To, StringComparer.Ordinal).ToList();
        return new CodeGraph(nodes, edges);
    }

    private static CodeCard Card(KustoRow row)
        => new(row.Text("Name") ?? "", row.Text("Kind") ?? "", row.Text("Path") ?? "", Whole(row.Text("FromLine")), Whole(row.Text("ToLine")), row.Text("Says") ?? "", Names(row.Text("Calls")));

    // The few that answer best: a word few cards hold counts for more, twice where it is in the name, and a name written out whole for most of all.
    public static IReadOnlyList<CodeCard> Best(string text, IReadOnlyList<KustoRow> rows, int most = MostFound)
    {
        var words = Words(text);
        var cards = rows.Select(row => (Card: Card(row),
            Holds: (row.Text("SearchText") ?? "").Split(' ').ToHashSet(StringComparer.Ordinal))).ToList();
        var worth = words.ToDictionary(word => word, word => Math.Log(1 + (double)cards.Count / (1 + cards.Count(card => card.Holds.Contains(word)))), StringComparer.Ordinal);
        return cards.Select(each =>
            {
                var named = Words(each.Card.Name).ToHashSet(StringComparer.Ordinal);
                double score = words.Where(each.Holds.Contains).Sum(word => worth[word] * (named.Contains(word) ? 2 : 1));
                return (each.Card, Score: score + (WrittenAsCode.IsMatch(each.Card.Name) && Regex.IsMatch(text, $@"(?<![\w.]){Regex.Escape(each.Card.Name)}(?!\w)") ? 100 : 0));
            })
            .OrderByDescending(each => each.Score).ThenBy(each => each.Card.Name, StringComparer.Ordinal).ThenBy(each => each.Card.FromLine).Take(most).Select(each => each.Card).ToList();
    }

    public static IReadOnlyList<CodeFound> WithCallers(IReadOnlyList<CodeCard> cards, IReadOnlyList<KustoRow> rows)
    {
        var callers = rows.ToDictionary(row => row.Text("Name") ?? "", row => Names(row.Text("CalledBy")), StringComparer.Ordinal);
        return cards.Select(card => new CodeFound(card, callers.GetValueOrDefault(card.Name) ?? [])).ToList();
    }

    // Two lines a card at most, since a model pays for each.
    public static string Lines(IReadOnlyList<CodeFound> found)
        => string.Join("\n", found.Select(each => string.Create(CultureInfo.InvariantCulture, $"{each.Card.Name}, {each.Card.Kind}, {each.Card.Path} lines {each.Card.FromLine} to {each.Card.ToLine}{(each.Card.Says.Length == 0 ? "" : $": {each.Card.Says}")}")
            + (each.Card.Calls.Count == 0 ? "" : $"\n  calls {string.Join(", ", each.Card.Calls.Take(MostNeighbors))}") + (each.CalledBy.Count == 0 ? "" : $"\n  called by {string.Join(", ", each.CalledBy)}")));

    private static int Whole(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ? number : 0;

    private static IReadOnlyList<string> Names(string? json) => string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<string[]>(json) ?? [];
}
