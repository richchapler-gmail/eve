using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// embed_entity_vectors: receives the turns, or the user, whose nouns and places want vectors, and how long to wait for those turns to land;
// embeds through embed_text each text EntityVectors does not hold and sends each vector to the records hub, where EntityVectors' policy only
// routes it, since an update policy cannot call out. decision-every-embedding-is-made-in-the-function-app
public sealed class EmbedEntityVectors
{
    public const string FunctionName = "embed_entity_vectors";

    // Texts embedded in one request to Foundry, so a long history is several requests rather than one Foundry would throttle.
    public const int TextsPerEmbed = 256;

    // How many vectors are sent at once when no batch sender is given: each is one event of about 60 KB, and the hub's sender never retries.
    public const int SendsAtOnce = 8;

    // How often the named turns are looked for while they land; the hub batches every ten seconds.
    public static readonly TimeSpan LandedPoll = TimeSpan.FromSeconds(5);

    // The longest a caller may ask it to wait for its turns to land.
    public static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(120);

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<JsonObject>>> _query;
    private readonly EmbedTexts _embed;
    private readonly Func<byte[], CancellationToken, Task> _send;
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task>? _sendMany;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public EmbedEntityVectors(
        Func<string, CancellationToken, Task<IReadOnlyList<JsonObject>>> query,
        EmbedTexts embed,
        Func<byte[], CancellationToken, Task> send,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task>? sendMany = null)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _embed = embed ?? throw new ArgumentNullException(nameof(embed));
        _send = send ?? throw new ArgumentNullException(nameof(send));
        _delay = delay ?? Task.Delay;
        _sendMany = sendMany;
    }

    // The body names turnIds, a userId, or neither for every turn, and waitSeconds for the named turns to land first.
    public Task<JsonObject> RunAsync(JsonObject body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var turnIds = (body["turnIds"] as JsonArray)?.Select(JsonKinds.StringOrNull).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!).ToArray();
        string? userId = JsonKinds.StringOrNull(body["userId"]);
        var wait = JsonKinds.TryReadInteger(body["waitSeconds"], out long seconds) && seconds > 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.Zero;
        return RunAsync(turnIds, userId, wait, cancellationToken);
    }

    // An author named waits for that side of the turns to land.
    public async Task<JsonObject> RunAsync(IReadOnlyCollection<string>? turnIds, string? userId, TimeSpan wait, CancellationToken cancellationToken, string author = "")
    {
        var clock = Stopwatch.StartNew();
        long landedMs = 0;
        try
        {
            if (turnIds is { Count: > 0 } && wait > TimeSpan.Zero)
            {
                bool landed = await WaitForLandedAsync(turnIds, wait < LongestWait ? wait : LongestWait, author, cancellationToken).ConfigureAwait(false);
                landedMs = clock.ElapsedMilliseconds;
                // A turn in Transcripts with no rows in TranscriptEntities said no noun or place, which is nothing to embed rather than a failure.
                if (!landed && !await AllTranscribedAsync(turnIds, author, cancellationToken).ConfigureAwait(false))
                    return Failed("land", $"{turnIds.Count} turn(s) were not in Transcripts after {wait.TotalSeconds:0} s, so their nouns and places could not be embedded", clock);
            }

            var texts = (await _query(TranscriptEntities.MissingVectorsQuery(turnIds, userId), cancellationToken).ConfigureAwait(false))
                .Select(row => JsonKinds.StringOrNull(row["Entity"]))
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Select(text => text!)
                .ToArray();
            return await EmbedAsync(texts, landedMs, clock, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return Failed("query", ExceptionText.Of(error), clock);
        }
    }

    // The names a prompt gave, each as it stands, which no table of a turn's words holds.
    public async Task<JsonObject> ForNamesAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            var has = (await _query(NodeMaking.WithVectorQuery(names), cancellationToken).ConfigureAwait(false)).Select(row => JsonKinds.StringOrNull(row["Entity"])).ToHashSet(StringComparer.Ordinal);
            return await EmbedAsync(names.Where(name => !has.Contains(name)).ToArray(), 0, clock, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return Failed("query", ExceptionText.Of(error), clock);
        }
    }

    // The texts with no vector embedded and sent, as few calls as their size allows.
    private async Task<JsonObject> EmbedAsync(string[] texts, long landedMs, Stopwatch clock, CancellationToken cancellationToken)
    {
        long queriedMs = clock.ElapsedMilliseconds;
        if (texts.Length == 0)
            return Done(0, 0, [], landedMs, queriedMs, queriedMs, clock);

        var embedded = new List<TextEmbedding>(texts.Length);
        foreach (var chunk in texts.Chunk(TextsPerEmbed))
            embedded.AddRange(await _embed(chunk, cancellationToken).ConfigureAwait(false));
        long embeddedMs = clock.ElapsedMilliseconds;

        var refused = new List<string>();
        var vectors = new List<EntityVectorRecord>();
        var now = DateTimeOffset.UtcNow;
        for (int index = 0; index < texts.Length; index++)
        {
            if (embedded[index].Vector is { Count: > 0 } vector)
                vectors.Add(new EntityVectorRecord(texts[index], vector, now));
            else
                refused.Add($"{texts[index]}: {embedded[index].Refusal}");
        }

        // In as few hub messages as their size allows when the sender batches, since forty vectors are 2.5 MB; one event each otherwise.
        if (_sendMany is not null)
        {
            try
            {
                await _sendMany(vectors.Select(record => SendEvent.Encode(record, SendEvent.EntityVectorKind)).ToArray(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return Failed("send", $"{vectors.Count} vectors were not sent: {ExceptionText.Of(error)}", clock);
            }
            return Done(texts.Length, vectors.Count, refused, landedMs, queriedMs, embeddedMs, clock);
        }

        var failures = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(vectors, new ParallelOptions { MaxDegreeOfParallelism = SendsAtOnce, CancellationToken = cancellationToken },
            async (record, token) =>
            {
                try
                {
                    await _send(SendEvent.Encode(record, SendEvent.EntityVectorKind), token).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    failures.Add($"{record.Entity}: {ExceptionText.Of(error)}");
                }
            }).ConfigureAwait(false);

        if (!failures.IsEmpty)
            return Failed("send", $"{failures.Count} of {vectors.Count} vectors were not sent; the first: {failures.First()}", clock);

        return Done(texts.Length, vectors.Count, refused, landedMs, queriedMs, embeddedMs, clock);
    }

    private async Task<bool> AllTranscribedAsync(IReadOnlyCollection<string> turnIds, string author, CancellationToken cancellationToken)
    {
        var rows = await _query(TranscriptEntities.TranscribedQuery(turnIds, author), cancellationToken).ConfigureAwait(false);
        return rows.Count > 0 && JsonKinds.TryReadInteger(rows[0]["Landed"], out long landed) && landed >= turnIds.Distinct(StringComparer.Ordinal).Count();
    }

    private async Task<bool> WaitForLandedAsync(IReadOnlyCollection<string> turnIds, TimeSpan wait, string author, CancellationToken cancellationToken)
    {
        int wanted = turnIds.Distinct(StringComparer.Ordinal).Count();
        for (var waited = TimeSpan.Zero; ; waited += LandedPoll)
        {
            var rows = await _query(TranscriptEntities.LandedQuery(turnIds, author), cancellationToken).ConfigureAwait(false);
            if (rows.Count > 0 && JsonKinds.TryReadInteger(rows[0]["Landed"], out long landed) && landed >= wanted)
                return true;
            if (waited + LandedPoll > wait)
                return false;
            await _delay(LandedPoll, cancellationToken).ConfigureAwait(false);
        }
    }

    // "Embedded 6 of 7 entity texts in 840 ms: wait 0 ms, query 60 ms, embed 610 ms, send 170 ms; 1 refused": the Logs line for one call.
    public static string TimingsLine(JsonObject result)
        => result["ok"]?.GetValue<bool>() == true
            ? $"Embedded {result["embedded"]} of {result["asked"]} entity texts in {result["totalMs"]} ms: wait {result["steps"]!["waitMs"]} ms, query {result["steps"]!["queryMs"]} ms, embed {result["steps"]!["embedMs"]} ms, send {result["steps"]!["sendMs"]} ms"
              + ((result["refused"] as JsonArray)?.Count is int count and > 0 ? $"; {count} refused, the first {result["refused"]![0]}" : string.Empty)
            : $"Embedding entity texts failed at {result["failure"]?["step"]} after {result["totalMs"]} ms: {result["failure"]?["message"]}";

    // A failure is ERROR and texts refused WARN, so the Errors filter and a watched-jobs widget see an outage; a clean call stays INFO.
    public static string TimingsLevel(JsonObject result)
        => result["ok"]?.GetValue<bool>() != true ? maas.Data.LogLevels.Error
            : (result["refused"] as JsonArray)?.Count > 0 ? maas.Data.LogLevels.Warn
            : maas.Data.LogLevels.Info;

    private static JsonObject Done(int asked, int embedded, IReadOnlyList<string> refused, long landedMs, long queriedMs, long embeddedMs, Stopwatch clock)
    {
        long total = clock.ElapsedMilliseconds;
        return new JsonObject
        {
            ["ok"] = true,
            ["asked"] = asked,
            ["embedded"] = embedded,
            ["refused"] = new JsonArray(refused.Select(reason => (JsonNode?)reason).ToArray()),
            ["steps"] = new JsonObject
            {
                ["waitMs"] = landedMs,
                ["queryMs"] = queriedMs - landedMs,
                ["embedMs"] = embeddedMs - queriedMs,
                ["sendMs"] = total - embeddedMs,
            },
            ["totalMs"] = total,
        };
    }

    private static JsonObject Failed(string step, string message, Stopwatch clock)
        => new()
        {
            ["ok"] = false,
            ["failure"] = new JsonObject { ["step"] = step, ["message"] = message },
            ["totalMs"] = clock.ElapsedMilliseconds,
        };
}
