using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Diagnostics;

using static maas.Providers.JsonFields;

namespace maas.Providers;

// The client for the Transcribe function, the second half of Deliver; the Event Hub is reached by identity, so neither side holds a key.
// Called after the answer has reached the person, so every failure is returned rather than thrown.
public sealed class TranscribeClient
{
    // Every channel's record of a turn, run_turn's and a trial's in process too, routed functions/send_event/invoke and Eve MCP's tool of the same
    // name; it only sends, and embed_turn embeds the turn off the hub.
    public const string SendFunctionName = "send_event";

    // The header the gateway sets to name the channel a turn came through; the desktop names its own in the turn.
    public const string ChannelHeader = "Eve-Channel";

    // The header the gateway sets to the signed-in person's Entra object id, taken from the token it validated; the desktop names its own user in the turn.
    public const string UserHeader = "Eve-User";

    // The header the gateway sets to the signed-in person's name from the same token, escaped as a URI part so any name survives a header.
    public const string UserNameHeader = "Eve-User-Name";

    // The header the gateway sets on every call, over anything the caller sent, to "true" only for a person on its admins list.
    public const string AdminHeader = "Eve-Admin";

    // The name of the developer, tester or manager calling, from the gateway's own list and over anything sent; empty for everybody else.
    public const string AgentHeader = "Eve-Agent";

    // One small POST. Long enough for a cold worker, short enough that a wedged send does not outlive
    // the turn it describes.
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly Func<CancellationToken, Task<string>> _tokenProvider;

    public TranscribeClient(
        string invokeUri,
        Func<CancellationToken, Task<string>> tokenProvider,
        HttpMessageHandler? handler = null,
        TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(invokeUri))
            throw new ArgumentException("An invoke URI is required.", nameof(invokeUri));

        InvokeUri = invokeUri;
        _tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
        _http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = timeout ?? DefaultTimeout;
    }

    // The composition every caller uses, so clients for the same function cannot drift.
    public static TranscribeClient Create(
        string invokeUri,
        Func<CancellationToken, Task<string>> tokenProvider,
        HttpMessageHandler? handler = null,
        TimeSpan? timeout = null)
        => new(invokeUri, tokenProvider, handler, timeout ?? DefaultTimeout);

    // The function app's route for this function.
    public static string BuildFunctionAppInvokeUri(string host, string functionName = SendFunctionName)
        => FunctionAppRoutes.FunctionUri(host, functionName);

    public string InvokeUri { get; }

    // The shared entry every caller uses. Never throws; a null client means nothing is configured to record, which the outcome tells apart from a failed send.
    // Tries again only after a connection failure, since the function app's TLS handshake can drop; a refusal is an answer and is never asked twice.
    public static async Task<TranscribeOutcome> RecordBestEffortAsync(
        TranscribeClient? client,
        TurnRecord record,
        AppLog? log = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (client == null)
        {
            log?.Error($"Turn {record.TurnId} was not recorded: the Transcribe function is not configured.");
            return TranscribeOutcome.Failed("the Transcribe function is not configured");
        }

        int attempts = 1;

        while (true)
        {
            try
            {
                return await client.RecordAsync(record, cancellationToken).ConfigureAwait(false)
                    with { Attempts = attempts };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (attempts < RecordAttempts && FailureChain.IsConnectionFailure(ex))
                {
                    attempts++;
                    continue;
                }

                // Named by turn, because a record that never arrived is otherwise a turn with no trace at all.
                string chain = FailureChain.Describe(ex);
                log?.Error($"Turn {record.TurnId} was not recorded: {chain}");
                return TranscribeOutcome.Failed(chain) with { Attempts = attempts };
            }
        }
    }

    // Two, the same count the Analyze rows and Submit are given, because it is the same judgement about
    // the same host: one lost connection is not an answer about whether the record can be written.
    private const int RecordAttempts = 2;

    public async Task<TranscribeOutcome> RecordAsync(TurnRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        string token = await _tokenProvider(cancellationToken).ConfigureAwait(false);

        string requestBody = JsonSerializer.Serialize(new TranscribeInvokeRequest(record.ToJson()));

        using var request = FunctionAppRoutes.InvokeRequest(InvokeUri, requestBody, token);

        using var httpResponse = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        string body = await httpResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!httpResponse.IsSuccessStatusCode)
            return TranscribeOutcome.Failed(
                $"{(int)httpResponse.StatusCode} {httpResponse.ReasonPhrase}: {Truncate(FunctionAppRoutes.FailureText(httpResponse, body, token))}");

        if (string.IsNullOrWhiteSpace(body))
            return TranscribeOutcome.Failed("the function returned an empty body");

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            return TranscribeOutcome.Failed($"the function returned a body that is not JSON: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;

            string? status = GetString(root, "status");
            if (!string.Equals(status, "Succeeded", StringComparison.OrdinalIgnoreCase))
                return TranscribeOutcome.Failed($"the invoke reported status '{status ?? "(none)"}'");

            if (!root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Object)
                return TranscribeOutcome.Failed("the function returned no output object");

            if (!GetBool(output, "ok"))
            {
                var failure = output.TryGetProperty("failure", out var element) && element.ValueKind == JsonValueKind.Object
                    ? element
                    : default;

                // The far side's own words, so a refused record reads as a fault rather than a status.
                string message = GetString(failure, "message") ?? "the record was not sent";
                string? step = GetString(failure, "step");

                return TranscribeOutcome.Failed(
                    string.IsNullOrWhiteSpace(step) ? message : $"{step}: {message}");
            }

            return TranscribeOutcome.Sent(
                GetString(output, "turnId") ?? record.TurnId,
                record.Prompt?.Length ?? 0,
                record.Response?.Length ?? 0,
                (int)GetLong(output, "bytes"))
                with { ResponseEmbedding = DescribeResponseEmbedding(output) };
        }
    }

    // Transcribe embeds the response itself and reports how it went, so the Deliver line can say so beside the record.
    internal static string DescribeResponseEmbedding(JsonElement output)
    {
        if (output.ValueKind != JsonValueKind.Object
            || !output.TryGetProperty("responseEmbedding", out var embedding)
            || embedding.ValueKind != JsonValueKind.Object)
            return string.Empty;

        if (GetBool(embedding, "embedded"))
            return $"response embedded, {GetLong(embedding, "dimensions")} dimensions";

        string why = GetString(embedding, "error") ?? GetString(embedding, "reason") ?? "no reason given";
        return "response not embedded: " + why.Trim();
    }

    private static string Truncate(string value)
        => string.IsNullOrEmpty(value) ? "(empty)"
            : value.Length <= 400 ? value
            : value[..400] + "...";
}

// The one wire parameter, declared rather than left to a naming policy, because the route binds by name.
// detail asks send_event for the whole record, which the Deliver line reads; a client that leaves it out is shown one line.
internal sealed record TranscribeInvokeRequest(
    [property: JsonPropertyName("turn")] string Turn,
    [property: JsonPropertyName("detail")] bool Detail = true);

// Whether the turn's record reached the records Event Hub, and why not. The character counts ride here so
// the Deliver line prints the recorded row's numbers rather than a recount.
public readonly record struct TranscribeOutcome(
    bool Recorded,
    string TurnId,
    int PromptCharacters,
    int ResponseCharacters,
    int Bytes,
    string Error)
{
    public static TranscribeOutcome Sent(string turnId, int promptCharacters, int responseCharacters, int bytes)
        => new(true, turnId, promptCharacters, responseCharacters, bytes, string.Empty);

    public static TranscribeOutcome Failed(string error) => new(false, string.Empty, 0, 0, 0, error);

    // Not sent on purpose, as opposed to sent and lost.
    public static TranscribeOutcome Skipped(string reason) => new(false, string.Empty, 0, 0, 0, reason) { IsSkipped = true };

    // A turn Submit did not answer is not recorded, so its error never becomes Eve's words in recall or the graph.
    // See decision-a-failed-turn-is-not-recorded.
    public static TranscribeOutcome? SkipUnanswered(bool answered)
        => answered ? null : Skipped("the turn failed, so it was not recorded");

    public bool IsSkipped { get; init; }

    // How many times the send was tried. Zero on a default struct, which reads the same as one here:
    // only a value above one is a claim, and the claim is that the transport needed a second chance.
    public int Attempts { get; init; } = 1;

    // What Transcribe said about embedding the response, or empty when it said nothing.
    public string ResponseEmbedding { get; init; } = string.Empty;
}
