using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Producer;

namespace maas.Data;

// send_event, private: the one way a record reaches the records hub, compiled into the desktop and the function app alike, each sending under
// its own identity and never a key. Data Explorer routes each record by its RecordKind:
// decision-records-reach-data-explorer-through-an-event-hub.
public sealed class SendEvent : IAsyncDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = null
    };

    // These names must match the update policies in DataExplorerTables exactly, or a record silently reaches no table.
    public const string RecordKindField = "RecordKind";

    // The one hub every record goes through, and the kind each record is stamped with, which its table's update policy takes.
    public const string RecordsHubName = "records";
    public const string TranscriptKind = "transcript";
    public const string LogKind = "log";
    public const string CostKind = "cost";
    public const string TurnConfigurationKind = "turnconfiguration";
    public const string JudgmentKind = "judgment";
    public const string ReportKind = "report";
    public const string EntityVectorKind = "entityvector";
    public const string PackedPromptKind = "packedprompt";
    public const string ChunkKind = "chunk";
    // What somebody just said, for embed_turn to keep before it is answered; Data Explorer routes no table from it.
    public const string PromptKind = "prompt";
    public const string SummaryKind = "summary";
    public const string GoldChunkKind = "goldchunk";
    public const string GoldComparisonKind = "goldcomparison";
    public const string SilverChunkKind = "silverchunk";
    // A turn whose Bronze was just kept, with that Bronze, for follow_bronze; Data Explorer routes no table from it.
    public const string BronzeLandedKind = "bronzelanded";
    public const string SilverQuarantineKind = "silverquarantine";
    public const string PhotoKind = "photo";
    public const string NodeVerdictKind = "nodeverdict";
    public const string BronzeNodeKind = "bronzenode";
    public const string BronzeEdgeKind = "bronzeedge";
    public const string SilverNodeKind = "silvernode";
    public const string SilverEdgeKind = "silveredge";
    public const string GoldNodeKind = "goldnode";
    public const string GoldEdgeKind = "goldedge";
    public const string PromptStepKind = "promptstep";

    // embed_turn's own reading of the hub, beside Data Explorer's, and the setting prefix its trigger connects by, EmbedTurnRecords__fullyQualifiedNamespace,
    // so it reads as the function app's identity with no key; Deploy All declares both.
    public const string EmbedTurnConsumerGroup = "embedturn";
    // follow_bronze's own reading of it, so making Silver never holds up the next turn.
    public const string FollowBronzeConsumerGroup = "followbronze";
    public const string EmbedTurnConnection = "EmbedTurnRecords";

    // The hub a lexicon tool sends its job to and run_lexicon_job reads, on the same namespace and connection, so a step that outlasts any call
    // runs on a trigger the app already holds. decision-a-lexicon-step-runs-from-its-own-event-hub
    public const string LexiconJobsHubName = "lexicon-jobs";

    // The benchmark tools' hub, read by run_benchmark_job, on the same namespace and connection for the same reason.
    public const string BenchmarkJobsHubName = "benchmark-jobs";

    // The app settings that name each hub, which the triggers read as %setting% so one build serves any instance.
    public const string RecordsHubSetting = "EVENT_HUB_NAME";
    public const string LexiconJobsHubSetting = "LEXICON_JOBS_HUB_NAME";
    public const string BenchmarkJobsHubSetting = "BENCHMARK_JOBS_HUB_NAME";

    // A hub's name in an instance: as it is for the instance that owns the namespace, its own prefix before it for one sharing it.
    // decision-a-test-instance-shares-prods-billed-parents
    public static string HubIn(string hub, string? sharingPrefix) => string.IsNullOrWhiteSpace(sharingPrefix) ? hub : $"{sharingPrefix.Trim()}-{hub}";

    // One row as the bytes of one event, its kind stamped so its table's update policy takes it.
    public static byte[] Encode(object row, string kind)
        => Encoding.UTF8.GetBytes(Stamp(JsonSerializer.SerializeToNode(row, SerializerOptions), kind)?.ToJsonString() ?? "{}");

    private static JsonNode? Stamp(JsonNode? row, string kind)
    {
        if (row is JsonObject obj)
            obj[RecordKindField] = kind;

        return row;
    }

    private readonly Lazy<EventHubProducerClient> _producer;
    private readonly Func<string> _fullyQualifiedNamespace;
    private readonly Func<string> _eventHubName;

    private SendEvent(Func<string> fullyQualifiedNamespace, Func<string> eventHubName, TokenCredential credential, EventHubProducerClientOptions options)
    {
        _fullyQualifiedNamespace = fullyQualifiedNamespace;
        _eventHubName = eventHubName;
        _producer = new Lazy<EventHubProducerClient>(() => new EventHubProducerClient(fullyQualifiedNamespace(), eventHubName(), credential, options));
    }

    // The desktop's: an address it composed, checked now, and the SDK's own retries, since a log line sent twice is only noise.
    public SendEvent(TokenCredential credential, string fullyQualifiedNamespace, string eventHubName)
        : this(Checked(fullyQualifiedNamespace, "An Event Hubs namespace is required.", nameof(fullyQualifiedNamespace)),
               Checked(eventHubName, "An event hub name is required.", nameof(eventHubName)),
               credential ?? throw new ArgumentNullException(nameof(credential)),
               new EventHubProducerClientOptions())
    {
    }

    // The function app's: read from its settings on first send, so a missing setting fails the call that needs it and not the app's start, and
    // never retried, since a duplicated row would be a duplicated turn in recall or a call charged twice.
    public static SendEvent WithoutRetries(TokenCredential credential, Func<string> fullyQualifiedNamespace, Func<string> eventHubName, TimeSpan tryTimeout)
    {
        ArgumentNullException.ThrowIfNull(credential);
        return new SendEvent(fullyQualifiedNamespace, eventHubName, credential, new EventHubProducerClientOptions
        {
            RetryOptions = new EventHubsRetryOptions { MaximumRetries = 0, TryTimeout = tryTimeout },
        });
    }

    private static Func<string> Checked(string value, string message, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException(message, name);
        return () => value;
    }

    public string FullyQualifiedNamespace => _fullyQualifiedNamespace();

    public string EventHubName => _eventHubName();

    // Rows of one kind, each its own event, so an array never ingests as one malformed row.
    public Task SendAsync<T>(string kind, IReadOnlyList<T> rows, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var bodies = new byte[rows.Count][];
        for (int index = 0; index < rows.Count; index++)
            bodies[index] = Encode(rows[index]!, kind);
        return SendAsync(bodies, cancellationToken);
    }

    public Task SendAsync(byte[] body, CancellationToken cancellationToken) => SendAsync([body], cancellationToken);

    // Records already stamped, in as few batches as the hub's message limit allows: a turn's entities with forty new vectors came to 2.5 MB and
    // were refused whole.
    public async Task SendAsync(IReadOnlyList<byte[]> bodies, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bodies);
        if (bodies.Count == 0)
            return;
        var batch = await _producer.Value.CreateBatchAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var body in bodies)
            {
                var row = new EventData(body) { ContentType = "application/json" };
                if (batch.TryAdd(row))
                    continue;
                if (batch.Count > 0)
                {
                    await _producer.Value.SendAsync(batch, cancellationToken).ConfigureAwait(false);
                    batch.Dispose();
                    batch = await _producer.Value.CreateBatchAsync(cancellationToken).ConfigureAwait(false);
                    if (batch.TryAdd(row))
                        continue;
                }
                throw new InvalidOperationException($"One record of {body.Length:N0} bytes is larger than the Event Hub takes in a message.");
            }
            if (batch.Count > 0)
                await _producer.Value.SendAsync(batch, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            batch.Dispose();
        }
    }

    // Records that mean something only together, in one batch, which the hub takes or refuses whole; false, with nothing sent, when one batch can't hold them.
    public async Task<bool> SendWholeAsync(IReadOnlyList<byte[]> bodies, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bodies);
        if (bodies.Count == 0)
            return true;
        using var batch = await _producer.Value.CreateBatchAsync(cancellationToken).ConfigureAwait(false);
        if (!HoldsAll(batch, bodies))
            return false;
        await _producer.Value.SendAsync(batch, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public static bool HoldsAll(EventDataBatch batch, IReadOnlyList<byte[]> bodies)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(bodies);
        foreach (var body in bodies)
            if (!batch.TryAdd(new EventData(body) { ContentType = "application/json" }))
                return false;
        return true;
    }

    // Opens the link under the identity and reads the hub's properties, sending nothing, so a refused identity fails here rather than on a send.
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
        => await _producer.Value.GetEventHubPropertiesAsync(cancellationToken).ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        if (_producer.IsValueCreated)
            await _producer.Value.DisposeAsync().ConfigureAwait(false);
    }
}
