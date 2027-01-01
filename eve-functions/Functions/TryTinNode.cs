using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Private, run by an MCP tool: try_recall's things, one prompt's things found by each of TinNaming's ways at once, with what each gave, the nodes it would match, its cost and the wait
// it would add. It writes a Costs row for each call and nothing else. decision-a-try-runs-the-real-prompts-and-keeps-nothing
public sealed class TryTinNode(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> table, EnrichPrompt.QueryRows rows, Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> prompts,
    Func<CancellationToken, Task<Func<ModelJob, (string Size, string? Model)>>> runsOn, Func<CancellationToken, Task<CostRateTable>> rates, TryPrompts.Ask ask, EmbedTexts embed,
    Func<CancellationToken, Task<KnownNodeTypes>> types, Func<DateTimeOffset>? now = null)
{
    // What one way found before its names are matched: its own wait, and the call's where the model was asked.
    private sealed record Found(TinNaming.Way Way, IReadOnlyList<TinNaming.Named> Named, long Wait, long Asked = 0, decimal? Cost = null, string Gave = "", string Error = "");

    public async Task<JsonObject> RunAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string prompt = (JsonKinds.StringOrNull(body[NodeRecall.PromptField]) ?? string.Empty).Trim();
        string userId = (JsonKinds.StringOrNull(body[NameAskingUser.UserIdField]) ?? string.Empty).Trim();
        if (prompt.Length is 0 or > PromptTrial.MostCharacters || userId.Length == 0)
            return Refused(userId.Length == 0 ? EnrichPrompt.NoUserMessage : $"A try takes between 1 and {PromptTrial.MostCharacters:N0} characters, and this has {prompt.Length:N0}.");

        var (words, model, unsaved, refusal) = await TriedAsync(body, cancellationToken).ConfigureAwait(false);
        if (refusal is not null)
            return Refused(refusal);
        var settings = rows(RecallQueries.Settings(null), cancellationToken);
        var priced = rates(cancellationToken);
        var known = types(cancellationToken);
        await Task.WhenAll(settings, priced, known).ConfigureAwait(false);
        double bar = JsonKinds.TryReadPythonFloat(body[NodeRecall.NodeScoreField], out double given) ? given
            : JsonKinds.TryReadPythonFloat((await settings.ConfigureAwait(false)).FirstOrDefault()?["NodeScore"], out double set) ? set : RecallRankSetting.NodeScore.Default;

        // Both guides at once, as a turn would read them, so each is timed beside the other.
        var dictionaries = TimedAsync(async () => (await EnrichPrompt.ParsePromptAsync(prompt, userId, rows, new EnrichClock(), cancellationToken).ConfigureAwait(false)).Terms.Select(term => term.Noun).Distinct(StringComparer.Ordinal).ToList());
        var vector = TimedAsync(async () => (await embed([prompt], cancellationToken).ConfigureAwait(false))[0]);
        var (promptVector, vectorWait) = await vector.ConfigureAwait(false);
        if (promptVector.Vector is not { Count: > 0 } numbers)
            return Refused($"The words have no vector, so no node could be found near them: {promptVector.Refusal}");
        string nearest = TinNaming.NearestQuery(userId, RecallQueries.Shortened(new JsonArray(numbers.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray())));
        var (nodeRows, nodesWait) = await TimedAsync(() => table(nearest, cancellationToken)).ConfigureAwait(false);
        var offered = TinNaming.ReadNearest(nodeRows, await known.ConfigureAwait(false));
        var (said, wordsWait) = await dictionaries.ConfigureAwait(false);

        var costs = await priced.ConfigureAwait(false);
        var asked = (await Task.WhenAll(TinNaming.Ways.Where(way => way.Asked).Select(AskAsync)).ConfigureAwait(false)).ToList();
        var alone = asked.Single(found => found.Way is { Words: false, Nodes: false });
        var ways = TinNaming.Ways.Select(way => way.Asked ? asked.Single(found => found.Way == way)
            : way.Joined ? alone with { Way = way, Named = TinNaming.Joined(alone.Named, said), Wait = Math.Max(alone.Wait, wordsWait), Cost = null }
            : new Found(way, said.Select(word => new TinNaming.Named(word, null)).ToList(), wordsWait)).ToList();

        // Every way's names are matched in one read, so none is matched against a graph that had moved on.
        var names = ways.SelectMany(way => way.Named).Where(each => each.Picked is null).Select(each => each.Name.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();
        var ((near, unmatched), matchWait) = await TimedAsync(() => MatchAsync(names, bar, userId, cancellationToken)).ConfigureAwait(false);

        return new JsonObject
        {
            ["prompt"] = prompt, ["model"] = model, ["words"] = !unsaved && words.Version is { } version ? $"version {version.ToString(CultureInfo.InvariantCulture)}" : "not saved", [NodeRecall.NodeScoreField] = bar,
            ["ways"] = new JsonArray(ways.Select(way => (JsonNode?)Json(way, near, bar)).ToArray()),
            ["offered"] = new JsonArray(offered.Select(node => (JsonNode?)$"#{node.Number} {node.Node}").ToArray()),
            ["milliseconds"] = new JsonObject { ["dictionaries"] = wordsWait, ["vector"] = vectorWait, ["nodes"] = nodesWait, ["matching"] = matchWait },
            ["message"] = unmatched,
        };

        async Task<Found> AskAsync(TinNaming.Way way)
        {
            var (reply, took) = await TimedAsync(() => ask(model, TinNaming.MaxTokens, TinNaming.Told(words, way.Words, way.Nodes), TinNaming.Given(prompt, way.Words ? said : [], way.Nodes ? offered : []), cancellationToken)).ConfigureAwait(false);
            // What it is shown has to be read first, and the slower of the two is the wait.
            long before = Math.Max(way.Words ? wordsWait : 0, way.Nodes ? vectorWait + nodesWait : 0);
            return new(way, TinNaming.Read(reply.Text, offered), before + took, took, reply.Cost(costs, model, (now ?? (() => DateTimeOffset.UtcNow))()), reply.Text, reply.Error);
        }
    }

    // try_recall's turn by the Tin Node prompt: one prompt's things as a turn would be given them, though the prompt is off; or why not.
    public async Task<(NameThings.Asker? Names, JsonObject? Refused)> NamesAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (words, model, _, refusal) = await TriedAsync(body, cancellationToken).ConfigureAwait(false);
        return refusal is not null ? (null, Refused(refusal)) : (new NameThings(_ => Task.FromResult<IReadOnlyList<ModelPrompt>>([words]), async (prompt, _, given, token) =>
        {
            var reply = await ask(model, TinNaming.MaxTokens, prompt, given, token).ConfigureAwait(false);
            return (reply.Text, reply.Error);
        }).RunAsync, null);
    }

    // The words tried and the model they run on. Its words as saved are tried though it is off, which is when a try is wanted.
    private async Task<(ModelPrompt Words, string Model, bool Unsaved, string? Refusal)> TriedAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var saved = await prompts(cancellationToken).ConfigureAwait(false);
        string unsaved = JsonKinds.StringOrNull(body[PromptTrial.UnsavedField]) ?? string.Empty;
        var words = PromptTable.InForce(ThingPrompts.TinNode, saved);
        if (!string.IsNullOrWhiteSpace(unsaved))
        {
            var (tried, refusal) = PromptTrial.InUse(PromptTable.TinNode, unsaved, saved);
            if (refusal is not null)
                return (words, string.Empty, true, refusal);
            words = tried[0];
        }
        string? model = (await runsOn(cancellationToken).ConfigureAwait(false))(words.Job).Model;
        return (words, model ?? string.Empty, !string.IsNullOrWhiteSpace(unsaved), model is null ? $"{words.Name} has no model to run on." : null);
    }

    // The nearest node to each name and how near, and why a name has none.
    private async Task<(IReadOnlyDictionary<string, (string Node, string Tier, double Score)> Near, string Why)> MatchAsync(IReadOnlyList<string> names, double bar, string userId, CancellationToken cancellationToken)
    {
        var near = new Dictionary<string, (string, string, double)>(StringComparer.Ordinal);
        if (names.Count == 0)
            return (near, string.Empty);
        var vectors = await embed(names, cancellationToken).ConfigureAwait(false);
        var asked = NodeRecall.Asked.Of(names.Zip(vectors).Where(pair => pair.Second.Vector is { Count: > 0 })
            .Select(pair => new PromptWord(pair.First, TranscriptEntities.NounKind, new JsonArray(pair.Second.Vector!.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()), string.Empty)), bar);
        if (asked.Words.Count > 0)
            foreach (var word in NodeRecall.Shown(asked, await rows(NodeRecall.NearestQuery(asked, userId), cancellationToken).ConfigureAwait(false)).OfType<JsonObject>())
                if ((word["nearest"] as JsonArray)?.FirstOrDefault() is JsonObject first && JsonKinds.TryReadPythonFloat(first["score"], out double score))
                    near[word["word"]!.ToString()] = (first["node"]?.ToString() ?? string.Empty, first["tier"]?.ToString() ?? string.Empty, score);
        var without = names.Zip(vectors).Where(pair => pair.Second.Vector is not { Count: > 0 }).Select(pair => pair.First).ToList();
        return (near, without.Count == 0 ? string.Empty : $"No vector, so not matched: {string.Join(", ", without)}");
    }

    private static JsonObject Json(Found found, IReadOnlyDictionary<string, (string Node, string Tier, double Score)> near, double bar) => new()
    {
        ["way"] = found.Way.Name, ["wait"] = found.Wait, ["asked"] = found.Asked, ["cost"] = found.Cost is { } cost ? Math.Round(cost, 8) : null, ["error"] = found.Error, ["gave"] = found.Gave,
        ["things"] = new JsonArray(found.Named.Select(each =>
        {
            var (node, tier, score) = each.Picked is { } picked ? (picked.Node, picked.Tier, (double?)null) : near.TryGetValue(each.Name.ToLowerInvariant(), out var closest) ? (closest.Node, closest.Tier, closest.Score) : (string.Empty, string.Empty, null);
            return (JsonNode?)new JsonObject { ["name"] = each.Name, ["picked"] = each.Picked is not null, ["node"] = node, ["tier"] = tier, ["score"] = score, ["matched"] = each.Picked is not null || score >= bar };
        }).ToArray()),
    };

    private static async Task<(T Answer, long Milliseconds)> TimedAsync<T>(Func<Task<T>> work)
    {
        var clock = Stopwatch.StartNew();
        var answer = await work().ConfigureAwait(false);
        return (answer, clock.ElapsedMilliseconds);
    }

    private static JsonObject Refused(string why) => new() { ["refused"] = true, ["message"] = why };
}
