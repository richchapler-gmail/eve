using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// A node a parsed word was matched to, and how close it came; for a Bronze one how often it was said with no better node made of it, and for a better one the
// Bronze words it was made from, which are not matched beside it. A turn kept before those were kept has neither.
public sealed record PathNode(string Node, string Tier, double Score, int Said = 0, IReadOnlyList<string>? Behind = null, IReadOnlyList<PathSilver>? Silver = null);

// A Silver node's word behind a matched Gold one, with the Bronze words it was made from.
public sealed record PathSilver(string Word, IReadOnlyList<string> Behind);

// A parsed word with every node it was matched to; none when nothing came close enough.
public sealed record PathWord(string Word, IReadOnlyList<PathNode> Nodes);

// A chunk a matched node led to: its key, its words as they stood then, and its score against the prompt.
public sealed record PathChunk(string Key, string Tier, string Words, double Score)
{
    // What it was made from, in all; none for a Bronze chunk and for a turn kept before this was.
    public MemoriesByTier InPlaceOf { get; init; } = MemoriesByTier.None;

    // Of those, the ones that matched this prompt and were left out because it was packed.
    public MemoriesByTier LeftOut { get; init; } = MemoriesByTier.None;
}

// How many Silver and how many Bronze memories.
public sealed record MemoriesByTier(int Silver, int Bronze)
{
    public static readonly MemoriesByTier None = new(0, 0);
}

// A matched node with the chunks it led to, closest first, and how many there were, which can be more than are kept.
public sealed record PathPull(string Node, string Tier, IReadOnlyList<PathChunk> Chunks, int Count);

// Match Nodes and Pull Associated, boxes 3 and 4 of the Memory Rule Set, as a turn keeps them: one bullet of the text enrich_prompt keeps, beside the
// corrected prompt's, so Transcripts shows what recall did then and never works it out again from today's memory.
public sealed record RecallPath(IReadOnlyList<PathWord> Words, IReadOnlyList<PathPull> Pulled)
{
    // How close a node had to come to a word to be matched; zero for a turn kept before this was.
    public double NodeLine { get; init; }

    public const string Key = "recallPath";
    public const string Label = "recall path";

    public const string NotUsed = "Not Used Yet";
    public const string NotRead = "kept, but could not be read";

    // A common word leads to hundreds of chunks, and the kept text is sent and stored whole with every prompt.
    public const int MostChunksKept = 20;
    public const int MostCharactersKept = 200;

    // Of every node together: a long dictation names dozens, and past 1 MB Event Hub refuses the record and the turn keeps nothing of what was packed.
    public const int MostChunksInAll = 300;

    private const string Bullet = "• ";

    // The path with what each packed memory kept out. A pulled memory is known by its tier and its words, cut short here.
    public RecallPath With(IReadOnlyList<RecalledChunk> packed)
    {
        var keeping = packed.Where(memory => memory.LeftOut != MemoriesByTier.None).ToList();
        return keeping.Count == 0 ? this : this with
        {
            Pulled = Pulled.Select(pull => pull with
            {
                Chunks = pull.Chunks.Select(chunk => keeping.FirstOrDefault(memory => memory.Tier == chunk.Tier && Said(memory.Chunk) == Said(chunk.Words)) is { } memory ? chunk with { LeftOut = memory.LeftOut } : chunk).ToList()
            }).ToList()
        };
    }

    private static string Said(string words) => words.Trim() is { Length: > MostCharactersKept } whole ? whole[..MostCharactersKept] : words.Trim();

    // The bullet's value, on one line. Each chunk is kept once, however many nodes led to it, and a node names its chunks by their place in that list.
    public string Line()
    {
        var kept = Pulled.Select(pull => pull.Chunks.OrderByDescending(chunk => chunk.Score).Take(MostChunksKept).ToList()).ToList();
        var chunks = kept.SelectMany(some => some).DistinctBy(chunk => chunk.Key).OrderByDescending(chunk => chunk.Score).Take(MostChunksInAll).ToList();
        var places = chunks.Select((chunk, place) => (chunk.Key, place)).ToDictionary(pair => pair.Key, pair => pair.place, StringComparer.Ordinal);
        return new JsonObject
        {
            ["line"] = NodeLine,
            ["words"] = Each(Words, word => new JsonObject { ["word"] = word.Word, ["nodes"] = Each(word.Nodes, node => new JsonObject { ["node"] = node.Node, ["tier"] = node.Tier, ["score"] = node.Score, ["said"] = node.Said, ["behind"] = Each(node.Behind ?? [], from => JsonValue.Create(from)), ["silver"] = Json(node.Silver) }) }),
            ["pulled"] = Each(Pulled.Zip(kept), pair => new JsonObject { ["node"] = pair.First.Node, ["tier"] = pair.First.Tier, ["count"] = Math.Max(pair.First.Count, pair.First.Chunks.Count), ["chunks"] = Each(pair.Second.Where(chunk => places.ContainsKey(chunk.Key)), chunk => JsonValue.Create(places[chunk.Key])) }),
            ["chunks"] = Each(chunks, chunk => Written(chunk)),
        }.ToJsonString();
    }

    // The path a kept turn holds, or why there is none to show: nothing was packed, recall did not go through nodes, or the line is damaged.
    public static (RecallPath? Path, string State) Read(string? kept, bool packed)
    {
        if (!packed)
            return (null, TranscriptPlaceholders.NotApplicable);
        const string opening = Bullet + Label + ":";
        if ((kept ?? string.Empty).ReplaceLineEndings("\n").Split('\n').LastOrDefault(line => line.StartsWith(opening, StringComparison.Ordinal)) is not { } line)
            return (null, NotUsed);
        try
        {
            var read = JsonNode.Parse(line[opening.Length..])!;
            var chunks = read["chunks"]!.AsArray().Select(chunk => new PathChunk(Text(chunk, "key"), Text(chunk, "tier"), Text(chunk, "words"), chunk!["score"]!.GetValue<double>()) { InPlaceOf = Counts(chunk["inPlaceOf"]), LeftOut = Counts(chunk["leftOut"]) }).ToList();
            return (new RecallPath(
                read["words"]!.AsArray().Select(word => new PathWord(Text(word, "word"),
                    word!["nodes"]!.AsArray().Select(node => new PathNode(Text(node, "node"), Text(node, "tier"), node!["score"]!.GetValue<double>(), node["said"]?.GetValue<int>() ?? 0,
                        Strings(node["behind"]), (node["silver"] as JsonArray ?? []).Select(silver => new PathSilver(Text(silver, "word"), Strings(silver!["behind"]))).ToList())).ToList())).ToList(),
                read["pulled"]!.AsArray().Select(pull => new PathPull(Text(pull, "node"), Text(pull, "tier"),
                    pull!["chunks"]!.AsArray().Select(place => chunks[place!.GetValue<int>()]).ToList(), pull["count"]!.GetValue<int>())).ToList()) { NodeLine = read["line"]?.GetValue<double>() ?? 0 }, string.Empty);
        }
        catch (Exception exception) when (exception is JsonException or NullReferenceException or InvalidOperationException or FormatException or ArgumentOutOfRangeException)
        {
            return (null, NotRead);
        }
    }

    // Its counts are written only where there are any, since three hundred chunks can stand in one line.
    private static JsonObject Written(PathChunk chunk)
    {
        var written = new JsonObject { ["key"] = chunk.Key, ["tier"] = chunk.Tier, ["words"] = Cut(chunk.Words), ["score"] = chunk.Score };
        if (chunk.InPlaceOf != MemoriesByTier.None)
            written["inPlaceOf"] = Json(chunk.InPlaceOf);
        if (chunk.LeftOut != MemoriesByTier.None)
            written["leftOut"] = Json(chunk.LeftOut);
        return written;
    }

    private static List<string> Strings(JsonNode? kept) => (kept as JsonArray ?? []).Select(from => from!.GetValue<string>()).ToList();

    public static JsonArray Json(IReadOnlyList<PathSilver>? silver) => Each(silver ?? [], each => new JsonObject { ["word"] = each.Word, ["behind"] = Each(each.Behind, from => JsonValue.Create(from)) });

    // Silver, then Bronze.
    public static JsonArray Json(MemoriesByTier counts) => [counts.Silver, counts.Bronze];

    private static MemoriesByTier Counts(JsonNode? kept) => kept is null ? MemoriesByTier.None : new(kept[0]!.GetValue<int>(), kept[1]!.GetValue<int>());

    private static string Text(JsonNode? from, string name) => from![name]!.GetValue<string>();

    private static string Cut(string words) => words.Length <= MostCharactersKept ? words : words[..MostCharactersKept].TrimEnd() + "…";

    private static JsonArray Each<T>(IEnumerable<T> all, Func<T, JsonNode?> written) => new(all.Select(written).ToArray());
}
