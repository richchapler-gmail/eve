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

    private const string InvokeUri =
        "https://evefunc.azurewebsites.net/api/functions/send_event/invoke";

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
                    "evedec was Stopped; Azure has been asked to start it")], 50);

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

    // A failed Prepare is quiet when the store answers and a footer line otherwise; it never holds anything.
    [Theory]
    [InlineData("Answered", "Quiet", "the cluster read was refused and the store answers")]
    [InlineData("Stopped", "Footer", "the store's host does not resolve")]
    [InlineData("NotConfigured", "Footer", "no store is built, so nothing says Data Explorer answers")]
    public void AFailedPrepareIsQuietWhenTheStoreAnswersAndAFooterLineOtherwise(string probe, string expected, string equivalenceClass)
    {
        var notice = DataExplorerReadiness.ForPrepareFailure(Enum.Parse<DataExplorerProbe>(probe));

        Assert.True(expected == notice.ToString(), equivalenceClass);
    }

    // The footer line says nothing waits and carries Prepare's own sentence.
    [Theory]
    [InlineData("The function app is not allowed to read evedec yet.", "Prepare failed, but Azure Data Explorer answers, so nothing waits on it. The function app is not allowed to read evedec yet.", "a refused read with its sentence")]
    [InlineData("", "Prepare failed, but Azure Data Explorer answers, so nothing waits on it.", "a failure with no sentence")]
    public void TheQuietPrepareLineCarriesPreparesSentence(string failure, string expected, string equivalenceClass)
    {
        Assert.True(expected == DataExplorerReadiness.QuietPrepareFailureLine(failure), equivalenceClass);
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
            UserId = "ash",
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

    private static HttpResponseMessage Respond(string body)
        => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    // A transport that answers from a script, so nothing here reaches a network.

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
        TurnTimeline Timeline(DateTimeOffset? landed, params PromptSteps.Step[] steps) => TurnTimingAnalysis.Timeline(turn, said, landed, packedPromptAt: said.AddSeconds(-4), steps);
        (string, long, long)[] Steps(IReadOnlyList<TimelineStep> steps) => steps.Select(step => (step.Name, step.StartMs, step.Ms)).ToArray();
        var timeline = Timeline(said.AddSeconds(12.5));

        Assert.Equal(said.AddSeconds(-4).AddMilliseconds(-6165), timeline.Start); // real time ends when the Packed Prompt was kept
        Assert.Equal(new (string, long?)[] { ("Real-Time", 6165), ("Async", 12500) }, timeline.Rows.Select(row => (row.Name, row.Ms)));
        // a step that began inside the one before it keeps its own start and end, so the chart and its box give it one time
        Assert.Equal(new[] { ("embed prompt", 0L, 1293L), ("recall turns", 15L, 1279L), ("query transcripts", 1314L, 2340L), ("pack prompt", 6125L, 40L) }, Steps(timeline.Rows[0].Steps));
        Assert.Equal(new[] { new TimelineGap("Waiting", 3654, 2471), new TimelineGap("Answering", 6165, 4000) }, timeline.Rows[0].Gaps);
        // Before Bronze's calls were timed, all that is known is when its chunks landed after the answer
        Assert.Equal(new[] { ("Bronze Chunk", 10165L, 12500L) }, Steps(timeline.Rows[1].Steps));
        var pending = Timeline(null);
        Assert.Equal(("pending", null, 10165L), (pending.Rows[1].None, pending.Rows[1].Ms, pending.EndMs));

        // Timed, each tier stands where its prompts were at work, and no longer until its rows landed: calls side by side or nearly end to end are one stretch, a wait of a second is a gap, and the scale ends with the last of them.
        PromptSteps.Step Asked(string tier, double at, int ms) => new(tier, "Write", 10, 1, PromptSteps.Written, ["t-1"]) { Asked = new(said.UtcDateTime.AddSeconds(at), ms) };
        var metals = Timeline(said.AddSeconds(90), Asked("Silver Chunk", 9, 2000), Asked("Silver Chunk", 9, 2000), Asked("Silver Chunk", 11.5, 3000), Asked("Silver Node", 14, 1000), Asked("Gold Chunk", 300, 500), Asked("Bronze Chunk", 5, 4000));
        Assert.Equal(new[] { ("Bronze Chunk", 15165L, 4000L), ("Silver Chunk", 19165L, 5500L), ("Silver Node", 24165L, 1000L), ("Gold Chunk", 310165L, 500L) }, Steps(metals.Rows[1].Steps));
        Assert.Equal(new[] { new TimelineGap("Waiting to start", 10165, 5000), new TimelineGap("Waiting", 25165, 285000) }, metals.Rows[1].Gaps);
        Assert.Equal((295500L, 310665L, 0), (metals.Rows[1].Ms, metals.EndMs, metals.Later.Count));
        // What was made over ten minutes after everything before it is told and not drawn, so a memory made the next day leaves the turn large enough to see.
        var nextDay = Timeline(null, Asked("Bronze Chunk", 5, 4000), Asked("Gold Chunk", 86_400, 500), Asked("Gold Node", 86_401, 500));
        Assert.Equal((19165L, "Gold Chunk,Gold Node"), (nextDay.EndMs, string.Join(",", nextDay.Later.Select(step => step.Name))));
        Assert.Equal("later", Timeline(null, Asked("Gold Chunk", 86_400, 500)).Rows[1].None);
        // a turn whose enrich_prompt record never landed says so rather than giving no time
        Assert.Equal("none", TurnTimingAnalysis.Timeline(new RecordedTurnTiming(null, []), said, null, null).Rows[0].None);
    }

    // A bar chart's hover names the part under the pointer, the parts laid end to end across the bar's width: 60, 30, 10.
    [Theory]
    [InlineData(0.0, 0)] // the left edge is the first part
    [InlineData(0.6, 0)] // a boundary belongs to the part it closes
    [InlineData(0.75, 1)] // the middle of the second part
    [InlineData(0.95, 2)] // the thin last part
    [InlineData(1.2, -1)] // off the bar
    public void A_bar_charts_hover_names_the_part_under_the_pointer(double share, int index)
        => Assert.Equal(index, ChartPart.At([new("noun", 60), new("verb", 30), new("particle", 10)], share));
}
