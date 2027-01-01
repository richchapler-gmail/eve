using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tool: try_prompts, one message put through the prompts in use for Bronze and Silver, then Silver Node's, then Gold's beside the memories the person has, by the code that makes the real ones. It holds nothing that writes to memory.
// decision-a-try-runs-the-real-prompts-and-keeps-nothing
public sealed class TryPrompts
{
    public sealed record Reply(string Text, string Error, long InputTokens = 0, long CacheWriteTokens = 0, long CacheReadTokens = 0, long OutputTokens = 0)
    {
        // Null when the model has no price.
        public decimal? Cost(CostRateTable rates, string model, DateTimeOffset at)
            => rates.Resolve(model, at)?.Price((int)(InputTokens - CacheWriteTokens - CacheReadTokens), (int)CacheWriteTokens, (int)CacheReadTokens, (int)OutputTokens);
    }

    public delegate Task<Reply> Ask(string model, int maxTokens, string instruction, string given, CancellationToken cancellationToken);

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> _prompts;
    private readonly Func<CancellationToken, Task<Func<ModelJob, (string Size, string? Model)>>> _runsOn;
    private readonly Func<CancellationToken, Task<CostRateTable>> _rates;
    private readonly Ask _ask;
    private readonly EmbedTexts _embed;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<CancellationToken, Task<KnownNodeTypes>> _types;

    public TryPrompts(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> prompts,
        Func<CancellationToken, Task<Func<ModelJob, (string Size, string? Model)>>> runsOn, Func<CancellationToken, Task<CostRateTable>> rates, Ask ask, EmbedTexts embed, Func<DateTimeOffset>? now = null,
        Func<CancellationToken, Task<KnownNodeTypes>>? types = null)
    {
        _types = types ?? (static _ => Task.FromResult(KnownNodeTypes.BuiltWith));
        _query = query;
        _prompts = prompts;
        _runsOn = runsOn;
        _rates = rates;
        _ask = ask;
        _embed = embed;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    // The step after the one just asked, which waits for the page to ask again.
    private sealed class NextStep : Exception;

    // The calls of one try: a reply handed back is given again, one step more is asked of the model, and the step after it ends the answer.
    private sealed class Steps(IReadOnlyList<PromptTrial.Call> replies, Func<ModelPrompt, string, int, CancellationToken, Task<PromptTrial.Call>> ask)
    {
        private readonly Dictionary<string, Queue<PromptTrial.Call>> _told = replies.GroupBy(call => call.Key, StringComparer.Ordinal).ToDictionary(same => same.Key, same => new Queue<PromptTrial.Call>(same), StringComparer.Ordinal);
        private readonly List<PromptTrial.Call?> _calls = [];
        private readonly HashSet<string> _asking = new(StringComparer.Ordinal);
        private bool _answered;

        // In the order they were asked, whichever came back first.
        public IReadOnlyList<PromptTrial.Call> Calls { get { lock (_calls) return _calls.OfType<PromptTrial.Call>().ToList(); } }

        public async Task<(string Text, string Error)> AskAsync(ModelPrompt prompt, string given, int maxTokens, CancellationToken cancellationToken)
        {
            int at;
            lock (_calls)
            {
                if (_told.TryGetValue(PromptTrial.KeyOf(prompt, given), out var waiting) && waiting.TryDequeue(out var told))
                {
                    _calls.Add(told with { Prompt = prompt.Name, Given = given });
                    return (told.Gave, told.Error);
                }
                if (_answered && !_asking.Contains(prompt.Name))
                    throw new NextStep();
                if (_calls.Count >= PromptTrial.MostCalls)
                    throw new InvalidOperationException($"Stopped: a try makes at most {PromptTrial.MostCalls} calls, and this one wanted more.");
                _asking.Add(prompt.Name);
                at = _calls.Count;
                _calls.Add(null);
            }
            var call = await ask(prompt, given, maxTokens, cancellationToken).ConfigureAwait(false);
            lock (_calls)
            {
                _answered = true;
                _calls[at] = call;
            }
            return (call.Gave, call.Error);
        }
    }

    public async Task<JsonNode?> RunAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string said = (JsonKinds.StringOrNull(body[PromptTrial.SaidField]) ?? string.Empty).Trim();
        if (JsonKinds.StringOrNull(body[NameAskingUser.UserIdField]) is not { Length: > 0 } userId)
            return Refused("No person was named, so nothing was tried.");
        if (said.Length is 0 or > PromptTrial.MostCharacters)
            return Refused(said.Length == 0 ? "Type something to try first." : $"Not tried: a try holds at most {PromptTrial.MostCharacters:N0} characters, and this has {said.Length:N0}.");
        var saved = await _prompts(cancellationToken).ConfigureAwait(false);
        var (unsaved, refusal) = PromptTrial.Unsaved(JsonKinds.StringOrNull(body[PromptTrial.UnsavedField]), saved);
        if (refusal is not null)
            return Refused(refusal);
        // The minute is part of what Silver is given, so every step of one try is told the same one.
        var saidAt = DateTimeOffset.TryParse(JsonKinds.StringOrNull(body[PromptTrial.SaidAtField]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var sent) ? sent : _now();

        var names = _query(TurnSummary.PersonNameQuery(userId), cancellationToken);
        var rates = _rates(cancellationToken);
        var runsOn = await _runsOn(cancellationToken).ConfigureAwait(false);
        string person = (await names.ConfigureAwait(false)).Select(row => row.Text("Name")?.Trim()).FirstOrDefault(name => name is { Length: > 0 }) ?? string.Empty;
        // Words not saved yet stand first, so they are the ones found.
        IReadOnlyList<PromptTable.Version> versions = [.. unsaved, .. saved];
        var priced = await rates.ConfigureAwait(false);

        var steps = new Steps(PromptTrial.Replies(JsonKinds.StringOrNull(body[PromptTrial.RepliesField])), async (prompt, given, maxTokens, token) =>
        {
            string model = runsOn(prompt.Job).Model ?? throw new InvalidOperationException($"{prompt.Name} has no model to run on.");
            var askedAt = DateTime.UtcNow;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var reply = await _ask(model, maxTokens, prompt, given, token).ConfigureAwait(false);
            return new PromptTrial.Call(PromptTrial.KeyOf(prompt, given), prompt.Name, given, reply.Text, reply.Error, reply.Cost(priced, model, _now()), clock.ElapsedMilliseconds, askedAt.ToString("O", CultureInfo.InvariantCulture));
        });

        var (silver, gold) = (new JsonArray(), new JsonObject { ["memories"] = new JsonArray(), ["message"] = string.Empty });
        // Told without a time, since a reply handed back takes none here: each call carries its own.
        var effects = new List<PromptSteps.Step>();
        var nodes = new JsonObject { ["nodes"] = new JsonArray(), ["wrong"] = new JsonArray(), ["unread"] = new JsonArray(), ["message"] = string.Empty };
        JsonObject Answer(bool done, string message) => new()
        {
            ["done"] = done, ["message"] = message, [PromptTrial.SaidAtField] = saidAt.ToString("O", CultureInfo.InvariantCulture),
            ["prompts"] = new JsonArray(PromptTrial.Prompts(versions).Select(kept => (JsonNode?)new JsonObject { ["tier"] = kept.Tier.Group, ["tierName"] = kept.Tier.Name, ["name"] = kept.Prompt.Name, ["key"] = kept.Prompt.Key, ["unsaved"] = unsaved.Any(version => version.PromptId == PromptTable.IdOf(kept.Prompt)) }).ToArray()),
            ["calls"] = new JsonArray(steps.Calls.Select(call => (JsonNode?)PromptTrial.Shown(call, PromptTable.Named(call.Prompt, versions)?.Tier)).ToArray()),
            ["silver"] = silver, ["gold"] = gold, ["graph"] = nodes, ["steps"] = new JsonArray(effects.Select(step => (JsonNode?)PromptSteps.Json(step with { Asked = null }, PromptTrial.TranscriptId)).ToArray()),
        };

        try
        {
            var chunkers = PromptTable.InUse(PromptTable.BronzeChunk, versions);
            if (chunkers.Count == 0)
                return Answer(true, PromptTable.NoneInUse(PromptTable.BronzeChunk));
            var replies = new List<string>();
            foreach (var question in ChunkQuestions.OfPerson(new ChunkQuestions.Turn(person, said, string.Empty, []) { Instruction = chunkers[0] }))
            {
                var (text, error) = await BronzeSteps.RunAsync((prompt, given, token) => steps.AskAsync(prompt, given, TurnSummary.MaxTokens, token), chunkers, question.Prompt, cancellationToken).ConfigureAwait(false);
                if (error.Length > 0 && text.Length == 0)
                    return Answer(true, $"{chunkers[0].Name} did not answer, press Try again: {error}");
                replies.Add(text);
            }
            var bronze = PromptTrial.Bronze(replies);
            string named = person.Length > 0 ? person : "the person";
            var written = new List<(string Memory, string Kind)>();
            string message = await SilverAsync().ConfigureAwait(false);
            await NodesAsync().ConfigureAwait(false);
            await GoldAsync().ConfigureAwait(false);
            return Answer(true, message);

            async Task<string> SilverAsync()
            {
                if (bronze.Count == 0)
                    return steps.Calls.Count == 0 ? "Too little was said to ask any prompt about it, so nothing would be remembered." : "Bronze kept nothing that Silver reads, so Silver isn't asked.";
                var talk = new SilverMaking.Talk(named, DisplayTimeZoneSettings.ResolveZone(DisplayTimeZoneSettings.DefaultZone) ?? TimeZoneInfo.Utc,
                    [new SilverMaking.Turn("T1", PromptTrial.TranscriptId, PromptTrial.TranscriptId, saidAt, said, string.Empty)], [], bronze);
                var prompts = PromptTable.InUse(PromptTable.SilverChunk, versions).Select(prompt => prompt.For(named)).ToList();
                if (prompts.Count == 0)
                    return PromptTable.NoneInUse(PromptTable.SilverChunk);
                var (kept, found, unread) = await SilverTools.KeptAsync((prompt, given, token) => steps.AskAsync(prompt, given, SilverMaking.MaxTokens, token), talk, prompts, effects, cancellationToken).ConfigureAwait(false);
                foreach (var draft in kept)
                {
                    silver.Add((JsonNode)PromptTrial.Json(talk, draft));
                    written.Add((draft.Memory, draft.Kind));
                }
                return (found == 0 ? $"{prompts[0].Name} found nothing worth a memory, so no Silver is made." : kept.Count == 0 ? "No memory was written that passed its checks, so no Silver is made."
                    : $"{kept.Count} Silver {(kept.Count == 1 ? "memory" : "memories")}, shown and not kept.") + string.Concat(unread.Select(line => $" {line}."));
            }

            // Nodes are made of the words themselves, so they are tried whether or not a memory was made.
            async Task NodesAsync()
            {
                var words = (await _query(NodeMaking.WordsOfQuery(said), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("NodeId") ?? string.Empty).Where(word => word.Length > 0).ToList();
                nodes["message"] = words.Count == 0 ? "No word of it would go on the graph." : words.Count > NodeMaking.MostNumbered ? $"It holds {words.Count} words, and {NodeMaking.MostNumbered} are read at a time." : string.Empty;
                if (words.Count is 0 or > NodeMaking.MostNumbered)
                    return;
                var (turn, mentions) = PromptTrial.Nodes(said, saidAt, words, bronze);
                var types = await _types(cancellationToken).ConfigureAwait(false);
                var reply = await NodeTools.SilverStepsAsync((prompt, given, token) => steps.AskAsync(prompt, given, NodeMaking.MaxTokens, token), [turn], mentions,
                    prompt => PromptTable.InForce(prompt, versions), types, effects, cancellationToken).ConfigureAwait(false);
                nodes["nodes"] = new JsonArray(reply.Groups.Select(group => (JsonNode?)PromptTrial.Json(group, mentions, types)).ToArray());
                nodes["wrong"] = PromptTrial.Wrong(reply, mentions);
                nodes["unread"] = new JsonArray(reply.Problems.Select(problem => (JsonNode?)problem).ToArray());
                nodes["message"] = reply.Groups.Count == 0 ? "None of its words names a thing." : string.Empty;
            }

            // Each memory just tried looked back from by itself, over what the person really has, so what a real one would join shows. All go a prompt at a time together, so a try is a few steps and not a few for each.
            async Task GoldAsync()
            {
                var prompts = PromptTable.InUse(PromptTable.GoldChunk, versions).Select(prompt => prompt.For(named)).ToList();
                gold["message"] = prompts.Count == 0 ? PromptTable.NoneInUse(PromptTable.GoldChunk) : written.Count == 0 ? "No Silver was made, so there is nothing to join." : string.Empty;
                if (prompts.Count == 0 || written.Count == 0)
                    return;
                var looked = written.Take(GoldMaking.MostByHand).ToList();
                var known = _query(GoldMaking.PairsQuery(userId), cancellationToken);
                var vectors = await _embed(looked.Select(memory => MemoryVectors.TextOf(memory.Memory)).ToList(), cancellationToken).ConfigureAwait(false);
                var near = await Task.WhenAll(vectors.Select(vector => vector.Vector is { Count: > 0 } found ? _query(GoldMaking.NearWordsQuery(userId, found.Select(value => (double)value).ToList()), cancellationToken)
                    : throw new SilverTools.StepFailed("Embedding", $"gave a memory no vector: {vector.Refusal}"))).ConfigureAwait(false);
                var pairs = GoldMaking.ReadPairs(await known.ConfigureAwait(false));
                var made = await Task.WhenAll(looked.Select(async (memory, at) =>
                {
                    IReadOnlyList<GoldMaking.Source> sources = [new GoldMaking.Source("M1", GoldMaking.Silver, PromptTrial.TranscriptId, memory.Memory, memory.Kind, saidAt, saidAt, [], [PromptTrial.TranscriptId], 1) { Who = userId }, .. GoldMaking.Read(near[at], 2)];
                    var (went, draft, met) = await GoldTools.MarryAsync((prompt, given, token) => steps.AskAsync(prompt, given, GoldMaking.MaxTokens, token), userId, sources, prompts, pairs,
                        async pairId => GoldMaking.Read(await _query(GoldMaking.PairQuery(userId, pairId), cancellationToken).ConfigureAwait(false), 1).FirstOrDefault(), cancellationToken).ConfigureAwait(false);
                    return (JsonNode)One(met, went, draft);
                })).ConfigureAwait(false);
                gold["memories"] = new JsonArray(made);

                JsonObject One(IReadOnlyList<GoldMaking.Source> sources, IReadOnlyList<GoldMaking.Step> went, GoldMaking.Draft draft)
                {
                    var stands = GoldMaking.Stands(draft) ? GoldMaking.Married(userId, sources, draft) : null;
                    var one = GoldMaking.Json(sources, went, draft, stands);
                    one["message"] = stands is null ? GoldMaking.WhyNone(sources, draft) : GoldMaking.MadeOf(draft);
                    return one;
                }
            }
        }
        catch (NextStep)
        {
            return Answer(false, string.Empty);
        }
        catch (Exception error) when (error is SilverTools.StepFailed or InvalidOperationException)
        {
            return Answer(true, error.Message);
        }
    }

    private static JsonObject Refused(string why) => new() { ["done"] = true, ["refused"] = true, ["message"] = why };
}
