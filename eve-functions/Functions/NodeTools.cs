using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Silver nodes made from a turn as it lands, by follow_bronze, and Silver and Gold nodes made by hand from a named handful, which write only when told to; and all of them read back with
// everything behind them. The clock makes Gold nodes too, once Gold Nodes On A Schedule is on. decision-silver-and-gold-nodes-are-versions-with-their-whole-lineage
public sealed partial class NodeTools
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, ModelPrompt, string, IReadOnlyList<string>, CancellationToken, Task<(string Text, string Error, long InputTokens, long OutputTokens)>> _ask;
    private readonly Func<ModelJob, CancellationToken, Task<string>> _modelFor;
    private readonly EmbedTexts _embed;
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task> _sendRecords;
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> _sendWhole;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> _prompts;
    private readonly ClockTries? _tries;
    private readonly Func<CancellationToken, Task<KnownNodeTypes>> _types;
    private readonly Func<CancellationToken, Task<bool>> _byPrompt;

    public NodeTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query,
        Func<string, ModelPrompt, string, IReadOnlyList<string>, CancellationToken, Task<(string Text, string Error, long InputTokens, long OutputTokens)>> ask, Func<ModelJob, CancellationToken, Task<string>> modelFor, EmbedTexts embed,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task> sendRecords, Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> sendWhole, Func<DateTimeOffset>? now = null,
        Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>>? prompts = null, ClockTries? tries = null,
        Func<CancellationToken, Task<KnownNodeTypes>>? types = null, Func<CancellationToken, Task<bool>>? byPrompt = null)
    {
        _byPrompt = byPrompt ?? (static _ => Task.FromResult(false));
        _types = types ?? (static _ => Task.FromResult(KnownNodeTypes.BuiltWith));
        _tries = tries;
        _query = query;
        _ask = ask;
        _modelFor = modelFor;
        _embed = embed;
        _sendRecords = sendRecords;
        _sendWhole = sendWhole;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _prompts = prompts ?? (static _ => Task.FromResult<IReadOnlyList<PromptTable.Version>>([]));
    }

    // What was said in some turns, and how a thing is found in it.
    private sealed record Heard(IReadOnlyDictionary<string, string> Prompts, BronzeRows Rows)
    {
        public static Heard Nothing { get; } = new(new Dictionary<string, string>(), BronzeRows.Dictionaries);

        public string Sayings(IReadOnlyList<string> forms, IReadOnlyList<string> turns) => NodeMaking.Sayings(forms, turns, Prompts, Rows);
    }

    // Where Bronze nodes are read from now, with the person's name only where it is needed.
    private async Task<BronzeRows> RowsAsync(string userId, CancellationToken cancellationToken)
        => !await _byPrompt(cancellationToken).ConfigureAwait(false) ? BronzeRows.Dictionaries
            : new(true, userId, (await _query(TurnSummary.PersonNameQuery(userId), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("Name")).FirstOrDefault() ?? string.Empty);

    // What one making of Silver came to: the nodes, the words found to be no thing and what of the replies could not be read, or why there is none of it.
    private sealed record SilverMade(IReadOnlyList<NodeTiers.SilverNode> Nodes, IReadOnlyList<NodeJudging.NodeVerdict> Verdicts, Heard Prompts, string Model, long InputTokens, long OutputTokens, IReadOnlyList<string> Problems, string Failure)
    {
        // What each prompt did, for the rows kept beside the nodes.
        public IReadOnlyList<PromptSteps.Row> Steps { get; init; } = [];
    }

    private static JsonObject Said(string message) => new() { ["message"] = message };

    private static JsonArray Listed(IEnumerable<string> values) => new(values.Select(value => (JsonNode)JsonValue.Create(value)!).ToArray());

    private static bool Asked(JsonObject body, string field) => body[field] is JsonValue value && value.TryGetValue(out bool yes) && yes;

    private static string? Person(JsonObject body) => GraphDrawing.Text(body, NameAskingUser.UserIdField) is { Length: > 0 } id ? id : null;

    // MCP tool: the Silver nodes the person's words in up to ten named turns would make, mistakes out and the forms of one word together, written only when write is true. Given Silver or Gold nodes in place of turns, it takes those apart where they hold more than one word.
    public async Task<JsonNode?> MakeSilverNodesAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return Said("No person was named, so no nodes are made.");
        var turns = OperationalAnswer.Strings(body, NodeMaking.TurnsField).Distinct(StringComparer.Ordinal).ToList();
        var ids = OperationalAnswer.Strings(body, NodeMaking.NodesField).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count > 0)
            return turns.Count > 0 || ids.Count > NodeMaking.MostTakenApart ? Said($"Name either turns or from 1 to {NodeMaking.MostTakenApart} Silver or Gold nodes, by id; nothing was read.")
                : await TakeApartAsync(userId, ids, Asked(body, NodeMaking.WriteField), cancellationToken).ConfigureAwait(false);
        if (turns.Count is 0 or > NodeMaking.MostTurns)
            return Said($"Name from 1 to {NodeMaking.MostTurns} turns by id; nothing was read.");

        var types = await _types(cancellationToken).ConfigureAwait(false);
        bool write = Asked(body, NodeMaking.WriteField);
        SilverMade made;
        Waiting read;
        EdgesMade edges;
        try
        {
            read = await ReadAsync(userId, turns, cancellationToken).ConfigureAwait(false);
            made = await SilverAsync(userId, read, cancellationToken).ConfigureAwait(false);
            // Shown though Judge Edges is off, so its words can be tried, and written only while it is on.
            edges = await EdgesAsync(userId, read, made.Nodes, !write, cancellationToken).ConfigureAwait(false);
        }
        catch (SilverTools.StepFailed error)
        {
            return Said($"Nothing was made: {error.Message}");
        }
        if (made.Failure.Length > 0 && edges.Edges.Count == 0)
            return Said(made.Failure);
        string kept = "nothing was written";
        bool written = false;
        if (write && made.Nodes.Count + made.Verdicts.Count > 0)
            (written, kept) = await KeepAsync(made, cancellationToken).ConfigureAwait(false);
        if (write && edges.Edges.Count > 0 && (written || made.Failure.Length > 0))
            (written, kept) = await KeepAsync(edges, cancellationToken).ConfigureAwait(false);
        var wrong = made.Verdicts.Where(verdict => !verdict.IsThing).ToList();
        // The counts alone, since a word of a person's is theirs and Logs is read by others.
        AnswerInvoke.FailureLog?.Info($"{NodeMaking.SilverFunctionName}: {made.Nodes.Count} Silver nodes from {turns.Count} turns, {wrong.Count} words no thing, {made.Problems.Count} parts of a reply not read{edges.Told}, {kept}, on {(made.Model.Length > 0 ? made.Model : edges.Model)}", LogTypes.Function);
        return new JsonObject
        {
            ["message"] = $"{made.Nodes.Count} Silver nodes, {wrong.Count} words no thing where they were said{edges.Told}, {kept}",
            ["written"] = written,
            ["edges"] = new JsonArray(edges.Edges.Select(edge => (JsonNode)Shown(edge, read)).ToArray()),
            ["nodes"] = new JsonArray(made.Nodes.Select(node => (JsonNode)Shown(node, made.Prompts, types)).ToArray()),
            ["wrong"] = new JsonArray(wrong.Select(verdict => (JsonNode)new JsonObject
            {
                ["word"] = verdict.NodeId, ["why"] = verdict.Reason, ["turn"] = verdict.TranscriptId, ["said"] = NodeJudging.Saying(made.Prompts.Prompts.GetValueOrDefault(verdict.TranscriptId, string.Empty), verdict.NodeId),
            }).ToArray()),
            ["unread"] = Listed(made.Problems.Concat(edges.Problems)),
            ["model"] = made.Model.Length > 0 ? made.Model : edges.Model, ["inputTokens"] = made.InputTokens + edges.InputTokens, ["outputTokens"] = made.OutputTokens + edges.OutputTokens,
        };
    }

    // Kept Silver nodes that hold more than one word, taken apart by word with no model asked, and the Gold nodes they stood in. What they were stays as the versions before.
    private async Task<JsonNode?> TakeApartAsync(string userId, IReadOnlyList<string> ids, bool write, CancellationToken cancellationToken)
    {
        async Task<List<NodeTiers.SilverNode>> Named(IReadOnlyList<string> named) => (await _query(NodeMaking.SilverQuery(userId, named, [], []), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Silver).ToList();
        var nodes = await Named(ids).ConfigureAwait(false);
        var missing = ids.Except(nodes.Select(node => node.SilverNodeId), StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            var standing = (await _query(NodeMaking.GoldQuery(userId, missing, [], []), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Gold).ToList();
            var unknown = missing.Except(standing.Select(gold => gold.GoldNodeId), StringComparer.Ordinal).ToList();
            return unknown.Count > 0 ? Said($"No current Silver or Gold node of yours has the id {string.Join(" or ", unknown)}, so nothing was taken apart.")
                : nodes.Count > 0 ? Said("Name Silver nodes or Gold nodes and not both, since taking one apart changes the other; nothing was taken apart.")
                : await TakeGoldApartAsync(userId, standing, await Named(standing.SelectMany(gold => gold.SilverNodeIds).Distinct(StringComparer.Ordinal).ToList()).ConfigureAwait(false), write, cancellationToken).ConfigureAwait(false);
        }
        var golds = (await _query(NodeMaking.GoldQuery(userId, [], ids, []), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Gold).ToList();
        var behind = golds.Count == 0 ? [] : await Named(golds.SelectMany(gold => gold.SilverNodeIds).Distinct(StringComparer.Ordinal).ToList()).ConfigureAwait(false);
        var turns = nodes.SelectMany(node => node.TranscriptIds).Distinct(StringComparer.Ordinal).ToList();
        var apart = NodeMaking.TakeApart(nodes, golds, behind, await _query(NodeMaking.ChunksQuery(userId, turns), cancellationToken).ConfigureAwait(false), _now().UtcDateTime, await RowsAsync(userId, cancellationToken).ConfigureAwait(false));

        string kept = "nothing was written";
        bool written = false;
        if (write && apart.Silver.Count > 0)
            (written, kept) = await WriteAsync(apart.Silver.Select(node => SendEvent.Encode(node, SendEvent.SilverNodeKind)).Concat(apart.Gold.Concat(apart.Gone).Select(node => SendEvent.Encode(node, SendEvent.GoldNodeKind))).ToList(),
                apart.Silver.Select(node => node.Words).Concat(apart.Gold.Select(node => node.Words)), cancellationToken).ConfigureAwait(false);
        string did = $"{nodes.Count - apart.Whole.Count} Silver nodes came apart into {apart.Silver.Count}, {apart.Gold.Count} Gold nodes changed with them, {apart.Whole.Count} are one word and stay, {kept}";
        AnswerInvoke.FailureLog?.Info($"{NodeMaking.SilverFunctionName}: {did}, no model asked", LogTypes.Function);
        var types = await _types(cancellationToken).ConfigureAwait(false);
        var prompts = await PromptsAsync(userId, apart.Silver.Concat(nodes).SelectMany(node => NodeMaking.LastTurns(node.TranscriptIds)).Concat(apart.Gold.SelectMany(node => NodeMaking.LastTurns(node.TranscriptIds))), cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["message"] = did, ["written"] = written,
            ["nodes"] = new JsonArray(apart.Silver.Select(node => (JsonNode)Shown(node, prompts, types)).ToArray()),
            ["gold"] = new JsonArray(apart.Gold.Select(node => (JsonNode)Shown(node, prompts, types)).ToArray()),
            ["gone"] = Listed(apart.Gone.Select(node => node.GoldNodeId)), ["whole"] = Listed(apart.Whole),
        };
    }

    // Kept Gold nodes that hold Silver of another word, each left with its own word's alone and no model asked. No Silver changes, and what a Gold node was stays as the version before.
    private async Task<JsonNode?> TakeGoldApartAsync(string userId, IReadOnlyList<NodeTiers.GoldNode> golds, IReadOnlyList<NodeTiers.SilverNode> behind, bool write, CancellationToken cancellationToken)
    {
        var made = _now().UtcDateTime;
        var apart = golds.Select(gold => NodeMaking.TakeGoldApart(gold, behind, made)).ToList();
        var changed = apart.Where(each => each.Left.Count > 0).Select(each => each.Gold).ToList();
        var gone = apart.SelectMany(each => each.Gone).ToList();
        var left = apart.SelectMany(each => each.Left).ToList();
        string kept = "nothing was written";
        bool written = false;
        if (write && changed.Count > 0)
            (written, kept) = await WriteAsync(changed.Concat(gone).Select(node => SendEvent.Encode(node, SendEvent.GoldNodeKind)).ToList(), changed.Select(node => node.Words), cancellationToken).ConfigureAwait(false);
        string did = $"{left.Count} Silver nodes left {changed.Count} Gold nodes and stand by themselves, {golds.Count - changed.Count} are one word and stay, {kept}";
        AnswerInvoke.FailureLog?.Info($"{NodeMaking.SilverFunctionName}: {did}, no model asked", LogTypes.Function);
        var types = await _types(cancellationToken).ConfigureAwait(false);
        var prompts = await PromptsAsync(userId, left.SelectMany(node => NodeMaking.LastTurns(node.TranscriptIds)).Concat(changed.SelectMany(node => NodeMaking.LastTurns(node.TranscriptIds))), cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["message"] = did, ["written"] = written,
            ["nodes"] = new JsonArray(left.Select(node => (JsonNode)Shown(node, prompts, types)).ToArray()),
            ["gold"] = new JsonArray(changed.Select(node => (JsonNode)Shown(node, prompts, types)).ToArray()),
            ["gone"] = Listed(gone.Select(node => node.GoldNodeId)), ["whole"] = Listed(apart.Where(each => each.Left.Count == 0).Select(each => each.Gold.GoldNodeId)),
        };
    }

    // MCP tool: the Gold nodes named Silver nodes would make, every name for one thing joined, or, for a try before any Silver is kept, those named turns would.
    public async Task<JsonNode?> MakeGoldNodesAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return Said("No person was named, so no nodes are made.");
        var ids = OperationalAnswer.Strings(body, NodeMaking.NodesField).Distinct(StringComparer.Ordinal).ToList();
        var turns = OperationalAnswer.Strings(body, NodeMaking.TurnsField).Distinct(StringComparer.Ordinal).ToList();
        bool write = Asked(body, NodeMaking.WriteField);
        if (Asked(body, NodeMaking.SplitField))
            return ids.Count + turns.Count > 0 || Asked(body, GoldEdgeMaking.EdgesField) ? Said("Split looks over the Gold nodes that share a word, so name no nodes or turns with it; nothing was read.") : await JoinSplitAsync(userId, write, cancellationToken).ConfigureAwait(false);
        if (Asked(body, GoldEdgeMaking.EdgesField))
            return ids.Count + turns.Count > 0 ? Said("Edges takes the joins that have no line yet, so name no nodes or turns with it; nothing was read.")
                : await MakeGoldEdgesAsync(userId, JsonKinds.StringOrNull(body[PromptTrial.UnsavedField]) ?? string.Empty, write, cancellationToken).ConfigureAwait(false);
        if ((ids.Count == 0) == (turns.Count == 0) || ids.Count > NodeMaking.MostNumbered || turns.Count > NodeMaking.MostTurns)
            return Said($"Name either up to {NodeMaking.MostNumbered} Silver nodes or up to {NodeMaking.MostTurns} turns, by id; nothing was read.");
        string unsaved = JsonKinds.StringOrNull(body[PromptTrial.UnsavedField]) ?? string.Empty;
        if (write && unsaved.Trim().Length > 0)
            return Said("Words that are not saved are only tried, so nothing made by them is written; nothing was read.");
        // Gold holds the ids of the Silver behind it, so Silver that was only tried can't stand behind a row.
        if (write && ids.Count == 0)
            return Said("Gold is written from Silver nodes that are kept, so write the Silver first and name its nodes; nothing was made.");

        var saved = await _prompts(cancellationToken).ConfigureAwait(false);
        var (tried, refusal) = PromptTrial.Unsaved(unsaved, saved, PromptTable.Standing(saved).Where(kept => kept.Tier == PromptTable.GoldNode).ToList(), asBuilt: true);
        if (refusal is not null)
            return Said(refusal);

        IReadOnlyList<NodeTiers.SilverNode> nodes;
        long inputTokens = 0, outputTokens = 0;
        if (ids.Count > 0)
            nodes = (await _query(NodeMaking.SilverQuery(userId, ids, [], []), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Silver).ToList();
        else
        {
            var silver = await SilverAsync(userId, turns, cancellationToken).ConfigureAwait(false);
            if (silver.Failure.Length > 0)
                return Said(silver.Failure);
            (nodes, inputTokens, outputTokens) = (silver.Nodes, silver.InputTokens, silver.OutputTokens);
        }
        if (nodes.Count == 0)
            return Said("No Silver node stands there, so there is no Gold to make.");

        var types = await _types(cancellationToken).ConfigureAwait(false);
        // Words not saved yet stand first, so they are the ones found.
        var made = await GoldAsync(userId, nodes, [.. tried, .. saved], cancellationToken).ConfigureAwait(false);
        if (made.Failure.Length > 0)
            return Said($"Nothing was made: {made.Failure}");
        var (golds, reply, asked, prompts, model) = (made.Nodes, made.Reply, made.Asked, made.Prompts, made.Model);
        (inputTokens, outputTokens) = (inputTokens + made.InputTokens, outputTokens + made.OutputTokens);

        string kept = "nothing was written";
        bool written = false;
        if (write)
            (written, kept) = await WriteAsync(golds.Concat(made.Gone).Select(gold => SendEvent.Encode(gold, SendEvent.GoldNodeKind)).ToList(), golds.Select(gold => gold.Words), cancellationToken, PromptSteps.Rows(userId, made.Steps, _now().UtcDateTime)).ConfigureAwait(false);
        AnswerInvoke.FailureLog?.Info($"{NodeMaking.GoldFunctionName}: {golds.Count} Gold nodes from {nodes.Count} Silver, {reply.Unsure.Count} unsure, {reply.Problems.Count} wrong numbers, {kept}, on {model}", LogTypes.Function);
        return new JsonObject
        {
            ["message"] = $"{golds.Count} Gold nodes from {nodes.Count} Silver, {(made.Gone.Count > 0 ? $"{made.Gone.Count} older ones put into them, " : string.Empty)}{(made.Older > 0 ? $"{made.Older} older Silver taken in, " : string.Empty)}{reply.Unsure.Count} left apart as unsure, {kept}",
            ["written"] = written,
            ["nodes"] = new JsonArray(golds.Select(gold => (JsonNode)Shown(gold, prompts, types)).ToArray()),
            ["unsure"] = new JsonArray(reply.Unsure.Select(pair => (JsonNode)new JsonObject
            {
                ["why"] = pair.Why,
                ["nodes"] = new JsonArray(pair.Places.Select(at => (JsonNode)new JsonObject { ["words"] = asked[at].Words, ["said"] = prompts.Sayings(asked[at].Forms, asked[at].TranscriptIds) }).ToArray()),
            }).ToArray()),
            ["unread"] = Listed(reply.Problems),
            ["model"] = model, ["inputTokens"] = inputTokens, ["outputTokens"] = outputTokens,
        };
    }

    // Gold nodes that stand apart for one thing, put together by hand over everything kept: a common word's with no model asked, then Join Names asked about the rest that go by the
    // same name, and last the forms of one word by the lexicon and their closeness. Silver already in Gold is never asked about again, so nothing else joins two that are kept.
    private async Task<JsonNode?> JoinSplitAsync(string userId, bool write, CancellationToken cancellationToken)
    {
        var golds = (await _query(NodeMaking.SplitQuery(userId), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Gold).ToList();
        var every = (await _query(NodeMaking.AllGoldQuery(userId), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Gold).ToList();
        var close = await CloseAsync(WordFamilies.Pairs(every.SelectMany(gold => gold.Names.Append(gold.Words)), every.SelectMany(gold => gold.Names.Append(gold.Words)).ToHashSet(StringComparer.Ordinal)), cancellationToken).ConfigureAwait(false);
        if (golds.Count == 0 && close.Count == 0)
            return Said("No two Gold nodes of yours go by the same word or by forms of one, so there is nothing to put together.");
        var types = await _types(cancellationToken).ConfigureAwait(false);
        var made = _now().UtcDateTime;
        var merged = NodeMaking.OfOneWord(golds, await LexiconAsync(golds.Select(gold => gold.Words), cancellationToken).ConfigureAwait(false), types).Select(same => NodeMaking.Merge(same, same, made)).ToList();
        var gone = merged.SelectMany(each => each.Gone).Select(gold => gold.GoldNodeId).ToHashSet(StringComparer.Ordinal);
        // What is left of each word, a node just put together standing for its own.
        var named = golds.Where(gold => !gone.Contains(gold.GoldNodeId)).Select(gold => merged.FirstOrDefault(each => each.One.GoldNodeId == gold.GoldNodeId)?.One ?? gold)
            .GroupBy(gold => gold.Words, StringComparer.Ordinal).Where(same => same.Count() > 1).SelectMany(same => same).ToList();
        var prompts = await PromptsAsync(userId, merged.Select(each => each.One).Concat(named).SelectMany(gold => NodeMaking.LastTurns(gold.TranscriptIds)), cancellationToken).ConfigureAwait(false);
        string model = await _modelFor(JobModels.WholeGold, cancellationToken).ConfigureAwait(false);
        long inputTokens = 0, outputTokens = 0;
        var reply = new NodeMaking.GoldReply([], [], []);
        if (named.Count > 0)
        {
            // Each is asked about as a new thing would be, so the saved words need no line for it.
            var things = named.Select(gold => new NodeTiers.SilverNode(userId, gold.GoldNodeId, gold.Words, gold.Names, gold.Type, gold.BronzeNodeIds, gold.ChunkIds, gold.TranscriptIds, true, gold.Model, gold.Made)).ToList();
            async Task<(string Text, string Error)> ask(ModelPrompt instruction, string given, CancellationToken token)
            {
                var (text, error, readTokens, wroteTokens) = await _ask(model, instruction, given, things.SelectMany(thing => NodeMaking.LastTurns(thing.TranscriptIds)).Distinct(StringComparer.Ordinal).ToList(), token).ConfigureAwait(false);
                (inputTokens, outputTokens) = (inputTokens + readTokens, outputTokens + wroteTokens);
                return (text, error);
            }
            try
            {
                (reply, _) = await SilverTools.AskTimedAsync(ask, PromptTable.InForce(NodeMaking.JoinNames, await _prompts(cancellationToken).ConfigureAwait(false)),
                    NodeMaking.GoldPrompt(things.Select(thing => (thing.Words, thing.Forms, types.NameOf(thing.Type), prompts.Sayings(thing.Forms, thing.TranscriptIds))).ToList(), []), text => NodeMaking.ReadGold(text, things, []), cancellationToken).ConfigureAwait(false);
            }
            catch (SilverTools.StepFailed error)
            {
                return Said($"Nothing was made: {error.Message}");
            }
            foreach (var same in reply.Groups.Where(group => group.Places.Count > 1).Select(group => group.Places.Select(at => named[at]).ToList()))
            {
                // One just put together and joined again takes both sets of older rows with it.
                var before = merged.Where(each => same.Contains(each.One)).ToList();
                merged.RemoveAll(before.Contains);
                var joined = NodeMaking.Merge(same, same, made);
                merged.Add(joined with { Gone = [.. joined.Gone, .. before.SelectMany(each => each.Gone)] });
            }
        }

        // Over what stands once those are together.
        var put = merged.SelectMany(each => each.Gone.Prepend(each.One)).Select(gold => gold.GoldNodeId).ToHashSet(StringComparer.Ordinal);
        var families = NodeMaking.FamiliesIn([.. every.Where(gold => !put.Contains(gold.GoldNodeId)), .. merged.Select(each => each.One)], close, await LexiconAsync(close.SelectMany(pair => new[] { pair.One, pair.Other }).Append(string.Empty), cancellationToken).ConfigureAwait(false), made);
        foreach (var family in families)
        {
            var before = merged.Where(each => family.One.GoldNodeId == each.One.GoldNodeId || family.Gone.Any(gold => gold.GoldNodeId == each.One.GoldNodeId)).ToList();
            merged.RemoveAll(before.Contains);
            merged.Add(family with { Gone = [.. family.Gone, .. before.SelectMany(each => each.Gone)] });
        }

        var rows = merged.Select(each => each.One).Concat(merged.SelectMany(each => each.Gone)).ToList();
        string kept = "nothing was written";
        bool written = false;
        if (write && rows.Count > 0)
            (written, kept) = await WriteAsync(rows.Select(gold => SendEvent.Encode(gold, SendEvent.GoldNodeKind)).ToList(), merged.Select(each => each.One.Words), cancellationToken).ConfigureAwait(false);
        string did = $"{golds.Count} Gold nodes share a word, {rows.Count} put together as {merged.Count}, {families.Count} of those a word and its forms, {reply.Unsure.Count} pairs left apart as unsure, {kept}";
        AnswerInvoke.FailureLog?.Info($"{NodeMaking.GoldFunctionName}: {did}, {(named.Count > 0 ? $"on {model}" : "no model asked")}", LogTypes.Function);
        return new JsonObject
        {
            ["message"] = did, ["written"] = written,
            ["nodes"] = new JsonArray(merged.Select(each =>
            {
                var shown = Shown(each.One, prompts, types);
                shown["from"] = Listed(each.Gone.Select(gold => gold.GoldNodeId).Prepend(each.One.GoldNodeId));
                return (JsonNode)shown;
            }).ToArray()),
            ["apart"] = new JsonArray(named.Where(gold => !rows.Any(row => row.GoldNodeId == gold.GoldNodeId)).Select(gold => (JsonNode)new JsonObject { ["id"] = gold.GoldNodeId, ["words"] = gold.Words, ["type"] = types.NameOf(gold.Type), ["said"] = prompts.Sayings(gold.Names, gold.TranscriptIds) }).ToArray()),
            ["unsure"] = new JsonArray(reply.Unsure.Select(pair => (JsonNode)new JsonObject { ["why"] = pair.Why, ["nodes"] = Listed(pair.Places.Select(at => named[at].GoldNodeId)) }).ToArray()),
            ["unread"] = Listed(reply.Problems), ["model"] = model, ["inputTokens"] = inputTokens, ["outputTokens"] = outputTokens,
        };
    }

    // Which of these pairs of one family are close in meaning; none given asks nothing.
    private async Task<IReadOnlyList<(string One, string Other)>> CloseAsync(IReadOnlyList<(string One, string Other)> pairs, CancellationToken cancellationToken)
        => pairs.Count == 0 ? [] : WordFamilies.ReadClose(await _query(WordFamilies.CloseQuery(pairs), cancellationToken).ConfigureAwait(false));

    private async Task<IReadOnlySet<string>> LexiconAsync(IEnumerable<string> words, CancellationToken cancellationToken)
        => (await _query(NodeMaking.LexiconQuery(words.Distinct(StringComparer.Ordinal).ToList()), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("Word") ?? string.Empty).ToHashSet(StringComparer.Ordinal);

    // What one making of Gold came to, with what it was unsure of, or why there is none of it.
    private sealed record GoldMade(IReadOnlyList<NodeTiers.GoldNode> Nodes, NodeMaking.GoldReply Reply, IReadOnlyList<NodeTiers.SilverNode> Asked, Heard Prompts, IReadOnlyList<PromptSteps.Step> Steps,
        string Model, long InputTokens, long OutputTokens, string Failure)
    {
        // The last rows of older nodes put into these, which go with them or a thing would stand twice.
        public IReadOnlyList<NodeTiers.GoldNode> Gone { get; init; } = [];

        // How many older Silver nodes came into these with the word they go by.
        public int Older { get; init; }
    }

    // Silver nodes put with what each is another name for, among themselves and the Gold nodes that go by the same name or one close to it, then each that has several given the best of them. Nothing is written here.
    private async Task<GoldMade> GoldAsync(string userId, IReadOnlyList<NodeTiers.SilverNode> nodes, IReadOnlyList<PromptTable.Version> versions, CancellationToken cancellationToken)
    {
        var names = nodes.SelectMany(node => node.Forms).SelectMany(form => PluralForms.SingularsOf(form).Concat(PluralForms.PluralsOf(form)).Prepend(form)).Distinct(StringComparer.Ordinal).ToList();
        var near = (await _query(NodeMaking.NearGoldQuery(userId, nodes.Select(node => node.Words).Distinct(StringComparer.Ordinal).Take(NodeMaking.MostDue).ToList()), cancellationToken).ConfigureAwait(false))
            .Select(row => row.Text("GoldNodeId") ?? string.Empty).Where(id => id.Length > 0).ToList();
        var families = await CloseAsync(WordFamilies.Pairs(nodes.Select(node => node.Words)), cancellationToken).ConfigureAwait(false);
        names = [.. names.Concat(families.SelectMany(pair => PluralForms.PluralsOf(pair.Other).Prepend(pair.Other))).Distinct(StringComparer.Ordinal)];
        var found = (await _query(NodeMaking.GoldQuery(userId, near, nodes.Select(node => node.SilverNodeId).ToList(), names), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Gold).ToList();
        string model = await _modelFor(JobModels.WholeGold, cancellationToken).ConfigureAwait(false);
        var lexicon = await LexiconAsync(names.Concat(nodes.Select(node => node.Words)).Concat(found.Select(gold => gold.Words)), cancellationToken).ConfigureAwait(false);
        var types = await _types(cancellationToken).ConfigureAwait(false);
        // A common word said again brings in what was said of it before Gold was made, a few at a time.
        var common = NodeMaking.CommonWords(nodes, lexicon, types);
        var older = common.Count == 0 ? [] : (await _query(NodeMaking.OlderQuery(userId, common, types), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Silver)
            .Where(node => found.All(gold => !gold.SilverNodeIds.Contains(node.SilverNodeId, StringComparer.Ordinal))).ToList();
        var (known, gone) = NodeMaking.JoinCommon(userId, nodes, found, lexicon, types, model, _now().UtcDateTime, older);
        known = NodeMaking.JoinFamilies(userId, nodes, known, families, lexicon, model, _now().UtcDateTime);
        // A Silver node already in a Gold one stays there, and brings it what has come behind it since; the model is asked about the rest alone.
        int HeldBy(NodeTiers.SilverNode node) => known.ToList().FindIndex(gold => gold.SilverNodeIds.Contains(node.SilverNodeId, StringComparer.Ordinal));
        var asked = nodes.Where(node => HeldBy(node) < 0).ToList();
        var held = nodes.Where(node => HeldBy(node) >= 0).ToList();
        var prompts = await PromptsAsync(userId, nodes.SelectMany(node => NodeMaking.LastTurns(node.TranscriptIds)).Concat(known.SelectMany(node => NodeMaking.LastTurns(node.TranscriptIds))), cancellationToken).ConfigureAwait(false);
        long inputTokens = 0, outputTokens = 0;
        var turnIds = nodes.SelectMany(node => node.TranscriptIds).Distinct(StringComparer.Ordinal).ToList();
        async Task<(string Text, string Error)> ask(ModelPrompt instruction, string given, CancellationToken token)
        {
            var (text, error, readTokens, wroteTokens) = await _ask(model, instruction, given, turnIds, token).ConfigureAwait(false);
            (inputTokens, outputTokens) = (inputTokens + readTokens, outputTokens + wroteTokens);
            return (text, error);
        }
        var steps = new List<PromptSteps.Step>();
        try
        {
            var (join, improve) = (PromptTable.InForce(NodeMaking.JoinNames, versions), PromptTable.InForce(NodeMaking.ImproveNames, versions));
            var reply = new NodeMaking.GoldReply([], [], []);
            PromptSteps.Call? joinedIn = null;
            // One thing with nothing known beside it has no other name to be joined to.
            if (asked.Count + known.Count > 1 && asked.Count > 0)
                (reply, joinedIn) = await SilverTools.AskTimedAsync(ask, join, NodeMaking.GoldPrompt(
                    asked.Select(node => (node.Words, node.Forms, types.NameOf(node.Type), prompts.Sayings(node.Forms, node.TranscriptIds))).ToList(),
                    known.Select(node => (node.Words, node.Names, types.NameOf(node.Type), prompts.Sayings(node.Names, node.TranscriptIds))).ToList()), text => NodeMaking.ReadGold(text, asked, known), cancellationToken).ConfigureAwait(false);
            else if (asked.Count > 0)
                reply = new NodeMaking.GoldReply([new NodeMaking.Group(string.Empty, string.Empty, [0], -1)], [], []);

            // The groups count places in one list, those asked about and then those held, so a known node both joined and already standing makes one row.
            var all = asked.Concat(held).ToList();
            var groups = reply.Groups.ToList();
            foreach (var standing in held.Select((node, index) => (Place: asked.Count + index, Known: HeldBy(node))).GroupBy(each => each.Known))
            {
                int at = groups.FindIndex(group => group.Known == standing.Key);
                var places = standing.Select(each => each.Place).ToList();
                if (at >= 0)
                    groups[at] = groups[at] with { Places = groups[at].Places.Concat(places).ToList() };
                else
                    groups.Add(new NodeMaking.Group(string.Empty, string.Empty, places, standing.Key));
            }
            var golds = NodeMaking.MakeGold(userId, groups, all, known, model, _now().UtcDateTime).ToList();
            if (joinedIn is not null)
                steps.Add(PromptSteps.NamesJoined(join, golds, asked, known, reply).Naming(types) with { Asked = joinedIn });

            // A thing given a name it did not have is asked about; one that goes by what it always did was settled before, and the forms of one word are one name.
            var gained = Enumerable.Range(0, golds.Count).Where(at => (found.FirstOrDefault(node => node.GoldNodeId == golds[at].GoldNodeId)?.Names ?? [golds[at].Words]) is var had
                && golds[at].Names.Any(name => !had.Any(one => PluralForms.Same(name, one) || WordFamilies.Same(families, name, one)))).ToList();
            if (gained.Count > 0)
            {
                var given = gained.Select(at => (golds[at].Words, golds[at].Names, types.NameOf(golds[at].Type), prompts.Sayings(golds[at].Names, golds[at].TranscriptIds))).ToList();
                var (better, improvedIn) = await SilverTools.AskTimedAsync(ask, improve, NodeMaking.GoldPrompt(given, []), text => NodeMaking.ReadNames(text, gained.Select(at => golds[at].Names).ToList()), cancellationToken).ConfigureAwait(false);
                var before = golds.ToList();
                foreach (var (place, name) in better)
                    golds[gained[place]] = golds[gained[place]] with { Words = name };
                steps.Add(PromptSteps.NamesImproved(improve, before, golds, asked).Naming(types) with { Asked = improvedIn });
            }
            return new GoldMade(golds, reply, asked, prompts, steps, model, inputTokens, outputTokens, string.Empty) { Gone = gone, Older = older.Count(node => golds.Any(gold => gold.SilverNodeIds.Contains(node.SilverNodeId, StringComparer.Ordinal))) };
        }
        catch (SilverTools.StepFailed error)
        {
            return new GoldMade([], new NodeMaking.GoldReply([], [], []), asked, prompts, steps, model, inputTokens, outputTokens, error.Message);
        }
    }

    // Private, run by Data Factory's clock through run_waiting_jobs: the Silver nodes made since Gold Nodes On A Schedule was turned on and in no Gold node yet, one batch a person a tick.
    // What it did in a line, null when it is off or nothing is new, when no model is asked.
    public async Task<string?> MakeDueAsync(Func<bool> more, CancellationToken cancellationToken)
    {
        if (await GoldTools.SinceAsync(_query, RecallRankSetting.GoldNodesOnSchedule, _now(), cancellationToken).ConfigureAwait(false) is not { } since)
            return null;
        var tries = _tries is null ? GoldMaking.Failed.None : await _tries.ReadAsync(cancellationToken).ConfigureAwait(false);
        var (taken, made, older, olderSilver, unsure, misnumbered, told) = (0, 0, 0, 0, 0, 0, string.Empty);
        foreach (string userId in (await _query(NodeMaking.PeopleQuery(since), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("UserId") ?? string.Empty).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal))
        {
            if (!more())
                break;
            var due = (await _query(NodeMaking.DueQuery(userId, since, tries), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Silver).ToList();
            // Those that failed are taken by themselves and a few at a time, and each alone at its last try, so one the model can't answer for takes no other with it.
            due = new[] { due.Where(node => !tries.Again.Contains(node.SilverNodeId, StringComparer.Ordinal)).ToList(), due.Where(node => !tries.Last.Contains(node.SilverNodeId, StringComparer.Ordinal)).Take(NodeMaking.MostAgain).ToList(), due.Take(1).ToList() }
                .First(some => some.Count > 0 || due.Count == 0);
            if (due.Count == 0)
                continue;
            taken += due.Count;
            var gold = await GoldAsync(userId, due, await _prompts(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            if (gold.Failure.Length > 0)
            {
                told += ClockTries.Told(due.Count, _tries is null ? 0 : await _tries.FailedAsync(due.Select(node => node.SilverNodeId).ToList(), cancellationToken).ConfigureAwait(false), gold.Failure);
                continue;
            }
            var (written, kept) = await WriteAsync(gold.Nodes.Concat(gold.Gone).Select(node => SendEvent.Encode(node, SendEvent.GoldNodeKind)).ToList(), gold.Nodes.Select(node => node.Words), cancellationToken, PromptSteps.Rows(userId, gold.Steps, _now().UtcDateTime)).ConfigureAwait(false);
            made += written ? gold.Nodes.Count : 0;
            older += written ? gold.Gone.Count : 0;
            olderSilver += written ? gold.Older : 0;
            unsure += gold.Reply.Unsure.Count;
            misnumbered += gold.Reply.Problems.Count;
            if (kept != "written")
                told += $"; {kept}";
        }
        return taken == 0 ? null : $"{taken} Silver nodes put in {made} Gold nodes, {(older > 0 ? $"{older} older ones put into them, " : string.Empty)}{(olderSilver > 0 ? $"{olderSilver} older Silver taken in, " : string.Empty)}{unsure} pairs left apart as unsure{(misnumbered > 0 ? $", {misnumbered} numbers given for another's name and left out" : string.Empty)}{told}";
    }

    // MCP tool: a word or a node with its whole line: the Gold and Silver nodes it is in, each Bronze mention behind them, and the chunks and turn each came from.
    public async Task<JsonNode?> GetNodeLineageAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return Said("No person was named, so no nodes are read.");
        string word = GraphDrawing.Text(body, NodeMaking.WordField).ToLowerInvariant();
        string id = GraphDrawing.Text(body, NodeMaking.IdField);
        if ((word.Length == 0) == (id.Length == 0))
            return Said("Name either a word or a node's id; nothing was read.");

        var rows = await RowsAsync(userId, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> words = word.Length > 0 ? [word] : [];
        IReadOnlyList<string> ids = id.Length > 0 ? [id] : [];
        var gold = (await _query(NodeMaking.GoldQuery(userId, ids, ids, words), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Gold).ToList();
        // Asked for a Silver node, its own line alone is wanted, not that of every other one its Gold joined.
        bool goldAsked = word.Length > 0 || gold.Any(node => node.GoldNodeId == id);
        var silver = (await _query(NodeMaking.SilverQuery(userId, goldAsked ? ids.Concat(gold.SelectMany(node => node.SilverNodeIds)).ToList() : ids, [], words), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Silver).ToList();
        var behind = silver.SelectMany(node => node.BronzeNodeIds).ToHashSet(StringComparer.Ordinal);
        var turns = silver.SelectMany(node => node.TranscriptIds).Distinct(StringComparer.Ordinal).ToList();
        if (word.Length > 0)
            turns = turns.Concat((await _query(NodeMaking.SaidInQuery(userId, word, rows), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("TranscriptId") ?? string.Empty)).Distinct(StringComparer.Ordinal).ToList();
        if (turns.Count == 0)
            return Said(word.Length > 0 ? "That word is on no node of yours." : "No current node has that id.");

        var saidIn = (await _query(NodeMaking.SayingsQuery(userId, turns), cancellationToken).ConfigureAwait(false)).Take(NodeMaking.MostShown).ToList();
        var shown = saidIn.Select(row => row.Text("TranscriptId") ?? string.Empty).ToList();
        var mentions = shown.Count == 0 ? [] : await _query(NodeMaking.MentionsQuery(userId, shown, rows), cancellationToken).ConfigureAwait(false);
        var chunks = shown.Count == 0 ? [] : await _query(NodeMaking.ChunksQuery(userId, shown), cancellationToken).ConfigureAwait(false);
        var types = await _types(cancellationToken).ConfigureAwait(false);
        var prompts = new Heard(saidIn.ToDictionary(row => row.Text("TranscriptId") ?? string.Empty, row => row.Text("Prompt") ?? string.Empty, StringComparer.Ordinal), rows);
        var bronze = saidIn.SelectMany(row => mentions.Where(mention => mention.Text("TranscriptId") == row.Text("TranscriptId"))
            .Select(mention => (Word: mention.Text("NodeId") ?? string.Empty, Turn: row.Text("TranscriptId") ?? string.Empty, Said: row.Time("Timestamp"), Wrong: mention.Text("Wrong") ?? string.Empty)))
            .Where(mention => mention.Word == word || behind.Contains(NodeTiers.BronzeNodeId(mention.Turn, TranscriptLanes.UserAuthor, mention.Word))).ToList();
        return new JsonObject
        {
            ["message"] = $"{gold.Count} Gold, {silver.Count} Silver and {bronze.Count} Bronze nodes" + (turns.Count > shown.Count ? $", from the newest {shown.Count} of {turns.Count} turns" : string.Empty),
            ["gold"] = new JsonArray(gold.Select(node => (JsonNode)Shown(node, prompts, types)).ToArray()),
            ["silver"] = new JsonArray(silver.Select(node => (JsonNode)Shown(node, prompts, types)).ToArray()),
            ["bronze"] = new JsonArray(bronze.Select(mention => (JsonNode)new JsonObject
            {
                ["id"] = NodeTiers.BronzeNodeId(mention.Turn, TranscriptLanes.UserAuthor, mention.Word), ["word"] = mention.Word, ["turn"] = mention.Turn, ["when"] = mention.Said?.UtcDateTime.ToString("o"),
                ["said"] = prompts.Sayings([mention.Word], [mention.Turn]), ["wrong"] = mention.Wrong,
                ["chunks"] = new JsonArray(NodeMaking.ChunksOf(chunks, mention.Turn, mention.Word, rows)
                    .Select(chunk => (JsonNode)new JsonObject { ["id"] = NodeMaking.ChunkId(chunk), ["chunk"] = chunk.Text("Chunk") }).ToArray()),
            }).ToArray()),
        };
    }

    // What some turns hold for Silver: the turns that are this person's, the mentions still to be made, how many words the graph took from them in all, and how many chunks stand beside them.
    private sealed record Waiting(IReadOnlyList<NodeMaking.Turn> Turns, IReadOnlyList<NodeMaking.Mention> Mentions, int Words, int Chunks, BronzeRows Rows)
    {
        // The Silver nodes that stand on these turns already, and each word of them that was judged no thing, by turn, with why: what an edge's ends are looked for in.
        public IReadOnlyList<NodeTiers.SilverNode> Standing { get; init; } = [];
        public IReadOnlyDictionary<(string Turn, string Word), string> NoThing { get; init; } = new Dictionary<(string, string), string>();
    }

    // A turn's words land with it half a minute after it is sent, and its chunks a moment later.
    public static readonly TimeSpan BetweenLooks = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(2);

    // follow_bronze's nodes for one turn, by the code make_silver_nodes runs, kept as they are made. decision-silver-follows-bronze
    public async Task<SilverTools.NodesMade> FollowAsync(SilverMaking.Landed turn, Func<TimeSpan, CancellationToken, Task>? wait, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(turn.Prompt))
            return new("nothing was typed, so there are none");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Waiting read = new([], [], 0, 0, BronzeRows.Dictionaries);
        IReadOnlyList<NodeTiers.SilverNode> fresh = [];
        var nodes = await SilverTools.TryAsync(async () =>
        {
            read = await LandedAsync(turn, wait, cancellationToken).ConfigureAwait(false);
            if (read.Turns.Count == 0)
                return new SilverTools.NodesMade($"the turn was not in {EveTables.Transcripts} after {LongestWait.TotalSeconds:0} s", Failed: true);
            if (read.Mentions.Count is 0 or > NodeMaking.MostNumbered)
                return new SilverTools.NodesMade(read.Words == 0 ? "no word of it is on the graph, so there are none"
                    : read.Mentions.Count == 0 ? "made already" : $"it holds {read.Mentions.Count} words and {NodeMaking.MostNumbered} are read at a time, so none were made");
            var made = await SilverAsync(turn.UserId, read, cancellationToken).ConfigureAwait(false);
            var (written, kept) = await KeepAsync(made, cancellationToken).ConfigureAwait(false);
            fresh = made.Nodes;
            return new SilverTools.NodesMade($"{read.Mentions.Count} words judged, {made.Nodes.Count} Silver nodes, {made.Verdicts.Count(verdict => !verdict.IsThing)} words no thing, {made.Problems.Count} parts of a reply not read, {kept}, {clock.ElapsedMilliseconds} ms", !written);
        }, why => new SilverTools.NodesMade($"failed: {why}", Failed: true), wait, cancellationToken).ConfigureAwait(false);
        if (nodes.Failed)
            return nodes;
        // Tried again by themselves, or a busy model would have the nodes made twice.
        var edges = await SilverTools.TryAsync(async () =>
        {
            var made = await EdgesAsync(turn.UserId, read, fresh, false, cancellationToken).ConfigureAwait(false);
            if (made.Edges.Count == 0)
                return new SilverTools.NodesMade(made.Told);
            var (written, kept) = await KeepAsync(made, cancellationToken).ConfigureAwait(false);
            return new SilverTools.NodesMade($"{made.Told}, {made.Problems.Count} parts of a reply not read, {kept}", !written);
        }, why => new SilverTools.NodesMade($"; edges failed: {why}", Failed: true), wait, cancellationToken).ConfigureAwait(false);
        return new(nodes.Message + edges.Message, edges.Failed);
    }

    // What one making of edges came to: every row to keep, those turned down with why among them.
    private sealed record EdgesMade(IReadOnlyList<NodeTiers.SilverEdge> Edges, IReadOnlyList<PromptSteps.Row> Steps, IReadOnlyList<string> Problems, string Model, long InputTokens, long OutputTokens)
    {
        public static EdgesMade None { get; } = new([], [], [], string.Empty, 0, 0);

        // Empty where there was no join to look at, which is most turns.
        public string Told => Edges.Count == 0 ? string.Empty : $"; {Edges.Count(edge => edge.IsCurrent)} Silver edges, {Edges.Count(edge => !edge.IsCurrent)} joins turned down";
    }

    // The joins the Bronze Node prompt found in these turns, each between two Silver nodes: judged, then the same one said two ways put together. Only the prompt's names have joins Silver
    // reads, and nothing is made while Judge Edges is off but for a try. Nothing is written here.
    private async Task<EdgesMade> EdgesAsync(string userId, Waiting read, IReadOnlyList<NodeTiers.SilverNode> fresh, bool tried, CancellationToken cancellationToken)
    {
        if (!read.Rows.ByPrompt)
            return EdgesMade.None;
        var versions = await _prompts(cancellationToken).ConfigureAwait(false);
        var inUse = PromptTable.InUse(PromptTable.SilverEdge, versions);
        ModelPrompt? Standing(ModelPrompt prompt) => inUse.FirstOrDefault(each => each.Key == prompt.Key);
        if ((Standing(EdgeMaking.JudgeEdges) ?? (tried ? PromptTable.InForce(EdgeMaking.JudgeEdges, versions) : null)) is not { } judge)
            return EdgesMade.None;
        string model = await _modelFor(JobModels.SilverNodes, cancellationToken).ConfigureAwait(false);
        var now = _now().UtcDateTime;
        long inputTokens = 0, outputTokens = 0;
        var (edges, steps, problems) = (new List<NodeTiers.SilverEdge>(), new List<PromptSteps.Step>(), new List<string>());
        foreach (var turn in read.Turns)
        {
            async Task<(string Text, string Error)> ask(ModelPrompt instruction, string given, CancellationToken token)
            {
                var (text, error, readTokens, wroteTokens) = await _ask(model, instruction, given, [turn.TranscriptId], token).ConfigureAwait(false);
                (inputTokens, outputTokens) = (inputTokens + readTokens, outputTokens + wroteTokens);
                return (text, error);
            }
            var noThing = read.NoThing.Where(each => each.Key.Turn == turn.TranscriptId).ToDictionary(each => each.Key.Word, each => each.Value, StringComparer.Ordinal);
            var joins = EdgeMaking.Place(EdgeMaking.Joins(await _query(EdgeMaking.WaitingQuery(read.Rows, userId, turn.TranscriptId), cancellationToken).ConfigureAwait(false)), [.. fresh, .. read.Standing], noThing);
            if (joins.Count == 0)
                continue;
            var toAsk = joins.Where(placed => placed.Gone.Length == 0).ToList();
            var verdict = new NodeJudging.Reading(new Dictionary<int, string>(), [], []);
            PromptSteps.Call? judgedIn = null;
            if (toAsk.Count > 0)
                (verdict, judgedIn) = await SilverTools.AskTimedAsync(ask, judge, EdgeMaking.Prompt(turn, read.Rows.Person, toAsk),
                    text => NodeJudging.Read(text, toAsk.Select(placed => placed.Join.Words).ToList(), EdgeMaking.JudgeEdges.Name, EdgeMaking.Reasons), cancellationToken).ConfigureAwait(false);
            steps.Add(EdgeMaking.Judged(judge, turn.TranscriptId, joins, verdict, judgedIn));
            problems.AddRange(verdict.Problems);
            edges.AddRange(joins.Where(placed => placed.Gone.Length > 0).Select(placed => EdgeMaking.Made(userId, [placed], placed.Gone, model, now)));
            edges.AddRange(verdict.Wrong.Select(each => EdgeMaking.Made(userId, [toAsk[each.Key]], each.Value, model, now)));

            var standing = toAsk.Where((_, at) => !verdict.Wrong.ContainsKey(at)).ToList();
            var sets = EdgeMaking.SameWords(standing).Select(places => places.Select(at => standing[at]).ToList()).ToList();
            // Only joins of the same two things can be one, so a turn with none of those asks nothing.
            var alike = sets.GroupBy(set => set[0].Ends, StringComparer.Ordinal).Where(same => same.Count() > 1).SelectMany(same => same).ToList();
            if (alike.Count > 0 && Standing(EdgeMaking.GroupEdges) is { } group)
            {
                var firsts = alike.Select(set => set[0]).ToList();
                var (same, groupedIn) = await SilverTools.AskTimedAsync(ask, group, EdgeMaking.Prompt(turn, read.Rows.Person, firsts), text => EdgeMaking.ReadSame(text, firsts), cancellationToken).ConfigureAwait(false);
                steps.Add(EdgeMaking.Grouped(group, turn.TranscriptId, firsts, same.Same, same.Problems, groupedIn));
                problems.AddRange(same.Problems);
                sets = [.. sets.Except(same.Same.SelectMany(places => places.Select(at => alike[at]))), .. same.Same.Select(places => places.SelectMany(at => alike[at]).ToList())];
            }
            edges.AddRange(sets.Select(set => EdgeMaking.Made(userId, set, string.Empty, model, now)));
        }
        return new(edges, PromptSteps.Rows(userId, steps, now), problems, model, inputTokens, outputTokens);
    }

    private async Task<(bool Written, string Kept)> KeepAsync(EdgesMade made, CancellationToken cancellationToken)
    {
        var (sent, unkept) = await SilverTools.SendWithStepsAsync(_sendWhole, made.Edges.Select(edge => SendEvent.Encode(edge, SendEvent.SilverEdgeKind)).ToList(), made.Steps, cancellationToken).ConfigureAwait(false);
        return (sent, sent ? $"written{unkept}" : "too large to be written in one piece, so nothing was written");
    }

    // The turn once it, its words and its chunks have landed, or as far as they had when the wait ran out.
    private async Task<Waiting> LandedAsync(SilverMaking.Landed turn, Func<TimeSpan, CancellationToken, Task>? wait, CancellationToken cancellationToken)
    {
        int chunks = turn.Bronze.Count(chunk => chunk.Key.StartsWith($"{turn.TranscriptId}|{TranscriptLanes.UserSummaryAuthor}|", StringComparison.Ordinal));
        bool stood = false;
        for (var waited = TimeSpan.Zero; ; waited += BetweenLooks)
        {
            // Asked before the words are read: until the prompt's names are in, the dictionary's stand there, and Silver would be made of those.
            bool named = turn.Named && await _byPrompt(cancellationToken).ConfigureAwait(false);
            bool coming = named && (await _query(BronzeRows.ReadQuery(turn.TranscriptId), cancellationToken).ConfigureAwait(false)).Count == 0;
            var read = await ReadAsync(turn.UserId, [turn.TranscriptId], cancellationToken).ConfigureAwait(false);
            bool landed = !coming && read.Turns.Count > 0 && read.Chunks >= chunks;
            // A turn that landed with no words most often holds none, which one more look tells from words a moment behind it.
            if ((landed && (read.Words > 0 || stood || named)) || waited + BetweenLooks > LongestWait)
                return read;
            stood = landed;
            await (wait ?? Task.Delay)(BetweenLooks, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<Waiting> ReadAsync(string userId, IReadOnlyList<string> asked, CancellationToken cancellationToken)
    {
        var turns = NodeMaking.Turns(await _query(NodeMaking.TurnsQuery(userId, asked), cancellationToken).ConfigureAwait(false));
        if (turns.Count == 0)
            return new Waiting([], [], 0, 0, BronzeRows.Dictionaries);
        // Asked by the turns that came back alone, since Nodes holds no person and an id could be somebody else's.
        var ids = turns.Select(turn => turn.TranscriptId).ToList();
        var bronze = await RowsAsync(userId, cancellationToken).ConfigureAwait(false);
        var words = await _query(NodeMaking.MentionsQuery(userId, ids, bronze), cancellationToken).ConfigureAwait(false);
        var rows = words.Where(row => (row.Text("Wrong") ?? string.Empty).Length == 0).ToList();
        var chunks = await _query(NodeMaking.ChunksQuery(userId, ids), cancellationToken).ConfigureAwait(false);
        // A mention stands in one Silver node, so one already in a node is not read again.
        var nodes = (await _query(NodeMaking.SilverQuery(userId, [], ids, []), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Silver).ToList();
        var standing = nodes.SelectMany(node => node.BronzeNodeIds).ToHashSet(StringComparer.Ordinal);
        var mentions = turns.SelectMany(turn => rows.Where(row => row.Text("TranscriptId") == turn.TranscriptId).Select(row => (Word: row.Text("NodeId") ?? string.Empty, ByPrompt: row.Bool(BronzeRows.ByPromptColumn) ?? false))
            .Select(each => new NodeMaking.Mention(turn.TranscriptId, each.Word, each.ByPrompt ? BronzeNodeMaking.SayingOf(each.Word, turn.Prompt, bronze.Person)
                : NodeJudging.Saying(turn.Prompt, each.Word) is { Length: > 0 } said ? said : NodeJudging.NotAsWritten, NodeMaking.ChunkIds(chunks, turn.TranscriptId, each.Word, bronze)) { ByPrompt = each.ByPrompt }))
            .Where(mention => !standing.Contains(mention.BronzeNodeId)).ToList();
        return new Waiting(turns, mentions, words.Count, chunks.Count, bronze)
        {
            Standing = nodes,
            NoThing = words.Where(row => row.Text("Wrong") is { Length: > 0 }).GroupBy(row => (row.Text("TranscriptId") ?? string.Empty, row.Text("NodeId") ?? string.Empty)).ToDictionary(same => same.Key, same => same.First().Text("Wrong")!),
        };
    }

    private async Task<SilverMade> SilverAsync(string userId, IReadOnlyList<string> asked, CancellationToken cancellationToken)
    {
        try
        {
            return await SilverAsync(userId, await ReadAsync(userId, asked, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        }
        catch (SilverTools.StepFailed error)
        {
            return new([], [], Heard.Nothing, string.Empty, 0, 0, [], $"Nothing was made: {error.Message}");
        }
    }

    private async Task<SilverMade> SilverAsync(string userId, Waiting read, CancellationToken cancellationToken)
    {
        static SilverMade Failed(string failure) => new([], [], Heard.Nothing, string.Empty, 0, 0, [], failure);
        var (turns, mentions) = (read.Turns, read.Mentions);
        if (turns.Count == 0)
            return Failed("None of those turns is yours with words in it, so no nodes are made.");
        var prompts = new Heard(turns.ToDictionary(turn => turn.TranscriptId, turn => turn.Prompt, StringComparer.Ordinal), read.Rows);
        if (mentions.Count == 0)
            return Failed("Every word of those turns is in a Silver node, judged no thing, or none was taken from them, so there is nothing to make.");
        if (mentions.Count > NodeMaking.MostNumbered)
            return Failed($"Those turns hold {mentions.Count} words and {NodeMaking.MostNumbered} are read at a time, so name fewer turns; nothing was made.");

        string model = await _modelFor(JobModels.SilverNodes, cancellationToken).ConfigureAwait(false);
        // Read once a making, so both prompts are of one moment.
        var versions = await _prompts(cancellationToken).ConfigureAwait(false);
        long inputTokens = 0, outputTokens = 0;
        var turnIds = mentions.Select(mention => mention.TranscriptId).Distinct(StringComparer.Ordinal).ToList();
        async Task<(string Text, string Error)> ask(ModelPrompt instruction, string given, CancellationToken token)
        {
            var (text, error, readTokens, wroteTokens) = await _ask(model, instruction, given, turnIds, token).ConfigureAwait(false);
            inputTokens += readTokens;
            outputTokens += wroteTokens;
            return (text, error);
        }
        var steps = new List<PromptSteps.Step>();
        var reply = await SilverStepsAsync(ask, turns, mentions, prompt => PromptTable.InForce(prompt, versions), await _types(cancellationToken).ConfigureAwait(false), steps, cancellationToken).ConfigureAwait(false);
        DateTime now = _now().UtcDateTime;
        // A word whose verdict could not be read is kept in its node and given no verdict, so judge_nodes still asks about it; the prompt's own names are never judged.
        return new SilverMade(NodeMaking.MakeSilver(userId, reply.Groups, mentions, model, now),
            mentions.Select((mention, at) => (mention, at)).Where(each => !each.mention.ByPrompt && !reply.Unread.Contains(each.at))
                .Select(each => new NodeJudging.NodeVerdict(userId, each.mention.Word, each.mention.TranscriptId, !reply.Wrong.ContainsKey(each.at), reply.Wrong.GetValueOrDefault(each.at, string.Empty), model, now)).ToList(),
            prompts, model, inputTokens, outputTokens, reply.Problems, string.Empty) { Steps = PromptSteps.Rows(userId, steps, now) };
    }

    // Judge the words, then group those that name a thing, each prompt's step added as it is read. Nothing is written here, so try_prompts runs these same steps.
    public static async Task<NodeMaking.SilverReply> SilverStepsAsync(SilverTools.Ask ask, IReadOnlyList<NodeMaking.Turn> turns, IReadOnlyList<NodeMaking.Mention> mentions, Func<ModelPrompt, ModelPrompt> inForce, KnownNodeTypes types,
        List<PromptSteps.Step> steps, CancellationToken cancellationToken)
    {
        var (judge, group) = (inForce(NodeJudging.Instruction), types.Told(inForce(NodeMaking.GroupWords)));
        // What the Bronze Node prompt named was read in its sentence already, so only a dictionary's words are judged.
        var asked = Enumerable.Range(0, mentions.Count).Where(at => !mentions[at].ByPrompt).ToList();
        var judged = new NodeJudging.Reading(new Dictionary<int, string>(), [], []);
        if (asked.Count > 0)
        {
            var words = asked.Select(at => mentions[at]).ToList();
            var (read, judgedIn) = await SilverTools.AskTimedAsync(ask, judge, NodeMaking.SilverPrompt(turns, words), text => NodeJudging.Read(text, words.Select(mention => mention.Word).ToList()), cancellationToken).ConfigureAwait(false);
            steps.AddRange(PromptSteps.Judged(judge, turns, words, read).Select(step => step with { Asked = judgedIn }));
            judged = new(read.Wrong.ToDictionary(each => asked[each.Key], each => each.Value), read.Unread.Select(at => asked[at]).ToList(), read.Problems);
        }
        var places = Enumerable.Range(0, mentions.Count).Where(at => !judged.Wrong.ContainsKey(at)).ToList();
        if (places.Count == 0)
            return new NodeMaking.SilverReply([], judged.Wrong, judged.Unread, judged.Problems);
        var things = places.Select(at => mentions[at]).ToList();
        var (grouped, groupedIn) = await SilverTools.AskTimedAsync(ask, group, NodeMaking.SilverPrompt(turns, things), text => NodeMaking.ReadGroups(text, things.Select(thing => thing.Word).ToList(), types), cancellationToken).ConfigureAwait(false);
        steps.AddRange(PromptSteps.Grouped(group, turns, things, grouped).Select(step => step.Naming(types) with { Asked = groupedIn }));
        // The second prompt counts only the things, so each of its places is put back among all the words.
        return new NodeMaking.SilverReply(grouped.Groups.Select(each => each with { Places = each.Places.Select(at => places[at]).ToList() }).ToList(), judged.Wrong, judged.Unread, [.. judged.Problems, .. grouped.Problems]);
    }

    private async Task<Heard> PromptsAsync(string userId, IEnumerable<string> turns, CancellationToken cancellationToken)
    {
        var ids = turns.Distinct(StringComparer.Ordinal).ToList();
        return ids.Count == 0 ? Heard.Nothing
            : new((await _query(NodeMaking.SayingsQuery(userId, ids), cancellationToken).ConfigureAwait(false)).ToDictionary(row => row.Text("TranscriptId") ?? string.Empty, row => row.Text("Prompt") ?? string.Empty, StringComparer.Ordinal),
                await RowsAsync(userId, cancellationToken).ConfigureAwait(false));
    }

    // Silver's nodes and the verdicts behind them.
    private Task<(bool Written, string Kept)> KeepAsync(SilverMade made, CancellationToken cancellationToken)
        => WriteAsync(made.Verdicts.Select(verdict => SendEvent.Encode(verdict, SendEvent.NodeVerdictKind)).Concat(made.Nodes.Select(node => SendEvent.Encode(node, SendEvent.SilverNodeKind))).ToList(),
            made.Nodes.Select(node => node.Words), cancellationToken, made.Steps);

    // The rows in one piece or not at all, since a node without its verdicts would be read again, then a vector for each name that has none.
    private async Task<(bool Written, string Kept)> WriteAsync(IReadOnlyList<byte[]> rows, IEnumerable<string> names, CancellationToken cancellationToken, IReadOnlyList<PromptSteps.Row>? steps = null)
    {
        var (sent, unkept) = await SilverTools.SendWithStepsAsync(_sendWhole, rows, steps ?? [], cancellationToken).ConfigureAwait(false);
        if (!sent)
            return (false, "too large to be written in one piece, so nothing was written");
        var (written, said) = await WriteVectorsAsync(names, cancellationToken).ConfigureAwait(false);
        return (written, said + unkept);
    }

    private async Task<(bool Written, string Kept)> WriteVectorsAsync(IEnumerable<string> names, CancellationToken cancellationToken)
    {
        try
        {
            var words = names.Distinct(StringComparer.Ordinal).ToList();
            if (words.Count == 0)
                return (true, "written");
            var has = (await _query(NodeMaking.WithVectorQuery(words), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("Entity") ?? string.Empty).ToHashSet(StringComparer.Ordinal);
            var missing = words.Where(name => !has.Contains(name)).ToList();
            if (missing.Count == 0)
                return (true, "written");
            var vectors = missing.Zip(await _embed(missing, cancellationToken).ConfigureAwait(false)).Where(pair => pair.Second.Vector is { Count: > 0 })
                .Select(pair => SendEvent.Encode(MemoryVectors.Record(pair.First, pair.Second.Vector!, _now()), SendEvent.EntityVectorKind)).ToList();
            if (vectors.Count > 0)
                await _sendRecords(vectors, cancellationToken).ConfigureAwait(false);
            return (true, vectors.Count == missing.Count ? "written" : $"written, {missing.Count - vectors.Count} without a vector");
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The nodes are kept by now, so this is said and never reads as nothing written.
            return (true, $"written, and their vectors failed: {ExceptionText.Of(error)}");
        }
    }

    private static JsonObject Shown(NodeTiers.SilverEdge edge, Waiting read)
        => new()
        {
            ["id"] = edge.SilverEdgeId, ["from"] = edge.SourceId, ["verb"] = edge.Denied ? BronzeNodeMaking.NotWord + edge.Type : edge.Type, ["to"] = edge.TargetId, ["kind"] = edge.Kind, ["verbs"] = Listed(edge.Verbs), ["turnedDown"] = edge.Reason,
            ["said"] = BronzeNodeMaking.SayingOf(edge.SourceId, read.Turns.First(turn => turn.TranscriptId == edge.TranscriptIds[0]).Prompt, read.Rows.Person), ["bronzeEdgeIds"] = Listed(edge.BronzeEdgeIds), ["transcriptIds"] = Listed(edge.TranscriptIds),
        };

    private static JsonObject Shown(NodeTiers.SilverNode node, Heard prompts, KnownNodeTypes types)
        => new()
        {
            ["id"] = node.SilverNodeId, ["words"] = node.Words, ["forms"] = Listed(node.Forms), ["type"] = types.NameOf(node.Type), ["said"] = prompts.Sayings(node.Forms, node.TranscriptIds),
            ["bronzeNodeIds"] = Listed(node.BronzeNodeIds), ["chunkIds"] = Listed(node.ChunkIds), ["transcriptIds"] = Listed(node.TranscriptIds), ["made"] = node.Made.ToString("o"),
        };

    private static JsonObject Shown(NodeTiers.GoldNode node, Heard prompts, KnownNodeTypes types)
        => new()
        {
            ["id"] = node.GoldNodeId, ["words"] = node.Words, ["names"] = Listed(node.Names), ["type"] = types.NameOf(node.Type), ["said"] = prompts.Sayings(node.Names, node.TranscriptIds),
            ["silverNodeIds"] = Listed(node.SilverNodeIds), ["bronzeNodeIds"] = Listed(node.BronzeNodeIds), ["chunkIds"] = Listed(node.ChunkIds), ["transcriptIds"] = Listed(node.TranscriptIds), ["made"] = node.Made.ToString("o"),
        };
}
