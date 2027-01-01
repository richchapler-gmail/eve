using System.Text;
using System.Text.Json.Nodes;
using maas.Functions;

namespace maas.Tests;

// The Transcribe function in evefunc, proved without a hub, a cluster or an identity.
// embed_text is answered by a scripted Foundry route, Data Explorer by a scripted one, and the send is a recording delegate.
public sealed class TranscribeFunctionTests
{
    private const string KustoUri = "https://evedec.westus3.kusto.windows.net";

    private static readonly double[] Vector = [0.25, -0.5, 0.125];

    // ---- the entry point: one row, embedded, then sent ----

    // What the hub was sent apart from the one transcribe row in Logs that times each turn.
    private static IEnumerable<string> NotLogs(IEnumerable<string> sent)
        => sent.Where(bytes => JsonNode.Parse(bytes)!["RecordKind"]?.GetValue<string>() != maas.Data.SendEvent.LogKind);

    // Every turn writes one transcribe row in Logs, sent last, naming each step's time, so the slow step can be read.
    [Fact]
    public async Task Each_turn_writes_its_step_timings_to_logs()
    {
        var host = Host();

        var result = await host.EntryPoints.EmbedTurnAsync(Wire(ATurn()), null, CancellationToken.None);

        var log = JsonNode.Parse(host.Sent[^1])!;
        Assert.Equal(maas.Data.SendEvent.LogKind, log["RecordKind"]!.GetValue<string>());
        Assert.Equal(maas.Data.LogTypes.Transcribe, log["Type"]!.GetValue<string>());
        Assert.StartsWith("Transcribed a turn in ", log["Message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.True(result["timingsLog"]!["written"]!.GetValue<bool>());
        foreach (string step in new[] { "buildMs", "embedResponseMs", "embedPromptMs", "sendMs", "totalMs" })
            Assert.True(result["steps"]![step]!.GetValue<long>() >= 0, step);
    }

    // Each step's time is the gap between two marks, so the four add up to the whole; the turn's entities are Data Explorer's and not timed here.
    [Fact]
    public void The_step_timings_are_the_gaps_between_marks()
    {
        var steps = TranscribeTurn.StepTimings(built: 10, responseEmbedded: 410, promptEmbedded: 700, done: 750);

        Assert.Equal("""{"buildMs":10,"embedResponseMs":400,"embedPromptMs":290,"sendMs":50,"totalMs":750}""", steps.ToJsonString());
        Assert.Equal("Transcribed a turn in 750 ms: build 10 ms, embed response 400 ms, embed prompt 290 ms, send 50 ms (122,290 bytes)",
            TranscribeTurn.TimingsLine(steps, 122_290));
    }

    // embed_turn sends one transcript record carrying the turn's ids, so a trial's turn lands as one row.
    [Fact]
    public async Task Transcribe_sends_one_transcript_row()
    {
        var host = Host();

        var result = await host.EntryPoints.EmbedTurnAsync(Wire(ATurn()), null, CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>());
        var sent = Assert.Single(NotLogs(host.Sent));
        var row = JsonNode.Parse(sent)!;
        Assert.Equal("d0881f", result["turnId"]!.GetValue<string>());
        Assert.Equal("exch-1", result["exchangeId"]!.GetValue<string>());
        Assert.Equal("conv-1", result["conversationId"]!.GetValue<string>());
        Assert.Equal("transcript", row["RecordKind"]!.GetValue<string>());
        Assert.Equal("Harold.", row["Response"]!.GetValue<string>());
        Assert.True(result["totalMs"]!.GetValue<long>() >= 0);
    }

    // The prompt is embedded by Foundry directly as the app's identity and the Response is not, since it is read through its summary and chunks.
    [Fact]
    public async Task The_prompt_is_embedded_and_the_response_is_not()
    {
        var host = Host();

        var result = await host.EntryPoints.EmbedTurnAsync(Wire(ATurn()), null, CancellationToken.None);

        var row = JsonNode.Parse(host.Sent[0])!;
        Assert.Null(row["ResponseEmbedding"]);
        Assert.Equal([0.5, 0.5, 0.5], row["PromptEmbedding"]!.AsArray().Select(value => value!.GetValue<double>()));
        Assert.False(result["responseEmbedding"]!["embedded"]!.GetValue<bool>());
        Assert.DoesNotContain("Harold.", host.Foundry.Inputs);
        Assert.All(host.Foundry.Sent, sent => Assert.Equal("Bearer token-for-" + EmbedText.Scope, sent.Headers["Authorization"]));
        Assert.Empty(host.Kusto.Sent);
    }

    // A prompt Foundry gives no vector for is still recorded, and says why it has no vector.
    [Fact]
    public async Task A_text_with_no_vector_still_records_the_turn_and_says_why()
    {
        var host = Host(foundry: new ScriptedFoundry(_ => null));

        var result = await host.EntryPoints.EmbedTurnAsync(Wire(ATurn()), null, CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Null(JsonNode.Parse(host.Sent[0])!["PromptEmbedding"]);
        Assert.Equal("""{"embedded":false,"error":"Foundry returned no vector for this text"}""", result["promptEmbedding"]!.ToJsonString());
    }

    // A refused embedding is reported and the turn still sent, so an embedding outage never loses a turn.
    [Fact]
    public async Task A_foundry_that_refuses_the_embedding_is_reported_and_the_turn_still_sent()
    {
        var host = Host(foundry: new ScriptedFoundry(status: 403));

        var result = await host.EntryPoints.EmbedTurnAsync(Wire(ATurn()), null, CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Single(NotLogs(host.Sent));
        Assert.Equal("Foundry answered 403: Principal is not authorized", result["promptEmbedding"]!["error"]!.GetValue<string>());
    }

    // A refused send is reported as the send step with the turn's id, so a lost turn can be found and sent again.
    [Fact]
    public async Task A_refused_send_is_reported_as_the_send_step()
    {
        var host = Host(sendFailure: new InvalidOperationException("send refused"));

        var result = await host.EntryPoints.EmbedTurnAsync(Wire(ATurn()), null, CancellationToken.None);

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal("send", result["failure"]!["step"]!.GetValue<string>());
        Assert.Equal("InvalidOperationException: send refused", result["failure"]!["message"]!.GetValue<string>());
        Assert.Equal("d0881f", result["turnId"]!.GetValue<string>());
        Assert.True(result["bytes"]!.GetValue<int>() > 0);
        Assert.False(result["responseEmbedding"]!["embedded"]!.GetValue<bool>());
    }

    // An MCP client sends what was said and answered and nothing else, and the gateway names its channel: one function records both channels.
    [Fact]
    public async Task An_mcp_turn_of_prompt_and_response_alone_is_recorded_under_its_channel()
    {
        var host = Host();

        var result = await host.EntryPoints.EmbedTurnAsync(
            new JsonObject { ["prompt"] = "who is my father", ["response"] = "Harold.", ["Channel"] = "made up by the model" }, "claude", CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>());
        var row = JsonNode.Parse(host.Sent[0])!;
        Assert.Equal("who is my father", row["Prompt"]!.GetValue<string>());
        Assert.Equal("claude", row["Payload"]!["Channel"]!.GetValue<string>()); // the gateway's channel, not the body's
        Assert.Equal(TranscribeTurn.DefaultUserId, row["UserId"]!.GetValue<string>());
        Assert.Equal("[0.5,0.5,0.5]", row["PromptEmbedding"]!.ToJsonString()); // embedded here, since no Enrich ran
        Assert.Equal(32, result["turnId"]!.GetValue<string>().Length);
    }

    // The gateway names the signed-in person from the token it validated, so a user in the body, which a model wrote, never decides whose memory a turn joins.
    [Theory]
    [InlineData("4c2b6e1a-0000-0000-0000-000000000001", "4c2b6e1a-0000-0000-0000-000000000001", "a person the gateway signed in")]
    [InlineData(null, TranscribeTurn.DefaultUserId, "no person named, as before sign-in")]
    [InlineData("  ", TranscribeTurn.DefaultUserId, "a blank header, which names no one")]
    public void The_gateways_user_wins_over_the_bodys(string? user, string expected, string equivalenceClass)
    {
        var turn = new JsonObject { ["prompt"] = "who is my father", ["response"] = "Harold.", ["UserId"] = "made up by the model" };
        if (string.IsNullOrWhiteSpace(user))
            turn.Remove("UserId"); // a model's user is tested only beside a gateway's, the case it must lose

        var completed = TranscribeTurn.CompleteTurn(turn, "claude", user, DateTimeOffset.UnixEpoch);

        Assert.True(completed["UserId"]!.GetValue<string>() == expected, equivalenceClass);
    }

    // The gateway's name from the token is who the turn's person is called, so a summary names them; a model's name in the body loses to it.
    [Theory]
    [InlineData("Dana Example", "Dana Example", "a name the gateway forwarded")]
    [InlineData(null, "made up by the model", "no name forwarded, so the body's stands")]
    public void The_gateways_name_wins_over_the_bodys(string? userName, string expected, string equivalenceClass)
    {
        var turn = new JsonObject { ["prompt"] = "p", ["response"] = "r", ["UserDisplayName"] = "made up by the model" };

        var completed = TranscribeTurn.CompleteTurn(turn, "claude", "4c2b6e1a", DateTimeOffset.UnixEpoch, userName);

        Assert.True(completed["UserDisplayName"]!.GetValue<string>() == expected, equivalenceClass);
    }

    // The gateway escapes the name for the header; the function app reads it back whole, and a blank one is no name.
    [Theory]
    [InlineData("Dana%20Ex%C3%A1mple", "Dana Exámple", "an escaped name with an accent")]
    [InlineData("", null, "the header is blank")]
    [InlineData("Dana", "Dana", "a name with nothing to escape")]
    public void A_forwarded_name_is_read_back_whole(string header, string? expected, string equivalenceClass)
        => Assert.True(TranscribeTurn.ForwardedName(header) == expected, equivalenceClass);

    // A benchmark turn's summary is reused only for the same model, instruction and words; any change asks the model again.
    [Theory]
    [InlineData("claude-sonnet-5-5", "summarize", "Asked: dogs.", true)] // the same question again
    [InlineData("claude-haiku-5-5", "summarize", "Asked: dogs.", false)] // another model
    [InlineData("claude-sonnet-5-5", "restate", "Asked: dogs.", false)] // another instruction
    [InlineData("claude-sonnet-5-5", "summarize", "Asked: cats.", false)] // other words
    public void A_summary_is_reused_only_for_the_same_question(string model, string instruction, string prompt, bool same)
        => Assert.Equal(same, maas.Data.SummaryCache.Key("claude-sonnet-5-5", "summarize", "Asked: dogs.") == maas.Data.SummaryCache.Key(model, instruction, prompt));

    // Each summary job runs on the model its setting names, a small one when unset, and writes its own Caller, so the Costs page reads the two apart.
    [Theory]
    [InlineData(true, null, "claude-haiku-5-5", "restate")] // restating with no setting runs on a small model
    [InlineData(false, null, "claude-haiku-5-5", "summarize")] // chunking with no setting runs on a small model
    [InlineData(true, "claude-sonnet-5-5", "claude-sonnet-5-5", "restate")] // a setting moves restating back
    [InlineData(false, "claude-sonnet-5-5", "claude-sonnet-5-5", "summarize")] // a setting moves chunking back
    public void A_summary_job_runs_on_its_settings_model(bool restate, string? setting, string model, string caller)
    {
        string instruction = restate ? maas.Data.TurnSummary.RestateInstruction : maas.Data.TurnSummary.Instruction;
        string name = restate ? FunctionSettings.RestateModelSetting : FunctionSettings.SummarizeModelSetting;
        var settings = FunctionSettings.Read(key => key == name ? setting : null);
        Assert.Equal((model, caller), (settings.SummaryModelFor(instruction), maas.Data.TurnSummary.CallerFor(instruction)));
    }

    // Only a benchmark's invented turns are kept, so the cache never holds a person's own words.
    [Theory]
    [InlineData("automated", true)] // a benchmark history turn
    [InlineData("claude", false)] // a person through MCP
    [InlineData("windows", false)] // a person at the desktop
    [InlineData(null, false)] // no channel said
    public void Only_a_benchmarks_turns_are_kept(string? channel, bool kept)
        => Assert.Equal(kept, maas.Data.SummaryCache.Keeps(channel));

    // A benchmark's history is chunked once and its chunks used again, run after run, so one question asked twice meets the same memories; the cache
    // stood empty for two weeks because a row keeps its channel in its Payload and was asked for it elsewhere. A person's turn asks every time.
    [Theory]
    [InlineData("automated", true, 0, "a history turn chunked before asks no model")]
    [InlineData("automated", false, 3, "a history turn seen first asks once for each side and the restatement, and keeps each reply")]
    [InlineData("claude", true, 3, "a person's turn is never read from the cache")]
    public async Task A_benchmarks_history_turn_is_chunked_once_and_used_again(string channel, bool kept, int asks, string equivalenceClass)
    {
        const string reply = "fact: Tester has 25 new postcards";
        string frames = RoutedKustoScript.Frames(["Reply"], kept ? [[reply]] : []);
        int asked = 0;
        Task<(string, string)> Ask(string id, string text, CancellationToken token) { Interlocked.Increment(ref asked); return Task.FromResult((reply, string.Empty)); }
        var host = Host(kusto: new FunctionHttpScript().Reply(200, frames).Reply(200, frames).Reply(200, frames), summarize: Ask, restate: Ask);

        await host.EntryPoints.EmbedTurnAsync(new JsonObject { ["prompt"] = "I added 25 new postcards.", ["response"] = "That is a fine collection.", ["UserDisplayName"] = "Tester" },
            channel, CancellationToken.None);

        var records = host.Sent.Select(sent => JsonNode.Parse(sent)!).ToArray();
        int Count(string kind) => records.Count(sent => sent["RecordKind"]?.GetValue<string>() == kind);
        Assert.True(asks == asked, $"{equivalenceClass}: asked {asked}");
        Assert.Equal(channel == "automated" && !kept ? 3 : 0, Count(maas.Data.SendEvent.SummaryKind));
        Assert.Equal(3, Count(maas.Data.SendEvent.ChunkKind));
    }

    // While Silver follows Bronze a turn is handed on once its chunks are kept, both sides' and no joke, after them on the hub; a switch that can't be read is said and loses no turn.
    [Theory]
    [InlineData(true, "fact: Tester has 25 new postcards\njoke: Tester mailed the cat", 1, "on")]
    [InlineData(false, "fact: Tester has 25 new postcards", 0, "off, as it is until the owner says so")]
    [InlineData(true, "joke: Tester mailed the cat", 0, "nothing kept but a joke")]
    [InlineData(null, "fact: Tester has 25 new postcards", 0, "the switch could not be read")]
    public async Task A_turn_is_handed_on_once_its_bronze_is_kept(bool? on, string reply, int handed, string equivalenceClass)
    {
        var host = Host(summarize: (_, _, _) => Task.FromResult((reply, string.Empty)), silverFollows: () => on ?? throw new InvalidOperationException("busy"));

        var result = await host.EntryPoints.EmbedTurnAsync(new JsonObject { ["prompt"] = "I added 25 new postcards.", ["response"] = "That is a fine collection.", ["UserDisplayName"] = "Tester" }, "claude", CancellationToken.None);

        var records = host.Sent.Select(sent => JsonNode.Parse(sent)!).ToList();
        var landed = records.Where(sent => sent["RecordKind"]?.GetValue<string>() == maas.Data.SendEvent.BronzeLandedKind).ToList();
        Assert.True(result["ok"]!.GetValue<bool>() && handed == landed.Count, $"{equivalenceClass}: {landed.Count}");
        Assert.Equal(on is null, host.Sent.Any(sent => sent.Contains("was not handed on for its Silver", StringComparison.Ordinal)));
        if (handed == 0)
            return;
        Assert.True(records.IndexOf(landed[0]) > records.FindLastIndex(sent => sent["RecordKind"]?.GetValue<string>() == maas.Data.SendEvent.ChunkKind));
        Assert.Equal(["C1:Tester has 25 new postcards", "C2:Eve says Tester has 25 new postcards"], landed[0]["Bronze"]!.AsArray().Select(chunk => $"{chunk!["Label"]}:{chunk["Chunk"]}"));
    }

    // One person says something and is answered: enrich_prompt's two records are read by embed_turn first, then send_event's. Each side is made once under one id and one number, and Silver is
    // handed the whole turn once; where the prompt's half can't be had, the turn is made whole under a later number, so nothing is lost and nothing stands twice.
    [Theory]
    [InlineData("kept", "1 prompt + 1 answer, one writing, 2 asks", "the prompt is kept as it is said")]
    [InlineData("pasted", "1 prompt + 1 answer, one writing, 3 asks", "what was pasted came only with the answer")]
    [InlineData("refused", "1 prompt + 1 answer, one writing, 3 asks", "the model refused the prompt the first time")]
    [InlineData("never landed", "1 prompt + 1 answer, one writing, 3 asks", "its chunks can't be read back")]
    [InlineData("never seen", "1 prompt + 1 answer, one writing, 2 asks", "its record never reached embed_turn")]
    public async Task A_prompt_kept_before_its_answer_is_one_turn_with_it(string how, string expected, string equivalenceClass)
    {
        const string said = "My parrot Biscuit turned nine today.";
        var (entryPoints, prompts, sent, asks, whole) = KeepingHost(how);
        var opened = await prompts.OpenAsync("u1", said, CancellationToken.None);
        if (how != "never seen")
            await entryPoints.EmbedTurnsAsync([Encoding.UTF8.GetString(TranscribeEntryPoints.PromptRecordBytes(opened!, "u1", said, "claude", DateTimeOffset.UtcNow))], CancellationToken.None);
        Assert.DoesNotContain(sent, record => record["RecordKind"]!.GetValue<string>() is maas.Data.SendEvent.BronzeLandedKind or TranscribeTurn.TranscriptKind);

        // A writing is numbered by its millisecond, and an answer is never given in the one its prompt was said in.
        SpinWait.SpinUntil(() => maas.Data.Chunks.WriteAt(DateTimeOffset.UtcNow) > opened!.Prompt.Write);
        await entryPoints.SendEventAsync(new JsonObject { ["prompt"] = said, ["response"] = "Happy birthday to Biscuit.", ["pasted"] = how == "pasted" ? "a guest list" : "", ["kind"] = "transcript" }, "claude", "u1", CancellationToken.None);
        await entryPoints.EmbedTurnsAsync([sent[^1].ToJsonString()], CancellationToken.None);

        var chunks = sent.Where(record => record["RecordKind"]!.GetValue<string>() == maas.Data.SendEvent.ChunkKind).ToList();
        long newest = chunks.Max(chunk => chunk["Write"]!.GetValue<long>());
        var standing = chunks.Where(chunk => chunk["Write"]!.GetValue<long>() == newest).ToList();
        int Of(string author) => standing.Count(chunk => chunk["Author"]!.GetValue<string>() == author);
        Assert.True(expected == $"{Of(maas.Data.TranscriptLanes.UserSummaryAuthor)} prompt + {Of(maas.Data.TranscriptLanes.EveSummaryAuthor)} answer, one writing, {asks()} asks", $"{equivalenceClass}: {Of(maas.Data.TranscriptLanes.UserSummaryAuthor)}, {Of(maas.Data.TranscriptLanes.EveSummaryAuthor)}, {asks()}");
        Assert.All(chunks, chunk => Assert.Equal(opened!.TurnId, chunk["TranscriptId"]!.GetValue<string>()));
        // A turn that takes the place of its prompt's chunks is sent in one piece, so none of it stands without the rest.
        Assert.Equal(how is "kept" or "never seen" ? [] : [2], whole);

        var row = Assert.Single(sent, record => record["RecordKind"]!.GetValue<string>() == TranscribeTurn.TranscriptKind);
        Assert.Equal((opened!.TurnId, opened.TurnId, how != "never seen"), (row["TranscriptId"]!.GetValue<string>(), row["ExchangeId"]!.GetValue<string>(), row["Payload"]!["PromptKept"]!.GetValue<bool>()));
        var landed = Assert.Single(sent, record => record["RecordKind"]!.GetValue<string>() == maas.Data.SendEvent.BronzeLandedKind);
        Assert.Equal(["C1:UserSummary", "C2:EveSummary"], landed["Bronze"]!.AsArray().Select(chunk => $"{chunk!["Label"]}:{chunk["Key"]!.GetValue<string>().Split('|')[1]}"));

        // The steps of both halves are one making, numbered on, since a step is known by when it was made and its place.
        // Read as times, not text: JSON drops a time's trailing zeros, so 05.9Z would stand after 05.93Z.
        var steps = sent.Where(record => record["RecordKind"]!.GetValue<string>() == maas.Data.SendEvent.PromptStepKind).GroupBy(step => step["Made"]!.GetValue<DateTime>()).OrderBy(making => making.Key).Last().ToList();
        Assert.Equal(steps.Count, steps.Select(step => step["Step"]!.GetValue<int>()).Distinct().Count());
        Assert.Contains(steps, step => step["After"]!.GetValue<string>().Contains("nine", StringComparison.Ordinal));
        Assert.Contains(steps, step => step["After"]!.GetValue<string>().Contains("wishes", StringComparison.Ordinal));
    }

    // What is said and never answered stays in Bronze alone: no row in Transcripts, and nothing handed on for Silver.
    [Fact]
    public async Task A_prompt_never_answered_keeps_its_chunks_and_no_more()
    {
        var (entryPoints, prompts, sent, _, _) = KeepingHost("kept");
        var opened = await prompts.OpenAsync("u1", "My parrot Biscuit turned nine today.", CancellationToken.None);
        string record = Encoding.UTF8.GetString(TranscribeEntryPoints.PromptRecordBytes(opened!, "u1", "My parrot Biscuit turned nine today.", "claude", DateTimeOffset.UtcNow));

        await entryPoints.EmbedTurnsAsync([record], CancellationToken.None);
        // The hub hands a batch over again when the app grows.
        await entryPoints.EmbedTurnsAsync([record], CancellationToken.None);

        Assert.Single(sent, each => each["RecordKind"]!.GetValue<string>() == maas.Data.SendEvent.ChunkKind);
        Assert.DoesNotContain(sent, each => each["RecordKind"]!.GetValue<string>() is maas.Data.SendEvent.BronzeLandedKind or TranscribeTurn.TranscriptKind);
    }

    // A prompt is taken by the one turn that says its words, for the person who said them.
    [Fact]
    public async Task A_kept_prompt_is_taken_once_and_by_its_own_person()
    {
        var now = DateTimeOffset.UnixEpoch.AddYears(57);
        var prompts = new PromptsKept(new ManagerJobTests.Shelf(), AKey, () => now);
        var first = await prompts.OpenAsync("u1", "Yes, do it.", CancellationToken.None);
        Assert.Null(await prompts.OpenAsync("u1", " Yes, do it. ", CancellationToken.None)); // sent twice, with nothing between
        Assert.NotNull(await prompts.OpenAsync("u2", "Yes, do it.", CancellationToken.None)); // somebody else's

        Assert.Equal([first!.TurnId, null, null], (await prompts.ClaimAsync("u1", ["Yes, do it.\n", "Yes, do it.", "Not said before"], CancellationToken.None)).Select(each => each?.TurnId));
        var second = await prompts.OpenAsync("u1", "Yes, do it.", CancellationToken.None); // said again once answered
        Assert.NotEqual(first.TurnId, second!.TurnId);

        now += PromptsKept.Remembered;
        Assert.Null((await prompts.ClaimAsync("u1", ["Yes, do it."], CancellationToken.None))[0]);
    }

    private static Task<string> AKey(CancellationToken cancellationToken) => Task.FromResult("a secret");

    // What storage holds of a prompt can't be guessed from: its words' plain hash is not there, and only the same person's words under the same secret are found by it. An erase takes that person's alone.
    [Fact]
    public async Task What_is_kept_of_a_prompt_is_keyed_and_goes_with_an_erase()
    {
        var shelf = new ManagerJobTests.Shelf();
        var prompts = new PromptsKept(shelf, AKey);
        await prompts.OpenAsync("u1", "Yes, do it.", CancellationToken.None);
        await prompts.OpenAsync("u2", "Yes, do it.", CancellationToken.None);

        string kept = Assert.Single(shelf.Kept.Values);
        Assert.DoesNotContain(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("Yes, do it."))), kept, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, JsonNode.Parse(kept)!.AsObject().Select(each => each.Value!["Words"]!.GetValue<string>()).Distinct().Count());
        Assert.Null((await new PromptsKept(shelf, _ => Task.FromResult("another secret")).ClaimAsync("u1", ["Yes, do it."], CancellationToken.None))[0]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new PromptsKept(shelf, _ => Task.FromResult(string.Empty)).OpenAsync("u1", "No.", CancellationToken.None));

        var purge = new SharedPurgeEntryPoints((_, _) => Task.CompletedTask, (_, _) => Task.FromResult<IReadOnlyList<string>>(["t1"]), prompts);
        await purge.PurgeTranscriptsAsync(new JsonObject { ["userId"] = "u1" }, CancellationToken.None);
        Assert.Equal([null, "u2"], new[] { await prompts.ClaimAsync("u1", ["Yes, do it."], CancellationToken.None), await prompts.ClaimAsync("u2", ["Yes, do it."], CancellationToken.None) }.Select(claimed => claimed[0]?.Prompt.UserId));
    }

    // A turn made again is read by its highest number alone, so half of it landing would hide the whole one before: it goes in one batch or not at all, and one too large for that is told of in Logs.
    [Theory]
    [InlineData("taken", 1, 0, false, "one batch holds it")]
    [InlineData("refused", 0, 0, false, "the hub refused it, so the writing before stands")]
    [InlineData("too large", 1, 2, true, "no batch holds it, so it goes in parts")]
    public async Task A_turn_made_again_is_sent_whole(string hub, int redone, int alone, bool told, string equivalenceClass)
    {
        var sent = new List<JsonNode>();
        var kusto = new RoutedKustoScript()
            .Reply(csl => csl.Contains("| top 50 by Timestamp desc", StringComparison.Ordinal), 200, RoutedKustoScript.Frames(["TranscriptId", "UserId", "Timestamp", "Prompt", "Pasted", "Response", "UserDisplayName"],
                [["t1", "u1", "2026-12-01T00:00:00Z", "My parrot Biscuit turned nine today.", "", "Happy birthday to Biscuit.", "Alex"]]))
            .Reply(_ => true, 200, RoutedKustoScript.Frames(["Count"], [[1]]));
        var credential = new ScopeEchoCredential();
        var entryPoints = new TranscribeEntryPoints(new NonRetryingKustoClient(new HttpClient(kusto), credential, KustoUri, "evededb"), credential, new HttpClient(new FunctionHttpScript()),
            new FunctionSettings(KustoUri, "evededb", "https://evekv.vault.azure.net/", "eve-anthropic-key", "eveevhns.servicebus.windows.net", "records", "Functions.Invoke"),
            (bytes, _) => { lock (sent) sent.Add(JsonNode.Parse(bytes)!); return Task.CompletedTask; }, new ScriptedFoundry(_ => [0.5, 0.5, 0.5]).Embed(credential),
            summarize: (_, _, text, _) => Task.FromResult(("fact: " + (text.Contains("Speaking: Eve", StringComparison.Ordinal) ? "Eve wishes Biscuit a happy birthday" : "Biscuit turned nine"), string.Empty)),
            sendWhole: (_, _) => hub == "refused" ? throw new InvalidOperationException("busy") : Task.FromResult(hub == "taken"));

        var answer = await entryPoints.RedoOutdatedTurnsAsync(new JsonObject { ["most"] = 50 }, CancellationToken.None);

        Assert.True((redone, alone) == (answer["redone"]!.GetValue<int>(), sent.Count(record => record["RecordKind"]!.GetValue<string>() == maas.Data.SendEvent.ChunkKind)), $"{equivalenceClass}: {answer}");
        Assert.Equal(told, sent.Any(record => record.ToJsonString().Contains("too large for one send", StringComparison.Ordinal)));
    }

    // While Bronze Node is in use a turn's things are named beside its memories, in rows of one writing with what the prompt did, and while it is off nobody is asked. A side that can't be read keeps nothing,
    // so the dictionary's words stand for it, and the turn and its memories are kept all the same.
    [Theory]
    [InlineData("on", 1, "User biscuit animal,User alex person", "User alex owns biscuit", "INFO", "the person's side alone")]
    [InlineData("both", 2, "User biscuit animal,User alex person,Eve -1", "User alex owns biscuit", "INFO", "eve's side too, and nothing in it, which is one row")]
    [InlineData("off", 0, "", "", "", "no such prompt in use")]
    [InlineData("refused", 1, "", "", "WARN", "a model that did not answer")]
    [InlineData("history", 0, "", "", "", "a benchmark's turn")]
    public async Task A_turns_things_are_named_while_the_prompt_is_in_use(string how, int asks, string nodes, string edges, string level, string equivalenceClass)
    {
        var sent = new List<JsonNode>();
        var batches = new List<int>();
        int asked = 0;
        var kusto = new RoutedKustoScript().Reply(_ => true, 200, RoutedKustoScript.Frames(["Name"], [["Alex"]]));
        var credential = new ScopeEchoCredential();
        var prompt = maas.Data.ThingPrompts.BronzeNode with { Version = 2, Place = 10 };
        var named = new MakeBronzeNodes(_ => Task.FromResult<IReadOnlyList<maas.Data.ModelPrompt>>(how == "off" ? [] : [prompt]), _ => Task.FromResult(how == "both"), _ => Task.FromResult(maas.Data.KnownNodeTypes.BuiltWith), _ => "a-model",
            (sending, _, text, _) =>
            {
                Interlocked.Increment(ref asked);
                Assert.Equal(prompt.Words, sending.Sent);
                return Task.FromResult(how == "refused" ? (string.Empty, "the model refused") : text.Contains("Speaking: Eve", StringComparison.Ordinal) ? ("NONE", string.Empty)
                    : ("fact: node | Biscuit | animal\nfact: node | Alex | person\nfact: edge | Alex | owns | Biscuit\nfact: edge | Alex | is | proud", string.Empty));
            });
        var entryPoints = new TranscribeEntryPoints(new NonRetryingKustoClient(new HttpClient(kusto), credential, KustoUri, "evededb"), credential, new HttpClient(new FunctionHttpScript()),
            new FunctionSettings(KustoUri, "evededb", "https://evekv.vault.azure.net/", "eve-anthropic-key", "eveevhns.servicebus.windows.net", "records", "Functions.Invoke"),
            (bytes, _) => { lock (sent) sent.Add(JsonNode.Parse(bytes)!); return Task.CompletedTask; }, new ScriptedFoundry(_ => [0.5, 0.5, 0.5]).Embed(credential),
            summarize: (_, _, _, _) => Task.FromResult(("fact: Alex's parrot turned nine", string.Empty)),
            sendWhole: (records, _) => { lock (sent) { batches.Add(records.Count); sent.AddRange(records.Select(bytes => JsonNode.Parse(bytes)!)); } return Task.FromResult(true); }, bronzeNodes: named);
        var turn = new JsonObject { ["TurnId"] = "t-1", ["UserId"] = "u1", ["UserDisplayName"] = how == "history" ? maas.Data.AutomatedPersona.UserDisplayName : "Alex Lee", ["Prompt"] = "My parrot Biscuit turned nine today.", ["Response"] = "Happy birthday to Biscuit." };

        var answer = await entryPoints.EmbedTurnAsync(new JsonObject { ["turn"] = turn }, "claude", CancellationToken.None);

        List<JsonNode> Rows(string kind) => sent.Where(record => record["RecordKind"]!.GetValue<string>() == kind).ToList();
        string Text(JsonNode row, string name) => row[name]!.ToString();
        var things = Rows(maas.Data.SendEvent.BronzeNodeKind);
        Assert.True(answer["ok"]!.GetValue<bool>() && Rows(maas.Data.SendEvent.ChunkKind).Count == 2, $"{equivalenceClass}: {answer}");
        Assert.Equal((asks, nodes, edges, equivalenceClass), (asked, string.Join(",", things.Select(row => Text(row, "Author") + (row["Position"]!.GetValue<int>() < 0 ? " -1" : $" {Text(row, "NodeId")} {Text(row, "TypeId")}"))),
            string.Join(",", Rows(maas.Data.SendEvent.BronzeEdgeKind).Select(row => $"{Text(row, "Author")} {Text(row, "SourceId")} {Text(row, "Type")} {Text(row, "TargetId")}")), equivalenceClass));
        Assert.All(things, row => Assert.Equal(("u1", "t-1", "a-model", Text(things[0], "Write")), (Text(row, "UserId"), Text(row, "TranscriptId"), Text(row, "Model"), Text(row, "Write"))));
        var steps = Rows(maas.Data.SendEvent.PromptStepKind).Where(row => Text(row, "Tier") == "Bronze Node").ToList();
        Assert.Equal(asks, steps.Count);
        Assert.Equal(asks > 0 ? [things.Count + Rows(maas.Data.SendEvent.BronzeEdgeKind).Count + steps.Count] : Array.Empty<int>(), batches);
        var line = Rows(maas.Data.SendEvent.LogKind).SingleOrDefault(row => Text(row, "Message").StartsWith("Named ", StringComparison.Ordinal));
        Assert.Equal(level, line is null ? "" : Text(line, "Level"));
        // Each name is given the vector recall will find it by, whoever reads the rows today.
        Assert.Equal(how is "on" or "both" ? ["alex", "biscuit"] : [], Rows(maas.Data.SendEvent.EntityVectorKind).Select(row => Text(row, "Entity")).Order(StringComparer.Ordinal));
        if (how == "on")
            Assert.Matches(@"^Named 2 things and 1 joins in \d+ ms, 1 joins dropped, 1 things in no memory, prompts Bronze Node 2$", Text(line!, "Message"));
    }

    private static (TranscribeEntryPoints EntryPoints, PromptsKept Prompts, List<JsonNode> Sent, Func<int> Asks, List<int> Whole) KeepingHost(string how)
    {
        var whole = new List<int>();
        var sent = new List<JsonNode>();
        int asks = 0;
        var kusto = new RoutedKustoScript()
            .Reply(csl => csl.Contains(" and Write == ", StringComparison.Ordinal), 200, RoutedKustoScript.Frames(["Position", "Chunk", "Kind", "Created"], how == "never landed" ? [] : [[1, "Alex's parrot Biscuit turned nine", "fact", "2027-01-01T00:00:00Z"]]))
            .Reply(_ => true, 200, RoutedKustoScript.Frames(["Name"], [["Alex"]]));
        var credential = new ScopeEchoCredential();
        var settings = new FunctionSettings(KustoUri, "evededb", "https://evekv.vault.azure.net/", "eve-anthropic-key", "eveevhns.servicebus.windows.net", "records", "Functions.Invoke");
        var prompts = new PromptsKept(new ManagerJobTests.Shelf(), AKey, pause: (_, _) => Task.CompletedTask);
        var entryPoints = new TranscribeEntryPoints(new NonRetryingKustoClient(new HttpClient(kusto), credential, KustoUri, "evededb"), credential, new HttpClient(new FunctionHttpScript()), settings,
            (bytes, _) => { lock (sent) sent.Add(JsonNode.Parse(bytes)!); return Task.CompletedTask; },
            new ScriptedFoundry(_ => [0.5, 0.5, 0.5]).Embed(credential),
            summarize: (_, _, text, _) => Task.FromResult(Interlocked.Increment(ref asks) == 1 && how == "refused" ? (string.Empty, "the model refused")
                : text.Contains("Speaking: Eve", StringComparison.Ordinal) ? ("fact: Eve wishes Biscuit a happy birthday", string.Empty) : ("fact: Alex's parrot Biscuit turned nine", string.Empty)),
            silverFollows: _ => Task.FromResult(true), promptsKept: prompts,
            sendWhole: (records, _) => { lock (sent) { whole.Add(records.Count); sent.AddRange(records.Select(bytes => JsonNode.Parse(bytes)!)); } return Task.FromResult(true); });
        return (entryPoints, prompts, sent, () => asks, whole);
    }

    // A chat's confidence is kept with the turn, held to 0 to 100; a 0 is "I don't know", so the turn reads as not answered, and none given is unknown.
    [Theory]
    [InlineData(0, 0, false, "I don't know")]
    [InlineData(85, 85, true, "a sure answer")]
    [InlineData(140, 100, true, "past certain is certain")]
    [InlineData(null, null, true, "none given is unknown, not zero")]
    public void A_turn_keeps_its_answers_confidence(int? said, int? kept, bool answered, string equivalenceClass)
    {
        var turn = new JsonObject { ["prompt"] = "What are my dogs' names?", ["response"] = "I don't know." };
        if (said is not null)
            turn["confidence"] = said;
        var row = TranscribeTurn.BuildRow(TranscribeTurn.CompleteTurn(turn, "claude", "4c2b6e1a", DateTimeOffset.UnixEpoch));

        var payload = (JsonObject)row["Payload"]!;
        Assert.True((payload["Confidence"]?.GetValue<int>()) == kept && row["Answered"]!.GetValue<bool>() == answered, equivalenceClass);
    }

    // The redo finds a person's turns whose chunks landed before the current rule or never, newest first, and leaves a benchmark's history
    // and a turn still waiting for its first chunks alone.
    [Fact]
    public void The_redo_reads_a_persons_turns_an_older_rule_summarized_newest_first()
    {
        string query = maas.Data.RedoTurns.OutdatedQuery(50);
        Assert.Contains("let Since = datetime(2026-12-16T13:30:00Z);", query, StringComparison.Ordinal);
        Assert.Contains("tostring(Payload.Channel) != 'automated'", query, StringComparison.Ordinal);
        Assert.Contains($"Timestamp < ago({maas.Data.RedoTurns.SettleTime})", query, StringComparison.Ordinal);
        Assert.Contains("| where isnull(LastWritten) or LastWritten < Since", query, StringComparison.Ordinal);
        Assert.Contains("| top 50 by Timestamp desc", query, StringComparison.Ordinal);
        Assert.EndsWith("| count", maas.Data.RedoTurns.RemainingQuery(), StringComparison.Ordinal);
    }

    // A night's budget is held between one turn and MostPerRun, so a call stays inside the HTTP limit whatever it asks.
    [Theory]
    [InlineData(null, maas.Data.RedoTurns.MostPerRun, "nothing asked takes the budget")]
    [InlineData(0, 1, "too few is one")]
    [InlineData(10_000, maas.Data.RedoTurns.MostPerRun, "too many is the budget")]
    public void The_redo_holds_a_night_to_its_budget(int? asked, int expected, string equivalenceClass)
        => Assert.True(maas.Data.RedoTurns.Most(asked) == expected, equivalenceClass);

    // A restatement is kept from its "Asked:" on, so the summarizer's second thoughts before it never become memory.
    [Theory]
    [InlineData("Asked: dogs. Answered: three.", "Asked: dogs. Answered: three.", "a clean restatement")]
    [InlineData("Wait, no name was given. Asked: dogs. Answered: three.", "Asked: dogs. Answered: three.", "thinking written before it")]
    [InlineData("Asked: cats. Answered: NONE. Hmm, the format requires a single line. Asked: dogs. Answered: three.", "Asked: dogs. Answered: three.", "taken back and written again")]
    [InlineData("NONE", "", "nothing worth keeping")]
    public void A_restatement_keeps_only_what_starts_at_asked(string reply, string expected, string equivalenceClass)
        => Assert.True(maas.Data.TurnSummary.Restatement(reply) == expected, equivalenceClass);

    // A model writes the body of a gateway turn, so every id is minted and the conversation is the person's own for the day.
    [Fact]
    public void A_gateway_turn_takes_none_of_its_ids_from_the_body()
    {
        var turn = new JsonObject
        {
            ["prompt"] = "who is my father", ["response"] = "Harold.",
            ["TurnId"] = "someone-elses-turn", ["ExchangeId"] = "someone-elses-turn", ["ConversationId"] = "someone-elses-conversation",
            ["PreviousTurnId"] = "someone-elses-last-turn", ["Timestamp"] = "2001-01-01T00:00:00Z",
        };

        var completed = TranscribeTurn.CompleteTurn(turn, "claude", "4c2b6e1a", DateTimeOffset.UnixEpoch);

        Assert.Equal(32, completed["TurnId"]!.GetValue<string>().Length);
        Assert.Equal(completed["TurnId"]!.GetValue<string>(), completed["ExchangeId"]!.GetValue<string>());
        Assert.Equal("claude-4c2b6e1a-19700101", completed["ConversationId"]!.GetValue<string>());
        Assert.Null(completed["PreviousTurnId"]);
        Assert.StartsWith("1970-01-01", completed["Timestamp"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // What the person pasted rides on the turn apart from what they typed, so it never reads as their words and never enters the graph.
    [Theory]
    [InlineData("the log below", "ERROR at 05:47", "the log below", "ERROR at 05:47")] // typed words and a pasted log
    [InlineData("", "ERROR at 05:47", "", "ERROR at 05:47")] // only a paste: an empty prompt
    [InlineData("who is my father", null, "who is my father", "")] // nothing pasted
    public void Pasted_text_is_kept_apart_from_the_prompt(string prompt, string? pasted, string promptColumn, string pastedPayload)
    {
        var turn = new JsonObject { ["prompt"] = prompt, ["response"] = "Harold." };
        if (pasted is not null)
            turn["pasted"] = pasted;

        var row = TranscribeTurn.BuildRow(TranscribeTurn.CompleteTurn(turn, "claude", "4c2b6e1a", DateTimeOffset.UnixEpoch));

        Assert.Equal(promptColumn, row["Prompt"]!.GetValue<string>());
        Assert.Equal(pastedPayload, row["Payload"]!["Pasted"]!.GetValue<string>());
    }

    // The desktop's record already carries every id and its own channel, so completing it changes nothing it said.
    [Fact]
    public void Completing_a_whole_turn_keeps_what_it_carries()
    {
        var completed = TranscribeTurn.CompleteTurn(ATurn(), null, DateTimeOffset.UnixEpoch);

        Assert.Equal(ATurn().ToJsonString(), completed.ToJsonString());
    }

    // A turn that cannot be built fails at the build step and nothing is embedded or sent.
    [Fact]
    public async Task A_turn_that_cannot_be_built_is_reported_as_the_build_step_and_nothing_is_sent()
    {
        var host = Host();

        var result = await host.EntryPoints.EmbedTurnAsync(new JsonObject { ["turn"] = "not json" }, null, CancellationToken.None);

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal("", result["turnId"]!.GetValue<string>());
        Assert.Equal("build", result["failure"]!["step"]!.GetValue<string>());
        Assert.StartsWith("the turn was not JSON: ", result["failure"]!["message"]!.GetValue<string>());
        Assert.Empty(host.Sent);
        Assert.Empty(host.Foundry.Sent);
    }

    // The bytes reported are the record sent, exactly the row built, so the size in Logs is the size on the hub.
    [Fact]
    public async Task The_bytes_reported_are_the_bytes_sent_and_they_are_the_row()
    {
        var host = Host();

        var result = await host.EntryPoints.EmbedTurnAsync(Wire(ATurn()), null, CancellationToken.None);

        Assert.Equal(host.Sent[0].Length, result["bytes"]!.GetValue<int>());
        var row = TranscribeTurn.BuildRow(ATurn());
        row["PromptEmbedding"] = new JsonArray(0.5, 0.5, 0.5);
        Assert.Equal(row.ToJsonString(), host.Sent[0]);
    }

    // The Kusto address is the app setting's, so a query costs one token and one POST and no lookup.
    [Fact]
    public async Task The_embedding_query_goes_to_the_declared_cluster_as_the_managed_identity()
    {
        var host = Host();

        await host.EntryPoints.QueryRowsAsync("print Ready = 1", CancellationToken.None);

        var sent = Assert.Single(host.Kusto.Sent);
        Assert.Equal(KustoUri + "/v2/rest/query", sent.Url);
        Assert.Equal("Bearer token-for-https://api.kusto.windows.net/.default", sent.Headers["Authorization"]);
        Assert.Equal("""{"db":"evededb","csl":"print Ready = 1"}""", sent.Body);
    }

    // ---- send_event: the one record of a turn ----

    // send_event only puts the completed turn on the hub, embedding nothing, so the caller waits for one send and no Foundry call.
    [Fact]
    public async Task Send_event_sends_the_turn_and_embeds_nothing()
    {
        var host = Host();

        var result = await host.EntryPoints.SendEventAsync(
            new JsonObject { ["prompt"] = "who is my father", ["response"] = "Harold." }, "claude", "4c2b6e1a", CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>());
        var record = JsonNode.Parse(Assert.Single(host.Sent))!;
        Assert.Equal(TranscribeEntryPoints.TurnKind, record["RecordKind"]!.GetValue<string>());
        Assert.Equal("claude", record["Channel"]!.GetValue<string>());
        Assert.Equal(result["turnId"]!.GetValue<string>(), record["Turn"]!["TurnId"]!.GetValue<string>());
        Assert.Equal("4c2b6e1a", record["Turn"]!["UserId"]!.GetValue<string>());
        Assert.Empty(host.Foundry.Sent);
    }

    // embed_turn reads the turn send_event sent, embeds it and sends the Transcripts row under the same id, the person and channel kept.
    [Fact]
    public async Task Embed_turn_records_what_send_event_sent_with_its_vectors()
    {
        var host = Host();
        var sent = await host.EntryPoints.SendEventAsync(
            new JsonObject { ["prompt"] = "who is my father", ["response"] = "Harold." }, "claude", "4c2b6e1a", CancellationToken.None);

        var results = await host.EntryPoints.EmbedTurnsAsync([host.Sent[0]], CancellationToken.None);

        Assert.True(Assert.Single(results)["ok"]!.GetValue<bool>());
        var row = JsonNode.Parse(host.Sent[1])!;
        Assert.Equal("transcript", row["RecordKind"]!.GetValue<string>());
        Assert.Equal(sent["turnId"]!.GetValue<string>(), row["TranscriptId"]!.GetValue<string>());
        Assert.Equal("4c2b6e1a", row["UserId"]!.GetValue<string>());
        Assert.Equal("claude", row["Payload"]!["Channel"]!.GetValue<string>());
        Assert.NotNull(row["PromptEmbedding"]);
        Assert.Null(row["ResponseEmbedding"]);
    }

    // embed_turn asks for each speaker's chunks and sends each as a Chunks row with its own vector after the turn, keeping no prose summary on the
    // row; a side whose call fails makes no chunks, says why, and the turn is still recorded.
    [Fact]
    public async Task Embed_turn_chunks_each_speaker_and_keeps_no_summary()
    {
        var host = Host(summarize: (_, text, _) => Task.FromResult(text.EndsWith("Harold.", StringComparison.Ordinal) ? (string.Empty, "the model refused") : ("Alex's father is Harold.", string.Empty)));

        var result = await host.EntryPoints.EmbedTurnAsync(new JsonObject { ["prompt"] = "who is my father", ["response"] = "Harold." }, "claude", CancellationToken.None);

        var row = JsonNode.Parse(host.Sent[0])!;
        Assert.False(row.AsObject().ContainsKey("PromptSummary") || row.AsObject().ContainsKey("ResponseSummary"));
        Assert.Equal("the model refused", result["summaries"]!["ResponseSummaryError"]!.GetValue<string>());
        var fact = Assert.Single(host.Sent.Select(sent => JsonNode.Parse(sent)!), sent => sent["RecordKind"]?.GetValue<string>() == maas.Data.SendEvent.ChunkKind);
        Assert.Equal((maas.Data.SendEvent.ChunkKind, maas.Data.TranscriptLanes.UserSummaryAuthor, 1, "Alex's father is Harold.", row["TranscriptId"]!.GetValue<string>()),
            (fact["RecordKind"]!.GetValue<string>(), fact["Author"]!.GetValue<string>(), fact["Position"]!.GetValue<int>(), fact["Chunk"]!.GetValue<string>(), fact["TranscriptId"]!.GetValue<string>()));
        Assert.NotEmpty(fact["Embedding"]!.AsArray());
    }

    // Recall keeps a turn's highest Write, so every row of one writing says the same number and the same turn written again says a higher one.
    [Fact]
    public async Task Every_chunk_of_one_writing_carries_its_number_and_the_next_writing_a_higher_one()
    {
        var host = Host(summarize: (_, text, _) => Task.FromResult(("a fact\nanother fact", string.Empty)), restate: (_, _, _) => Task.FromResult(("a turn", string.Empty)));
        async Task<long[]> WriteAsync()
        {
            int before = host.Sent.Count;
            await host.EntryPoints.EmbedTurnAsync(new JsonObject { ["prompt"] = "who is my father", ["response"] = "Harold." }, "claude", CancellationToken.None);
            return host.Sent.Skip(before).Select(sent => JsonNode.Parse(sent)!).Where(sent => sent["RecordKind"]?.GetValue<string>() == maas.Data.SendEvent.ChunkKind).Select(sent => sent["Write"]!.GetValue<long>()).ToArray();
        }

        var first = await WriteAsync();
        await Task.Delay(5);
        var second = await WriteAsync();

        Assert.Equal(5, first.Length);
        Assert.True(first.Distinct().Count() == 1 && second.Distinct().Count() == 1 && first[0] > 0 && second[0] > first[0], $"{string.Join(",", first)} then {string.Join(",", second)}");
    }

    // A memory that could not be made is asked for once more where that may help, and said at ERROR where it still fails, since the turn itself answers
    // ok; joined to fnGenerate over a scripted Anthropic, so the drill is the failure it is for.
    [Theory]
    [InlineData(new[] { 529, 200 }, 2, 1, null)]                                  // busy once, then answered
    [InlineData(new[] { 529, 529 }, 2, 0, "the prompt: overloaded_error")]        // busy twice
    [InlineData(new[] { 429 }, 1, 0, "the prompt: rate_limit_error")]             // a refusal a second ask would only repeat
    [InlineData(new[] { 0 }, 1, 0, null)]                                         // nothing worth keeping, which is no failure
    public async Task Embed_turn_asks_again_and_says_what_it_did_not_remember(int[] answers, int asked, int chunks, string? said)
    {
        var anthropic = new FunctionHttpScript();
        foreach (int status in answers)
            anthropic.Reply(status is 0 ? 200 : status, status switch
            {
                0 => GenerateFunctionTests.OkBody("NONE"),
                200 => GenerateFunctionTests.OkBody("fact: Alex's father is Harold"),
                529 => GenerateFunctionTests.ErrorBody("overloaded_error", "overloaded_error"),
                _ => GenerateFunctionTests.ErrorBody("rate_limit_error", "rate_limit_error"),
            });
        var generate = GenerateFunctionTests.Host(anthropic).EntryPoints;
        var host = Host(summarize: (turnId, text, token) => AskForSummary.RunAsync(generate.GenerateAsync,
            GenerateFunctionTests.Arguments() with { Prompt = text }, token, TimeSpan.Zero));

        var result = await host.EntryPoints.EmbedTurnAsync(new JsonObject { ["prompt"] = "my father is Harold", ["response"] = "" }, "claude", CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal(asked, anthropic.Sent.Count);
        var sent = host.Sent.Select(record => JsonNode.Parse(record)!).ToArray();
        Assert.Equal(chunks, sent.Count(record => record["RecordKind"]?.GetValue<string>() == maas.Data.SendEvent.ChunkKind));
        var error = sent.SingleOrDefault(record => record["Level"]?.GetValue<string>() == maas.Data.LogLevels.Error);
        Assert.Equal(said is not null, error is not null);
        if (error is not null)
        {
            string message = error["Message"]!.GetValue<string>();
            Assert.Contains(said!, message, StringComparison.Ordinal);
            Assert.DoesNotContain("Harold", message, StringComparison.Ordinal);
            Assert.EndsWith("Turn " + result["turnId"]!.GetValue<string>(), message, StringComparison.Ordinal);
            // The turn's id is left out of the cause, or every lost turn would be an item of its own.
            Assert.DoesNotContain("Turn ", maas.Data.ErrorTriage.Cause(message), StringComparison.Ordinal);
        }
    }

    // Too many asks at once is waited out twice whatever it says of itself; any other refusal keeps its one more ask, or none.
    [Theory]
    [InlineData("busy,busy,ok", 3, true, "refused twice, then answered")]
    [InlineData("busy,busy,busy,ok", 3, false, "refused every time")]
    [InlineData("again,again,ok", 2, false, "another failure worth one more ask")]
    [InlineData("never,ok", 1, false, "a failure a second ask would only repeat")]
    public async Task A_summary_waits_out_too_many_asks_at_once(string replies, int asked, bool answered, string equivalenceClass)
    {
        var left = new Queue<string>(replies.Split(','));
        int asks = 0;
        var (summary, error) = await AskForSummary.RunAsync((_, _) =>
        {
            asks++;
            string reply = left.Dequeue();
            return Task.FromResult(reply == "ok" ? new JsonObject { ["ok"] = true, ["response"] = "fact: Rex barks" } : new JsonObject
            {
                ["ok"] = false,
                ["failure"] = new JsonObject { ["retryable"] = reply == "again", ["message"] = reply == "busy" ? "Number of Concurrent Requests across all models has exceeded the limit" : reply },
            });
        }, GenerateFunctionTests.Arguments(), CancellationToken.None, TimeSpan.Zero);

        Assert.True((asks, summary.Length > 0, error.Length > 0) == (asked, answered, !answered), $"{equivalenceClass}: {asks}, {summary}, {error}");
    }

    // What eve said is kept as her claim, and found by the claim alone, or every chunk of hers would sit nearer the next for its opening.
    [Theory]
    [InlineData("the answer says the lamp is amber", "Eve says the lamp is amber", "the lamp is amber", "as the model writes it though told not to")]
    [InlineData("The lamp is amber.", "Eve says the lamp is amber.", "The lamp is amber.", "the claim alone, as it is told to")]
    [InlineData("Rex is a beagle", "Eve says Rex is a beagle", "Rex is a beagle", "a name keeps its capital")]
    [InlineData("The answer asked whether Rex barks", "Eve asked whether Rex barks", "Eve asked whether Rex barks", "something she did other than say it")]
    [InlineData("Eve says that Rex barks", "Eve says Rex barks", "Rex barks", "already hers")]
    [InlineData("Eve's lamp is amber", "Eve says Eve's lamp is amber", "Eve's lamp is amber", "a thing of hers, which is still a claim")]
    public async Task What_eve_said_is_kept_as_hers_and_found_by_the_claim(string line, string kept, string claim, string equivalenceClass)
    {
        Assert.True(maas.Data.Chunks.SaidByEve(line) == (kept, claim), $"{equivalenceClass}: {maas.Data.Chunks.SaidByEve(line)}");

        var host = Host();
        var hers = await host.EntryPoints.EmbedChunksAsync("t-1", "u-1", maas.Data.TranscriptLanes.EveSummaryAuthor, line, DateTimeOffset.UnixEpoch, CancellationToken.None);
        var theirs = await host.EntryPoints.EmbedChunksAsync("t-1", "u-1", maas.Data.TranscriptLanes.UserSummaryAuthor, line, DateTimeOffset.UnixEpoch, CancellationToken.None);
        Assert.Equal((kept, line), (Assert.Single(hers.Chunks).Chunk, Assert.Single(theirs.Chunks).Chunk));
    }

    // Both sides of a turn are chunked by the words in force and the turn's line says which those were, or a change on the page would be saved and never used.
    [Theory]
    [InlineData(3, "chunk prompt version 3")] // Words from the Prompts table
    [InlineData(null, "chunk prompt in the code")] // The code's, where the table gave none
    public async Task Embed_turn_chunks_by_the_words_in_force(int? version, string says)
    {
        var asked = new System.Collections.Concurrent.ConcurrentBag<string>();
        var host = Host(summarize: (_, _, _) => Task.FromResult(("fact: Alex's father is Harold", string.Empty)), instructed: asked.Add,
            chunkPrompt: maas.Data.TurnSummary.Instruction with { Version = version, Words = "Words in force." });

        await host.EntryPoints.EmbedTurnAsync(new JsonObject { ["prompt"] = "my father is Harold", ["response"] = "Harold it is." }, "claude", CancellationToken.None);

        Assert.Equal(["Words in force.", "Words in force."], asked);
        Assert.EndsWith(says, JsonNode.Parse(host.Sent[^1])!["Message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // Chunks made and then refused by the hub are lost as surely as chunks never made, and are said the same way.
    [Fact]
    public async Task Embed_turn_says_when_its_chunks_could_not_be_sent()
    {
        var host = Host(sendFailure: new InvalidOperationException("the hub was busy"), failsToSend: record => JsonNode.Parse(record)!["RecordKind"]?.GetValue<string>() == maas.Data.SendEvent.ChunkKind,
            summarize: (_, _, _) => Task.FromResult(("fact: Alex's father is Harold", string.Empty)));

        var result = await host.EntryPoints.EmbedTurnAsync(new JsonObject { ["prompt"] = "my father is Harold", ["response"] = "" }, "claude", CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>());
        var error = Assert.Single(host.Sent.Select(record => JsonNode.Parse(record)!), record => record["Level"]?.GetValue<string>() == maas.Data.LogLevels.Error);
        Assert.Contains("its chunks were not sent: ", error["Message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("the hub was busy", error["Message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // What each Bronze prompt did to each side is kept a step a row once the chunks are sent; a benchmark's made-up history keeps none, and steps the hub refuses cost the turn nothing.
    [Theory]
    [InlineData("Alex", false, 2, "a person's turn")]
    [InlineData(maas.Data.AutomatedPersona.UserDisplayName, false, 0, "a benchmark's turn")]
    [InlineData("Alex", true, 2, "steps the hub refuses")]
    public async Task Embed_turn_keeps_what_each_bronze_prompt_did(string person, bool refused, int steps, string equivalenceClass)
    {
        bool IsStep(string record) => JsonNode.Parse(record)!["RecordKind"]?.GetValue<string>() == maas.Data.SendEvent.PromptStepKind;
        var host = Host(sendFailure: refused ? new InvalidOperationException("the hub was busy") : null, failsToSend: IsStep, summarize: (_, text, _) => Task.FromResult((text.EndsWith("Harold.", StringComparison.Ordinal) ? "NONE" : "fact: Alex's father is Harold", string.Empty)));

        var result = await host.EntryPoints.EmbedTurnAsync(new JsonObject { ["prompt"] = "my father is Harold", ["response"] = "Harold.", ["UserId"] = "person-1", ["UserDisplayName"] = person }, "claude", CancellationToken.None);

        var sent = host.Sent.Select(record => JsonNode.Parse(record)!).ToArray();
        var kept = sent.Where(record => IsStep(record.ToJsonString())).Select(record => $"{record["UserId"]} {record["Outcome"]} {record["MemoryId"]} {record["BronzeKeys"]!.AsArray().Count}").ToArray();
        Assert.True(result["ok"]!.GetValue<bool>() && sent.Any(record => record["RecordKind"]?.GetValue<string>() == maas.Data.SendEvent.ChunkKind), equivalenceClass);
        // A refused send is recorded here at the first of them, where it stops.
        Assert.Equal(new[] { "person-1 Added U1 1", "person-1 Found Nothing  0" }.Take(refused ? 1 : steps), kept);
        Assert.Equal(refused ? 1 : 0, sent.Count(record => record["Message"]?.GetValue<string>() is { } said && said.StartsWith("What the Bronze prompts did to a turn was not kept: ", StringComparison.Ordinal)));
    }

    // embed_turn restates the whole turn in one line, a summary chunk at Position 0 beside the person's own, told both sides; a model that
    // finds nothing to keep makes none.
    [Theory]
    [InlineData("Asked: who is my father. Answered: Harold.", 1)] // a restatement
    [InlineData("NONE", 0)]                                       // nothing worth keeping
    public async Task Embed_turn_restates_the_whole_turn_as_one_summary(string reply, int made)
    {
        string? asked = null;
        var host = Host(summarize: (_, _, _) => Task.FromResult((string.Empty, string.Empty)),
            restate: (_, text, _) => { asked = text; return Task.FromResult((reply, string.Empty)); });

        await host.EntryPoints.EmbedTurnAsync(new JsonObject { ["prompt"] = "who is my father", ["response"] = "Harold." }, "claude", CancellationToken.None);

        Assert.Contains("who is my father", asked, StringComparison.Ordinal);
        Assert.Contains("The answer:\nHarold.", asked, StringComparison.Ordinal);
        var summaries = host.Sent.Select(sent => JsonNode.Parse(sent)!).Where(sent => sent["RecordKind"]?.GetValue<string>() == maas.Data.SendEvent.ChunkKind).ToArray();
        Assert.Equal(made, summaries.Length);
        if (made > 0)
            Assert.Equal((maas.Data.TranscriptLanes.TurnSummaryAuthor, 0, maas.Data.ChunkKinds.Summary, reply),
                (summaries[0]["Author"]!.GetValue<string>(), summaries[0]["Position"]!.GetValue<int>(), summaries[0]["Kind"]!.GetValue<string>(), summaries[0]["Chunk"]!.GetValue<string>()));
    }

    // Bronze Padding: the chunker reads the transcript before, of the same conversation, under a line saying it is never chunked, so
    // "Get rid of them." can say what them is.
    [Fact]
    public async Task Embed_turn_reads_the_transcript_before_ahead_of_the_words()
    {
        string frames = RoutedKustoScript.Frames(["Timestamp", "Prompt", "Response"],
            [["2026-12-22T10:00:00Z", "What about the old summaries?", "The old summaries are still kept beside the chunks."]]);
        var asked = new List<string>();
        var host = Host(kusto: new FunctionHttpScript().Reply(200, frames).Reply(200, frames).Reply(200, frames),
            summarize: (_, text, _) => { lock (asked) asked.Add(text); return Task.FromResult(("fact: Alex wants the old summaries deleted", string.Empty)); },
            restate: (_, text, _) => { lock (asked) asked.Add(text); return Task.FromResult(("NONE", string.Empty)); });

        await host.EntryPoints.EmbedTurnAsync(new JsonObject { ["prompt"] = "Get rid of them.", ["response"] = "Removed the old summaries." }, "claude", CancellationToken.None);

        Assert.Equal(3, asked.Count);
        Assert.All(asked, text => Assert.StartsWith(maas.Data.ChunkPadding.Heading
            + "\n  The person: What about the old summaries?\n  Eve: The old summaries are still kept beside the chunks.\n", text, StringComparison.Ordinal));
        Assert.Contains(asked, text => text.EndsWith("\nGet rid of them.", StringComparison.Ordinal));
        // The new words begin after a line of their own, since a short message had the turn before filed as its own words.
        // Only the person's side is told a short order is worth keeping.
        Assert.EndsWith("\nGet rid of them.", Assert.Single(asked, text => text.Contains(maas.Data.ChunkPadding.OrdersAreKept, StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.All(asked, text => Assert.DoesNotContain("old summaries are still kept", text.Split(maas.Data.ChunkPadding.SaidNow)[1], StringComparison.Ordinal));
        Assert.Equal("Speaking: Alex\nyes", maas.Data.ChunkPadding.Padded("Speaking: Alex\nyes", string.Empty));
        string query = maas.Data.ChunkPadding.BronzeQuery("person-1", "claude-person-1-20261222", "t-2", DateTimeOffset.Parse("2026-12-22T10:05:00Z"));
        Assert.Contains("ConversationId == \"claude-person-1-20261222\"", query, StringComparison.Ordinal);
        Assert.Contains("| where Place <= Count", query, StringComparison.Ordinal);
        Assert.DoesNotContain("ConversationId", maas.Data.ChunkPadding.BronzeQuery("person-1", "", "t-2", DateTimeOffset.UnixEpoch), StringComparison.Ordinal);
    }

    // A turn whose words before could not be read is still chunked, and Logs says so without the query, which can hold what was said.
    [Fact]
    public async Task A_turn_chunked_without_what_was_said_before_it_says_so_in_logs()
    {
        const string refused = "{\"error\":{\"message\":\"Request is throttled: Transcripts | where Prompt == 'Harold'\"}}";
        var host = Host(kusto: new FunctionHttpScript().Reply(429, refused).Reply(429, refused).Reply(429, refused),
            summarize: (_, text, _) => Task.FromResult((text.Contains(maas.Data.ChunkPadding.SaidNow, StringComparison.Ordinal) ? string.Empty : "fact: Harold rests", string.Empty)));

        await host.EntryPoints.EmbedTurnAsync(new JsonObject { ["UserId"] = "person-1", ["prompt"] = "Let him rest.", ["response"] = "Resting." }, "claude", CancellationToken.None);

        var sent = host.Sent.Select(record => JsonNode.Parse(record)!).ToArray();
        Assert.Contains(sent, record => record["RecordKind"]?.GetValue<string>() == maas.Data.SendEvent.ChunkKind);
        var warned = Assert.Single(sent, record => record["Level"]?.GetValue<string>() == maas.Data.LogLevels.Warn);
        Assert.Equal("Chunked a turn without what was said before it, which could not be read: Azure Data Explorer answered 429", warned["Message"]!.GetValue<string>());
    }

    private static readonly DateTimeOffset Noon = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    // A turn said seconds after another is asked about before that one lands: it waits for it, and an older turn is never shown in its place.
    [Theory]
    [InlineData("a", 0, "", 2, "both before are there already")]
    [InlineData("a", 3, "", 2, "the one before lands while it waits")]
    [InlineData("a", 99, "b", 0, "the one before never lands, so the older one is not shown either")]
    [InlineData("other talk", 99, "", 2, "one of another conversation is not waited for")]
    [InlineData("other person", 99, "", 2, "nor one another person said")]
    [InlineData("held", 99, "", 2, "nor one handed in with the turn")]
    [InlineData("old", 99, "", 2, "nor one noted over an hour ago")]
    public async Task A_turn_waits_for_the_one_before_it_and_never_takes_an_older_one(string kind, int looksToLand, string missing, int shown, string equivalenceClass)
    {
        var time = Noon.AddMinutes(kind == "old" ? -61 : 0);
        int looks = 0;
        var said = new TurnsSaid(new ManagerJobTests.Shelf(), (query, _) => Task.FromResult(maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["TranscriptId"],
            looks++ >= looksToLand && query.Contains("\"b\"", StringComparison.Ordinal) ? [["a"], ["b"]] : [["a"]]))), () => time, (pause, _) => { time += pause; return Task.CompletedTask; });
        await said.NoteAsync([("a", "u1", "c1", Noon.AddSeconds(-40)), ("b", kind == "other person" ? "u2" : "u1", kind == "other talk" ? "c2" : "c1", Noon.AddSeconds(-11)), ("c", "u1", "c1", Noon)], CancellationToken.None);
        time = Noon;

        var waited = await said.BeforeAsync("u1", "c1", "c", Noon, 2, kind == "held" ? [Noon.AddSeconds(-11)] : [], CancellationToken.None);

        Assert.True((waited.Missing is null) == (missing.Length == 0) && new[] { Noon.AddSeconds(-40), Noon.AddSeconds(-11) }.Count(waited.Shows) == shown
            && waited.Waited == (missing.Length > 0 ? TurnsSaid.LongestWait : kind == "a" ? looksToLand * TurnsSaid.BetweenLooks : TimeSpan.Zero), $"{equivalenceClass}: {waited}");
    }

    // The words an older turn left are not shown for a turn that has not landed, and the turn itself is recorded without waiting; a benchmark's is recorded after its chunks, since its question is asked once it lands.
    [Theory]
    [InlineData("claude", true, "a chat's turn")]
    [InlineData(maas.Data.CostChannels.Automated, false, "a benchmark's turn")]
    public async Task A_turn_is_recorded_before_it_waits_and_chunked_without_an_older_turn(string channel, bool recordedFirst, string equivalenceClass)
    {
        var shelf = new ManagerJobTests.Shelf();
        var said = new TurnsSaid(shelf, (_, _) => Task.FromResult(maas.Data.KustoTable.Read(RoutedKustoScript.Frames(["TranscriptId"], []))), () => Noon, (_, _) => Task.Delay(1));
        await said.NoteAsync([("b", "u1", "c1", Noon.AddSeconds(-11))], CancellationToken.None);
        string older = RoutedKustoScript.Frames(["Timestamp", "Prompt", "Response"], [["2026-12-05T11:59:00Z", "What about the waffle?", "It stays."]]);
        var asked = new List<string>();
        TranscribeHost? host = null;
        bool recorded = false;
        host = Host(kusto: new FunctionHttpScript().Reply(200, older).Reply(200, older).Reply(200, older).Reply(200, older), turnsSaid: said,
            summarize: async (_, text, _) =>
            {
                await Task.Delay(300);
                lock (asked) { asked.Add(text); recorded = host!.Sent.Any(sent => sent.Contains("\"Can we use the icon?\"", StringComparison.Ordinal)); }
                return ("NONE", string.Empty);
            });
        var turn = new JsonObject { ["TurnId"] = "c", ["UserId"] = "u1", ["ConversationId"] = "c1", ["Timestamp"] = Noon.ToString("o"), ["Prompt"] = "Can we use the icon?", ["Response"] = "Yes.", ["Channel"] = channel };

        // A history load names its channel on the turn alone.
        var results = await host.EntryPoints.EmbedTurnsAsync([Encoding.UTF8.GetString(TranscribeEntryPoints.TurnRecordBytes(turn, null, false))], CancellationToken.None);

        Assert.True(Assert.Single(results)["ok"]!.GetValue<bool>(), equivalenceClass);
        Assert.NotEmpty(asked);
        Assert.All(asked, text => Assert.DoesNotContain("waffle", text, StringComparison.Ordinal));
        Assert.Equal((recordedFirst, recordedFirst, equivalenceClass), (recorded, shelf.Kept.Values.Single().Contains("\"c\"", StringComparison.Ordinal), equivalenceClass));
        Assert.Equal(recordedFirst, host.Sent.Any(sent => sent.Contains("chunked it without, since it never landed", StringComparison.Ordinal)));
    }

    // embed_turn reads every record on the hub, so it acts only on a turn record and never on its own Transcripts rows, which would loop.
    [Theory]
    [InlineData("""{"RecordKind":"transcript","TranscriptId":"t1"}""", "a Transcripts row, its own output")]
    [InlineData("""{"RecordKind":"log","Message":"m"}""", "another kind of record")]
    [InlineData("not json", "a record it cannot read")]
    public async Task Embed_turn_leaves_every_record_but_a_turn(string record, string equivalenceClass)
    {
        var host = Host();

        var results = await host.EntryPoints.EmbedTurnsAsync([record], CancellationToken.None);

        Assert.True(results.Count == 0 && host.Sent.Count == 0, equivalenceClass);
    }

    // An MCP client is shown one line for a recorded turn, and the desktop, asking for detail, the whole record its Deliver line reads.
    [Theory]
    [InlineData(false, "Sent turn")] // a client asking nothing: one line
    [InlineData(true, "\"bytes\"")] // the desktop asking for detail: the record
    public async Task Send_event_shows_one_line_unless_asked_for_detail(bool detail, string shows)
    {
        var host = Host();

        var record = await host.EntryPoints.SendEventAsync(new JsonObject { ["prompt"] = "p", ["response"] = "r" }, "claude", "4c2b6e1a", CancellationToken.None);

        Assert.Contains(shows, TranscribeEntryPoints.Shown(record, detail).ToJsonString(), StringComparison.Ordinal);
    }

    // A refused send is the failure, naming the turn it could not send, since nothing else was attempted.
    [Fact]
    public async Task A_refused_send_event_names_the_send_step()
    {
        var host = Host(sendFailure: new InvalidOperationException("send refused"));

        var result = await host.EntryPoints.SendEventAsync(new JsonObject { ["prompt"] = "p", ["response"] = "r" }, "claude", "4c2b6e1a", CancellationToken.None);

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal("send", result["failure"]!["step"]!.GetValue<string>());
        Assert.Equal(32, result["turnId"]!.GetValue<string>().Length);
    }

    // Over a route, send_event takes only kind transcript, so a caller, or a model, can send no other kind of record.
    [Theory]
    [InlineData("log", "another kind of record")]
    [InlineData("cost", "a record that would charge a call")]
    [InlineData("", "a blank kind")]
    public async Task Send_event_refuses_every_kind_but_transcript(string kind, string equivalenceClass)
    {
        var host = Host();

        var result = await host.EntryPoints.SendEventAsync(new JsonObject { ["kind"] = kind, ["prompt"] = "p", ["response"] = "r" }, "claude", "4c2b6e1a", CancellationToken.None);

        Assert.False(result["ok"]!.GetValue<bool>(), equivalenceClass);
        Assert.Equal("kind", result["failure"]!["step"]!.GetValue<string>());
        Assert.Empty(host.Sent);
    }

    // A body naming no kind is a transcript, as the desktop's and Claude's are, and so is one naming it.
    [Theory]
    [InlineData(null, "no kind, as every channel sends today")]
    [InlineData("transcript", "kind transcript named")]
    public async Task Send_event_takes_a_transcript(string? kind, string equivalenceClass)
    {
        var host = Host();
        var body = new JsonObject { ["prompt"] = "p", ["response"] = "r" };
        if (kind is not null)
            body["kind"] = kind;

        var result = await host.EntryPoints.SendEventAsync(body, "claude", "4c2b6e1a", CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>(), equivalenceClass);
        Assert.Equal(TranscribeEntryPoints.TurnKind, JsonNode.Parse(host.Sent[0])!["RecordKind"]!.GetValue<string>());
    }

    // ---- a spoken call: send_event's list of sayings ----

    private static JsonObject CallBody(string call, string prompt = "", string response = "")
        => new() { ["prompt"] = prompt, ["response"] = response, ["confidence"] = 90, ["call"] = call };

    // A call read back as one turn a saying, oldest first, each its own answer and time and the person the gateway named, is what the list is for.
    [Theory]
    [InlineData("", 3, "a call alone")]
    [InlineData("So what is next?", 4, "a call and the message after it, a turn of its own")]
    public async Task A_spoken_call_is_recorded_saying_by_saying(string prompt, int turns, string equivalenceClass)
    {
        var host = Host();
        string call = """
            [{"prompt":"Yes.","response":"Then it stays lit.","saidAt":"2026-12-24T09:14-06:00"},
             {"prompt":"No.","response":"The bell rests.","saidAt":"2026-12-24T09:14-06:00"},
             {"prompt":"Is the lamp lit?","response":"It is. Leave it lit?","saidAt":"2026-12-24T15:13:30Z"}]
            """;

        var result = await host.EntryPoints.SendEventAsync(CallBody(call, prompt), "claude", "4c2b6e1a", CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>(), equivalenceClass);
        Assert.StartsWith("Sent 3 sayings of the call", TranscribeEntryPoints.Shown(result, false).ToString(), StringComparison.Ordinal);
        var records = host.Sent.Select(sent => JsonNode.Parse(sent)!).ToArray();
        Assert.Equal(turns, records.Length);
        Assert.Equal([("Is the lamp lit?", "It is. Leave it lit?", "2026-12-24T15:13:30.0000000Z"), ("Yes.", "Then it stays lit.", "2026-12-24T15:14:00.0000000Z"), ("No.", "The bell rests.", "2026-12-24T15:14:00.0010000Z")],
            records.Take(3).Select(record => (record["Turn"]!["Prompt"]!.GetValue<string>(), record["Turn"]!["Response"]!.GetValue<string>(), record["Turn"]!["Timestamp"]!.GetValue<string>())));
        Assert.All(records, record => Assert.Equal("4c2b6e1a", record["Turn"]!["UserId"]!.GetValue<string>()));
        Assert.Equal(turns, records.Select(record => record["Turn"]!["TurnId"]!.GetValue<string>()).Distinct().Count());
        Assert.Equal([0, 1, 2, 3], records.Select(record => (record["Before"] as JsonArray)?.Count ?? 0).Concat([3]).Take(4));
    }

    // One saying that cannot be placed refuses the whole send with nothing kept, so the chat mends it and sends again without doubling the rest.
    [Theory]
    [InlineData("""[{"prompt":"a","saidAt":"2026-12-24T09:14-06:00"},{"prompt":"b","saidAt":"2999-01-01T00:00:00Z"}]""", "has not happened yet", "a time in the future")]
    [InlineData("""[{"prompt":"a","saidAt":"this morning"}]""", "not a time", "words for a time")]
    [InlineData("""[{"prompt":"a","saidAt":"2026-12-24T09:14:05"}]""", "not a time with its offset", "no offset")]
    [InlineData("""[{"prompt":"a"}]""", "not a time", "no time")]
    [InlineData("""[{"saidAt":"2026-12-24T09:14-06:00"}]""", "neither a prompt nor a response", "nothing said")]
    [InlineData("he said yes", "was not a list", "text that is not a list")]
    public async Task A_call_that_cannot_be_read_keeps_nothing(string call, string says, string equivalenceClass)
    {
        var host = Host();

        var result = await host.EntryPoints.SendEventAsync(CallBody(call, "and this"), "claude", "4c2b6e1a", CancellationToken.None);

        Assert.False(result["ok"]!.GetValue<bool>(), equivalenceClass);
        Assert.Contains(says, result["failure"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(host.Sent);
    }

    // A chat that runs a talk together as one prompt is told so on the spot, and its turn is kept as sent; anything else typed with a slash is not a talk.
    [Theory]
    [InlineData("Is the lamp lit? / Yes. / Leave it", 3, "three sayings, the last cut short")]
    [InlineData("He said \"now.\" / All right.", 2, "a saying that ends in a quotation mark")]
    [InlineData("Is the lamp lit?", 0, "one saying")]
    [InlineData("the page is under Settings / Users", 0, "a path typed with a slash")]
    [InlineData("Read https://example.com/a. Then stop.", 0, "a slash with no space around it")]
    [InlineData("", 0, "no words")]
    public async Task A_talk_run_together_is_kept_and_the_chat_is_told(string prompt, int sayings, string equivalenceClass)
    {
        var host = Host();

        var result = await host.EntryPoints.SendEventAsync(CallBody("", prompt, "Done."), "claude", "4c2b6e1a", CancellationToken.None);

        string shown = TranscribeEntryPoints.Shown(result, false).ToString();
        Assert.StartsWith("Sent turn ", shown, StringComparison.Ordinal);
        Assert.True(shown.Contains($"ran {sayings} sayings together", StringComparison.Ordinal) == sayings > 0 && shown.Contains("together", StringComparison.Ordinal) == sayings > 0, equivalenceClass);
        Assert.Equal(prompt, JsonNode.Parse(Assert.Single(host.Sent))!["Turn"]!["Prompt"]?.GetValue<string>() ?? string.Empty);
    }

    // An empty list is a chat with no call to send, which records its turn as if the list were left out.
    [Fact]
    public async Task An_empty_call_records_the_turn_alone()
    {
        var host = Host();

        var result = await host.EntryPoints.SendEventAsync(CallBody("[]", "hello", "Hello."), "claude", "4c2b6e1a", CancellationToken.None);

        Assert.StartsWith("Sent turn ", TranscribeEntryPoints.Shown(result, false).ToString(), StringComparison.Ordinal);
        Assert.Null(JsonNode.Parse(Assert.Single(host.Sent))!["Sent"]);
    }

    // Re-Chunk reads on from the newest date it has read, so a saying's chunks dated when it was said could be passed over; they carry when it was
    // sent, its transcript when it was said, and its padding the saying before, which has not landed.
    [Fact]
    public async Task A_sayings_chunks_are_dated_when_it_was_sent()
    {
        var host = Host(kusto: new FunctionHttpScript().Reply(200, RoutedKustoScript.Frames(["Timestamp", "Prompt", "Response"], [])).Reply(200, RoutedKustoScript.Frames(["Timestamp", "Prompt", "Response"], [])),
            summarize: (_, _, _) => Task.FromResult(("fact: The lamp is lit", string.Empty)));
        var begun = DateTimeOffset.UtcNow.AddSeconds(-1);
        await host.EntryPoints.SendEventAsync(CallBody("""[{"prompt":"Is the \"lamp\" lit?","response":"It is.","saidAt":"2026-12-24T09:13-06:00"},{"prompt":"Leave it so.","response":"It stays lit.","saidAt":"2026-12-24T09:14-06:00"}]"""), "claude", "4c2b6e1a", CancellationToken.None);
        string second = host.Sent[1];

        await host.EntryPoints.EmbedTurnsAsync([second], CancellationToken.None);

        var sent = host.Sent.Skip(2).Select(record => JsonNode.Parse(record)!).ToArray();
        Assert.Equal("2026-12-24T15:14:00.0000000Z", sent.Single(record => record["RecordKind"]!.GetValue<string>() == TranscribeTurn.TranscriptKind)["Timestamp"]!.GetValue<string>());
        var chunks = sent.Where(record => record["RecordKind"]!.GetValue<string>() == maas.Data.SendEvent.ChunkKind).ToArray();
        Assert.NotEmpty(chunks);
        Assert.All(chunks, chunk => Assert.True(DateTimeOffset.Parse(chunk["Created"]!.ToString(), System.Globalization.CultureInfo.InvariantCulture) > begun));
        Assert.Contains(host.Kusto.Sent, asked => asked.Body.Contains("datatable(Timestamp: datetime", StringComparison.Ordinal) && asked.Body.Contains("lamp", StringComparison.Ordinal));
    }

    // A scheduled run's report is one Logs row of type scheduled naming its job, and no turn, since developers write no memory.
    [Theory]
    [InlineData("(scheduled task: Hourly 15) run of 4:17 PM", "Hourly 15", "a developer's report, as each run sends it")]
    [InlineData("  (Scheduled Task: Nightly) run", "Nightly", "leading space and other case still a run's")]
    public async Task A_scheduled_run_is_logged_and_never_transcribed(string prompt, string job, string equivalenceClass)
    {
        var host = Host();

        var result = await host.EntryPoints.SendEventAsync(new JsonObject { ["prompt"] = prompt, ["response"] = "Nothing changed" }, "claude", "4c2b6e1a", CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>(), equivalenceClass);
        Assert.Empty(NotLogs(host.Sent));
        var row = JsonNode.Parse(Assert.Single(host.Sent))!;
        Assert.Equal(maas.Data.LogTypes.Scheduled, row["Type"]!.GetValue<string>());
        Assert.Equal(job, row["Activity"]!.GetValue<string>());
        Assert.Equal("Nothing changed", row["Message"]!.GetValue<string>());
        Assert.Contains("writes no memory", TranscribeEntryPoints.Shown(result, false).ToJsonString(), StringComparison.Ordinal);
    }

    // The prefix counts only at the start: the person quoting it mid-sentence is still the person's turn.
    [Fact]
    public async Task A_prompt_quoting_the_scheduled_prefix_mid_sentence_is_still_a_turn()
    {
        var host = Host();

        await host.EntryPoints.SendEventAsync(new JsonObject { ["prompt"] = "why does \"(scheduled task\" show up", ["response"] = "r" }, "claude", "4c2b6e1a", CancellationToken.None);

        Assert.Equal(TranscribeEntryPoints.TurnKind, JsonNode.Parse(host.Sent[0])!["RecordKind"]!.GetValue<string>());
    }

    // ---- embedding: skipped, failed, and timed ----

    // An empty prompt or one already embedded makes no call, so nothing is paid for twice.
    [Theory]
    [InlineData("PromptEmbedding", "[0.5]", "the caller sent a vector")] // a caller's vector is kept, not replaced
    [InlineData("Prompt", "\"\"", "the turn has no prompt to embed")] // nothing to embed
    [InlineData("Prompt", "\"   \"", "the turn has no prompt to embed")] // only whitespace to embed
    public async Task Embedding_is_skipped_without_a_call_when_there_is_nothing_to_do(string field, string value, string reason)
    {
        var turn = ATurn();
        turn[field] = JsonNode.Parse(value);
        var row = TranscribeTurn.BuildRow(turn);

        var result = await TranscribeTurn.EmbedPromptAsync(row,
            (_, _) => throw new InvalidOperationException("no call should be made"), CancellationToken.None);

        Assert.Equal(new JsonObject { ["embedded"] = false, ["reason"] = reason }.ToJsonString(), result.ToJsonString());
    }

    // A fault reaching Foundry is reported and the row left without a vector, rather than failing the turn.
    [Fact]
    public async Task A_fault_reaching_foundry_while_embedding_is_reported_not_raised()
    {
        var row = TranscribeTurn.BuildRow(ATurn());

        var result = await TranscribeTurn.EmbedPromptAsync(row,
            (_, _) => throw new HttpRequestException("Connection refused"), CancellationToken.None);

        Assert.Equal("""{"embedded":false,"error":"HttpRequestException: Connection refused"}""", result.ToJsonString());
        Assert.Null(row["PromptEmbedding"]);
    }

    // Foundry's answer read into one vector per input, by each item's index, or the reason for none.
    [Theory]
    [InlineData(200, """{"data":[{"index":0,"embedding":[0.5,1]}]}""", 2, "", "a vector of numbers")]
    [InlineData(200, """{"data":[]}""", 0, "Foundry returned no vector for this text", "an answer that holds no vector")]
    [InlineData(200, """{"data":[{"index":0,"embedding":[0.5,"x"]}]}""", 0, "Foundry returned no vector for this text", "a vector holding something that is not a number")]
    [InlineData(403, """{"error":{"message":"denied"}}""", 0, "Foundry answered 403: denied", "a refusal with Foundry's reason")]
    [InlineData(500, "not json", 0, "Foundry answered 500", "a refusal with no reason given")]
    public void The_vector_is_read_with_the_reason_when_there_is_none(int status, string body, int dimensions, string refusal, string equivalenceClass)
    {
        var read = Assert.Single(EmbedText.ReadVectors(status, body, 1));

        Assert.True((read.Vector?.Count ?? 0, read.Refusal) == (dimensions, refusal), equivalenceClass);
    }

    // Each input's vector is matched by its index, so an answer listed out of order still lands on the right text.
    [Fact]
    public void Vectors_are_matched_to_their_texts_by_index()
    {
        var read = EmbedText.ReadVectors(200, """{"data":[{"index":1,"embedding":[2.0]},{"index":0,"embedding":[1.0]}]}""", 2);

        Assert.Equal([1.0, 2.0], read.Select(embedding => embedding.Vector![0]).ToArray());
    }

    // The embedding request is the list of texts as Foundry expects, so one call embeds them all, each asked at the stored vector size.
    [Fact]
    public void The_request_body_is_the_list_of_texts()
        => Assert.Equal("""{"input":["Harold.","dogs"],"dimensions":1024}""", EmbedText.RequestBody(["Harold.", "dogs"]));

    // An empty text is never sent, since Foundry refuses a whole request that holds one.
    [Fact]
    public async Task An_empty_text_is_refused_without_a_call()
    {
        var foundry = new ScriptedFoundry();

        var read = await foundry.Embed()(["Harold.", "  "], CancellationToken.None);

        Assert.Equal(EmbedText.NoText, read[1].Refusal);
        Assert.Equal(["Harold."], foundry.Inputs);
    }

    // With no Foundry setting the call fails naming the setting, which Deploy All writes.
    [Fact]
    public async Task Embed_text_without_its_setting_names_the_setting()
    {
        var embed = new EmbedText(new HttpClient(new ScriptedFoundry()), new ScopeEchoCredential(), null);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => embed.EmbedAsync("Harold.", CancellationToken.None));

        Assert.Contains(FunctionSettings.FoundryEmbeddingsUriSetting, error.Message, StringComparison.Ordinal);
    }

    // ---- the shape is pinned ----

    // The record's shape is pinned to the hash past rows carry, so a change to the row is a change to its hash in the same commit.
    [Fact]
    public void The_shape_is_pinned_to_the_hash_past_rows_carry()
    {
        var report = TranscribeEntryPoints.Fingerprint();

        Assert.True(report["matchesSource"]!.GetValue<bool>());
        Assert.Equal("bfc4411092de150b9548c91b4f0c9c0ca174f98cbaf5b45695159fd7b7059326", report["sha256"]!.GetValue<string>());
        Assert.Equal(GenerateFunctionTests.Sha256(TranscribeTurn.RecordShape), report["sha256"]!.GetValue<string>());
        Assert.Equal(report["sha256"]!.GetValue<string>(), report["declared"]!.GetValue<string>());
        Assert.Equal(878, report["bytes"]!.GetValue<int>());
    }

    // Every name the declared shape lists is in the row built, so the shape cannot describe a row that is not sent.
    [Fact]
    public void Every_name_the_shape_declares_is_a_name_the_row_carries()
    {
        var row = TranscribeTurn.BuildRow(ATurn());
        var lines = TranscribeTurn.RecordShape.Split('\n')
            .Where(line => line.Contains(':'))
            .ToDictionary(line => line[..line.IndexOf(':')], line => line[(line.IndexOf(':') + 1)..]);

        foreach (string column in lines["columns"].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            Assert.True(row.ContainsKey(column), column);

        foreach (string key in lines["payload"].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            Assert.True(row["Payload"]!.AsObject().ContainsKey(key), key);

        foreach (string key in lines["delivery"].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            Assert.True(row["Payload"]!["Delivery"]!.AsObject().ContainsKey(key), key);
    }

    // The user and the turn before are columns of their own, so recall filters and follows them without parsing Payload.
    [Theory]
    [InlineData("turn-before", "turn-before")] // a turn that follows another names it
    [InlineData(null, "")]                     // a conversation's first turn, or a caller that does not say, names none
    public void The_row_carries_its_user_and_the_turn_before_as_columns(string? previous, string expected)
    {
        var turn = ATurn();
        if (previous is not null)
            turn["PreviousTurnId"] = previous;

        var row = TranscribeTurn.BuildRow(turn);

        Assert.Equal(expected, row["PreviousTurnId"]!.GetValue<string>());
        Assert.Equal(row["Payload"]!["UserId"]!.GetValue<string>(), row["UserId"]!.GetValue<string>());
    }

    // A turn Eve could not answer is marked, so recall leaves it out; a client that does not say is taken as answered.
    [Theory]
    [InlineData(false, false, "the model ended with the no-answer tag")]
    [InlineData(true, true, "an ordinary answer")]
    [InlineData(null, true, "a client older than the column")]
    public void The_row_says_whether_eve_answered(bool? answered, bool expected, string equivalenceClass)
    {
        var turn = ATurn();
        if (answered is { } said)
            turn["Answered"] = said;

        Assert.True(expected == TranscribeTurn.BuildRow(turn)["Answered"]!.GetValue<bool>(), equivalenceClass);
    }

    // Ingestion maps by name, and past rows carry the keys in this order.
    [Fact]
    public void The_row_and_its_payload_keep_the_recorded_key_order()
    {
        var row = TranscribeTurn.BuildRow(ATurn());

        Assert.Equal(
            new[] { "TranscriptId", "Timestamp", "ConversationId", "ExchangeId", "Role", "Prompt", "PromptEmbedding", "PackedPrompt",
                    "Response", "ResponseEmbedding", "PackerVersion", "Payload", "UserId", "PreviousTurnId", "Answered", "RecordKind" },
            row.Select(pair => pair.Key));
        Assert.Equal(
            new[] { "UserId", "UserDisplayName", "Source", "AppVersion", "TranscribedBy", "Channel", "Model", "Provider", "InterpretedBy",
                    "Memory", "Analyze", "Interpretation", "Recall", "FoundryHost", "FoundryProject", "ConnectionId", "ArmMs",
                    "StopReason", "ConfigRow", "Delivery", "Timings", "Test", "Thread", "ThreadTurns", "Pasted", "Confidence", "PromptKept" },
            row["Payload"]!.AsObject().Select(pair => pair.Key));
        Assert.Equal(
            new[] { "Delivered", "Characters", "Voice", "SynthesisMs", "AudioMs", "Detail" },
            row["Payload"]!["Delivery"]!.AsObject().Select(pair => pair.Key));
    }

    // ---- one record, whichever channel sent the turn ----

    // An absent key never has to be told apart from an empty one.
    [Fact]
    public void A_key_neither_channel_filled_is_written_rather_than_omitted()
    {
        var payload = TranscribeTurn.BuildRow(ATurn())["Payload"]!;

        Assert.Equal("", payload["ConnectionId"]!.GetValue<string>());
        Assert.Equal(0, payload["ArmMs"]!.GetValue<long>());
        Assert.Equal("", payload["StopReason"]!.GetValue<string>());
    }

    // A row is an Exchange and keeps the embeddings the channel sent, so a desktop vector is not made again.
    [Fact]
    public void The_row_is_an_exchange_and_carries_the_embeddings_it_was_given()
    {
        var turn = ATurn();
        turn["PromptEmbedding"] = JsonNode.Parse("[0.25, -0.5]");
        var row = TranscribeTurn.BuildRow(turn);

        Assert.Equal("Exchange", row["Role"]!.GetValue<string>());
        Assert.False(row.ContainsKey("Text"));
        Assert.Equal("[0.25,-0.5]", row["PromptEmbedding"]!.ToJsonString());
        Assert.Null(row["ResponseEmbedding"]);
    }

    // A turn sent with no embedding records none, so Data Explorer knows to make it.
    [Fact]
    public void A_turn_without_an_embedding_records_none_rather_than_inventing_one()
        => Assert.Null(TranscribeTurn.BuildRow(ATurn())["PromptEmbedding"]);

    // A number is stored as past rows stored it, so a query over old and new rows reads one column.
    [Theory]
    [InlineData("12", 12)] // a whole number
    [InlineData("3.7", 3)] // a float, truncated as int() truncates
    [InlineData("true", 0)] // a boolean counts as nothing
    [InlineData("\"5\"", 0)] // a number sent as a string counts as nothing
    [InlineData("null", 0)] // a null counts as nothing
    public void A_number_is_normalised_the_way_past_rows_were(string value, long expected)
    {
        var turn = ATurn();
        turn["ArmMs"] = JsonNode.Parse(value);

        Assert.Equal(expected, TranscribeTurn.BuildRow(turn)["Payload"]!["ArmMs"]!.GetValue<long>());
    }

    // Text is trimmed and a structured value passes only as an object or a list, so a stray string never sits where a record is expected.
    [Fact]
    public void Text_is_stripped_and_a_structured_value_passes_through_only_as_an_object_or_list()
    {
        var turn = ATurn();
        turn["Prompt"] = "  who is my father \n";
        turn["Recall"] = "not structured";

        var row = TranscribeTurn.BuildRow(turn);

        Assert.Equal("who is my father", row["Prompt"]!.GetValue<string>());
        Assert.Null(row["Payload"]!["Recall"]);
        Assert.Equal("""{"GenericInterpretation":"a question about family"}""", row["Payload"]!["Interpretation"]!.ToJsonString());
    }

    // ---- how delivery went is part of the record ----

    // The row records the delivery, since it is written after the answer went out.
    [Fact]
    public void Delivery_is_recorded_because_the_row_is_written_after_the_answer_went_out()
    {
        var turn = ATurn();
        turn["Delivery"] = JsonNode.Parse("""
            {"Delivered":true,"Characters":547,"Voice":"spoken in full through Foundry","SynthesisMs":1300,"AudioMs":2100,"Detail":""}
            """);

        var delivery = TranscribeTurn.BuildRow(turn)["Payload"]!["Delivery"]!;

        Assert.True(delivery["Delivered"]!.GetValue<bool>());
        Assert.Equal(547, delivery["Characters"]!.GetValue<long>());
        Assert.Equal("spoken in full through Foundry", delivery["Voice"]!.GetValue<string>());
        Assert.Equal(1300, delivery["SynthesisMs"]!.GetValue<long>());
        Assert.Equal(2100, delivery["AudioMs"]!.GetValue<long>());
    }

    // Two numbers, never one: making the voice and playing it are different facts about a turn.
    [Fact]
    public void Synthesis_and_audio_are_never_folded_into_one_duration()
    {
        var turn = ATurn();
        turn["Delivery"] = JsonNode.Parse("""{"SynthesisMs":1300,"AudioMs":2100,"DurationMs":3400}""");

        var delivery = TranscribeTurn.BuildRow(turn)["Payload"]!["Delivery"]!.AsObject();

        Assert.False(delivery.ContainsKey("DurationMs"));
        Assert.Equal(1300, delivery["SynthesisMs"]!.GetValue<long>());
        Assert.Equal(2100, delivery["AudioMs"]!.GetValue<long>());
    }

    // A turn with no delivery reads as not delivered, never as delivered with nothing.
    [Fact]
    public void A_turn_with_no_delivery_block_reads_as_not_delivered()
    {
        var turn = ATurn();
        turn["Delivery"] = null;

        var delivery = TranscribeTurn.BuildRow(turn)["Payload"]!["Delivery"]!;

        Assert.False(delivery["Delivered"]!.GetValue<bool>());
        Assert.Equal(0, delivery["Characters"]!.GetValue<long>());
    }

    // ---- a turn that cannot be cited is refused ----

    // A turn with no ids is refused naming what is missing, since nothing could cite it.
    [Fact]
    public void A_turn_with_no_ids_is_refused_by_name()
    {
        var turn = ATurn();
        turn["TurnId"] = "";
        turn["ExchangeId"] = "";

        var error = Assert.Throws<TranscribeRecordError>(() => TranscribeTurn.BuildRow(turn));

        Assert.Equal("the turn carries no TurnId, ExchangeId, so nothing could cite it", error.Message);
    }

    // A turn with no timestamp is refused, since it could not be placed in time.
    [Fact]
    public void A_turn_with_no_timestamp_is_refused()
    {
        var turn = ATurn();
        turn["Timestamp"] = "";

        Assert.Throws<TranscribeRecordError>(() => TranscribeTurn.BuildRow(turn));
    }

    // The turn arrives as one JSON string and is read whole.
    [Fact]
    public void The_turn_arrives_as_one_json_string()
        => Assert.Equal("d0881f", TranscribeTurn.ReadTurn(JsonValue.Create(ATurn().ToJsonString()))["TurnId"]!.GetValue<string>());

    // A turn that is not a JSON object is refused saying what it was, so a malformed caller is told.
    [Theory]
    [InlineData(null, "no turn was sent")] // no turn parameter
    [InlineData("\"   \"", "no turn was sent")] // a blank turn string
    [InlineData("42", "no turn was sent")] // a turn that is neither a string nor an object
    [InlineData("\"[1, 2]\"", "the turn was JSON but not an object")] // a JSON list
    [InlineData("\"not json\"", "the turn was not JSON: ")] // text that is not JSON
    public void A_turn_that_is_not_a_json_object_is_refused_by_name(string? wire, string message)
    {
        var error = Assert.Throws<TranscribeRecordError>(() => TranscribeTurn.ReadTurn(wire is null ? null : JsonNode.Parse(wire)));

        Assert.StartsWith(message, error.Message);
    }

    // ---- the endpoint is reached by identity, and diagnosis never sends ----

    // Diagnose reads the declared Event Hub as the app's identity and sends nothing, so checking the hub never adds a record.
    [Fact]
    public async Task Diagnose_describes_the_declared_event_hub_and_sends_nothing()
    {
        var host = Host(hub: new FunctionHttpScript().Reply(200, "<entry/>"));

        var report = await host.EntryPoints.DiagnoseAsync(CancellationToken.None);

        var describe = Assert.Single(host.Hub.Sent);
        Assert.Equal("GET", describe.Method);
        Assert.Equal("https://eveevhns.servicebus.windows.net/records?api-version=2014-01", describe.Url);
        Assert.Equal("Bearer token-for-https://eventhubs.azure.net/.default", describe.Headers["Authorization"]);
        Assert.Equal("eveevhns.servicebus.windows.net", report["eventHubNamespace"]!.GetValue<string>());
        Assert.Equal("records", report["eventHubName"]!.GetValue<string>());
        Assert.True(report["authorized"]!.GetValue<bool>());
        Assert.Equal(200, report["endpointStatus"]!.GetValue<int>());
        Assert.True(report["sentNothing"]!.GetValue<bool>());
        Assert.Empty(host.Sent);
    }

    // Diagnose reports a hub that refuses the identity with its status, so a missing grant reads as one.
    [Theory]
    [InlineData(401)] // an identity the hub does not know
    [InlineData(403)] // an identity without Data Sender
    public async Task Diagnose_reports_an_event_hub_that_refuses_the_identity(int status)
    {
        var host = Host(hub: new FunctionHttpScript().Reply(status, ""));

        var report = await host.EntryPoints.DiagnoseAsync(CancellationToken.None);

        Assert.False(report["authorized"]!.GetValue<bool>());
        Assert.Equal(status, report["endpointStatus"]!.GetValue<int>());
        Assert.Equal($"the Event Hub refused this identity: {status}", report["error"]!.GetValue<string>());
    }

    // Diagnose stops before the hub when the identity has no token, so a sign-in problem is not reported as a hub problem.
    [Fact]
    public async Task Diagnose_stops_before_the_hub_when_the_identity_has_no_token()
    {
        var host = Host(credential: new ScopeEchoCredential(failing: true));

        var report = await host.EntryPoints.DiagnoseAsync(CancellationToken.None);

        Assert.False(report["eventhubToken"]!.GetValue<bool>());
        Assert.False(report["kustoToken"]!.GetValue<bool>());
        Assert.False(report.ContainsKey("authorized"));
        Assert.Empty(host.Hub.Sent);
    }

    // ---- who and which test made a turn ----

    // A test's turn is said by eve and names its trial, case, version, step, attempt and session on Payload.Test.
    [Fact]
    public void A_test_turns_record_is_said_by_eve_and_names_its_test()
    {
        var record = new maas.Data.TurnRecord
        {
            Timestamp = "2026-10-21T13:16:00.0000000+00:00",
            ConversationId = "c1",
            ExchangeId = "e1",
            TurnId = "turn-1",
            Channel = maas.Data.CostChannels.Automated,
            UserId = maas.Data.AutomatedPersona.UserIdFor("tr-1a2b"),
            UserDisplayName = maas.Data.AutomatedPersona.UserDisplayName,
            Prompt = "My dog's name is Rex.",
            Response = "Noted.",
            Test = new maas.Data.TrialOrigin("tr-1a2b", "tc-dog-name-session-break", 1, 1, 2, "s1")
        };

        var payload = TranscribeTurn.BuildRow(TranscribeTurn.ReadTurn(System.Text.Json.Nodes.JsonValue.Create(record.ToJson())))["Payload"]!;

        Assert.Equal(("tr-1a2b", "Tester", "automated"), ((string)payload["UserId"]!, (string)payload["UserDisplayName"]!, (string)payload["Channel"]!));
        Assert.Equal(
            """{"TrialId":"tr-1a2b","EvaluationId":"tc-dog-name-session-break","EvaluationVersion":1,"StepNumber":1,"Attempt":2,"SessionId":"s1"}""",
            payload["Test"]!.ToJsonString());
    }

    // A person's turn keeps the person it was said by, and its Test is null rather than absent.
    [Fact]
    public void A_desktop_turns_record_keeps_its_user_and_names_no_test()
    {
        var record = new maas.Data.TurnRecord
        {
            Timestamp = "2026-10-21T13:16:00.0000000+00:00",
            ConversationId = "c1",
            ExchangeId = "e1",
            TurnId = "turn-2",
            Channel = maas.Data.CostChannels.Windows,
            UserId = "user-1",
            UserDisplayName = "Alex",
            Prompt = "Who is my father?",
            Response = "Harold."
        };

        var payload = TranscribeTurn.BuildRow(TranscribeTurn.ReadTurn(System.Text.Json.Nodes.JsonValue.Create(record.ToJson())))["Payload"]!.AsObject();

        Assert.Equal(("user-1", "Alex"), ((string)payload["UserId"]!, (string)payload["UserDisplayName"]!));
        Assert.True(payload.ContainsKey("Test"));
        Assert.Null(payload["Test"]);
    }

    // ---- embed_entity_vectors: each text EntityVectors lacks, embedded by embed_text and sent to the hub ----

    // The texts Data Explorer names as lacking a vector are embedded and each sent once as an entityvector record, its text and vector intact.
    [Fact]
    public async Task Each_text_without_a_vector_is_embedded_and_sent_once()
    {
        var sent = new List<JsonNode>();
        var piece = EntityVectors(MissingTexts("england", "dog"), Embedded(Vector), sent);

        var result = await piece.RunAsync(null, "user-1", TimeSpan.Zero, CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal((2, 2), (result["asked"]!.GetValue<int>(), result["embedded"]!.GetValue<int>()));
        Assert.Equal(new[] { "dog", "england" }, sent.Select(record => record["Entity"]!.GetValue<string>()).Order());
        Assert.All(sent, record => Assert.Equal(maas.Data.SendEvent.EntityVectorKind, record["RecordKind"]!.GetValue<string>()));
        Assert.All(sent, record => Assert.Equal(Vector, record["Embedding"]!.AsArray().Select(value => value!.GetValue<double>())));
    }

    // Given a batch sender, every vector goes in one call to it, which packs them into as few hub messages as their size allows.
    [Fact]
    public async Task A_batch_sender_takes_every_vector_in_one_call()
    {
        var batches = new List<IReadOnlyList<byte[]>>();
        var single = new List<JsonNode>();
        var piece = new EmbedEntityVectors(MissingTexts("england", "dog", "spain"), Embedded(Vector),
            (bytes, _) => { single.Add(JsonNode.Parse(bytes)!); return Task.CompletedTask; }, (_, _) => Task.CompletedTask,
            (bodies, _) => { batches.Add(bodies); return Task.CompletedTask; });

        var result = await piece.RunAsync(null, "user-1", TimeSpan.Zero, CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Empty(single);
        Assert.Equal(new[] { "dog", "england", "spain" }, Assert.Single(batches).Select(bytes => JsonNode.Parse(bytes)!["Entity"]!.GetValue<string>()).Order());
    }

    // Nothing missing is nothing embedded, so a history already embedded costs one query.
    [Fact]
    public async Task Nothing_missing_embeds_nothing()
    {
        int embeds = 0;
        var sent = new List<JsonNode>();
        var piece = EntityVectors(MissingTexts(), (texts, token) => { embeds++; return Embedded(Vector)(texts, token); }, sent);

        var result = await piece.RunAsync(null, "user-1", TimeSpan.Zero, CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal((0, 0), (embeds, sent.Count));
    }

    // A text Foundry gives no vector is named with its reason and not sent, so a later call tries it again.
    [Fact]
    public async Task A_refused_text_is_reported_and_not_sent()
    {
        var sent = new List<JsonNode>();
        EmbedTexts embed = (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts
            .Select(text => text == "dog" ? new TextEmbedding(null, "Foundry answered 400") : new TextEmbedding(Vector.ToList(), string.Empty)).ToList());
        var piece = EntityVectors(MissingTexts("england", "dog"), embed, sent);

        var result = await piece.RunAsync(null, null, TimeSpan.Zero, CancellationToken.None);

        Assert.Equal("england", Assert.Single(sent)["Entity"]!.GetValue<string>());
        Assert.Equal("dog: Foundry answered 400", Assert.Single(result["refused"]!.AsArray())!.GetValue<string>());
    }

    // A live turn's call waits for the turn to land, since its nouns and places land with its row, then embeds them.
    [Fact]
    public async Task A_turn_is_waited_for_until_it_lands()
    {
        int looks = 0;
        var sent = new List<JsonNode>();
        var piece = new EmbedEntityVectors(
            (query, _) => Task.FromResult<IReadOnlyList<JsonObject>>(query.Contains("Landed", StringComparison.Ordinal)
                ? [new JsonObject { ["Landed"] = ++looks >= 3 ? 1 : 0 }]
                : [new JsonObject { ["Entity"] = "england" }]),
            Embedded(Vector),
            (bytes, _) => { lock (sent) sent.Add(JsonNode.Parse(bytes)!); return Task.CompletedTask; },
            (_, _) => Task.CompletedTask);

        var result = await piece.RunAsync(["d0881f"], null, TimeSpan.FromSeconds(60), CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal(3, looks);
        Assert.Single(sent);
    }

    // A turn in Transcripts that said no noun or place is nothing to embed, logged INFO, not an ERROR that triage_errors files.
    [Fact]
    public async Task A_turn_with_no_nouns_or_places_is_nothing_to_embed()
    {
        var sent = new List<JsonNode>();
        var piece = new EmbedEntityVectors(
            (query, _) => Task.FromResult<IReadOnlyList<JsonObject>>(query.StartsWith("TranscriptEntities", StringComparison.Ordinal)
                ? (query.Contains("Landed", StringComparison.Ordinal) ? [new JsonObject { ["Landed"] = 0 }] : [])
                : [new JsonObject { ["Landed"] = 1 }]),
            Embedded(Vector),
            (bytes, _) => { sent.Add(JsonNode.Parse(bytes)!); return Task.CompletedTask; },
            (_, _) => Task.CompletedTask);

        var result = await piece.RunAsync(["d0881f"], null, TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal(0, result["asked"]!.GetValue<int>());
        Assert.Equal("INFO", EmbedEntityVectors.TimingsLevel(result));
        Assert.Empty(sent);
    }

    // A turn not in Transcripts within the wait embeds nothing and says so as the land step.
    [Fact]
    public async Task A_turn_that_never_lands_is_reported_as_the_land_step()
    {
        var sent = new List<JsonNode>();
        var piece = new EmbedEntityVectors(
            (_, _) => Task.FromResult<IReadOnlyList<JsonObject>>([new JsonObject { ["Landed"] = 0 }]),
            Embedded(Vector),
            (bytes, _) => { sent.Add(JsonNode.Parse(bytes)!); return Task.CompletedTask; },
            (_, _) => Task.CompletedTask);

        var result = await piece.RunAsync(["d0881f"], null, TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.Equal("land", result["failure"]!["step"]!.GetValue<string>());
        Assert.Empty(sent);
    }

    // An entity embedding's Logs row is ERROR when it failed and WARN when texts were refused, so an Errors filter sees an outage that INFO hid.
    [Theory]
    [InlineData("""{"ok":false,"failure":{"step":"query","message":"Name or service not known"},"totalMs":5}""", "ERROR", "a failed call")]
    [InlineData("""{"ok":true,"refused":["dog: Foundry answered 400"]}""", "WARN", "a call with texts refused")]
    [InlineData("""{"ok":true,"refused":[]}""", "INFO", "a clean call")]
    public void An_entity_embedding_is_logged_at_the_level_of_its_outcome(string result, string level, string equivalenceClass)
    {
        string chosen = EmbedEntityVectors.TimingsLevel(JsonNode.Parse(result)!.AsObject());
        var record = JsonNode.Parse(TranscribeTurn.TimingsRecord(ATurn(), null, "line", 0, chosen))!;

        Assert.True(level == chosen, equivalenceClass);
        Assert.Equal(level, record["Level"]!.GetValue<string>());
    }

    // Named turns are asked for by id, a user by its turns, and neither asks for every text, so one function serves a turn, a trial and a backfill.
    [Theory]
    [InlineData(new[] { "d0881f" }, "user-1", "TranscriptId in (dynamic([\"d0881f\"]))", "turn ids win over a user")]
    [InlineData(null, "user-1", "\"user-1\"", "a user's turns")]
    [InlineData(null, null, "TranscriptEntities\n| distinct Entity", "every turn")]
    public void The_missing_texts_are_asked_for_by_turn_user_or_all(string[]? turnIds, string? userId, string expected, string equivalenceClass)
        => Assert.True(maas.Data.TranscriptEntities.MissingVectorsQuery(turnIds, userId).Contains(expected, StringComparison.Ordinal), equivalenceClass);

    // ---- helpers ----

    // Data Explorer answering embed_entity_vectors' query with these texts as lacking a vector.
    private static Func<string, CancellationToken, Task<IReadOnlyList<JsonObject>>> MissingTexts(params string[] texts)
        => (_, _) => Task.FromResult<IReadOnlyList<JsonObject>>(texts.Select(text => new JsonObject { ["Entity"] = text }).ToList());

    private static EmbedEntityVectors EntityVectors(Func<string, CancellationToken, Task<IReadOnlyList<JsonObject>>> query, EmbedTexts embed, List<JsonNode> sent)
        => new(query, embed, (bytes, _) => { lock (sent) sent.Add(JsonNode.Parse(bytes)!); return Task.CompletedTask; }, (_, _) => Task.CompletedTask);

    private static JsonObject ATurn() => new()
    {
        ["Timestamp"] = "2026-10-04T18:00:00.0000000+00:00",
        ["ConversationId"] = "conv-1",
        ["ExchangeId"] = "exch-1",
        ["TurnId"] = "d0881f",
        ["Channel"] = "windows",
        ["TranscribedBy"] = "eve-interface",
        ["UserId"] = "user-1",
        ["UserDisplayName"] = "Alex",
        ["Source"] = "WORKSTATION",
        ["AppVersion"] = "1.2.3",
        ["Prompt"] = "who is my father",
        ["PackedPrompt"] = "who is my father\n\nmemory",
        ["Response"] = "Harold.",
        ["Model"] = "claude-sonnet",
        ["Provider"] = "evefunction_process",
        ["InterpretedBy"] = "SourceUdf",
        ["Memory"] = "the answer was given with what Enrich retrieved",
        ["PackerVersion"] = "v3",
        ["Interpretation"] = new JsonObject { ["GenericInterpretation"] = "a question about family" },
        ["Recall"] = new JsonObject { ["cues"] = new JsonArray("father") },
        ["Delivery"] = new JsonObject { ["Delivered"] = true, ["Characters"] = 7, ["Voice"] = "voice off", ["DurationMs"] = 0, ["Detail"] = "" },
    };

    // The wire body the clients send: the turn as one JSON string under "turn".
    private static JsonObject Wire(JsonObject turn) => new() { ["turn"] = turn.ToJsonString() };

    private static string EmbeddingFrames(string embedding, string error)
        => "[{\"FrameType\":\"DataSetHeader\"},{\"FrameType\":\"DataTable\",\"TableKind\":\"PrimaryResult\"," +
           "\"Columns\":[{\"ColumnName\":\"Embedding\"},{\"ColumnName\":\"EmbeddingError\"}]," +
           "\"Rows\":[[" + embedding + "," + new JsonArray(error).ToJsonString()[1..^1] + "]]}]";

    // embed_text answering every text with the one vector.
    private static EmbedTexts Embedded(params double[] vector)
        => (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding(vector.ToList(), string.Empty)).ToList());

    private sealed class TranscribeHost
    {
        public required TranscribeEntryPoints EntryPoints { get; init; }
        public required FunctionHttpScript Kusto { get; init; }
        public required ScriptedFoundry Foundry { get; init; }
        public required FunctionHttpScript Hub { get; init; }
        public required ScopeEchoCredential Credential { get; init; }
        public List<byte[]> SentBytes { get; } = [];
        public List<string> Sent => SentBytes.Select(bytes => Encoding.UTF8.GetString(bytes)).ToList();
    }

    private static TranscribeHost Host(
        FunctionHttpScript? kusto = null,
        FunctionHttpScript? hub = null,
        ScopeEchoCredential? credential = null,
        Exception? sendFailure = null,
        Func<string, bool>? failsToSend = null,
        ScriptedFoundry? foundry = null,
        Func<string, string, CancellationToken, Task<(string Summary, string Error)>>? summarize = null,
        Func<string, string, CancellationToken, Task<(string Summary, string Error)>>? restate = null,
        maas.Data.ModelPrompt? chunkPrompt = null,
        Action<string>? instructed = null,
        Func<bool>? silverFollows = null,
        TurnsSaid? turnsSaid = null)
    {
        kusto ??= new FunctionHttpScript().Reply(200, EmbeddingFrames("[0.25, -0.5, 0.125]", ""));
        hub ??= new FunctionHttpScript();
        credential ??= new ScopeEchoCredential();
        // The response is the one Vector; anything else, an MCP turn's prompt, its own.
        foundry ??= new ScriptedFoundry(text => text == "Harold." ? Vector : [0.5, 0.5, 0.5]);

        var settings = new FunctionSettings(KustoUri, "evededb", "https://evekv.vault.azure.net/", "eve-anthropic-key",
            "eveevhns.servicebus.windows.net", "records", "Functions.Invoke");

        TranscribeHost? host = null;

        var entryPoints = new TranscribeEntryPoints(
            new NonRetryingKustoClient(new HttpClient(kusto), credential, KustoUri, "evededb"),
            credential,
            new HttpClient(hub),
            settings,
            (bytes, _) =>
            {
                host!.SentBytes.Add(bytes);
                return sendFailure is null || failsToSend?.Invoke(Encoding.UTF8.GetString(bytes)) == false ? Task.CompletedTask : Task.FromException(sendFailure);
            },
            foundry.Embed(credential),
            summarize: summarize is null ? null : (instruction, turnId, text, token) => { instructed?.Invoke(instruction); return summarize(turnId, text, token); },
            restate: restate,
            chunkPrompts: chunkPrompt is null ? null : _ => Task.FromResult<IReadOnlyList<maas.Data.ModelPrompt>>([chunkPrompt]),
            silverFollows: silverFollows is null ? null : _ => Task.FromResult(silverFollows()),
            turnsSaid: turnsSaid);

        host = new TranscribeHost { EntryPoints = entryPoints, Kusto = kusto, Foundry = foundry, Hub = hub, Credential = credential };
        return host;
    }

    // Transcribe reports the response embedding beside the record; each shape it can send reads as one plain phrase on the desktop.
    [Theory]
    [InlineData("""{"embedded": true, "dimensions": 3072}""", "response embedded, 3072 dimensions")] // Embedded
    [InlineData("""{"embedded": false, "error": "429 Too Many Requests"}""", "response not embedded: 429 Too Many Requests")] // Refused by the model
    [InlineData("""{"embedded": false, "reason": "the turn has no response to embed"}""", "response not embedded: the turn has no response to embed")] // Nothing to embed
    [InlineData(null, "")] // An older Transcribe that does not report it
    public void TheResponseEmbeddingTranscribeReportsIsReadAsOnePhrase(string? embedding, string expected)
    {
        string json = embedding is null ? "{}" : "{\"responseEmbedding\": " + embedding + "}";
        using var document = System.Text.Json.JsonDocument.Parse(json);

        Assert.Equal(expected, maas.Providers.TranscribeClient.DescribeResponseEmbedding(document.RootElement));
    }

    // compare_chunking_models asks every model the pieces a live turn would be asked, counts each model's chunks, kinds, NONE answers and
    // failures apart, and prices only a model the Rates table holds, since an unpriced model must never read as free.
    [Fact]
    public void Compare_chunking_models_asks_the_live_pieces_and_counts_and_prices_each_model_apart()
    {
        var turn = new maas.Data.ChunkingComparison.Turn("t-1", DateTime.UnixEpoch, "Alex", "Blu is a husky.", "", "Noted: Blu is a husky.");
        var rates = new maas.Data.CostRateTable([new maas.Data.CostRate("claude-haiku-5-5", DateTimeOffset.UnixEpoch, 1m, 0m, 0m, 1m)]);

        var questions = maas.Data.ChunkingComparison.Questions(turn, "Alex", []);
        var answered = maas.Data.ChunkingComparison.Tally([
            ("fact: Alex says Blu is a husky\npreference: Alex likes Blu", "", 500_000L, 500_000L),
            ("NONE", "", 500_000L, 500_000L),
            ("", "overloaded", 0L, 0L)], 1200);

        Assert.Equal(new[]
        {
            "Speaking: Alex\nSpeaking to: Eve\nBlu is a husky.",
            $"{maas.Data.ChunkPadding.Heading}\n  Alex: Blu is a husky.\n\n{maas.Data.ChunkPadding.SaidNow}:\nSpeaking: Eve\nSpeaking to: Alex\nNoted: Blu is a husky.",
        }, questions.Select(question => question.Prompt));
        Assert.All(questions, question => Assert.Equal(maas.Data.TurnSummary.Instruction, question.Instruction));
        Assert.Equal((2, 1, "overloaded", "preference"), (answered.Chunks.Count, answered.NoneAnswers, answered.Error, answered.Chunks[1].Kind));
        // a million tokens in and a million out at a dollar a million each
        Assert.Equal(2m, maas.Data.ChunkingComparison.Cost(rates, "claude-haiku-5-5", DateTimeOffset.UnixEpoch.AddDays(1), answered.InputTokens, answered.OutputTokens));
        Assert.Null(maas.Data.ChunkingComparison.Cost(rates, "claude-sonnet-5-6", DateTimeOffset.UnixEpoch.AddDays(1), 1, 1));
    }

    // Each side is told who speaks and to whom, with what was said before under each one's own name, and eve's side reads what she is answering:
    // without them "Nope." had nothing to say no to, and a label such as "person" was kept as somebody's name.
    [Theory]
    [InlineData("Sam", "Sam")] // a person whose name is known
    [InlineData(" ", "The person")] // no name known
    public void Each_side_of_a_turn_is_told_who_speaks_to_whom_and_what_was_said_before(string person, string name)
    {
        var turn = new maas.Data.ChunkQuestions.Turn(person, "Is anything left out of the shed?", "Nope.",
            [new maas.Data.ChunkRechunking.PriorTurn("What about the shed?", "It is still green.", DateTime.UnixEpoch)]);
        string before = $"{maas.Data.ChunkPadding.Heading}\n  {name}: What about the shed?\n  Eve: It is still green.\n";

        Assert.Equal($"{before}\n{maas.Data.ChunkPadding.SaidNow}{maas.Data.ChunkPadding.OrdersAreKept}:\nSpeaking: {name}\nSpeaking to: Eve\nIs anything left out of the shed?",
            Assert.Single(maas.Data.ChunkQuestions.OfPerson(turn)).Prompt);
        Assert.Equal($"{before}  {name}: Is anything left out of the shed?\n\n{maas.Data.ChunkPadding.SaidNow}:\nSpeaking: Eve\nSpeaking to: {name}\nNope.",
            Assert.Single(maas.Data.ChunkQuestions.OfAnswer(turn)).Prompt);
    }

    // Eve's side sees the start of her own last answer, enough for a name, or she keeps its lines a second time; the person's "yes" may be to its last words.
    [Fact]
    public void Eves_side_sees_the_start_of_her_last_answer_and_the_persons_side_all_of_it()
    {
        string last = "The shed is green. " + new string('g', 400) + " Shall I paint it?";
        var turn = new maas.Data.ChunkQuestions.Turn("Sam", "Yes.", "It is painted.", [new maas.Data.ChunkRechunking.PriorTurn("What about the shed?", last, DateTime.UnixEpoch)]);

        Assert.Contains($"  Eve: {last}\n", maas.Data.ChunkQuestions.Restatement(turn)!.Prompt, StringComparison.Ordinal);
        Assert.Contains($"  Eve: {last}\n", Assert.Single(maas.Data.ChunkQuestions.OfPerson(turn with { Said = "Yes, paint it on Friday." })).Prompt, StringComparison.Ordinal);
        Assert.Contains($"  Eve: {last[..200]}...\n", Assert.Single(maas.Data.ChunkQuestions.OfAnswer(turn)).Prompt, StringComparison.Ordinal);
    }

    // compare_chunking_models reads each turn's words before it, as a live turn does, or it measures something no live turn is asked.
    [Fact]
    public async Task Compare_chunking_models_asks_each_turn_with_what_was_said_before_it()
    {
        static IReadOnlyList<maas.Data.KustoRow> Rows(string columns, params string[] row) => maas.Data.KustoTable.Read(RoutedKustoScript.Frames(columns.Split(' '), [row.Select(cell => (JsonNode?)cell).ToArray()]));
        var asked = new List<string>();
        var tools = new maas.Functions.OperationalTools(
            (query, _) => Task.FromResult(query.Contains("Place <= Count", StringComparison.Ordinal)
                ? Rows("Timestamp Prompt Response", "2026-12-22T10:00:00Z", "What about the shed?", "It is still green.")
                : query.Contains("ExchangeId", StringComparison.Ordinal)
                    ? Rows("TranscriptId Timestamp Person Prompt Pasted Response ConversationId", "t-1", "2026-12-22T10:05:00Z", "Sam", "Is anything left out of the shed?", "", "Nope.", "c-1")
                    : []),
            compare: (_, _, _, prompt, _) =>
            {
                lock (asked) asked.Add(prompt);
                return Task.FromResult(("NONE", string.Empty, 1L, 1L));
            });

        var answer = await tools.CompareChunkingModelsAsync(new JsonObject { ["userId"] = "person-1" }, CancellationToken.None);

        Assert.Equal(2 * maas.Data.ChunkingComparison.Variants(EvaluationTools.EmbeddedCatalog()).Count, asked.Count);
        Assert.All(asked, prompt => Assert.Contains("\n  Eve: It is still green.\n", prompt, StringComparison.Ordinal));
        Assert.Equal(maas.Data.ChunkingComparison.Variants(EvaluationTools.EmbeddedCatalog()).Select(variant => variant.Name), answer!["turns"]![0]!["models"]!.AsArray().Select(model => model!["model"]!.GetValue<string>()));
    }

    // A change to how a turn is chunked is tried here before it is live: words not saved are the ones asked, and eve's own last answer is cut from her side
    // alone, since the person's "yes" has nothing to point to without it.
    [Theory]
    [InlineData(null, 200)] // left out: as a live turn is asked
    [InlineData(0, 0)] // none of her own last answer
    [InlineData(600, 400)] // more than a live turn is shown, here all of it
    public async Task Compare_chunking_models_tries_words_not_saved_and_less_of_her_own_last_answer(int? ownWordsBefore, int herSideSees)
    {
        string last = new('g', 400);
        static IReadOnlyList<maas.Data.KustoRow> Rows(string columns, params string[] row) => maas.Data.KustoTable.Read(RoutedKustoScript.Frames(columns.Split(' '), [row.Select(cell => (JsonNode?)cell).ToArray()]));
        var asked = new List<(string Instruction, string Prompt)>();
        var tools = new maas.Functions.OperationalTools(
            (query, _) => Task.FromResult(query.Contains("Place <= Count", StringComparison.Ordinal)
                ? Rows("Timestamp Prompt Response", "2026-12-22T10:00:00Z", "What about the shed?", last)
                : query.Contains("ExchangeId", StringComparison.Ordinal)
                    ? Rows("TranscriptId Timestamp Person Prompt Pasted Response ConversationId", "t-1", "2026-12-22T10:05:00Z", "Sam", "Is anything left out of the shed?", "", "Nope.", "c-1")
                    : []),
            compare: (_, _, instruction, prompt, _) =>
            {
                lock (asked) asked.Add((instruction, prompt));
                return Task.FromResult(("NONE", string.Empty, 1L, 1L));
            });
        string words = maas.Data.TurnSummary.Instruction.Words + "\nA line being tried.";
        JsonObject Body(string name) => new() { ["userId"] = "person-1", ["ownWordsBefore"] = ownWordsBefore, ["unsaved"] = new JsonObject { [name] = words }.ToJsonString() };

        var refused = await tools.CompareChunkingModelsAsync(Body("Select Memories"), CancellationToken.None);
        Assert.Empty(asked);
        Assert.StartsWith("Not tried: Select Memories", refused!["message"]!.GetValue<string>(), StringComparison.Ordinal);

        var answer = await tools.CompareChunkingModelsAsync(Body("Real-Time Chunk"), CancellationToken.None);

        Assert.Contains("in words not saved", answer!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.All(asked, each => Assert.Contains("A line being tried.", each.Instruction, StringComparison.Ordinal));
        var hers = asked.Where(each => each.Prompt.Contains("Speaking: Eve", StringComparison.Ordinal)).ToList();
        var theirs = asked.Except(hers).ToList();
        Assert.NotEmpty(hers);
        Assert.NotEmpty(theirs);
        Assert.All(theirs, each => Assert.Contains($"  Eve: {last}", each.Prompt, StringComparison.Ordinal));
        Assert.All(hers, each => Assert.Equal(herSideSees, System.Text.RegularExpressions.Regex.Match(each.Prompt, "  Eve: (g*)").Groups[1].Length));
        Assert.All(hers, each => Assert.Contains("  Sam: What about the shed?", each.Prompt, StringComparison.Ordinal));
    }

    // The bigger model is nearly all a comparison's cost, so a try of a change asks only what a live turn runs on, unless told otherwise; each answer says what was spent,
    // and a call on a model with no price must never read as free.
    [Theory]
    [InlineData(null, false, null, "claude-haiku-5-5", 3, 9, 0.50)] // nothing tried: the models are what is compared
    [InlineData(null, true, null, "claude-haiku-5-5", 1, 2, 0.50)] // words not saved: the live model alone
    [InlineData(null, false, 0, "claude-haiku-5-5", 1, 2, 0.50)] // less of her last answer: the same
    [InlineData("all", true, null, "claude-haiku-5-5", 3, 9, 0.50)] // words not saved, every model asked for
    [InlineData("Live", false, null, "claude-sonnet-5-6", 1, 5, 0.50)] // the live turn set to a bigger model
    [InlineData("Live", false, null, "claude-haiku-5-5", 1, 2, null)] // an earlier call on a model with no price
    [InlineData("Small", false, null, "claude-haiku-5-5", 0, 0, 0.50)] // a word that is neither: nothing asked
    public async Task A_comparison_asks_only_the_models_it_needs_and_says_what_was_spent(string? models, bool unsaved, int? ownWordsBefore, string live, int variants, int dollars, double? earlier)
    {
        static IReadOnlyList<maas.Data.KustoRow> Rows(string columns, params JsonNode?[][] rows) => maas.Data.KustoTable.Read(RoutedKustoScript.Frames(columns.Split(' '), rows));
        var asked = new List<string>();
        string spentQuery = string.Empty;
        var tools = new maas.Functions.OperationalTools(
            (query, _) =>
            {
                if (query.StartsWith(maas.Data.EveTables.Costs, StringComparison.Ordinal))
                {
                    spentQuery = query;
                    return Task.FromResult(Rows("Model Input CacheWrite CacheRead Output", [earlier is null ? "claude-unpriced" : "claude-haiku-5-5", 500_000, 0, 0, 0]));
                }
                return Task.FromResult(query.StartsWith(maas.Data.EveTables.Rates, StringComparison.Ordinal)
                    ? Rows(string.Join(' ', maas.Data.CostQuery.RateColumns), ["claude-haiku-5-5", "2026-01-01T00:00:00Z", 1, 0, 0, 1], ["claude-sonnet-5-6", "2026-01-01T00:00:00Z", 4, 0, 0, 1])
                    : query.Contains("ExchangeId", StringComparison.Ordinal)
                        ? Rows("TranscriptId Timestamp Person Prompt Pasted Response ConversationId", ["t-1", "2026-12-22T10:05:00Z", "Sam", "Is the shed green?", "", "It is.", "c-1"])
                        : []);
            },
            now: () => new DateTimeOffset(2027, 1, 1, 23, 30, 0, TimeSpan.FromHours(-6)),
            modelFor: (job, _) => Task.FromResult(job == maas.Data.JobModels.Chunk ? live : "another job's"),
            compare: (model, thinking, _, _, _) =>
            {
                lock (asked) asked.Add($"{model} {thinking}");
                return Task.FromResult(("NONE", string.Empty, 500_000L, 500_000L));
            });
        var body = new JsonObject { ["userId"] = "person-1", ["models"] = models, ["ownWordsBefore"] = ownWordsBefore };
        if (unsaved)
            body["unsaved"] = new JsonObject { ["Real-Time Chunk"] = maas.Data.TurnSummary.Instruction.Words + "\nA line being tried." }.ToJsonString();

        var answer = await tools.CompareChunkingModelsAsync(body, CancellationToken.None);

        string message = answer!["message"]!.GetValue<string>();
        Assert.Equal(variants, asked.Distinct().Count());
        if (variants == 0)
        {
            Assert.StartsWith("Not compared", message, StringComparison.Ordinal);
            return;
        }
        if (variants == 1)
            Assert.All(asked, each => Assert.Equal($"{live} {maas.Data.ModelThinking.Low}", each));
        // Two sides of one turn, each half a million tokens in and out.
        Assert.Equal(dollars, answer["spent"]!.GetValue<decimal>());
        Assert.Equal(earlier is { } before ? dollars + (decimal)before : null, answer["spentInDay"]?.GetValue<decimal>());
        Assert.Equal(earlier is null, message.Contains("an unknown price", StringComparison.Ordinal));
        // 11:30 PM Central is already the next day in UTC.
        Assert.Contains("2027-01-02T00:00:00", spentQuery, StringComparison.Ordinal);
    }
}
