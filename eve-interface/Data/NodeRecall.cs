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

    // The matched nodes with the turns and chunks each leads to, and the memories those led to, each on one row with every node that led there: first
    // with Bronze alone scored, then all of them.
    public const string LedNodes = "LedNodes";
    public const string Led = "Led";

    public const string PathColumn = "Path";

    // The nearest nodes shown for each word, matched or not, so a line between them can be chosen by eye.
    public const int MostShown = 12;

    // How many nodes would match at each of these, beside the one in use.
    public static readonly IReadOnlyList<double> CountedAt = [0.5, 0.6, 0.7, 0.8, 0.9];

    // The page's rules and no other. Its previously created chunks leave out the message itself, and reading the closest first changes nothing that is packed.
    public static readonly IReadOnlyList<RecallRule> PageRules =
        [RecallRules.CosineSimilarity, RecallRules.Bar, RecallRules.StandsOut, RecallRules.MostPacked, RecallRules.PurerFirst, RecallRules.Hides, RecallRules.NotItself, RecallRules.ClosestRead, RecallRules.IgnoreFigurative,
        RecallRules.EachPart, RecallRules.OnceOnly, RecallRules.TurnedDown];

    // The words of a prompt that have a vector, each once, and how close a node must be to one of them.
    public sealed record Asked(IReadOnlyList<(string Word, string Vector)> Words, double Bar)
    {
        public static Asked Of(IEnumerable<PromptWord> words, double bar)
            => new(words.Where(word => word.Embedding is JsonArray { Count: > 0 }).GroupBy(word => word.Noun, StringComparer.Ordinal)
                .Select(same => (same.Key, RecallQueries.Shortened(same.First().Embedding!.AsArray()))).ToList(), Math.Clamp(bar, 0, 1));

        // The words of each child a prompt was split into, by their places in Words; none for a prompt that is its own only child.
        public IReadOnlyList<IReadOnlyList<int>> Children { get; init; } = [];

        // Where the Bronze nodes are read from.
        public BronzeRows Rows { get; init; } = BronzeRows.Dictionaries;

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

    private static string Scores(Asked asked) => string.Join(", ", Numbers(asked).Select(at => $"W{at}"));

    private static IEnumerable<int> Numbers(Asked asked) => Enumerable.Range(1, asked.Words.Count);

    private static string Current(string table, string id, int tier, string userId, string named = "")
        => $"({table} | where UserId == {KustoText.Quote(userId)} | summarize arg_max(Made, IsCurrent, Words, ChunkIds, BronzeNodeIds) by {id} | where IsCurrent{named} | project Tier = {tier}, Words, ChunkIds, BronzeNodeIds)";

    // Read from Chunks, since a turn with none leads to no memory, and a prompt kept before its answer has chunks and no row in Transcripts.
    private static string OwnTurns(string userId) => $"{EveTables.Chunks} | where UserId == {KustoText.Quote(userId)} | distinct TranscriptId";

    // Such an id among a better node's keys, where a chunk's names the summary's side instead.
    private static string IsSaying => $"Key contains_cs \"|{TranscriptLanes.UserAuthor}|\"";

    private static string InOneTurn => $"| distinct Words = NodeId, TranscriptId, {TheirSide}";

    private static string TheirSide => $"Theirs = isempty(Author) or Author =~ \"{TranscriptLanes.UserAuthor}\"";

    // The person's nodes, Gold, Silver and Bronze, and how close each one's words are to each word asked. A Bronze node is a word in one turn of theirs, said by either side.
    private static IEnumerable<string> NodeLets(Asked asked, string userId)
        =>
        [
            string.Join("\n", asked.Words.Select((word, index) => $"let WordVector{index + 1} = dynamic({word.Vector});")),
            $"let OwnTurns = materialize({OwnTurns(userId)});",
            $"let SaidNodes = materialize({asked.Rows.Nodes(theirs: "TranscriptId in (OwnTurns)")}{NodeJudging.StandingWords}",
            $"{InOneTurn});",
            $"let GoldNow = materialize({EveTables.GoldNodes} | where UserId == {KustoText.Quote(userId)} | summarize arg_max(Made, IsCurrent, Words, BronzeNodeIds, SilverNodeIds) by GoldNodeId | where IsCurrent);",
            // A Silver node a Gold one holds is that Gold's own: it goes by the Gold's name, in Home, and brings it the word it was said by, in Behind. Gold holds all its Silver does, since nothing is added to a kept Silver node.
            "let BetterNodes = materialize(union (GoldNow | project Tier = 0, Home = Words, Behind = \"\", Words, BronzeNodeIds),",
            $"  ({EveTables.SilverNodes} | where UserId == {KustoText.Quote(userId)} | summarize arg_max(Made, IsCurrent, Words, BronzeNodeIds) by SilverNodeId | where IsCurrent",
            "  | lookup kind=leftouter (GoldNow | mv-expand SilverNodeId = SilverNodeIds to typeof(string) | summarize Held = take_any(Words) by SilverNodeId) on SilverNodeId",
            "  | project Tier = iff(isempty(Held), 1, 0), Home = iff(isempty(Held), Words, Held), Behind = iff(isempty(Held), \"\", Words), Words, BronzeNodeIds));",
            "let NodeWords = materialize(union (SaidNodes | distinct Words), (BetterNodes | distinct Words) | distinct Words);",
            $"let Near = materialize({EveTables.EntityVectors} | where Entity in (NodeWords)",
            $"| project Entity, {string.Join(", ", Numbers(asked).Select(at => $"W{at} = round(coalesce(series_cosine_similarity(Embedding, WordVector{at}), 0.0), 4)"))}",
            $"| summarize {string.Join(", ", Numbers(asked).Select(at => $"W{at} = max(W{at})"))} by Entity);",
        ];

    // The nodes close enough to a word, a row for each tier a node stands in, with how close it is to every word. It is a read of its own, before the memories':
    // Data Explorer plans a kept name again wherever it is used, and every word's whole vector was planned with it. platform-a-kept-name-is-still-unfolded-wherever-it-is-used
    public static string MatchedQuery(Asked asked, string userId)
    {
        string close = $"({string.Join(" or ", Numbers(asked).Select(at => $"W{at} >= {Bar(asked)}"))})";
        return string.Join("\n",
            [
                .. NodeLets(asked, userId),
                // Each node with the sayings it stands on, in one read since the closeness is worked out again wherever it is named. What eve said is keyed by her side, which no better node is made from.
                $"union (SaidNodes | project Words, Home = Words, NodeTier = 2, Behind = \"\", Keys = pack_array(strcat(TranscriptId, iff(Theirs, \"|{TranscriptLanes.UserAuthor}|\", \"|{TranscriptLanes.EveAuthor}|\"), Words))),",
                "  (BetterNodes | project Words, Home, NodeTier = Tier, Behind, Keys = BronzeNodeIds)",
                $"| lookup kind=leftouter Near on $left.Words == $right.Entity | where NodeTier < 2 or {close} | mv-expand Key = Keys to typeof(string)",
                // A better node is as close as the closest word it goes by, its Silver's among them, so one renamed is still found by what it was called.
                $"| summarize {string.Join(", ", Numbers(asked).Select(at => $"W{at} = max(W{at})"))}, Sayings = make_set(strcat(Behind, \"|\", Key)) by Words = Home, NodeTier | where {close}",
                "| mv-expand Each = Sayings to typeof(string) | parse Each with Behind \"|\" Key",
                // A better node has a row for each saying behind it and a Bronze one a row for each saying, so sorted by the saying a taken one stands right under what took it.
                // Once a better node matches, those are left to it. decision-recall-uses-only-what-the-recall-rule-set-shows
                "| sort by Key asc, NodeTier asc | where not(NodeTier == 2 and Key == prev(Key))",
                // Each better node with the words it was made from, a Silver node's before the Bronze one's, and each Bronze one with how often it was said with no better node made of it.
                $"| summarize Said = countif(NodeTier == 2), Behind = make_set_if(strcat(Behind, \"|\", tostring(split(Key, \"|\")[2])), NodeTier < 2) by Words, NodeTier, {Scores(asked)}",
                $"| project {PathColumn} = pack_array(\"node\", Words, NodeTier, Said, Behind, {Scores(asked)})",
            ]);
    }

    // The nodes a prompt's words matched, as that read gave them.
    public sealed record Matches(Asked Asked, IReadOnlyList<JsonObject> Rows)
    {
        public IReadOnlyList<(string Node, string Tier, IReadOnlyList<double> Scores, int Said, IReadOnlyList<string> Behind, IReadOnlyList<PathSilver> Silver)> Nodes { get; } =
            Rows.Select(row => All(row[PathColumn])).Where(line => line.Count > 0 && line[0]!.ToString() == "node").Select(node =>
            {
                var behind = All(node[4]).Select(pair => pair!.ToString().Split('|', 2)).Select(pair => (Silver: pair.Length == 2 ? pair[0] : string.Empty, Bronze: pair[^1])).ToList();
                return (node[1]!.ToString(), NodeRecall.Tier(node[2]?.ToString()), (IReadOnlyList<double>)node.Skip(5).Select(Score).ToList(), (int)Score(node[3]), (IReadOnlyList<string>)behind.Select(each => each.Bronze).Distinct(StringComparer.Ordinal).ToList(),
                    (IReadOnlyList<PathSilver>)behind.Where(each => each.Silver.Length > 0).GroupBy(each => each.Silver, StringComparer.Ordinal).Select(same => new PathSilver(same.Key, same.Select(each => each.Bronze).ToList())).ToList());
            }).ToList();

        // Each matched node once in its tier, with whether each child's own words are close to it.
        public IReadOnlyList<(string Node, int Rank, IReadOnlyList<bool> Children)> Names
            => Nodes.Select(node => (node.Node, Rank(node.Tier), (IReadOnlyList<bool>)Asked.Children.Select(words => words.Any(word => node.Scores[word] >= Asked.Bar)).ToList())).ToList();
    }

    private static int Rank(string tier) => tier switch { ChunkTiers.Gold => 0, ChunkTiers.Silver => 1, _ => 2 };

    // Before any memory is read: where each matched node leads, and which children it leads there for.
    public static string[] LedLets(Matches matches, string userId)
    {
        var names = matches.Names;
        string named = string.Join(", ", names.Select(name => name.Node).Distinct(StringComparer.Ordinal).Select(KustoText.Quote));
        // One word can be matched in one tier and not in another, where only a better node's other name was close.
        string tiered = string.Join(", ", names.Select(name => KustoText.Quote($"{name.Rank.ToString(CultureInfo.InvariantCulture)}|{name.Node}")));
        bool children = matches.Asked.Children.Count > 0;
        return
        [
            .. matches.Asked.Rows.ByPrompt ? [OwnWordsLet(names.Where(name => name.Rank == 2).Select(name => name.Node), matches.Asked.Rows.Person)] : (string[])[],
            .. children ? [$"let Matched = datatable(Words: string, NodeTier: int{string.Concat(matches.Asked.Children.Select((_, child) => $", C{child + 1}: long"))})[{string.Join(", ", names.Select(name => $"{KustoText.Quote(name.Node)}, {name.Rank.ToString(CultureInfo.InvariantCulture)}{string.Concat(name.Children.Select(close => close ? ", 1" : ", 0"))}"))}];"] : (string[])[],
            // In one read: a better node's row for each chunk it leads to, and one for each saying it was made from, which cancels the Bronze row of that saying.
            $"let {LedNodes} = materialize(union ({matches.Asked.Rows.Nodes(which: $"NodeId in ({named})", theirs: $"TranscriptId in (({OwnTurns(userId)}))")}{ExcludedWordsTable.LeaveOut("NodeId")}",
            $"  | project Words = NodeId, NodeTier = 2, TranscriptId, {TheirSide}, Key = \"\", Taken = false),",
            $"  (union {Current(EveTables.GoldNodes, "GoldNodeId", 0, userId, $" and Words in ({named})")}, {Current(EveTables.SilverNodes, "SilverNodeId", 1, userId, $" and Words in ({named})")}",
            "  | mv-expand Key = array_concat(ChunkIds, BronzeNodeIds) to typeof(string)",
            $"  | project Words = iff({IsSaying}, tostring(split(Key, \"|\")[2]), Words), NodeTier = iff({IsSaying}, 2, Tier), TranscriptId = tostring(split(Key, \"|\")[0]), Theirs = {IsSaying}, Key = iff({IsSaying}, \"\", Key), Taken = {IsSaying})",
            $"  | summarize Takes = countif(Taken) by Words, NodeTier, TranscriptId, Theirs, Key | where Takes == 0 and strcat(NodeTier, \"|\", Words) in ({tiered}){(children ? " | join kind=inner Matched on Words, NodeTier" : string.Empty)});",
        ];
    }

    // The words each matched Bronze node is looked for by where no memory of its turn says its name, in every form, by BronzeNodeMaking's rule.
    private static string OwnWordsLet(IEnumerable<string> nodes, string person)
        => $"let OwnWords = datatable(Words: string, Place: int, Form: string)[{string.Join(", ", nodes.Distinct(StringComparer.Ordinal).SelectMany(node => BronzeNodeMaking.OwnWords(node, person).SelectMany((forms, place) => forms.Select(form => $"{KustoText.Quote(node)}, {place.ToString(CultureInfo.InvariantCulture)}, {KustoText.Quote(form)}"))))}];";

    // Which memories of its turn a Bronze node leads to: those that say its name, and while the prompt's names are read, where none does, those that say the most of its own words, as BronzeNodeMaking.ChunksOf has it.
    private static string[] SayingIt(Asked asked)
        => !asked.Rows.ByPrompt ? [$" | where Chunk has Words | project Words, NodeTier, Key{Flags(asked)}),"]
            :
            [
                string.Empty,
                "    | lookup kind=leftouter OwnWords on Words",
                $"    | summarize Named = countif(Chunk has Words), Held = count_distinctif(Place, isnotempty(Form) and Chunk has Form) by Words, NodeTier, TranscriptId, Theirs, Key{Flags(asked)}",
                $"    | extend Held = iff(Named > 0, {NamedWhole}, Held) | where Held > 0 | sort by Words asc, TranscriptId asc, Theirs asc, Held desc",
                $"    | extend Nearest = row_rank_dense(Held, Words != prev(Words) or TranscriptId != prev(TranscriptId) or Theirs != prev(Theirs)) | where Nearest == 1 | project Words, NodeTier, Key{Flags(asked)}),",
            ];

    // More words than any name has, so a memory that says the name whole comes before one that says its words.
    private const string NamedWhole = "1000";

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

    // Only the memories standing on a chunk of a matched node, a child's against its own words' alone, so its every other score is empty. Gold and Silver
    // are scored once it is known which were led to, since reading every one's vector was a third of a short prompt's wait.
    public static string[] PulledLets(Asked asked, IReadOnlyList<string> scores, string closeness, string userId)
        =>
        [
            // What silver called no thing leads nowhere, and is left out here since the nodes led to are planned again at each of their dozen uses.
            $"let Leads = materialize(union (Bronze | project Key = tostring(Evidence[0]), TranscriptId = tostring(TurnIds[0]), Chunk | extend Theirs = tostring(split(Key, \"|\")[1]) == \"{TranscriptLanes.UserSummaryAuthor}\"",
            string.Join("\n", SayingIt(asked).Select((line, at) => at == 0 ? $"    | join kind=inner ({LedNodes} | where NodeTier == 2 {NodeJudging.LeaveOutSaid("Words")}) on TranscriptId, Theirs{line}" : line)),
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
            $"{Led} | lookup kind=leftouter Close on Entity | where Tier == 2 or isnotnull(Near{scores[0]})",
            // A line silver turned down comes back by no node, a better one among them; the better memory made of it stands. It is left out last, where it is planned only once.
            // decision-silver-controls-the-quality-of-bronze
            $"| extend Key = iff(Tier == 2, tostring(Evidence[0]), \"\"), ChunkText = trim(@\"\\s+\", Chunk) | join kind=leftanti ({TurnedDownLines.InForce(userId)}) on Key, ChunkText",
            $"| project MemoryId = hash(strcat(Tier, \"|\", Chunk, \"|\", Created, \"|\", tostring(Evidence))), Tier, Chunk, Kind, Created, Evidence, TurnIds, Silvers, Position = iff(Tier == 2, Position, 0), Nodes, {string.Join(", ", scores.Select(score => $"{score} = iff(Tier == 2, {score}, Near{score})"))}{Flags(asked)}",
        ];

    // One memory the matched nodes led to, with its score by each child, empty for a child whose own words did not lead there.
    private sealed record PulledMemory(JsonObject Row, int Tier, double Closest, IReadOnlyList<double?> Scores)
    {
        public string Key => Tier == 2 ? All(Row["Evidence"])[0]!.ToString() : $"{Tier}|{Row["MemoryId"]}";

        public PathChunk Shown => new(Key, NodeRecall.Tier(Tier.ToString(CultureInfo.InvariantCulture)), Text is { Length: > RecallPath.MostCharactersKept } ? Text[..(RecallPath.MostCharactersKept + 1)] : Text, Closest)
        {
            // A Bronze chunk stands on itself alone and takes no other's place.
            InPlaceOf = Tier == 2 ? MemoriesByTier.None : new(Count(Row["Silvers"]), All(Row["Evidence"]).Count),
        };

        private string Text => Row["Chunk"]?.ToString() ?? string.Empty;
    }

    private static PulledMemory Pulled(JsonObject row, int children, int scores)
    {
        var each = Enumerable.Range(1, scores).Select(at => Score(row[$"P{at}"])).ToList();
        return new(row, Count(row["Tier"]), each.Max(), each.Select((score, at) => children == 0 || Count(row[$"C{at + 1}"]) == 1 ? score : (double?)null).ToList());
    }

    // The memories that read gave, in the shape the pile has: how every score spread, the closest of them, and the path that led there. Worked out here since
    // each use of the memories' name in the query planned the whole search again. platform-a-kept-name-is-still-unfolded-wherever-it-is-used
    public static (IReadOnlyList<ChunkCandidate> Chunks, IReadOnlyList<ScoreSpread> Spreads, RecallPath Path) ReadPulled(Matches matches, IReadOnlyList<JsonObject> rows, int scores, bool closestAlone)
    {
        var pulled = rows.Select(row => Pulled(row, matches.Asked.Children.Count, scores)).ToList();
        var spreads = pulled.Count == 0 ? [] : Enumerable.Range(0, scores).Select(at => Spread(pulled.Select(memory => memory.Scores[at]).OfType<double>().ToList())).ToList();
        // Gold and Silver are numbered after the cut, so a number never runs past its tier's; the most said comes first, which settles a tie.
        var kept = pulled.Select(memory => (Memory: memory, Best: memory.Scores.Max(score => score ?? 0))).OrderByDescending(each => each.Best).Take(closestAlone ? ChunkRecall.MostShown * scores : int.MaxValue)
            .Select(each => (each.Memory, Turns: All(each.Memory.Row["TurnIds"]), Said: ChunkRecall.Said(each.Memory.Row["Created"])))
            .OrderByDescending(each => each.Turns.Count).ThenByDescending(each => each.Said).Select((each, at) => new ChunkCandidate(
                each.Turns.LastOrDefault()?.ToString() ?? string.Empty,
                each.Memory.Tier switch { 0 => ChunkRecall.GoldPositions + at + 1, 1 => ChunkRecall.SilverPositions + at + 1, _ => Count(each.Memory.Row["Position"]) },
                each.Said,
                (each.Memory.Row["Chunk"]?.ToString() ?? string.Empty).Trim(),
                each.Memory.Row["Kind"]?.ToString() is { Length: > 0 } kind ? kind : ChunkKinds.Fact,
                each.Memory.Scores.Select(score => score ?? 0).ToArray())
            {
                Evidence = All(each.Memory.Row["Evidence"]).Select(key => key!.ToString()).ToArray(),
                TurnIds = each.Memory.Tier == 2 ? [] : each.Turns.Select(id => id!.ToString()).ToArray(),
            }).Where(chunk => chunk.Chunk.Length > 0).ToArray();
        return (kept, spreads, new RecallPath(PathWords(matches), PathPulls(pulled, matches)) { NodeLine = matches.Asked.Bar });
    }

    // The mean and deviation are of every score, before the low ones go. decision-recall-uses-only-what-the-recall-rule-set-shows
    private static ScoreSpread Spread(IReadOnlyList<double> scores)
    {
        double mean = scores.Count == 0 ? 0 : scores.Average();
        return new(scores.Count, mean, scores.Count == 0 ? 0 : Math.Sqrt(scores.Average(score => (score - mean) * (score - mean))));
    }

    // Each matched node's memories, the closest few with a count of all; each is scored by the child it is closest to.
    private static List<PathPull> PathPulls(IReadOnlyList<PulledMemory> pulled, Matches matches)
        => pulled.SelectMany(memory => Leading(All(memory.Row["Nodes"]).Select(node => node!.ToString()).ToList(), matches).Select(node => (Node: node, Memory: memory))).GroupBy(each => each.Node, StringComparer.Ordinal)
            .OrderBy(node => node.Key[2..], StringComparer.Ordinal).ThenBy(node => node.Key, StringComparer.Ordinal)
            .Select(node => new PathPull(node.Key[2..], Tier(node.Key[..1]), node.OrderByDescending(each => each.Memory.Closest).Take(RecallPath.MostChunksKept).Select(each => each.Memory.Shown).ToList(), node.Count())).ToList();

    // The nodes a memory is shown under: a Silver word that stands behind a Gold which led to it too is that Gold's.
    private static IEnumerable<string> Leading(IReadOnlyList<string> nodes, Matches matches)
    {
        var behind = matches.Nodes.Where(node => node.Tier == ChunkTiers.Gold && nodes.Contains($"0|{node.Node}", StringComparer.Ordinal)).SelectMany(node => node.Silver).Select(silver => $"1|{silver.Word}").ToHashSet(StringComparer.Ordinal);
        return nodes.Where(node => !behind.Contains(node));
    }

    private static double Score(JsonNode? value) => double.Parse(value!.ToString(), CultureInfo.InvariantCulture);

    private static int Count(JsonNode? value) => int.TryParse(value?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) ? count : 0;

    private static JsonArray All(JsonNode? value) => value as JsonArray ?? (value?.ToString() is { } text && text.StartsWith('[') ? JsonNode.Parse(text) as JsonArray : null) ?? [];

    // The nodes each word matched, closest first.
    private static List<PathWord> PathWords(Matches matches)
        => matches.Asked.Words.Select((word, index) => new PathWord(word.Word, matches.Nodes.Where(node => node.Scores[index] >= matches.Asked.Bar).OrderByDescending(node => node.Scores[index])
            .Select(node => new PathNode(node.Node, node.Tier, node.Scores[index], node.Said, node.Behind, node.Silver)).ToList())).ToList();

    // Each word's nearest nodes, Gold first on a tie, with how many nodes stand at each line.
    public static string NearestQuery(Asked asked, string userId)
        => string.Join("\n",
            [
                .. NodeLets(asked, userId),
                "let AllNodes = materialize(union (SaidNodes | distinct Words | extend Home = Words, Tier = 2), (BetterNodes | distinct Words, Home, Tier) | join kind=inner Near on $left.Words == $right.Entity",
                $"| summarize {string.Join(", ", Numbers(asked).Select(at => $"W{at} = max(W{at})"))} by Words = Home, Tier);",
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
