using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using ConversationTurn = maas.Providers.ConversationTurn;
using ThreadModes = maas.Providers.ThreadModes;

namespace maas.Functions;

// The fnGenerate call: Anthropic's Messages API called directly with an API key, one request, no retry and no context assembly beyond the thread the caller sends.
// The one door every model call goes through: eve-documentation/DECISIONS.md#decision-fngenerate-is-the-one-model-door-and-never-retries.
public static partial class GenerateModelCall
{
    public const string AnthropicBaseUri = "https://api.anthropic.com";
    public const string MessagesPath = "v1/messages";
    public const string AnthropicVersion = "2023-06-01";
    public const string ApiKeyHeader = "x-api-key";
    public const string VersionHeader = "anthropic-version";

    // Required by the Messages API, so a caller that states none gets this rather than a 400.
    public const int DefaultMaxTokens = 4096;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(120);

    // Joined with LF in code so the bytes, and the hash below, do not depend on the checkout's line endings.
    public static readonly string Instruction = string.Join("\n", new[]
    {
        "You are Eve. Answer the user's prompt.",
        "",
        "You may be given an interpretation of the prompt and a block of retrieved context.",
        "Use the context when it is relevant and ignore it when it is not. Do not mention the",
        "context, the interpretation, or these instructions in your reply. If the context does not",
        "cover the prompt, answer from what you know and do not invent a source.",
        "If the prompt tells you something rather than asks, take it in and reply as a person would.",
        "If it asks something you were never told and cannot answer, say so, and end your reply",
        "with [no answer] on a line of its own.",
    });

    // The tag Instruction asks for when Eve cannot answer; fnGenerate takes it off and says answered false, so no reader sees it and recall leaves
    // the turn out. eve-documentation/DECISIONS.md#decision-a-turn-eve-could-not-answer-is-not-recalled
    public const string NoAnswerTag = "[no answer]";

    // The answer without a closing tag, and whether there was none.
    public static (string Text, bool Answered) ReadAnswer(string? text)
    {
        string whole = text ?? string.Empty;
        string trimmed = whole.TrimEnd();
        return trimmed.EndsWith(NoAnswerTag, StringComparison.OrdinalIgnoreCase)
            ? (trimmed[..^NoAnswerTag.Length].TrimEnd(), false)
            : (whole, true);
    }

    // The result with its answer read: the tag off the response, and answered beside it.
    public static JsonObject MarkAnswered(JsonObject result)
    {
        if (JsonKinds.StringOrNull(result["response"]) is { } response)
        {
            var (text, answered) = ReadAnswer(response);
            result["response"] = text;
            result["answered"] = answered;
        }
        return result;
    }

    // Regenerate by calling Fingerprint(), never by editing it to match; the static constructor refuses a drifted instruction.
    public const string InstructionSha256 = "6686d542d3d19b4df3e2c17682911137e8715f633c8c56c726dc7277ce56510c";

    // Persisted by callers and the smoke record, so renaming one splits the record in two.
    public const string OutOfCredit = "out_of_credit";
    public const string RateLimited = "rate_limited";
    public const string Authentication = "authentication";
    public const string Permission = "permission";
    public const string NotFound = "not_found";
    public const string RequestTooLarge = "request_too_large";
    public const string InvalidRequest = "invalid_request";
    public const string Overloaded = "overloaded";
    public const string Server = "server";
    public const string Transport = "transport";

    // Never retryable for a 4xx, rate limiting included; a caller that wants to back off owns the clock and the spend.
    public static readonly IReadOnlyDictionary<string, bool> Retryable = new Dictionary<string, bool>(StringComparer.Ordinal)
    {
        [OutOfCredit] = false,
        [RateLimited] = false,
        [Authentication] = false,
        [Permission] = false,
        [NotFound] = false,
        [RequestTooLarge] = false,
        [InvalidRequest] = false,
        [Overloaded] = true,
        [Server] = true,
        [Transport] = true,
    };

    // Anthropic reports an exhausted balance as a 400 invalid_request_error, so the message is a second opinion after the type.
    public static readonly IReadOnlyList<string> CreditPhrases =
    [
        "credit balance is too low",
        "credit balance",
        "spend limit",
        "spending limit",
        "usage limit",
        "billing",
        "quota exceeded",
        "insufficient funds",
    ];

    private static readonly IReadOnlyDictionary<string, string> KindByErrorType = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["authentication_error"] = Authentication,
        ["permission_error"] = Permission,
        ["not_found_error"] = NotFound,
        ["request_too_large"] = RequestTooLarge,
        ["rate_limit_error"] = RateLimited,
        ["billing_error"] = OutOfCredit,
        ["overloaded_error"] = Overloaded,
        ["api_error"] = Server,
    };

    static GenerateModelCall()
    {
        if (Sha256Hex(Instruction) != InstructionSha256)
            throw new InvalidOperationException(
                "The instruction text drifted. Run process_fingerprint and update InstructionSha256 deliberately, or put back what was changed.");
    }

    // The type is consulted before the status, and the message before the generic 4xx.
    public static string Classify(int? status, string? errorType, string? message)
    {
        string text = (message ?? string.Empty).ToLowerInvariant();

        if (errorType is not null && KindByErrorType.TryGetValue(errorType, out var byType))
            return byType;

        if (status is >= 400 and < 500 && CreditPhrases.Any(phrase => text.Contains(phrase, StringComparison.Ordinal)))
            return OutOfCredit;

        return status switch
        {
            401 => Authentication,
            403 => Permission,
            404 => NotFound,
            402 => OutOfCredit,
            413 => RequestTooLarge,
            429 => RateLimited,
            529 => Overloaded,
            >= 400 and < 500 => InvalidRequest,
            >= 500 => Server,
            _ => Transport,
        };
    }

    // The instruction, the interpretation, the context, the prompt; an empty section is omitted and the prompt is never stripped.
    public static string BuildInput(string? prompt, string? interpretation = "", string? context = "", string? instruction = "")
    {
        var parts = new List<string> { !string.IsNullOrWhiteSpace(instruction) ? instruction! : Instruction };

        if (!string.IsNullOrWhiteSpace(interpretation))
            parts.Add("Interpretation of the prompt:\n" + interpretation.Trim());

        if (!string.IsNullOrWhiteSpace(context))
            parts.Add("Context:\n" + context.Trim());

        parts.Add("User prompt:\n" + (prompt ?? string.Empty));

        return string.Join("\n\n", parts);
    }

    // No system parameter; the thread's earlier turns, when sent, go first as user and assistant messages, then this turn's one user message.
    // A Threaded call asks for automatic caching, so the next turn reads this one's messages at the cache-read rate: eve-documentation/DECISIONS.md#decision-a-threaded-call-is-cached-and-an-unthreaded-one-is-not
    public static JsonObject BuildPayload(
        string text, string? model, int maxTokens = DefaultMaxTokens, IReadOnlyList<ConversationTurn>? thread = null, string? instruction = "",
        bool threaded = false)
    {
        if (string.IsNullOrWhiteSpace(model))
            throw new GenerateFailure(InvalidRequest, message: "A model id is required, for example claude-sonnet-5-5.");

        var payload = new JsonObject
        {
            ["model"] = model.Trim(),
            ["max_tokens"] = maxTokens > 0 ? maxTokens : DefaultMaxTokens,
            ["messages"] = BuildMessages(text, thread, instruction),
        };

        if (threaded)
            payload["cache_control"] = new JsonObject { ["type"] = "ephemeral" };

        return payload;
    }

    // Each earlier user message is rebuilt with BuildInput, so the model sees the bytes that turn was sent with: eve-documentation/DECISIONS.md#decision-a-threaded-turn-resends-each-earlier-turn-as-it-was-sent
    // A turn with no prompt or no answer is left out, because the Messages API refuses empty content.
    public static JsonArray BuildMessages(string text, IReadOnlyList<ConversationTurn>? thread, string? instruction = "")
    {
        var messages = new JsonArray();

        foreach (var turn in UsableTurns(thread))
        {
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = BuildInput(turn.Prompt, instruction: instruction) });
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = turn.Response });
        }

        messages.Add(new JsonObject { ["role"] = "user", ["content"] = text });
        return messages;
    }

    public static IReadOnlyList<ConversationTurn> UsableTurns(IReadOnlyList<ConversationTurn>? thread)
        => thread is null
            ? Array.Empty<ConversationTurn>()
            : thread.Where(turn => !string.IsNullOrWhiteSpace(turn.Prompt) && !string.IsNullOrWhiteSpace(turn.Response)).ToArray();

    // Found by type and never by position, because a thinking block can come first; every text block is joined.
    public static string ExtractText(JsonNode? root)
    {
        if ((root as JsonObject)?["content"] is not JsonArray content)
            return string.Empty;

        var text = new StringBuilder();
        foreach (var block in content.OfType<JsonObject>())
        {
            if (JsonKinds.StringOrNull(block["type"]) != "text")
                continue;

            string? value = JsonKinds.StringOrNull(block["text"]);
            if (value is not null)
                text.Append(value);
        }

        return text.ToString();
    }

    // inputTokens is everything sent, and the cache numbers are a breakdown of it: eve-documentation/DECISIONS.md#decision-token-counts-split-input-and-output-with-cache-inside-input.
    public static JsonObject NormalizeUsage(JsonNode? root)
    {
        if ((root as JsonObject)?["usage"] is not JsonObject usage)
        {
            return new JsonObject
            {
                ["inputTokens"] = 0,
                ["cacheWriteInputTokens"] = 0,
                ["cacheReadInputTokens"] = 0,
                ["outputTokens"] = 0,
                ["measured"] = false,
            };
        }

        long uncached = Count(usage, "input_tokens");
        long cacheWrite = Count(usage, "cache_creation_input_tokens");
        long cacheRead = Count(usage, "cache_read_input_tokens");

        return new JsonObject
        {
            ["inputTokens"] = uncached + cacheWrite + cacheRead,
            ["cacheWriteInputTokens"] = cacheWrite,
            ["cacheReadInputTokens"] = cacheRead,
            ["outputTokens"] = Count(usage, "output_tokens"),
            // Zero from a usage block is a measured zero; no block at all is unmeasured, never a fabricated $0.00.
            ["measured"] = true,
        };
    }

    private static long Count(JsonObject usage, string name)
        => JsonKinds.TryReadInteger(usage[name], out long value) ? value : 0;

    // The whole call with the key supplied; throws GenerateFailure and never retries.
    public static async Task<JsonObject> GenerateWithKeyAsync(
        GenerateArguments arguments,
        string? apiKey,
        HttpClient http,
        CancellationToken cancellationToken,
        string baseUri = AnthropicBaseUri,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(http);

        if (string.IsNullOrWhiteSpace(apiKey))
            throw new GenerateFailure(Authentication,
                message: "No Anthropic API key was supplied, so the Messages API cannot be called.");

        var (payload, meta) = BuildRequest(arguments);
        string requestModel = payload["model"]!.GetValue<string>();

        var clock = Stopwatch.StartNew();
        var (status, body) = await PostAsync(
            http, baseUri.TrimEnd('/') + "/" + MessagesPath, payload, apiKey.Trim(), timeout ?? DefaultTimeout, cancellationToken)
            .ConfigureAwait(false);
        meta["wallClockMs"] = clock.ElapsedMilliseconds;

        if (status < 200 || status >= 300)
        {
            var error = (body as JsonObject)?["error"] as JsonObject;
            string? errorType = error is null ? null : JsonKinds.StringOrNull(error["type"]);
            string message = error is null
                ? string.Empty
                : JsonKinds.StringOrNull(error["message"]) ?? PythonJsonText.Dumps(error["message"]);

            throw new GenerateFailure(Classify(status, errorType, message), status, errorType, message) { Meta = meta };
        }

        if (body is not JsonObject root)
            throw new GenerateFailure(Server, status, null, "The Messages API returned a body that is not an object.") { Meta = meta };

        string? reportedModel = JsonKinds.StringOrNull(root["model"]);

        return MarkAnswered(new JsonObject
        {
            ["ok"] = true,
            ["response"] = ExtractText(root),
            ["usage"] = NormalizeUsage(root),
            // As the API sent it, so the ledger can be re-derived from what was received when the normaliser lags a new field.
            ["rawUsage"] = root["usage"] is JsonObject rawUsage ? rawUsage.DeepClone() : new JsonObject(),
            ["model"] = string.IsNullOrEmpty(reportedModel) ? requestModel : reportedModel,
            ["stopReason"] = JsonKinds.Copy(root["stop_reason"]),
            ["_meta"] = meta,
        });
    }

    // The payload and the record of what was sent, the same for the whole answer and the streamed one, so the two are told apart only by how the answer came back.
    private static (JsonObject Payload, JsonObject Meta) BuildRequest(GenerateArguments arguments)
    {
        string callerInstruction = !string.IsNullOrWhiteSpace(arguments.Instruction) ? arguments.Instruction! : string.Empty;
        string text = BuildInput(arguments.Prompt, arguments.Interpretation, arguments.Context, callerInstruction);
        bool threaded = string.Equals(arguments.ThreadMode, ThreadModes.Threaded, StringComparison.Ordinal);
        var payload = BuildPayload(text, arguments.Model, arguments.MaxTokens, threaded ? arguments.Thread : null, callerInstruction, threaded);
        var thinking = ModelThinking.RequestFor(payload["model"]!.GetValue<string>(), arguments.Thinking);

        if (thinking.ThinkingType is { } thinkingType)
            payload["thinking"] = new JsonObject { ["type"] = thinkingType };

        if (thinking.Effort is { } effort)
            payload["output_config"] = new JsonObject { ["effort"] = effort };

        byte[] sent = Encoding.UTF8.GetBytes(text);

        var meta = new JsonObject
        {
            ["requestModel"] = payload["model"]!.GetValue<string>(),
            ["maxTokens"] = payload["max_tokens"]!.GetValue<int>(),
            ["sentBytesLength"] = sent.Length,
            ["sentBytesSha256"] = Convert.ToHexString(SHA256.HashData(sent)).ToLowerInvariant(),
            ["contextBytesLength"] = Encoding.UTF8.GetByteCount(arguments.Context ?? string.Empty),
            // The hash is of the bytes the caller sent, the only figure checkable against its own fingerprint.
            ["instructionSource"] = callerInstruction.Length > 0 ? "caller" : "process",
            ["instructionSha256"] = callerInstruction.Length > 0 ? Sha256Hex(callerInstruction) : InstructionSha256,
            ["thinking"] = ModelThinking.Normalize(arguments.Thinking),
            ["thinkingSent"] = thinking.Sent,
            // sentBytes is this turn's message only; the earlier turns sent with it are counted here.
            ["threadTurns"] = threaded ? UsableTurns(arguments.Thread).Count : 0,
            ["cacheRequested"] = threaded,
        };

        return (payload, meta);
    }

    // Failure as a value, because the invoke envelope buries a raised reason where a caller cannot branch on it.
    public static async Task<JsonObject> GenerateResultAsync(
        GenerateArguments arguments,
        string? apiKey,
        HttpClient http,
        CancellationToken cancellationToken,
        string baseUri = AnthropicBaseUri,
        TimeSpan? timeout = null)
    {
        try
        {
            return await GenerateWithKeyAsync(arguments, apiKey, http, cancellationToken, baseUri, timeout).ConfigureAwait(false);
        }
        catch (GenerateFailure failure)
        {
            return new JsonObject
            {
                ["ok"] = false,
                ["failure"] = failure.ToJson(),
                ["response"] = null,
                ["usage"] = null,
                ["_meta"] = failure.Meta ?? new JsonObject(),
            };
        }
    }

    // The only place fnGenerate's model call touches a socket. A non-JSON error body is kept truncated, as the only evidence of what answered.
    internal static async Task<(int Status, JsonNode? Body)> PostAsync(
        HttpClient http, string url, JsonObject payload, string apiKey, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        // Set here and nowhere else, and never written to a log line or a failure message.
        request.Headers.TryAddWithoutValidation(ApiKeyHeader, apiKey);
        request.Headers.TryAddWithoutValidation(VersionHeader, AnthropicVersion);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);

        string text;
        int status;
        try
        {
            using var response = await http.SendAsync(request, deadline.Token).ConfigureAwait(false);
            status = (int)response.StatusCode;
            text = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new GenerateFailure(Transport, message: $"{exception.GetType().Name}: {exception.Message}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new GenerateFailure(Transport,
                message: $"TimeoutException: The Messages API did not answer within {timeout.TotalSeconds:0} s.");
        }

        if (status >= 200 && status < 300)
            return (status, JsonNode.Parse(text));

        try
        {
            return (status, JsonNode.Parse(text));
        }
        catch (JsonException)
        {
            return (status, new JsonObject
            {
                ["error"] = new JsonObject { ["type"] = null, ["message"] = JsonKinds.Truncate(text, 600) },
            });
        }
    }

    // ---- the ledger row ----
    // The door writes the row and nobody else, so a caller that fails after the model answered cannot lose the charge.

    // Six fractional digits, as Python's %f writes them.
    public static string UtcText(DateTime moment)
        => moment.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    // Refused rather than cleaned, so a timestamp is only ever an ISO instant.
    public static string UtcLiteral(string text)
    {
        if (KqlLiteral.NotIsoCharacter.IsMatch(text))
            throw new ArgumentException($"A timestamp must be an ISO instant, not '{text}'.");

        return $"datetime({text})";
    }

    // One Costs row, sent through the Event Hub and typed by fnRouteCosts, so a call's charge is never a command Data Explorer can throttle.
    public static maas.Data.CostCapture BuildCostRecord(
        string timestamp,
        string callId,
        string? caller,
        string? channel,
        string? model,
        JsonObject? usage,
        string? turnId = "")
    {
        usage ??= new JsonObject();
        UtcLiteral(timestamp);
        return new maas.Data.CostCapture(
            DateTimeOffset.Parse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
            callId,
            caller ?? string.Empty,
            channel ?? string.Empty,
            model ?? string.Empty,
            WholeNumber(usage["inputTokens"]),
            WholeNumber(usage["cacheWriteInputTokens"]),
            WholeNumber(usage["cacheReadInputTokens"]),
            WholeNumber(usage["outputTokens"]),
            JsonKinds.IsTruthy(usage["measured"]),
            turnId ?? string.Empty);
    }

    // Python's int(value or 0).
    private static long WholeNumber(JsonNode? node)
    {
        if (JsonKinds.TryReadInteger(node, out long whole))
            return whole;

        if (JsonKinds.IsBoolean(node))
            return JsonKinds.IsTruthy(node) ? 1 : 0;

        return JsonKinds.TryReadDouble(node, out double number) ? (long)Math.Truncate(number) : 0;
    }

    // The usage a row is written from, or null when there is no charge to record: a refusal writes only when tokens came back.
    public static JsonObject? UsageToRecord(JsonObject result)
    {
        var usage = result["usage"] as JsonObject;

        if (JsonKinds.IsTruthy(result["ok"]))
            return usage ?? new JsonObject();

        return usage is not null && JsonKinds.IsTruthy(usage["measured"]) ? usage : null;
    }

    // Proves the running instruction bytes are the bytes in this file, with no model call.
    public static JsonObject Fingerprint()
    {
        string digest = Sha256Hex(Instruction);
        return new JsonObject
        {
            ["sha256"] = digest,
            ["bytes"] = Encoding.UTF8.GetByteCount(Instruction),
            ["matchesSource"] = digest == InstructionSha256,
            ["anthropicVersion"] = AnthropicVersion,
        };
    }

    public static string Sha256Hex(string text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}

// A call that did not produce a response, carrying why in a form a caller can branch on.
public sealed class GenerateFailure : Exception
{
    public GenerateFailure(string kind, int? status = null, string? errorType = null, string message = "")
        : base($"{kind}: {message}")
    {
        Kind = kind;
        Status = status;
        ErrorType = errorType;
        FailureMessage = message;
    }

    public string Kind { get; }

    public int? Status { get; }

    public string? ErrorType { get; }

    public string FailureMessage { get; }

    // What was sent, when the failure came after the request was built; null before then.
    public JsonObject? Meta { get; init; }

    public JsonObject ToJson() => new()
    {
        ["kind"] = Kind,
        ["status"] = Status,
        ["type"] = ErrorType,
        ["message"] = FailureMessage,
        ["retryable"] = GenerateModelCall.Retryable.TryGetValue(Kind, out bool retryable) && retryable,
    };
}

// The process entry point's parameters, under the wire names the clients already send.
public sealed record GenerateArguments(
    string? Prompt,
    string? Interpretation,
    string? Context,
    string? Model,
    int MaxTokens,
    string? Instruction,
    string? Caller,
    string? Channel,
    string? TurnId,
    string? Thinking = null,
    IReadOnlyList<ConversationTurn>? Thread = null,
    string? ThreadMode = null)
{
    public static GenerateArguments FromWire(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);

        int maxTokens = JsonKinds.TryReadInteger(body["maxTokens"], out long requested)
            ? (int)Math.Clamp(requested, int.MinValue, int.MaxValue)
            : 0;

        return new GenerateArguments(
            JsonKinds.StringOrNull(body["prompt"]),
            JsonKinds.StringOrNull(body["interpretation"]),
            JsonKinds.StringOrNull(body["promptContext"]),
            JsonKinds.StringOrNull(body["model"]),
            maxTokens,
            JsonKinds.StringOrNull(body["instruction"]),
            JsonKinds.StringOrNull(body["caller"]),
            JsonKinds.StringOrNull(body["channel"]),
            JsonKinds.StringOrNull(body["turnId"]),
            JsonKinds.StringOrNull(body["thinking"]),
            ThreadFromWire(body["thread"]),
            ThreadModeFromWire(body["threadMode"]));
    }

    // Only the word Threaded is Threaded; a caller that says nothing, the judge among them, is Unthreaded and is neither sent a thread nor cached.
    public static string ThreadModeFromWire(JsonNode? node)
        => string.Equals(JsonKinds.StringOrNull(node)?.Trim(), ThreadModes.Threaded, StringComparison.OrdinalIgnoreCase)
            ? ThreadModes.Threaded
            : ThreadModes.Unthreaded;

    // The wire's thread is an array of { prompt, response }; anything else is no thread, which is an Unthreaded turn.
    public static IReadOnlyList<ConversationTurn> ThreadFromWire(JsonNode? node)
    {
        if (node is not JsonArray array)
            return Array.Empty<ConversationTurn>();

        return array
            .OfType<JsonObject>()
            .Select(turn => new ConversationTurn(
                JsonKinds.StringOrNull(turn["prompt"]) ?? string.Empty,
                JsonKinds.StringOrNull(turn["response"]) ?? string.Empty))
            .ToArray();
    }
}

// The ISO-instant check every function core makes before a timestamp goes into a command built by concatenation.
internal static class KqlLiteral
{
    // A character no ISO-8601 instant holds, so a timestamp carrying one never reaches a command as written.
    public static readonly Regex NotIsoCharacter = new(@"[^0-9T:\-.Z]", RegexOptions.CultureInvariant);
}
