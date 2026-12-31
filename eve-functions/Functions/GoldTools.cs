using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// One Silver memory at a time married with the Silver and Gold that say the same, by whichever Gold Chunk prompts the Prompts table has in use, in their order.
// This finds what is close and carries the Gold from one prompt to the next; it names no prompt, and keeps what they made only when told to.
public sealed class GoldTools
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly SilverTools.Ask _ask;
    private readonly Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> _prompts;
    private readonly Func<ModelPrompt, string> _model;
    private readonly EmbedTexts _embed;
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> _sendWhole;
    private readonly Func<DateTimeOffset> _now;

    public GoldTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, SilverTools.Ask ask, Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> prompts,
        Func<ModelPrompt, string> model, EmbedTexts embed, Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> sendWhole, Func<DateTimeOffset>? now = null)
    {
        _query = query;
        _ask = ask;
        _prompts = prompts;
        _model = model;
        _embed = embed;
        _sendWhole = sendWhole;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    private static JsonObject Said(string message) => new() { ["message"] = message };

    // MCP tool: the Gold the prompts in use would make of up to five Silver memories, each looked back from by itself; written only where keep is true.
    public async Task<JsonNode?> MakeByHandAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (JsonKinds.StringOrNull(body[NameAskingUser.UserIdField]) is not { Length: > 0 } userId)
            return Said("No person was named, so no Gold is made.");
        var named = OperationalAnswer.Strings(body, GoldMaking.SilverField).Distinct(StringComparer.Ordinal).ToList();
        if (named.Count > GoldMaking.MostByHand)
            return Said($"Name at most {GoldMaking.MostByHand} Silver memories by id, or none for the newest; nothing was read.");
        string asked = (JsonKinds.StringOrNull(body[GoldMaking.SizeField]) ?? string.Empty).Trim();
        string? size = new[] { ModelSizes.Small, ModelSizes.Medium }.FirstOrDefault(each => string.Equals(each, asked, StringComparison.OrdinalIgnoreCase));
        if (asked.Length > 0 && size is null)
            return Said($"{GoldMaking.SizeField} is {ModelSizes.Small} or {ModelSizes.Medium}; nothing was read.");

        bool keep = body[GoldMaking.KeepField] is JsonValue told && told.TryGetValue(out bool kept) && kept;

        var inForce = _prompts(cancellationToken);
        var names = _query(TurnSummary.PersonNameQuery(userId), cancellationToken);
        var fresh = GoldMaking.Read(await _query(GoldMaking.NewQuery(userId, named), cancellationToken).ConfigureAwait(false), 1);
        string person = (await names.ConfigureAwait(false)).Select(row => row.Text("Name")?.Trim()).FirstOrDefault(name => name is { Length: > 0 }) ?? "the person";
        var prompts = PromptTable.InUse(PromptTable.GoldChunk, await inForce.ConfigureAwait(false));
        if (prompts.Count == 0)
            return Said(PromptTable.NoneInUse(PromptTable.GoldChunk));
        if (fresh.Count == 0)
            return Said(named.Count == 0 ? "They have no Silver yet, so there is nothing to marry." : "No Silver of theirs now has any of these ids, each is in a Gold already, or each holds both their words and eve's.");
        var sent = prompts.Select(prompt => prompt.For(person) with { Job = size is null ? prompt.Job : JobModels.AtSize(size) }).ToList();

        var answers = new JsonArray();
        // Every memory married in this call, by its id, with the Gold it is in now.
        var married = new Dictionary<string, GoldMaking.Source>(StringComparer.Ordinal);
        int made = 0;
        // One made in this call stands before the one the table holds.
        async Task<GoldMaking.Source?> OfPairAsync(string pairId)
            => married.Values.FirstOrDefault(gold => gold.Id == pairId) ?? GoldMaking.Read(await _query(GoldMaking.PairQuery(userId, pairId), cancellationToken).ConfigureAwait(false), 1).FirstOrDefault();
        foreach (var memory in fresh)
        {
            // The one a new memory was just married with has its Gold; asking again from its side would make the same one twice.
            if (married.ContainsKey(memory.Id))
            {
                answers.Add((JsonNode)new JsonObject { ["memory"] = memory.Memory, ["message"] = "Married just above." });
                continue;
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            JsonObject one;
            try
            {
                var near = GoldMaking.InHand(GoldMaking.Read(await _query(GoldMaking.NearQuery(userId, memory.Id, again: !keep), cancellationToken).ConfigureAwait(false), 2), married);
                IReadOnlyList<GoldMaking.Source> sources = [memory with { Label = "M1" }, .. near];
                IReadOnlyList<GoldMaking.Step> steps = [];
                var draft = GoldMaking.Nothing;
                if (near.Count > 0)
                    (steps, draft, sources) = await MarryAsync(_ask, userId, sources, sent, OfPairAsync, cancellationToken).ConfigureAwait(false);
                var gold = GoldMaking.Stands(draft) ? GoldMaking.Married(userId, sources, draft) : null;
                if (keep && near.Count > 0)
                    await KeepAsync(userId, sources, draft, gold, _model(sent[^1]), cancellationToken).ConfigureAwait(false);
                one = GoldMaking.Json(sources, steps, draft, gold);
                one["message"] = gold is not null ? $"Married with {draft.Sources.Count - 1}" : near.Count == 0 ? "Nothing is close to it, so no model was asked." : draft.Dropped.Length > 0 ? $"Taken out: {draft.Dropped}" : "Nothing close to it is the same matter.";
                if (gold is not null)
                {
                    made++;
                    // What stood in a Gold this one took in stands in this one now.
                    var taken = sources.Where(source => draft.Sources.Contains(source.Label, StringComparer.Ordinal)).Select(source => source.Id).ToHashSet(StringComparer.Ordinal);
                    foreach (string id in married.Where(each => taken.Contains(each.Value.Id)).Select(each => each.Key).Concat(taken).ToList())
                        married[id] = gold;
                }
            }
            catch (SilverTools.StepFailed error)
            {
                one = new JsonObject { ["memory"] = memory.Memory, ["message"] = $"{GoldMaking.FailedPrefix}{error.Message}" };
            }
            one["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1);
            answers.Add((JsonNode)one);
        }
        return new JsonObject { ["message"] = $"{fresh.Count} Silver looked back from, {made} Gold made, {(keep ? "kept" : "shown and not kept")}, {PromptTable.Used(prompts)}", ["memories"] = answers };
    }

    // The Gold, the end of each Gold it took in, its vector and the look back that was paid for, in one send or not at all. A look back that married nothing is written too, so it isn't paid for twice.
    private async Task KeepAsync(string userId, IReadOnlyList<GoldMaking.Source> sources, GoldMaking.Draft draft, GoldMaking.Source? gold, string model, CancellationToken cancellationToken)
    {
        var made = _now();
        var records = new List<byte[]>
        {
            SendEvent.Encode(new GoldMaking.Comparison(userId, sources[0].Id, sources.Skip(1).Select(source => source.Id).ToList(), gold?.Id ?? string.Empty,
                sources.SelectMany(source => source.TranscriptIds).Distinct(StringComparer.Ordinal).ToList(), model, made.UtcDateTime), SendEvent.GoldComparisonKind),
        };
        if (gold is not null)
        {
            string words = MemoryVectors.TextOf(gold.Memory);
            var vector = (await _embed([words], cancellationToken).ConfigureAwait(false)).FirstOrDefault();
            // Recall finds a memory by its vector, so one written without it would be kept and never found.
            if (vector?.Vector is not { Count: > 0 } found)
                throw new SilverTools.StepFailed("Embedding", $"gave a memory no vector: {vector?.Refusal}");
            records.AddRange(GoldMaking.Rows(userId, sources, draft, gold, model, made.UtcDateTime).Select(row => SendEvent.Encode(row, SendEvent.GoldChunkKind)));
            records.Add(SendEvent.Encode(MemoryVectors.Record(words, found, made), SendEvent.EntityVectorKind));
        }
        if (!await _sendWhole(records, cancellationToken).ConfigureAwait(false))
            throw new SilverTools.StepFailed("Writing", "the Gold was too large for one send");
    }

    // The prompts in use, in order, each handed the memories and the Gold as the one before left it. Once none is standing there is nothing to improve, so no more are asked.
    // Once its subject and topic are named, the current Gold of the two is handed to the prompts after, or a second would be made of them.
    public static async Task<(IReadOnlyList<GoldMaking.Step> Steps, GoldMaking.Draft Gold, IReadOnlyList<GoldMaking.Source> Sources)> MarryAsync(SilverTools.Ask ask, string userId, IReadOnlyList<GoldMaking.Source> sources, IReadOnlyList<ModelPrompt> prompts,
        Func<string, Task<GoldMaking.Source?>> ofPair, CancellationToken cancellationToken)
    {
        var zone = DisplayTimeZoneSettings.ResolveZone(DisplayTimeZoneSettings.DefaultZone) ?? TimeZoneInfo.Utc;
        var gold = GoldMaking.Nothing;
        var steps = new List<GoldMaking.Step>();
        foreach (var prompt in prompts)
        {
            gold = GoldMaking.Changed(gold, await SilverTools.AskAsync(ask, prompt, GoldMaking.Handed(sources, gold, zone), GoldMaking.ReadChange, cancellationToken).ConfigureAwait(false), sources);
            string pairId = GoldMaking.PairOf(userId, sources, gold);
            gold = GoldMaking.OfOnePair(pairId, sources, gold);
            steps.Add(new GoldMaking.Step(prompt.Name, gold));
            if (!GoldMaking.Stands(gold))
                break;
            if (pairId.Length > 0 && sources.All(source => source.Id != pairId) && await ofPair(pairId).ConfigureAwait(false) is { } current)
                sources = [.. sources, current with { Label = $"M{sources.Count + 1}" }];
        }
        return (steps, GoldMaking.NotOverAnother(GoldMaking.PairOf(userId, sources, gold), sources, gold), sources);
    }
}
