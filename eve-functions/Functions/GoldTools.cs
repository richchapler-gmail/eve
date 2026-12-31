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
    private readonly SilverTools.AskFor _ask;
    private readonly Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> _prompts;
    private readonly Func<ModelPrompt, string> _model;
    private readonly EmbedTexts _embed;
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> _sendWhole;
    private readonly Func<DateTimeOffset> _now;
    private readonly ClockTries? _tries;

    public GoldTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, SilverTools.AskFor ask, Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> prompts,
        Func<ModelPrompt, string> model, EmbedTexts embed, Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> sendWhole, Func<DateTimeOffset>? now = null, ClockTries? tries = null)
    {
        _query = query;
        _ask = ask;
        _prompts = prompts;
        _model = model;
        _embed = embed;
        _sendWhole = sendWhole;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _tries = tries;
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

        string unsaved = JsonKinds.StringOrNull(body[PromptTrial.UnsavedField]) ?? string.Empty;
        if (keep && unsaved.Trim().Length > 0)
            return Said("Words that are not saved are only tried, so nothing made by them is kept; nothing was read.");

        var inForce = _prompts(cancellationToken);
        var known = _query(GoldMaking.PairsQuery(userId), cancellationToken);
        var names = _query(TurnSummary.PersonNameQuery(userId), cancellationToken);
        var fresh = GoldMaking.Read(await _query(GoldMaking.NewQuery(userId, named), cancellationToken).ConfigureAwait(false), 1);
        string person = (await names.ConfigureAwait(false)).Select(row => row.Text("Name")?.Trim()).FirstOrDefault(name => name is { Length: > 0 }) ?? "the person";
        var saved = await inForce.ConfigureAwait(false);
        var pairs = GoldMaking.ReadPairs(await known.ConfigureAwait(false));
        // One named here is tried though it is off, so all six can be seen at work before any is turned on.
        var (prompts, refusal) = PromptTrial.InUse(PromptTable.GoldChunk, unsaved, saved);
        if (refusal is not null)
            return Said(refusal);
        if (fresh.Count == 0)
            return Said(named.Count == 0 ? "They have no Silver yet, so there is nothing to marry." : "No Silver of theirs now has any of these ids, each is in a Gold already, or each holds both their words and eve's.");
        var sent = prompts.Select(prompt => prompt.For(person) with { Job = size is null ? prompt.Job : JobModels.AtSize(size) }).ToList();
        var (answers, made) = await MakeAsync(userId, fresh, sent, pairs, keep, byClock: false, () => true, cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["message"] = $"{fresh.Count} Silver looked back from, {made} Gold made, {(keep ? "kept" : "shown and not kept")}, {PromptTable.Used(prompts)}", ["memories"] = answers };
    }

    // Private, run by Data Factory's clock through run_waiting_jobs: the Silver made since Gold On A Schedule was turned on, a few a tick, the longest waiting first, each looked back from once.
    // What it did in a line, null when it is off or nothing is new, when no model is asked. `more` says whether the tick has time to begin another.
    public async Task<string?> MakeDueAsync(Func<bool> more, CancellationToken cancellationToken)
    {
        if (await SinceAsync(_query, RecallRankSetting.GoldOnSchedule, _now(), cancellationToken).ConfigureAwait(false) is not { } since)
            return null;
        var people = (await _query(GoldMaking.PeopleQuery(since), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("UserId") ?? string.Empty).Where(id => id.Length > 0).ToList();
        if (people.Count == 0)
            return null;
        var prompts = PromptTable.InUse(PromptTable.GoldChunk, await _prompts(cancellationToken).ConfigureAwait(false));
        if (prompts.Count == 0)
            return PromptTable.NoneInUse(PromptTable.GoldChunk);
        var tries = _tries is null ? GoldMaking.Failed.None : await _tries.ReadAsync(cancellationToken).ConfigureAwait(false);
        var (looked, made, failed) = (0, 0, new List<(string Id, string Why)>());
        foreach (string userId in people)
        {
            if (!more())
                break;
            var due = GoldMaking.Read(await _query(GoldMaking.DueQuery(userId, since, tries), cancellationToken).ConfigureAwait(false), 1);
            if (due.Count == 0)
                continue;
            var pairs = GoldMaking.ReadPairs(await _query(GoldMaking.PairsQuery(userId), cancellationToken).ConfigureAwait(false));
            string person = (await _query(TurnSummary.PersonNameQuery(userId), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("Name")?.Trim()).FirstOrDefault(name => name is { Length: > 0 }) ?? "the person";
            var (answers, golds) = await MakeAsync(userId, due, prompts.Select(prompt => prompt.For(person)).ToList(), pairs, keep: true, byClock: true, more, cancellationToken).ConfigureAwait(false);
            looked += answers.Count;
            made += golds;
            failed.AddRange(answers.Where(answer => answer?["failed"] is not null).Select(answer => (answer!["failed"]!.ToString(), answer["message"]!.ToString())));
        }
        int letGo = _tries is null ? 0 : await _tries.FailedAsync(failed.Select(each => each.Id).ToList(), cancellationToken).ConfigureAwait(false);
        return looked == 0 ? null : $"{looked} Silver looked back from, {made} Gold kept, {PromptTable.Used(prompts)}{ClockTries.Told(failed.Count, letGo, failed.Select(each => each.Why).FirstOrDefault() ?? string.Empty)}";
    }

    // From when a switch of the clock's takes what is new: when it was turned on, or the longest it waits, whichever is later; null while it is off.
    public static async Task<DateTimeOffset?> SinceAsync(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, RecallRankSetting setting, DateTimeOffset now, CancellationToken cancellationToken)
        => setting.Read(await query(setting.LiveQuery, cancellationToken).ConfigureAwait(false)) is { Value: >= 1, Timestamp: { } turnedOn } ? turnedOn > now - GoldMaking.MostWaited ? turnedOn : now - GoldMaking.MostWaited : null;

    // Each memory looked back from in turn, and how many Golds came of it.
    private async Task<(JsonArray Answers, int Made)> MakeAsync(string userId, IReadOnlyList<GoldMaking.Source> fresh, IReadOnlyList<ModelPrompt> sent, IReadOnlyList<GoldMaking.Pair> pairs, bool keep, bool byClock, Func<bool> more, CancellationToken cancellationToken)
    {
        var answers = new JsonArray();
        // Every memory married in this call, by its id, with the Gold it is in now.
        var married = new Dictionary<string, GoldMaking.Source>(StringComparer.Ordinal);
        int made = 0;
        // One made in this call stands before the one the table holds.
        async Task<GoldMaking.Source?> OfPairAsync(string pairId)
            => married.Values.FirstOrDefault(gold => gold.Id == pairId) ?? GoldMaking.Read(await _query(GoldMaking.PairQuery(userId, pairId), cancellationToken).ConfigureAwait(false), 1).FirstOrDefault();
        foreach (var memory in fresh)
        {
            if (!more())
                break;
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
                (var steps, var draft, sources) = await MarryAsync((prompt, given, token) => _ask(prompt, given, memory.TranscriptIds, token), userId, sources, sent, [.. pairs, .. married.Values.Select(each => new GoldMaking.Pair(each.Who, each.Subject, each.Topic)).Where(pair => GoldMaking.IsPair(pair.Subject, pair.Topic))], OfPairAsync, cancellationToken).ConfigureAwait(false);
                var gold = GoldMaking.Stands(draft) ? GoldMaking.Married(userId, sources, draft) : null;
                if (byClock && gold is { Named: false })
                    (draft, gold) = (draft with { Dropped = "it was given no subject and topic" }, null);
                // One that gave no Gold is written too, or the clock would take it up again every tick.
                if (keep)
                    await KeepAsync(userId, sources, draft, gold, _model(sent[^1]), cancellationToken).ConfigureAwait(false);
                one = GoldMaking.Json(sources, steps, draft, gold);
                one["message"] = gold is not null ? GoldMaking.MadeOf(draft) : GoldMaking.WhyNone(sources, draft);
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
                one = new JsonObject { ["memory"] = memory.Memory, ["message"] = $"{GoldMaking.FailedPrefix}{error.Message}", ["failed"] = memory.Id };
            }
            one["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1);
            answers.Add((JsonNode)one);
        }
        return (answers, made);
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

    // The prompts in use, in order, each handed the memories still in and the Gold as the one before left them. It ends as soon as no Gold can come of it: the new memory or the Gold is
    // taken out, or a prompt asked for the Gold wrote none. One that takes each memory by itself writes none, and the next is asked.
    // With nothing left beside it, the new memory is the Gold once it is named, and only a prompt that words the Gold is asked, since there is nothing to join or to check it against.
    // Once its subject and topic are named, the current Gold of the two is handed to the prompts after, or a second would be made of them.
    public static async Task<(IReadOnlyList<GoldMaking.Step> Steps, GoldMaking.Draft Gold, IReadOnlyList<GoldMaking.Source> Sources)> MarryAsync(SilverTools.Ask ask, string userId, IReadOnlyList<GoldMaking.Source> sources, IReadOnlyList<ModelPrompt> prompts,
        IReadOnlyList<GoldMaking.Pair> pairs, Func<string, Task<GoldMaking.Source?>> ofPair, CancellationToken cancellationToken)
    {
        var zone = DisplayTimeZoneSettings.ResolveZone(DisplayTimeZoneSettings.DefaultZone) ?? TimeZoneInfo.Utc;
        var gold = GoldMaking.Nothing;
        var steps = new List<GoldMaking.Step>();
        // With a prompt in use that names each memory, one still unnamed when a Gold is to be written ends there: joined all the same, it would be a Gold of nothing in particular.
        bool named = prompts.Any(prompt => prompt.Reads == GoldMaking.EachMemorysName);
        foreach (var prompt in prompts)
        {
            if (named && !GoldMaking.TakesEach(prompt.Reads) && !sources[0].Named)
            {
                sources = GoldMaking.Unnamed(sources);
                break;
            }
            if (GoldMaking.IsAlone(sources))
            {
                if (!named)
                    break;
                if (prompt.Reads == PromptTable.EveryMemory)
                    continue;
            }
            var reply = await SilverTools.AskAsync(ask, prompt, GoldMaking.Handed(prompt.Reads, sources, gold, GoldMaking.PairsAt(pairs, sources), zone), text => GoldMaking.ReadChange(prompt.Reads, text), cancellationToken).ConfigureAwait(false);
            var before = sources;
            // A part of its reply that is not its own is left: one that judges writes no Gold, and one that writes judges nothing.
            bool judges = GoldMaking.TakesEach(prompt.Reads);
            if (judges)
                sources = GoldMaking.Judged(userId, prompt.Reads, sources, reply);
            gold = GoldMaking.Changed(gold, judges ? null : reply["gold"] as JsonObject, sources);
            string pairId = GoldMaking.PairOf(userId, sources, gold);
            gold = GoldMaking.OfOnePair(pairId, sources, gold);
            steps.Add(new GoldMaking.Step(prompt.Name, gold, sources.Except(before).ToList(), GoldMaking.Told(reply)));
            if (sources[0].Out.Length > 0 || gold.Dropped.Length > 0 || (!judges && !GoldMaking.Stands(gold)))
                break;
            if (pairId.Length > 0 && sources.All(source => source.Id != pairId) && await ofPair(pairId).ConfigureAwait(false) is { } current)
                sources = [.. sources, current with { Label = $"M{sources.Count + 1}" }];
            if (gold.Memory.Length == 0 && sources[0].Named && GoldMaking.IsAlone(sources))
                gold = GoldMaking.Alone(sources);
        }
        return (steps, GoldMaking.NotOverAnother(GoldMaking.PairOf(userId, sources, gold), sources, gold), sources);
    }
}
