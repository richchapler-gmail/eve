using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// fnGenerate's streamed answer: the same door, request and record as the whole answer, with each piece of text handed on as Anthropic writes it.
public static partial class GenerateModelCall
{
    // The whole call with the key supplied, each text piece passed to onText as it arrives; throws GenerateFailure and never retries.
    // The result is the shape GenerateWithKeyAsync returns, so the cost row and every reader treat the two alike.
    public static async Task<JsonObject> StreamWithKeyAsync(
        GenerateArguments arguments,
        string? apiKey,
        HttpClient http,
        Func<string, CancellationToken, Task> onText,
        CancellationToken cancellationToken,
        string baseUri = AnthropicBaseUri,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(onText);

        if (string.IsNullOrWhiteSpace(apiKey))
            throw new GenerateFailure(Authentication,
                message: "No Anthropic API key was supplied, so the Messages API cannot be called.");

        var (payload, meta) = BuildRequest(arguments);
        payload["stream"] = true;
        meta["streamed"] = true;
        string requestModel = payload["model"]!.GetValue<string>();

        using var request = new HttpRequestMessage(HttpMethod.Post, baseUri.TrimEnd('/') + "/" + MessagesPath)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        // Set here and nowhere else, and never written to a log line or a failure message.
        request.Headers.TryAddWithoutValidation(ApiKeyHeader, apiKey.Trim());
        request.Headers.TryAddWithoutValidation(VersionHeader, AnthropicVersion);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? DefaultTimeout);

        var reader = new AnthropicStreamReader();
        var withhold = new WithholdNoAnswerTag();
        var clock = Stopwatch.StartNew();

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            int status = (int)response.StatusCode;

            // A refusal comes back whole, as JSON, before any event, and is classified as the whole answer's would be.
            if (status < 200 || status >= 300)
            {
                string text = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
                meta["wallClockMs"] = clock.ElapsedMilliseconds;
                var (errorType, message) = ErrorOf(text);
                throw new GenerateFailure(Classify(status, errorType, message), status, errorType, message) { Meta = meta };
            }

            using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var lines = new StreamReader(body, Encoding.UTF8);

            while (await lines.ReadLineAsync(deadline.Token).ConfigureAwait(false) is { } line)
            {
                if (reader.Read(line) is { Length: > 0 } piece)
                {
                    meta["firstTextMs"] ??= clock.ElapsedMilliseconds;
                    if (withhold.Pass(piece) is { Length: > 0 } shown)
                        await onText(shown, deadline.Token).ConfigureAwait(false);
                }

                if (reader.Failure is not null || reader.Stopped)
                    break;
            }
        }
        catch (HttpRequestException exception)
        {
            throw new GenerateFailure(Transport, message: $"{exception.GetType().Name}: {exception.Message}") { Meta = meta };
        }
        catch (IOException exception)
        {
            throw new GenerateFailure(Transport, message: $"{exception.GetType().Name}: {exception.Message}") { Meta = meta };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new GenerateFailure(Transport,
                message: $"TimeoutException: The Messages API did not finish within {(timeout ?? DefaultTimeout).TotalSeconds:0} s.") { Meta = meta };
        }

        meta["wallClockMs"] = clock.ElapsedMilliseconds;

        // An error event mid-stream is the model's failure; a stream that ends without message_stop is the transport's.
        if (reader.Failure is { } failure)
            throw new GenerateFailure(failure.Kind, failure.Status, failure.ErrorType, failure.FailureMessage) { Meta = meta };

        if (!reader.Stopped)
            throw new GenerateFailure(Transport, message: "The Messages API stream ended before message_stop, so the answer may be cut short.") { Meta = meta };

        if (withhold.Flush() is { Length: > 0 } rest)
            await onText(rest, cancellationToken).ConfigureAwait(false);

        return MarkAnswered(reader.Result(requestModel, meta));
    }

    // Failure as a value, as GenerateResultAsync returns it, so a caller branches on the streamed answer the same way.
    public static async Task<JsonObject> StreamResultAsync(
        GenerateArguments arguments,
        string? apiKey,
        HttpClient http,
        Func<string, CancellationToken, Task> onText,
        CancellationToken cancellationToken,
        string baseUri = AnthropicBaseUri,
        TimeSpan? timeout = null)
    {
        try
        {
            return await StreamWithKeyAsync(arguments, apiKey, http, onText, cancellationToken, baseUri, timeout).ConfigureAwait(false);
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

    private static (string? ErrorType, string Message) ErrorOf(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is JsonObject root && root["error"] is JsonObject error)
                return (JsonKinds.StringOrNull(error["type"]), JsonKinds.StringOrNull(error["message"]) ?? string.Empty);
        }
        catch (JsonException)
        {
        }

        return (null, JsonKinds.Truncate(text, 600));
    }
}

// The streamed text passed on as it comes, but for a tail that could still become the no-answer tag, held until the next piece or the end says
// which it is, so a reader never sees the tag drawn and then taken away.
public sealed class WithholdNoAnswerTag
{
    private string _held = string.Empty;

    public string Pass(string piece)
    {
        string text = _held + piece;
        int start = HeldFrom(text);
        _held = text[start..];
        return text[..start];
    }

    // At the stream's end: what was held, without the tag if that is what it was.
    public string Flush()
    {
        string held = _held;
        _held = string.Empty;
        return GenerateModelCall.ReadAnswer(held).Text;
    }

    // Where the tail that might be the tag starts: an opened bracket still matching it; anything else, white space included, goes on as it comes.
    public static int HeldFrom(string text)
    {
        int open = text.LastIndexOf('[');
        return open >= 0 && GenerateModelCall.NoAnswerTag.StartsWith(text[open..].TrimEnd(), StringComparison.OrdinalIgnoreCase)
            ? open
            : text.Length;
    }
}

// Anthropic's server-sent events read one line at a time into the answer, its usage, its model and why it stopped.
// The usage in message_delta is cumulative and can carry more than output tokens, so every usage block is merged, later over earlier.
public sealed class AnthropicStreamReader
{
    private readonly StringBuilder _text = new();
    private readonly JsonObject _usage = new();
    private string? _model;
    private JsonNode? _stopReason;

    public bool Stopped { get; private set; }

    public GenerateFailure? Failure { get; private set; }

    public string Text => _text.ToString();

    // The text the line adds to the answer, or null; an event this reader does not know is passed over, as the API asks.
    public string? Read(string? line)
    {
        if (line is null || !line.StartsWith("data:", StringComparison.Ordinal))
            return null;

        JsonObject? data;
        try
        {
            data = JsonNode.Parse(line["data:".Length..].Trim()) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }

        switch (JsonKinds.StringOrNull(data?["type"]))
        {
            case "message_start":
                var message = data!["message"] as JsonObject;
                _model = JsonKinds.StringOrNull(message?["model"]) ?? _model;
                Merge(message?["usage"] as JsonObject);
                return null;

            case "content_block_delta":
                var delta = data!["delta"] as JsonObject;
                if (JsonKinds.StringOrNull(delta?["type"]) != "text_delta" || JsonKinds.StringOrNull(delta?["text"]) is not { } piece)
                    return null;
                _text.Append(piece);
                return piece;

            case "message_delta":
                if (data!["delta"] is JsonObject change && change["stop_reason"] is { } reason)
                    _stopReason = reason.DeepClone();
                Merge(data["usage"] as JsonObject);
                return null;

            case "message_stop":
                Stopped = true;
                return null;

            case "error":
                var error = data!["error"] as JsonObject;
                string? errorType = JsonKinds.StringOrNull(error?["type"]);
                string errorMessage = JsonKinds.StringOrNull(error?["message"]) ?? string.Empty;
                Failure = new GenerateFailure(GenerateModelCall.Classify(null, errorType, errorMessage), null, errorType, errorMessage);
                return null;

            default:
                return null;
        }
    }

    // The same fields GenerateWithKeyAsync returns for a whole answer.
    public JsonObject Result(string requestModel, JsonObject meta)
    {
        var root = new JsonObject { ["usage"] = _usage.DeepClone() };

        return new JsonObject
        {
            ["ok"] = true,
            ["response"] = Text,
            ["usage"] = GenerateModelCall.NormalizeUsage(root),
            ["rawUsage"] = _usage.DeepClone(),
            ["model"] = string.IsNullOrEmpty(_model) ? requestModel : _model,
            ["stopReason"] = _stopReason?.DeepClone(),
            ["_meta"] = meta,
        };
    }

    private void Merge(JsonObject? usage)
    {
        if (usage is null)
            return;

        foreach (var (name, value) in usage)
            _usage[name] = value?.DeepClone();
    }
}
