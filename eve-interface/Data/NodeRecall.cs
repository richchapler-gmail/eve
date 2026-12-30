using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// Match Nodes and Pull Associated, boxes 3 and 4 of the Recall Rule Set: the prompt's nouns and places against the person's nodes by cosine, then every memory that
// stands on a chunk of a matched node, with nothing scored. try_recall reads by it, and recall itself while Recall Through Nodes is on. decision-recall-uses-only-what-the-recall-rule-set-shows
public static class NodeRecall
{
    public const string FunctionName = "try_recall";
    public const string PromptField = "prompt";
    public const string NodeScoreField = "nodeScore";

    // True for the words packed exactly as a prompt is, given back as a Transcript is drawn, in place of the two roads side by side.
    public const string TurnField = "turn";

    // True for how long each part of the search takes as well, for an admin looking for the slow one.
    public const string TimedField = "timed";
    public const string NamesNothing = "It names no thing or place, so no node is matched and nothing comes back.";

    // The table the pile scores in place of every memory.
    public const string Pulled = "Pulled";

    // The memories the nodes lead to, before they are scored and after.
    public const string Chosen = "Chosen";
    public const string Scored = "Scored";

    // The turns the matched nodes lead to, the only ones whose chunks are read.
    public const string LedTurns = "LedTurns";

    public const string PathRows = "PathKept";
    public const string PathColumn = "Path";

    // The nearest nodes shown for each word, matched or not, so a line between them can be chosen by eye.
    public const int MostShown = 12;

    // How many nodes would match at each of these, beside the one in use.
    public static readonly IReadOnlyList<double> CountedAt = [0.5, 0.6, 0.7, 0.8, 0.9];

    // The page's rules and no other. Its previously created chunks leave out the message itself, and reading the closest first changes nothing that is packed.
    public static readonly IReadOnlyList<RecallRule> PageRules =
        [RecallRules.CosineSimilarity, RecallRules.Bar, RecallRules.StandsOut, RecallRules.MostPacked, RecallRules.PurerFirst, RecallRules.Hides, RecallRules.NotItself, RecallRules.ClosestRead, RecallRules.IgnoreFigurative,
        RecallRules.EachPart, RecallRules.OnceOnly];

    // The words of a prompt that have a vector, each once, and how close a node must be to one of them.
    public sealed record Asked(IReadOnlyList<(string Word, string Vector)> Words, double Bar)
    {
        public static Asked Of(IEnumerable<PromptWord> words, double bar)
            => new(words.Where(word => word.Embedding is JsonArray { Count: > 0 }).GroupBy(word => word.Noun, StringComparer.Ordinal)
                .Select(same => (same.Key, RecallQueries.Shortened(same.First().Embedding!.AsArray()))).ToList(), Math.Clamp(bar, 0, 1));

        // The words of each child a prompt was split into, by their places in Words; none for a prompt that is its own only child.
        public IReadOnlyList<IReadOnlyList<int>> Children { get; init; } = [];

        // Each word goes to every child that says it; one no child says, as a word mended after the split may be, goes to them all, so none is lost.
        public Asked Split(IReadOnlyList<string> children)
        {
            if (children.Count < 2)
                return this;
            var said = Words.Select(word => children.Select((child, at) => (child, at)).Where(pair => Says(pair.child, word.Word)).Select(pair => pair.at).ToList()).ToList();
            return this with { Children = children.Select((_, child) => (IReadOnlyList<int>)Enumerable.Range(0, Words.Count).Where(word => said[word].Count == 0 || said[word].Contains(child)).ToList()).ToList() };
        }

        private static bool Says(string child, string word)
            => System.Text.RegularExpressions.Regex.IsMatch(child, $@"(?<![\p{{L}}\p{{N}}]){System.Text.RegularExpressions.Regex.Escape(word)}(?![\p{{L}}\p{{N}}])",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    private static IEnumerable<int> Numbers(Asked asked) => Enumerable.Range(1, asked.Words.Count);

    private static string Current(string table, string id, int tier, string userId)
        => $"({table} | where UserId == {KustoText.Quote(userId)} | summarize arg_max(Made, IsCurrent, Words, ChunkIds) by {id} | where IsCurrent | project Tier = {tier}, Words, ChunkIds)";

    // The person's nodes, Gold, Silver and Bronze, and how close each one's words are to each word asked. A Bronze node is a word in one turn of theirs, said by either side.
    private static IEnumerable<string> NodeLets(Asked asked, string userId)
        =>
        [
            string.Join("\n", asked.Words.Select((word, index) => $"let WordVector{index + 1} = dynamic({word.Vector});")),
            $"let OwnTurns = materialize({EveTables.Transcripts} | where {TranscriptUser.Is(KustoText.Quote(userId))} | distinct TranscriptId);",
            $"let BronzeNodes = materialize({EveTables.Nodes} | where TranscriptId in (OwnTurns){ExcludedWordsTable.LeaveOut("NodeId")}",
            $"| distinct Words = NodeId, TranscriptId, Theirs = isempty(Author) or Author =~ \"{TranscriptLanes.UserAuthor}\");",
            $"let BetterNodes = materialize(union {Current(EveTables.GoldNodes, "GoldNodeId", 0, userId)}, {Current(EveTables.SilverNodes, "SilverNodeId", 1, userId)});",
            "let NodeWords = materialize(union (BronzeNodes | distinct Words), (BetterNodes | distinct Words) | distinct Words);",
            $"let Near = materialize({EveTables.EntityVectors} | where Entity in (NodeWords)",
            $"| project Entity, {string.Join(", ", Numbers(asked).Select(at => $"W{at} = round(coalesce(series_cosine_similarity(Embedding, WordVector{at}), 0.0), 4)"))}",
            $"| summarize {string.Join(", ", Numbers(asked).Select(at => $"W{at} = max(W{at})"))} by Entity);",
        ];

    // Before any memory is read: the matched nodes, and the turns they lead to. Reading everything said and then keeping a few hundred of it grew with every turn.
    public static string[] MatchedLets(Asked asked, string userId)
        =>
        [
            .. NodeLets(asked, userId),
            $"let Matched = materialize(Near | where {string.Join(" or ", Numbers(asked).Select(at => $"W{at} >= {asked.Bar.ToString("0.####", CultureInfo.InvariantCulture)}"))} | project Entity);",
            $"let {LedTurns} = materialize(union (BronzeNodes | where Words in (Matched) | project TranscriptId),",
            "  (BetterNodes | where Words in (Matched) | mv-expand Key = ChunkIds to typeof(string) | project TranscriptId = tostring(split(Key, \"|\")[0])) | distinct TranscriptId);",
        ];

    // Each part a query works out and keeps, by name, with the query cut off just after it: run one at a time, the time between two is what the later one adds.
    // Consumed rather than counted, since a count never works out the columns it doesn't need.
    public static IReadOnlyList<(string Step, string Query)> Steps(string query)
    {
        const string End = ";\nlet ";
        var parts = query.Split(End);
        return Enumerable.Range(0, parts.Length).Where(at => parts[at].Contains("= materialize(", StringComparison.Ordinal))
            .Select(at => (Step: parts[at].Split(' ')[at == 0 ? 1 : 0], Before: string.Join(End, parts.Take(at + 1))))
            .Select(part => (part.Step, $"{part.Before};\n{part.Step} | consume decodeblocks=true")).ToList();
    }

    // What the pile adds between its memories and their scores: the matched nodes' chunks by key and the memories standing on one, scored by scoredLets. A Bronze node's chunks are
    // those of its own turn and side that say its word, as Silver Node keeps them.
    public static string[] PulledLets(Asked asked, IReadOnlyList<string> scoredLets)
        =>
        [
            // Which chunk each matched node leads to, so what was pulled can be told node by node.
            "let Leads = materialize(union",
            $"  (Memories | where Tier == 2 | project Key = tostring(Evidence[0]), TranscriptId = tostring(TurnIds[0]), Chunk | extend Theirs = tostring(split(Key, \"|\")[1]) == \"{TranscriptLanes.UserSummaryAuthor}\"",
            "    | join kind=inner (BronzeNodes | where Words in (Matched)) on TranscriptId, Theirs | where Chunk has Words | project Words, NodeTier = 2, Key),",
            "  (BetterNodes | where Words in (Matched) | mv-expand Key = ChunkIds to typeof(string) | project Words, NodeTier = Tier, Key) | distinct Words, NodeTier, Key);",
            // By what it was made from too, since both sides of a turn can say the same words at the same moment and only one be led to.
            "let Named = materialize(Memories | extend MemoryId = hash(strcat(Tier, \"|\", Chunk, \"|\", Created, \"|\", tostring(Evidence))));",
            "let Owned = materialize(Named | project MemoryId, Evidence | mv-expand Key = Evidence to typeof(string) | join kind=inner Leads on Key | distinct Words, NodeTier, MemoryId);",
            $"let {Chosen} = materialize(Named | where MemoryId in ((Owned | distinct MemoryId)));",
            .. scoredLets,
            .. asked.Children.Count == 0 ? (string[])[$"let {Pulled} = {Scored} | project-away MemoryId;"] : ChildLets(asked),
        ];

    // The map: a child is scored against the memories its own words led to and no others, so its mean and deviation are of those alone, and every other score of its is empty.
    private static string[] ChildLets(Asked asked)
    {
        string bar = asked.Bar.ToString("0.####", CultureInfo.InvariantCulture);
        string Each(Func<int, string> written) => string.Join(", ", Enumerable.Range(1, asked.Children.Count).Select(written));
        return
        [
            $"let WordsOf = materialize(Near | where Entity in (Matched) | project Entity, {Each(child => $"C{child} = {(asked.Children[child - 1].Count == 0 ? "0" : $"toint({string.Join(" or ", asked.Children[child - 1].Select(word => $"W{word + 1} >= {bar}"))})")}")});",
            $"let Led = Owned | join kind=inner WordsOf on $left.Words == $right.Entity | summarize {Each(child => $"C{child} = max(C{child})")} by MemoryId;",
            $"let {Pulled} = materialize({Scored} | join kind=inner Led on MemoryId | extend {Each(child => $"P{child} = iff(C{child} == 1, P{child}, real(null))")} | project-away MemoryId, MemoryId1, {Each(child => $"C{child}")});",
        ];
    }

    // The rows the pile carries beside its memories: every matched node with its scores, and each one's memories, the closest few with a count of all.
    // Each is scored by the child it is closest to. Each memory is a bag, since a list of packed arrays was not read back as arrays when it was tried.
    public static string[] PathLets(Asked asked)
        =>
        [
            "let MatchedNodes = union (BronzeNodes | where Words in (Matched) | distinct Words | extend NodeTier = 2), (BetterNodes | where Words in (Matched) | distinct Words, NodeTier = Tier);",
            $"let Pulls = Owned | join kind=inner ({Scored} | project MemoryId, Tier, Chunk, Closest = {(asked.Children.Count == 0 ? "P1" : $"max_of({string.Join(", ", Enumerable.Range(1, asked.Children.Count).Select(child => $"P{child}"))})")}, Key = iff(Tier == 2, tostring(Evidence[0]), strcat(Tier, \"|\", MemoryId))) on MemoryId",
            "| order by Words asc, NodeTier asc, Closest desc | extend Place = row_number(1, Words != prev(Words) or NodeTier != prev(NodeTier))",
            $"| summarize Count = count(), Kept = make_list_if(bag_pack(\"key\", Key, \"tier\", Tier, \"words\", substring(Chunk, 0, {(RecallPath.MostCharactersKept + 1).ToString(CultureInfo.InvariantCulture)}), \"score\", Closest), Place <= {RecallPath.MostChunksKept.ToString(CultureInfo.InvariantCulture)}) by Words, NodeTier;",
            $"let {PathRows} = union (MatchedNodes | join kind=inner Near on $left.Words == $right.Entity | project {PathColumn} = pack_array(\"node\", Words, NodeTier, {string.Join(", ", Numbers(asked).Select(at => $"W{at}"))})),",
            $"  (Pulls | project {PathColumn} = pack_array(\"pull\", Words, NodeTier, Count, Kept));",
        ];

    // What those rows say, as a turn keeps it.
    public static RecallPath ReadPath(Asked asked, IReadOnlyList<JsonObject> rows)
    {
        static double Score(JsonNode? value) => double.Parse(value!.ToString(), CultureInfo.InvariantCulture);
        static JsonArray All(JsonNode? value) => value as JsonArray ?? (value?.ToString() is { } text && text.StartsWith('[') ? JsonNode.Parse(text) as JsonArray : null) ?? [];
        var said = rows.Select(row => All(row[PathColumn])).Where(line => line.Count > 0).ToLookup(line => line[0]!.ToString());
        var nodes = said["node"].Select(node => (Node: node[1]!.ToString(), Tier: Tier(node[2]?.ToString()), Scores: node.Skip(3).Select(Score).ToList())).ToList();
        return new RecallPath(
            asked.Words.Select((word, index) => new PathWord(word.Word, nodes.Where(node => node.Scores[index] >= asked.Bar).OrderByDescending(node => node.Scores[index])
                .Select(node => new PathNode(node.Node, node.Tier, node.Scores[index])).ToList())).ToList(),
            said["pull"].Select(pull => new PathPull(pull[1]!.ToString(), Tier(pull[2]?.ToString()),
                All(pull[4]).Select(chunk => new PathChunk(chunk!["key"]!.ToString(), Tier(chunk["tier"]?.ToString()), chunk["words"]!.ToString(), Score(chunk["score"]))).ToList(), (int)Score(pull[3]))).ToList());
    }

    // Each word's nearest nodes, Gold first on a tie, with how many nodes stand at each line.
    public static string NearestQuery(Asked asked, string userId)
        => string.Join("\n",
            [
                .. NodeLets(asked, userId),
                "let AllNodes = materialize(union (BronzeNodes | distinct Words | extend Tier = 2), (BetterNodes | distinct Words, Tier) | join kind=inner Near on $left.Words == $right.Entity);",
                "union",
                string.Join(",\n", Numbers(asked).Select(at =>
                    $"  (AllNodes | project Word = {at}, Node = Words, Tier, Score = W{at} | order by Score desc, Tier asc | take {MostShown.ToString(CultureInfo.InvariantCulture)}),\n"
                    + $"  (AllNodes | summarize {string.Join(", ", CountedAt.Select((line, index) => $"C{index} = countif(W{at} >= {line.ToString("0.0", CultureInfo.InvariantCulture)})"))} | project Word = {at}, Node = '', Tier = -1, Score = 0.0, Counts = pack_array({string.Join(", ", CountedAt.Select((_, index) => $"C{index}"))}))")),
                "| order by Word asc, Score desc, Tier asc",
            ]);

    public static JsonArray Shown(Asked asked, IReadOnlyList<JsonObject> rows)
        => new(asked.Words.Select((word, index) =>
        {
            var mine = rows.Where(row => row["Word"]?.ToString() == (index + 1).ToString(CultureInfo.InvariantCulture)).ToList();
            var counts = mine.FirstOrDefault(row => row["Tier"]?.ToString() == "-1")?["Counts"];
            var counted = (counts as JsonArray ?? (JsonNode.Parse(counts?.ToString() is { Length: > 0 } text ? text : "[]") as JsonArray))!;
            return (JsonNode?)new JsonObject
            {
                ["word"] = word.Word,
                ["nearest"] = new JsonArray(mine.Where(row => row["Tier"]?.ToString() != "-1").Select(row => (JsonNode?)new JsonObject
                {
                    ["node"] = row["Node"]?.ToString(), ["tier"] = Tier(row["Tier"]?.ToString()), ["score"] = row["Score"]?.DeepClone(),
                }).ToArray()),
                ["nodesAt"] = new JsonObject(CountedAt.Zip(counted).Select(pair => KeyValuePair.Create(pair.First.ToString("0.0", CultureInfo.InvariantCulture), pair.Second?.DeepClone()))),
            };
        }).ToArray());

    private static string Tier(string? rank) => rank switch { "0" => ChunkTiers.Gold, "1" => ChunkTiers.Silver, _ => ChunkTiers.Bronze };
}
