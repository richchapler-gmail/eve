using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;

namespace maas.Functions;

// One text's vector, or none and the reason.
public sealed record TextEmbedding(List<double>? Vector, string Refusal);

// Texts in, one TextEmbedding out for each, in the same order.
public delegate Task<IReadOnlyList<TextEmbedding>> EmbedTexts(IReadOnlyList<string> texts, CancellationToken cancellationToken);

// embed_text: the vectors a waiting person needs, from text-embedding-3-large called directly as the app's identity. Private: called in-process,
// no route and no MCP tool. decision-every-embedding-is-made-in-the-function-app
public sealed class EmbedText
{
    public const string Scope = "https://cognitiveservices.azure.com/.default";
    public const string NoText = "there is no text to embed";

    // Azure OpenAI takes at most 2,048 inputs in one request.
    private const int MaxInputs = 2048;
    private const int ThrottleRetries = 2;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(10);

    private readonly HttpClient _http;
    private readonly TokenCredential _credential;
    private readonly string? _uri;
    private readonly Action<string> _warn;

    public EmbedText(HttpClient http, TokenCredential credential, string? uri, Action<string>? warn = null)
    {
        _warn = warn ?? (_ => { });
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _credential = credential ?? throw new ArgumentNullException(nameof(credential));
        _uri = uri;
    }

    public async Task<TextEmbedding> EmbedAsync(string text, CancellationToken cancellationToken)
        => (await EmbedAsync([text], cancellationToken).ConfigureAwait(false))[0];

    public async Task<IReadOnlyList<TextEmbedding>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var results = new TextEmbedding[texts.Count];
        var asked = new List<int>();
        for (int index = 0; index < texts.Count; index++)
        {
            if (string.IsNullOrWhiteSpace(texts[index]))
                results[index] = new TextEmbedding(null, NoText);
            else
                asked.Add(index);
        }
        if (asked.Count == 0)
            return results;

        string uri = FunctionSettings.Required(_uri, FunctionSettings.FoundryEmbeddingsUriSetting);
        foreach (var chunk in asked.Chunk(MaxInputs))
        {
            var (status, body) = await PostAsync(uri, chunk.Select(index => texts[index]).ToArray(), cancellationToken).ConfigureAwait(false);
            var read = ReadVectors(status, body, chunk.Length);
            for (int position = 0; position < chunk.Length; position++)
                results[chunk[position]] = read[position];
        }
        return results;
    }

    // The request body Azure OpenAI's embeddings route takes, asking for EmbeddingSize.Dimensions numbers a vector.
    public static string RequestBody(IReadOnlyList<string> texts) => new JsonObject
    {
        ["input"] = new JsonArray(texts.Select(text => (JsonNode?)text).ToArray()),
        ["dimensions"] = maas.Data.EmbeddingSize.Dimensions
    }.ToJsonString();

    // Each input's vector by its index in data, or the reason Foundry gave for refusing them all.
    public static IReadOnlyList<TextEmbedding> ReadVectors(int status, string body, int count)
    {
        JsonObject? reply = null;
        try
        {
            reply = JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException)
        {
        }

        if (status is < 200 or > 299)
        {
            string reason = JsonKinds.StringOrNull((reply?["error"] as JsonObject)?["message"]) is { Length: > 0 } message
                ? $"Foundry answered {status}: {message}"
                : $"Foundry answered {status}";
            return Enumerable.Repeat(new TextEmbedding(null, reason), count).ToArray();
        }

        var results = Enumerable.Repeat(new TextEmbedding(null, "Foundry returned no vector for this text"), count).ToArray();
        foreach (var item in reply?["data"] as JsonArray ?? new JsonArray())
        {
            if (item is not JsonObject entry || !JsonKinds.TryReadInteger(entry["index"], out long index) || index < 0 || index >= count)
                continue;
            if (entry["embedding"] is JsonArray values && values.Count > 0 && values.All(JsonKinds.IsNumber))
                results[index] = new TextEmbedding(values.Select(value => JsonKinds.TryReadDouble(value, out double number) ? number : 0.0).ToList(), string.Empty);
        }
        return results;
    }

    // A throttled request waits as Foundry asks, up to ten seconds, and is tried twice more. One turned away is told once however it ends, since every
    // answer's memory search shares the allowance and only the last refusal was ever seen.
    private async Task<(int Status, string Body)> PostAsync(string uri, IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Timeout);
        AccessToken token = await _credential.GetTokenAsync(new TokenRequestContext([Scope]), deadline.Token).ConfigureAwait(false);
        string payload = RequestBody(texts);
        string? turnedAway = null;
        string ending = "no answer came in time";
        var waited = TimeSpan.Zero;

        try
        {
            for (int attempt = 0; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
                using var response = await _http.SendAsync(request, deadline.Token).ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    turnedAway = $"{ReadVectors((int)response.StatusCode, body, 1)[0].Refusal}{Allowance(response)}";
                if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt >= ThrottleRetries)
                {
                    ending = response.IsSuccessStatusCode ? "it then passed" : $"it ended refused, {(int)response.StatusCode}";
                    return ((int)response.StatusCode, body);
                }
                var wait = Wait(response);
                await Task.Delay(wait, deadline.Token).ConfigureAwait(false);
                waited += wait;
            }
        }
        finally
        {
            if (turnedAway is not null)
                _warn($"embed_text was told to wait: {texts.Count} texts of {texts.Sum(text => text.Length)} characters, waited {waited.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s, {ending}. {turnedAway}");
        }
    }

    // What Foundry says of the allowance beside a refusal, each header as it was sent.
    private static string Allowance(HttpResponseMessage response)
        => string.Concat(response.Headers.Where(header => header.Key.StartsWith("retry-after", StringComparison.OrdinalIgnoreCase) || header.Key.StartsWith("x-ratelimit", StringComparison.OrdinalIgnoreCase))
            .Select(header => $" | {header.Key}: {string.Join(", ", header.Value)}"));

    private static TimeSpan Wait(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("retry-after-ms", out var milliseconds)
            && double.TryParse(milliseconds.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out double ms))
            return TimeSpan.FromMilliseconds(Math.Min(ms, LongestWait.TotalMilliseconds));
        if (response.Headers.RetryAfter?.Delta is { } delta)
            return delta < LongestWait ? delta : LongestWait;
        return TimeSpan.FromSeconds(1);
    }
}
