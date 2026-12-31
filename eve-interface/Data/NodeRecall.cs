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

    // The matched nodes with the turns and chunks each leads to, and the memories those led to, each on one row with every node that led there: first
    // with Bronze alone scored, then all of them.
    public const string LedNodes = "LedNodes";
    public const string Led = "Led";
    public const string Held = "Held";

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

    private static string Current(string table, string id, int tier, string userId, string named = "")
        => $"({table} | where UserId == {KustoText.Quote(userId)} | summarize arg_max(Made, IsCurrent, Words, ChunkIds, BronzeNodeIds) by {id} | where IsCurrent{named} | project Tier = {tier}, Words, ChunkIds, BronzeNodeIds)";

    private static string OwnTurns(string userId) => $"{EveTables.Transcripts} | where {TranscriptUser.Is(KustoText.Quote(userId))} | distinct TranscriptId";

    // A saying of theirs a better node was made from, by the id that node keeps of it.
    private static string Saying => $"strcat(TranscriptId, \"|{TranscriptLanes.UserAuthor}|\", Words)";

    // Such an id among a better node's keys, where a chunk's names the summary's side instead.
    private static string IsSaying => $"Key contains_cs \"|{TranscriptLanes.UserAuthor}|\"";

    // Once a better node matches, the sayings it was made from are left to it: only a saying with none above it is matched as Bronze. decision-recall-uses-only-what-the-recall-rule-set-shows
    private static string NotTaken(string better) => $"| where not(Theirs and {Saying} in (({better} | mv-expand Behind = BronzeNodeIds to typeof(string) | project Behind)))";

    private static string InOneTurn => $"| distinct Words = NodeId, TranscriptId, {TheirSide}";

    private static string TheirSide => $"Theirs = isempty(Author) or Author =~ \"{TranscriptLanes.UserAuthor}\"";

    // The person's nodes, Gold, Silver and Bronze, and how close each one's words are to each word asked. A Bronze node is a word in one turn of theirs, said by either side.
    private static IEnumerable<string> NodeLets(Asked asked, string userId)
        =>
        [
            string.Join("\n", asked.Words.Select((word, index) => $"let WordVector{index + 1} = dynamic({word.Vector});")),
            $"let OwnTurns = materialize({OwnTurns(userId)});",
            $"let BronzeNodes = materialize({EveTables.Nodes} | where TranscriptId in (OwnTurns){ExcludedWordsTable.LeaveOut("NodeId")}",
            $"{InOneTurn});",
            $"let BetterNodes = materialize(union {Current(EveTables.GoldNodes, "GoldNodeId", 0, userId)}, {Current(EveTables.SilverNodes, "SilverNodeId", 1, userId)});",
            "let NodeWords = materialize(union (BronzeNodes | distinct Words), (BetterNodes | distinct Words) | distinct Words);",
            $"let Near = materialize({EveTables.EntityVectors} | where Entity in (NodeWords)",
            $"| project Entity, {string.Join(", ", Numbers(asked).Select(at => $"W{at} = round(coalesce(series_cosine_similarity(Embedding, WordVector{at}), 0.0), 4)"))}",
            $"| summarize {string.Join(", ", Numbers(asked).Select(at => $"W{at} = max(W{at})"))} by Entity);",
        ];

    // The nodes close enough to a word, a row for each tier a node stands in, with how close it is to every word. It is a read of its own, before the memories':
    // Data Explorer plans a kept name again wherever it is used, and every word's whole vector was planned with it. platform-a-kept-name-is-still-unfolded-wherever-it-is-used
    public static string MatchedQuery(Asked asked, string userId)
        => string.Join("\n",
            [
                .. NodeLets(asked, userId),
                $"let Matched = materialize(Near | where {string.Join(" or ", Numbers(asked).Select(at => $"W{at} >= {Bar(asked)}"))});",
                "let Better = materialize(BetterNodes | where Words in ((Matched | project Entity)));",
                // Each better node with the Bronze words it was made from, and each Bronze one with how often it was said with no better node made of it.
                $"union (BronzeNodes | where Words in ((Matched | project Entity)) {NotTaken("Better")} | summarize Said = count() by Words | extend NodeTier = 2, Behind = dynamic([])),",
                "  (Better | mv-expand Behind = BronzeNodeIds to typeof(string) | summarize Behind = make_set(tostring(split(Behind, \"|\")[2])) by Words, NodeTier = Tier | extend Said = tolong(0))",
                $"| join kind=inner Matched on $left.Words == $right.Entity | project {PathColumn} = pack_array(\"node\", Words, NodeTier, Said, Behind, {string.Join(", ", Numbers(asked).Select(at => $"W{at}"))})",
            ]);

    // The nodes a prompt's words matched, as that read gave them.
    public sealed record Matches(Asked Asked, IReadOnlyList<JsonObject> Rows)
    {
        public IReadOnlyList<(string Node, string Tier, IReadOnlyList<double> Scores, int Said, IReadOnlyList<string> Behind)> Nodes { get; } =
            Rows.Select(row => All(row[PathColumn])).Where(line => line.Count > 0 && line[0]!.ToString() == "node")
                .Select(node => (node[1]!.ToString(), NodeRecall.Tier(node[2]?.ToString()), (IReadOnlyList<double>)node.Skip(5).Select(Score).ToList(), (int)Score(node[3]), (IReadOnlyList<string>)All(node[4]).Select(word => word!.ToString()).ToList())).ToList();

        // Each matched node once, whatever tiers it stands in, with whether each child's own words are close to it.
        public IReadOnlyList<(string Node, IReadOnlyList<bool> Children)> Names
            => Nodes.GroupBy(node => node.Node, StringComparer.Ordinal)
                .Select(same => (same.Key, (IReadOnlyList<bool>)Asked.Children.Select(words => words.Any(word => same.First().Scores[word] >= Asked.Bar)).ToList())).ToList();
    }

    // Before any memory is read: where each matched node leads, and which children it leads there for.
    public static string[] LedLets(Matches matches, string userId)
    {
        var names = matches.Names;
        string named = string.Join(", ", names.Select(name => KustoText.Quote(name.Node)));
        bool children = matches.Asked.Children.Count > 0;
        return
        [
            .. children ? [$"let Matched = datatable(Words: string{string.Concat(matches.Asked.Children.Select((_, child) => $", C{child + 1}: long"))})[{string.Join(", ", names.Select(name => $"{KustoText.Quote(name.Node)}{string.Concat(name.Children.Select(close => close ? ", 1" : ", 0"))}"))}];"] : (string[])[],
            // In one read: a better node's row for each chunk it leads to, and one for each saying it was made from, which cancels the Bronze row of that saying.
            $"let {LedNodes} = materialize(union ({EveTables.Nodes} | where NodeId in ({named}) and TranscriptId in (({OwnTurns(userId)})){ExcludedWordsTable.LeaveOut("NodeId")}",
            $"  | project Words = NodeId, NodeTier = 2, TranscriptId, {TheirSide}, Key = \"\", Taken = false),",
            $"  (union {Current(EveTables.GoldNodes, "GoldNodeId", 0, userId, $" and Words in ({named})")}, {Current(EveTables.SilverNodes, "SilverNodeId", 1, userId, $" and Words in ({named})")}",
            "  | mv-expand Key = array_concat(ChunkIds, BronzeNodeIds) to typeof(string)",
            $"  | project Words = iff({IsSaying}, tostring(split(Key, \"|\")[2]), Words), NodeTier = iff({IsSaying}, 2, Tier), TranscriptId = tostring(split(Key, \"|\")[0]), Theirs = {IsSaying}, Key = iff({IsSaying}, \"\", Key), Taken = {IsSaying})",
            $"  | summarize Takes = countif(Taken) by Words, NodeTier, TranscriptId, Theirs, Key | where Takes == 0{(children ? " | join kind=inner Matched on Words" : string.Empty)});",
        ];
    }

    private static string Bar(Asked asked) => asked.Bar.ToString("0.####", CultureInfo.InvariantCulture);

    // The column that says a child's own words led there, one for each child of a prompt that was split.
    private static string Flags(Asked asked) => string.Concat(asked.Children.Select((_, child) => $", C{child + 1}"));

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

    // What takes the place of scoring every memory: those standing on a chunk of a matched node. A Bronze node's chunks are those of its own turn and side that
    // say its word, as Silver Node keeps them. Gold and Silver are scored only once it is known which were led to, since reading every one's vector was a
    // third of a short prompt's wait. A child is scored against the memories its own words led to and no others, so its every other score is empty.
    public static string[] PulledLets(Asked asked, IReadOnlyList<string> scores, string closeness)
        =>
        [
            $"let Leads = materialize(union (Bronze | project Key = tostring(Evidence[0]), TranscriptId = tostring(TurnIds[0]), Chunk | extend Theirs = tostring(split(Key, \"|\")[1]) == \"{TranscriptLanes.UserSummaryAuthor}\"",
            $"    | join kind=inner ({LedNodes} | where NodeTier == 2) on TranscriptId, Theirs | where Chunk has Words | project Words, NodeTier, Key{Flags(asked)}),",
            $"  ({LedNodes} | where NodeTier < 2 | project Words, NodeTier, Key{Flags(asked)}) | distinct Words, NodeTier, Key{Flags(asked)});",
            // By its place in the read too, since two memories can be alike to the letter and both were scored.
            $"let {Led} = materialize(union Bronze, Refined | serialize Place = row_number()",
            "| mv-expand Key = Evidence to typeof(string) | join kind=inner Leads on Key",
            // A Bronze memory with a better one made from it is not pulled beside it: both stand on its chunk, and the first of a chunk is the best.
            "| sort by Key asc, Tier asc | extend Best = row_rank_dense(Tier, Key != prev(Key)) | where Tier < 2 or Best == 1",
            $"| summarize arg_max(Tier, Position, Chunk, Kind, Created, Evidence, TurnIds, Entity, Silvers, {string.Join(", ", scores)}), Nodes = make_set(strcat(NodeTier, \"|\", Words)){string.Concat(asked.Children.Select((_, child) => $", C{child + 1} = max(C{child + 1})"))} by Place);",
            $"let Close = {EveTables.EntityVectors} | where Entity in (({Led} | where Tier < 2 | distinct Entity))",
            $"| project Entity, {closeness} | summarize {string.Join(", ", scores.Select(score => $"Near{score} = max({score})"))} by Entity;",
            // One with no vector is left out, as it is where every memory is scored.
            $"let {Held} = materialize({Led} | lookup kind=leftouter Close on Entity | where Tier == 2 or isnotnull(Near{scores[0]})",
            $"| project MemoryId = hash(strcat(Tier, \"|\", Chunk, \"|\", Created, \"|\", tostring(Evidence))), Tier, Chunk, Kind, Created, Evidence, TurnIds, Silvers, Position = iff(Tier == 2, Position, 0), Nodes, {string.Join(", ", scores.Select(score => $"{score} = iff(Tier == 2, {score}, Near{score})"))}{Flags(asked)});",
            $"let {Pulled} = {Held}{string.Concat(asked.Children.Select((_, child) => $"{(child == 0 ? " | extend " : ", ")}P{child + 1} = iff(C{child + 1} == 1, P{child + 1}, real(null))"))} | project-away MemoryId, Nodes{Flags(asked)};",
        ];

    // The rows the pile carries beside its memories: each matched node's memories, the closest few with a count of all.
    // Each is scored by the child it is closest to. Each memory is a bag, since a list of packed arrays was not read back as arrays when it was tried.
    public static string[] PathLets(Asked asked)
        =>
        [
            $"let Pulls = {Held} | project MemoryId, Tier, Chunk, Nodes, Silvers, Bronzes = array_length(Evidence), Closest = {(asked.Children.Count == 0 ? "P1" : $"max_of({string.Join(", ", Enumerable.Range(1, asked.Children.Count).Select(child => $"P{child}"))})")}, Key = iff(Tier == 2, tostring(Evidence[0]), strcat(Tier, \"|\", MemoryId))",
            "| mv-expand Node = Nodes to typeof(string) | extend NodeTier = tolong(substring(Node, 0, 1)), Words = substring(Node, 2)",
            "| order by Words asc, NodeTier asc, Closest desc | extend Place = row_number(1, Words != prev(Words) or NodeTier != prev(NodeTier))",
            $"| summarize Count = count(), Kept = make_list_if(bag_pack(\"key\", Key, \"tier\", Tier, \"words\", substring(Chunk, 0, {(RecallPath.MostCharactersKept + 1).ToString(CultureInfo.InvariantCulture)}), \"score\", Closest, \"silver\", Silvers, \"bronze\", Bronzes), Place <= {RecallPath.MostChunksKept.ToString(CultureInfo.InvariantCulture)}) by Words, NodeTier;",
            $"let {PathRows} = Pulls | project {PathColumn} = pack_array(\"pull\", Words, NodeTier, Count, Kept);",
        ];

    private static double Score(JsonNode? value) => double.Parse(value!.ToString(), CultureInfo.InvariantCulture);

    // A Bronze chunk stands on itself alone and takes no other's place.
    private static MemoriesByTier InPlaceOf(JsonNode chunk)
        => Tier(chunk["tier"]?.ToString()) == ChunkTiers.Bronze ? MemoriesByTier.None : new(Count(chunk["silver"]), Count(chunk["bronze"]));

    private static int Count(JsonNode? value) => int.TryParse(value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) ? count : 0;

    private static JsonArray All(JsonNode? value) => value as JsonArray ?? (value?.ToString() is { } text && text.StartsWith('[') ? JsonNode.Parse(text) as JsonArray : null) ?? [];

    // What the matched nodes and those rows say, as a turn keeps it.
    public static RecallPath ReadPath(Matches matches, IReadOnlyList<JsonObject> rows)
        => new(
            matches.Asked.Words.Select((word, index) => new PathWord(word.Word, matches.Nodes.Where(node => node.Scores[index] >= matches.Asked.Bar).OrderByDescending(node => node.Scores[index])
                .Select(node => new PathNode(node.Node, node.Tier, node.Scores[index], node.Said, node.Behind)).ToList())).ToList(),
            rows.Select(row => All(row[PathColumn])).Where(line => line.Count > 0).Select(pull => new PathPull(pull[1]!.ToString(), Tier(pull[2]?.ToString()),
                All(pull[4]).Select(chunk => new PathChunk(chunk!["key"]!.ToString(), Tier(chunk["tier"]?.ToString()), chunk["words"]!.ToString(), Score(chunk["score"])) { InPlaceOf = InPlaceOf(chunk) }).ToList(), (int)Score(pull[3]))).ToList());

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
