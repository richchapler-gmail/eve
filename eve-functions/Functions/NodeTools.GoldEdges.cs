using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Gold edges, made of the Silver ones between two Gold nodes: on the five-minute clock while Join Edges is in use, and a few by hand, shown and kept only when told to.
// decision-a-gold-edge-is-found-again-from-the-silver-behind-it
public sealed partial class NodeTools
{
    // Which pairs of things have failed, so what fails every time is let go.
    public ClockTries? EdgeTries { get; init; }

    // What one making of Gold edges came to: every row to keep, those ended and those put into another among them.
    private sealed record GoldEdgesMade(IReadOnlyList<NodeTiers.GoldEdge> Edges, IReadOnlyList<GoldEdgeMaking.Line> Lines, IReadOnlyDictionary<string, NodeTiers.GoldNode> Ends, IReadOnlyList<PromptSteps.Step> Steps, IReadOnlyList<string> Problems,
        IReadOnlyList<string> Pairs, string Model, long InputTokens, long OutputTokens, string Failure)
    {
        public static GoldEdgesMade None { get; } = new([], [], new Dictionary<string, NodeTiers.GoldNode>(), [], [], [], string.Empty, 0, 0, string.Empty);

        public string Told => $"{Edges.Count(edge => edge.IsCurrent)} lines between {Pairs.Count} pairs of things, {Edges.Count(edge => edge.ReplacedBy.Length > 0)} ended by a later one, {Problems.Count} parts of a reply not read";
    }

    // The next pairs of things with something said of them that no Gold edge of theirs holds: what code can tell is put together, then Join Edges reads the pairs with several lines and Name Relations
    // names the lines that have no name. A line kept before keeps its name and its id. Nothing is written here.
    private async Task<GoldEdgesMade> GoldEdgesAsync(string userId, BronzeRows rows, GoldMaking.Failed failed, IReadOnlyList<PromptTable.Version> versions, CancellationToken cancellationToken)
    {
        var due = await _query(GoldEdgeMaking.DueQuery(rows, userId, failed), cancellationToken).ConfigureAwait(false);
        var pairs = due.Select(row => row.Text("Pair") ?? string.Empty).Where(pair => pair.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        // Those that failed are taken by themselves, and each alone, so one the model can't answer for takes no other with it.
        pairs = pairs.Any(pair => !failed.Again.Contains(pair, StringComparer.Ordinal)) ? pairs.Where(pair => !failed.Again.Contains(pair, StringComparer.Ordinal)).ToList() : pairs.Take(1).ToList();
        if (pairs.Count == 0)
            return GoldEdgesMade.None;
        var silver = GoldEdgeMaking.Silvers(due);
        // As many pairs as a prompt has room for; one alone is taken however much is said of it.
        int room = GoldEdgeMaking.MostLines;
        pairs = pairs.Where((pair, at) => (room -= silver.Where(each => each.Pair == pair).Select(each => (each.Verb, each.From, each.Denied, each.Kind)).Distinct().Count()) >= 0 || at == 0).ToList();
        silver = silver.Where(each => pairs.Contains(each.Pair, StringComparer.Ordinal)).ToList();
        var golds = (await _query(GoldEdgeMaking.GoldOfQuery(userId, pairs), cancellationToken).ConfigureAwait(false)).Select(GoldEdgeMaking.Gold).ToList();
        var ends = silver.Count == 0 ? [] : (await _query(NodeMaking.GoldQuery(userId, silver.SelectMany(each => new[] { each.From, each.To }).Distinct(StringComparer.Ordinal).ToList(), [], []), cancellationToken).ConfigureAwait(false))
            .Select(NodeMaking.Gold).GroupBy(node => node.GoldNodeId, StringComparer.Ordinal).ToDictionary(same => same.Key, same => same.Last(), StringComparer.Ordinal);
        string Named(string id) => ends.TryGetValue(id, out var node) ? node.Words : id;

        var (lines, emptied) = GoldEdgeMaking.Lines(silver, golds);
        var ended = GoldEdgeMaking.EndedBefore(lines);
        var inUse = PromptTable.InUse(PromptTable.GoldEdge, versions);
        var join = inUse.FirstOrDefault(each => each.Key == GoldEdgeMaking.JoinEdges.Key) ?? PromptTable.InForce(GoldEdgeMaking.JoinEdges, versions);
        string model = await _modelFor(JobModels.WholeGold, cancellationToken).ConfigureAwait(false);
        var types = await _types(cancellationToken).ConfigureAwait(false);
        var said = await PromptsAsync(userId, lines.Select(line => line.TranscriptIds[^1]), cancellationToken).ConfigureAwait(false);
        string Sentence(GoldEdgeMaking.Line line) => said.Sayings(new[] { line.From, line.To }.SelectMany(id => ends.TryGetValue(id, out var node) ? node.Names.Prepend(node.Words) : []).Distinct(StringComparer.Ordinal).ToList(), [line.TranscriptIds[^1]]);
        long inputTokens = 0, outputTokens = 0;
        var (steps, problems, read) = (new List<PromptSteps.Step>(), new List<string>(), (IReadOnlyList<GoldEdgeMaking.Ended>)[]);
        async Task<(string Text, string Error)> ask(ModelPrompt instruction, string given, CancellationToken token)
        {
            var (text, error, readTokens, wroteTokens) = await _ask(model, instruction, given, silver.SelectMany(each => each.TranscriptIds).Distinct(StringComparer.Ordinal).ToList(), token).ConfigureAwait(false);
            (inputTokens, outputTokens) = (inputTokens + readTokens, outputTokens + wroteTokens);
            return (text, error);
        }
        void Together(IReadOnlyList<IReadOnlyList<int>> same)
        {
            (lines, read) = GoldEdgeMaking.Together(lines, same, read);
            ended = GoldEdgeMaking.EndedBefore(lines);
        }
        try
        {
            if (GoldEdgeMaking.ToJoin(lines, ended) is { Count: > 0 } places)
            {
                var asked = places.Select(at => lines[at]).ToList();
                var (reply, joinedIn) = await SilverTools.AskTimedAsync(ask, join, GoldEdgeMaking.JoinPrompt(asked, Named, Sentence), text => GoldEdgeMaking.ReadJoined(text, asked), cancellationToken).ConfigureAwait(false);
                steps.Add(GoldEdgeMaking.Joined(join, asked, reply, Named, joinedIn));
                problems.AddRange(reply.Problems);
                read = reply.Changed.Select(each => new GoldEdgeMaking.Ended(places[each.Before], places[each.After])).ToList();
                Together(reply.Same.Select(set => (IReadOnlyList<int>)set.Select(at => places[at]).ToList()).ToList());
            }
            var unnamed = Enumerable.Range(0, lines.Count).Where(at => lines[at].Relation.Length == 0).ToList();
            if (unnamed.Count > 0)
            {
                var given = unnamed.Select(at => lines[at]).ToList();
                var names = new GoldEdgeMaking.NameReply(new Dictionary<int, (string, string, string)>(), []);
                if (inUse.FirstOrDefault(each => each.Key == GoldEdgeMaking.NameRelations.Key) is { } name)
                {
                    var known = (await _query(GoldEdgeMaking.InUseQuery(userId), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("Relation") ?? string.Empty).Where(each => each.Length > 0).ToList();
                    (names, var namedIn) = await SilverTools.AskTimedAsync(ask, name, GoldEdgeMaking.NamePrompt(given, known, Named, id => types.NameOf(ends.TryGetValue(id, out var node) ? node.Type : NodeMaking.OtherType), Sentence), text => GoldEdgeMaking.ReadNames(text, given, Named), cancellationToken).ConfigureAwait(false);
                    steps.Add(GoldEdgeMaking.Named(name, given, names, Named, namedIn));
                    problems.AddRange(names.Problems);
                }
                var now = lines.ToList();
                foreach (var (at, place) in unnamed.Select((at, place) => (at, place)))
                    now[at] = names.Names.TryGetValue(place, out var naming) ? now[at] with { From = naming.From, To = naming.To, Relation = naming.Relation } : GoldEdgeMaking.ByItsVerb(now[at]);
                lines = now;
            }
            Together(GoldEdgeMaking.OfOneName(lines, [.. ended.Concat(read)]));
            return new(GoldEdgeMaking.Made(userId, lines, GoldEdgeMaking.Settled(lines, ended, read), emptied, model, _now().UtcDateTime), lines, ends, steps, problems, pairs, model, inputTokens, outputTokens, string.Empty);
        }
        catch (SilverTools.StepFailed error)
        {
            return GoldEdgesMade.None with { Pairs = pairs, Model = model, InputTokens = inputTokens, OutputTokens = outputTokens, Failure = error.Message };
        }
    }

    private Task<(bool Written, string Kept)> KeepAsync(string userId, GoldEdgesMade made, CancellationToken cancellationToken)
        => WriteAsync(made.Edges.Select(edge => SendEvent.Encode(edge, SendEvent.GoldEdgeKind)).ToList(), [], cancellationToken, PromptSteps.Rows(userId, made.Steps, _now().UtcDateTime));

    private static bool EdgesOn(IReadOnlyList<PromptTable.Version> versions) => PromptTable.InUse(PromptTable.GoldEdge, versions).Any(each => each.Key == GoldEdgeMaking.JoinEdges.Key);

    // The next Gold edges by hand, shown though Join Edges is off so its words can be tried, and written only while it is on.
    private async Task<JsonNode?> MakeGoldEdgesAsync(string userId, string unsaved, bool write, CancellationToken cancellationToken)
    {
        if (write && unsaved.Trim().Length > 0)
            return Said("Words that are not saved are only tried, so nothing made by them is written; nothing was read.");
        var saved = await _prompts(cancellationToken).ConfigureAwait(false);
        var (tried, refusal) = PromptTrial.Unsaved(unsaved, saved, PromptTable.Standing(saved).Where(kept => kept.Tier == PromptTable.GoldEdge).ToList(), asBuilt: true);
        if (refusal is not null)
            return Said(refusal);
        if (write && !EdgesOn(saved))
            return Said($"{PromptTable.NameOf(GoldEdgeMaking.JoinEdges.Key)} is off under Prompts, so no line is kept; leave write out to see what it would make.");
        var rows = await RowsAsync(userId, cancellationToken).ConfigureAwait(false);
        var made = !rows.ByPrompt ? GoldEdgesMade.None : await GoldEdgesAsync(userId, rows, GoldMaking.Failed.None, [.. tried, .. saved], cancellationToken).ConfigureAwait(false);
        if (made.Failure.Length > 0)
            return Said($"Nothing was made: {made.Failure}");
        if (made.Pairs.Count == 0)
            return Said("Every join that stands between two Gold nodes is in its line already, so there is none to make.");
        var (written, kept) = write ? await KeepAsync(userId, made, cancellationToken).ConfigureAwait(false) : (false, "nothing was written");
        AnswerInvoke.FailureLog?.Info($"{NodeMaking.GoldFunctionName}: {made.Told}, {kept}, on {made.Model}", LogTypes.Function);
        string Named(string id) => made.Ends.TryGetValue(id, out var node) ? node.Words : id;
        return new JsonObject
        {
            ["message"] = $"{made.Told}, {kept}", ["written"] = written,
            ["edges"] = new JsonArray(made.Edges.Take(made.Lines.Count).Select((edge, at) => (JsonNode)new JsonObject
            {
                ["id"] = edge.GoldEdgeId, ["from"] = Named(edge.FromGoldNodeId), ["relation"] = (edge.Denied ? BronzeNodeMaking.NotWord : string.Empty) + edge.Relation, ["to"] = Named(edge.ToGoldNodeId), ["kind"] = edge.Kind, ["said"] = edge.Said.ToString("o"),
                ["endedBy"] = edge.ReplacedBy, ["ways"] = Listed(made.Lines[at].Ways(Named)), ["silverEdgeIds"] = Listed(edge.SilverEdgeIds), ["transcriptIds"] = Listed(edge.TranscriptIds),
            }).ToArray()),
            ["gone"] = Listed(made.Edges.Skip(made.Lines.Count).Select(edge => edge.GoldEdgeId)), ["unread"] = Listed(made.Problems), ["model"] = made.Model, ["inputTokens"] = made.InputTokens, ["outputTokens"] = made.OutputTokens,
        };
    }

    // Private, run by Data Factory's clock through run_waiting_jobs: the pairs of things whose Gold edge is due, some a person a tick, while Join Edges is in use.
    // What it did in a line, null when it is off or nothing is due, when no model is asked.
    public async Task<string?> MakeEdgesDueAsync(Func<bool> more, CancellationToken cancellationToken)
    {
        var versions = await _prompts(cancellationToken).ConfigureAwait(false);
        if (!EdgesOn(versions) || !await _byPrompt(cancellationToken).ConfigureAwait(false))
            return null;
        var tries = EdgeTries is null ? GoldMaking.Failed.None : await EdgeTries.ReadAsync(cancellationToken).ConfigureAwait(false);
        var told = new List<string>();
        foreach (string userId in (await _query(GoldEdgeMaking.PeopleQuery, cancellationToken).ConfigureAwait(false)).Select(row => row.Text("UserId") ?? string.Empty).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal))
        {
            if (!more())
                break;
            var made = await GoldEdgesAsync(userId, await RowsAsync(userId, cancellationToken).ConfigureAwait(false), tries, versions, cancellationToken).ConfigureAwait(false);
            if (made.Pairs.Count == 0)
                continue;
            var (written, kept) = made.Failure.Length > 0 ? (false, made.Failure) : await KeepAsync(userId, made, cancellationToken).ConfigureAwait(false);
            // Too much to write in one piece fails the same way every time too, so it is counted and let go like any other.
            told.Add(written ? $"{made.Told}, {kept}" : $"none made{ClockTries.Told(made.Pairs.Count, EdgeTries is null ? 0 : await EdgeTries.FailedAsync(made.Pairs, cancellationToken).ConfigureAwait(false), kept)}");
        }
        return told.Count == 0 ? null : string.Join("; ", told);
    }
}
