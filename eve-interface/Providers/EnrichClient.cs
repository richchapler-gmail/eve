using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Diagnostics;

using static maas.Providers.JsonFields;

namespace maas.Providers;

// A client only: no instruction, model name, KQL or model-bound sentence, all in eve-functions/Functions/EnrichPrompt.cs: eve-documentation/DECISIONS.md#decision-retrieval-belongs-to-enrich-not-to-any-client.
// Free of WinUI and the Azure SDK so eve-tests can link it and drive the real code through a stub handler.
public sealed class EnrichClient
{
    // The one enrichment, every channel's: Eve MCP's tool of the name, and the desktop on the same route asking for the whole record.
    // eve-documentation/DECISIONS.md#decision-enrich-prompt-is-the-one-enrichment
    public const string FunctionName = "enrich_prompt";
    public const string FingerprintFunctionName = "fnEnrich_Fingerprint";
    // enrich_prompt with a status line each second while it runs, then its whole record; the desktop's, since a tool call cannot stream.
    public const string StreamFunctionName = "enrich_prompt_stream";
    public const string DiagnoseFunctionName = "fnEnrich_Diagnose";

    // Written to Payload.InterpretedBy: the Enrich function enriched the prompt, or nothing did.
    // `fabric-udf` is a corpus value already written into every recorded exchange, so it keeps that spelling.
    public const string SourceEnrich = "fabric-udf";
    public const string SourceNone = "none";

    public const string AnsweredWithoutMemory = "The answer was given without memory.";
    public const string AnsweredWithMemory = "the answer was given with what Enrich retrieved";

    // The reason follows the sentence, because a stage that fails without saying why goes unnoticed.
    public static string WithoutMemoryNote(string? error)
    {
        string reason = string.IsNullOrWhiteSpace(error) ? "enrichment was unavailable" : error!.Trim();
        return AnsweredWithoutMemory + " Enrich did not complete: " + reason;
    }

    // Enrich performs two Data Explorer reads and is best effort, so it should not hold a turn as long as answer generation.
    // Revisit the ceiling after the recall path has enough live timings.
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(90);

    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<string>> _tokenProvider;
    private readonly AppLog? _log;

    public EnrichClient(
        string invokeUri,
        Func<CancellationToken, Task<string>> tokenProvider,
        HttpMessageHandler? handler = null,
        AppLog? log = null,
        TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(invokeUri))
            throw new ArgumentException("An invoke URI is required.", nameof(invokeUri));

        InvokeUri = invokeUri;
        _tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
        _log = log;
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = timeout ?? DefaultTimeout;
    }

    // The composition in one place, so no caller ends up holding a differently-configured client for the same stage.
    public static EnrichClient Create(
        string invokeUri,
        Func<CancellationToken, Task<string>> tokenProvider,
        HttpMessageHandler? handler = null,
        AppLog? log = null,
        TimeSpan? timeout = null)
        => new(invokeUri, tokenProvider, handler, log, timeout ?? DefaultTimeout);

    // The function app's route for this function, which every caller invokes.
    public static string BuildFunctionAppInvokeUri(string host, string functionName = FunctionName)
        => FunctionAppRoutes.FunctionUri(host, functionName);

    public string InvokeUri { get; }

    // The turn's entry point and the only place an Enrich failure is swallowed: enrichment is best effort, so the arms carry on with the typed prompt.
    // A cancelled turn is not an Enrich failure and is rethrown, and the client is nullable so "not configured" and "did not answer" share a path.
    public static async Task<EnrichmentOutcome> EnrichBestEffortAsync(
        EnrichClient? client,
        string prompt,
        string channel,
        string timeZone,
        string turnId = "",
        AppLog? log = null,
        PromptAnalysis? analysis = null,
        CancellationToken cancellationToken = default,
        string userId = "",
        RecallOverrides? recall = null,
        SpeakerNames? speakers = null,
        Action<EnrichStatus>? onStatus = null)
    {
        if (client == null)
        {
            log?.Error("Prompt enrichment unavailable: the Enrich client is not configured");
            return EnrichmentOutcome.None("the Enrich client is not configured");
        }

        var timer = Stopwatch.StartNew();
        // Opened here rather than at each log call, because the failure paths log too.
        // A turn only stamped on success vanishes from the whole-turn query exactly when somebody needs it.
        using var scope = AppLog.Turn(channel, turnId);

        try
        {
            var enrichment = await client.EnrichAsync(prompt, channel, turnId, analysis, cancellationToken, timeZone, userId, recall, speakers, onStatus).ConfigureAwait(false);
            timer.Stop();

            // The same steps the chat shows, in the same order, with the same numbers.
            log?.Info($"Prompt enriched through Enrich in {timer.ElapsedMilliseconds}ms", LogTypes.Enrich);
            foreach (var (type, line) in enrichment.ToTypedLogLines())
                log?.Info(line, type);

            return new EnrichmentOutcome(enrichment, SourceEnrich, null, null, null, timer.Elapsed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (EnrichException ex)
        {
            timer.Stop();
            log?.Error(
                $"Enrichment failed at step '{ex.FailedStep ?? "unknown"}' after {timer.ElapsedMilliseconds}ms: {ex.Message}",
                LogTypes.Enrich);
            return EnrichmentOutcome.None(ex.Message, timer.Elapsed, ex.FailedStep);
        }
        catch (Exception ex)
        {
            timer.Stop();
            // The whole chain, because a failed handshake names its cause one or two levels down and
            // "see inner exception" on a turn is a reason the reader cannot reach.
            string chain = FailureChain.Describe(ex);
            log?.Error($"Enrichment failed after {timer.ElapsedMilliseconds}ms: {chain}", LogTypes.Enrich);
            return EnrichmentOutcome.None(chain, timer.Elapsed);
        }
    }

    // Every caller sends the prompt, speaker timezone, turn ID, Analyze findings and the user whose memory is recalled to the same Enrich function.
    public async Task<Enrichment> EnrichAsync(
        string prompt,
        string channel,
        string turnId = "",
        PromptAnalysis? analysis = null,
        CancellationToken cancellationToken = default,
        string timeZone = "",
        string userId = "",
        RecallOverrides? recall = null,
        SpeakerNames? speakers = null,
        Action<EnrichStatus>? onStatus = null)
    {
        var timer = Stopwatch.StartNew();

        string token = await _tokenProvider(cancellationToken).ConfigureAwait(false);

        string requestBody = JsonSerializer.Serialize(new EnrichInvokeRequest(
            prompt ?? string.Empty, channel ?? string.Empty, turnId ?? string.Empty,
            SearchFindingsJson(analysis), timeZone ?? string.Empty, userId ?? string.Empty,
            recall?.Similarity, recall?.PackedTurns, recall?.EveWeight, recall?.TurnsBefore, speakers));

        string? streamed = onStatus is null ? null : await StreamAsync(requestBody, token, onStatus, cancellationToken).ConfigureAwait(false);
        string body;
        if (streamed is not null)
            body = streamed;
        else
        {
            using var request = FunctionAppRoutes.InvokeRequest(InvokeUri, requestBody, token);

            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new EnrichException(
                    $"Function app {FunctionName} invoke failed: {(int)response.StatusCode} {response.ReasonPhrase}: {Truncate(FunctionAppRoutes.FailureText(response, body, token))} (url={InvokeUri})");
        }

        if (string.IsNullOrWhiteSpace(body))
            throw new EnrichException($"Function app {FunctionName} invoke returned an empty body. url={InvokeUri}");

        using var document = ParseOrThrow(body);
        var root = document.RootElement;

        // The platform's status says whether the function ran and `ok` in the output says whether every step completed.
        // A refused Data Explorer query still arrives as Succeeded.
        string? status = GetString(root, "status");
        if (!string.Equals(status, "Succeeded", StringComparison.OrdinalIgnoreCase))
            throw new EnrichException(
                $"Function app {FunctionName} reported status '{status ?? "(none)"}'. errors={Describe(root, "errors")}; url={InvokeUri}");

        if (!root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Object)
            throw new EnrichException($"Function app enrich returned no output object. response={Truncate(body)}");

        timer.Stop();

        if (!GetBool(output, "ok"))
        {
            var failure = output.TryGetProperty("failure", out var element) && element.ValueKind == JsonValueKind.Object
                ? element
                : default;

            // The cluster's own words ride in detail; a 400 with no reason is a failure nobody can act on.
            string message = GetString(failure, "message") ?? "Enrich did not complete its steps.";
            if (GetString(failure, "detail") is { Length: > 0 } detail)
                message += " " + detail;
            throw new EnrichException(message, GetString(failure, "step"));
        }

        return Read(output, timer.Elapsed);
    }

    // enrich_prompt_stream's answer, each status line handed on as it arrives; null when the function app has no stream yet, so enrich_prompt answers.
    private async Task<string?> StreamAsync(string requestBody, string token, Action<EnrichStatus> onStatus, CancellationToken cancellationToken)
    {
        string uri = FunctionAppRoutes.FunctionUri(new Uri(InvokeUri).Host, StreamFunctionName);
        using var request = FunctionAppRoutes.InvokeRequest(uri, requestBody, token);

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        if (!response.IsSuccessStatusCode)
        {
            string failed = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new EnrichException(
                $"Function app {StreamFunctionName} invoke failed: {(int)response.StatusCode} {response.ReasonPhrase}: {Truncate(FunctionAppRoutes.FailureText(response, failed, token))} (url={uri})");
        }

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new System.IO.StreamReader(stream, Encoding.UTF8);
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var read = GenerateStreamLine.Read(line);
            if (read.Done is { } done)
                return done;
            if (read.Text is { Length: > 0 } text && EnrichStatus.Read(text) is { } status)
                onStatus(status);
        }
        throw new EnrichException($"Function app {StreamFunctionName} ended before its last line. url={uri}");
    }

    // The output object field by field, with nothing recomputed from it.
    // A client that rebuilt the packed prompt or timings would be a second opinion about what the stage did.
    private static Enrichment Read(JsonElement output, TimeSpan roundTrip)
    {
        var lookup = output.TryGetProperty("lookup", out var element) && element.ValueKind == JsonValueKind.Object
            ? element
            : default;

        return new Enrichment(
            GetString(output, "prompt") ?? string.Empty,
            output.TryGetProperty("parts", out var parts) ? PromptInterpretation.FromParts(parts) : PromptInterpretation.Empty,
            ReadArray(lookup, "terms", term => term.GetString() ?? string.Empty),
            GetString(lookup, "query") ?? string.Empty,
            GetString(output, "enrichedPrompt") ?? string.Empty,
            ReadArray(output, "steps", ReadStep),
            roundTrip)
        {
            MatchedTurns = ReadArray(output, "turns", ReadMatchedTurn),
            NounCandidates = ReadArray(output, "nounCandidates", ReadNounCandidate),
            NounEmbeddings = ReadArray(output, "nounEmbeddings", ReadNounEmbedding),
            EveWeight = ReadOptionalDouble(output, "eveWeight"),
            TurnsBefore = ReadOptionalDouble(output, "turnsBefore") is double before ? (int)before : null,
            RecallMethod = ReadOptionalText(output, "recallMethod"),
            FunctionMilliseconds = output.TryGetProperty("totalMs", out var total) && total.ValueKind == JsonValueKind.Number ? total.GetInt64() : null,
            InstructionsStartMilliseconds = ReadOptionalDouble(output, "instructionsStartMs") is double instructionsStart ? (int)instructionsStart : null,
            InstructionsMilliseconds = ReadOptionalDouble(output, "instructionsMs") is double instructionsMs ? (int)instructionsMs : null,
            SimilarTurns = ReadArray(output, "similarTurns", ReadSimilarTurn),
            SimilarCandidates = ReadArray(output, "similarCandidates", ReadSimilarTurn),
            SimilarityThreshold = output.TryGetProperty("similarityThreshold", out var threshold) && threshold.ValueKind == JsonValueKind.Number
                ? threshold.GetDouble()
                : null,
            PackedTurns = ReadArray(output, "packedTurns", ReadPackedTurn),
            PackedChunks = ReadChunks(output),
            CutTurns = ReadArray(output, "cutTurns", ReadPackedTurn),
            PackedTurnCap = output.TryGetProperty("packedTurnCap", out var cap) && cap.ValueKind == JsonValueKind.Number
                ? cap.GetInt32()
                : null,
            PromptEmbedding = output.TryGetProperty("promptEmbedding", out var embedding) && embedding.ValueKind == JsonValueKind.Array
                ? JsonNode.Parse(embedding.GetRawText())
                : null
        };
    }

    // A RecallRecord as a trial stored it, read with the same readers as a live answer; the turns' text is not in it.
    public static Enrichment ReadRecallRecord(JsonElement record, string prompt = "", string packedPrompt = "")
        => new(prompt, PromptInterpretation.Empty, [], string.Empty, packedPrompt, [], TimeSpan.Zero)
        {
            NounCandidates = ReadArray(record, "nounCandidates", ReadNounCandidate),
            EveWeight = ReadOptionalDouble(record, "eveWeight"),
            TurnsBefore = ReadOptionalDouble(record, "turnsBefore") is double before ? (int)before : null,
            RecallMethod = ReadOptionalText(record, "recallMethod"),
            SimilarTurns = ReadArray(record, "similarTurns", ReadSimilarTurn),
            SimilarCandidates = ReadArray(record, "similarCandidates", ReadSimilarTurn),
            SimilarityThreshold = ReadOptionalDouble(record, "similarityThreshold"),
            PackedTurns = ReadArray(record, "packedTurns", ReadPackedTurn),
            PackedChunks = ReadChunks(record),
            CutTurns = ReadArray(record, "cutTurns", ReadPackedTurn),
            PackedTurnCap = record.ValueKind == JsonValueKind.Object && record.TryGetProperty("packedTurnCap", out var cap) && cap.ValueKind == JsonValueKind.Number ? cap.GetInt32() : null,
        };

    private static IReadOnlyList<maas.Data.RecalledChunk> ReadChunks(JsonElement owner)
        => owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty("packedChunks", out var chunks) && chunks.ValueKind == JsonValueKind.Array
            ? maas.Data.ChunkRecall.Read(JsonNode.Parse(chunks.GetRawText()))
            : [];

    private static MatchedTurn ReadMatchedTurn(JsonElement turn)
        => new(
            GetString(turn, "dateTime") ?? GetString(turn, "timestamp") ?? string.Empty,
            GetString(turn, "turnId") ?? string.Empty,
            (int)GetLong(turn, "score"),
            ReadArray(turn, "sharedNouns", noun => noun.GetString() ?? string.Empty),
            GetString(turn, "prompt") ?? string.Empty,
            GetString(turn, "response") ?? string.Empty);

    private static NounCandidate ReadNounCandidate(JsonElement turn)
        => new(
            GetString(turn, "dateTime") ?? GetString(turn, "timestamp") ?? string.Empty,
            GetString(turn, "turnId") ?? string.Empty,
            (int)GetLong(turn, "score"),
            ReadOptionalDouble(turn, "weightedScore") ?? GetLong(turn, "score"),
            ReadArray(turn, "nounWeights", noun => new NounWeight(
                GetString(noun, "noun") ?? string.Empty,
                GetString(noun, "author") ?? string.Empty,
                ReadOptionalDouble(noun, "weight") ?? 1.0)),
            GetBool(turn, "recalled"),
            GetString(turn, "prompt") ?? string.Empty,
            GetString(turn, "response") ?? string.Empty);

    private static PackedTurn ReadPackedTurn(JsonElement turn)
        => new(
            GetString(turn, "dateTime") ?? GetString(turn, "timestamp") ?? string.Empty,
            GetString(turn, "turnId") ?? string.Empty,
            GetString(turn, "packScore") ?? string.Empty,
            GetString(turn, "packReason") ?? string.Empty,
            GetString(turn, "prompt") ?? string.Empty,
            GetString(turn, "response") ?? string.Empty)
        {
            Terms = ReadArray(turn, "terms", term => new maas.Data.TermScore(
                GetString(term, "word") ?? string.Empty, ReadOptionalDouble(term, "similarity") ?? 0, GetString(term, "match") ?? string.Empty)
            {
                Share = ReadOptionalDouble(term, "share"),
                Matched = GetString(term, "matched") ?? string.Empty,
                Lane = GetString(term, "lane") ?? string.Empty,
                Weight = ReadOptionalDouble(term, "weight"),
            }),
            WordSum = ReadOptionalDouble(turn, "wordSum"),
            PromptSummary = GetString(turn, "promptSummary") ?? string.Empty,
            ResponseSummary = GetString(turn, "responseSummary") ?? string.Empty,
            Hits = ReadOptionalDouble(turn, "hits") is double hits ? (int)hits : null,
            SentenceSimilarity = ReadOptionalDouble(turn, "sentenceSimilarity"),
            Coverage = ReadOptionalDouble(turn, "coverage"),
        };

    private static SimilarTurn ReadSimilarTurn(JsonElement turn)
        => new(
            GetString(turn, "dateTime") ?? GetString(turn, "timestamp") ?? string.Empty,
            GetString(turn, "turnId") ?? string.Empty,
            GetDoubleOrZero(turn, "similarity"),
            ReadOptionalDouble(turn, "promptSimilarity"),
            ReadOptionalDouble(turn, "responseSimilarity"),
            GetBool(turn, "packed"),
            GetString(turn, "prompt") ?? string.Empty,
            GetString(turn, "response") ?? string.Empty)
        { Noun = GetString(turn, "noun") ?? string.Empty };

    private static NounEmbedding ReadNounEmbedding(JsonElement noun)
        => new(
            GetString(noun, "noun") ?? string.Empty,
            noun.ValueKind == JsonValueKind.Object && noun.TryGetProperty("embedding", out var vector) && vector.ValueKind == JsonValueKind.Array
                ? JsonNode.Parse(vector.GetRawText()) : null,
            GetString(noun, "embeddingError") ?? string.Empty);

    private static string? ReadOptionalText(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? ReadOptionalDouble(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object
           && root.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    // Retain the stable step record shape; recall and packing leave route, model and token fields empty.
    private static EnrichStep ReadStep(JsonElement step)
        => new(
            (int)GetLong(step, "step"),
            GetString(step, "name") ?? string.Empty,
            step.TryGetProperty("ms", out var ms) && ms.ValueKind == JsonValueKind.Number ? ms.GetInt32() : null,
            ReadArray(step, "terms", term => term.GetString() ?? string.Empty))
        {
            Query = GetString(step, "query") ?? GetString(step, "call") ?? string.Empty,
            StartMilliseconds = step.TryGetProperty("startMs", out var startMs) && startMs.ValueKind == JsonValueKind.Number ? startMs.GetInt32() : null
        };

    private static IReadOnlyList<T> ReadArray<T>(JsonElement root, string name, Func<JsonElement, T> read)
        => root.ValueKind == JsonValueKind.Object
           && root.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Select(read).ToArray()
            : [];

    private static JsonDocument ParseOrThrow(string body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new EnrichException($"Function app enrich returned a body that is not JSON: {Truncate(body)}", ex);
        }
    }

    private static string Describe(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) ? Truncate(value.GetRawText()) : "(none)";

    private static string Truncate(string value)
        => string.IsNullOrEmpty(value) || value.Length <= 600 ? value : value[..600] + "...";

    // Analyze findings as JSON because the invoke route types every parameter as a scalar. The function reads
    // only `when, said` and `when, happens`, for the prompt insertions.
    private static string SearchFindingsJson(PromptAnalysis? analysis)
    {
        var findings = analysis?.SearchFindings;
        if (findings == null || findings.Count == 0)
            return string.Empty;

        // Rows that did not run cross too, with their reason in `unread`, so a lost row is never sent as an absent one.
        return JsonSerializer.Serialize(findings.Select(finding => new EnrichFinding(
            finding.Question ?? string.Empty,
            finding.Finding ?? string.Empty,
            finding.Score,
            finding.Rank,
            finding.DidNotRun ? finding.Why : null)));
    }

    private sealed record EnrichFinding(
        string question,
        string finding,
        double score,
        int rank,
        string? unread);

    // A run's recall settings are left out when absent, so chat's request is the six fields it always was.
    private sealed record EnrichInvokeRequest(
        string prompt,
        string channel,
        string turnId,
        string findings,
        string timeZone,
        string userId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? recallSimilarity,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? recallPackedTurns,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? recallEveWeight,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? recallTurnsBefore,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SpeakerNames? speakers = null,
        // The whole record, every step and turn weighed, which the prompt bubble draws; a tool call leaves it out and gets the few lines Claude reads.
        bool detail = true);
}

// What Enrich returned, including the recalled turns and exact packed prompt.
public sealed record MatchedTurn(
    string DateTime,
    string TurnId,
    int Score,
    IReadOnlyList<string> SharedNouns,
    string Prompt,
    string Response);

// One noun a past turn shares with the prompt, who said it there, and what it counts.
public sealed record NounWeight(string Noun, string Author, double Weight);

// A past turn that shares the prompt's nouns, ranked by WeightedScore; Recalled for the first EnrichPrompt.MaxRecalledTurns of them.
public sealed record NounCandidate(
    string DateTime,
    string TurnId,
    int Score,
    double WeightedScore,
    IReadOnlyList<NounWeight> NounWeights,
    bool Recalled,
    string Prompt,
    string Response);

// A past turn ranked by how close its prompt or response vector is to this prompt's; Packed when it reached the threshold.
public sealed record SimilarTurn(
    string DateTime,
    string TurnId,
    double Similarity,
    double? PromptSimilarity,
    double? ResponseSimilarity,
    bool Packed,
    string Prompt,
    string Response)
{
    // The prompt's noun this turn is closest to, which scored it; empty on a turn recorded before recall was by each noun.
    public string Noun { get; init; } = string.Empty;
}

// One of the prompt's nouns as parse_nouns kept it and the vector embed_text gave it, or why embed_text gave none.
public sealed record NounEmbedding(string Noun, JsonNode? Embedding, string EmbeddingError);

// A recalled turn as Enrich packed or cut it: the score that ranked it and, in plain words, the match that score measures.
public sealed record PackedTurn(
    string DateTime,
    string TurnId,
    string Score,
    string Reason,
    string Prompt,
    string Response)
{
    // How RankTurns ranked the turn: each prompt word's best score, how many cleared the bar, and its best sentence score; empty from an older fnPack.
    public IReadOnlyList<maas.Data.TermScore> Terms { get; init; } = [];
    public int? Hits { get; init; }
    public double? SentenceSimilarity { get; init; }
    public double? Coverage { get; init; }
    public double? WordSum { get; init; }

    // Each speaker's facts as embed_turn's model boiled them down; empty on a turn built before summaries.
    public string PromptSummary { get; init; } = string.Empty;
    public string ResponseSummary { get; init; } = string.Empty;

    // What a collapsed card shows: the first line of what was said, so five packed turns take five lines.
    public string FirstLine
    {
        get
        {
            string said = Prompt.Trim().Length > 0 ? Prompt : Response;
            string first = said.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) ?? string.Empty;
            return (Prompt.Trim().Length > 0 ? "You said: " : "eve said: ") + first;
        }
    }

    // Everything the card opens to: when, which turn, both sides in full, and why Enrich chose it.
    public string Body => string.Join("\n",
        new[] { $"{DateTime} · {TurnId}", $"You said: {Prompt}", $"eve said: {Response}", $"Why: {Reason}" }
            .Where(line => line.Trim().Length > 0));
}

public sealed record Enrichment(
    string Prompt,
    PromptInterpretation Parts,
    IReadOnlyList<string> Terms,
    string LookupQuery,
    string EnrichedPrompt,
    IReadOnlyList<EnrichStep> Steps,
    TimeSpan RoundTrip)
{
    public IReadOnlyList<MatchedTurn> MatchedTurns { get; init; } = [];

    // Every noun-matched turn Enrich ranked, up to ten, the recalled ones first; and the Eve weight it ranked with.
    public IReadOnlyList<NounCandidate> NounCandidates { get; init; } = [];

    public double? EveWeight { get; init; }

    // How many turns before each packed turn RankTurns packed with it, null from an Enrich that did not yet say.
    public int? TurnsBefore { get; init; }

    // Each of the prompt's nouns parse_nouns kept and embed_text embedded, with its vector, in the order Enrich returned them.
    public IReadOnlyList<NounEmbedding> NounEmbeddings { get; init; } = [];

    // The top candidates by vector similarity, packed or not, and the threshold that decided which.
    public IReadOnlyList<SimilarTurn> SimilarTurns { get; init; } = [];

    // The 25 turns closest in meaning, the first five of them SimilarTurns, so a noun-matched turn's two similarities can be shown.
    public IReadOnlyList<SimilarTurn> SimilarCandidates { get; init; } = [];

    public double? SimilarityThreshold { get; init; }

    // vector, keyword or both, as Enrich recorded it before 1.2026.1123.1244, when recall became by each noun's vector alone; absent since.
    public string? RecallMethod { get; init; }

    // How long Enrich ran inside the function app, by its own clock; RoundTrip less this is sign-in, transport and the log write.
    public long? FunctionMilliseconds { get; init; }

    // When Enrich began reading the instructions and how long it took, on Enrich's clock; it runs beside RankTurns and has no step of its own.
    public int? InstructionsStartMilliseconds { get; init; }
    public int? InstructionsMilliseconds { get; init; }

    // The turns Enrich packed, in its order, the ones the cap cut, and the cap; an Enrich from before the cap returns none of them.
    public IReadOnlyList<PackedTurn> PackedTurns { get; init; } = [];
    // The chunks packed in place of turns, as enrich_prompt sent them, so a trial's stored record names them.
    public IReadOnlyList<maas.Data.RecalledChunk> PackedChunks { get; init; } = [];

    public IReadOnlyList<PackedTurn> CutTurns { get; init; } = [];

    public int? PackedTurnCap { get; init; }

    // What was packed: Enrich's own list when it returned one, otherwise counted as its merge did before the cap.
    public int PackedTurnCount => PackedTurnCap is not null ? PackedTurns.Count : MatchedTurns.Count + SimilarTurns
        .Where(turn => turn.Packed)
        .Select(turn => turn.TurnId)
        .Distinct(StringComparer.Ordinal)
        .Count(turnId => MatchedTurns.All(matched => !string.Equals(matched.TurnId, turnId, StringComparison.Ordinal)));

    // The prompt's vector, computed by embed_text before recall; null when Enrich returned none.
    public JsonNode? PromptEmbedding { get; init; }

    public bool Changed => !string.Equals(Prompt, EnrichedPrompt, StringComparison.Ordinal);

    // How recall ranked for this turn, without the turns' text, under the names Enrich returns them by, so a trial's question step keeps it in
    // Stages and EnrichClient.ReadRecallRecord reads it back for the Enrichment page's comparison with a live run.
    public JsonObject RecallRecord()
    {
        static JsonArray Each<T>(IEnumerable<T> items, Func<T, JsonObject> write) => new(items.Select(item => (JsonNode?)write(item)).ToArray());
        static JsonObject Packed(PackedTurn turn) => new() { ["turnId"] = turn.TurnId, ["dateTime"] = turn.DateTime, ["packScore"] = turn.Score, ["packReason"] = turn.Reason,
            ["hits"] = turn.Hits, ["sentenceSimilarity"] = turn.SentenceSimilarity, ["coverage"] = turn.Coverage, ["wordSum"] = turn.WordSum,
            ["terms"] = Each(turn.Terms, term => new JsonObject { ["word"] = term.Word, ["similarity"] = term.Similarity, ["match"] = term.Match, ["matched"] = term.Matched, ["share"] = term.Share, ["weight"] = term.Weight }) };

        return new JsonObject
        {
            ["eveWeight"] = EveWeight,
            ["turnsBefore"] = TurnsBefore,
            ["recallMethod"] = RecallMethod,
            ["similarityThreshold"] = SimilarityThreshold,
            ["packedTurnCap"] = PackedTurnCap,
            ["nounCandidates"] = Each(NounCandidates, turn => new JsonObject
            {
                ["turnId"] = turn.TurnId,
                ["dateTime"] = turn.DateTime,
                ["score"] = turn.Score,
                ["weightedScore"] = turn.WeightedScore,
                ["recalled"] = turn.Recalled,
                ["nounWeights"] = Each(turn.NounWeights, noun => new JsonObject { ["noun"] = noun.Noun, ["author"] = noun.Author, ["weight"] = noun.Weight }),
            }),
            ["similarCandidates"] = Each(SimilarCandidates, turn => new JsonObject
            {
                ["turnId"] = turn.TurnId,
                ["dateTime"] = turn.DateTime,
                ["similarity"] = turn.Similarity,
                ["promptSimilarity"] = turn.PromptSimilarity,
                ["responseSimilarity"] = turn.ResponseSimilarity,
                ["packed"] = turn.Packed,
            }),
            ["similarTurns"] = Each(SimilarTurns, turn => new JsonObject
            {
                ["turnId"] = turn.TurnId,
                ["dateTime"] = turn.DateTime,
                ["similarity"] = turn.Similarity,
                ["promptSimilarity"] = turn.PromptSimilarity,
                ["responseSimilarity"] = turn.ResponseSimilarity,
                ["packed"] = turn.Packed,
            }),
            ["packedTurns"] = Each(PackedTurns, Packed),
            ["packedChunks"] = Each(PackedChunks, maas.Data.ChunkRecall.ToJson),
            ["cutTurns"] = Each(CutTurns, Packed),
        };
    }

    public EnrichStep? Step(string name)
        => Steps.FirstOrDefault(step => string.Equals(step.Name, name, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<string> ToLogLines()
        => Steps.Select(step =>
        {
            string timing = step.Milliseconds is int ms ? $"{ms}ms" : "-";
            return $"Enrich {step.Number}. {step.Name} ({timing}): {StepDetail(step)}";
        }).ToArray();

    public IReadOnlyList<(string Type, string Line)> ToTypedLogLines()
        => ToLogLines().Select(line => (LogTypes.Enrich, line)).ToArray();

    private string StepDetail(EnrichStep step) => step.Name switch
    {
        EnrichSteps.EmbedPrompt => PromptEmbedding is JsonArray vector ? $"{vector.Count} dimensions" : "no vector",
        EnrichSteps.RecallTurns => "prompt nouns [" + string.Join(", ", step.Terms) + "]; matched turns: "
            + (MatchedTurns.Count == 0
                ? "none"
                : string.Join("; ", MatchedTurns.Select(turn =>
                    $"{turn.TurnId} score={turn.Score} shared=[{string.Join(", ", turn.SharedNouns)}]"))),
        EnrichSteps.RecallSimilarTurns => $"threshold {SimilarityThreshold?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unread"}; candidates: "
            + (SimilarTurns.Count == 0
                ? "none"
                : string.Join("; ", SimilarTurns.Select(turn =>
                    $"{turn.TurnId} similarity={turn.Similarity.ToString(System.Globalization.CultureInfo.InvariantCulture)}{(turn.Packed ? " packed" : string.Empty)}"))),
        EnrichSteps.PackPrompt => (PackedTurnCap is int cap ? $"packed {PackedTurns.Count} of a cap of {cap}, {CutTurns.Count} cut; " : string.Empty) + "packed prompt:\n" + EnrichedPrompt,
        _ => string.Empty
    };
}

public static class EnrichSteps
{
    public const string EmbedPrompt = "embed prompt";
    public const string RecallTurns = "parse and embed words";
    public const string RecallSimilarTurns = "rank turns";
    public const string PackPrompt = "pack prompt";
    public const string ParsePrompt = "parse prompt";
    public const string EmbedWords = "embed words";
    public const string FindLocations = "find locations";
    public const string QueryTranscripts = "query transcripts";
    public const string ReadTurns = "read turns";
    public const string ReadSettings = "read settings";
    public const string ReadInstructions = "read instructions";
}

public sealed record EnrichStep(
    int Number,
    string Name,
    int? Milliseconds,
    IReadOnlyList<string> Terms)
{
    // The KQL the step ran, as Enrich sent it, so the bubble can show it whole.
    public string Query { get; init; } = string.Empty;

    // When the step began, from the start of Enrich; steps that ran together share a stretch of time.
    public int? StartMilliseconds { get; init; }
}

// What the turn got and whether Enrich produced it, because a bare nullable Enrichment cannot tell "Enrich enriched this" from "nothing did".
// FailedStep names which Enrich step stopped, when the function got far enough to say.
public sealed record EnrichmentOutcome(
    Enrichment? Enrichment,
    string Source,
    string? Model,
    string? Error,
    string? FailedStep,
    TimeSpan Elapsed,

    // What pure KQL made of the prompt before anything was looked up, when the arm that produced this
    // outcome read one. Null on the arms that never ask for a analysis.
    PromptAnalysis? Analyze = null)
{
    public static EnrichmentOutcome None(string? error = null, TimeSpan elapsed = default, string? failedStep = null)
        => new(null, EnrichClient.SourceNone, null, error, failedStep, elapsed);

    public bool UsedRemote => Source == EnrichClient.SourceEnrich;

    // The parts, for the arms that recall on them. Empty rather than null when nothing was enriched,
    // so a caller reads no cues rather than having to guard every access.
    public PromptInterpretation? Interpretation => Enrichment?.Parts;

    // What Generate should be given: the enriched prompt when there is one, else the prompt the user typed.
    // A failed enrichment therefore costs the turn its context rather than its answer.
    public string PromptFor(string original) => Enrichment?.EnrichedPrompt is { Length: > 0 } enriched
        ? enriched
        : original;
}

// Distinguishable from an ordinary failure, for the same reason ProviderNotSignedInException is.
// A caller must tell a refused invoke from a bug in the read, or it reports the wrong thing.
public sealed class EnrichException : Exception
{
    public EnrichException(string message, string? failedStep = null) : base(message)
    {
        FailedStep = failedStep;
    }

    public EnrichException(string message, Exception inner) : base(message, inner)
    {
    }

    // Which of the three steps stopped, when the function got far enough to say. Null when the
    // failure was the hop itself.
    public string? FailedStep { get; }
}

// One status line from enrich_prompt_stream: how long Enrich has run and each step waiting, running for how long, or done with its time.
public sealed record EnrichStatus(long ElapsedMilliseconds, IReadOnlyList<EnrichStepStatus> Steps)
{
    public const string Waiting = "waiting";
    public const string Running = "running";
    public const string Done = "done";

    public EnrichStepStatus? Step(string name) => Steps.FirstOrDefault(step => step.Name == name);

    // A line that is not a status, or not JSON, is none.
    public static EnrichStatus? Read(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("status", out _) || !root.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array)
                return null;
            long elapsed = root.TryGetProperty("elapsedMs", out var ms) && ms.ValueKind == JsonValueKind.Number ? ms.GetInt64() : 0;
            return new EnrichStatus(elapsed, steps.EnumerateArray().Select(step => new EnrichStepStatus(
                step.TryGetProperty("name", out var name) ? name.GetString() ?? string.Empty : string.Empty,
                step.TryGetProperty("state", out var state) ? state.GetString() ?? Waiting : Waiting,
                step.TryGetProperty("startMs", out var start) && start.ValueKind == JsonValueKind.Number ? start.GetInt64() : null,
                step.TryGetProperty("ms", out var took) && took.ValueKind == JsonValueKind.Number ? took.GetInt64() : null)).ToArray());
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public sealed record EnrichStepStatus(string Name, string State, long? StartMilliseconds, long? Milliseconds);
