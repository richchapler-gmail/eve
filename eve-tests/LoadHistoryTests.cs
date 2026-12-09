using maas.Functions;
using maas.Data;
using maas.Providers;
using Xunit;

namespace maas.Tests;

// load_history on its own: a slice of the question's sessions into Transcripts per call, picking up where the last stopped, and nothing for Ephemeral.
public sealed class LoadHistoryTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 7, 15, 0, 0, TimeSpan.Zero);

    private static BenchmarkQuestion Question(int exchanges)
        => new(
            new LongMemEvalQuestion("oracle", "q1", "temporal-reasoning", false, "How many days ago did I adopt Rex?", "10 days", "2023/05/30 (Tue) 10:00",
                ["s1"], ["2023/05/20 (Sat) 09:00"], ["q1-k1"], ["s1"], exchanges * 2),
            new Dictionary<string, IReadOnlyList<LongMemEvalTurn>>
            {
                ["q1-k1"] = Enumerable.Range(0, exchanges * 2)
                    .Select(index => new LongMemEvalTurn(index, index % 2 == 0 ? "user" : "assistant", index == 0 ? "I adopted a dog named Rex." : $"turn {index}", index == 0))
                    .ToArray()
            });

    private static TrialRow Trial(MemoryParameter memory)
        => TrialRequests.Queued(new Evaluation { Id = "tc-lme", Version = 1, Name = "LongMemEval", Model = "Sonnet" }, "tr-1", "claude-sonnet-5-5", "Alex", "1.2026.1105.2056", "America/Chicago", Start)
            with { MemoryType = EvaluationWords.MemoryType(memory), Source = "WORKSTATION" };

    private static (LoadHistory Piece, List<TurnRecord> Recorded) Piece(Func<TurnRecord, bool>? recorded = null)
    {
        var records = new List<TurnRecord>();
        return (new LoadHistory((record, _) =>
        {
            records.Add(record);
            return Task.FromResult(recorded is null || recorded(record)
                ? TranscribeOutcome.Sent(record.TurnId, record.Prompt.Length, record.Response.Length, 100)
                : TranscribeOutcome.Failed("Event Hubs refused it"));
        }, null), records);
    }

    // One call loads one slice under the question's user and says more remain, so a long history never overruns a single call.
    [Fact]
    public async Task AFirstCallLoadsOneSliceAndSaysMoreRemain()
    {
        var (piece, recorded) = Piece();
        var loaded = await piece.LoadAsync(Trial(MemoryParameter.Persistent), Question(LoadHistory.ExchangesPerCall + 5), 1, 1, 0, string.Empty, CancellationToken.None);

        Assert.Equal((LoadHistory.ExchangesPerCall, LoadHistory.ExchangesPerCall + 5, false), (loaded.Loaded, loaded.Total, loaded.Finished));
        Assert.Equal(recorded[^1].TurnId, loaded.LastTurnId);
        Assert.All(recorded, record => Assert.Equal(loaded.UserId, record.UserId));
    }

    // A later call starts where the last stopped and finishes, so no exchange is loaded twice or skipped.
    [Fact]
    public async Task ALaterCallPicksUpWhereTheLastStoppedAndFinishes()
    {
        var (piece, recorded) = Piece();
        var loaded = await piece.LoadAsync(Trial(MemoryParameter.Persistent), Question(LoadHistory.ExchangesPerCall + 5), 1, 1, LoadHistory.ExchangesPerCall, "earlier-turn", CancellationToken.None);

        Assert.Equal((5, LoadHistory.ExchangesPerCall + 5, true), (recorded.Count, loaded.Loaded, loaded.Finished));
    }

    // Ephemeral reads no memory, so nothing is written for it.
    [Fact]
    public async Task EphemeralLoadsNothing()
    {
        var (piece, recorded) = Piece();
        var loaded = await piece.LoadAsync(Trial(MemoryParameter.None), Question(3), 1, 1, 0, string.Empty, CancellationToken.None);

        Assert.Empty(recorded);
        Assert.True(loaded.Skipped);
        Assert.True(loaded.Finished);
    }

    // The third exchange is refused: two are in Transcripts, and the failure names the third.
    [Fact]
    public async Task AnExchangeTranscribeRefusesStopsTheLoadAndSaysWhich()
    {
        int calls = 0;
        var (piece, _) = Piece(_ => ++calls != 3);
        var loaded = await piece.LoadAsync(Trial(MemoryParameter.Persistent), Question(5), 1, 1, 0, string.Empty, CancellationToken.None);

        Assert.Equal((2, false), (loaded.Loaded, loaded.Finished));
        Assert.Equal("history exchange 3 of 5 was not recorded: Event Hubs refused it", loaded.Failure);
    }

    // A function app built without a sender says it cannot load the history, rather than reporting an empty load as success.
    [Fact]
    public async Task WithoutAWayToRecordItSaysSo()
    {
        var loaded = await new LoadHistory(null, null).LoadAsync(Trial(MemoryParameter.Persistent), Question(2), 1, 1, 0, string.Empty, CancellationToken.None);

        Assert.Equal("the function app was built without a way to record turns, so the history cannot be loaded", loaded.Failure);
    }

    // Each exchange is the benchmark's words in Transcripts, dated as the benchmark dates it, and says load_history loaded it.
    [Fact]
    public async Task AnExchangeIsRecordedAsTheBenchmarkWroteItAtItsDate()
    {
        var (piece, recorded) = Piece();
        await piece.LoadAsync(Trial(MemoryParameter.Persistent), Question(1), 1, 1, 0, string.Empty, CancellationToken.None);

        var first = Assert.Single(recorded);
        Assert.Equal(("I adopted a dog named Rex.", "turn 1", "loaded by load_history"), (first.Prompt, first.Response, first.Delivery.Detail));
        Assert.StartsWith("2023-05-20", first.Timestamp, StringComparison.Ordinal);
    }

    // Each exchange records the one before it in its session, so recall reaches the pair before by id; a session's first records none.
    [Fact]
    public async Task EachExchangeRecordsTheOneBeforeItInItsSession()
    {
        var (piece, recorded) = Piece();
        await piece.LoadAsync(Trial(MemoryParameter.Persistent), Question(3), 1, 1, 0, string.Empty, CancellationToken.None);

        Assert.Equal(new[] { string.Empty, recorded[0].TurnId, recorded[1].TurnId }, recorded.Select(record => record.PreviousTurnId));
    }

    // ---- a kept history, embedded once and copied ----

    // A load with Data Explorer in reach: the ids each user holds, set by the test, and the commands it was asked to run.
    private static (LoadHistory Piece, List<TurnRecord> Recorded, List<string> Commands) KeptPiece(Func<string, IReadOnlyList<string>> held)
    {
        var records = new List<TurnRecord>();
        var commands = new List<string>();
        var piece = new LoadHistory(
            (record, _) =>
            {
                records.Add(record);
                return Task.FromResult(TranscribeOutcome.Sent(record.TurnId, record.Prompt.Length, record.Response.Length, 100));
            },
            null,
            (query, _) => Task.FromResult(held(query)),
            (command, _) =>
            {
                commands.Add(command);
                return Task.CompletedTask;
            });
        return (piece, records, commands);
    }

    private static IReadOnlyList<string> KeptIds(BenchmarkQuestion question, int landed)
    {
        var exchanges = LongMemEvalHistory.Exchanges(question.Question, question.Turns);
        string kept = KeptHistory.UserIdFor(exchanges);
        return exchanges.Take(landed).Select(exchange => KeptHistory.TurnIdFor(kept, exchange)).ToArray();
    }

    // The first trial of a conversation embeds a slice into the kept user, with no trial's origin on it, and copies nothing yet.
    [Fact]
    public async Task TheFirstTrialEmbedsTheHistoryIntoItsKeptUser()
    {
        var question = Question(LoadHistory.ExchangesPerCall + 5);
        var (piece, recorded, commands) = KeptPiece(_ => []);
        var loaded = await piece.LoadAsync(Trial(MemoryParameter.Persistent), question, 1, 1, 0, string.Empty, CancellationToken.None);

        Assert.Equal((LoadHistory.ExchangesPerCall, false), (loaded.Loaded, loaded.Finished));
        Assert.All(recorded, record => Assert.StartsWith(KeptHistory.UserPrefix, record.UserId, StringComparison.Ordinal));
        Assert.All(recorded, record => Assert.Null(record.Test));
        Assert.Empty(commands);
    }

    // Every kept exchange landed: no exchange is embedded again, one command copies them into the trial's user, and the step is done.
    [Fact]
    public async Task ALaterTrialCopiesTheKeptHistoryWithoutEmbeddingIt()
    {
        var question = Question(3);
        string trialUser = LongMemEvalHistory.UserIdFor("tr-1", "q1");
        var (piece, recorded, commands) = KeptPiece(query => query.Contains(KeptHistory.UserPrefix, StringComparison.Ordinal) ? KeptIds(question, 3) : []);
        var loaded = await piece.LoadAsync(Trial(MemoryParameter.Persistent), question, 1, 1, 0, string.Empty, CancellationToken.None);

        Assert.Empty(recorded);
        Assert.Equal(2, commands.Count);
        Assert.StartsWith(".set-or-append Transcripts", commands[0], StringComparison.Ordinal);
        Assert.Equal(TranscriptEntities.CopyCommand(KeptHistory.UserIdFor(LongMemEvalHistory.Exchanges(question.Question, question.Turns)), trialUser), commands[1]);
        Assert.True(loaded.Finished);
        Assert.Equal(KeptHistory.TrialIdOf(trialUser, KeptIds(question, 3)[^1]), loaded.LastTurnId);
    }

    // Every exchange was sent but the last has not landed: the step waits rather than copying a history with a hole in it.
    [Fact]
    public async Task TheCopyWaitsUntilEveryKeptExchangeHasLanded()
    {
        var question = Question(3);
        var (piece, recorded, commands) = KeptPiece(query => query.Contains(KeptHistory.UserPrefix, StringComparison.Ordinal) ? KeptIds(question, 2) : []);
        var loaded = await piece.LoadAsync(Trial(MemoryParameter.Persistent), question, 1, 1, 3, string.Empty, CancellationToken.None);

        Assert.Empty(recorded);
        Assert.Empty(commands);
        Assert.Equal((true, false), (loaded.Waiting, loaded.Finished));
        Assert.Equal(1, loaded.Missing);
    }

    // A history whose every exchange was sent waits for them to land, and fails once the wait is over rather than waiting forever.
    [Theory]
    [InlineData(0, false, "just started waiting")]
    [InlineData(9, false, "inside the wait")]
    [InlineData(10, true, "the wait is over")]
    [InlineData(160, true, "Run 15's two and a half hours")]
    public void AHistoryThatNeverLandsFailsAfterTheWait(int minutesWaited, bool fails, string equivalenceClass)
    {
        var since = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        string? failure = LoadHistory.WaitFailure(since, since.AddMinutes(minutesWaited), 3, 40);

        Assert.True((failure is not null) == fails, equivalenceClass);
        if (failure is not null)
            Assert.StartsWith("3 of 40 history exchanges", failure);
    }

    // The trial's user already holds the whole history, as when the step is played again: nothing is embedded or copied twice.
    [Fact]
    public async Task ATrialThatAlreadyHoldsTheHistoryIsDone()
    {
        var question = Question(3);
        var (piece, recorded, commands) = KeptPiece(_ => ["a", "b", "c"]);
        var loaded = await piece.LoadAsync(Trial(MemoryParameter.Persistent), question, 1, 1, 0, string.Empty, CancellationToken.None);

        Assert.Empty(recorded);
        Assert.Empty(commands);
        Assert.True(loaded.Finished);
    }

    // The copy writes Transcripts' own columns in Transcripts' own order, or an append would put words in the wrong columns.
    [Fact]
    public void TheCopyWritesTranscriptsColumnsInOrder()
        => Assert.Equal(
            maas.Deploy.DataExplorerTables.TranscriptsSchema.Split(',').Select(column => column.Split(':')[0].Trim()),
            KeptHistory.CopiedColumns);

    // A copied turn and the turn before it keep naming each other, and a session's first turn still names none.
    [Theory]
    [InlineData("abc", "tr-1-q1-abc")] // a kept id, prefixed with the trial's user
    [InlineData("", "")] // a first turn's empty previous id stays empty
    public void ACopiedIdIsTheKeptIdUnderTheTrialsUser(string kept, string copied)
        => Assert.Equal(copied, KeptHistory.TrialIdOf("tr-1-q1", kept));

    // The same history is one kept user; a word changed is another, embedded afresh.
    [Fact]
    public void AChangedHistoryIsANewKeptUser()
    {
        var exchanges = LongMemEvalHistory.Exchanges(Question(2).Question, Question(2).Turns);
        var changed = exchanges.Select((exchange, index) => index == 0 ? exchange with { Prompt = exchange.Prompt + "!" } : exchange).ToArray();

        Assert.Equal(KeptHistory.UserIdFor(exchanges), KeptHistory.UserIdFor(exchanges.ToArray()));
        Assert.NotEqual(KeptHistory.UserIdFor(exchanges), KeptHistory.UserIdFor(changed));
    }

    // ---- copy_benchmark_questions: the staged rows sent through send_event ----

    // A question's staged rows as Data Explorer returns them, in ExchangesQuery's columns, from the same exchanges load_history makes.
    private static IReadOnlyList<KustoRow> Staged(IEnumerable<LongMemEvalExchange> exchanges)
    {
        var rows = new System.Text.Json.Nodes.JsonArray();
        foreach (var exchange in exchanges)
            rows.Add(new System.Text.Json.Nodes.JsonArray(exchange.SessionNumber, exchange.SessionId, exchange.SessionKey, exchange.SessionDate,
                exchange.SessionTime.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture), exchange.ExchangeNumber, exchange.Prompt, exchange.Response));
        var columns = new System.Text.Json.Nodes.JsonArray();
        foreach (var (name, type) in new[] { ("SessionNumber", "int"), ("SessionId", "string"), ("SessionKey", "string"), ("SessionDate", "string"), ("Timestamp", "datetime"),
                     ("ExchangeNumber", "int"), ("Prompt", "string"), ("Response", "string") })
            columns.Add(new System.Text.Json.Nodes.JsonObject { ["ColumnName"] = name, ["ColumnType"] = type });
        return KustoTable.Read(new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["TableKind"] = "PrimaryResult", ["Columns"] = columns, ["Rows"] = rows }).ToJsonString());
    }

    private static (CopyBenchmarkQuestions Piece, List<TurnRecord> Sent) Copier(IReadOnlyList<KustoRow> staged, IReadOnlyCollection<string>? landed = null, Func<TurnRecord, bool>? sends = null,
        Func<string, CancellationToken, Task<System.Text.Json.Nodes.JsonObject>>? embedEntityVectors = null)
    {
        var sent = new List<TurnRecord>();
        return (new CopyBenchmarkQuestions(
            (_, _) => Task.FromResult(staged),
            (_, _) => Task.FromResult<IReadOnlyList<string>>((landed ?? Array.Empty<string>()).ToArray()),
            (record, _) =>
            {
                lock (sent)
                    sent.Add(record);
                return Task.FromResult(sends is null || sends(record)
                    ? TranscribeOutcome.Sent(record.TurnId, record.Prompt.Length, record.Response.Length, 100)
                    : TranscribeOutcome.Failed("Event Hubs refused it"));
            }, embedEntityVectors), sent);
    }

    // The first call sends every exchange at once, with no vector of its own, since embed_turn embeds each off the hub as it does a chat turn.
    [Fact]
    public async Task TheCopySendsEveryStagedExchangeAtOnceAndWaitsForThemToLand()
    {
        var exchanges = LongMemEvalHistory.Exchanges(Question(LoadHistory.ExchangesPerCall + 5).Question, Question(LoadHistory.ExchangesPerCall + 5).Turns);
        var (piece, sent) = Copier(Staged(exchanges));

        var copied = await piece.CopyAsync(Trial(MemoryParameter.Persistent), "oracle", "q1", 1, 1, 0, CancellationToken.None);

        Assert.Equal((exchanges.Count, exchanges.Count, true, false), (sent.Count, copied.Loaded, copied.Waiting, copied.Finished));
        Assert.All(sent, record => Assert.Null(record.PromptEmbedding));
    }

    // The copy writes the turns load_history writes for the same question, so a trial asks the same history whichever loaded it.
    [Fact]
    public async Task TheCopyWritesTheTurnsLoadHistoryWrites()
    {
        var question = Question(3);
        var exchanges = LongMemEvalHistory.Exchanges(question.Question, question.Turns);
        var (copier, copiedTurns) = Copier(Staged(exchanges));
        var (loader, loadedTurns) = Piece();

        await copier.CopyAsync(Trial(MemoryParameter.Persistent), "oracle", "q1", 1, 1, 0, CancellationToken.None);
        await loader.LoadAsync(Trial(MemoryParameter.Persistent), question, 1, 1, 0, string.Empty, CancellationToken.None);

        Assert.Equal(loadedTurns.Select(turn => (turn.TurnId, turn.PreviousTurnId, turn.Timestamp, turn.UserId, turn.Prompt, turn.Response)),
            copiedTurns.OrderBy(turn => turn.Timestamp, StringComparer.Ordinal).Select(turn => (turn.TurnId, turn.PreviousTurnId, turn.Timestamp, turn.UserId, turn.Prompt, turn.Response)));
    }

    // A later call while the rows are still landing sends nothing again, since the hub's sender never retries and a turn sent twice is recalled twice.
    [Fact]
    public async Task ALaterCallWaitsWithoutSendingAgain()
    {
        var exchanges = LongMemEvalHistory.Exchanges(Question(4).Question, Question(4).Turns);
        var (piece, sent) = Copier(Staged(exchanges), landed: [LoadHistory.HistoryRecord(Trial(MemoryParameter.Persistent), 1, 1, "q1", exchanges[0], "tr-1-q1", null).TurnId]);

        var copied = await piece.CopyAsync(Trial(MemoryParameter.Persistent), "oracle", "q1", 1, 1, exchanges.Count, CancellationToken.None);

        Assert.Empty(sent);
        Assert.Equal((true, exchanges.Count - 1), (copied.Waiting, copied.Missing));
    }

    // Every exchange landed is the history loaded, naming its last turn, which the question then follows.
    [Fact]
    public async Task EveryExchangeLandedIsFinished()
    {
        var trial = Trial(MemoryParameter.Persistent);
        var exchanges = LongMemEvalHistory.Exchanges(Question(2).Question, Question(2).Turns);
        var ids = exchanges.Select(exchange => LoadHistory.HistoryRecord(trial, 1, 1, "q1", exchange, "tr-1-q1", null).TurnId).ToArray();
        var (piece, sent) = Copier(Staged(exchanges), landed: ids);

        var copied = await piece.CopyAsync(trial, "oracle", "q1", 1, 1, exchanges.Count, CancellationToken.None);

        Assert.Empty(sent);
        Assert.True(copied.Finished);
        Assert.Equal(ids[^1], copied.LastTurnId);
    }

    // A question not staged fails the step and says to stage it, since an evaluation never stages its own.
    [Fact]
    public async Task AQuestionNotStagedFailsAndSaysToStageIt()
    {
        var (piece, sent) = Copier(Staged([]));

        var copied = await piece.CopyAsync(Trial(MemoryParameter.Persistent), "oracle", "q1", 1, 1, 0, CancellationToken.None);

        Assert.Empty(sent);
        Assert.Contains("press Stage", copied.Failure, StringComparison.Ordinal);
    }

    // A landed history has its nouns and places embedded once, for the question's own user, before the question is asked.
    [Fact]
    public async Task ALandedHistoryHasItsEntitiesEmbeddedOnceForItsUser()
    {
        var trial = Trial(MemoryParameter.Persistent);
        var exchanges = LongMemEvalHistory.Exchanges(Question(2).Question, Question(2).Turns);
        var ids = exchanges.Select(exchange => LoadHistory.HistoryRecord(trial, 1, 1, "q1", exchange, "tr-1-q1", null).TurnId).ToArray();
        var asked = new List<string>();
        var (piece, _) = Copier(Staged(exchanges), landed: ids, embedEntityVectors: (userId, _) =>
        {
            asked.Add(userId);
            return Task.FromResult(new System.Text.Json.Nodes.JsonObject { ["ok"] = true });
        });

        var copied = await piece.CopyAsync(trial, "oracle", "q1", 1, 1, exchanges.Count, CancellationToken.None);

        Assert.True(copied.Finished);
        Assert.Equal(new[] { LongMemEvalHistory.UserIdFor(trial.TrialId, "q1") }, asked);
    }

    // A landed history whose entities could not be embedded fails the step with the reason, so a question is never scored on vectors it lacks.
    [Fact]
    public async Task AnEntityEmbeddingThatFailsFailsTheCopy()
    {
        var trial = Trial(MemoryParameter.Persistent);
        var exchanges = LongMemEvalHistory.Exchanges(Question(2).Question, Question(2).Turns);
        var ids = exchanges.Select(exchange => LoadHistory.HistoryRecord(trial, 1, 1, "q1", exchange, "tr-1-q1", null).TurnId).ToArray();
        var (piece, _) = Copier(Staged(exchanges), landed: ids, embedEntityVectors: (_, _) => Task.FromResult(new System.Text.Json.Nodes.JsonObject
        {
            ["ok"] = false,
            ["failure"] = new System.Text.Json.Nodes.JsonObject { ["step"] = "query", ["message"] = "Foundry answered 429" },
        }));

        var copied = await piece.CopyAsync(trial, "oracle", "q1", 1, 1, exchanges.Count, CancellationToken.None);

        Assert.False(copied.Finished);
        Assert.Contains("Foundry answered 429", copied.Failure, StringComparison.Ordinal);
    }

    // An exchange send_event refused fails the step and says how many, so a history is never asked with a hole in it.
    [Fact]
    public async Task ARefusedSendFailsTheCopy()
    {
        var exchanges = LongMemEvalHistory.Exchanges(Question(3).Question, Question(3).Turns);
        var (piece, _) = Copier(Staged(exchanges), sends: record => record.Prompt != exchanges[1].Prompt);

        var copied = await piece.CopyAsync(Trial(MemoryParameter.Persistent), "oracle", "q1", 1, 1, 0, CancellationToken.None);

        Assert.StartsWith($"1 of {exchanges.Count} history exchanges were not sent", copied.Failure, StringComparison.Ordinal);
    }

    // Ephemeral reads no memory, so nothing is copied for it.
    [Fact]
    public async Task EphemeralCopiesNothing()
    {
        var exchanges = LongMemEvalHistory.Exchanges(Question(2).Question, Question(2).Turns);
        var (piece, sent) = Copier(Staged(exchanges));

        var copied = await piece.CopyAsync(Trial(MemoryParameter.None), "oracle", "q1", 1, 1, 0, CancellationToken.None);

        Assert.Empty(sent);
        Assert.True(copied.Skipped);
    }

    // A history that never lands names a few missing turns and the two places to look, and says late or lost rather than refused.
    [Theory]
    [InlineData(5, null)] // still inside the wait: no failure yet
    [InlineData(11, "6 of 216 history exchanges were sent and are not in Transcripts after 10 minutes: t1, t2, t3, …; in EventHubRecords and not Transcripts means Transcripts' update policy dropped it, in neither means it was lost before Data Explorer")] // past the wait, more ids than it names
    public void A_history_that_never_lands_names_its_turns_and_where_to_look(int minutes, string? expected)
    {
        var since = new System.DateTimeOffset(2026, 12, 9, 21, 0, 0, System.TimeSpan.Zero);
        Assert.Equal(expected, LoadHistory.WaitFailure(since, since.AddMinutes(minutes), 6, 216, ["t1", "t2", "t3", "t4", "t5", "t6"]));
    }
}
