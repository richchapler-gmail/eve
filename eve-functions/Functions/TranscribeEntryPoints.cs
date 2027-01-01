using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;

namespace maas.Functions;

// Transcribe's entry points around TranscribeTurn: send_event, embed_turn and embed_entity_vectors, with the knock and the diagnosis.
// send_event only puts a turn on the hub; embed_turn reads it off on its own consumer group, embeds it and sends the Transcripts row.
// decision-send-event-only-sends-and-embed-turn-embeds-off-the-hub
// The send and the Event Hub connection are injected, so the whole entry point is tested without a hub.
public sealed class TranscribeEntryPoints
{
    // The audience Azure Event Hubs documents for Entra tokens; the function app holds Azure Event Hubs Data Sender on the namespace.
    public const string EventHubScope = "https://eventhubs.azure.net/.default";

    // Generous for a cold socket and short enough that a wedged hop cannot hold a worker for a turn nobody is waiting on.
    public static readonly TimeSpan HopTimeout = TimeSpan.FromSeconds(30);

    private readonly NonRetryingKustoClient _kusto;
    private readonly TokenCredential _credential;
    private readonly HttpClient _http;
    private readonly FunctionSettings _settings;
    private readonly Func<byte[], CancellationToken, Task> _send;
    // The model an instruction is asked on now, which keys a benchmark's kept summaries, so one model's are never read as another's.
    private readonly Func<string, CancellationToken, Task<string>> _modelFor;
    private readonly bool _embedEntitiesAfterSend;
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task>? _sendMany;

    // How long a live turn's embed_entity_vectors waits for the turn to land, two of the hub's ten-second batches and room for its policies.
    public static readonly TimeSpan EntityVectorsWait = TimeSpan.FromSeconds(60);

    // embed_text as this app calls it, which embed_turn and a trial's history load share.
    public EmbedTexts Embed { get; }

    // embed_entity_vectors as this app calls it, on its own route and after a live turn's send.
    public EmbedEntityVectors EntityVectors { get; }

    public TranscribeEntryPoints(
        NonRetryingKustoClient kusto,
        TokenCredential credential,
        HttpClient http,
        FunctionSettings settings,
        Func<byte[], CancellationToken, Task> send,
        EmbedTexts? embed = null,
        bool embedEntitiesAfterSend = false,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task>? sendMany = null,
        Func<string, string, string, CancellationToken, Task<(string Summary, string Error)>>? summarize = null,
        Func<string, string, CancellationToken, Task<(string Summary, string Error)>>? restate = null,
        Func<string, CancellationToken, Task<string>>? modelFor = null,
        Func<CancellationToken, Task<IReadOnlyList<ModelPrompt>>>? chunkPrompts = null,
        Func<CancellationToken, Task<bool>>? silverFollows = null,
        TurnsSaid? turnsSaid = null,
        PromptsKept? promptsKept = null,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>>? sendWhole = null,
        MakeBronzeNodes? bronzeNodes = null)
    {
        _bronzeNodes = bronzeNodes;
        _promptsKept = promptsKept;
        _sendWhole = sendWhole;
        _turnsSaid = turnsSaid;
        _chunkPrompts = chunkPrompts ?? (_ => Task.FromResult<IReadOnlyList<ModelPrompt>>([TurnSummary.Instruction]));
        _silverFollows = silverFollows ?? (_ => Task.FromResult(false));
        _modelFor = modelFor ?? ((instruction, _) => Task.FromResult(_settings!.SummaryModelFor(instruction)));
        _summarize = summarize;
        _restate = restate;
        _kusto = kusto ?? throw new ArgumentNullException(nameof(kusto));
        _credential = credential ?? throw new ArgumentNullException(nameof(credential));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _send = send ?? throw new ArgumentNullException(nameof(send));
        _sendMany = sendMany;
        Embed = embed ?? new EmbedTexts(new EmbedText(http, credential, settings.FoundryEmbeddingsUri).EmbedAsync);
        EntityVectors = new EmbedEntityVectors(QueryRowsAsync, Embed, _send, sendMany: sendMany);
        _embedEntitiesAfterSend = embedEntitiesAfterSend;
    }

    // The chunk prompt as it is in force, whose words are data; the code's where no table is read, as in tests that need none.
    private readonly Func<CancellationToken, Task<IReadOnlyList<ModelPrompt>>> _chunkPrompts;

    // Which turns were just said, so the one before is known before it lands; null where no storage is reached, as in tests that need none.
    private readonly TurnsSaid? _turnsSaid;

    // What names the things in a turn while the Bronze Node prompt is in use; null where no model is reached, as in tests that need none.
    private readonly MakeBronzeNodes? _bronzeNodes;

    // The prompts kept before their answers, so a turn takes the id its prompt has; null where no storage is reached.
    private readonly PromptsKept? _promptsKept;

    // Records in one batch the hub takes or refuses whole, false when one can't hold them; null where no hub is reached, as in tests that need none.
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>>? _sendWhole;

    // Whether each turn is handed on to have its Silver made, which is data.
    private readonly Func<CancellationToken, Task<bool>> _silverFollows;

    // The instruction, the turn's id and a speaker's words to the model that boils them to chunks; null where no model is reached, as in tests that need none.
    private readonly Func<string, string, string, CancellationToken, Task<(string Summary, string Error)>>? _summarize;

    // The turn's two sides and its id to the model that restates the whole turn in one line; null where no model is reached.
    private readonly Func<string, string, CancellationToken, Task<(string Summary, string Error)>>? _restate;

    // The record send_event puts on the hub: the completed turn, its channel and whether its nouns and places are embedded after, which embed_turn
    // reads; Data Explorer routes no table from it.
    public const string TurnKind = "turn";

    // How many turns embed_turn embeds at once from one batch, so a history load does not ask Foundry for hundreds of vectors together.
    public const int TurnsEmbeddedAtOnce = 8;

    // send_event's work: the turn completed, its ids minted for a gateway turn, and put on the hub as one turn record; nothing is embedded here.
    // The user, when the gateway names one, is the signed-in person the turn is recorded under. A trial's history load passes embedEntities false,
    // since it embeds a question's entities once when every turn has landed.
    public async Task<JsonObject> SendTurnAsync(JsonObject body, string? channel, string? user, bool embedEntities, CancellationToken cancellationToken, string? userName = null, JsonArray? before = null)
        => await SendTurnAsync(body, channel, user, embedEntities, cancellationToken, userName, before, null).ConfigureAwait(false);

    // `claimed` is the prompt already found for it, as a call's are, all at once.
    private async Task<JsonObject> SendTurnAsync(JsonObject body, string? channel, string? user, bool embedEntities, CancellationToken cancellationToken, string? userName, JsonArray? before, IReadOnlyList<PromptsKept.Entry?>? claimed)
    {
        ArgumentNullException.ThrowIfNull(body);
        var clock = Stopwatch.StartNew();

        JsonObject completed;
        JsonObject row;
        try
        {
            var turn = body["turn"] is null ? body : TranscribeTurn.ReadTurn(body["turn"]);
            completed = TranscribeTurn.CompleteTurn(turn, channel, user, DateTimeOffset.UtcNow, userName);
            // One that came with an id of its own, as a benchmark's history does, was never said to enrich_prompt.
            bool minted = !string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(JsonKinds.StringOrNull(turn["TurnId"]));
            claimed ??= minted ? await ClaimAsync(completed, channel, [Of(completed, "Prompt")], cancellationToken).ConfigureAwait(false) : [null];
            TakeId(completed, claimed[0]);
            row = TranscribeTurn.BuildRow(completed);
        }
        catch (TranscribeRecordError error)
        {
            return new JsonObject
            {
                ["ok"] = false,
                ["turnId"] = string.Empty,
                ["failure"] = new JsonObject { ["step"] = "build", ["message"] = error.Message },
            };
        }

        byte[] bytes = TurnRecordBytes(completed, channel, embedEntities, before: before, kept: claimed[0]);
        try
        {
            await _send(bytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            await GiveBackAsync(claimed).ConfigureAwait(false);
            return new JsonObject
            {
                ["ok"] = false,
                ["turnId"] = JsonKinds.Copy(row["TranscriptId"]),
                ["bytes"] = bytes.Length,
                ["failure"] = new JsonObject { ["step"] = "send", ["message"] = ExceptionText.Of(error) },
            };
        }

        return new JsonObject
        {
            ["ok"] = true,
            ["turnId"] = JsonKinds.Copy(row["TranscriptId"]),
            ["exchangeId"] = JsonKinds.Copy(row["ExchangeId"]),
            ["conversationId"] = JsonKinds.Copy(row["ConversationId"]),
            ["bytes"] = bytes.Length,
            ["totalMs"] = clock.ElapsedMilliseconds,
        };
    }

    // The prompts already kept for these sayings of one person, one or none for each; storage that can't be read leaves each turn whole, and says so.
    private async Task<IReadOnlyList<PromptsKept.Entry?>> ClaimAsync(JsonObject completed, string? channel, IReadOnlyList<string> said, CancellationToken cancellationToken)
    {
        if (_promptsKept is null)
            return new PromptsKept.Entry?[said.Count];
        try
        {
            return await _promptsKept.ClaimAsync(Of(completed, "UserId").Trim(), said, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await WriteTimingsAsync(completed, channel, $"Whether a prompt was kept before its answer could not be told, so it may be kept twice: {exception.GetType().Name}", 0, cancellationToken, maas.Data.LogLevels.Warn).ConfigureAwait(false);
            return new PromptsKept.Entry?[said.Count];
        }
    }

    private async Task GiveBackAsync(IEnumerable<PromptsKept.Entry?> claimed)
    {
        foreach (var entry in claimed.OfType<PromptsKept.Entry>())
            try
            {
                await _promptsKept!.GiveBackAsync(entry.TurnId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Sent again, the turn is kept whole under an id of its own.
            }
    }

    // A turn goes by the id its prompt was kept under, and its exchange too where that was named for the turn.
    private static void TakeId(JsonObject completed, PromptsKept.Entry? kept)
    {
        if (kept is null)
            return;
        if (Of(completed, "ExchangeId") == Of(completed, "TurnId"))
            completed["ExchangeId"] = kept.TurnId;
        completed["TurnId"] = kept.TurnId;
    }

    // What enrich_prompt puts on the hub for a prompt kept before its answer: the turn as send_event would complete it, with no answer yet.
    public static byte[] PromptRecordBytes(PromptsKept.Entry opened, string userId, string prompt, string? channel, DateTimeOffset said)
    {
        var completed = TranscribeTurn.CompleteTurn(new JsonObject { ["prompt"] = prompt }, channel, userId, said);
        TakeId(completed, opened);
        return System.Text.Encoding.UTF8.GetBytes(new JsonObject
        {
            [TranscribeTurn.RecordKindField] = SendEvent.PromptKind, ["TurnId"] = opened.TurnId, ["UserId"] = userId, ["Channel"] = channel, ["Turn"] = completed,
        }.ToJsonString());
    }

    // The turn record's bytes: the completed turn whole, so embed_turn builds the same row send_event checked, and the channel it came on; a saying
    // of a call also carries when it was sent, and it and the turn after a call the sayings before them.
    public static byte[] TurnRecordBytes(JsonObject completed, string? channel, bool embedEntities, DateTimeOffset? sent = null, JsonArray? before = null, PromptsKept.Entry? kept = null)
    {
        var record = new JsonObject
        {
            [TranscribeTurn.RecordKindField] = TurnKind,
            // Beside the turn as well as in it, so an erase finds the record the day it is held.
            ["TurnId"] = Of(completed, "TurnId"),
            ["Channel"] = channel,
            ["EmbedEntities"] = embedEntities,
            ["Turn"] = completed.DeepClone(),
        };
        if (sent is { } at)
            record["Sent"] = at.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        if (before is { Count: > 0 })
            record["Before"] = before;
        if (kept is not null)
            record["Kept"] = kept.Prompt.Write;
        return System.Text.Encoding.UTF8.GetBytes(record.ToJsonString());
    }

    // A call's sayings, each put on the hub as a turn of its own at the time it was said, then the message's own turn when it holds words; a
    // send that fails says how many were kept, so the rest can be sent again and none twice.
    private async Task<JsonObject> SendCallAsync(JsonObject turn, IReadOnlyList<SpokenCall.Saying> call, string? channel, string? user, CancellationToken cancellationToken, string? userName)
    {
        var clock = Stopwatch.StartNew();
        var sent = DateTimeOffset.UtcNow;
        // Something said in a call may have been asked about on its own as it was said.
        var person = TranscribeTurn.CompleteTurn(turn, channel, user, sent, userName);
        var claimed = await ClaimAsync(person, channel, [.. call.Select(saying => saying.Prompt), Of(person, "Prompt")], cancellationToken).ConfigureAwait(false);
        for (int index = 0; index < call.Count; index++)
        {
            var saying = new JsonObject { ["prompt"] = call[index].Prompt, ["response"] = call[index].Response };
            foreach (string whose in new[] { "UserId", "UserDisplayName", "Channel" })
                if (turn[whose] is { } given)
                    saying[whose] = given.DeepClone();
            var completed = TranscribeTurn.CompleteTurn(saying, channel, user, call[index].SaidAt, userName);
            TakeId(completed, claimed[index]);
            try
            {
                await _send(TurnRecordBytes(completed, channel, embedEntities: true, sent.AddMilliseconds(index - call.Count), SpokenCall.Before(call, index), claimed[index]), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                await GiveBackAsync(claimed.Skip(index)).ConfigureAwait(false);
                return new JsonObject
                {
                    ["ok"] = false,
                    ["turnId"] = string.Empty,
                    ["sayings"] = index,
                    ["failure"] = new JsonObject { ["step"] = "send", ["message"] = $"{index} of {call.Count} sayings were kept, so send only the rest again: {ExceptionText.Of(error)}" },
                };
            }
        }

        bool ownWords = new[] { "Prompt", "prompt", "Response", "response", "Pasted", "pasted" }.Any(side => !string.IsNullOrWhiteSpace(JsonKinds.StringOrNull(turn[side])));
        var own = new JsonObject { ["ok"] = true, ["turnId"] = string.Empty, ["totalMs"] = clock.ElapsedMilliseconds };
        if (ownWords)
        {
            var alone = (JsonObject)turn.DeepClone();
            alone.Remove(SpokenCall.Field);
            own = await SendTurnAsync(alone, channel, user, embedEntities: true, cancellationToken, userName, SpokenCall.Before(call, call.Count), [claimed[^1]]).ConfigureAwait(false);
            if (own["failure"] is JsonObject failure)
                failure["message"] = $"all {call.Count} sayings were kept, so send this turn again without them: {JsonKinds.StringOrNull(failure["message"])}";
        }
        own["sayings"] = call.Count;
        return own;
    }

    // embed_turn's work over one batch off the hub: each turn record embedded and recorded, a few at a time; every other record is not its to read.
    public async Task<IReadOnlyList<JsonObject>> EmbedTurnsAsync(IEnumerable<string> records, CancellationToken cancellationToken)
    {
        var turns = new List<(JsonObject Turn, string? Channel, bool EmbedEntities, DateTimeOffset? Sent, JsonArray? Before, long? Kept)>();
        var prompts = new List<(JsonObject Turn, string? Channel)>();
        foreach (string record in records ?? [])
        {
            JsonObject? parsed;
            try
            {
                parsed = JsonNode.Parse(record) as JsonObject;
            }
            catch (System.Text.Json.JsonException)
            {
                continue;
            }
            if (parsed is null || parsed["Turn"] is not JsonObject turn)
                continue;
            string? kind = JsonKinds.StringOrNull(parsed[TranscribeTurn.RecordKindField]);
            if (kind == SendEvent.PromptKind && _promptsKept is not null)
                prompts.Add((turn, JsonKinds.StringOrNull(parsed["Channel"])));
            if (kind != TurnKind)
                continue;
            turns.Add((turn, JsonKinds.StringOrNull(parsed["Channel"]), parsed["EmbedEntities"] is not JsonValue flag || !flag.TryGetValue(out bool embed) || embed,
                DateTimeOffset.TryParse(JsonKinds.StringOrNull(parsed["Sent"]), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var sent) ? sent : null,
                parsed["Before"] as JsonArray, JsonKinds.TryReadInteger(parsed["Kept"], out long kept) ? kept : null));
        }

        // A turn in the same batch waits to hear of its prompt, so they are begun together.
        var keeping = Task.WhenAll(prompts.Select(prompt => KeepPromptAsync(prompt.Turn, prompt.Channel, cancellationToken)));
        await NoteAsync(turns.Select(turn => (turn.Turn, turn.Channel)).ToList(), cancellationToken).ConfigureAwait(false);
        var results = new JsonObject[turns.Count];
        using var gate = new SemaphoreSlim(TurnsEmbeddedAtOnce);
        await Task.WhenAll(turns.Select(async (turn, index) =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                results[index] = await EmbedTurnAsync(new JsonObject { ["turn"] = turn.Turn.DeepClone() }, turn.Channel, null, turn.EmbedEntities, cancellationToken, turn.Sent, turn.Before, turn.Kept).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);
        await keeping.ConfigureAwait(false);
        return results;
    }

    // Every turn of a batch noted before any is chunked, so one is never chunked without knowing of another beside it. A benchmark's turn is never padded, so it isn't noted.
    private async Task NoteAsync(IReadOnlyList<(JsonObject Turn, string? Channel)> turns, CancellationToken cancellationToken)
    {
        if (_turnsSaid is null)
            return;
        var rows = turns.Select(turn => RowOf(turn.Turn, turn.Channel)).OfType<JsonObject>().Where(row => !SummaryCache.Keeps(ChannelOf(row))).ToList();
        try
        {
            await _turnsSaid.NoteAsync(rows.Select(row => (Of(row, "TranscriptId"), Of(row, "UserId"), Of(row, "ConversationId"), SaidAt(row))).ToList(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await WriteTimingsAsync(rows[0], ChannelOf(rows[0]), $"{rows.Count} turns could not be noted as said, so the next may not wait for them: {exception.GetType().Name}", 0, cancellationToken, maas.Data.LogLevels.Warn).ConfigureAwait(false);
        }
    }

    private static JsonObject? RowOf(JsonObject turn, string? channel)
    {
        try
        {
            return TranscribeTurn.BuildRow(TranscribeTurn.CompleteTurn(turn, channel, null, DateTimeOffset.UtcNow));
        }
        catch (TranscribeRecordError)
        {
            // Said when the turn itself is recorded.
            return null;
        }
    }

    private static string Of(JsonObject row, string name) => JsonKinds.StringOrNull(row[name]) ?? string.Empty;

    private static DateTimeOffset SaidAt(JsonObject row)
        => DateTimeOffset.TryParse(Of(row, "Timestamp"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var said) ? said : DateTimeOffset.UtcNow;

    // embed_turn's work for one turn: the row built, its prompt and response embedded with embed_text, then sent as the Transcripts row, with a
    // Logs row timing each step; a live turn's nouns and places are embedded after, without the hub's batch waiting on them.
    public Task<JsonObject> EmbedTurnAsync(JsonObject body, string? channel, CancellationToken cancellationToken)
        => EmbedTurnAsync(body, channel, null, embedEntities: true, cancellationToken);

    public async Task<JsonObject> EmbedTurnAsync(JsonObject body, string? channel, string? user, bool embedEntities, CancellationToken cancellationToken,
        DateTimeOffset? sent = null, JsonArray? before = null, long? kept = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        var clock = Stopwatch.StartNew();

        JsonObject row;
        try
        {
            var turn = body["turn"] is null ? body : TranscribeTurn.ReadTurn(body["turn"]);
            var completed = TranscribeTurn.CompleteTurn(turn, channel, user, DateTimeOffset.UtcNow);
            // What enrich_prompt sent with the prompt is on its way once the prompt itself was read here.
            if (kept is not null && await PromptAsync(completed, channel, prompt => prompt.Seen, PromptsKept.LongestToSee, cancellationToken).ConfigureAwait(false) is not null)
                completed[TranscribeTurn.PromptKeptField] = true;
            else
                kept = null;
            row = TranscribeTurn.BuildRow(completed);
        }
        catch (TranscribeRecordError error)
        {
            return new JsonObject
            {
                ["ok"] = false,
                ["turnId"] = string.Empty,
                ["failure"] = new JsonObject { ["step"] = "build", ["message"] = error.Message },
            };
        }

        long built = clock.ElapsedMilliseconds;
        // What was pasted is the person's too and came only now, so their side is made again with it, under a number of its own.
        bool answerAlone = kept is not null && string.IsNullOrWhiteSpace(JsonKinds.StringOrNull((row["Payload"] as JsonObject)?["Pasted"]));
        long write = answerAlone ? kept!.Value : Chunks.WriteAt(DateTimeOffset.UtcNow);
        // Each speaker's chunks are asked for and embedded while the raw words are, so they cost the turn no time of their own.
        // Its name and what was said before it are read once, for its chunks and its nodes alike.
        var asked = new Lazy<Task<ChunkQuestions.Turn>>(() => AskedAsync(row, sent, before, cancellationToken));
        var summaries = SummarizeAsync(row, cancellationToken, sent, before, write, answerAlone ? TranscriptLanes.EveSummaryAuthor : string.Empty, asked);
        var things = NameThingsAsync(row, channel, asked, cancellationToken);
        // The Response is read through its chunks, never matched whole, so its own vector is not made: one embedding call and a
        // quarter of the row saved a turn. decision-the-response-is-read-through-its-summary-and-chunks
        var embedding = TranscribeTurn.ResponseNotEmbedded();
        long responseEmbedded = clock.ElapsedMilliseconds;
        var promptEmbedding = await TranscribeTurn.EmbedPromptAsync(row, Embed, cancellationToken).ConfigureAwait(false);
        long promptEmbedded = clock.ElapsedMilliseconds;
        // A turn is recorded without waiting for its chunks, since the next turn's chunker waits for it to land; a benchmark's question is asked once its history has landed, so there the chunks come first.
        if (SummaryCache.Keeps(ChannelOf(row)))
            await summaries.ConfigureAwait(false);
        long sending = clock.ElapsedMilliseconds;
        byte[] bytes = TranscribeTurn.RowBytes(row);

        try
        {
            await _send(bytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            return new JsonObject
            {
                ["ok"] = false,
                ["turnId"] = JsonKinds.Copy(row["TranscriptId"]),
                ["bytes"] = bytes.Length,
                ["responseEmbedding"] = embedding,
                ["failure"] = new JsonObject { ["step"] = "send", ["message"] = ExceptionText.Of(error) },
            };
        }

        long rowSent = clock.ElapsedMilliseconds - sending;
        var (summarized, chunks, summarizeMs, chunkedBy, promptSteps) = await summaries.ConfigureAwait(false);
        long summariesDone = clock.ElapsedMilliseconds;
        var prompt = answerAlone ? await PromptAsync(row, channel, each => each.Chunks is not null, PromptsKept.LongestToMake, cancellationToken).ConfigureAwait(false) : null;
        // Whether the prompt's chunks landed before under a number of their own, so these take their place.
        bool over = kept is not null && !answerAlone;
        if (answerAlone && prompt is not { Chunks: >= 0 })
        {
            // The prompt's side was never made, so it is made here and the turn is one writing of its own.
            (chunks, promptSteps, write, answerAlone) = (await WithPromptAsync(row, sent, before, summarized, chunks, promptSteps, cancellationToken).ConfigureAwait(false)).Whole();
            over = true;
        }
        IReadOnlyList<ChunkRecord>? theirs = answerAlone ? null : chunks;
        if (await (over ? SendOverAsync(row, channel, chunks, cancellationToken) : SendChunksAsync(chunks, cancellationToken)).ConfigureAwait(false) is { } chunksError)
            summarized.Add(("ChunksError", chunksError));
        else if (!answerAlone)
            await HandOnAsync(row, channel, chunks, things, cancellationToken).ConfigureAwait(false);
        else if (await FollowedAsync(row, channel, cancellationToken).ConfigureAwait(false))
        {
            // Silver is made of a whole turn, once, so it is handed on when both halves are in hand. decision-a-prompt-is-kept-the-moment-it-is-said
            if (await PromptChunksAsync(row, channel, write, prompt!.Chunks!.Value, cancellationToken).ConfigureAwait(false) is { } promptChunks)
            {
                theirs = promptChunks;
                await HandOnAsync(row, channel, [.. promptChunks, .. chunks], things, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                (chunks, promptSteps, write, answerAlone) = (await WithPromptAsync(row, sent, before, summarized, chunks, promptSteps, cancellationToken).ConfigureAwait(false)).Whole();
                theirs = chunks;
                if (await SendOverAsync(row, channel, chunks, cancellationToken).ConfigureAwait(false) is { } againError)
                    summarized.Add(("ChunksError", againError));
                else
                    await HandOnAsync(row, channel, chunks, things, cancellationToken).ConfigureAwait(false);
            }
        }
        await SendStepsAsync(row, channel, promptSteps, write, answerAlone ? prompt!.Steps : 0, cancellationToken).ConfigureAwait(false);
        await KeepThingsAsync(row, channel, await things.ConfigureAwait(false), theirs, cancellationToken).ConfigureAwait(false);
        // The turn is recorded and answers ok, so without this row a memory never made is known to nobody.
        if (NotRemembered(summarized, JsonKinds.StringOrNull(row["TranscriptId"]) ?? string.Empty) is { } lost)
            await WriteTimingsAsync(row, channel, lost, 0, cancellationToken, maas.Data.LogLevels.Error).ConfigureAwait(false);

        var steps = TranscribeTurn.StepTimings(built, responseEmbedded, summariesDone, clock.ElapsedMilliseconds);
        steps["embedPromptMs"] = promptEmbedded - responseEmbedded;
        steps["sendMs"] = rowSent + clock.ElapsedMilliseconds - summariesDone;
        if (_summarize is not null)
            steps["summarizeMs"] = summarizeMs;
        if (chunkedBy.Length > 0)
            steps["chunkedBy"] = chunkedBy + (answerAlone ? ", its prompt kept before its answer" : string.Empty);
        var timingsLog = await WriteTimingsAsync(row, channel, TranscribeTurn.TimingsLine(steps, bytes.Length),
            JsonKinds.TryReadInteger(steps["totalMs"], out long total) ? total : 0, cancellationToken).ConfigureAwait(false);

        // The turn's nouns and places are found by Data Explorer as the row lands, so their vectors are made once it has, without the caller waiting.
        if (embedEntities && _embedEntitiesAfterSend && JsonKinds.StringOrNull(row["TranscriptId"]) is { Length: > 0 } turnId)
            _ = Task.Run(() => EmbedEntitiesAfterSendAsync(row, channel, turnId, kept is null ? string.Empty : TranscriptLanes.EveAuthor), CancellationToken.None);

        return new JsonObject
        {
            ["ok"] = true,
            ["turnId"] = JsonKinds.Copy(row["TranscriptId"]),
            ["exchangeId"] = JsonKinds.Copy(row["ExchangeId"]),
            ["conversationId"] = JsonKinds.Copy(row["ConversationId"]),
            ["bytes"] = bytes.Length,
            ["promptEmbedding"] = promptEmbedding,
            ["responseEmbedding"] = embedding,
            ["summaries"] = SummaryOutcome(summarized),
            ["steps"] = steps,
            ["timingsLog"] = timingsLog,
            ["totalMs"] = clock.ElapsedMilliseconds,
        };
    }

    // embed_turn's work for a prompt not answered yet: its chunks and their vectors, under the id and the number its turn will take. A failure is left to the turn, which makes it again.
    private async Task KeepPromptAsync(JsonObject turn, string? channel, CancellationToken cancellationToken)
    {
        if (RowOf(turn, channel) is not { } row)
            return;
        string turnId = Of(row, "TranscriptId");
        try
        {
            // Handed over again once it was made, or too old to be anybody's prompt.
            if (await _promptsKept!.ReadAsync(turnId, cancellationToken).ConfigureAwait(false) is not { Chunks: null } prompt)
                return;
            await _promptsKept.SeenAsync(turnId, cancellationToken).ConfigureAwait(false);
            var clock = Stopwatch.StartNew();
            var (columns, chunks, _, chunkedBy, steps) = await SummarizeAsync(row, cancellationToken, null, null, prompt.Write, TranscriptLanes.UserSummaryAuthor).ConfigureAwait(false);
            string? failed = NotRemembered(columns, turnId) ?? await SendChunksAsync(chunks, cancellationToken).ConfigureAwait(false);
            if (failed is null)
                await SendStepsAsync(row, channel, steps, prompt.Write, 0, cancellationToken).ConfigureAwait(false);
            await _promptsKept.MadeAsync(turnId, failed is null ? chunks.Count : -1, failed is null ? steps.Count : 0, cancellationToken).ConfigureAwait(false);
            await WriteTimingsAsync(row, channel, failed is null ? $"Kept a prompt before its answer: {chunks.Count} chunks in {clock.ElapsedMilliseconds} ms, {chunkedBy}" : $"A prompt is left for its answer to keep: {failed}", clock.ElapsedMilliseconds,
                cancellationToken, failed is null ? maas.Data.LogLevels.Info : maas.Data.LogLevels.Warn).ConfigureAwait(false);
            if (_embedEntitiesAfterSend)
                _ = Task.Run(() => EmbedEntitiesAfterSendAsync(row, channel, turnId, TranscriptLanes.UserAuthor), CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await WriteTimingsAsync(row, channel, $"A prompt is left for its answer to keep: {ExceptionText.Of(exception)}", 0, cancellationToken, maas.Data.LogLevels.Warn).ConfigureAwait(false);
        }
    }

    // The turn's prompt once `ready` holds of it; null when it doesn't in time, or storage can't say.
    private async Task<PromptsKept.Kept?> PromptAsync(JsonObject row, string? channel, Func<PromptsKept.Kept, bool> ready, TimeSpan longest, CancellationToken cancellationToken)
    {
        if (_promptsKept is null)
            return null;
        try
        {
            return await _promptsKept.WaitAsync(Of(row, "TranscriptId") is { Length: > 0 } id ? id : Of(row, "TurnId"), ready, longest, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await WriteTimingsAsync(row, channel, $"What became of a turn's prompt could not be told, so it is kept whole: {exception.GetType().Name}", 0, cancellationToken, maas.Data.LogLevels.Warn).ConfigureAwait(false);
            return null;
        }
    }

    private sealed record WholeTurn(List<ChunkRecord> Chunks, IReadOnlyList<PromptSteps.Step> Steps, long Write)
    {
        public (List<ChunkRecord>, IReadOnlyList<PromptSteps.Step>, long, bool) Whole() => (Chunks, Steps, Write, false);
    }

    // The person's side made now and put with the answer's, all of it one later writing, so whatever landed of the earlier one is read by nobody.
    private async Task<WholeTurn> WithPromptAsync(JsonObject row, DateTimeOffset? sent, JsonArray? before, List<(string Column, JsonNode? Value)> summarized, IReadOnlyList<ChunkRecord> answer, IReadOnlyList<PromptSteps.Step> answerSteps, CancellationToken cancellationToken)
    {
        long write = Chunks.WriteAt(DateTimeOffset.UtcNow);
        var (columns, chunks, _, _, steps) = await SummarizeAsync(row, cancellationToken, sent, before, write, TranscriptLanes.UserSummaryAuthor).ConfigureAwait(false);
        summarized.AddRange(columns);
        return new WholeTurn([.. chunks, .. answer.Select(chunk => chunk with { Write = write })], [.. steps, .. answerSteps], write);
    }

    // The prompt's chunks as they landed, or null when not all of them do in time.
    private async Task<IReadOnlyList<ChunkRecord>?> PromptChunksAsync(JsonObject row, string? channel, long write, int wanted, CancellationToken cancellationToken)
    {
        if (wanted == 0)
            return [];
        string turnId = Of(row, "TranscriptId"), userId = Of(row, "UserId");
        string why = "they never landed";
        for (var waited = TimeSpan.Zero; ; waited += EmbedEntityVectors.LandedPoll)
        {
            try
            {
                var rows = await QueryRowsAsync(Chunks.WritingQuery(userId, turnId, TranscriptLanes.UserSummaryAuthor, write), cancellationToken).ConfigureAwait(false);
                if (rows.Count >= wanted)
                    return rows.Select(found => new ChunkRecord(turnId, userId, TranscriptLanes.UserSummaryAuthor, JsonKinds.TryReadInteger(found["Position"], out long place) ? (int)place : 0,
                        Of(found, "Chunk"), [], SaidAt(row), Of(found, "Kind")) { Write = write }).ToList();
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                why = exception.GetType().Name;
            }
            if (waited >= EntityVectorsWait)
                break;
            await _promptsKept!.PauseAsync(EmbedEntityVectors.LandedPoll, cancellationToken).ConfigureAwait(false);
        }
        await WriteTimingsAsync(row, channel, $"A turn is made again whole, since its prompt's chunks could not be read back: {why}", 0, cancellationToken, maas.Data.LogLevels.Warn).ConfigureAwait(false);
        return null;
    }

    // Private, run by Data Factory: the newest turns summarized under an older rule, each summarized again from its transcript and its chunks
    // sent, which recall reads in place of the old since Chunks keeps a turn's last summarizing. decision-an-old-turn-is-redone-not-edited
    public async Task<JsonObject> RedoOutdatedTurnsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        int most = RedoTurns.Most(JsonKinds.TryReadInteger(body?["most"], out long asked) ? (int)Math.Min(asked, int.MaxValue) : null);
        var turns = await QueryRowsAsync(RedoTurns.OutdatedQuery(most), cancellationToken).ConfigureAwait(false);
        var failures = new System.Collections.Concurrent.ConcurrentBag<string>();
        int redone = 0;
        using var gate = new SemaphoreSlim(TurnsEmbeddedAtOnce);
        await Task.WhenAll(turns.Select(async found =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var row = new JsonObject
                {
                    ["TranscriptId"] = JsonKinds.Copy(found["TranscriptId"]),
                    ["UserId"] = JsonKinds.Copy(found["UserId"]),
                    ["Timestamp"] = JsonKinds.Copy(found["Timestamp"]),
                    ["Prompt"] = JsonKinds.Copy(found["Prompt"]),
                    ["Pasted"] = JsonKinds.Copy(found["Pasted"]),
                    ["Response"] = JsonKinds.Copy(found["Response"]),
                    ["Payload"] = new JsonObject { ["UserDisplayName"] = JsonKinds.Copy(found["UserDisplayName"]) },
                };
                string turnId = JsonKinds.StringOrNull(row["TranscriptId"]) ?? string.Empty;
                long write = Chunks.WriteAt(DateTimeOffset.UtcNow);
                var (columns, chunks, _, _, promptSteps) = await SummarizeAsync(row, cancellationToken, write: write).ConfigureAwait(false);
                // Both sides or neither: recall keeps a turn's last summarizing, so one side sent alone would hide the other side's old chunks.
                string errors = string.Join("; ", columns.Where(column => column.Column.EndsWith("Error", StringComparison.Ordinal) && column.Value?.ToString() is { Length: > 0 })
                    .Select(column => $"{column.Column} {column.Value}"));
                string? failed = errors.Length > 0 ? errors
                    : chunks.Count == 0 ? "no chunks made"
                    : await SendOverAsync(row, ChannelOf(row), chunks, cancellationToken).ConfigureAwait(false);
                if (failed is null)
                {
                    await SendStepsAsync(row, ChannelOf(row), promptSteps, write, 0, cancellationToken).ConfigureAwait(false);
                    Interlocked.Increment(ref redone);
                }
                else
                    failures.Add($"{turnId}: {failed}");
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        long remaining = -1;
        try
        {
            var counted = await QueryRowsAsync(RedoTurns.RemainingQuery(), cancellationToken).ConfigureAwait(false);
            // Counted before this call's chunks land, so the turns just redone are taken off.
            remaining = counted.FirstOrDefault() is { } first && JsonKinds.TryReadInteger(first["Count"], out long left) ? Math.Max(0, left - redone) : -1;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            failures.Add($"counting what is left: {ExceptionText.Of(exception)}");
        }

        return new JsonObject
        {
            ["ok"] = failures.IsEmpty,
            ["found"] = turns.Count,
            ["redone"] = redone,
            ["remaining"] = remaining,
            ["failures"] = new JsonArray(failures.Take(20).Select(failure => (JsonNode?)failure).ToArray()),
            ["totalMs"] = clock.ElapsedMilliseconds,
        };
    }

    // Each speaker's chunks as Chunks rows, each with its own vector, any reason a side made none as an Error column, and how long they took;
    // and which words they were chunked by; nothing when no model is reached. One speaker's alone when an author is named. A side that fails makes no chunks and says why, so the turn is still recorded.
    private async Task<(List<(string Column, JsonNode? Value)> Columns, List<ChunkRecord> Chunks, long Ms, string ChunkedBy, IReadOnlyList<PromptSteps.Step> Steps)> SummarizeAsync(JsonObject row, CancellationToken cancellationToken,
        DateTimeOffset? sent = null, JsonArray? before = null, long write = 0, string author = "", Lazy<Task<ChunkQuestions.Turn>>? asked = null)
    {
        var columns = new List<(string Column, JsonNode? Value)>();
        var chunks = new List<ChunkRecord>();
        if (_summarize is null)
            return (columns, chunks, 0, string.Empty, []);
        var clock = Stopwatch.StartNew();
        string turnId = JsonKinds.StringOrNull(row["TranscriptId"]) ?? string.Empty;
        string userId = JsonKinds.StringOrNull(row["UserId"]) ?? string.Empty;
        // A chunk is dated when it was said, not when it was summarized, so a chunk's history reads in the order it was told.
        var said = SaidAt(row);
        // A saying of a call reaches here after later turns may have been refined, and Re-Chunk reads on from the newest date it has read, so its chunks
        // are dated when they were sent; the transcript keeps the time it was said.
        var dated = sent ?? said;
        // Whichever Bronze Chunk prompts are in use; with none, the turn is recorded and makes no chunks.
        var chunkPrompts = await _chunkPrompts(cancellationToken).ConfigureAwait(false);
        if (chunkPrompts.Count == 0)
            return (columns, chunks, clock.ElapsedMilliseconds, PromptTable.NoneInUse(PromptTable.BronzeChunk), []);
        var turn = (await (asked?.Value ?? AskedAsync(row, sent, before, cancellationToken)).ConfigureAwait(false)) with { Instruction = chunkPrompts[0] };
        bool keepsSteps = IsDrawn(row);
        var restated = author == TranscriptLanes.UserSummaryAuthor ? Task.FromResult<(IReadOnlyList<ChunkRecord>, string)>(([], string.Empty)) : RestateAsync(row, turnId, userId, turn, dated, cancellationToken);
        var sides = await Task.WhenAll(new[] { (ChunkQuestions.OfPerson(turn), "PromptSummary", TranscriptLanes.UserSummaryAuthor), (ChunkQuestions.OfAnswer(turn), "ResponseSummary", TranscriptLanes.EveSummaryAuthor) }.Where(side => author.Length == 0 || side.Item3 == author).Select(async side =>
        {
            if (side.Item1.Count == 0)
                return (side.Item2, Error: string.Empty, Chunks: (IReadOnlyList<ChunkRecord>)[], Steps: (IReadOnlyList<PromptSteps.Step>)[]);
            // Every piece of a long side is summarized, so chunks are made with no cap; a piece with no fact adds nothing, and the first failure is kept.
            var replies = new List<string>();
            var did = new BronzeSteps.Side(turnId, side.Item3, []);
            string error = string.Empty;
            foreach (var question in side.Item1)
            {
                (string pieceReply, string pieceError) = await BronzeSteps.RunAsync((prompt, given, asked) => AskAsync((id, text, token) => _summarize(prompt, id, text, token), prompt, row, turnId, given, asked), chunkPrompts, question.Prompt, cancellationToken, keepsSteps ? did : null).ConfigureAwait(false);
                if (pieceError.Length > 0 && error.Length == 0)
                    error = pieceError;
                if (TurnSummary.Clean(pieceReply).Length > 0)
                    replies.Add(pieceReply.Trim());
            }
            string reply = string.Join("\n", replies);
            // No prose summary is kept beside the chunks: recall reads the chunks alone. decision-recall-reads-chunks-alone
            if (TurnSummary.Clean(reply).Length == 0)
                return (side.Item2, Error: error, Chunks: (IReadOnlyList<ChunkRecord>)[], Steps: did.Steps);
            var (made, chunkError) = await EmbedChunksAsync(turnId, userId, side.Item3, reply, dated, cancellationToken).ConfigureAwait(false);
            string errors = string.Join("; ", new[] { error, chunkError }.Where(reason => reason.Length > 0));
            return (side.Item2, Error: errors, Chunks: made, Steps: BronzeSteps.Keyed(did, reply));
        })).ConfigureAwait(false);
        foreach (var side in sides)
        {
            if (side.Error.Length > 0)
                columns.Add((side.Item1 + "Error", side.Error));
            chunks.AddRange(side.Chunks);
        }
        var (summaryChunks, restateError) = await restated.ConfigureAwait(false);
        chunks.AddRange(summaryChunks);
        chunks = chunks.Select(chunk => chunk with { Write = write }).ToList();
        if (restateError.Length > 0)
            columns.Add(("TurnSummaryError", restateError));
        return (columns, chunks, clock.ElapsedMilliseconds, PromptTable.ChunkedBy(chunkPrompts[0]) + (chunkPrompts.Count > 1 ? $", then {PromptTable.Used(chunkPrompts.Skip(1).ToList())}" : string.Empty), sides.SelectMany(side => side.Steps).ToList());
    }

    // A benchmark's history is hundreds of turns no page draws, so what its prompts did isn't kept and nothing names its things; a try's own turns are automated too, so it is told by the name it goes by.
    private static bool IsDrawn(JsonObject row) => Of(row, "TranscriptId").Length > 0 && Of(row, "UserId").Trim().Length > 0 && JsonKinds.StringOrNull((row["Payload"] as JsonObject)?["UserDisplayName"]) != AutomatedPersona.UserDisplayName;

    // A turn as a model is asked about it: both sides, what was said before it, and the person by the name they signed in with, read from their own turns when this one does not carry it.
    private async Task<ChunkQuestions.Turn> AskedAsync(JsonObject row, DateTimeOffset? sent, JsonArray? before, CancellationToken cancellationToken)
    {
        string userId = Of(row, "UserId");
        string person = JsonKinds.StringOrNull((row["Payload"] as JsonObject)?["UserDisplayName"])?.Trim() is { Length: > 0 } named ? named
            : await PersonNameAsync(userId, cancellationToken).ConfigureAwait(false);
        return new(person, SaidOf(row), Of(row, "Response"), await BronzePaddingAsync(row, Of(row, "TranscriptId"), userId, SaidAt(row), before, cancellationToken).ConfigureAwait(false));
    }

    // The things in a turn and how they join, asked for beside its chunks; null while nothing names them. A failure is said in Logs and costs the turn nothing, since the dictionary's words stand.
    private async Task<MakeBronzeNodes.Made?> NameThingsAsync(JsonObject row, string? channel, Lazy<Task<ChunkQuestions.Turn>> asked, CancellationToken cancellationToken)
    {
        if (_bronzeNodes is null || !IsDrawn(row))
            return null;
        try
        {
            return await _bronzeNodes.RunAsync(Of(row, "TranscriptId"), Of(row, "UserId"), SaidAt(row), Chunks.WriteAt(DateTimeOffset.UtcNow), () => asked.Value, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await WriteTimingsAsync(row, channel, $"The things in a turn were not named: {ExceptionText.Of(exception)}", 0, cancellationToken, maas.Data.LogLevels.Warn).ConfigureAwait(false);
            return null;
        }
    }

    // What was named, put on the hub with what the prompt did in one batch, since a side is read by its highest number and half of it would look whole.
    private async Task KeepThingsAsync(JsonObject row, string? channel, MakeBronzeNodes.Made? made, IReadOnlyList<ChunkRecord>? chunks, CancellationToken cancellationToken)
    {
        if (made is null)
            return;
        var steps = made.Steps.Count == 0 ? [] : PromptSteps.Rows(Of(row, "UserId"), made.Steps, made.Nodes.Count > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(made.Nodes[0].Write).UtcDateTime : DateTime.UtcNow);
        byte[][] encoded = [.. made.Nodes.Select(node => SendEvent.Encode(node, SendEvent.BronzeNodeKind)), .. made.Edges.Select(edge => SendEvent.Encode(edge, SendEvent.BronzeEdgeKind)), .. steps.Select(step => SendEvent.Encode(step, SendEvent.PromptStepKind))];
        string? failed = encoded.Length == 0 ? null : await SendWholeAsync(row, channel, encoded, $"What was named in a turn is too large for one send, so its {encoded.Length} rows go in parts", cancellationToken).ConfigureAwait(false);
        string line = made.Line(chunks?.Where(chunk => chunk.Author == TranscriptLanes.UserSummaryAuthor).Select(chunk => chunk.Chunk).ToList());
        await WriteTimingsAsync(row, channel, failed is null ? line : $"The things in a turn were named and not kept: {failed}", made.Milliseconds, cancellationToken,
            failed is null && made.Failures.Count == 0 ? maas.Data.LogLevels.Info : maas.Data.LogLevels.Warn).ConfigureAwait(false);
        // Recall finds a node by its name's vector, made now whoever reads the rows, so those named before the switch is on are found once it is.
        if (failed is null && made.Things.Count > 0 && await EntityVectors.ForNamesAsync(made.Things.Select(node => node.NodeId).Distinct(StringComparer.Ordinal).ToList(), cancellationToken).ConfigureAwait(false) is var vectors
            && EmbedEntityVectors.TimingsLevel(vectors) is var level && level != maas.Data.LogLevels.Info)
            await WriteTimingsAsync(row, channel, EmbedEntityVectors.TimingsLine(vectors), 0, cancellationToken, level).ConfigureAwait(false);
    }

    // Bronze Padding: the person's transcripts just before this one, a plain read and never a model call; a benchmark's turn is never
    // padded, so its summaries stay cached, and a read that fails or finds nothing chunks the turn without it rather than waiting.
    private async Task<IReadOnlyList<ChunkRechunking.PriorTurn>> BronzePaddingAsync(JsonObject row, string turnId, string userId, DateTimeOffset said, JsonArray? before, CancellationToken cancellationToken)
    {
        if (userId.Trim().Length == 0 || SummaryCache.Keeps(ChannelOf(row)))
            return [];
        try
        {
            var sentWith = SpokenCall.Turns(before);
            var waited = new TurnsSaid.Wait(null, TimeSpan.Zero);
            if (_turnsSaid is not null)
            {
                int padding = await _turnsSaid.CountAsync(RecallRankSetting.BronzePadding, cancellationToken).ConfigureAwait(false);
                if (padding == 0)
                    return [];
                waited = await _turnsSaid.BeforeAsync(userId, Of(row, "ConversationId"), turnId, said, padding, sentWith.Select(turn => new DateTimeOffset(turn.Said)).ToList(), cancellationToken).ConfigureAwait(false);
                if (waited.Waited > TimeSpan.Zero)
                    await WriteTimingsAsync(row, ChannelOf(row), $"Waited {waited.Waited.TotalSeconds:0} seconds for what was said before a turn, {(waited.Missing is null ? "and it landed" : "and chunked it without, since it never landed")}", 0, cancellationToken).ConfigureAwait(false);
            }
            var rows = await QueryRowsAsync(ChunkPadding.BronzeQuery(userId, Of(row, "ConversationId"), turnId, said, sentWith), cancellationToken).ConfigureAwait(false);
            return rows.Select(found => new ChunkRechunking.PriorTurn(JsonKinds.StringOrNull(found["Prompt"]) ?? string.Empty,
                JsonKinds.StringOrNull(found["Response"]) ?? string.Empty,
                DateTime.TryParse(JsonKinds.StringOrNull(found["Timestamp"]), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : DateTime.MinValue)).Where(turn => waited.Shows(new DateTimeOffset(turn.Said))).ToArray();
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Only up to where the cluster's own answer begins, since that can hold the query, and the query a call's own words.
            string why = exception is TranscribeRecordError ? exception.Message.Split('{', '[')[0].TrimEnd(' ', ':') : exception.GetType().Name;
            await WriteTimingsAsync(row, ChannelOf(row), $"Chunked a turn without what was said before it, which could not be read: {why}", 0, cancellationToken, maas.Data.LogLevels.Warn).ConfigureAwait(false);
            return [];
        }
    }

    // A person's name as their own turns last recorded it, empty when none did or the read fails; a missing name never stops a summary.
    private async Task<string> PersonNameAsync(string userId, CancellationToken cancellationToken)
    {
        if (userId.Trim().Length == 0)
            return string.Empty;
        try
        {
            var rows = await QueryRowsAsync(TurnSummary.PersonNameQuery(userId), cancellationToken).ConfigureAwait(false);
            return rows.Select(found => JsonKinds.StringOrNull(found["Name"])?.Trim() ?? string.Empty).FirstOrDefault(name => name.Length > 0) ?? string.Empty;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return string.Empty;
        }
    }

    // The channel a turn came on, which a Transcripts row keeps in its Payload and nowhere else.
    private static string? ChannelOf(JsonObject row) => JsonKinds.StringOrNull((row["Payload"] as JsonObject)?["Channel"]);

    // What the person said: what was typed, then what was attached, as the Transcript page shows it.
    public static string SaidOf(JsonObject row)
        => TranscriptPlaceholders.Prompt(JsonKinds.StringOrNull(row["Prompt"]) ?? string.Empty, JsonKinds.StringOrNull(row["Pasted"]) ?? string.Empty);

    // restate_turn, private, no route and no tool: the whole turn in one line, a chunk of kind summary at Position 0 beside the person's own,
    // so recall finds it as it finds a chunk. decision-every-turn-is-restated-as-one-summary
    private async Task<(IReadOnlyList<ChunkRecord> Chunks, string Error)> RestateAsync(
        JsonObject row, string turnId, string userId, ChunkQuestions.Turn turn, DateTimeOffset said, CancellationToken cancellationToken)
    {
        // A turn of only a picture or a paste is still a turn: it is restated from what was attached, and skipped only when neither side said anything.
        if (_restate is null || ChunkQuestions.Restatement(turn) is not { } question)
            return ([], string.Empty);
        var (reply, error) = await AskAsync(_restate, question.Instruction, row, turnId, question.Prompt, cancellationToken).ConfigureAwait(false);
        string line = TurnSummary.Restatement(reply);
        if (line.Length == 0)
            return ([], error);
        var (made, chunkError) = await EmbedChunksAsync(turnId, userId, TranscriptLanes.TurnSummaryAuthor, $"{ChunkKinds.Summary}: {line}", said, cancellationToken).ConfigureAwait(false);
        return (made.Select(chunk => chunk with { Position = 0 }).ToArray(), string.Join("; ", new[] { error, chunkError }.Where(reason => reason.Length > 0)));
    }

    // A summary or restatement asked of the model, or, for a benchmark's history turn, read from SummaryCache when the same question was asked
    // before; a cache that cannot be read or written only costs the model call it would have saved.
    // decision-a-benchmark-turn-is-summarized-once-ever
    private async Task<(string Reply, string Error)> AskAsync(
        Func<string, string, CancellationToken, Task<(string Summary, string Error)>> ask, string instruction, JsonObject row, string turnId, string prompt, CancellationToken cancellationToken)
    {
        if (!SummaryCache.Keeps(ChannelOf(row)))
            return await ask(turnId, prompt, cancellationToken).ConfigureAwait(false);
        string key = SummaryCache.Key(await _modelFor(instruction, cancellationToken).ConfigureAwait(false), instruction, prompt);
        try
        {
            if ((await QueryRowsAsync(SummaryCache.LookupQuery(key), cancellationToken).ConfigureAwait(false)).FirstOrDefault() is { } kept
                && JsonKinds.StringOrNull(kept["Reply"]) is { Length: > 0 } reply)
                return (reply, string.Empty);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
        }
        var asked = await ask(turnId, prompt, cancellationToken).ConfigureAwait(false);
        if (asked.Error.Length == 0 && asked.Summary.Length > 0)
        {
            try { await _send(SendEvent.Encode(new SummaryCache.SummaryRecord(key, asked.Summary, DateTime.UtcNow), SendEvent.SummaryKind), cancellationToken).ConfigureAwait(false); }
            catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested) { }
        }
        return asked;
    }

    // embed_chunks, private, no route and no tool: each chunk of one speaker's summary with its own vector, in one embed_text call; a
    // chunk embed_text refuses is left out, and a call that fails makes none and says why.
    public async Task<(IReadOnlyList<ChunkRecord> Chunks, string Error)> EmbedChunksAsync(
        string turnId, string userId, string author, string summary, DateTimeOffset saidAt, CancellationToken cancellationToken)
    {
        var chunks = Chunks.Lines(summary);
        if (chunks.Count == 0)
            return ([], string.Empty);
        try
        {
            var said = chunks.Select(chunk => author == TranscriptLanes.EveSummaryAuthor ? Chunks.SaidByEve(chunk.Text) : (Kept: chunk.Text, Claim: chunk.Text)).ToArray();
            var vectors = await Embed(said.Select(words => words.Claim).ToArray(), cancellationToken).ConfigureAwait(false);
            var made = chunks.Select((chunk, index) => (Chunk: chunk with { Text = said[index].Kept }, Index: index, Vector: index < vectors.Count ? vectors[index].Vector : null))
                .Where(item => item.Vector is { Count: > 0 })
                .Select(item => new ChunkRecord(turnId, userId, author, item.Index + 1, item.Chunk.Text, item.Vector!, saidAt, item.Chunk.Kind))
                .ToArray();
            return (made, made.Length < chunks.Count ? $"{chunks.Count - made.Length} of {chunks.Count} chunks got no vector" : string.Empty);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ([], ExceptionText.Of(exception));
        }
    }

    // The turn and the Bronze just kept of it put on the hub for follow_bronze, while Silver follows Bronze. One that can't be handed on is said in Logs and make_silver_chunks makes it, since the turn itself is kept.
    private async Task HandOnAsync(JsonObject row, string? channel, IReadOnlyList<ChunkRecord> chunks, Task<MakeBronzeNodes.Made?> things, CancellationToken cancellationToken)
    {
        try
        {
            if (chunks.Count == 0 || !await _silverFollows(cancellationToken).ConfigureAwait(false))
                return;
            if (SilverMaking.LandedOf(Of(row, "UserId"), Of(row, "TranscriptId"), Of(row, "ConversationId"), SaidAt(row), SaidOf(row), Of(row, "Response"), chunks) is { } landed)
                await _send(SendEvent.Encode(landed with { Named = await things.ConfigureAwait(false) is { } made && made.Nodes.Any(node => node.Author == TranscriptLanes.UserAuthor) }, SendEvent.BronzeLandedKind), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await WriteTimingsAsync(row, channel, $"Turn {JsonKinds.StringOrNull(row["TranscriptId"])} was not handed on for its Silver: {ExceptionText.Of(error)}", 0, cancellationToken, maas.Data.LogLevels.Error).ConfigureAwait(false);
        }
    }

    // Whether Silver follows Bronze, so nobody waits for a prompt's chunks that would be handed to no one; one that can't be read is said where the turn is handed on.
    private async Task<bool> FollowedAsync(JsonObject row, string? channel, CancellationToken cancellationToken)
    {
        try
        {
            return await _silverFollows(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            await WriteTimingsAsync(row, channel, $"Turn {Of(row, "TranscriptId")} was not handed on for its Silver: {ExceptionText.Of(error)}", 0, cancellationToken, maas.Data.LogLevels.Error).ConfigureAwait(false);
            return false;
        }
    }

    // What each Bronze prompt did, under the moment its writing began, so the two halves of a turn are one making. Sent once its chunks are and never in their way: a send that fails costs the page its numbers for one turn and the turn nothing.
    private async Task SendStepsAsync(JsonObject row, string? channel, IReadOnlyList<PromptSteps.Step> steps, long write, int after, CancellationToken cancellationToken)
    {
        if (steps.Count == 0)
            return;
        var encoded = PromptSteps.Rows(JsonKinds.StringOrNull(row["UserId"]) ?? string.Empty, steps, DateTimeOffset.FromUnixTimeMilliseconds(write).UtcDateTime, after).Select(step => SendEvent.Encode(step, SendEvent.PromptStepKind)).ToArray();
        if (await SendAllAsync(encoded, cancellationToken).ConfigureAwait(false) is { } error)
            await WriteTimingsAsync(row, channel, $"What the Bronze prompts did to a turn was not kept: {error}", 0, cancellationToken, maas.Data.LogLevels.Warn).ConfigureAwait(false);
    }

    // The turn's chunks put on the hub for Chunks, after its row, in one send where the app can; a failed send says why and never
    // unrecords the turn.
    private async Task<string?> SendChunksAsync(IReadOnlyList<ChunkRecord> chunks, CancellationToken cancellationToken)
    {
        return chunks.Count == 0 ? null : await SendAllAsync(chunks.Select(chunk => SendEvent.Encode(chunk, SendEvent.ChunkKind)).ToArray(), cancellationToken).ConfigureAwait(false);
    }

    // The chunks of a turn made again, in one batch the hub takes or refuses whole: the highest number alone is read, so half of this writing would hide all of the one before.
    private async Task<string?> SendOverAsync(JsonObject row, string? channel, IReadOnlyList<ChunkRecord> chunks, CancellationToken cancellationToken)
    {
        return chunks.Count == 0 ? null : await SendWholeAsync(row, channel, chunks.Select(chunk => SendEvent.Encode(chunk, SendEvent.ChunkKind)).ToArray(), $"A turn made again is too large for one send, so its {chunks.Count} chunks go in parts", cancellationToken).ConfigureAwait(false);
    }

    // Records in one batch the hub takes or refuses whole; those no batch can hold go in parts, and `tooLarge` says so in Logs.
    private async Task<string?> SendWholeAsync(JsonObject row, string? channel, IReadOnlyList<byte[]> encoded, string tooLarge, CancellationToken cancellationToken)
    {
        if (_sendWhole is null)
            return await SendAllAsync(encoded, cancellationToken).ConfigureAwait(false);
        try
        {
            if (await _sendWhole(encoded, cancellationToken).ConfigureAwait(false))
                return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ExceptionText.Of(exception);
        }
        await WriteTimingsAsync(row, channel, tooLarge, 0, cancellationToken, maas.Data.LogLevels.Warn).ConfigureAwait(false);
        return await SendAllAsync(encoded, cancellationToken).ConfigureAwait(false);
    }

    // Why records were not sent, null when they were.
    private async Task<string?> SendAllAsync(IReadOnlyList<byte[]> encoded, CancellationToken cancellationToken)
    {
        try
        {
            if (_sendMany is not null)
                await _sendMany(encoded, cancellationToken).ConfigureAwait(false);
            else
                foreach (var bytes in encoded)
                    await _send(bytes, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ExceptionText.Of(exception);
        }
    }

    // Which part of a turn was not turned into memory, and why; null when all of it was, a side that holds nothing worth keeping included. The turn's
    // id stands on a line of its own, since triage_errors groups by the first, and what was said is never in it.
    public static string? NotRemembered(IReadOnlyList<(string Column, JsonNode? Value)> outcome, string turnId)
    {
        var reasons = outcome.Where(column => column.Column.EndsWith("Error", StringComparison.Ordinal))
            .Select(column => $"{WhatFailed(column.Column)}: {JsonKinds.StringOrNull(column.Value)}").ToArray();
        return reasons.Length == 0 ? null : $"Did not remember all of a turn, {string.Join("; ", reasons)}\nTurn {turnId}";
    }

    private static string WhatFailed(string column) => column switch
    {
        "PromptSummaryError" => "the prompt",
        "ResponseSummaryError" => "the response",
        "ChunksError" => "its chunks were not sent",
        _ => "its summary",
    };

    // What the summaries came to, for the record send_event's detail shows: each side's length and any reason it is empty.
    private static JsonObject SummaryOutcome(List<(string Column, JsonNode? Value)> columns)
    {
        var outcome = new JsonObject();
        foreach (var (column, value) in columns)
            if (!column.EndsWith("Embedding", StringComparison.Ordinal))
                outcome[column] = value?.DeepClone();
        return outcome;
    }

    // A live turn's embed_entity_vectors, its outcome written to Logs as one transcribe row; never throws, since nobody is waiting on it.
    public async Task EmbedEntitiesAfterSendAsync(JsonObject row, string? channel, string turnId, string author = "")
    {
        try
        {
            var result = await EntityVectors.RunAsync([turnId], null, EntityVectorsWait, CancellationToken.None, author).ConfigureAwait(false);
            await WriteTimingsAsync(row, channel, EmbedEntityVectors.TimingsLine(result),
                JsonKinds.TryReadInteger(result["totalMs"], out long total) ? total : 0, CancellationToken.None, EmbedEntityVectors.TimingsLevel(result)).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            await WriteTimingsAsync(row, channel, $"Embedding entity texts failed: {ExceptionText.Of(error)}", 0, CancellationToken.None, maas.Data.LogLevels.Error).ConfigureAwait(false);
        }
    }

    // send_event, every channel's record of a turn: the turn put on the hub behind the one check a route needs, that the record is a transcript.
    public async Task<JsonObject> SendEventAsync(JsonObject body, string? channel, string? user, CancellationToken cancellationToken, string? userName = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (RefusedKind(body) is { } refused)
            return new JsonObject { ["ok"] = false, ["turnId"] = string.Empty, ["failure"] = new JsonObject { ["step"] = "kind", ["message"] = refused } };
        if (ScheduledPrompt(body) is { } prompt)
            return await LogScheduledRunAsync(body, prompt, channel, cancellationToken).ConfigureAwait(false);
        try
        {
            var turn = body["turn"] is null ? body : TranscribeTurn.ReadTurn(body["turn"]);
            if (SpokenCall.Read(turn, DateTimeOffset.UtcNow) is { Count: > 0 } call)
                return await SendCallAsync(turn, call, channel, user, cancellationToken, userName).ConfigureAwait(false);
        }
        catch (TranscribeRecordError error)
        {
            return new JsonObject { ["ok"] = false, ["turnId"] = string.Empty, ["failure"] = new JsonObject { ["step"] = "build", ["message"] = error.Message } };
        }
        var record = await SendTurnAsync(body, channel, user, embedEntities: true, cancellationToken, userName).ConfigureAwait(false);
        var alone = body["turn"] is null ? body : TranscribeTurn.ReadTurn(body["turn"]);
        if (SpokenCall.RunTogether(JsonKinds.StringOrNull(alone["Prompt"]) ?? JsonKinds.StringOrNull(alone["prompt"])) is > 0 and var together)
            record["runTogether"] = together;
        return record;
    }

    // The prompt of a scheduled run's report, read from the turn as CompleteTurn reads it, or null for anyone else's turn.
    public static string? ScheduledPrompt(JsonObject body)
    {
        try
        {
            var turn = body["turn"] is null ? body : TranscribeTurn.ReadTurn(body["turn"]);
            string? prompt = JsonKinds.StringOrNull(turn["Prompt"]) ?? JsonKinds.StringOrNull(turn["prompt"]);
            return maas.Data.ScheduledRun.Is(prompt) ? prompt : null;
        }
        catch (TranscribeRecordError)
        {
            return null;
        }
    }

    // A scheduled run's report becomes one Logs row and nothing else: no transcript, chunk, vector or cost, since a worker's thoughts are not memory.
    private async Task<JsonObject> LogScheduledRunAsync(JsonObject body, string prompt, string? channel, CancellationToken cancellationToken)
    {
        var turn = body["turn"] is null ? body : TranscribeTurn.ReadTurn(body["turn"]);
        string? response = JsonKinds.StringOrNull(turn["Response"]) ?? JsonKinds.StringOrNull(turn["response"]);
        var row = maas.Data.ScheduledRun.LogRow(prompt, response, channel, DateTimeOffset.UtcNow);
        try
        {
            await _send(maas.Data.SendEvent.Encode(row, maas.Data.SendEvent.LogKind), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            return new JsonObject { ["ok"] = false, ["turnId"] = string.Empty, ["failure"] = new JsonObject { ["step"] = "log", ["message"] = ExceptionText.Of(error) } };
        }
        return new JsonObject { ["ok"] = true, ["turnId"] = string.Empty, ["logged"] = row.Activity, ["logId"] = row.LogId };
    }

    // What a caller is shown: the whole record when it asks for detail, as the desktop does; otherwise one line, since an MCP client draws every field
    // as a row of its own and pays for each. decision-send-event-only-sends-and-embed-turn-embeds-off-the-hub
    public static JsonNode Shown(JsonObject record, bool detail)
    {
        if (detail)
            return record;
        if (!(record["ok"] is JsonValue ok && ok.TryGetValue(out bool sent) && sent))
            return JsonValue.Create($"Not recorded: {JsonKinds.StringOrNull(record["failure"]?["step"])} failed, {JsonKinds.StringOrNull(record["failure"]?["message"])}");
        if (record["logged"] is not null)
            return JsonValue.Create($"Logged the run of {JsonKinds.StringOrNull(record["logged"])}; a scheduled run writes no memory.");
        // How much of a call was kept is said, so the chat can tell the person.
        if (JsonKinds.TryReadInteger(record["sayings"], out long sayings))
            return JsonValue.Create($"Sent {sayings} {(sayings == 1 ? "saying" : "sayings")} of the call, each a turn of its own{(JsonKinds.StringOrNull(record["turnId"]) is { Length: > 0 } own ? $", and turn {own}" : string.Empty)}, in {record["totalMs"]} ms; each is embedded as it lands.");
        // The chat that ran a talk together is told while it can still do better with the next one; the turn is kept either way.
        string together = JsonKinds.TryReadInteger(record["runTogether"], out long held)
            ? $" Its prompt ran {held} sayings together, so what was answered to each is lost. This turn is kept, so do not send it again; from the next message on, send each thing said out loud in call, with what was answered and when, and only the newest message as prompt."
            : string.Empty;
        return JsonValue.Create($"Sent turn {JsonKinds.StringOrNull(record["turnId"])} in {record["totalMs"]} ms; it is embedded as it lands.{together}");
    }

    // Over a route a caller takes only kind transcript, so a model can send no other record; the person is the gateway's, never the body's.
    public static string? RefusedKind(JsonObject body)
    {
        string kind = body["kind"] is JsonValue value && value.TryGetValue(out string? text) ? text.Trim() : body["kind"] is null ? SendEvent.TranscriptKind : string.Empty;
        return string.Equals(kind, SendEvent.TranscriptKind, StringComparison.Ordinal)
            ? null
            : $"send_event takes only kind {SendEvent.TranscriptKind}, not {(body["kind"] is null ? "nothing" : body["kind"]!.ToJsonString())}";
    }

    // One transcribe row in Logs for a turn, its message, duration and level given; never throws, since the turn is already recorded.
    public async Task<JsonObject> WriteTimingsAsync(JsonObject row, string? channel, string message, long durationMs, CancellationToken cancellationToken, string level = maas.Data.LogLevels.Info)
    {
        try
        {
            await _send(TranscribeTurn.TimingsRecord(row, channel, message, durationMs, level), cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["written"] = true };
        }
        catch (Exception error)
        {
            return new JsonObject { ["written"] = false, ["error"] = ExceptionText.Of(error) };
        }
    }

    // One v2 query; a refusal is a TranscribeRecordError carrying the cluster's own words.
    public async Task<IReadOnlyList<JsonObject>> QueryRowsAsync(string query, CancellationToken cancellationToken)
    {
        var reply = await _kusto.QueryV2Async(query, HopTimeout, cancellationToken).ConfigureAwait(false);

        if (!reply.IsSuccess)
            throw new TranscribeRecordError($"Azure Data Explorer answered {reply.Status}: {JsonKinds.Truncate(reply.Text, 400)}");

        if (reply.Unfinished is { } unfinished)
            throw new TranscribeRecordError($"Data Explorer did not finish the query: {unfinished}");

        return KustoTable.ReadObjects(reply.Text);
    }

    // Proves this function can authenticate and reach the Event Hub without sending a record: a describe, never a send.
    public async Task<JsonObject> DiagnoseAsync(CancellationToken cancellationToken)
    {
        var report = new JsonObject
        {
            ["kustoQueryUri"] = _kusto.QueryUri,
            ["kustoDatabase"] = _kusto.Database,
            ["eventHubNamespace"] = _settings.EventHubNamespace,
            ["eventHubName"] = _settings.EventHubName,
            ["sentNothing"] = true,
        };

        string? eventHubToken = null;
        try
        {
            eventHubToken = await GetEventHubTokenAsync(cancellationToken).ConfigureAwait(false);
            report["eventhubToken"] = true;
        }
        catch (Exception error)
        {
            report["eventhubToken"] = false;
            report["eventhubTokenError"] = ExceptionText.Of(error);
        }

        try
        {
            await _kusto.GetTokenAsync(cancellationToken).ConfigureAwait(false);
            report["kustoToken"] = true;
        }
        catch (Exception error)
        {
            report["kustoToken"] = false;
            report["kustoTokenError"] = ExceptionText.Of(error);
        }

        if (eventHubToken is null)
            return report;

        try
        {
            string eventHubNamespace = FunctionSettings.Required(_settings.EventHubNamespace, FunctionSettings.EventHubNamespaceSetting);
            string eventHubName = FunctionSettings.Required(_settings.EventHubName, maas.Data.SendEvent.RecordsHubSetting);

            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{eventHubNamespace}/{eventHubName}?api-version=2014-01");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", eventHubToken);

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(HopTimeout);

            using var response = await _http.SendAsync(request, deadline.Token).ConfigureAwait(false);
            int status = (int)response.StatusCode;

            report["endpointStatus"] = status;
            report["authorized"] = response.IsSuccessStatusCode || (status != 401 && status != 403);
            if (status is 401 or 403)
                report["error"] = $"the Event Hub refused this identity: {status}";
        }
        catch (Exception error)
        {
            report["authorized"] = false;
            report["error"] = ExceptionText.Of(error);
        }

        return report;
    }

    public static JsonObject Fingerprint() => TranscribeTurn.Fingerprint();

    private async Task<string> GetEventHubTokenAsync(CancellationToken cancellationToken)
    {
        var token = await _credential.GetTokenAsync(new TokenRequestContext([EventHubScope]), cancellationToken).ConfigureAwait(false);
        return token.Token;
    }
}
