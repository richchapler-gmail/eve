using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;
using maas.Providers;

namespace maas.Functions;

// run_turn: one whole turn in the function app, in the desktop's order with the desktop's stage code: Analyze, Enrich, Submit with its TurnConfigurations row, Transcribe.
// The memory type picks which of the desktop's prompts answers: eve-documentation/DECISIONS.md#decision-run-turn-is-the-shared-turn
public sealed class TurnEntryPoints
{
    public const string FunctionName = FunctionAppRoutes.RunTurnFunction;

    // What run_turn writes as TranscribedBy, so a row says which component recorded it.
    public const string TranscribedBy = "eve-functions";

    public const string Provider = "run_turn";

    private readonly Func<string, DateTimeOffset, string, CancellationToken, Task<PromptAnalysis>> _analyze;
    private readonly EnrichClient _enrich;
    private readonly GenerateClient _process;
    private readonly TranscribeClient _transcribe;
    private readonly RecallTranscriptTurns.RecallTurns _recall;
    private readonly TurnRunner.WriteConfiguration _writeConfiguration;
    private readonly Func<CancellationToken, Task<CostRateTable>> _readRates;
    private readonly string _baselineModel;
    private readonly string _appVersion;
    private readonly Func<long> _clock;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly EnrichPrompt.QueryRows _queryRows;

    public TurnEntryPoints(
        Func<string, DateTimeOffset, string, CancellationToken, Task<PromptAnalysis>> analyze,
        EnrichClient enrich,
        GenerateClient process,
        TranscribeClient transcribe,
        RecallTranscriptTurns.RecallTurns recall,
        TurnRunner.WriteConfiguration writeConfiguration,
        Func<CancellationToken, Task<CostRateTable>> readRates,
        string? baselineModel,
        string? appVersion = null,
        Func<long>? clock = null,
        Func<DateTimeOffset>? utcNow = null,
        EnrichPrompt.QueryRows? queryRows = null)
    {
        _analyze = analyze ?? throw new ArgumentNullException(nameof(analyze));
        _enrich = enrich ?? throw new ArgumentNullException(nameof(enrich));
        _process = process ?? throw new ArgumentNullException(nameof(process));
        _transcribe = transcribe ?? throw new ArgumentNullException(nameof(transcribe));
        _recall = recall ?? throw new ArgumentNullException(nameof(recall));
        _writeConfiguration = writeConfiguration ?? throw new ArgumentNullException(nameof(writeConfiguration));
        _readRates = readRates ?? throw new ArgumentNullException(nameof(readRates));
        _baselineModel = baselineModel?.Trim() ?? string.Empty;
        _appVersion = appVersion ?? string.Empty;
        var started = System.Diagnostics.Stopwatch.StartNew();
        _clock = clock ?? (() => started.ElapsedMilliseconds);
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _queryRows = queryRows ?? ((_, _) => Task.FromResult<IReadOnlyList<JsonObject>>([]));
    }

    // The stages call the same entry points their routes do, in this process, through InvokeInProcess.
    public static TurnEntryPoints Create(
        FunctionSettings settings,
        TokenCredential credential,
        NonRetryingKustoClient kusto,
        EnrichEntryPoints enrich,
        GenerateEntryPoints process,
        TranscribeEntryPoints transcribe,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task> sendRecords,
        string functionBuild)
    {
        ArgumentNullException.ThrowIfNull(sendRecords);
        ArgumentNullException.ThrowIfNull(settings);

        var handler = new InvokeInProcess(new Dictionary<string, Func<JsonObject, CancellationToken, Task<JsonObject>>>
        {
            [InvokeInProcess.Key(EnrichClient.FunctionName)] = enrich.EnrichAsync,
            [InvokeInProcess.Key(GenerateClient.FunctionName)] = (body, token) => process.GenerateAsync(GenerateArguments.FromWire(body), token),
            [InvokeInProcess.Key(TranscribeClient.SendFunctionName)] = (body, token) => transcribe.SendTurnAsync(body, null, null, embedEntities: true, token),
        });

        // The in-process route checks no caller, because the caller of run_turn was checked at its own route.
        static Task<string> NoToken(CancellationToken _) => Task.FromResult("in-process");

        string QueryUri() => FunctionSettings.Required(settings.KustoQueryUri, FunctionSettings.KustoQueryUriSetting);
        string Database() => FunctionSettings.Required(settings.KustoDatabase, FunctionSettings.KustoDatabaseSetting);

        var analyzeStore = new Lazy<AnalyzeStore>(() => new AnalyzeStore(QueryUri(), Database(), credential));
        var transcriptStore = new Lazy<TranscriptStore>(() => new TranscriptStore(QueryUri(), Database(), EveTables.Transcripts, credential));

        return new TurnEntryPoints(
            (prompt, saidAt, timeZone, token) => analyzeStore.Value.ReadAsync(prompt, saidAt, timeZone, token),
            EnrichClient.Create(EnrichClient.BuildFunctionAppInvokeUri(InvokeInProcess.Host), NoToken, handler),
            new GenerateClient(GenerateClient.BuildFunctionAppInvokeUri(InvokeInProcess.Host), NoToken, handler),
            TranscribeClient.Create(TranscribeClient.BuildFunctionAppInvokeUri(InvokeInProcess.Host, TranscribeClient.SendFunctionName), NoToken, handler),
            (cues, conversationId, userId, maxResults, token) => transcriptStore.Value.RecallTurnsAsync(cues, conversationId, userId, maxResults, token),
            (row, token) => sendRecords([SendEvent.Encode(row, SendEvent.TurnConfigurationKind)], token),
            async token =>
            {
                var reply = await kusto.QueryV2Async(CostQuery.BuildRates(EveTables.Rates), GenerateEntryPoints.LedgerTimeout, token).ConfigureAwait(false);
                if (!reply.IsSuccess)
                    throw new InvalidOperationException($"Azure Data Explorer answered {reply.Status} to the Rates read: {JsonKinds.Truncate(reply.Text, 300)}");
                return CostRateTable.ParseRates(reply.Finished().Text);
            },
            settings.BaselineModel,
            functionBuild,
            queryRows: enrich.QueryRowsAsync);
    }

    // Records a turn no model answered, such as a benchmark history turn, through the same Transcribe path a turn's own record takes.
    public Task<TranscribeOutcome> RecordAsync(TurnRecord record, CancellationToken cancellationToken)
        => TranscribeClient.RecordBestEffortAsync(_transcribe, record, null, cancellationToken);

    public async Task<JsonObject> RunTurnAsync(TurnArguments arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        arguments.Validate();

        string model = arguments.Model.Length > 0
            ? arguments.Model
            : _baselineModel.Length > 0
                ? _baselineModel
                : throw new ArgumentException("No model was sent and the function app has no baseline model; the caller resolves the family to an exact id.");

        // The turn's own clock from zero: the entry points outlive every turn, so their clock alone counts from when the function app started.
        long turnStarted = _clock();
        var timings = new TurnTimings(() => _clock() - turnStarted);
        var stages = new JsonObject();
        var errors = new JsonArray();
        var submittedAt = _utcNow();
        var saidAt = arguments.AsOf ?? submittedAt;

        // ---- Analyze: pure KQL before Enrich, as the desktop runs it; an empty reading leaves nothing to add.
        long analyzeStart = timings.Now;
        PromptAnalysis analysis;
        string analyzeOutcome;
        try
        {
            analysis = await _analyze(arguments.Prompt, saidAt, arguments.TimeZone, cancellationToken).ConfigureAwait(false);
            analyzeOutcome = analysis.HasSummary ? "read" : "nothing found";
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            analysis = PromptAnalysis.Empty;
            analyzeOutcome = "failed";
            errors.Add($"{StageNames.Analyze}: {ExceptionText.Of(exception)}");
        }
        timings.End(TurnTimings.Analyze, analyzeStart);
        stages["analyze"] = Stage(analyzeOutcome, timings, TurnTimings.Analyze, new JsonObject { ["summary"] = analysis.Summary });

        // ---- Enrich: once, before any arm; memory type none answers without it.
        EnrichmentOutcome enrichment;
        if (arguments.MemoryType == TurnMemoryTypes.None)
        {
            enrichment = EnrichmentOutcome.None($"memory type {arguments.MemoryType} answers without enrichment");
            stages["enrich"] = new JsonObject { ["outcome"] = "skipped", ["reason"] = enrichment.Error };
        }
        else
        {
            long enrichStart = timings.Now;
            enrichment = await EnrichClient.EnrichBestEffortAsync(
                // Logged, so a trial whose Enrich failed says why in Logs, not only in its step's stages.
                _enrich, arguments.Prompt, arguments.Channel, arguments.TimeZone, arguments.TurnId, AnswerInvoke.FailureLog, analysis, cancellationToken, arguments.UserId,
                arguments.Recall.IsEmpty ? null : arguments.Recall, arguments.Speakers).ConfigureAwait(false);
            timings.End(TurnTimings.Enrich, enrichStart);
            timings.AddEnrichSteps(enrichStart, enrichment.Enrichment);

            if (enrichment.Enrichment is null)
                errors.Add($"{StageNames.Enrich}: {enrichment.Error}");

            stages["enrich"] = Stage(enrichment.Enrichment is null ? "failed" : "enriched", timings, TurnTimings.Enrich, new JsonObject
            {
                ["error"] = enrichment.Error,
                ["failedStep"] = enrichment.FailedStep,
                ["packedTurns"] = enrichment.Enrichment?.PackedTurnCount ?? 0,
                ["packedTurnCap"] = enrichment.Enrichment?.PackedTurnCap,
                ["cutTurns"] = enrichment.Enrichment?.CutTurns.Count ?? 0,
                ["terms"] = new JsonArray((enrichment.Enrichment?.Terms ?? []).Select(term => (JsonNode?)JsonValue.Create(term)).ToArray()),
                ["recall"] = enrichment.Enrichment?.RecallRecord()
            });
        }

        // ---- The instructions every arm carries, so a comparison is memory against no memory and nothing else.
        // Enrich packs them itself; an arm without Enrich's prompt is given them here, by the same get_instructions enrich_prompt calls. eve-documentation/DECISIONS.md#decision-instructions-are-packed-into-every-prompt
        async Task<string> WithInstructionsAsync(string prompt)
        {
            var (instructions, error) = await EnrichPrompt.GetInstructionsAsync(_queryRows, arguments.UserId, cancellationToken).ConfigureAwait(false);
            if (error is not null)
            {
                stages["instructions"] = new JsonObject { ["outcome"] = "failed", ["error"] = error };
                errors.Add($"Instructions: {error}");
                return prompt;
            }
            stages["instructions"] = new JsonObject { ["outcome"] = "read", ["count"] = instructions.Count };
            return EnrichPrompt.WithInstructions(prompt, instructions);
        }

        // ---- The answering prompt: the raw arm's, the transcript arm's or Enrich's, by memory type.
        string answeringPrompt;
        string caller;
        string memory;
        RecallEvidence recallEvidence;

        if (arguments.MemoryType == TurnMemoryTypes.Transcript)
        {
            long recallStart = timings.Now;
            var recall = await RecallTranscriptTurns.BestEffortAsync(_recall, enrichment.Interpretation, arguments.ConversationId, arguments.UserId, null, cancellationToken).ConfigureAwait(false);
            var arm = TranscriptArmPrompt.Compose(arguments.Prompt, recall);
            timings.Add(TurnTimings.MemoryParameters, "transcript recall", recallStart, timings.Now - recallStart);

            answeringPrompt = await WithInstructionsAsync(arm.Prompt).ConfigureAwait(false);
            caller = CostCallers.Transcript;
            recallEvidence = recall.Evidence;
            memory = arm.Sources.Count == 0
                ? EnrichClient.AnsweredWithoutMemory + " Transcript recall found nothing: " + (recall.Evidence.SkippedReason ?? "no turn matched")
                : $"the answer was given with {arm.Sources.Count} recalled transcript turn(s)";

            stages["recall"] = new JsonObject
            {
                ["outcome"] = recall.Evidence.SkippedReason is null ? "recalled" : "skipped",
                ["reason"] = recall.Evidence.SkippedReason,
                ["cues"] = new JsonArray(recall.Evidence.Cues.Select(cue => (JsonNode?)JsonValue.Create(cue)).ToArray()),
                ["turns"] = arm.Sources.Count,
                ["ms"] = timings.Now - recallStart
            };
        }
        else if (arguments.MemoryType == TurnMemoryTypes.Persistent)
        {
            answeringPrompt = enrichment.Enrichment is null
                ? await WithInstructionsAsync(arguments.Prompt).ConfigureAwait(false)
                : enrichment.PromptFor(arguments.Prompt);
            caller = CostCallers.Submit;
            recallEvidence = RecallEvidenceFrom(enrichment.Enrichment);
            memory = enrichment.Enrichment is null ? EnrichClient.WithoutMemoryNote(enrichment.Error) : EnrichClient.AnsweredWithMemory;
        }
        else
        {
            answeringPrompt = await WithInstructionsAsync(arguments.Prompt).ConfigureAwait(false);
            caller = CostCallers.Raw;
            recallEvidence = RecallEvidence.Skipped([], "memory type none");
            memory = EnrichClient.AnsweredWithoutMemory + " The memory type was none.";
        }

        // A turn asked as of a date is told the date, the way LongMemEval's reader prompt is, whichever memory answers it.
        if (arguments.AsOf is { } asOf)
        {
            answeringPrompt = LongMemEvalHistory.CurrentDateLine(asOf) + "\n\n" + answeringPrompt;
            stages["asOf"] = new JsonObject { ["date"] = LongMemEvalHistory.FormatDate(asOf) };
        }

        // ---- Submit, with the turn's one TurnConfigurations row.
        long submitStart = timings.Now;
        var outcome = await TurnRunner.RunBestEffortAsync(
            _process,
            arguments.Prompt,
            answeringPrompt,
            model,
            arguments.Channel,
            arguments.TurnId,
            log: null,
            writeConfiguration: _writeConfiguration,
            baselineModel: _baselineModel,
            caller: caller,
            thread: arguments.Thread,
            threadMode: arguments.ThreadMode,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        timings.End(TurnTimings.Submit, submitStart);
        timings.AnswerReached();

        var completion = outcome.Completion;
        string response = completion?.Response
            ?? (string.IsNullOrWhiteSpace(outcome.Error) ? "That turn could not be answered." : "That turn could not be answered: " + outcome.Error);

        if (completion is null)
            errors.Add($"{StageNames.Submit}: {outcome.Error}");

        stages["submit"] = Stage(completion is null ? "failed" : "answered", timings, TurnTimings.Submit, new JsonObject
        {
            ["caller"] = caller,
            ["attempts"] = outcome.Attempts,
            ["stopReason"] = completion?.StopReason,
            ["failedStep"] = outcome.FailedStep,
            ["error"] = outcome.Error
        });
        stages["configuration"] = new JsonObject { ["outcome"] = outcome.ConfigurationOutcome };

        // ---- Pricing, from the Rates table the Costs tab reads, at the time the turn was asked.
        long pricingStart = timings.Now;
        var (costUsd, costReason) = await PriceAsync(completion, arguments.Channel, submittedAt, cancellationToken).ConfigureAwait(false);
        timings.End(TurnTimings.Pricing, pricingStart);
        stages["pricing"] = new JsonObject { ["outcome"] = costUsd is null ? "unpriced" : "priced", ["reason"] = costReason };

        // ---- Transcribe: the record every channel sends, said by whoever the caller names.
        var record = new TurnRecord
        {
            Timestamp = saidAt.ToString("O", CultureInfo.InvariantCulture),
            ConversationId = arguments.ConversationId,
            ExchangeId = Guid.NewGuid().ToString("N"),
            TurnId = arguments.TurnId,
            PreviousTurnId = arguments.PreviousTurnId,
            Channel = arguments.Channel,
            Source = arguments.Source,
            TranscribedBy = TranscribedBy,
            UserId = arguments.UserId,
            UserDisplayName = arguments.UserDisplayName,
            AppVersion = _appVersion,
            Prompt = arguments.Prompt,
            PromptEmbedding = enrichment.Enrichment?.PromptEmbedding,
            PackedPrompt = completion?.Submit.Prompt ?? answeringPrompt,
            Response = response,
            Model = completion?.Model ?? model,
            Provider = Provider,
            InterpretedBy = enrichment.Source,
            Memory = memory,
            Analyze = analysis.Summary,
            Interpretation = enrichment.Interpretation is null ? null : JsonSerializer.SerializeToNode(enrichment.Interpretation),
            Recall = JsonSerializer.SerializeToNode(recallEvidence),
            ArmMs = completion?.TotalMs ?? 0,
            StopReason = completion?.StopReason ?? string.Empty,
            ConfigRow = outcome.ConfigurationOutcome ?? string.Empty,
            Delivery = new TurnDelivery(completion is not null, response.Length, "no voice: a run_turn caller reads the answer", 0, 0, "returned to the caller of run_turn"),
            Timings = timings.ToJson(),
            Test = arguments.Test,
            Thread = arguments.ThreadMode,
            ThreadTurns = GenerateModelCall.UsableTurns(arguments.Thread).Count
        };

        long transcribeStart = timings.Now;
        var transcribed = TranscribeOutcome.SkipUnanswered(completion is not null)
            ?? (arguments.Remember
                ? await TranscribeClient.RecordBestEffortAsync(_transcribe, record, null, cancellationToken).ConfigureAwait(false)
                : TranscribeOutcome.Skipped("a personal evaluation's question is asked of memory, not added to it"));
        long transcribeMs = timings.Now - transcribeStart;

        if (!transcribed.Recorded && !transcribed.IsSkipped)
            errors.Add($"Transcribe: {transcribed.Error}");

        stages["transcribe"] = new JsonObject
        {
            ["outcome"] = transcribed.IsSkipped ? "skipped" : transcribed.Recorded ? "recorded" : "failed",
            ["error"] = transcribed.Recorded ? null : transcribed.Error,
            ["bytes"] = transcribed.Bytes,
            ["attempts"] = transcribed.Attempts,
            ["responseEmbedding"] = transcribed.ResponseEmbedding,
            ["ms"] = transcribeMs
        };

        var tokens = completion?.Tokens ?? CompletionTokens.Empty;

        return new JsonObject
        {
            ["ok"] = completion is not null,
            ["turnId"] = arguments.TurnId,
            ["conversationId"] = arguments.ConversationId,
            ["sessionId"] = arguments.SessionId,
            ["channel"] = arguments.Channel,
            ["memoryType"] = arguments.MemoryType,
            ["prompt"] = arguments.Prompt,
            ["packedPrompt"] = record.PackedPrompt,
            ["response"] = completion?.Response ?? string.Empty,
            ["modelRequested"] = model,
            ["model"] = completion?.Model ?? string.Empty,
            ["tokens"] = new JsonObject
            {
                ["input"] = tokens.Input,
                ["cacheWrite"] = tokens.CacheWrite,
                ["cacheRead"] = tokens.CacheRead,
                ["output"] = tokens.Output
            },
            ["costUsd"] = costUsd is decimal usd ? JsonValue.Create(usd) : null,
            ["costReason"] = costReason,
            ["instructionSha256"] = GenerateModelCall.InstructionSha256,
            ["stages"] = stages,
            ["timings"] = timings.ToJson(),
            ["errors"] = errors
        };
    }

    // Each call priced at the rate in force when the turn was asked; one unpriced call leaves the turn unpriced rather than understated.
    private async Task<(decimal? Usd, string Reason)> PriceAsync(Completion? completion, string channel, DateTimeOffset when, CancellationToken cancellationToken)
    {
        if (completion is null)
            return (null, "the turn was not answered, so there is nothing priced here; fnGenerate wrote any Costs row itself");

        CostRateTable rates;
        try
        {
            rates = await _readRates(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return (null, "the Rates table could not be read: " + ExceptionText.Of(exception));
        }

        var ledger = new CostLedger(rates);
        decimal total = 0m;

        foreach (var call in completion.Submit.Calls)
        {
            string callModel = string.IsNullOrWhiteSpace(call.Model) ? completion.Model : call.Model;
            var priced = ledger.Price(new CostEntry(when, call.Step, channel, callModel, call.Tokens.Input, call.Tokens.CacheWrite, call.Tokens.CacheRead, call.Tokens.Output));

            if (priced.Cost is not decimal cost)
                return (null, $"no rate for '{callModel}' in force at {when:yyyy-MM-dd HH:mm}");

            total += cost;
        }

        return (total, string.Empty);
    }

    private static RecallEvidence RecallEvidenceFrom(Enrichment? enrichment)
        => enrichment is null
            ? RecallEvidence.Skipped([], "Enrich returned no result")
            : new RecallEvidence(
                enrichment.Terms,
                enrichment.LookupQuery,
                enrichment.MatchedTurns.Count,
                enrichment.MatchedTurns.Select(turn => new RecallSource(string.Empty, turn.TurnId, "Exchange", turn.Score)).ToArray());

    private static JsonObject Stage(string outcome, TurnTimings timings, string stage, JsonObject detail)
    {
        var span = timings.Spans.LastOrDefault(candidate => candidate.Stage == stage && candidate.Step.Length == 0);
        detail["outcome"] = outcome;
        detail["startMs"] = span?.StartMs;
        detail["ms"] = span?.Ms;
        return detail;
    }
}

// What run_turn is asked to run; the model is the exact id, resolved from the family by the caller.
public sealed record TurnArguments(
    string Prompt,
    string Channel,
    string ConversationId,
    string SessionId,
    string TurnId,
    string Model,
    string MemoryType,
    string TimeZone,
    string UserId,
    string UserDisplayName,
    TrialOrigin? Test)
{
    // What the turn came from, as TurnRecord.Source: a trial's turns name the computer that started the trial.
    public string Source { get; init; } = string.Empty;

    // The earlier turns the caller holds for this thread, each prompt as it was sent; empty is an Unthreaded turn.
    // The caller holds them because Transcripts is not written fast enough to read back: eve-documentation/DECISIONS.md#decision-the-caller-holds-the-thread
    public IReadOnlyList<ConversationTurn> Thread { get; init; } = Array.Empty<ConversationTurn>();

    // Said by the caller rather than read off the thread, because a Threaded thread's first turn has no earlier turns; a caller that says nothing is Unthreaded.
    public string ThreadMode { get; init; } = ThreadModes.Unthreaded;

    // The moment the turn is asked as, in place of the clock: a benchmark question's date. The turn is read, dated and recorded
    // at it and the model is told it; pricing stays at the real time. eve-documentation/DECISIONS.md#decision-longmemeval-is-played-as-its-studies-play-it
    public DateTimeOffset? AsOf { get; init; }

    // A trial's own recall settings from its evaluation; empty is Enrich Settings' saved ones, as chat always uses.
    public maas.Data.RecallOverrides Recall { get; init; } = new();

    // A benchmark's speakers, so the packed prompt names who said each side; none for chat and for a benchmark that names nobody.
    public maas.Data.SpeakerNames? Speakers { get; init; }

    // The turn before this one in its conversation, as its caller knows it; empty for the first turn and for a caller that does not say.
    public string PreviousTurnId { get; init; } = string.Empty;

    // False for a personal evaluation's question, asked of a person's own memory: remembered, it would become a memory of being tested.
    public bool Remember { get; init; } = true;

    public static TurnArguments FromWire(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);

        string Text(string name) => JsonKinds.StringOrNull(body[name])?.Trim() ?? string.Empty;

        TrialOrigin? test = null;
        if (body["test"] is JsonObject origin)
            test = origin.Deserialize<TrialOrigin>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        string threadMode = Text("threadMode").Length == 0 ? ThreadModes.Unthreaded : ThreadModes.Normalize(Text("threadMode"));

        return new TurnArguments(
            JsonKinds.StringOrNull(body["prompt"]) ?? string.Empty,
            Text("channel"),
            Text("conversationId"),
            Text("sessionId"),
            Text("turnId"),
            Text("model"),
            TurnMemoryTypes.Normalize(Text("memoryType")),
            Text("timeZone"),
            Text("userId"),
            Text("userDisplayName"),
            test)
        {
            Source = Text("source"),
            PreviousTurnId = Text("previousTurnId"),
            ThreadMode = threadMode,
            Thread = ThreadModes.IsThreaded(threadMode) ? GenerateArguments.ThreadFromWire(body["thread"]) : Array.Empty<ConversationTurn>()
        };
    }

    // A turn nobody can cite, or one with nothing said, is refused before any stage trials.
    public void Validate()
    {
        var missing = new[] { ("prompt", Prompt), ("channel", Channel), ("conversationId", ConversationId), ("turnId", TurnId) }
            .Where(field => string.IsNullOrWhiteSpace(field.Item2))
            .Select(field => field.Item1)
            .ToArray();

        if (missing.Length > 0)
            throw new ArgumentException("run_turn needs " + string.Join(", ", missing) + ".");

        if (!TurnMemoryTypes.All.Contains(MemoryType))
            throw new ArgumentException($"run_turn's memoryType is \"{MemoryType}\", which is not one of {string.Join(", ", TurnMemoryTypes.All)}.");
    }
}

// The comparison arms a turn can answer as, in EvaluationWords' spelling.
public static class TurnMemoryTypes
{
    public const string None = "none";
    public const string Transcript = "transcript";
    public const string Persistent = "persistent";

    public static IReadOnlyList<string> All { get; } = [None, Transcript, Persistent];

    // An empty memory type is the full system, as a desktop turn is.
    public static string Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? Persistent : value.Trim().ToLowerInvariant();
}
