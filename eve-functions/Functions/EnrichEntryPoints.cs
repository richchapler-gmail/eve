using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// The four Enrich entry points around EnrichPrompt: Data Explorer as the function app's managed identity, the Logs write, and the knock and diagnosis.
// Free of the Functions host, so the transport's failure wording and the logs outcome are tested with a fake Data Explorer.
public sealed class EnrichEntryPoints
{

    // Long enough for the lookup on a cold cluster, so a turn is not abandoned mid-recall.
    public static readonly TimeSpan KustoTimeout = TimeSpan.FromSeconds(150);

    public const string NothingToLog = "the enrichment produced no steps to log";

    private readonly NonRetryingKustoClient _kusto;
    private readonly EmbedTexts _embed;
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task> _sendRecords;
    private readonly Func<DateTime> _utcNow;
    private readonly Func<string> _newLogId;

    // What was just said, by the id its turn will have, and whether it is kept before it is answered, which is data; null where no storage is reached.
    private readonly PromptsKept? _promptsKept;
    private readonly Func<CancellationToken, Task<bool>> _keepsPrompts;

    // try_recall's other try, which asks a model where recall asks none.
    private readonly Func<JsonObject, CancellationToken, Task<JsonObject>>? _tryThings;

    // The things in a prompt by the Tin Node prompt: for a turn while it is in use, and for a try whether it is or not.
    private readonly NameThings.Asker? _nameThings;
    private readonly Func<JsonObject, CancellationToken, Task<(NameThings.Asker? Names, JsonObject? Refused)>>? _tryNames;

    public EnrichEntryPoints(NonRetryingKustoClient kusto, EmbedTexts embed, Func<IReadOnlyList<byte[]>, CancellationToken, Task> sendRecords, Func<DateTime>? utcNow = null, Func<string>? newLogId = null,
        PromptsKept? promptsKept = null, Func<CancellationToken, Task<bool>>? keepsPrompts = null, Func<JsonObject, CancellationToken, Task<JsonObject>>? tryThings = null,
        NameThings.Asker? nameThings = null, Func<JsonObject, CancellationToken, Task<(NameThings.Asker? Names, JsonObject? Refused)>>? tryNames = null)
    {
        _nameThings = nameThings;
        _tryNames = tryNames;
        _tryThings = tryThings;
        _promptsKept = promptsKept;
        _keepsPrompts = keepsPrompts ?? (_ => Task.FromResult(false));
        _kusto = kusto ?? throw new ArgumentNullException(nameof(kusto));
        _embed = embed ?? throw new ArgumentNullException(nameof(embed));
        _sendRecords = sendRecords ?? throw new ArgumentNullException(nameof(sendRecords));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _newLogId = newLogId ?? (() => Guid.NewGuid().ToString("N"));
    }

    // Recalls turns for either channel with the same noun lookup and vector ranking.
    // Its own overload, so EnrichAsync still converts to the two-argument delegate the turn and the routes are written against.
    public Task<JsonObject> EnrichAsync(JsonObject body, CancellationToken cancellationToken) => EnrichAsync(body, cancellationToken, null);

    public async Task<JsonObject> EnrichAsync(JsonObject body, CancellationToken cancellationToken, Func<JsonObject, CancellationToken, Task>? progress)
    {
        ArgumentNullException.ThrowIfNull(body);

        string? channel = JsonKinds.StringOrNull(body["channel"]);
        string? turnId = JsonKinds.StringOrNull(body["turnId"]);

        var result = await EnrichPrompt.EnrichResultAsync(
            JsonKinds.StringOrNull(body["prompt"]),
            ReadFindings(body["findings"]),
            QueryRowsAsync,
            turnId ?? string.Empty,
            JsonKinds.StringOrNull(body["timeZone"]) ?? string.Empty,
            cancellationToken,
            JsonKinds.StringOrNull(body["userId"]) ?? string.Empty,
            ReadRecallOverrides(body),
            progress,
            _embed,
            _sendRecords,
            nameThings: _nameThings).ConfigureAwait(false);

        result["logs"] = await WriteLogsAsync(result, channel, turnId, cancellationToken).ConfigureAwait(false);
        result["_meta"] = new JsonObject
        {
            ["channel"] = JsonKinds.Copy(body["channel"]),
            ["turnId"] = JsonKinds.Copy(body["turnId"]),
            ["queryUri"] = _kusto.QueryUri,
        };
        return result;
    }

    // try_recall, an admin's: what would come back for a prompt through nodes beside what comes back today, kept nowhere.
    public async Task<JsonNode?> TryRecallAsync(JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        string prompt = (JsonKinds.StringOrNull(body[maas.Data.NodeRecall.PromptField]) ?? string.Empty).Trim();
        string userId = (JsonKinds.StringOrNull(body["userId"]) ?? string.Empty).Trim();
        if (prompt.Length == 0 || userId.Length == 0)
            return new JsonObject { ["message"] = prompt.Length == 0 ? $"Give the words to recall for as {maas.Data.NodeRecall.PromptField}." : EnrichPrompt.NoUserMessage };
        bool Asks(string field) => body[field] is JsonValue sent && sent.TryGetValue(out bool yes) && yes;
        bool things = Asks(maas.Data.TinNaming.ThingsField), turn = Asks(maas.Data.NodeRecall.TurnField);
        if (things && !turn)
            return _tryThings is null ? new JsonObject { ["message"] = "No model is reached from here, so the things could not be tried." } : await _tryThings(body, cancellationToken).ConfigureAwait(false);
        if (turn)
        {
            var (names, refused) = things && _tryNames is not null ? await _tryNames(body, cancellationToken).ConfigureAwait(false) : (_nameThings, null);
            return refused ?? await TryTurnAsync(prompt, userId, JsonKinds.StringOrNull(body["timeZone"]) ?? string.Empty, QueryRowsAsync, _embed, new DateTimeOffset(_utcNow(), TimeSpan.Zero), cancellationToken, names).ConfigureAwait(false);
        }
        double? nodeScore = JsonKinds.TryReadPythonFloat(body[maas.Data.NodeRecall.NodeScoreField], out double given) ? given : null;
        return await EnrichPrompt.TryRecallAsync(prompt, userId, nodeScore, QueryRowsAsync, _embed, cancellationToken,
            timed: Asks(maas.Data.NodeRecall.TimedField), nameThings: _nameThings).ConfigureAwait(false);
    }

    // try_recall's turn: the words packed by enrich_prompt's own steps with nothing sent to be kept, then read back as a Transcript's row is, so the Spike draws a
    // try with what draws a turn. decision-a-try-runs-the-real-prompts-and-keeps-nothing
    public static async Task<JsonObject> TryTurnAsync(string prompt, string userId, string timeZone, EnrichPrompt.QueryRows kusto, EmbedTexts embed, DateTimeOffset now, CancellationToken cancellationToken, NameThings.Asker? nameThings = null)
    {
        var shown = await EnrichPromptCoreAsync(prompt, kusto, cancellationToken, embed, send: null, now, userId, timeZone: timeZone, nameThings: nameThings).ConfigureAwait(false);
        if (JsonKinds.StringOrNull(shown["recallError"]) is { Length: > 0 } error)
            return new JsonObject { ["message"] = error };
        string packed = ShownText(shown);
        IEnumerable<maas.Data.EntityShown> Named(string key, string kind) => (JsonKinds.StringOrNull(shown[key]) ?? string.Empty).Split(" | ", StringSplitOptions.RemoveEmptyEntries)
            .Select(word => new maas.Data.EntityShown(kind, word.Split(" → ")[0], string.Empty));
        var exchange = new maas.Data.TranscriptExchange(now, string.Empty, maas.Data.PromptTrial.TranscriptId, maas.Data.PromptTrial.TranscriptId, prompt, packed, string.Empty, string.Empty, packed.Length, string.Empty, string.Empty, string.Empty)
        {
            UserId = userId,
            PromptEntities = [.. Named("nouns", "noun"), .. Named("locations", "location")],
            Timing = new maas.Data.RecordedTurnTiming(null, maas.Data.TurnTimingAnalysis.FromEnrichSteps(packed)),
        };
        return new JsonObject { [maas.Data.NodeRecall.TurnField] = maas.Data.TranscriptTurnView.Of(exchange, now, null) };
    }

    // enrich_prompt, the one enrichment: for the person the gateway names, enrich_prompt's own steps, recall and packing included, answered in a few
    // pipe-joined lines claude.ai shows, never enrich_prompt's whole record. decision-enrich-prompt-is-the-one-enrichment
    public async Task<JsonNode?> EnrichPromptAsync(JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        // The desktop asks for the whole record its prompt bubble draws; the same steps either way, only the answer's size differs.
        if (body["detail"] is JsonValue detail && detail.TryGetValue(out bool whole) && whole)
            return await EnrichAsync(body, cancellationToken).ConfigureAwait(false);
        string prompt = JsonKinds.StringOrNull(body["prompt"]) ?? string.Empty;
        string userId = JsonKinds.StringOrNull(body["userId"]) ?? string.Empty;
        var now = new DateTimeOffset(_utcNow(), TimeSpan.Zero);
        // A scheduled run's prompt is packed for it but leaves nothing behind, no cache row and no kept Packed Prompt, since it is not the person's.
        bool scheduled = maas.Data.ScheduledRun.Is(prompt);
        // Opened beside recall, so keeping it adds nothing to the wait.
        var opening = scheduled ? Task.FromResult<(PromptsKept.Entry?, string?)>((null, null)) : OpenPromptAsync(userId, prompt, cancellationToken);
        var shown = await EnrichPromptCoreAsync(prompt, QueryRowsAsync, cancellationToken, _embed, scheduled ? null : _sendRecords, now,
            userId, JsonKinds.StringOrNull(body["turnId"]) ?? string.Empty, JsonKinds.StringOrNull(body["timeZone"]) ?? string.Empty, whereWeAre: !scheduled, nameThings: _nameThings).ConfigureAwait(false);
        // What is kept is everything the chat is shown, the Packed Prompt, why each memory in it was packed, the time each step took and what
        // failed, so the Transcript page shows a turn's scores and failures as enrich_prompt's output did and draws its time bar from it.
        string kept = ShownText(shown);
        var (opened, openError) = await opening.ConfigureAwait(false);
        if (openError is not null)
            shown[PromptKeptErrorKey] = openError;
        if (!scheduled && await RecordPackedPromptAsync(_sendRecords, userId, prompt, kept, now, cancellationToken, opened, JsonKinds.StringOrNull(body["channel"])).ConfigureAwait(false) is { } recordError)
        {
            shown["packedPromptError"] = recordError;
            if (opened is not null)
                await ForgetPromptAsync(opened.TurnId).ConfigureAwait(false);
        }
        if (await WriteCallLogAsync(shown, JsonKinds.StringOrNull(body["channel"]), JsonKinds.StringOrNull(body["turnId"]), cancellationToken).ConfigureAwait(false) is { } logError)
            shown["logError"] = logError;
        return JsonValue.Create(ChatText(shown));
    }

    // Null when it is not to be kept before its answer, or is being kept already; storage that can't be reached leaves it to the answer, and says so.
    private async Task<(PromptsKept.Entry? Opened, string? Error)> OpenPromptAsync(string userId, string prompt, CancellationToken cancellationToken)
    {
        if (_promptsKept is null || userId.Trim().Length == 0 || prompt.Trim().Length == 0)
            return (null, null);
        try
        {
            return await _keepsPrompts(cancellationToken).ConfigureAwait(false) ? (await _promptsKept.OpenAsync(userId.Trim(), prompt, cancellationToken).ConfigureAwait(false), null) : (null, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return (null, ExceptionText.Of(exception));
        }
    }

    private async Task ForgetPromptAsync(string turnId)
    {
        try
        {
            await _promptsKept!.ForgetAsync(turnId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Its turn finds it never reached the hub and is kept whole, a few seconds later.
        }
    }

    public const string PromptKeptErrorKey = "promptKeptError";

    // One Logs row every enrich_prompt call, packed or failed, so a turn answered without a Packed Prompt is told from one whose packing failed.
    public static JsonObject CallLine(JsonObject shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        // A recall or chunk read that failed still answers with the instructions, so it is a WARN too, or the row reads as a clean call.
        string? failure = JsonKinds.StringOrNull(shown["failure"]?["message"]) ?? JsonKinds.StringOrNull(shown["recallError"])
            ?? JsonKinds.StringOrNull(shown[ChunksErrorKey]) ?? JsonKinds.StringOrNull(shown["packedPromptError"])
            ?? (JsonKinds.StringOrNull(shown[PromptKeptErrorKey]) is { } unkept ? $"the prompt waits for its answer to be kept: {unkept}" : null);
        bool timed = JsonKinds.TryReadInteger(shown["totalMs"], out long ms);
        // The three slowest steps, as StepsShown orders them, so Logs says where a slow answer's time went; left off a failure, whose message is its cause.
        var slowest = (JsonKinds.StringOrNull(shown["steps"]) ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(3)
            .Select(step => step.Split(" (")[0].Replace(": ", " ", StringComparison.Ordinal));
        string said = timed ? $"{maas.Data.ErrorTriage.PackedPromptRow} in {ms} ms" : maas.Data.ErrorTriage.PackedPromptRow;
        return new JsonObject
        {
            ["type"] = EnrichPrompt.LogTypeEnrich,
            ["level"] = failure is null ? EnrichPrompt.LevelInfo : EnrichPrompt.LevelWarn,
            ["message"] = failure is null ? string.Join(", ", slowest.Prepend(said)) : $"{said}: {failure}",
            ["durationMs"] = timed ? ms : 0,
        };
    }

    private async Task<string?> WriteCallLogAsync(JsonObject shown, string? channel, string? turnId, CancellationToken cancellationToken)
    {
        try
        {
            var rows = EnrichPrompt.BuildLogRecords([CallLine(shown)], channel ?? string.Empty, turnId ?? string.Empty, GenerateModelCall.UtcMoment(_utcNow()), [_newLogId()]);
            await _sendRecords(rows.Select(row => maas.Data.SendEvent.Encode(row, maas.Data.SendEvent.LogKind)).ToList(), cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ExceptionText.Of(exception);
        }
    }

    // record_packed_prompt, private, no route and no tool: what was packed for a person's prompt, sent to the records hub for PackedPrompts, since
    // send_event carries only what was typed and answered; a failed send says why and never stops the answer. One kept before its answer goes to embed_turn in the
    // same send and after it, so whoever reads the prompt knows its nouns are on their way.
    public static async Task<string?> RecordPackedPromptAsync(
        Func<IReadOnlyList<byte[]>, CancellationToken, Task>? send, string userId, string prompt, string packedPrompt, DateTimeOffset created, CancellationToken cancellationToken,
        PromptsKept.Entry? opened = null, string? channel = null)
    {
        if (send is null || userId.Trim().Length == 0 || packedPrompt.Length == 0)
            return null;
        try
        {
            var packed = maas.Data.SendEvent.Encode(new maas.Data.PackedPromptRecord(userId.Trim(), prompt.Trim(), packedPrompt, created, opened?.TurnId ?? string.Empty), maas.Data.SendEvent.PackedPromptKind);
            await send(opened is null ? [packed] : [packed, TranscribeEntryPoints.PromptRecordBytes(opened, userId.Trim(), prompt, channel, created)], cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ExceptionText.Of(exception);
        }
    }

    // What an MCP client is shown, as plain text a person reads at a glance, in sections a rule apart so what was packed cannot be mistaken for what
    // is about it: the Packed Prompt and Why Packed as PackedPromptReport writes them for Run too, the time and each step slowest first, then a bullet
    // for each thing that made it; no tables, since a chat shows them as raw pipes.
    public static string ShownText(JsonObject shown)
    {
        string enriched = JsonKinds.StringOrNull(shown["enrichedPrompt"]) ?? string.Empty;
        var sections = new List<List<string>>();
        sections.Add(JsonKinds.StringOrNull(shown["report"]) is { Length: > 0 } report
            ? new List<string> { report }
            : maas.Data.PackedTable.Holds(enriched) ? new List<string> { "Packed Prompt", maas.Data.PackedTable.AsPlainLines(enriched) }
            : new List<string> { $"{maas.Data.PackedPromptReport.SentBanner}, {enriched.Trim().Length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} characters =====", enriched.Trim(), string.Empty, maas.Data.PackedPromptReport.NotSentBanner });
        sections.Add(TimingLines(shown));
        var made = new List<string>();
        foreach (var (key, label) in ShownLines)
            if (JsonKinds.StringOrNull(shown[key]) is { Length: > 0 } text)
                made.Add($"{Bullet}{label}: {text}");
        if (JsonKinds.StringOrNull(shown["failure"]?["message"]) is { Length: > 0 } failure)
            made.Add($"{Bullet}failed: {failure}");
        sections.Add(made);
        return string.Join("\n" + SectionRule + "\n", sections.Where(section => section.Count > 0).Select(section => string.Join("\n", section).Trim('\n')));
    }

    // "Took 6171 ms" and each step, slowest first, as a bullet; the Transcript row's time bar reads these lines back.
    public static List<string> TimingLines(JsonObject shown)
    {
        var timing = new List<string>();
        if (shown["totalMs"] is not null)
            timing.Add($"Took {shown["totalMs"]} ms");
        if (JsonKinds.StringOrNull(shown["steps"]) is { Length: > 0 } steps)
            timing.AddRange(steps.Split('\n').Select(step => Bullet + step));
        return timing;
    }

    public const string Bullet = "• ";
    public const string SectionRule = maas.Data.PackedPromptReport.SectionRule;

    // What a chat is handed: the Packed Prompt alone, since every token of it is paid for and the scores, times and what was found are kept with
    // the turn for the Transcript page; only what failed follows it, so the answering model can say recall did not run.
    public static string ChatText(JsonObject shown)
    {
        string enriched = (JsonKinds.StringOrNull(shown["enrichedPrompt"]) ?? string.Empty).Trim();
        var failed = ShownLines.Where(line => line.Key.EndsWith("Error", StringComparison.Ordinal))
            .Select(line => JsonKinds.StringOrNull(shown[line.Key]) is { Length: > 0 } text ? $"{line.Label}: {text}" : null)
            .Append(JsonKinds.StringOrNull(shown["failure"]?["message"]) is { Length: > 0 } failure ? $"failed: {failure}" : null)
            .OfType<string>().ToList();
        // Every read fails at once while the database is stopped, and one plain sentence says it better than a line for each.
        if (failed.Any(maas.Diagnostics.DataExplorerStoppedFailure.Names))
            failed = [$"{NotReadLabel}: {maas.Diagnostics.DataExplorerStoppedFailure.Sentence}"];
        return failed.Count == 0 ? enriched : enriched + "\n" + SectionRule + "\n" + string.Join("\n", failed);
    }

    public const string NotReadLabel = "memory not read";

    private static readonly (string Key, string Label)[] ShownLines =
    [
        (maas.Data.PromptCorrection.CorrectedKey, maas.Data.PromptCorrection.CorrectedLabel), (maas.Data.PromptCorrection.WordsKey, maas.Data.PromptCorrection.WordsLabel),
        (maas.Data.RecallPath.Key, maas.Data.RecallPath.Label),
        ("nouns", "nouns"), (NameThings.WhyKey, "the dictionaries' words stood"), ("locations", "locations"), ("turns", "turns"), ("embedding", "vector"),
        ("recallError", "recall failed"), (WhereErrorKey, "where we are not read"), (ChunksErrorKey, "memories not read"), ("instructionError", "instructions not read"), ("nounError", "nouns not read"),
        ("locationError", "locations not read"), ("embeddingError", "vector not made"), ("cacheError", "cache"), ("packedPromptError", "packed prompt not kept"),
    ];

    public const string GetInstructionsStep = "get_instructions";
    public const string ParseNounsStep = "parse_nouns";
    public const string ParseLocationsStep = "parse_locations";
    public const string CheckCacheStep = "check_cache";
    public const string EmbedTextStep = "embed_text";
    public const string AppendCacheStep = "append_cache";

    // No step waits on another, so enrich_prompt takes as long as the slowest; within the vector's own line check_cache, embed_text and
    // append_cache run in turn, the last two only for a prompt the cache does not hold; the desktop's 1.3 s enrichment is the time to match.
    public static async Task<JsonObject> EnrichPromptCoreAsync(
        string prompt, EnrichPrompt.QueryRows kusto, CancellationToken cancellationToken,
        EmbedTexts? embed = null, Func<IReadOnlyList<byte[]>, CancellationToken, Task>? send = null, DateTimeOffset? now = null,
        string userId = "", string turnId = "", string timeZone = "", bool whereWeAre = false, NameThings.Asker? nameThings = null)
    {
        // Read beside recall, so it adds no wait; a scheduled run and a trial ask for none, since neither is the person answering eve.
        var where = whereWeAre && userId.Trim().Length > 0 ? ReadWhereWeAreAsync(kusto, userId.Trim(), turnId, timeZone, cancellationToken) : null;
        // A named person is recalled for; with no one named there is no memory to read, so the prompt goes with the instructions alone.
        string? recallError = null;
        if (userId.Trim().Length > 0 && embed is not null && !string.IsNullOrWhiteSpace(prompt))
        {
            var (recalled, error) = await RecallShownAsync(prompt, kusto, cancellationToken, embed, send, userId.Trim(), turnId, timeZone, where, nameThings).ConfigureAwait(false);
            if (recalled is not null)
                return recalled;
            recallError = error;
        }
        // The reads below would each wait out the same stop and find nothing.
        if (maas.Diagnostics.DataExplorerStoppedFailure.Names(recallError))
        {
            var unread = PackedWithInstructions(prompt, [], null);
            unread["recallError"] = recallError;
            return unread;
        }

        var call = System.Diagnostics.Stopwatch.StartNew();
        var instructionsRead = Timed(call, () => EnrichPrompt.GetInstructionsAsync(kusto, userId, cancellationToken));
        var nounsRead = Timed(call, () => EnrichPrompt.ParseNounsAsync(kusto, prompt, cancellationToken));
        var placesRead = Timed(call, () => EnrichPrompt.ParseLocationsAsync(kusto, prompt, cancellationToken));
        var vectorRead = embed is null || string.IsNullOrWhiteSpace(prompt)
            ? null
            : Task.Run(() => PromptVectorAsync(call, prompt, kusto, embed, send, now ?? DateTimeOffset.UtcNow, cancellationToken));
        var ((instructions, instructionError), instructionsStep) = await instructionsRead.ConfigureAwait(false);
        var ((nouns, nounError), nounsStep) = await nounsRead.ConfigureAwait(false);
        var ((places, placeError), placesStep) = await placesRead.ConfigureAwait(false);
        var vector = vectorRead is null ? null : await vectorRead.ConfigureAwait(false);

        var packed = PackedWithInstructions(prompt, instructions, instructionError);
        if (where is not null)
        {
            var note = await where.ConfigureAwait(false);
            packed["enrichedPrompt"] = Opened(note.Text, JsonKinds.StringOrNull(packed["enrichedPrompt"]) ?? string.Empty);
            if (note.Error is not null)
                packed[WhereErrorKey] = note.Error;
        }
        packed["nouns"] = string.Join(" | ", nouns);
        if (nounError is not null)
            packed["nounError"] = nounError;
        packed["locations"] = string.Join(" | ", places.Select(LocationShown));
        if (placeError is not null)
            packed["locationError"] = placeError;
        var steps = new List<(string Name, JsonObject Step)> { (GetInstructionsStep, instructionsStep), (ParseNounsStep, nounsStep), (ParseLocationsStep, placesStep) };
        if (vector is not null)
        {
            packed["embedding"] = vector.Vector.Count > 0 ? $"{maas.Data.TextCache.Shown(vector.Vector)} ({vector.Source})" : string.Empty;
            if (vector.EmbedError is not null)
                packed["embeddingError"] = vector.EmbedError;
            if (vector.CacheError is not null)
                packed["cacheError"] = vector.CacheError;
            steps.AddRange(vector.Steps);
        }
        if (recallError is not null)
            packed["recallError"] = recallError;
        packed["steps"] = StepsShown(steps.Select(step => (step.Name, ReadMs(step.Step["startMs"]), ReadMs(step.Step["endMs"]))));
        packed["totalMs"] = call.ElapsedMilliseconds;
        return packed;
    }

    // enrich_prompt's whole run for the person, shown as enrich_prompt's lines; a recall that fails returns its reason instead, so the caller packs the
    // instructions alone and Claude still answers, the failure said in recallError.
    private static async Task<(JsonObject? Shown, string? Error)> RecallShownAsync(
        string prompt, EnrichPrompt.QueryRows kusto, CancellationToken cancellationToken, EmbedTexts embed,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task>? send, string userId, string turnId, string timeZone,
        Task<WhereRead>? where, NameThings.Asker? nameThings)
    {
        var result = await EnrichPrompt.EnrichResultAsync(prompt, null, kusto, turnId, timeZone, cancellationToken, userId, null, null, embed, send, nameThings: nameThings).ConfigureAwait(false);
        if (result["ok"] is not JsonValue ok || !ok.TryGetValue(out bool succeeded) || !succeeded)
            return (null, JsonKinds.StringOrNull(result["failure"]?["message"]) ?? "recall failed");
        if (where is null)
            return (RecallShown(result, timeZone), null);
        var note = await where.ConfigureAwait(false);
        result["enrichedPrompt"] = Opened(note.Text, JsonKinds.StringOrNull(result["enrichedPrompt"]) ?? string.Empty);
        (result["steps"] as JsonArray)?.Add((JsonNode)new JsonObject { ["name"] = maas.Data.WhereWeAre.Step, ["startMs"] = 0, ["ms"] = note.Ms });
        var shown = RecallShown(result, timeZone);
        if (note.Error is not null)
            shown[WhereErrorKey] = note.Error;
        return (shown, null);
    }

    public const string WhereErrorKey = "whereError";

    // The note helps an answer and is never worth holding one up for.
    public static readonly TimeSpan WhereLimit = TimeSpan.FromSeconds(3);

    public sealed record WhereRead(string Text, string? Error, long Ms);

    private static string Opened(string note, string packedPrompt) => note.Length == 0 ? packedPrompt : note + "\n\n" + packedPrompt;

    // read_where_we_are, private, no route and no tool: the last question eve asked the person and what waits on them, read from the rows already kept; a
    // read that fails leaves its line out and says why, and never costs the answer.
    private static async Task<WhereRead> ReadWhereWeAreAsync(EnrichPrompt.QueryRows kusto, string userId, string turnId, string timeZone, CancellationToken cancellationToken)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        async Task<(IReadOnlyList<JsonObject> Rows, string? Error)> Read(string query)
        {
            try
            {
                return (await kusto(query, cancellationToken).WaitAsync(WhereLimit, cancellationToken).ConfigureAwait(false), null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                return ([], ExceptionText.Of(exception));
            }
        }

        var asked = Read(maas.Data.WhereWeAre.AskedQuery(userId, turnId));
        var waiting = Read(maas.Data.WhereWeAre.WaitingQuery(userId));
        var (questions, askedError) = await asked.ConfigureAwait(false);
        var (items, waitingError) = await waiting.ConfigureAwait(false);
        string? question = questions.Count == 0 ? null : maas.Data.WhereWeAre.QuestionOf(JsonKinds.StringOrNull(questions[0]["Question"]));
        string text = maas.Data.WhereWeAre.Text(question, question is null ? string.Empty : EnrichPrompt.FormatRecalledDatetime(JsonKinds.PythonText(questions[0]["AskedAt"]), timeZone),
            maas.Data.WhereWeAre.WaitingIn(items.Select(item => JsonKinds.PythonText(item["WaitingTitle"])).ToList(),
                items.Count > 0 && JsonKinds.TryReadInteger(items[0]["WaitingCount"], out long all) ? all : items.Count));
        return new WhereRead(text, askedError ?? waitingError, clock.ElapsedMilliseconds);
    }

    // What claude.ai is shown of a recall: the Packed Prompt, then one line each for the words, the turns packed, the prompt's vector and each step's
    // start and end, since it draws every field of an object as its own row.
    public static JsonObject RecallShown(JsonObject result, string timeZone = "")
    {
        string enriched = JsonKinds.StringOrNull(result["enrichedPrompt"]) ?? string.Empty;
        var steps = (result["steps"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Where(step => step["ms"] is not null && step["startMs"] is not null)
            .Select(step => (Name: JsonKinds.StringOrNull(step["name"]) ?? string.Empty, Start: JsonKinds.TryReadInteger(step["startMs"], out long start) ? start : 0,
                End: (JsonKinds.TryReadInteger(step["startMs"], out long begun) ? begun : 0) + (JsonKinds.TryReadInteger(step["ms"], out long ms) ? ms : 0), Detail: step))
            .OrderBy(step => step.Start).ToList();
        var embedStep = steps.FirstOrDefault(step => step.Name == EnrichPrompt.StepEmbed).Detail;
        var vector = (result["promptEmbedding"] as JsonArray ?? new JsonArray()).Select(value => value is JsonValue number && number.TryGetValue(out double read) ? read : 0d).ToArray();
        var places = (result["lookup"]?["places"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Select(place => (Name: JsonKinds.StringOrNull(place["name"]) ?? string.Empty, Location: JsonKinds.StringOrNull(place["location"]) ?? string.Empty))
            .Where(place => place.Name.Length > 0).ToList();
        var placeNames = places.Select(place => place.Name).ToHashSet(StringComparer.Ordinal);
        var shown = new JsonObject
        {
            ["ok"] = true,
            ["enrichedPrompt"] = enriched,
            ["nouns"] = string.Join(" | ", (result["lookup"]?["terms"] as JsonArray ?? new JsonArray()).Select(term => JsonKinds.StringOrNull(term) ?? string.Empty)
                .Where(term => term.Length > 0 && !placeNames.Contains(term))),
            ["locations"] = string.Join(" | ", places.Select(LocationShown)),
            ["turns"] = ChunksPacked(result),
            ["report"] = maas.Data.PackedPromptReport.Of(enriched, result.ToJsonString()).Text(),
            ["embedding"] = vector.Length > 0 ? $"{maas.Data.TextCache.Shown(vector)} ({JsonKinds.StringOrNull(embedStep?["source"]) ?? "embedded"})" : string.Empty,
            ["steps"] = StepsShown(steps.Select(step => (step.Name, step.Start, step.End))),
            ["totalMs"] = JsonKinds.Copy(result["totalMs"]),
        };
        if (JsonKinds.StringOrNull(embedStep?["cacheError"]) is { Length: > 0 } cacheError)
            shown["cacheError"] = cacheError;
        // The prompt the parse read, kept with the turn so Prompt-Response shows it.
        if (steps.FirstOrDefault(step => step.Name == EnrichPrompt.StepParse).Detail is { } parseStep && JsonKinds.StringOrNull(parseStep["corrected"]) is { } corrected)
        {
            var fixes = (parseStep["fixes"] as JsonObject ?? new JsonObject()).Select(fix => new KeyValuePair<string, string>(fix.Key, JsonKinds.StringOrNull(fix.Value) ?? string.Empty));
            var (correctedLine, wordsLine) = maas.Data.PromptCorrection.Lines(corrected, fixes, JsonKinds.StringOrNull(parseStep["correctError"]));
            shown[maas.Data.PromptCorrection.CorrectedKey] = correctedLine;
            shown[maas.Data.PromptCorrection.WordsKey] = wordsLine;
        }
        if (JsonKinds.StringOrNull(steps.FirstOrDefault(step => step.Name == EnrichPrompt.StepNameThings).Detail?[NameThings.WhyKey]) is { Length: > 0 } unnamed)
            shown[NameThings.WhyKey] = unnamed;
        // A chunk read that failed packs no memories, so the reason is shown rather than read as nothing matching.
        if (steps.FirstOrDefault(step => step.Name == EnrichPrompt.StepEnrich).Detail is { } packStep && JsonKinds.StringOrNull(packStep["chunksError"]) is { Length: > 0 } chunksError)
            shown[ChunksErrorKey] = chunksError;
        // Which nodes the prompt's words matched and which chunks those led to, kept with the turn for its Matched and Pulled rows.
        if (JsonKinds.StringOrNull(steps.FirstOrDefault(step => step.Name == EnrichPrompt.StepEnrich).Detail?[maas.Data.RecallPath.Key]) is { Length: > 0 } recallPath)
            shown[maas.Data.RecallPath.Key] = recallPath;
        return shown;
    }

    public const string ChunksErrorKey = "chunksError";

    // What was packed, in one line.
    private static string ChunksPacked(JsonObject result)
    {
        int chunks = result["packedChunks"] is JsonArray packed ? packed.Count : 0;
        return $"{chunks} {(chunks == 1 ? "chunk" : "chunks")}";
    }

    // The prompt's vector and where it came from, "cached" or "embedded"; a cache that could not be read or written is said in CacheError and
    // never stops the turn, and a prompt embed_text could not embed has no vector and says why in EmbedError.
    public sealed record PromptVector(IReadOnlyList<double> Vector, string Source, string? EmbedError, string? CacheError, IReadOnlyList<(string Name, JsonObject Step)> Steps);

    public static async Task<PromptVector> PromptVectorAsync(
        System.Diagnostics.Stopwatch call, string prompt, EnrichPrompt.QueryRows kusto, EmbedTexts embed,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task>? send, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var steps = new List<(string Name, JsonObject Step)>();
        long started = call.ElapsedMilliseconds;
        var (cached, cacheError) = await EnrichPrompt.CheckCacheAsync(kusto, [prompt], cancellationToken).ConfigureAwait(false);
        steps.Add((CheckCacheStep, StepSpan(started, call)));
        if (cached.TryGetValue(prompt, out var hit))
            return new PromptVector(hit, "cached", null, cacheError, steps);

        started = call.ElapsedMilliseconds;
        TextEmbedding? embedded;
        try
        {
            var vectors = await embed([prompt], cancellationToken).ConfigureAwait(false);
            embedded = vectors.Count > 0 ? vectors[0] : null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            steps.Add((EmbedTextStep, StepSpan(started, call)));
            return new PromptVector([], string.Empty, ExceptionText.Of(exception), cacheError, steps);
        }
        steps.Add((EmbedTextStep, StepSpan(started, call)));
        if (embedded?.Vector is not { Count: > 0 } vector)
            return new PromptVector([], string.Empty, embedded?.Refusal is { Length: > 0 } refusal ? refusal : "embed_text returned no vector for the prompt.", cacheError, steps);

        if (send is not null)
        {
            started = call.ElapsedMilliseconds;
            // Sent even when check_cache could not read, so a cache that failed to answer is still filled.
            string? appendError = await EnrichPrompt.AppendCacheAsync(send, [(prompt, vector)], now, cancellationToken).ConfigureAwait(false);
            cacheError = cacheError is null ? appendError : appendError is null ? cacheError : cacheError + "; " + appendError;
            steps.Add((AppendCacheStep, StepSpan(started, call)));
        }
        return new PromptVector(vector, "embedded", null, cacheError, steps);
    }

    private static JsonObject StepSpan(long started, System.Diagnostics.Stopwatch call) => new() { ["startMs"] = started, ["endMs"] = call.ElapsedMilliseconds };

    // A line per step, slowest first, its time leading so where the time went reads at a glance; its start and end after it, so steps that overlap are seen to.
    public static string StepsShown(IEnumerable<(string Name, long Start, long End)> steps)
        => string.Join("\n", steps.OrderByDescending(step => step.End - step.Start).ThenBy(step => step.Start)
            .Select(step => $"{step.Name}: {step.End - step.Start} ms ({step.Start}–{step.End})"));

    private static long ReadMs(JsonNode? value) => JsonKinds.TryReadInteger(value, out long ms) ? ms : 0;


    // A place said as GeoNames calls it is named once; one said otherwise names what it is, as "european → europe".
    public static string LocationShown((string Name, string Location) place)
        => place.Location.Length == 0 || place.Location == place.Name ? place.Name : $"{place.Name} → {place.Location}";

    // A step's start and end in milliseconds from the start of the call, so two steps that overlap are seen to.
    private static async Task<(T Result, JsonObject Step)> Timed<T>(System.Diagnostics.Stopwatch call, Func<Task<T>> step)
    {
        long started = call.ElapsedMilliseconds;
        var result = await Task.Run(step).ConfigureAwait(false);
        return (result, new JsonObject { ["startMs"] = started, ["endMs"] = call.ElapsedMilliseconds });
    }

    // What enrich_prompt hands back: whether it ran, the Packed Prompt, and how many instructions went in or why none did.
    public static JsonObject PackedWithInstructions(string prompt, IReadOnlyList<string> instructions, string? error)
    {
        var packed = new JsonObject
        {
            ["ok"] = prompt.Trim().Length > 0,
            ["enrichedPrompt"] = EnrichPrompt.WithInstructions(prompt, instructions),
        };
        if (error is not null)
            packed["instructionError"] = error;
        if (prompt.Trim().Length == 0)
            packed["failure"] = new JsonObject { ["step"] = "prompt", ["message"] = maas.Data.ErrorTriage.NothingToPack };
        return packed;
    }

    // A run's own settings, sent only by a trial whose evaluation names them; anything absent or unreadable is Enrich Settings'.
    public static maas.Data.RecallOverrides? ReadRecallOverrides(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        double? similarity = body["recallSimilarity"] is JsonValue bar && bar.TryGetValue(out double read) ? read : null;
        int? packed = body["recallPackedTurns"] is JsonValue cap && cap.TryGetValue(out int count) ? count : null;
        var overrides = new maas.Data.RecallOverrides(similarity, packed);
        return overrides.IsEmpty ? null : overrides;
    }

    // One v2 query; a refusal is a recall failure carrying the cluster's own words, which the embed and similarity steps relabel as theirs.
    public async Task<IReadOnlyList<JsonObject>> QueryRowsAsync(string query, CancellationToken cancellationToken)
    {
        var reply = await _kusto.QueryV2Async(query, KustoTimeout, cancellationToken).ConfigureAwait(false);

        if (!reply.IsSuccess)
            throw new EnrichFailure(
                EnrichPrompt.StepQuery,
                $"Azure Data Explorer answered {reply.Status}.",
                JsonKinds.Truncate(PythonJsonText.Dumps(reply.Body), 600));

        if (reply.Unfinished is { } unfinished)
            throw new EnrichFailure(EnrichPrompt.StepQuery, "Data Explorer did not finish the query.", unfinished);

        return KustoTable.ReadObjects(reply.Text);
    }

    // Analyze's time lines, whether the client sent them as a JSON string or as a list; anything unreadable is none.
    public static IReadOnlyList<JsonObject?> ReadFindings(JsonNode? findings)
    {
        JsonNode? rows = findings;

        if (JsonKinds.StringOrNull(findings) is { } text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return [];
            try
            {
                rows = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                return [];
            }
        }

        return rows is JsonArray list ? list.OfType<JsonObject>().Select(row => (JsonObject?)row.DeepClone().AsObject()).ToList() : [];
    }

    // Each step's INFO line stays out of Logs, but one INFO line a call keeps the time, as transcribe's does, so a voice call's waits can be read back.
    public async Task<JsonObject> WriteLogsAsync(JsonObject result, string? channel, string? turnId, CancellationToken cancellationToken)
    {
        var lines = EnrichPrompt.WrittenOnly(EnrichPrompt.ToLogLines(result));
        if (EnrichPrompt.TimingLine(result) is JsonObject timing)
            lines.Add(timing);
        if (lines.Count == 0)
            return new JsonObject { ["written"] = false, ["rows"] = 0, ["error"] = NothingToLog };

        try
        {
            var rows = EnrichPrompt.BuildLogRecords(
                lines,
                channel ?? string.Empty,
                turnId ?? string.Empty,
                GenerateModelCall.UtcMoment(_utcNow()),
                lines.Select(_ => _newLogId()).ToList());

            await _sendRecords(rows.Select(row => maas.Data.SendEvent.Encode(row, maas.Data.SendEvent.LogKind)).ToList(), cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["written"] = true, ["rows"] = lines.Count };
        }
        catch (Exception exception)
        {
            return new JsonObject { ["written"] = false, ["rows"] = 0, ["error"] = ExceptionText.Of(exception) };
        }
    }

    // The managed identity's Data Explorer token claims, which name the identity Enrich queries as; never the token itself.
    public async Task<JsonObject> DiagnoseAsync(CancellationToken cancellationToken)
    {
        var report = new JsonObject
        {
            ["kustoQueryUri"] = _kusto.QueryUri,
            ["kustoDatabase"] = _kusto.Database,
        };

        try
        {
            string token = await _kusto.GetTokenAsync(cancellationToken).ConfigureAwait(false);
            report["kustoTokenClaims"] = NonRetryingKustoClient.ReadTokenClaims(token);
        }
        catch (Exception exception)
        {
            report["kustoTokenClaims"] = ExceptionText.Of(exception);
        }

        return report;
    }

    public static JsonObject Fingerprint() => EnrichPrompt.Fingerprint();
}
