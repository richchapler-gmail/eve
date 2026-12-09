using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Diagnostics;

using static maas.Providers.JsonFields;

namespace maas.Providers;

// One model call through fnGenerate in the function app: see eve-documentation/DECISIONS.md#decision-fngenerate-is-the-one-model-door-and-never-retries.
public sealed class GenerateClient
{
    public const string FunctionName = "fnGenerate";

    // The same call streamed: eve-documentation/DECISIONS.md#decision-fngenerate-is-the-one-model-door-and-never-retries.
    public const string StreamFunctionName = "fnGenerate_Stream";
    public const string FingerprintFunctionName = "fnGenerate_Fingerprint";
    public const string DiagnoseKeyFunctionName = "fnGenerate_DiagnoseKey";

    public static string BuildFunctionAppInvokeUri(string host, string functionName = FunctionName)
        => FunctionAppRoutes.FunctionUri(host, functionName);

    // Long because this call sends assembled context and asks for far more output; the number is a judgement, not a measurement.
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(120);

    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<string>> _tokenProvider;
    private readonly AppLog? _log;

    public GenerateClient(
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

        _http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = timeout ?? DefaultTimeout;
    }

    public string InvokeUri { get; }

    public string StreamInvokeUri => Uri.TryCreate(InvokeUri, UriKind.Absolute, out var uri)
        ? FunctionAppRoutes.FunctionUri(uri.Host, StreamFunctionName)
        : InvokeUri;

    // The context is an argument so its assembly stays measurable; model and caller are required and checked before the token is fetched.
    // caller, channel and turnId go on the wire because fnGenerate writes the Costs row: eve-documentation/DECISIONS.md#decision-fngenerate-is-the-one-model-door-and-never-retries.
    public async Task<GenerateResult> GenerateAsync(
        string prompt,
        string interpretation,
        string context,
        string model,
        string caller,
        int maxTokens = 0,
        string instruction = "",
        TokenLedger? ledger = null,
        string channel = "",
        string turnId = "",
        string thinking = ModelThinking.ModelDefault,
        IReadOnlyList<ConversationTurn>? thread = null,
        string threadMode = ThreadModes.Unthreaded,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(model))
            throw new ArgumentException("A model is required; the function has no default.", nameof(model));

        if (string.IsNullOrWhiteSpace(caller))
            throw new ArgumentException(
                "A caller is required; every ledger row records which call in the pipeline this was. "
                + "Use a value from CostCallers.",
                nameof(caller));

        var timer = Stopwatch.StartNew();

        string token = await _tokenProvider(cancellationToken).ConfigureAwait(false);

        string requestBody = RequestBody(prompt, interpretation, context, model, maxTokens, instruction, caller, channel, turnId, thinking, thread, threadMode);

        using var request = FunctionAppRoutes.InvokeRequest(InvokeUri, requestBody, token);

        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new GenerateException(
                $"Function app fnGenerate invoke failed: {(int)response.StatusCode} {response.ReasonPhrase}: {Truncate(FunctionAppRoutes.FailureText(response, body, token))} (url={InvokeUri})");

        if (string.IsNullOrWhiteSpace(body))
            throw new GenerateException($"Function app process invoke returned an empty body. url={InvokeUri}");

        return Interpret(body, model, caller, ledger, timer);
    }

    // GenerateAsync with each piece of the answer handed to onText as the model writes it; the result is the same GenerateResult.
    // The last line of the stream carries the envelope GenerateAsync reads whole, so both are read by one method.
    public async Task<GenerateResult> GenerateStreamingAsync(
        string prompt,
        string model,
        string caller,
        Func<string, CancellationToken, Task> onText,
        string channel = "",
        string turnId = "",
        string thinking = ModelThinking.ModelDefault,
        IReadOnlyList<ConversationTurn>? thread = null,
        string threadMode = ThreadModes.Unthreaded,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onText);

        if (string.IsNullOrWhiteSpace(model))
            throw new ArgumentException("A model is required; the function has no default.", nameof(model));

        if (string.IsNullOrWhiteSpace(caller))
            throw new ArgumentException("A caller is required; every ledger row records which call in the pipeline this was.", nameof(caller));

        var timer = Stopwatch.StartNew();
        string token = await _tokenProvider(cancellationToken).ConfigureAwait(false);
        string uri = StreamInvokeUri;

        using var request = FunctionAppRoutes.InvokeRequest(uri, RequestBody(prompt, string.Empty, string.Empty, model, 0, string.Empty, caller, channel, turnId, thinking, thread, threadMode), token);

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            string failed = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new GenerateStreamNotStartedException(
                $"Function app fnGenerate_Stream invoke failed: {(int)response.StatusCode} {response.ReasonPhrase}: {Truncate(FunctionAppRoutes.FailureText(response, failed, token))} (url={uri})",
                (int)response.StatusCode);
        }

        using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new System.IO.StreamReader(body, Encoding.UTF8);
        string? done = null;

        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            switch (GenerateStreamLine.Read(line))
            {
                case { Text: { Length: > 0 } piece }:
                    await onText(piece, cancellationToken).ConfigureAwait(false);
                    break;
                case { Done: { } envelope }:
                    done = envelope;
                    break;
            }

            if (done is not null)
                break;
        }

        if (done is null)
            throw new GenerateException($"Function app process stream ended before its last line, so the answer may be cut short. url={uri}");

        return Interpret(done, model, caller, null, timer);
    }

    // Keyed by parameter name; every one is sent and the function reads "" and 0 as absent.
    // The wire names promptContext and maxTokens are the ones every caller and the function agree on; thinking "" is the model's default.
    // threadMode is said apart from thread, because a Threaded thread's first turn sends no earlier turns and is still cached.
    private static string RequestBody(
        string prompt, string interpretation, string context, string model, int maxTokens, string instruction, string caller, string channel, string turnId,
        string thinking, IReadOnlyList<ConversationTurn>? thread = null, string threadMode = ThreadModes.Unthreaded)
        => JsonSerializer.Serialize(new GenerateInvokeRequest(
            prompt ?? string.Empty,
            interpretation ?? string.Empty,
            context ?? string.Empty,
            model,
            maxTokens,
            instruction ?? string.Empty,
            caller,
            channel ?? string.Empty,
            turnId ?? string.Empty,
            ModelThinking.Normalize(thinking),
            (thread ?? Array.Empty<ConversationTurn>()).Select(turn => new GenerateThreadTurn(turn.Prompt ?? string.Empty, turn.Response ?? string.Empty)).ToArray(),
            string.Equals(threadMode?.Trim(), ThreadModes.Threaded, StringComparison.OrdinalIgnoreCase) ? ThreadModes.Threaded : ThreadModes.Unthreaded));

    // The invoke envelope read into a GenerateResult, whether it came back whole or as a stream's last line.
    private GenerateResult Interpret(string body, string model, string caller, TokenLedger? ledger, Stopwatch timer)
    {
        using var document = ParseOrThrow(body);
        var root = document.RootElement;

        // A 200 is the transport's status, not the model's; a refused model call still arrives as Succeeded, carrying ok:false.
        string? status = GetString(root, "status");
        if (!string.Equals(status, "Succeeded", StringComparison.OrdinalIgnoreCase))
            throw new GenerateException(
                $"Function app process reported status '{status ?? "(none)"}'. errors={Describe(root, "errors")}; url={InvokeUri}");

        if (!root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Object)
            throw new GenerateException($"Function app process returned no output object. response={Truncate(body)}");

        var meta = Object(output, "_meta");
        var usage = ReadUsage(output);
        string resolvedModel = GetString(output, "model") ?? model;

        timer.Stop();

        if (!GetBool(output, "ok"))
        {
            var failure = ReadFailure(output);

            // Charged anyway: with no usage block measured is false, so zero tokens reads as an unknown cost rather than a free call.
            ledger?.Record(caller, usage);

            _log?.Error(
                $"Function app process refused after {timer.ElapsedMilliseconds}ms: {failure.Kind} " +
                $"({failure.Status?.ToString() ?? "-"} {failure.ErrorType ?? "-"}): {failure.Message}");

            return new GenerateResult(
                null, usage, resolvedModel, caller, null, failure,
                GetString(meta, "sentBytesSha256"), GetInt(meta, "sentBytesLength"),
                GetInt(meta, "wallClockMs"), timer.Elapsed);
        }

        string? text = GetString(output, "response");

        // An ok:true with no text is not an answer. Returning it would put an empty assistant turn
        // in front of the user with no reason attached.
        if (string.IsNullOrWhiteSpace(text))
        {
            ledger?.Record(caller, usage);
            return new GenerateResult(
                null, usage, resolvedModel, caller, GetString(output, "stopReason"),
                new GenerateResultFailure("empty_response", null, null, "The function reported success but returned no text.", false),
                GetString(meta, "sentBytesSha256"), GetInt(meta, "sentBytesLength"),
                GetInt(meta, "wallClockMs"), timer.Elapsed);
        }

        ledger?.Record(caller, usage);

        var result = new GenerateResult(
            text, usage, resolvedModel, caller, GetString(output, "stopReason"), null,
            GetString(meta, "sentBytesSha256"), GetInt(meta, "sentBytesLength"),
            GetInt(meta, "wallClockMs"), timer.Elapsed)
        {
            // Absent from a function app older than the tag, which answered every turn as far as anyone knew.
            Answered = !output.TryGetProperty("answered", out var answered) || answered.ValueKind != JsonValueKind.False,
        };

        _log?.Info(
            $"Function app process succeeded in {result.RoundTrip.TotalMilliseconds:F0}ms " +
            $"(in function {result.InFunctionMs}ms; model {result.Model}; stop {result.StopReason ?? "-"}; " +
            $"sent {result.SentBytesLength} bytes; " +
            $"{usage.InputTokens} in ({usage.CacheWriteInputTokens} cache write, {usage.CacheReadInputTokens} cache read), " +
            $"{usage.OutputTokens} out)");

        return result;
    }

    // The normalised block, not rawUsage; inputTokens already includes both cache figures, see eve-documentation/DECISIONS.md#decision-token-counts-split-input-and-output-with-cache-inside-input.
    private static TokenUsage ReadUsage(JsonElement output)
    {
        var usage = Object(output, "usage");
        if (usage.ValueKind != JsonValueKind.Object)
            return TokenUsage.None;

        return new TokenUsage(
            GetInt(usage, "inputTokens"),
            GetInt(usage, "outputTokens"),
            0,
            GetInt(usage, "cacheReadInputTokens"),
            GetInt(usage, "cacheWriteInputTokens"));
    }

    private static GenerateResultFailure ReadFailure(JsonElement output)
    {
        var failure = Object(output, "failure");
        if (failure.ValueKind != JsonValueKind.Object)
            return new GenerateResultFailure("unknown", null, null, "The function reported failure with no detail.", false);

        return new GenerateResultFailure(
            GetString(failure, "kind") ?? "unknown",
            GetNullableInt(failure, "status"),
            GetString(failure, "type"),
            GetString(failure, "message") ?? string.Empty,
            GetBool(failure, "retryable"));
    }

    private static JsonDocument ParseOrThrow(string body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new GenerateException($"Function app process returned a body that is not JSON: {ex.Message}. response={Truncate(body)}");
        }
    }

    private static JsonElement Object(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object
           && root.TryGetProperty(name, out var value)
           && value.ValueKind == JsonValueKind.Object
            ? value
            : default;

    private static int GetInt(JsonElement root, string name)
        => GetNullableInt(root, name) ?? 0;

    private static int? GetNullableInt(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var value))
            return null;

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int parsed) ? parsed : null;
    }

    private static string Describe(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) ? Truncate(value.GetRawText()) : "(none)";

    private static string Truncate(string value)
        => string.IsNullOrEmpty(value) || value.Length <= 600 ? value : value[..600] + "...";

    private sealed record GenerateInvokeRequest(
        string prompt,
        string interpretation,
        string promptContext,
        string model,
        int maxTokens,
        string instruction,
        string caller,
        string channel,
        string turnId,
        string thinking,
        GenerateThreadTurn[] thread,
        string threadMode);

    // Lower-case on the wire, because the function reads "prompt" and "response".
    private sealed record GenerateThreadTurn(string prompt, string response);
}

// Response is null exactly when Failure is not. Caller is a field of the result so the Costs row and the TokenLedger row cannot disagree.
public sealed record GenerateResult(
    string? Response,
    TokenUsage Usage,
    string Model,
    string Caller,
    string? StopReason,
    GenerateResultFailure? Failure,
    string? SentBytesSha256,
    int SentBytesLength,
    int InFunctionMs,
    TimeSpan RoundTrip)
{
    public bool Ok => Failure == null && Response != null;

    public bool Answered { get; init; } = true;

    // Not the Costs row, which fnGenerate writes so a caller that dies after the answer is still billed once;
    // this is the same call in the shape the in-process TokenLedger displays.
    public CostEntry ToLedgerEntry(DateTimeOffset timestamp, string channel, string callId = "", string turnId = "")
        => CostEntry.FromUsage(timestamp, Caller, channel, Model, Usage, callId, turnId);
}

// Kind is one of the constants in eve-functions/Functions/GenerateModelCall.cs; out_of_credit is distinguished because Anthropic answers it with an ordinary 400.
// Retryable is the function's answer, not a policy: nothing in this client acts on it.
public sealed record GenerateResultFailure(
    string Kind,
    int? Status,
    string? ErrorType,
    string Message,
    bool Retryable)
{
    public const string OutOfCredit = "out_of_credit";

    public bool IsOutOfCredit => Kind == OutOfCredit;

    public override string ToString()
        => $"{Kind} ({Status?.ToString() ?? "-"} {ErrorType ?? "-"}): {Message}";
}

// Its own type so a failed model call can be told from an ordinary failure.
public sealed class GenerateException : Exception
{
    public GenerateException(string message) : base(message)
    {
    }

    public GenerateException(string message, Exception inner) : base(message, inner)
    {
    }
}

// One line of a streamed fnGenerate answer: a piece of text, or the last line carrying the whole invoke envelope.
// The names match eve-functions' InvokeStreamLines; a line that is neither is passed over.
public readonly record struct GenerateStreamLine(string? Text, string? Done)
{
    public const string TextName = "text";
    public const string DoneName = "done";

    public static GenerateStreamLine Read(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                return default;

            if (root.TryGetProperty(TextName, out var text) && text.ValueKind == JsonValueKind.String)
                return new GenerateStreamLine(text.GetString(), null);

            if (root.TryGetProperty(DoneName, out var done) && done.ValueKind == JsonValueKind.Object)
                return new GenerateStreamLine(null, done.GetRawText());
        }
        catch (JsonException)
        {
        }

        return default;
    }
}

// The stream never began: the route refused or is not there, so not one word of an answer was heard and the whole call can still be made.
public sealed class GenerateStreamNotStartedException : Exception
{
    public GenerateStreamNotStartedException(string message, int status) : base(message) => Status = status;

    public int Status { get; }
}
