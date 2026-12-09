using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Providers;
using Xunit;

namespace maas.Tests;

// ONE RECORD, WHICHEVER CHANNEL THE TURN CAME IN ON, sent by one function after the answer has been
// delivered, so one query reads every channel and the record can say how delivery went.
public sealed class TurnRecordTests
{
    // ---- where a turn's time went: the Transcript tab's stage strip and each row's bar ---------------------------

    private static RecordedTurnTiming Turn() => new(
        6000,
        [
            new TimingSpan(TurnTimings.Analyze, "", 0, 1000),
            new TimingSpan(TurnTimings.Enrich, "", 1000, 2000),
            new TimingSpan(TurnTimings.Enrich, "recall", 1200, 900),
            new TimingSpan(TurnTimings.Submit, "", 3500, 2000),
            new TimingSpan(TurnTimings.Synthesize, "", 5500, 500),
            new TimingSpan(TurnTimings.Deliver, "", 6000, 3000)
        ]);

    private static string Frames(string[] columns, params JsonArray[] rows) => new JsonArray(
        new JsonObject { ["FrameType"] = "DataSetHeader" },
        new JsonObject
        {
            ["FrameType"] = "DataTable",
            ["TableKind"] = "PrimaryResult",
            ["Columns"] = new JsonArray(columns.Select(name => (JsonNode?)new JsonObject { ["ColumnName"] = name }).ToArray()),
            ["Rows"] = new JsonArray(rows.Select(row => (JsonNode?)row).ToArray())
        }).ToJsonString();

    // Summarize sends a turn again under its own ids and person, a millisecond later, so recall keeps the new row and nobody else owns it.
    [Fact]
    public void ATurnSentAgainKeepsItsIdsAndPersonAndComesAMillisecondLater()
    {
        var at = new DateTimeOffset(2026, 12, 4, 14, 15, 46, TimeSpan.Zero);
        var record = TurnRecord.SentAgain(at, "claude-b", "x1", "t1", "claude", "adoe", "Alex", "which dog?", string.Empty, "Rex", "sonnet", "1.2026");

        Assert.Equal(("claude-b", "x1", "t1", "claude", "adoe"), (record.ConversationId, record.ExchangeId, record.TurnId, record.Channel, record.UserId));
        Assert.Equal(at.AddMilliseconds(1), DateTimeOffset.Parse(record.Timestamp, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(TurnRecord.SentAgainBy, record.TranscribedBy);
    }

    // Where a turn's time went reads longest stage first, each with its seconds.
    [Fact]
    public void ATurnsBreakdownReadsLongestStageFirst()
    {
        Assert.Equal("Deliver 3.0 s · Enrich 2.0 s · Submit 2.0 s · Analyze 1.0 s · Synthesize 0.5 s", TurnTimingAnalysis.Breakdown(Turn()));
    }

    // A test turn recorded on the function app's clock, its stages minutes in, draws and totals from its first stage, as it happened.
    [Fact]
    public void ATurnRecordedOnTheWrongClockIsReadFromItsFirstStage()
    {
        var shifted = Turn() with
        {
            PromptToAnswerMs = 424_000 + 6000,
            Spans = Turn().Spans.Select(span => span with { StartMs = span.StartMs + 424_000 }).ToArray()
        };

        Assert.Equal(TurnTimingAnalysis.BarMs(Turn()), TurnTimingAnalysis.BarMs(shifted));
        Assert.Equal(6000, TurnTimingAnalysis.AnswerMs(shifted));
    }

    // The strip opens on the headline and the wait before the clock, then reads in the order a turn reaches each stage, the app's Pricing in its place
    // and each step beside its stage, whatever order Data Explorer returned them in.
    [Fact]
    public void TheStageStripReadsInTheOrderATurnRuns()
    {
        string frames = Frames(
            ["Stage", "Turns", "MedianMs", "P90Ms"],
            new JsonArray("Submit", 12, 2100.0, 3400.0),
            new JsonArray(TurnTimingAnalysis.PromptToAnswer, 12, 6200.0, 9100.0),
            new JsonArray("Analyze", 12, 900.0, 1500.0),
            new JsonArray("Deliver: silence", 4, 300.0, 700.0),
            new JsonArray(TurnTimings.Pricing, 5, 40.0, 90.0),
            new JsonArray("Submit: first word", 12, 1200.0, 3900.0),
            new JsonArray(TurnTimingAnalysis.BeforeTurnPause, 12, 3000.0, 3000.0),
            new JsonArray("Deliver", 12, 9000.0, 12000.0),
            new JsonArray("Enrich", 12, 1800.0, 2600.0));

        var stages = TurnTimingAnalysis.ReadStages(maas.Data.KustoTable.Read(frames));

        Assert.Equal(
            new[] { TurnTimingAnalysis.PromptToAnswer, TurnTimingAnalysis.BeforeTurnPause, "Analyze", "Enrich", "Submit", "Submit: first word", TurnTimings.Pricing, "Deliver", "Deliver: silence" },
            stages.Select(stage => stage.Stage));
        Assert.Equal(("6.2 s", "9.1 s", 12), (TurnTimingAnalysis.Seconds(stages[0].MedianMs), TurnTimingAnalysis.Seconds(stages[0].P90Ms), stages[0].Turns));
    }

    // A transcript row reads its spans and its source back from what the page query projects, and a turn without spans reads as no timings rather than failing.
    [Theory]
    [InlineData("[{\"Stage\":\"Analyze\",\"Step\":\"\",\"StartMs\":0,\"Ms\":800}]", 1)] // the spans as Transcribe wrote them
    [InlineData("", 0)]                                                                       // a turn recorded before timings existed
    [InlineData("not json", 0)]                                                               // a damaged value
    public void ATranscriptRowReadsItsSpans(string spans, int count)
    {
        string frames = Frames(
            ["Timestamp", "ExchangeId", "TurnId", "Prompt", "Response", "Channel", "Source", "PromptToAnswerMs", "TimingSpans"],
            new JsonArray("2026-10-23T23:00:00Z", "exchange-1", "turn-1", "Hi.", "Hello.", "windows", "WORKSTATION", 4200, spans));

        var row = Assert.Single(TranscriptStore.ParseExchanges(frames));

        Assert.Equal((count, (long?)4200, "windows", "WORKSTATION"), (row.Timing.Spans.Count, row.Timing.PromptToAnswerMs, row.Channel, row.Source));
    }

    // What a turn records before the clock and what Costs holds for the answer read back onto the row the tab draws.
    [Fact]
    public void ATranscriptRowReadsWhatCameBeforeTheClockAndItsTokens()
    {
        var timings = new TurnTimings(() => 0) { Before = new BeforeTheClock(3000, null, 15) };
        string before = timings.ToJson()["Before"]!.ToJsonString();

        string frames = Frames(
            ["Timestamp", "ExchangeId", "TurnId", "Prompt", "Response", "TimingSpans", "BeforeTheClock", "InputTokens", "CacheReadTokens", "OutputTokens"],
            new JsonArray("2026-10-23T23:00:00Z", "exchange-1", "turn-1", "Hi.", "Hello there.", "[]", before, 3210, 0, 80));

        var row = Assert.Single(TranscriptStore.ParseExchanges(frames));

        Assert.Equal(
            (new BeforeTheClock(3000, null, 15), (long?)3210, (long?)80, "Hello there."),
            (row.Timing.Before, row.Timing.InputTokens, row.Timing.OutputTokens, row.Timing.Response));
    }

    // The screen says "Analysis" where the record and the code say Analyze; every other stage is shown as recorded.
    [Theory]
    [InlineData("Analyze", "Analysis")]                      // the one stage renamed for the screen
    [InlineData("Submit: first word", "Submit: first word")] // a step line keeps its stage's name
    [InlineData("Analyze: x", "Analysis: x")]                // a step line under the renamed stage
    public void AStageIsShownByItsDisplayName(string recorded, string shown)
        => Assert.Equal(shown, TurnTimingAnalysis.DisplayLine(recorded));

    // The strip reads one channel or all of them; only a channel the tab offers becomes a filter, so nothing typed reaches the query.
    [Theory]
    [InlineData("", null)]                                                         // every channel
    [InlineData("telephone", null)]                                                // the phone, which the tab no longer offers
    [InlineData("windows", "| where tostring(Payload.Channel) == \"windows\"")]     // the app
    [InlineData("' or 1==1", null)]                                                // a value the tab never offers
    public void TheStageStripReadsTheChosenChannelInTheRange(string channel, string? filter)
    {
        string query = TurnTimingAnalysis.StagesQuery(30, channel);

        Assert.Empty(KustoReservedWords.ReservedNamesBound(query));
        Assert.Contains("ago(30d)", query);
        Assert.Contains("Role == 'Exchange'", query);
        Assert.Equal(filter is not null, query.Contains("Payload.Channel) ==", StringComparison.Ordinal));
        if (filter is not null)
            Assert.Contains(filter, query);
    }

    private const string InvokeUri =
        "https://evefunctionapp.azurewebsites.net/api/functions/send_event/invoke";

    private const string Accepted = """{"status":"Succeeded","output":{"ok":true,"turnId":"t","bytes":10}}""";

    // Stages are placed on one clock from the prompt, so two that ran together overlap rather than add up.
    [Fact]
    public void StagesThatRunTogetherOverlapOnTheTurnsClock()
    {
        long now = 0;
        var timings = new TurnTimings(() => now);

        long analyzeStart = timings.Now;
        now = 40;
        timings.End(TurnTimings.Analyze, analyzeStart);
        timings.Add(TurnTimings.Enrich, "embed prompt", 40, 300);
        timings.Add(TurnTimings.Enrich, "query prompt nouns", 40, 900);

        var spans = timings.Spans;
        Assert.Equal(new TimingSpan(TurnTimings.Analyze, string.Empty, 0, 40), spans[0]);
        Assert.Equal([40L, 40L], spans.Skip(1).Select(span => span.StartMs).ToArray());
    }

    // The answer reaches the person once; a later call is not a second arrival.
    [Fact]
    public void PromptToAnswerIsTheFirstTimeTheAnswerReachedThePerson()
    {
        long now = 1500;
        var timings = new TurnTimings(() => now);

        timings.AnswerReached();
        now = 9000;
        timings.AnswerReached();

        Assert.Equal(1500L, timings.PromptToAnswerMs);
        Assert.Equal(1500, (long?)timings.ToJson()["PromptToAnswerMs"]);
    }

    // Enrich's steps sit where the call began, and what the call took beyond the function's own clock is its own span.
    [Fact]
    public void EnrichStepsArePlacedFromTheCallAndTheHopIsKept()
    {
        var timings = new TurnTimings(() => 0);

        timings.AddEnrichSteps(
            100,
            [new EnrichStep(1, "embed prompt", 120, []) { StartMilliseconds = 0 }, new EnrichStep(4, "pack prompt", null, [])],
            functionMs: 400,
            roundTrip: TimeSpan.FromMilliseconds(1100));

        Assert.Equal(
            [new TimingSpan(TurnTimings.Enrich, "embed prompt", 100, 120), new TimingSpan(TurnTimings.Enrich, TurnTimings.OutsideTheFunction, 500, 700)],
            timings.Spans);
    }

    // Prepare's steps run at once on its own clock, and one that throws is recorded as failed without stopping the others.
    [Fact]
    public async Task PrepareRunsEveryStepAtOnceAndRecordsAFailureWithoutStoppingTheRest()
    {
        var release = new TaskCompletionSource();
        var started = new List<string>();

        PrepareConversation.Work Step(string name, bool fails = false) => new(name, async _ =>
        {
            lock (started)
                started.Add(name);
            await release.Task;
            if (fails)
                throw new InvalidOperationException(name + " refused");
            return new PrepareConversationOutcome(true, 30, 400, "worked");
        });

        var prepare = PrepareConversation.Start(
            CostChannels.Windows, "call-1",
            [Step(PrepareConversation.WarmAnalyze), Step(SecondStep, fails: true), Step(ThirdStep)]);

        while (true)
        {
            lock (started)
                if (started.Count == 3)
                    break;
            await Task.Delay(5);
        }

        Assert.Null(prepare.FinishedMs);
        release.SetResult();
        await prepare.Completion;

        Assert.NotNull(prepare.FinishedMs);
        var byName = prepare.Steps.ToDictionary(step => step.Name);
        Assert.True(byName[PrepareConversation.WarmAnalyze].Succeeded);
        Assert.False(byName[SecondStep].Succeeded);
        Assert.Contains("refused", byName[SecondStep].Detail);
        Assert.Equal(400L, byName[ThirdStep].InsideMs);
        Assert.Contains("FAILED", prepare.Describe());
    }

    private const string SecondStep = "second warming step";
    private const string ThirdStep = "third warming step";

    // A blocking item is reported as it goes, holds the conversation blocked until it ends, and a wait on it says whether it ended ready.
    [Fact]
    public async Task ABlockingItemReportsItsLinesAndBlocksUntilItIsReady()
    {
        var release = new TaskCompletionSource();
        var seen = new List<PrepareConversationBlocking>();

        var prepare = PrepareConversation.Start(
            CostChannels.Windows, "conversation-1",
            [PrepareConversation.Work.Blocking("blocking step", async (report, _) =>
            {
                report("starting (0:05 so far).");
                await release.Task;
                return PrepareConversationOutcome.Done("ready");
            }, TimeSpan.FromMinutes(1))],
            onBlockingChanged: item => { lock (seen) seen.Add(item); });

        Assert.True(prepare.IsBlocked);
        while (true)
        {
            lock (seen)
                if (seen.Count > 0)
                    break;
            await Task.Delay(5);
        }

        release.SetResult();
        Assert.True(await prepare.WaitForBlockingAsync());
        Assert.False(prepare.IsBlocked);

        lock (seen)
        {
            Assert.Equal("starting (0:05 so far).", seen[0].Line);
            Assert.Equal(PrepareConversationBlockingState.Ready, seen[^1].State);
        }
    }

    // A read that asks for the blocking item while it is already resolving does not start a second run of it.
    [Fact]
    public async Task ResolvingWhileResolvingRunsTheItemOnce()
    {
        var release = new TaskCompletionSource();
        int runs = 0;

        var prepare = PrepareConversation.Start(
            CostChannels.Windows, "conversation-1",
            [PrepareConversation.Work.Blocking("blocking step", async (_, _) =>
            {
                Interlocked.Increment(ref runs);
                await release.Task;
                return PrepareConversationOutcome.Done();
            }, TimeSpan.FromMinutes(1))]);

        Assert.True(prepare.ResolveBlocking());
        release.SetResult();
        await prepare.WaitForBlockingAsync();

        Assert.Equal(1, Volatile.Read(ref runs));
    }

    // A warming item never blocks: the conversation is not held for it, and its failure is only reported.
    [Fact]
    public async Task AWarmingItemNeverBlocks()
    {
        var prepare = PrepareConversation.Start(
            CostChannels.Windows, "conversation-1",
            [new PrepareConversation.Work(SecondStep, _ => throw new InvalidOperationException("refused"))]);

        Assert.False(prepare.HasBlockingItems);
        Assert.False(prepare.IsBlocked);
        Assert.True(await prepare.WaitForBlockingAsync());
        await prepare.Completion;
        Assert.False(Assert.Single(prepare.Steps).Succeeded);
    }

    // A reconnect starts no second Prepare for a conversation whose Prepare is running or succeeded, and does start one after a failure or for a new conversation.
    [Fact]
    public async Task AReconnectKeepsARunningOrSuccessfulPrepareAndRetriesAFailedOne()
    {
        var release = new TaskCompletionSource();
        var succeeding = PrepareConversation.Start(
            CostChannels.Windows, "conversation-1",
            [new PrepareConversation.Work(SecondStep, async _ =>
            {
                await release.Task;
                return PrepareConversationOutcome.Done();
            })]);

        Assert.True(succeeding.AlreadyPrepares("conversation-1"));
        release.SetResult();
        await succeeding.Completion;
        Assert.True(succeeding.AlreadyPrepares("conversation-1"));
        Assert.False(succeeding.AlreadyPrepares("conversation-2"));

        var failing = PrepareConversation.Start(
            CostChannels.Windows, "conversation-1",
            [new PrepareConversation.Work(SecondStep, _ => throw new InvalidOperationException("refused"))]);
        await failing.Completion;
        Assert.False(failing.AlreadyPrepares("conversation-1"));
    }

    // What the desktop's popup says, from the same report the function returned, with the Central time of the last answer.
    [Theory]
    [InlineData(null, false, "Preparing: no answer yet", "no answer from the function yet")]
    [InlineData(null, true, "Preparing: no answer yet, retrying", "the first poll failed in passing")]
    [InlineData("starting", false, "Starting Data Explorer: last check 14:32:05", "the cluster is starting")]
    [InlineData("starting", true, "Starting Data Explorer: last check 14:32:05, retrying", "a later poll failed in passing after the cluster was starting")]
    [InlineData("ready", false, "Reloading: last check 14:32:05", "every blocking step is ready")]
    public void ThePopupSaysWhatTheReportSays(string? blockingState, bool retrying, string expected, string equivalenceClass)
    {
        PrepareReport? report = blockingState is null
            ? null
            : new PrepareReport("Stopped",
                [new PrepareStepReport(PrepareClusterDecision.StepName, PrepareStepReport.Blocking, blockingState, 40,
                    "evedataexplorer was Stopped; Azure has been asked to start it")], 50);

        string status = report is null ? PrepareStatusText.AskingLine : PrepareStatusText.StatusOf(report);
        DateTimeOffset? answeredAt = report is null ? null : new DateTimeOffset(2026, 10, 19, 19, 32, 5, TimeSpan.Zero);

        Assert.True(expected == PrepareStatusText.Polled(status, answeredAt, retrying), equivalenceClass);
    }

    // The app's one popup holds a line per thing under way, so two waits at once share it instead of colliding.
    [Fact]
    public void TwoWaitsShareOnePopupUnderOneTitle()
    {
        var lines = new maas.Controls.StatusPopupLines();
        lines.Show("prepare", "Preparing Resources...", "Starting Azure Data Explorer", isWaiting: true);
        lines.Show("tests", "New Build", "Running the tests", isWaiting: true, canHide: true);

        Assert.True(lines.IsShown);
        Assert.Equal("Working...", lines.Title);
        Assert.False(lines.CanClose);
        Assert.Equal(string.Empty, lines.CloseButtonText);

        lines.End("prepare");

        Assert.Equal("New Build", lines.Title);
        Assert.True(lines.CanClose);
        Assert.Equal("Hide", lines.CloseButtonText);
    }

    // Hiding a hideable wait puts it out of sight while it carries on; its result brings it back, so a failure is seen.
    [Fact]
    public void AHiddenWaitComesBackWithItsResult()
    {
        var lines = new maas.Controls.StatusPopupLines();
        lines.Show("tests", "New Build", "Running the tests", isWaiting: true, canHide: true);

        lines.CloseByPerson();
        Assert.False(lines.IsShown);

        lines.Show("tests", "New Build", "Building eve-tests", isWaiting: true, canHide: true);
        Assert.False(lines.IsShown);

        lines.Show("tests", "New Build", "2,282 of 2,284 passed, 2 failed", isWaiting: false);
        Assert.True(lines.IsShown);
        Assert.Equal("Close", lines.CloseButtonText);

        lines.CloseByPerson();
        Assert.False(lines.Has("tests"));
    }

    // A failure that must be read can be closed; a wait that must finish cannot, and nothing is left once both end.
    [Theory]
    [InlineData(true, false, false, "a wait that must finish holds the popup")]
    [InlineData(false, false, true, "a result can be closed")]
    [InlineData(true, true, true, "a wait that may be hidden can be")]
    public void APopupClosesOnlyWhenNothingMustFinish(bool isWaiting, bool canHide, bool canClose, string equivalenceClass)
    {
        var lines = new maas.Controls.StatusPopupLines();
        lines.Show("one", "Title", "line", isWaiting, canHide);

        Assert.True(lines.CanClose == canClose, equivalenceClass);
        lines.End("one");
        Assert.False(lines.IsShown, equivalenceClass);
    }

    // A desktop view that reads Data Explorer waits on Prepare or startup, and says "not configured" only for a setting that is genuinely missing.
    [Theory]
    [InlineData(true, false, true, true, "Read", "a built store with nothing resolving is read")]
    [InlineData(true, true, true, true, "WaitForPrepare", "a built store while Prepare starts the cluster waits on its popup")]
    [InlineData(false, true, true, true, "WaitForPrepare", "no store yet while Prepare is resolving waits on Prepare, not not configured")]
    [InlineData(false, false, false, true, "WaitForStartup", "no store while sign-in or the live deployment read is still running")]
    [InlineData(false, false, true, false, "SignInNeeded", "startup finished and nobody is signed in")]
    [InlineData(false, false, true, true, "NotConfigured", "startup finished, signed in, and still no query URI")]
    public void AViewWaitsOnPrepareOrStartupBeforeSayingNotConfigured(
        bool storeBuilt, bool prepareBlocked, bool startupSettled, bool signedIn, string expected, string equivalenceClass)
    {
        var state = DataExplorerReadiness.ForView(storeBuilt, prepareBlocked, startupSettled, signedIn);

        Assert.True(expected == state.ToString(), equivalenceClass);
    }

    // A wait is said only on the footer's bar, so the page's line is empty; every other line stays in the page's own status line.
    [Theory]
    [InlineData("WaitForPrepare", true, "Prepare is starting the cluster, so the footer's bar says so")]
    [InlineData("WaitForStartup", true, "sign-in or the live deployment read is still running, so the footer's bar says so")]
    [InlineData("SignInNeeded", false, "nothing will come without a sign-in, so the line stays in the status line")]
    [InlineData("NotConfigured", false, "nothing will come without a deploy, so the line stays in the status line")]
    [InlineData("Read", false, "the store answers and the page reads")]
    public void OnlyAWaitLeavesThePagesLineToTheFootersBar(string state, bool waiting, string equivalenceClass)
    {
        var viewState = Enum.Parse<DataExplorerViewState>(state);
        const string line = "the view's line";

        Assert.True(waiting == DataExplorerReadiness.IsWaiting(viewState), equivalenceClass);
        Assert.True((waiting ? string.Empty : line) == DataExplorerReadiness.PageStatusLine(viewState, line), equivalenceClass);
    }

    // A turn never runs without memory because the store was not ready: it waits, asks Prepare again for a stopped cluster, and holds only after that.
    [Theory]
    [InlineData("Resolving", "NotConfigured", false, "WaitForPrepare", "Prepare is starting the cluster when the prompt is sent")]
    [InlineData("Ready", "Answered", false, "Proceed", "Prepare is ready and the store answers")]
    [InlineData("Ready", "Stopped", false, "ResolvePrepare", "the cluster stopped after Prepare was ready, as overnight")]
    [InlineData("Ready", "Stopped", true, "Hold", "Prepare was asked this turn and the store still does not answer")]
    [InlineData("Failed", "NotConfigured", false, "ResolvePrepare", "Prepare failed earlier and is asked again for this turn")]
    [InlineData("Failed", "Answered", true, "Proceed", "Prepare failed again but the store answers, so a broken Prepare route does not hold a running cluster")]
    [InlineData("Failed", "Stopped", true, "Hold", "Prepare failed again and the store is stopped")]
    [InlineData(null, "Stopped", false, "Hold", "no Prepare route and a stopped store")]
    [InlineData(null, "Answered", false, "Proceed", "no Prepare route and the store answers")]
    [InlineData("Ready", "NotConfigured", false, "Proceed", "no store is configured, which the turn's stages say themselves")]
    [InlineData("Ready", "Failed", false, "Proceed", "a failure that is not a stopped cluster, which Prepare cannot fix")]
    [InlineData("Failed", "Answered", false, "Proceed", "the cluster read was refused and the store answers, so the turn goes ahead without asking Prepare again")]
    [InlineData("Failed", "Failed", false, "ResolvePrepare", "the cluster read was refused and the store does not answer, so Prepare is asked once more")]
    [InlineData("Failed", "Failed", true, "Hold", "the cluster read was refused again and the store still does not answer, so the popup says Prepare's sentence")]
    [InlineData("Failed", "NotConfigured", true, "Proceed", "Prepare failed again and no store is built, which the turn's stages say themselves")]
    public void ATurnRunsOnlyOnceTheStoreIsReady(string? prepare, string probe, bool asked, string expected, string equivalenceClass)
    {
        PrepareConversationBlockingState? state = prepare is null ? null : Enum.Parse<PrepareConversationBlockingState>(prepare);

        var action = DataExplorerReadiness.ForTurn(state, Enum.Parse<DataExplorerProbe>(probe), asked);

        Assert.True(expected == action.ToString(), equivalenceClass);
    }

    // The store is read before a turn only when the decision needs it.
    [Theory]
    [InlineData(null, true, "no Prepare route, so the read is the only evidence")]
    [InlineData("Ready", true, "Prepare ready, which says nothing about a cluster stopped since")]
    [InlineData("Resolving", false, "Prepare is resolving, so the turn waits without reading")]
    [InlineData("Failed", true, "Prepare failed, so the store is read first and one that answers needs nothing from Prepare")]
    public void ATurnReadsTheStoreOnlyWhenTheDecisionNeedsIt(string? prepare, bool expected, string equivalenceClass)
    {
        PrepareConversationBlockingState? state = prepare is null ? null : Enum.Parse<PrepareConversationBlockingState>(prepare);

        Assert.True(expected == DataExplorerReadiness.ProbeBeforeTurn(state), equivalenceClass);
    }

    // A failed Prepare holds a prompt only when the store does not answer and the prompt waits on it; otherwise it is a footer line and Logs.
    [Theory]
    [InlineData("Answered", true, "Quiet", "the cluster read was refused and the store answers")]
    [InlineData("Stopped", true, "HoldPrompt", "a prompt waits and the store's host does not resolve")]
    [InlineData("Failed", true, "HoldPrompt", "a prompt waits and the store refuses its read too")]
    [InlineData("NotConfigured", true, "HoldPrompt", "a prompt waits and no store is built, so nothing says Data Explorer answers")]
    [InlineData("Stopped", false, "Footer", "nothing waits on the store, so Deploy, Configure and the rest carry on")]
    public void AFailedPrepareHoldsAPromptOnlyWhenItWaitsOnAStoreThatDoesNotAnswer(string probe, bool promptWaiting, string expected, string equivalenceClass)
    {
        var notice = DataExplorerReadiness.ForPrepareFailure(Enum.Parse<DataExplorerProbe>(probe), promptWaiting);

        Assert.True(expected == notice.ToString(), equivalenceClass);
    }

    // The footer line says nothing waits and carries Prepare's own sentence.
    [Theory]
    [InlineData("The function app is not allowed to read evedataexplorer yet.", "Prepare failed, but Azure Data Explorer answers, so nothing waits on it. The function app is not allowed to read evedataexplorer yet.", "a refused read with its sentence")]
    [InlineData("", "Prepare failed, but Azure Data Explorer answers, so nothing waits on it.", "a failure with no sentence")]
    public void TheQuietPrepareLineCarriesPreparesSentence(string failure, string expected, string equivalenceClass)
    {
        Assert.True(expected == DataExplorerReadiness.QuietPrepareFailureLine(failure), equivalenceClass);
    }

    // A turn records whether Prepare had finished when it began, so first turns with and without it can be compared.
    [Fact]
    public async Task TheTurnsTimingsSayWhetherPrepareHadFinished()
    {
        long now = 0;
        var prepare = PrepareConversation.Start(
            CostChannels.Windows, "conversation-1",
            [new PrepareConversation.Work(ThirdStep, _ => Task.FromResult(new PrepareConversationOutcome(true, 20, 900, string.Empty)))],
            now: () => now);
        await prepare.Completion;
        now = 5000;

        var timings = new TurnTimings(() => 0) { Prepare = prepare.ForTurn() };
        var json = timings.ToJson();

        Assert.True((bool?)json["Prepare"]?["Finished"]);
        Assert.Equal(5000, (long?)json["Prepare"]?["TurnStartedMs"]);
        Assert.Equal(900, (long?)json["Prepare"]?["Steps"]?[0]?["InsideMs"]);
        Assert.Null(new TurnTimings(() => 0).ToJson()["Prepare"]);
    }

    // The turn's clock reaches the record as sent, so the Transcript tab's bars read what the turn measured.
    [Fact]
    public async Task TheRecordCarriesItsTimings()
    {
        JsonNode? recorded = null;
        var timings = new TurnTimings(() => 0);
        timings.Add(TurnTimings.Submit, string.Empty, 900, 3100);

        await TranscribeClient.RecordBestEffortAsync(
            Recorder(sent => recorded = sent),
            DesktopRecord() with { Timings = timings.ToJson() });

        Assert.Equal(3100, (long?)recorded!["Timings"]?["Spans"]?[0]?["Ms"]);
    }

    // The record says how delivery went, which it can only do because it is written after the answer
    // has reached the person. An unsettled delivery is a different fact from a delivered one.
    [Fact]
    public async Task TheRecordSaysHowDeliveryWent()
    {
        JsonNode? recorded = null;

        await TranscribeClient.RecordBestEffortAsync(
            Recorder(sent => recorded = sent),
            DesktopRecord() with { Delivery = new TurnDelivery(true, 547, "voice off", 0, 0, string.Empty) });

        Assert.True((bool?)recorded!["Delivery"]?["Delivered"]);
        Assert.Equal(547, (int?)recorded["Delivery"]?["Characters"]);

        Assert.False(new TurnRecord().Delivery.Delivered);
    }

    // A record that cannot be sent is a turn that was still answered. Reported, never thrown.
    [Fact]
    public async Task AFailedRecordDoesNotFailTheTurn()
    {
        var refusing = TranscribeClient.Create(
            InvokeUri,
            _ => Task.FromResult("token"),
            new ScriptedHandler(_ => throw new HttpRequestException("the endpoint refused it")));

        var outcome = await TranscribeClient.RecordBestEffortAsync(refusing, DesktopRecord());

        Assert.False(outcome.Recorded);
        Assert.Contains("refused", outcome.Error, StringComparison.Ordinal);
    }

    // Nothing configured to record is a different fact from a send that failed, and neither throws.
    [Fact]
    public async Task AnUnconfiguredChannelReportsRatherThanThrows()
    {
        var outcome = await TranscribeClient.RecordBestEffortAsync(null, DesktopRecord());

        Assert.False(outcome.Recorded);
        Assert.NotEqual(string.Empty, outcome.Error);
    }

    // The sender presents a bearer token for the function app and carries no shared key of any kind.
    [Fact]
    public async Task TheSenderReachesTheFunctionByIdentityAlone()
    {
        string? scheme = null;
        string? body = null;

        var client = TranscribeClient.Create(
            InvokeUri,
            _ => Task.FromResult("token"),
            new ScriptedHandler(async request =>
            {
                scheme = request.Headers.Authorization?.Scheme;
                body = await request.Content!.ReadAsStringAsync();

                return Respond(Accepted);
            }));

        await TranscribeClient.RecordBestEffortAsync(client, DesktopRecord());

        Assert.Equal("Bearer", scheme);
        Assert.DoesNotContain("SharedAccessKey", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Endpoint=sb://", body, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------

    private static TurnRecord DesktopRecord()
    {
        return new TurnRecord
        {
            Timestamp = DateTimeOffset.UtcNow.ToString("O"),
            ConversationId = "chat-1",
            ExchangeId = Guid.NewGuid().ToString("N"),
            TurnId = Guid.NewGuid().ToString("N"),
            Channel = CostChannels.Windows,
            TranscribedBy = "eve-interface",
            UserId = "rich",
            UserDisplayName = "Alex",
            AppVersion = "test",
            Prompt = "Who is Anna?",
            PackedPrompt = "Who is Anna?",
            Response = "She is a colleague.",
            Model = "gpt-5.4-mini",
            Provider = "complete",
            InterpretedBy = EnrichClient.SourceNone,
            Memory = EnrichClient.AnsweredWithMemory,
            Delivery = new TurnDelivery(true, 19, "voice off", 0, 0, string.Empty)
        };
    }

    private static TranscribeClient Recorder(Action<JsonNode?> captured)
        => TranscribeClient.Create(
            InvokeUri,
            _ => Task.FromResult("token"),
            new ScriptedHandler(async request =>
            {
                string envelope = await request.Content!.ReadAsStringAsync();
                string turn = (string?)JsonNode.Parse(envelope)?["turn"] ?? "{}";
                captured(JsonNode.Parse(turn));

                return Respond(Accepted);
            }));

    // ---- whose memory a desktop turn reads and writes ----

    // The signed-in person reads and writes their own memory; signed out, no user is sent and the row still says who.
    [Theory]
    [InlineData("oid-1", "rich@example.com", "oid-1", "oid-1", "rich@example.com")] // signed in: the object id both ways
    [InlineData(null, null, "", "not signed in", "not signed in")] // signed out: Enrich gets no user, the row says not signed in
    public void TheSignedInPersonIsTheirOwnUser(string? objectId, string? userName, string sent, string recorded, string name)
    {
        var user = ActingUser.SignedIn(objectId, userName);

        Assert.Equal((sent, recorded, name, true), (user.UserId, user.RecordedUserId, user.DisplayName, user.IsSignedInPerson));
    }

    // Test User is new every time it is picked, so each test starts from an empty memory and its turns are told apart by the short id.
    [Fact]
    public void TestUserIsSomeoneNobodyHasBeen()
    {
        var id = new Guid("3f2a9c4e-0000-0000-0000-000000000001");

        var user = ActingUser.TestUser(id);

        Assert.Equal(("test-user-3f2a9c4e000000000000000000000001", "Test User 3f2a9c", false), (user.UserId, user.DisplayName, user.IsSignedInPerson));
        Assert.NotEqual(user.UserId, ActingUser.TestUser(Guid.NewGuid()).UserId);
    }

    private static HttpResponseMessage Respond(string body)
        => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    // A transport that answers from a script, so nothing here reaches a network.

    // A person chosen in Acting As is kept between starts and read back the same; the signed-in person and a test user are never kept.
    [Fact]
    public void AChosenPersonIsKeptAndATestUserIsNot()
    {
        var rich = maas.Data.ActingUser.Chosen("4c2b6e1a", "Alex Doe");
        Assert.Equal(rich, maas.Data.ActingUser.FromSaved(rich.Saved));
        Assert.Null(maas.Data.ActingUser.TestUser(Guid.NewGuid()).Saved);
        Assert.Null(maas.Data.ActingUser.SignedIn("4c2b6e1a", "rich").Saved);
        Assert.Null(maas.Data.ActingUser.FromSaved(null));
    }

    // An MCP turn's time is enrich_prompt's, read from the steps its kept Packed Prompt lists; a Packed Prompt with no timing has none. What ran after the turn says how long it took, or that it is pending.
    [Fact]
    public void An_mcp_turns_time_is_read_from_its_packed_prompts_steps_on_one_clock_with_async()
    {
        string kept = "===== Packed Prompt: sent to the model, 12 characters =====\nhow many dogs\n----------------------------\nTook 6171 ms\n"
            + "• query transcripts: 2340 ms (1319–3659)\n• embed prompt: 1293 ms (5–1298)\n• recall turns: 1279 ms (20–1299)\n• pack prompt: 40 ms (6130–6170)";

        var turn = new RecordedTurnTiming(null, TurnTimingAnalysis.FromEnrichSteps(kept));

        Assert.Equal(6165, TurnTimingAnalysis.BarMs(turn)); // no answer on its clock, so the page scales the bar to its last step's end
        Assert.Empty(TurnTimingAnalysis.FromEnrichSteps("how many dogs"));
        var said = new DateTimeOffset(2026, 12, 7, 14, 0, 0, TimeSpan.Zero);
        var timeline = TurnTimingAnalysis.Timeline(turn, said, said.AddSeconds(12.5), packedPromptAt: said.AddSeconds(-1));

        Assert.Equal(said.AddSeconds(-1).AddMilliseconds(-6165), timeline.Start); // real time ends when the Packed Prompt was kept
        Assert.Equal(new[] { "Real-Time: 6.2 s", "Async: 12.5 s" }, timeline.Rows.Select(row => row.Title));
        // a step that began inside the one before is drawn from its end, so recall turns keeps only what it ran past embed prompt
        Assert.Equal(new[] { ("embed prompt", 0L, 1293L), ("recall turns", 1293L, 1L), ("query transcripts", 1314L, 2340L), ("pack prompt", 6125L, 40L) },
            timeline.Rows[0].Steps.Select(step => (step.Name, step.StartMs, step.Ms)));
        // Async starts when the turn was recorded, on the same clock
        Assert.Equal(("summarize and embed", 7165L, 12500L), timeline.Rows[1].Steps.Select(step => (step.Name, step.StartMs, step.Ms)).Single());
        var pending = TurnTimingAnalysis.Timeline(turn, said, null, null);
        Assert.Equal(("Async: pending", 0), (pending.Rows[1].Title, pending.Rows[1].Steps.Count));
        // Real-Time ends before Async begins, so each is its own stretch and the gap between them is cut out
        Assert.Equal(new[] { new TimelineStretch(0, 6165), new TimelineStretch(7165, 19665) }, timeline.Stretches());
        // with nothing after the turn yet, one stretch to the last step
        Assert.Equal(new[] { new TimelineStretch(0, 6165) }, pending.Stretches());
        // the clock across the middle ticks on whole round seconds, four at most: 2.6 s from 12:53:59.4 ticks 12:54:00, 12:54:01 and 12:54:02
        var clock = new DateTimeOffset(2026, 12, 8, 12, 53, 59, 400, TimeSpan.Zero);
        Assert.Equal(new double[] { 600, 1600, 2600 }, TurnTimingAnalysis.TickOffsets(clock, 2600));
        // and a 40 s stretch steps by 15 s, so it never crowds
        Assert.Equal(new double[] { 600, 15600, 30600 }, TurnTimingAnalysis.TickOffsets(clock, 40000));
        // a turn whose enrich_prompt record never landed says so rather than 0.0 s
        Assert.Equal("Real-Time: none", TurnTimingAnalysis.Timeline(new RecordedTurnTiming(null, []), said, null, null).Rows[0].Title);
    }

    // The time cut at the timeline's double slash fits a narrow gap in full: seconds under a minute, then whole minutes, then hours.
    [Theory]
    [InlineData(600, "0.6 s")] // under a minute
    [InlineData(365_300, "6 min")] // minutes, rounded
    [InlineData(3_900_000, "1 h 5 min")] // over an hour
    public void A_cut_in_the_timeline_reads_in_its_largest_unit(long ms, string shown)
        => Assert.Equal(shown, TurnTimingAnalysis.Short(ms));
}
