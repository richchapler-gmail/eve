using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Private, run by refine_chunks: one person's new talk made into Silver by whichever prompts the Prompts table has in use, in their order.
// This carries memories from one prompt to the next and saves what comes back. decision-whole-silver-is-made-by-many-small-calls
public sealed class SilverTools
{
    // A call that fails or can't be read is asked once more, since the other calls' work would be lost with it.
    private const int TriesPerCall = 2;

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly AskFor _ask;
    private readonly string _model;
    private readonly EmbedTexts _embed;
    private readonly Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> _prompts;
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> _sendWhole;
    private readonly Func<DateTimeOffset> _now;
    private readonly FollowNodes? _nodes;
    private readonly TurnClaims? _claims;
    private readonly TurnsSaid? _turnsSaid;

    public SilverTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, AskFor ask, string model,
        EmbedTexts embed, Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> sendWhole, Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> prompts, Func<DateTimeOffset>? now = null,
        FollowNodes? nodes = null, TurnClaims? claims = null, TurnsSaid? turnsSaid = null)
    {
        _query = query;
        _ask = ask;
        _model = model;
        _embed = embed;
        _sendWhole = sendWhole;
        _prompts = prompts;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _nodes = nodes;
        _claims = claims;
        _turnsSaid = turnsSaid;
    }

    // What one read made: how many turns waited and since when, how many it read, and why it wrote nothing where it failed, when the next run reads them again.
    public sealed record Made(long Waiting, DateTimeOffset? Oldest, int TurnsRead, int Written, string Message, string Failure = "");

    // A step that did not answer, which ends the read with nothing written.
    public sealed class StepFailed(string step, string why) : Exception($"{step} {why}");

    // A person's next turns made into Silver and their mark moved past them, all in one send or none of it.
    public async Task<Made> MakeSilverAsync(string userId, TimeSpan longest, CancellationToken cancellationToken)
    {
        var waiting = (await _query(SilverMaking.UnreadQuery(userId), cancellationToken).ConfigureAwait(false))
            .Select(row => (TranscriptId: row.Text("TranscriptId") ?? string.Empty, Written: row.Time("Written") ?? DateTimeOffset.MinValue, Waiting: (long)row.Int("Waiting"))).ToList();
        if (waiting.Count == 0)
            return new Made(0, null, 0, 0, "Nothing new was said, so no Silver was made.");
        var (count, oldest) = (waiting[0].Waiting, waiting[0].Written);
        // Read once a making, so its first call and its last go by the same words.
        var prompts = PromptTable.InUse(PromptTable.SilverChunk, await _prompts(cancellationToken).ConfigureAwait(false));
        // The turns are left waiting, so nothing said while every prompt is off is lost.
        if (prompts.Count == 0)
            return new Made(count, oldest, 0, 0, PromptTable.NoneInUse(PromptTable.SilverChunk));

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(longest);
        try
        {
            var (read, written, message) = await MakeAsync(userId, waiting.Select(turn => (turn.TranscriptId, turn.Written)).ToList(), prompts, stop.Token).ConfigureAwait(false);
            return new Made(count, oldest, read, written, message);
        }
        catch (Exception error) when (error is StepFailed || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            string why = error is StepFailed ? error.Message : $"it ran past {longest.TotalSeconds:0} seconds";
            return new Made(count, oldest, 0, 0, $"{SilverMaking.FailedPrefix}{why}", why);
        }
    }

    private async Task<(int Read, int Written, string Message)> MakeAsync(string userId, IReadOnlyList<(string TranscriptId, DateTimeOffset Written)> waiting, IReadOnlyList<ModelPrompt> prompts, CancellationToken cancellationToken)
    {
        int padding = RecallRankSetting.SilverPaddingBefore.Count(await _query(RecallRankSetting.SilverPaddingBefore.LiveQuery, cancellationToken).ConfigureAwait(false));
        var rows = await _query(SilverMaking.TurnsQuery(userId, waiting.Select(turn => turn.TranscriptId).ToList(), padding), cancellationToken).ConfigureAwait(false);
        var ids = SilverMaking.Fitting(waiting.Select(turn => turn.TranscriptId).ToList(), rows);
        var read = waiting.Take(ids.Count).ToList();
        var (turns, before) = SilverMaking.Turns(rows.Where(row => row.Text("Row") != "own" || ids.Contains(row.Text("TranscriptId"), StringComparer.Ordinal)).ToList());

        var bronzeRead = _query(SilverMaking.BronzeQuery(userId, ids), cancellationToken);
        var personRead = _query(TurnSummary.PersonNameQuery(userId), cancellationToken);
        await Task.WhenAll(bronzeRead, personRead).ConfigureAwait(false);
        var talk = TalkOf(await personRead.ConfigureAwait(false), turns, before, SilverMaking.BronzeOf(await bronzeRead.ConfigureAwait(false)), padding);
        var made = _now();
        var (kept, _, message) = await KeepAsync(userId, talk, prompts, SilverMaking.Mark(userId, read, made, _model), made, write: true, cancellationToken).ConfigureAwait(false);
        return (read.Count, kept.Count, $"{read.Count} turns read, {message}");
    }

    private static SilverMaking.Talk TalkOf(IReadOnlyList<KustoRow> names, IReadOnlyList<SilverMaking.Turn> turns, IReadOnlyList<SilverMaking.Turn> before, IReadOnlyList<SilverMaking.Bronze> bronze, int padding)
        => new(names.Select(row => row.Text("Name")?.Trim()).FirstOrDefault(name => name is { Length: > 0 }) ?? "the person",
            DisplayTimeZoneSettings.ResolveZone(DisplayTimeZoneSettings.DefaultZone) ?? TimeZoneInfo.Utc, turns, before, bronze, padding);

    // What the prompts make of a talk, sent with its mark in one send or not at all; only returned where nothing is to be written.
    private async Task<(IReadOnlyList<SilverMaking.Draft> Kept, IReadOnlyList<PromptSteps.Step> Steps, string Message)> KeepAsync(string userId, SilverMaking.Talk talk, IReadOnlyList<ModelPrompt> prompts, ChunkRechunking.SilverRow mark, DateTimeOffset made, bool write, CancellationToken cancellationToken)
    {
        // Every turn's answer may have been taken back, which leaves nothing to ask about and the mark still to move.
        var steps = new List<PromptSteps.Step>();
        var standing = talk.Turns.Count == 0 ? new Standing([], 0, []) : await KeptAsync((prompt, given, token) => _ask(prompt, given, talk.Turns.Select(turn => turn.TranscriptId).ToList(), token), talk, prompts.Select(prompt => prompt.For(talk.Person)).ToList(), steps, cancellationToken).ConfigureAwait(false);
        var (kept, found, unread) = standing;
        string message = $"{found} matters found, {kept.Count} Silver {(write ? "written" : "made and not kept")}, {PromptTable.Used(prompts)}{string.Concat(unread.Select(line => $"; {line}"))}";
        if (!write)
            return (kept, steps, message);
        var vectors = kept.Count == 0 ? [] : await _embed(kept.Select(draft => MemoryVectors.TextOf(draft.Memory)).ToList(), cancellationToken).ConfigureAwait(false);
        // Recall finds a whole memory by its own vector, so one written without it would be kept and never found.
        if (vectors.FirstOrDefault(vector => vector.Vector is not { Count: > 0 }) is { } unfound)
            throw new StepFailed("Embedding", $"gave a memory no vector: {unfound.Refusal}");

        var records = kept.Zip(vectors).SelectMany(each => new[] { SendEvent.Encode(Row(userId, talk, each.First, each.Second.Vector!, made), SendEvent.SilverChunkKind),
            SendEvent.Encode(MemoryVectors.Record(MemoryVectors.TextOf(each.First.Memory), each.Second.Vector!, made), SendEvent.EntityVectorKind) });
        var before = talk.Turns.Count == 0 ? [] : await _query(TurnedDownLines.BeforeQuery(userId, talk.Turns.Select(turn => turn.TranscriptId).ToList()), cancellationToken).ConfigureAwait(false);
        var turnedDown = TurnedDownLines.Of(userId, talk, kept, standing.Refused, steps, before.Select(row => row.Text("Key") ?? string.Empty).ToHashSet(StringComparer.Ordinal), made.UtcDateTime);
        var (sent, unkept) = await SendWithStepsAsync(_sendWhole, [.. records, .. turnedDown.Select(line => SendEvent.Encode(line, SendEvent.SilverQuarantineKind)), SendEvent.Encode(mark, SendEvent.SilverChunkKind)], PromptSteps.Rows(userId, steps, made.UtcDateTime), cancellationToken).ConfigureAwait(false);
        if (!sent)
            throw new StepFailed("Writing", $"{kept.Count} memories was too large for one send");
        return (kept, steps, message + unkept);
    }

    // What was made and what each prompt did, in one send, so neither lands without the other; the steps are left out, and that is said, where only they make it too large.
    public static async Task<(bool Sent, string Unkept)> SendWithStepsAsync(Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> sendWhole, IReadOnlyList<byte[]> made, IReadOnlyList<PromptSteps.Row> steps, CancellationToken cancellationToken)
    {
        if (steps.Count > 0 && await sendWhole([.. made, .. steps.Select(step => SendEvent.Encode(step, SendEvent.PromptStepKind))], cancellationToken).ConfigureAwait(false))
            return (true, string.Empty);
        bool sent = await sendWhole(made, cancellationToken).ConfigureAwait(false);
        return (sent, sent && steps.Count > 0 ? $"; {steps.Count} steps too large to be kept with it" : string.Empty);
    }

    // How often one turn's making is tried before it is given up, and how long between, since a busy model is soon free again.
    private const int TriesPerTurn = 3;
    public static readonly TimeSpan BetweenTries = TimeSpan.FromSeconds(20);

    // Work on one turn tried again while a model or Data Explorer is busy, and what `failed` makes of the reason once it is given up.
    public static async Task<T> TryAsync<T>(Func<Task<T>> work, Func<string, T> failed, Func<TimeSpan, CancellationToken, Task>? wait, CancellationToken cancellationToken)
    {
        for (int tried = 1; ; tried++)
        {
            try
            {
                return await work().ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                if (tried == TriesPerTurn)
                    return failed(error is StepFailed ? error.Message : ExceptionText.Of(error));
                await (wait ?? Task.Delay)(BetweenTries, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // follow_bronze's memories for one turn whose Bronze was just kept, made once however often the turn is handed over. It never looks at older memories, so two that say nearly the
    // same both stand until Gold joins them. decision-silver-follows-bronze
    public Task<Made> FollowAsync(SilverMaking.Landed turn, Func<TimeSpan, CancellationToken, Task>? wait, CancellationToken cancellationToken)
        => TryAsync(async () =>
        {
            var made = _query(SilverMaking.MadeQuery(turn.UserId, [turn.TranscriptId]), cancellationToken);
            var names = _query(TurnSummary.PersonNameQuery(turn.UserId), cancellationToken);
            var inForce = _prompts(cancellationToken);
            int padding = RecallRankSetting.SilverPaddingBefore.Count(await _query(RecallRankSetting.SilverPaddingBefore.LiveQuery, cancellationToken).ConfigureAwait(false));
            var (before, unshown) = await BeforeAsync(turn, padding, cancellationToken).ConfigureAwait(false);
            if ((await made.ConfigureAwait(false)).Count > 0)
                return new Made(0, turn.Said, 0, 0, "Its Silver was made already.");
            var prompts = PromptTable.InUse(PromptTable.SilverChunk, await inForce.ConfigureAwait(false));
            if (prompts.Count == 0)
                return new Made(1, turn.Said, 0, 0, PromptTable.NoneInUse(PromptTable.SilverChunk));
            var talk = TalkOf(await names.ConfigureAwait(false), [new SilverMaking.Turn("T1", turn.TranscriptId, turn.ConversationId, turn.Said, turn.Prompt, turn.Response)], before, turn.Bronze, padding);
            var now = _now();
            var (kept, _, message) = await KeepAsync(turn.UserId, talk, prompts, SilverMaking.MarkOf(turn.UserId, turn.TranscriptId, now, _model), now, write: true, cancellationToken).ConfigureAwait(false);
            return new Made(1, turn.Said, 1, kept.Count, message + unshown);
        }, why => new Made(1, turn.Said, 0, 0, $"{SilverMaking.FailedPrefix}{why}", why), wait, cancellationToken);

    // What was said just before a turn, once it has landed, and why any of it is left out: an older turn never stands in for the one before.
    private async Task<(IReadOnlyList<SilverMaking.Turn> Before, string Unshown)> BeforeAsync(SilverMaking.Landed turn, int padding, CancellationToken cancellationToken)
    {
        if (padding == 0 || turn.ConversationId.Length == 0)
            return ([], string.Empty);
        var waited = new TurnsSaid.Wait(null, TimeSpan.Zero);
        try
        {
            if (_turnsSaid is not null)
                waited = await _turnsSaid.BeforeAsync(turn.UserId, turn.ConversationId, turn.TranscriptId, turn.Said, padding, [], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception refused) when (refused is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ([], $"; made without what was said before, which could not be told: {refused.GetType().Name}");
        }
        var before = SilverMaking.Turns(await _query(SilverMaking.BeforeQuery(turn, padding), cancellationToken).ConfigureAwait(false)).Before;
        return (before.Where(each => waited.Shows(each.Said)).ToList(), waited.Missing is null ? string.Empty : "; made without a turn said before it, which never landed");
    }

    // Two turns at once, since each waits half a minute for its words to land and a spoken call hands over a dozen together.
    private const int TurnsAtOnce = 2;

    // follow_bronze's work over one batch off the hub: each turn handed on, a line in Logs for each; every other record is not its to read.
    public async Task FollowAsync(IEnumerable<string> records, Action<string> info, Action<string> error, CancellationToken cancellationToken, Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        // Nearly every record on the hub is another's, so one is read only where it names this kind.
        var turns = (records ?? []).Where(record => record.Contains(SendEvent.BronzeLandedKind, StringComparison.Ordinal)).Select(LandedIn).OfType<SilverMaking.Landed>().ToList();
        await Parallel.ForEachAsync(turns, new ParallelOptions { MaxDegreeOfParallelism = TurnsAtOnce, CancellationToken = cancellationToken },
            async (turn, token) => await FollowOnceAsync(turn, info, error, wait, token).ConfigureAwait(false)).ConfigureAwait(false);
    }

    // A turn's memories and its nodes, side by side, so neither waits on the other's failure, and one line for both.
    private async Task FollowOnceAsync(SilverMaking.Landed turn, Action<string> info, Action<string> error, Func<TimeSpan, CancellationToken, Task>? wait, CancellationToken cancellationToken)
    {
        string opening = $"{SilverMaking.FollowFunctionName}: turn {turn.TranscriptId}";
        bool held = false, finished = false;
        try
        {
            if (_claims is not null)
            {
                if (await _claims.TakeAsync(turn.TranscriptId, wait, cancellationToken).ConfigureAwait(false) == TurnClaims.Standing.Finished)
                {
                    info($"{opening}: handed over again, and made already.");
                    return;
                }
                held = true;
            }
        }
        catch (Exception refused) when (refused is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Made without a claim: made twice is mended more easily than never made.
            error($"{opening}: storage could not say whether it is being made: {ExceptionText.Of(refused)}");
        }
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long chunksTook = 0;
            async Task<Made> ChunksAsync() { var each = await FollowAsync(turn, wait, cancellationToken).ConfigureAwait(false); chunksTook = clock.ElapsedMilliseconds; return each; }
            var chunks = ChunksAsync();
            var nodes = _nodes is null ? Task.FromResult(new NodesMade(string.Empty)) : _nodes(turn, wait, cancellationToken);
            await Task.WhenAll(chunks, nodes).ConfigureAwait(false);
            var (made, things) = (await chunks.ConfigureAwait(false), await nodes.ConfigureAwait(false));
            var byHand = new[] { made.Failure.Length > 0 ? SilverMaking.ToolName : string.Empty, things.Failed ? NodeMaking.SilverFunctionName : string.Empty }.Where(tool => tool.Length > 0).ToList();
            string line = $"{opening}, {clock.ElapsedMilliseconds} ms, {BoxTimes.ChunksMadeIn} {chunksTook} ms: {made.Message}{(things.Message.Length > 0 ? $"; nodes: {things.Message}" : string.Empty)}";
            if (byHand.Count == 0)
                info(line);
            else
                error($"{line}; {string.Join(" and ", byHand)} {(byHand.Count == 1 ? "makes it" : "make them")} by hand");
            finished = true;
        }
        finally
        {
            // Given back when the app is stopped halfway, so whoever is handed the turn next makes it.
            if (held)
                await EndClaimAsync(turn.TranscriptId, finished, error).ConfigureAwait(false);
        }
    }

    private async Task EndClaimAsync(string turnId, bool finished, Action<string> error)
    {
        try
        {
            await _claims!.EndAsync(turnId, finished, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception refused)
        {
            error($"{SilverMaking.FollowFunctionName}: turn {turnId}: storage could not be told it is over: {ExceptionText.Of(refused)}");
        }
    }

    // What following a turn made of its nodes, in words that hold none of the person's.
    public sealed record NodesMade(string Message, bool Failed = false);

    // The nodes of a turn just landed, as NodeTools makes them.
    public delegate Task<NodesMade> FollowNodes(SilverMaking.Landed turn, Func<TimeSpan, CancellationToken, Task>? wait, CancellationToken cancellationToken);

    private static SilverMaking.Landed? LandedIn(string record)
    {
        try
        {
            return JsonNode.Parse(record) is JsonObject read && read[SendEvent.RecordKindField]?.ToString() == SendEvent.BronzeLandedKind ? read.Deserialize<SilverMaking.Landed>() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonObject Said(string message) => new() { ["message"] = message };

    // MCP tool: the Silver the prompts in use make of up to ten named turns, each by itself as follow_bronze makes it, and what they left out and why; written only when write is true, and never by words not saved.
    public async Task<JsonNode?> MakeByHandAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (JsonKinds.StringOrNull(body[NameAskingUser.UserIdField]) is not { Length: > 0 } userId)
            return Said("No person was named, so no Silver is made.");
        var asked = OperationalAnswer.Strings(body, SilverMaking.TurnsField).Distinct(StringComparer.Ordinal).ToList();
        if (asked.Count is 0 or > SilverMaking.MostTurnsByHand)
            return Said($"Name from 1 to {SilverMaking.MostTurnsByHand} turns by id; nothing was read.");
        bool write = body[SilverMaking.WriteField] is JsonValue flag && flag.TryGetValue(out bool yes) && yes;
        string unsaved = JsonKinds.StringOrNull(body[PromptTrial.UnsavedField]) ?? string.Empty;
        if (write && unsaved.Trim().Length > 0)
            return Said("Words that are not saved are only tried, so nothing made by them is written; nothing was read.");
        var (prompts, refusal) = PromptTrial.InUse(PromptTable.SilverChunk, unsaved, await _prompts(cancellationToken).ConfigureAwait(false));
        if (refusal is not null)
            return Said(refusal);
        int padding = RecallRankSetting.SilverPaddingBefore.Count(await _query(RecallRankSetting.SilverPaddingBefore.LiveQuery, cancellationToken).ConfigureAwait(false));
        var names = await _query(TurnSummary.PersonNameQuery(userId), cancellationToken).ConfigureAwait(false);
        var already = write ? (await _query(SilverMaking.MadeQuery(userId, asked), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("TranscriptId")).ToHashSet(StringComparer.Ordinal) : [];

        var told = new JsonArray();
        int written = 0;
        var begun = _now();
        foreach (string id in asked)
        {
            var one = new JsonObject { ["turn"] = id };
            told.Add((JsonNode)one);
            if (already.Contains(id))
            {
                one["message"] = "Its Silver was made already, so nothing was made again.";
                continue;
            }
            if (_now() - begun > SilverMaking.LongestByHand)
            {
                one["message"] = "Not begun, since one call has no more time; ask for it again.";
                continue;
            }
            var (turns, before) = SilverMaking.Turns(await _query(SilverMaking.TurnsQuery(userId, [id], padding), cancellationToken).ConfigureAwait(false));
            if (turns.Count == 0)
            {
                one["message"] = "No turn of theirs has this id, or its answer was taken back.";
                continue;
            }
            var talk = TalkOf(names, turns, before, SilverMaking.BronzeOf(await _query(SilverMaking.BronzeQuery(userId, [id]), cancellationToken).ConfigureAwait(false)), padding);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var now = _now();
                var (kept, steps, message) = await KeepAsync(userId, talk, prompts, SilverMaking.MarkOf(userId, id, now, _model), now, write, cancellationToken).ConfigureAwait(false);
                written += write ? kept.Count : 0;
                one["leftOut"] = PromptTrial.LeftOut(talk, steps, kept, prompts);
                (one["silver"], one["message"], one["seconds"]) = (new JsonArray(kept.Select(draft => (JsonNode?)PromptTrial.Json(talk, draft)).ToArray()), message, Math.Round(clock.Elapsed.TotalSeconds, 1));
            }
            catch (StepFailed error)
            {
                one["message"] = $"{SilverMaking.FailedPrefix}{error.Message}";
            }
        }
        return new JsonObject { ["message"] = write ? $"{written} Silver written" : "Shown and not kept", ["written"] = write, ["turns"] = told };
    }

    // A memory as it is kept, with the turns and the Bronze it names.
    private ChunkRechunking.SilverRow Row(string userId, SilverMaking.Talk talk, SilverMaking.Draft draft, IReadOnlyList<double> vector, DateTimeOffset made)
    {
        var about = talk.About(draft.Cites);
        var keys = talk.Beneath(draft).Select(chunk => chunk.Key).ToList();
        return new ChunkRechunking.SilverRow(userId, ChunkRechunking.SilverIdOf(userId, string.Empty, draft.Memory), string.Empty, draft.Memory, draft.Kind, true, keys.Count, keys,
            about.Turns.Select(turn => turn.TranscriptId).ToList(), about.Turns.Min(turn => turn.Said).UtcDateTime, null, true, _model, made.UtcDateTime)
            { Embedding = vector.Select(value => Math.Round(value, RecallQueries.VectorPlaces)).ToList() };
    }

    // What a prompt is asked and gives back, or why it gave nothing.
    public delegate Task<(string Text, string Error)> Ask(ModelPrompt instruction, string prompt, CancellationToken cancellationToken);

    // The same, told the turns whose memory it makes, which its cost is kept under; what was only shown beside them is not among them.
    public delegate Task<(string Text, string Error)> AskFor(ModelPrompt instruction, string prompt, IReadOnlyList<string> turnIds, CancellationToken cancellationToken);

    // What the prompts left standing, how many matters the first of them found, and what no reply of a prompt's could be read for, a line each.
    public sealed record Standing(IReadOnlyList<SilverMaking.Draft> Kept, int Found, IReadOnlyList<string> Unread)
    {
        // Those still turned down when the last prompt was done.
        public IReadOnlyList<SilverMaking.Draft> Refused { get; init; } = [];
    }

    // The prompts in use, in order: the first reads the whole talk, each after it one memory with that memory's own turns. A memory written again goes past the
    // prompts that read its old words, a step more each time. Names no prompt and writes nothing, so try_prompts runs these same steps. decision-a-prompts-words-are-data
    public static async Task<Standing> KeptAsync(Ask ask, SilverMaking.Talk talk, IReadOnlyList<ModelPrompt> prompts, List<PromptSteps.Step> steps, CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(SilverMaking.MostCallsAtOnce);
        if (prompts.Count == 0)
            return new Standing([], 0, []);

        var unread = new List<string>();
        var memories = new Dictionary<string, SilverMaking.Draft>(StringComparer.Ordinal);
        // Which prompt gave each memory the words it has.
        var writer = new Dictionary<string, int>(StringComparer.Ordinal);
        int made = 0;
        IEnumerable<SilverMaking.Draft> InOrder() => memories.Values.OrderBy(memory => int.Parse(memory.Id[1..], System.Globalization.CultureInfo.InvariantCulture));
        void Add(System.Text.Json.Nodes.JsonObject given, IReadOnlyList<string> cites, int by, PromptSteps.Call call)
        {
            string id = $"M{++made}", dropped = SilverMaking.LeftOutIn(given);
            var draft = SilverMaking.Added(id, given, talk, cites);
            if (draft is not null)
                (memories[id], writer[id]) = (draft, by);
            var named = draft?.Cites ?? (SilverMaking.CitedIn(given, talk) is { Count: > 0 } told ? told : cites);
            steps.Add((draft is null ? PromptSteps.LeftOut(prompts[by], talk, id, given, dropped, named)
                : PromptSteps.Of(prompts[by], draft.Refused.Count > 0 ? PromptSteps.Refused : PromptSteps.Added, talk, draft, named) with { Why = string.Join(" ", draft.Refused) }) with { Asked = call });
        }

        async Task RunAsync(int at, IReadOnlyList<string> ids)
        {
            var asked = ids.Where(memories.ContainsKey).Select(id => memories[id]).ToList();
            var replies = await Task.WhenAll(asked.Select(async held =>
                await AskOrAsync(ask, prompts[at], SilverMaking.Handed(talk.About(held.Cites), [held]), SilverMaking.ReadChanges, [], gate, cancellationToken).ConfigureAwait(false))).ConfigureAwait(false);
            // Taken in the order asked, so the same replies always leave the same memories.
            foreach (var (held, (changes, read, call)) in asked.Zip(replies))
            {
                if (!read)
                {
                    unread.Add($"{prompts[at].Name}'s reply about \"{held.About}\" could not be read, so it changed nothing");
                    steps.Add(PromptSteps.Of(prompts[at], PromptSteps.Unread, talk, held, held.Cites) with { Before = held.Memory, Why = "its reply could not be read, so it changed nothing", Asked = call });
                    continue;
                }
                // It was handed one memory, so a reply that names it nowhere and only turns down, or gives words to one that had none, is about that one: a refusal that went astray would keep what a check refused.
                bool unnamed = changes.All(given => SilverMaking.IdIn(given) != held.Id)
                    && (changes.All(SilverMaking.TurnsDown) || (changes.Count == 1 && held.Memory.Length == 0 && SilverMaking.IdIn(changes[0]).Length == 0));
                bool judged = false;
                foreach (var given in changes)
                {
                    bool own = unnamed || SilverMaking.IdIn(given) == held.Id;
                    if (!own && SilverMaking.IdIn(given).Length == 0)
                        Add(given, held.Cites, at, call);
                    else if (own && memories.TryGetValue(held.Id, out var now))
                    {
                        var after = SilverMaking.Changed(now, given, talk);
                        steps.Add(PromptSteps.Of(prompts[at], talk, now, after, given) with { Asked = call });
                        judged = true;
                        if (after is not { } left)
                            memories.Remove(held.Id);
                        else
                            (memories[held.Id], writer[held.Id]) = (left, left.Memory == now.Memory ? writer[held.Id] : at);
                    }
                }
                // A reply that says nothing of the memory it was handed lets it pass.
                if (!judged)
                    steps.Add(PromptSteps.Of(prompts[at], talk, held, held) with { Asked = call });
            }
        }

        var (first, firstCall) = await AskTimedAsync(ask, prompts[0], SilverMaking.Handed(talk, []), SilverMaking.ReadChanges, cancellationToken).ConfigureAwait(false);
        foreach (var given in first)
            Add(given, [], 0, firstCall);
        int found = memories.Count;
        if (steps.Count == 0)
            steps.Add(PromptSteps.Of(prompts[0], PromptSteps.FoundNothing, talk, null, []) with { Asked = firstCall });
        for (int at = 1; at < prompts.Count && memories.Count > 0; at++)
        {
            var before = InOrder().Where(memory => prompts[at].Reads == PromptTable.EveryMemory || memory.Refused.Count > 0).ToDictionary(memory => memory.Id, memory => (memory.Memory, By: writer[memory.Id]), StringComparer.Ordinal);
            await RunAsync(at, [.. before.Keys]).ConfigureAwait(false);
            // One that had no words until now goes past them too, since they had read none.
            var again = before.Where(was => memories.TryGetValue(was.Key, out var now) && now.Memory != was.Value.Memory).ToList();
            for (int earlier = 1; earlier < at; earlier++)
                if (prompts[earlier].Reads == PromptTable.EveryMemory && again.Where(was => was.Value.By < earlier).Select(was => was.Key).ToList() is { Count: > 0 } ids)
                    await RunAsync(earlier, ids).ConfigureAwait(false);
        }
        return new Standing(InOrder().Where(memory => memory.Memory.Length > 0 && memory.Refused.Count == 0).ToList(), found, unread) { Refused = InOrder().Where(memory => memory.Refused.Count > 0).ToList() };
    }

    // One call's reply as it is read; one that can't be read twice ends the work.
    public static async Task<TReply> AskAsync<TReply>(Ask ask, ModelPrompt instruction, string prompt, Func<string, TReply?> read, CancellationToken cancellationToken) where TReply : class
        => (await AskTimedAsync(ask, instruction, prompt, read, cancellationToken).ConfigureAwait(false)).Reply;

    // The same, with when it was asked and how long it took.
    public static async Task<(TReply Reply, PromptSteps.Call Call)> AskTimedAsync<TReply>(Ask ask, ModelPrompt instruction, string prompt, Func<string, TReply?> read, CancellationToken cancellationToken) where TReply : class
    {
        var (reply, _, call) = await AskOrAsync(ask, instruction, prompt, read, null, null, cancellationToken).ConfigureAwait(false);
        return (reply, call);
    }

    // The same, but one that can't be read twice is `unread`, and said to be, where the caller can go on without it.
    // Several asked at once pass one `gate`, and the clock starts past it.
    private static async Task<(TReply Reply, bool Read, PromptSteps.Call Call)> AskOrAsync<TReply>(Ask ask, ModelPrompt instruction, string prompt, Func<string, TReply?> read, TReply? unread, SemaphoreSlim? gate, CancellationToken cancellationToken) where TReply : class
    {
        string error = string.Empty;
        PromptSteps.Call? call = null;
        for (int attempt = 0; attempt < TriesPerCall; attempt++)
        {
            string text;
            if (gate is not null)
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                call ??= new PromptSteps.Call(DateTime.UtcNow, 0);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                (text, error) = await ask(instruction, prompt, cancellationToken).ConfigureAwait(false);
                call = call with { Milliseconds = call.Milliseconds + (int)clock.ElapsedMilliseconds };
            }
            finally
            {
                gate?.Release();
            }
            if (error.Length == 0 && read(text) is { } reply)
                return (reply, true, call);
        }
        return error.Length == 0 && unread is not null ? (unread, false, call!) : throw new StepFailed(instruction.Name, error.Length > 0 ? $"did not answer: {error}" : "gave an answer that could not be read");
    }
}
