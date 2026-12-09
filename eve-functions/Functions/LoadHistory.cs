using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using ThreadModes = maas.Providers.ThreadModes;
using TranscribeOutcome = maas.Providers.TranscribeOutcome;

namespace maas.Functions;

// Where load_history got to: how many exchanges are in Transcripts, of how many, the last one's turn id, and why it stopped if it failed.
// Waiting is a kept history every exchange of which was sent but not all of which has landed, so the copy waits for the next call.
public sealed record HistoryLoaded(int Loaded, int Total, int Sessions, string UserId, string LastTurnId, string Failure, bool Skipped = false, bool Waiting = false, int Missing = 0, IReadOnlyList<string>? MissingIds = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Finished => Failure.Length == 0 && (Skipped || (Loaded >= Total && !Waiting));
}

// load_history: receives the trial, the question read for it and how far an earlier call got; writes the next slice of its LongMemEval sessions
// into Transcripts as the question's own user at the benchmark's dates, and returns where it got to. Ephemeral loads nothing, because it reads no memory.
// eve-documentation/DECISIONS.md#decision-run-evaluation-orchestrates-pieces-that-know-no-trial-tables
public sealed class LoadHistory
{
    // How many exchanges one call loads; a longer history is loaded over several calls, each picking up where the last stopped.
    public const int ExchangesPerCall = 20;

    // How long a history whose every exchange was sent may wait for them to land in Transcripts; a row lands some seconds after it is sent, so
    // ten minutes without it means it was lost on the way or refused, rather than a load waiting hours on a row that will never land.
    public static readonly TimeSpan LandingWait = TimeSpan.FromMinutes(10);

    // How many of the missing turns' ids the failure names, enough to look them up in EventHubRecords without a wall of ids.
    public const int MissingIdsNamed = 3;

    // The step's failure once the wait is over, naming how many exchanges never landed, a few of their turn ids, and where to look for each way
    // a row can be lost: never reaching EventHubRecords, or reaching it and not Transcripts; null while it may still wait.
    public static string? WaitFailure(DateTimeOffset waitingSince, DateTimeOffset now, int missing, int total, IReadOnlyList<string>? missingIds = null)
        => now - waitingSince < LandingWait
            ? null
            : $"{missing} of {total} history exchanges were sent and are not in Transcripts after {LandingWait.TotalMinutes:0} minutes"
              + (missingIds is { Count: > 0 } ? $": {string.Join(", ", missingIds.Take(MissingIdsNamed))}{(missingIds.Count > MissingIdsNamed ? ", …" : string.Empty)}" : string.Empty)
              + "; in EventHubRecords and not Transcripts means Transcripts' update policy dropped it, in neither means it was lost before Data Explorer";

    private readonly Func<TurnRecord, CancellationToken, Task<TranscribeOutcome>>? _recordTurn;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<double>?>>? _embed;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<string>>>? _readIds;
    private readonly Func<string, CancellationToken, Task>? _command;

    // With a way to read ids and to run a command, the history is embedded once into its kept user and copied into the trial's; without them,
    // as in a host with no Data Explorer, it is embedded into the trial's own user as it always was.
    public LoadHistory(
        Func<TurnRecord, CancellationToken, Task<TranscribeOutcome>>? recordTurn,
        Func<string, CancellationToken, Task<IReadOnlyList<double>?>>? embed,
        Func<string, CancellationToken, Task<IReadOnlyList<string>>>? readIds = null,
        Func<string, CancellationToken, Task>? command = null)
    {
        _recordTurn = recordTurn;
        _embed = embed;
        _readIds = readIds;
        _command = command;
    }

    // Ephemeral reads no memory, so there is nothing to load for it; a Threaded trial sends the history as the thread instead.
    public static bool Loads(string memoryType) => TurnMemoryTypes.Normalize(memoryType) != TurnMemoryTypes.None;

    public async Task<HistoryLoaded> LoadAsync(TrialRow trial, BenchmarkQuestion read, int stepNumber, int attempt, int alreadyLoaded, string lastTurnId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(trial);
        ArgumentNullException.ThrowIfNull(read);
        string questionId = read.Question.QuestionId;
        string userId = LongMemEvalHistory.UserIdFor(trial.TrialId, questionId);
        var exchanges = LongMemEvalHistory.Exchanges(read.Question, read.Turns);

        if (!Loads(trial.MemoryType))
            return new HistoryLoaded(0, exchanges.Count, read.Question.SessionCount, userId, string.Empty, string.Empty, Skipped: true);

        if (_recordTurn is null)
            return new HistoryLoaded(alreadyLoaded, exchanges.Count, read.Question.SessionCount, userId, lastTurnId, "the function app was built without a way to record turns, so the history cannot be loaded");

        if (_readIds is not null && _command is not null)
            return await LoadKeptAsync(trial, read, stepNumber, attempt, alreadyLoaded, exchanges, userId, cancellationToken).ConfigureAwait(false);

        int loaded = alreadyLoaded;
        foreach (var exchange in exchanges.Skip(loaded).Take(ExchangesPerCall))
        {
            var record = await HistoryRecordAsync(trial, stepNumber, attempt, questionId, exchange, userId, cancellationToken).ConfigureAwait(false);
            var outcome = await _recordTurn(record, cancellationToken).ConfigureAwait(false);
            if (!outcome.Recorded)
                return new HistoryLoaded(loaded, exchanges.Count, read.Question.SessionCount, userId, lastTurnId, $"history exchange {loaded + 1} of {exchanges.Count} was not recorded: {outcome.Error}");

            loaded++;
            lastTurnId = record.TurnId;
        }

        return new HistoryLoaded(loaded, exchanges.Count, read.Question.SessionCount, userId, lastTurnId, string.Empty);
    }

    // The trial's user already holding the history is done; else the kept user's missing exchanges are embedded, a slice a call, from where this
    // step got to; and once every kept exchange has landed, one command copies them into the trial's user.
    private async Task<HistoryLoaded> LoadKeptAsync(TrialRow trial, BenchmarkQuestion read, int stepNumber, int attempt, int alreadyLoaded,
        IReadOnlyList<LongMemEvalExchange> exchanges, string userId, CancellationToken cancellationToken)
    {
        string keptUserId = KeptHistory.UserIdFor(exchanges);
        int total = exchanges.Count;
        int sessions = read.Question.SessionCount;
        string lastTurnId = total == 0 ? string.Empty : KeptHistory.TrialIdOf(userId, KeptHistory.TurnIdFor(keptUserId, exchanges[^1]));

        if ((await _readIds!(KeptHistory.LandedQuery(userId), cancellationToken).ConfigureAwait(false)).Count >= total)
            return new HistoryLoaded(total, total, sessions, userId, lastTurnId, string.Empty);

        var landed = new HashSet<string>(await _readIds(KeptHistory.LandedQuery(keptUserId), cancellationToken).ConfigureAwait(false), StringComparer.Ordinal);
        int loaded = Math.Min(alreadyLoaded, total);
        int written = 0;
        while (loaded < total && written < ExchangesPerCall)
        {
            var exchange = exchanges[loaded];
            if (!landed.Contains(KeptHistory.TurnIdFor(keptUserId, exchange)))
            {
                var record = await KeptRecordAsync(trial, exchange, keptUserId, cancellationToken).ConfigureAwait(false);
                var outcome = await _recordTurn!(record, cancellationToken).ConfigureAwait(false);
                if (!outcome.Recorded)
                    return new HistoryLoaded(loaded, total, sessions, userId, string.Empty, $"history exchange {loaded + 1} of {total} was not recorded: {outcome.Error}");
                written++;
            }
            loaded++;
        }

        // Sent is not landed: the Event Hub writes in batches, so the copy waits until every kept exchange is in Transcripts.
        var missingIds = exchanges.Select(exchange => KeptHistory.TurnIdFor(keptUserId, exchange)).Where(id => !landed.Contains(id)).ToArray();
        if (loaded < total || written > 0 || missingIds.Length > 0)
            return new HistoryLoaded(loaded, total, sessions, userId, string.Empty, string.Empty, Waiting: loaded >= total, Missing: missingIds.Length, MissingIds: missingIds);

        await _command!(KeptHistory.CopyCommand(keptUserId, userId, new TrialOrigin(trial.TrialId, trial.EvaluationId, trial.EvaluationVersion, stepNumber, attempt, string.Empty)), cancellationToken).ConfigureAwait(false);
        // The kept turns' entity vectors go with them, so the trial's copy is not embedded a second time.
        await _command!(TranscriptEntities.CopyCommand(keptUserId, userId), cancellationToken).ConfigureAwait(false);
        return new HistoryLoaded(total, total, sessions, userId, lastTurnId, string.Empty);
    }

    // One exchange as the kept user's row: ids from the kept user alone, and no trial's origin, since every trial shares it.
    private async Task<TurnRecord> KeptRecordAsync(TrialRow trial, LongMemEvalExchange exchange, string keptUserId, CancellationToken cancellationToken)
        => await HistoryRecordAsync(trial, 0, 0, string.Empty, exchange, keptUserId, cancellationToken).ConfigureAwait(false) with
        {
            ConversationId = KeptHistory.ConversationIdFor(keptUserId, exchange),
            ExchangeId = KeptHistory.ExchangeIdFor(keptUserId, exchange),
            TurnId = KeptHistory.TurnIdFor(keptUserId, exchange),
            PreviousTurnId = KeptHistory.PreviousTurnIdFor(keptUserId, exchange),
            Test = null
        };

    // One history exchange as a Transcripts row: the benchmark's user turn as the prompt and its assistant turn, word for word, as the response.
    private async Task<TurnRecord> HistoryRecordAsync(TrialRow trial, int stepNumber, int attempt, string questionId, LongMemEvalExchange exchange, string userId, CancellationToken cancellationToken)
    {

        JsonNode? promptEmbedding = null;
        if (_embed is not null && exchange.Prompt.Trim().Length > 0)
        {
            try
            {
                if (await _embed(exchange.Prompt, cancellationToken).ConfigureAwait(false) is { Count: > 0 } vector)
                    promptEmbedding = new JsonArray(vector.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Recall still finds the turn by its response and its nouns, as it does any turn whose prompt could not be embedded.
                promptEmbedding = null;
            }
        }

        return HistoryRecord(trial, stepNumber, attempt, questionId, exchange, userId, promptEmbedding);
    }

    // The row both ways of loading a history write, load_history's and copy_benchmark_questions', so a question's turns are the same either way;
    // a null embedding is one Data Explorer fills as the row lands.
    public static TurnRecord HistoryRecord(TrialRow trial, int stepNumber, int attempt, string questionId, LongMemEvalExchange exchange, string userId, JsonNode? promptEmbedding)
    {
        ArgumentNullException.ThrowIfNull(trial);
        ArgumentNullException.ThrowIfNull(exchange);
        string number = exchange.ExchangeNumber.ToString(CultureInfo.InvariantCulture);
        string sessionId = LongMemEvalHistory.StableId(trial.TrialId, questionId, "session", exchange.SessionKey);
        return new TurnRecord
        {
            Timestamp = exchange.Time.ToString("O", CultureInfo.InvariantCulture),
            ConversationId = LongMemEvalHistory.StableId(trial.TrialId, questionId, "conversation", exchange.SessionKey),
            ExchangeId = LongMemEvalHistory.StableId(trial.TrialId, questionId, "exchange", exchange.SessionKey, number),
            TurnId = LongMemEvalHistory.StableId(trial.TrialId, questionId, "turn", exchange.SessionKey, number),
            PreviousTurnId = exchange.ExchangeNumber > 1
                ? LongMemEvalHistory.StableId(trial.TrialId, questionId, "turn", exchange.SessionKey, (exchange.ExchangeNumber - 1).ToString(CultureInfo.InvariantCulture))
                : string.Empty,
            Channel = CostChannels.Automated,
            Source = trial.Source,
            TranscribedBy = TurnEntryPoints.TranscribedBy,
            UserId = userId,
            UserDisplayName = AutomatedPersona.UserDisplayName,
            Prompt = exchange.Prompt,
            PromptEmbedding = promptEmbedding,
            PackedPrompt = exchange.Prompt,
            Response = exchange.Response,
            Model = LongMemEvalHistory.HistoryModel,
            Provider = LongMemEvalHistory.HistoryProvider,
            Memory = $"loaded from LongMemEval, session {exchange.SessionId} dated {exchange.SessionDate}, as the benchmark wrote it; MaaS did not answer it",
            Delivery = new TurnDelivery(false, exchange.Response.Length, "no voice: a benchmark history turn is loaded, not said", 0, 0, "loaded by load_history"),
            Test = new TrialOrigin(trial.TrialId, trial.EvaluationId, trial.EvaluationVersion, stepNumber, attempt, sessionId),
            Thread = ThreadModes.Unthreaded
        };
    }
}
