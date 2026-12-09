using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using TranscribeOutcome = maas.Providers.TranscribeOutcome;

namespace maas.Functions;

// copy_benchmark_questions: receives the trial, the set and a question it asks, and how many of the question's exchanges an earlier call sent;
// sends every staged exchange not yet in Transcripts through send_event at once, as the question's own user at the benchmark's dates, and
// returns where it got to; each is embedded before it is sent and its entities found as it lands, and once all have landed embed_entity_vectors
// gives the question's nouns and places their vectors, before the question is asked.
// eve-documentation/DECISIONS.md#decision-a-benchmark-is-staged-once-and-copied-on-demand
public sealed class CopyBenchmarkQuestions
{
    // How many exchanges are sent at once: enough that a question's history goes in one wave, few enough not to crowd the function app's sockets.
    public const int SendsAtOnce = 16;

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _readRows;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<string>>> _readIds;
    private readonly Func<TurnRecord, CancellationToken, Task<TranscribeOutcome>> _sendEvent;
    private readonly Func<string, CancellationToken, Task<System.Text.Json.Nodes.JsonObject>>? _embedEntityVectors;

    public CopyBenchmarkQuestions(
        Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> readRows,
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> readIds,
        Func<TurnRecord, CancellationToken, Task<TranscribeOutcome>> sendEvent,
        Func<string, CancellationToken, Task<System.Text.Json.Nodes.JsonObject>>? embedEntityVectors = null)
    {
        _readRows = readRows ?? throw new ArgumentNullException(nameof(readRows));
        _readIds = readIds ?? throw new ArgumentNullException(nameof(readIds));
        _sendEvent = sendEvent ?? throw new ArgumentNullException(nameof(sendEvent));
        _embedEntityVectors = embedEntityVectors;
    }

    public async Task<HistoryLoaded> CopyAsync(TrialRow trial, string flavorId, string questionId, int stepNumber, int attempt, int alreadySent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(trial);
        string userId = LongMemEvalHistory.UserIdFor(trial.TrialId, questionId);
        var exchanges = StagedBenchmarkTurns.ReadExchanges(await _readRows(StagedBenchmarkTurns.ExchangesQuery(flavorId, questionId), cancellationToken).ConfigureAwait(false));
        int sessions = exchanges.Select(exchange => exchange.SessionNumber).Distinct().Count();

        if (!LoadHistory.Loads(trial.MemoryType))
            return new HistoryLoaded(0, exchanges.Count, sessions, userId, string.Empty, string.Empty, Skipped: true);

        if (exchanges.Count == 0)
            return new HistoryLoaded(0, 0, 0, userId, string.Empty,
                $"question {questionId} of {flavorId} is not staged in {EveTables.StagedBenchmarkTurns}; press Stage for the set on Benchmarks");

        var records = exchanges.Select(exchange => LoadHistory.HistoryRecord(trial, stepNumber, attempt, questionId, exchange, userId, promptEmbedding: null)).ToArray();
        string lastTurnId = records[^1].TurnId;
        var landed = new HashSet<string>(await _readIds(KeptHistory.LandedQuery(userId), cancellationToken).ConfigureAwait(false), StringComparer.Ordinal);
        int missing = records.Count(record => !landed.Contains(record.TurnId));

        if (missing == 0)
        {
            // A history already landed finds nothing left to embed, so a reused question costs one query here.
            if (_embedEntityVectors is not null
                && await _embedEntityVectors(userId, cancellationToken).ConfigureAwait(false) is { } vectors
                && vectors["ok"]?.GetValue<bool>() != true)
                return new HistoryLoaded(0, records.Length, sessions, userId, string.Empty,
                    $"the history landed but its nouns and places were not embedded: {vectors["failure"]?["message"]}");
            return new HistoryLoaded(records.Length, records.Length, sessions, userId, lastTurnId, string.Empty);
        }

        // Sent once, by the first call; later calls only wait, since the hub's sender never retries and a turn sent twice would be recalled twice.
        if (alreadySent >= records.Length)
            return new HistoryLoaded(records.Length, records.Length, sessions, userId, string.Empty, string.Empty, Waiting: true, Missing: missing);

        var failures = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(records.Where(record => !landed.Contains(record.TurnId)),
            new ParallelOptions { MaxDegreeOfParallelism = SendsAtOnce, CancellationToken = cancellationToken },
            async (record, token) =>
            {
                var outcome = await _sendEvent(record, token).ConfigureAwait(false);
                if (!outcome.Recorded)
                    failures.Add($"turn {record.TurnId}: {outcome.Error}");
            }).ConfigureAwait(false);

        if (!failures.IsEmpty)
            return new HistoryLoaded(0, records.Length, sessions, userId, string.Empty,
                $"{failures.Count} of {missing} history exchanges were not sent through send_event; the first: {failures.First()}");

        return new HistoryLoaded(records.Length, records.Length, sessions, userId, string.Empty, string.Empty, Waiting: true, Missing: missing);
    }
}
