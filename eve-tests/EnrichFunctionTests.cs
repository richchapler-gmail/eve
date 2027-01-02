using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Azure.Core;
using maas.Functions;
using maas.Providers;

namespace maas.Tests;

// The Enrich function in evefunc, executed with no network: Data Explorer is a script that answers by what each query contains.
// Covers recall by noun and by meaning, packing, the embedding, the hosting and the logs outcome.
public sealed class EnrichFunctionTests
{
    private const string KustoUri = "https://evedec.westus3.kusto.windows.net";
    private const string Prompt = "Rex brought a dead frog into the house tonight";
    private static readonly double[] Vector = [0.125, -0.25, 0.5];
    private const string User = "user-1";

    // The lines under Not packed read back as each memory's score, text and why; a line with no date still reads, and text with no such section gives none.
    [Fact]
    public void Not_packed_lines_read_back_their_score_text_and_why()
    {
        const string notSent = "Not packed, the next 1:\n  0.5421, a saved fact from 2026-12-08 12:46 UTC: \"Rex barks.\"; words 0.3755, meaning 0.5421; past the 3 packed\n    Equation: (0.82·3.1) / 4 = 0.64\n    Tier: Bronze";

        var next = maas.Data.RecallScoreLines.ReadNotPacked(notSent).Single();

        Assert.Equal((0.5421, "Rex barks.", "past the 3 packed", "Bronze"), next);
    }

    [Theory]
    [InlineData("Not packed, the next 1:\n  0.5421, a saved fact: \"Rex barks.\"; words 0.3755, meaning 0.5421; past the 3 packed", 1)] // no 'from' date
    [InlineData("Not packed, the next 1:\n  0.5421, a saved statement: \"Rex barks.\"; meaning 0.5421; past the 3 packed", 1)] // scored by its meaning alone
    [InlineData("Memory 1, a saved fact: score 0.5421, from its words", 0)] // text with no Not packed section
    public void Not_packed_lines_read_with_or_without_a_date(string notSent, int count)
        => Assert.Equal(count, maas.Data.RecallScoreLines.ReadNotPacked(notSent).Count);

    // The line is two standard deviations over the mean, never past 1, which no cosine could reach, and none where too few were scored to say what stands out.
    [Theory]
    [InlineData(30, 0.3, 0.1, 0.5, "enough to measure")]
    [InlineData(29, 0.3, 0.1, 0, "too few to measure")]
    [InlineData(500, 0.8, 0.2, 1, "a line past 1")]
    [InlineData(100, 0.45, 0.25, 0.95, "half the memories at 0.7 and half at 0.2, a line the closest at 0.9 does not reach")]
    public void The_line_is_two_deviations_over_the_mean(int count, double mean, double deviation, double line, string equivalenceClass)
        => Assert.True(Math.Abs(maas.Data.RecallList.Line(new maas.Data.ScoreSpread(count, mean, deviation)) - line) < 0.0001, equivalenceClass);

    // A caller that asks for progress hears from Enrich as it runs, and last of all a status with every step that ran marked done.
    [Fact]
    public async Task Enrich_reports_its_steps_while_it_runs()
    {
        var kusto = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray(0.5))], Said = [SaidRow("past-1")] };
        var heard = new ConcurrentQueue<JsonObject>();

        await EnrichPrompt.EnrichCoreAsync(Prompt, null, kusto.QueryAsync, "current", userId: User, progress: (status, _) => { heard.Enqueue(status); return Task.CompletedTask; }, embed: kusto.EmbedAsync);

        var last = heard.Last();
        var states = last["steps"]!.AsArray().ToDictionary(step => step!["name"]!.GetValue<string>(), step => step!["state"]!.GetValue<string>());
        Assert.True(heard.Count >= 2);
        Assert.Equal("done", states[EnrichPrompt.StepSaid]);
        Assert.Equal("done", states[EnrichPrompt.StepEnrich]);
    }

    // ---- packing ----

    // Recall packs a turn's summary and chunks, never the whole transcript, however well its words match; a time's zone is PackPrompt's test.
    [Fact]
    public async Task A_transcript_is_never_packed_whole()
    {
        var kusto = new ScriptedKusto
        {
            Words = [("frog", "Noun", new JsonArray(0.5))],
            Said = [SaidRow("past-1", "2026-10-13T00:27:27.5147925Z", "A frog visited", "I remember it")],
        };

        var result = await EnrichPrompt.EnrichCoreAsync(Prompt, null, kusto.QueryAsync, "", "America/Chicago", userId: User, embed: kusto.EmbedAsync);

        Assert.DoesNotContain("A frog visited", result["enrichedPrompt"]!.GetValue<string>());
    }

    // A zone id converts a stored instant for the Packed Prompt.
    [Theory]
    [InlineData("Pacific Standard Time", "2026-10-12 17:27")] // a Windows id .NET resolves itself
    [InlineData("America/Chicago", "2026-10-12 19:27")] // an IANA id
    [InlineData("India Standard Time", "2026-10-13 05:57")] // a Windows id whose ICU name is a retired link, mapped to its current name
    [InlineData("india standard time", "2026-10-13 05:57")] // the same id lowercased, matched as Python's casefold did
    [InlineData("Nepal Standard Time", "2026-10-13 06:12")] // a quarter-hour offset through the retired-name map
    public void A_time_zone_id_is_converted_for_packed_recall(string zone, string expected)
        => Assert.Equal(expected, EnrichPrompt.FormatRecalledDatetime("2026-10-13T00:27:27.5147925Z", zone));

    // With no zone or an unknown one the time is said in UTC, to the minute, rather than a wrong local time or the stored seven-digit text.
    [Theory]
    [InlineData("")] // no zone was sent
    [InlineData("Unknown/Zone")] // a zone no tz database knows
    public void A_missing_or_unknown_zone_says_the_time_in_utc(string zone)
        => Assert.Contains("#1, Plan (202610130027): A frog visited.", EnrichPrompt.PackPrompt("Ask", timeZone: zone,
            chunks: [new("t1", new DateTimeOffset(2026, 10, 13, 0, 27, 27, TimeSpan.Zero), "A frog visited.", 0.6, maas.Data.ChunkKinds.Plan)]));

    // A time that is not an ISO instant is kept as written, rather than lost.
    [Theory]
    [InlineData("not a time")] // prose
    [InlineData("10/13/2026 00:27")] // a culture-shaped date Python's fromisoformat refuses
    public void Text_that_is_not_an_iso_instant_is_kept_as_it_is(string text)
        => Assert.Equal(text, EnrichPrompt.FormatRecalledDatetime(text, "America/Chicago"));

    // The Packed Prompt is each memory under its heading, then Analyze's time lines, then the prompt last, so the model reads the question after its material.
    [Fact]
    public void Each_memory_comes_first_then_the_time_lines_then_the_prompt()
    {
        var findings = new JsonObject?[] { Finding("when, said", "2026-10-12 14:00"), Finding("when, happens", "Mon 2026-10-19 09:00") };
        var chunk = new maas.Data.RecalledChunk("old-1", new DateTimeOffset(2026, 10, 10, 18, 0, 0, TimeSpan.Zero), "A frog and moose\nwere in the yard.", 0.6, maas.Data.ChunkKinds.Fact);

        Assert.Equal(maas.Data.PackedMemories.Header + "\n\n#1, Statement (202610101800): A frog and moose were in the yard.\n\n"
            + "**when**: 2026-10-12 14:00\n**when, happens**: Mon 2026-10-19 09:00\n\nAsk", EnrichPrompt.PackPrompt("Ask", findings, chunks: [chunk]));
    }

    // Every instruction in force goes right after the prompt, before any memory, so it is read first; Analyze's time lines are not packed.
    [Fact]
    public async Task The_instructions_are_packed_right_after_the_prompt()
    {
        var kusto = new ScriptedKusto
        {
            Instructions = [new JsonObject { ["Id"] = "no-closing-question", ["Text"] = "Do not close with a question." }],
        };

        var result = await EnrichPrompt.EnrichCoreAsync("Ask about a frog", [Finding("when, said", "2026-10-12 14:00")], kusto.QueryAsync, "current", userId: User, embed: kusto.EmbedAsync);

        Assert.Equal(
            "Instructions: You are eve. | Do not close with a question.\n\nAsk about a frog",
            result["enrichedPrompt"]!.GetValue<string>());
    }

    // enrich_prompt, for now, is the prompt and the instructions in force and nothing else: no recall, no vectors, no trace.
    [Theory]
    [InlineData("frog", null, true, "a prompt, the instructions read")]
    [InlineData("frog", "Azure Data Explorer answered 503", true, "the instructions could not be read, so none are packed and it says why")]
    [InlineData("  ", null, false, "an empty prompt, which has nothing to pack")]
    public void Enrich_prompt_packs_the_prompt_with_the_instructions_alone(string prompt, string? error, bool ok, string equivalenceClass)
    {
        string[] instructions = error is null ? ["Be brief."] : [];

        var packed = EnrichEntryPoints.PackedWithInstructions(prompt, instructions, error);

        Assert.True(packed["ok"]!.GetValue<bool>() == ok, equivalenceClass);
        Assert.Equal(EnrichPrompt.WithInstructions(prompt, instructions), packed["enrichedPrompt"]!.GetValue<string>());
        Assert.DoesNotContain(packed, pair => pair.Key is "promptEmbedding" or "steps" or "packedTurns");
    }

    // enrich_prompt hands back the prompt's nouns, its places and each step's start and end within the call beside the instructions, and a parse that fails or a prompt with nothing
    // to parse still packs the instructions.
    [Theory]
    [InlineData("I got my dogs a toy", false, new[] { "dogs", "toy" }, "a prompt whose nouns parse_nouns finds")]
    [InlineData("I got my dogs a toy", true, new string[0], "parse_nouns refused, so no nouns and the reason, the instructions still packed")]
    [InlineData("  ", false, new string[0], "an empty prompt, which parse_nouns does not ask about")]
    public async Task Enrich_prompt_returns_the_nouns_and_each_steps_time(string prompt, bool parseFails, string[] nouns, string equivalenceClass)
    {
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Task<IReadOnlyList<JsonObject>> Query(string query, CancellationToken token)
        {
            asked.Enqueue(query);
            if (query.StartsWith(maas.Data.InstructionTable.ActiveQuery, StringComparison.Ordinal))
                return Task.FromResult<IReadOnlyList<JsonObject>>([new JsonObject { ["Text"] = "Be brief." }]);
            if (parseFails)
                throw new InvalidOperationException("Azure Data Explorer answered 503.");
            if (query.Contains("parse_locations(Texts)", StringComparison.Ordinal))
                return Task.FromResult<IReadOnlyList<JsonObject>>([new JsonObject { ["Name"] = "Paris", ["Location"] = "Paris" }]);
            return Task.FromResult<IReadOnlyList<JsonObject>>([new JsonObject { ["Noun"] = "dogs" }, new JsonObject { ["Noun"] = "toy" }, new JsonObject { ["Noun"] = "dogs" }]);
        }

        var packed = await EnrichEntryPoints.EnrichPromptCoreAsync(prompt, Query, CancellationToken.None);

        Assert.Equal(string.Join(" | ", nouns), packed["nouns"]!.GetValue<string>());
        Assert.True(packed.ContainsKey("nounError") == parseFails, equivalenceClass);
        Assert.True(packed.ContainsKey("locationError") == parseFails, equivalenceClass);
        Assert.Equal(prompt.Trim().Length > 0 && !parseFails ? "paris" : "", packed["locations"]!.GetValue<string>());
        Assert.Equal(EnrichPrompt.WithInstructions(prompt, ["Be brief."]), packed["enrichedPrompt"]!.GetValue<string>());
        Assert.Equal(prompt.Trim().Length > 0 ? 3 : 1, asked.Count);
        long total = packed["totalMs"]!.GetValue<long>();
        foreach (string name in new[] { EnrichEntryPoints.GetInstructionsStep, EnrichEntryPoints.ParseNounsStep, EnrichEntryPoints.ParseLocationsStep })
        {
            var (start, end) = StepTimes(packed, name);
            Assert.True(0 <= start && start <= end && end <= total, $"{equivalenceClass}: {name} runs {start} to {end} of {total}");
        }
    }

    // A step's start and end read back from enrich_prompt's steps, a line each.
    private static (long Start, long End) StepTimes(JsonObject packed, string name)
    {
        var match = System.Text.RegularExpressions.Regex.Match(packed["steps"]!.GetValue<string>(), $@"(?m)^{name}: \d+ ms \((\d+)–(\d+)\)$");
        Assert.True(match.Success, $"steps names {name}");
        return (long.Parse(match.Groups[1].Value), long.Parse(match.Groups[2].Value));
    }

    // A place said as GeoNames calls it is named once, and one said otherwise names what it is.
    [Theory]
    [InlineData("texas", "texas", "texas", "said as GeoNames calls it")]
    [InlineData("european", "europe", "european → europe", "said otherwise")]
    public void Enrich_prompt_names_a_place_once_unless_it_was_said_otherwise(string name, string location, string expected, string equivalenceClass)
        => Assert.True(EnrichEntryPoints.LocationShown((name, location)) == expected, equivalenceClass);

    // The prompt's vector: a prompt the cache holds is not embedded again, a prompt it does not hold is embedded once and appended, and a cache
    // that cannot be read still lets the prompt be embedded, saying why.
    [Theory]
    [InlineData("cached", false, "cached", 0, 0, "a prompt the cache already holds")]
    [InlineData("absent", false, "embedded", 1, 1, "a prompt the cache does not hold")]
    [InlineData("absent", true, "embedded", 1, 1, "a cache that cannot be read")]
    public async Task Enrich_prompt_takes_the_prompts_vector_from_the_cache_or_embeds_and_appends_it(
        string cache, bool cacheFails, string source, int embedded, int appended, string equivalenceClass)
    {
        int embedCalls = 0;
        var sent = new ConcurrentQueue<string>();
        Task<IReadOnlyList<JsonObject>> Query(string query, CancellationToken token)
        {
            if (!query.StartsWith(maas.Data.TextCache.CheckFunction + "(", StringComparison.Ordinal))
                return Task.FromResult<IReadOnlyList<JsonObject>>([]);
            if (cacheFails)
                throw new InvalidOperationException("Azure Data Explorer answered 503.");
            return Task.FromResult<IReadOnlyList<JsonObject>>(cache == "cached"
                ? [new JsonObject { ["Text"] = Prompt, ["Embedding"] = new JsonArray(Vector.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()) }]
                : []);
        }
        Task<IReadOnlyList<TextEmbedding>> Embed(IReadOnlyList<string> texts, CancellationToken token)
        {
            Interlocked.Increment(ref embedCalls);
            return Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding([.. Vector], string.Empty)).ToArray());
        }
        Task Send(IReadOnlyList<byte[]> records, CancellationToken token)
        {
            foreach (var record in records)
                sent.Enqueue(Encoding.UTF8.GetString(record));
            return Task.CompletedTask;
        }

        var packed = await EnrichEntryPoints.EnrichPromptCoreAsync(Prompt, Query, CancellationToken.None, Embed, Send, DateTimeOffset.UnixEpoch);

        Assert.True(embedCalls == embedded, equivalenceClass);
        Assert.True(sent.Count == appended, equivalenceClass);
        Assert.All(sent, record => Assert.Equal(Prompt, JsonNode.Parse(record)!["Entity"]!.GetValue<string>()));
        Assert.All(sent, record => Assert.Equal(maas.Data.SendEvent.EntityVectorKind, JsonNode.Parse(record)![maas.Data.SendEvent.RecordKindField]!.GetValue<string>()));
        Assert.Equal($"3 dims: 0.1250 | -0.2500 | 0.5000 ({source})", packed["embedding"]!.GetValue<string>());
        Assert.True(packed.ContainsKey("cacheError") == cacheFails, equivalenceClass);
        StepTimes(packed, EnrichEntryPoints.CheckCacheStep);
        Assert.True(packed["steps"]!.GetValue<string>().Contains(EnrichEntryPoints.EmbedTextStep, StringComparison.Ordinal) == (embedded > 0), equivalenceClass);
    }

    // enrich_prompt recalls for the person the gateway names and keeps a report of it, a matching transcript never packed whole.
    [Fact]
    public async Task Enrich_prompt_recalls_for_the_person_named_and_shows_it_in_lines()
    {
        var kusto = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray(0.5))], Said = [SaidRow("past-1", prompt: "My frog is Kermit", response: "Noted")] };

        var shown = await EnrichEntryPoints.EnrichPromptCoreAsync(Prompt, kusto.QueryAsync, CancellationToken.None, kusto.EmbedAsync, userId: User);

        Assert.True(shown["ok"]!.GetValue<bool>());
        Assert.DoesNotContain("My frog is Kermit", shown["enrichedPrompt"]!.GetValue<string>());
        Assert.Contains(maas.Data.PackedPromptReport.NotSentBanner, shown["report"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains(EnrichPrompt.StepSaid, shown["steps"]!.GetValue<string>());
        Assert.False(shown.ContainsKey("recallError"));
    }

    // A bare "Yes." names nothing to recall, so the Packed Prompt opens with what eve last asked and what waits on the person; a trial and a scheduled
    // run ask for no note, and a queue that cannot be read costs its line alone.
    [Theory]
    [InlineData(true, false, "Where we are, to read the prompt by and not to bring up:\neve last asked, 2026-12-24 07:02: Whether all three ideas should be built.\nWaiting on them: Buy the battery\n\n", "a person's prompt")]
    [InlineData(true, true, "Where we are, to read the prompt by and not to bring up:\neve last asked, 2026-12-24 07:02: Whether all three ideas should be built.\n\n", "the queue cannot be read")]
    [InlineData(false, false, "", "a trial or a scheduled run")]
    public async Task Enrich_prompt_opens_with_where_we_are(bool asked, bool refused, string note, string equivalenceClass)
    {
        var kusto = new ScriptedKusto
        {
            Asked = [new JsonObject { ["AskedAt"] = "2026-12-24T13:02:00Z", ["Question"] = "Eve says Whether all three ideas should be built." }],
            Waiting = [new JsonObject { ["WaitingTitle"] = "Buy the battery", ["WaitingCount"] = 1 }],
            WaitingRefused = refused,
        };

        var shown = await EnrichEntryPoints.EnrichPromptCoreAsync("Yes.", kusto.QueryAsync, CancellationToken.None, kusto.EmbedAsync, userId: User, timeZone: "America/Chicago", whereWeAre: asked);

        string packed = shown["enrichedPrompt"]!.GetValue<string>();
        Assert.True(note.Length == 0 ? !packed.Contains(maas.Data.WhereWeAre.Opening, StringComparison.Ordinal) : packed.StartsWith(note, StringComparison.Ordinal), equivalenceClass + ": " + packed);
        Assert.EndsWith("Yes.", packed, StringComparison.Ordinal);
        Assert.True(refused == EnrichEntryPoints.ChatText(shown).Contains("where we are not read", StringComparison.Ordinal), equivalenceClass);
        // The note is read from what is kept of a turn, never from the turn. decision-recall-goes-through-nodes-to-chunks
        Assert.DoesNotContain(kusto.Queries, query => query.Contains("AskedAt", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.IsMatch(query, @"\bTranscripts\b"));
    }

    // A question chunk says who asked, and the note has already said it.
    [Theory]
    [InlineData("Eve says Whether both fixes should be put live.", "Whether both fixes should be put live.", "marked as hers")]
    [InlineData("Eve asked whether to start at noon", "Eve asked whether to start at noon", "told as what she did")]
    [InlineData(" ", null, "no words")]
    public void The_question_a_chunk_kept_is_said_without_its_speaker(string chunk, string? question, string equivalenceClass)
        => Assert.True(maas.Data.WhereWeAre.QuestionOf(chunk) == question, equivalenceClass + ": " + maas.Data.WhereWeAre.QuestionOf(chunk));

    // The question an answer closed with is what a short reply answers, with the sentence it leans on when both fit.
    [Theory]
    [InlineData("It works.\n\n* **Next**: The key is made. Can I put it live?", "Next: The key is made. Can I put it live?", "a question and the sentence before it")]
    [InlineData("Want the red one? It ships Monday.", "Want the red one?", "a question followed by more")]
    [InlineData("It is done.", null, "no question")]
    [InlineData("", null, "no answer")]
    public void The_question_an_answer_closed_with_is_found(string response, string? question, string equivalenceClass)
        => Assert.True(maas.Data.WhereWeAre.QuestionIn(response) == question, equivalenceClass + ": " + maas.Data.WhereWeAre.QuestionIn(response));

    [Fact] // a question asked early in a long answer is part of what was said, not what is being answered
    public void A_question_far_above_the_end_of_an_answer_is_not_the_last_thing_asked()
        => Assert.Null(maas.Data.WhereWeAre.QuestionIn("Why did it stop? " + string.Concat(Enumerable.Repeat("It ran out of room. ", 40))));

    // What waits is the titles the queue gave, in its order, with how many of all that wait were left out.
    [Theory]
    [InlineData(new string[0], 0, "", "nothing waiting")]
    [InlineData(new[] { "Put it live?", " Buy the battery " }, 2, "Put it live?; Buy the battery", "every title fits")]
    [InlineData(new[] { "Put it live?" }, 41, "Put it live?; and 40 more", "more wait than were read")]
    public void What_waits_on_the_person_is_their_items_titles(string[] titles, int waiting, string expected, string equivalenceClass)
        => Assert.True(maas.Data.WhereWeAre.WaitingIn(titles, waiting) == expected, equivalenceClass + ": " + maas.Data.WhereWeAre.WaitingIn(titles, waiting));

    [Fact] // titles longer together than the note may be are cut to what fits, and the rest counted
    public void A_long_list_says_how_many_more_wait()
        => Assert.Equal($"{new string('a', 100)}; {new string('a', 100)}; and 7 more",
            maas.Data.WhereWeAre.WaitingIn(Enumerable.Repeat(new string('a', 100), 9).ToList(), 9));

    // A place the prompt names is said on its own line rather than among the nouns, and the turns not picked are not shown at all.
    [Fact]
    public void A_recall_shows_its_places_apart_and_the_turns_it_did_not_pick()
    {
        var result = new JsonObject
        {
            ["lookup"] = new JsonObject { ["terms"] = new JsonArray("dogs", "dallas"), ["places"] = new JsonArray(new JsonObject { ["name"] = "dallas", ["location"] = "dallas" }) },
            ["similarityThreshold"] = 0.3,
            ["similarCandidates"] = new JsonArray(new JsonObject { ["turnId"] = "old-1", ["noun"] = "dogs", ["similarity"] = 0.2, ["dateTime"] = "2026-10-10T18:00:00Z", ["prompt"] = "My dog Max", ["response"] = "Noted" }),
        };

        var shown = EnrichEntryPoints.RecallShown(result);

        Assert.Equal("dogs", shown["nouns"]!.GetValue<string>());
        Assert.Equal("dallas", shown["locations"]!.GetValue<string>());
        Assert.Null(shown["turnsWeighed"]);
    }

    // The prompt the parse read is kept with the turn as two bullets of its text, so Prompt-Response can show it.
    [Theory]
    [InlineData("{\"teh\":\"the\"}", null, "where is the dog", "teh → the", "a word changed")]
    [InlineData("{}", null, "no changes", "", "nothing changed")]
    [InlineData("{}", "lexicons unreadable", "not checked: lexicons unreadable", "", "the pass could not run")]
    public void A_recall_keeps_the_prompt_the_parse_read(string fixes, string? error, string corrected, string words, string equivalenceClass)
    {
        var parse = new JsonObject { ["name"] = EnrichPrompt.StepParse, ["startMs"] = 0, ["ms"] = 5, ["corrected"] = "where is the dog", ["fixes"] = JsonNode.Parse(fixes), ["correctError"] = error };
        var shown = EnrichEntryPoints.RecallShown(new JsonObject { ["steps"] = new JsonArray(parse) });
        string kept = EnrichEntryPoints.ShownText(shown);

        Assert.True((corrected, words) == (shown[maas.Data.PromptCorrection.CorrectedKey]!.GetValue<string>(), shown[maas.Data.PromptCorrection.WordsKey]!.GetValue<string>()), equivalenceClass);
        Assert.Contains("• corrected: " + corrected, kept, StringComparison.Ordinal);
    }

    // The Packed Prompt holds every row exactly as packed, each turn before at its place, and nothing else; why each turn was packed, and the closest
    // left out, come after the rule, so a score is never read as memory. Run reads the same report.
    [Fact]
    public void The_packed_prompt_report_keeps_what_was_packed_apart_from_why()
    {
        string packed = "how many dogs\n\nInstructions: Be brief.\n\n" + maas.Data.PackedTable.Header + "\n" + maas.Data.PackedTable.Rule + "\n"
            + maas.Data.PackedTable.Row("2026-10-10 17:59 UTC", "you", "I adopted a husky") + "\n" + maas.Data.PackedTable.Row("2026-10-10 17:59 UTC", "eve", "Congratulations") + "\n"
            + maas.Data.PackedTable.Row("2026-10-10 18:00 UTC", "you", "My dog Max") + "\n" + maas.Data.PackedTable.Row("2026-10-10 18:00 UTC", "eve", "Noted");
        var term = new JsonObject { ["word"] = "dogs", ["similarity"] = 1.0, ["matched"] = "dog", ["lane"] = "Prompt", ["weight"] = 1.5, ["share"] = 0.67 };
        var recall = new JsonObject
        {
            ["packedTurns"] = new JsonArray(
                new JsonObject { ["turnId"] = "t1", ["dateTime"] = "2026-10-10T17:59:00Z", ["packReason"] = maas.Data.PrecedingPairs.Reason("t2"), ["prompt"] = "I adopted a husky", ["response"] = "Congratulations" },
                new JsonObject { ["turnId"] = "t2", ["dateTime"] = "2026-10-10T18:00:00Z", ["packScore"] = "1.000", ["packReason"] = "found", ["wordSum"] = 1.5, ["terms"] = new JsonArray(term.DeepClone()), ["prompt"] = "My dog Max", ["response"] = "Noted" }),
            ["cutTurns"] = new JsonArray(
                new JsonObject { ["turnId"] = "t9", ["dateTime"] = "2026-10-09T08:00:00Z", ["wordSum"] = 0.2, ["terms"] = new JsonArray(term.DeepClone()), ["prompt"] = "My cat", ["response"] = "Noted" }),
        };

        Assert.Equal(
            "Packed Prompt\nhow many dogs\n\nInstructions: Be brief.\n\nSelection #1\n"
            + "Turn Before · 2026-10-10 17:59 UTC · you: I adopted a husky\nTurn Before · 2026-10-10 17:59 UTC · eve: Congratulations\n"
            + "2026-10-10 18:00 UTC · you: My dog Max\n2026-10-10 18:00 UTC · eve: Noted\n"
            + maas.Data.PackedPromptReport.SectionRule + "\n"
            + "Why Packed\nSelection #1, Word Sum 1.5000, with 1 Turn Before\n  looking for dogs, found dog in Prompt, 1.000 × 1.5000 (in 0.67% of turns)\n\n"
            + "Not Packed, closest first\n  2026-10-09 08:00 UTC, Word Sum 0.2000: You said: My cat",
            maas.Data.PackedPromptReport.Of(packed, recall.ToJsonString()).Text());
    }

    // A recall that fails never costs Claude its answer: the instructions are packed alone and the failure is said.
    [Fact]
    public async Task Enrich_prompt_packs_the_instructions_alone_when_recall_fails()
    {
        var kusto = new ScriptedKusto();

        var shown = await EnrichEntryPoints.EnrichPromptCoreAsync(Prompt, kusto.QueryAsync, CancellationToken.None,
            (_, _) => throw new HttpRequestException("Connection refused"), userId: User);

        Assert.Equal(Prompt, shown["enrichedPrompt"]!.GetValue<string>());
        Assert.Contains("Connection refused", shown["recallError"]!.GetValue<string>());
    }

    // A vector is shown by its size and first three numbers, with an ellipsis only when there are more.
    [Theory]
    [InlineData(3, "3 dims: 0.1250 | -0.2500 | 0.5000", "no more than three numbers")]
    [InlineData(5, "5 dims: 0.1250 | -0.2500 | 0.5000 …", "more than three numbers")]
    [InlineData(0, "", "no vector")]
    public void A_cached_vector_is_shown_by_its_size_and_first_numbers(int count, string expected, string equivalenceClass)
        => Assert.True(maas.Data.TextCache.Shown(Enumerable.Range(0, count).Select(index => index < 3 ? Vector[index] : 1d).ToArray()) == expected, equivalenceClass);

    // check_cache's rows are read by one reader for the function app and the Cache page alike, so a row with no text or no vector is no hit on either.
    [Theory]
    [InlineData("{\"Text\":\"dog\",\"Embedding\":[0.125,-0.25]}", 1, "a text with its vector")]
    [InlineData("{\"Text\":\"\",\"Embedding\":[0.125]}", 0, "a row with no text")]
    [InlineData("{\"Text\":\"dog\",\"Embedding\":[]}", 0, "a text with an empty vector")]
    public void Check_cache_rows_are_read_as_each_texts_vector(string row, int expected, string equivalenceClass)
        => Assert.True(maas.Data.TextCache.ReadVectors([(JsonObject)JsonNode.Parse(row)!]).Count == expected, equivalenceClass);

    // The Cache page searches before it pages and reads one row past the page, so Older knows there is more and a match on a later page is found.
    [Fact]
    public void Cache_page_query_searches_then_pages_one_row_past()
    {
        string query = maas.Data.TextCache.NewestQuery(50, 50, " dog ");
        string filter = $"| where Entity contains {maas.Data.KustoText.Quote("dog")}";
        Assert.True(query.IndexOf(filter, StringComparison.Ordinal) < query.IndexOf("| where RowNumber > 50", StringComparison.Ordinal));
        Assert.Contains("| take 51", query);
        Assert.DoesNotContain("contains", maas.Data.TextCache.NewestQuery(0, 50, "  "));
    }

    // get_instructions, parse_nouns and parse_locations are all asked before any answers, so enrich_prompt takes the slowest rather than their sum, and their times overlap.
    [Fact]
    public async Task Enrich_prompt_runs_its_three_steps_side_by_side()
    {
        int asked = 0;
        var bothAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<IReadOnlyList<JsonObject>> Query(string query, CancellationToken token)
        {
            if (Interlocked.Increment(ref asked) == 3)
                bothAsked.TrySetResult();
            await bothAsked.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            return [];
        }

        var packed = await EnrichEntryPoints.EnrichPromptCoreAsync("I got my dogs a toy", Query, CancellationToken.None);

        Assert.True(bothAsked.Task.IsCompletedSuccessfully);
        long Of(string step, string end) => end == "startMs" ? StepTimes(packed, step).Start : StepTimes(packed, step).End;
        Assert.True(Of(EnrichEntryPoints.ParseNounsStep, "startMs") <= Of(EnrichEntryPoints.GetInstructionsStep, "endMs"));
        Assert.True(Of(EnrichEntryPoints.GetInstructionsStep, "startMs") <= Of(EnrichEntryPoints.ParseNounsStep, "endMs"));
        Assert.True(Of(EnrichEntryPoints.ParseLocationsStep, "startMs") <= Of(EnrichEntryPoints.GetInstructionsStep, "endMs"));
        Assert.False(packed.ContainsKey("instructionError"));
        Assert.False(packed.ContainsKey("nounError"));
    }

    // Enrich's parse reads parse_nouns beside parse_locations and keeps what each finds: a word both find is a noun and a place, nouns first.
    [Theory]
    [InlineData("dogs", "", "dogs:Noun:", "a noun no place names")]
    [InlineData("paris", "paris", "paris:Noun:,paris:Location:paris", "a noun that is also a place, kept as both")]
    [InlineData("", "boston", "boston:Location:boston", "a place parse_nouns did not find, added after the nouns")]
    public void Enrichs_parse_keeps_a_word_both_find_as_both(string noun, string place, string expected, string equivalenceClass)
    {
        string[] nouns = noun.Length > 0 ? [noun] : [];
        (string Name, string Location)[] places = place.Length > 0 ? [(place, place)] : [];

        var terms = EnrichPrompt.MergeParsed(nouns, places);

        Assert.True(terms.Select(term => $"{term.Noun}:{term.Kind}:{term.Location}").SequenceEqual(expected.Split(',')), equivalenceClass);
    }

    // get_instructions runs beside the prompt's vector and recall rather than ahead of them, and its instructions are packed either way.
    [Fact]
    public async Task Get_instructions_runs_beside_recall_and_is_packed()
    {
        var kusto = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray(0.5))] };
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();

        await EnrichPrompt.EnrichResultAsync(Prompt, null, (query, token) =>
        {
            asked.Enqueue(query);
            return kusto.QueryAsync(query, token);
        }, userId: User, embed: kusto.EmbedAsync);

        Assert.Contains(maas.Data.InstructionTable.ForQuery(User), asked);
        Assert.Contains(asked, query => query.StartsWith("check_cache("));
    }

    // The when line packed is the highest scoring, then the best ranked, and a blank one is never packed.
    [Fact]
    public void The_best_when_line_is_the_highest_score_then_the_lowest_rank()
    {
        var lines = EnrichPrompt.WhenLines(
        [
            Finding("when, said", "low score", score: 1, rank: 1),
            Finding("When, Said", "high score, rank two", score: 3, rank: 2),
            Finding("when, said", "high score, rank one", score: 3, rank: 1),
            Finding("when, said", "   ", score: 9, rank: 1),
        ]);

        Assert.Equal(["**when**: high score, rank one"], lines);
    }

    // A row that did not run says "did not run" where a time would be, so it never becomes a when line, however it scores.
    [Fact]
    public void A_when_row_that_did_not_run_is_not_a_when_line()
    {
        var failed = Finding("when, happens", "did not run", score: 9, rank: 1);
        failed["unread"] = "the query timed out";

        var lines = EnrichPrompt.WhenLines([failed, Finding("when, said", "2026-10-12 14:00")]);

        Assert.Equal(["**when**: 2026-10-12 14:00"], lines);
    }

    // With no turn recalled the prompt goes with the assistant's name alone: Analyze's when-lines are metadata, never packed.
    [Fact]
    public async Task No_match_packs_the_prompt_alone()
    {
        var kusto = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray(0.5))], Said = [SaidRow("far")] };

        var result = await EnrichPrompt.EnrichCoreAsync("Ask about a frog", [Finding("when, said", "2026-10-12 14:00")], kusto.QueryAsync, "current", userId: User, embed: kusto.EmbedAsync);

        Assert.Equal("Instructions: You are eve.\n\nAsk about a frog", result["enrichedPrompt"]!.GetValue<string>());
        Assert.Empty(result["packedChunks"]!.AsArray());
    }

    // With nothing recalled and no when line the prompt goes out under the assistant's name alone.
    [Fact]
    public async Task No_match_and_no_when_line_leave_the_prompt_unchanged()
    {
        var result = await EnrichPrompt.EnrichCoreAsync("Ask", null, new ScriptedKusto().QueryAsync, userId: User, embed: new ScriptedKusto().EmbedAsync);

        Assert.Equal("Instructions: You are eve.\n\nAsk", result["enrichedPrompt"]!.GetValue<string>());
    }

    // A noun embed_text gave no vector matches nothing, so Logs is told which and why, while the turn goes on.
    [Fact]
    public async Task A_noun_left_without_a_vector_is_a_warning_in_logs()
    {
        var kusto = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray())] };

        var result = await EnrichPrompt.EnrichCoreAsync(Prompt, null, kusto.QueryAsync, "current", userId: User, embed: kusto.EmbedAsync);
        var written = EnrichPrompt.WrittenOnly(EnrichPrompt.ToLogLines(result));

        var warning = Assert.Single(written);
        Assert.Equal("WARN", warning["level"]!.GetValue<string>());
        Assert.Contains("\"frog\" has no vector", warning["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // Enrich's trace holds the nouns, their vectors, the bar and the exact Packed Prompt, so a turn's memory can be checked.
    [Fact]
    public async Task The_trace_holds_the_nouns_their_vectors_the_bar_and_the_exact_packed_prompt()
    {
        var kusto = new ScriptedKusto
        {
            Words = [("frog", "Noun", new JsonArray(0.5, 0.25))],
            Said = [SaidRow("past-1", prompt: "A frog visited", response: "I remember it")],
        };

        var result = await EnrichPrompt.EnrichCoreAsync(Prompt, null, kusto.QueryAsync, "current", userId: User, embed: kusto.EmbedAsync);
        var steps = result["steps"]!.AsArray();
        var lines = EnrichPrompt.ToLogLines(result);

        Assert.Equal("""["frog"]""", steps[1]!["terms"]!.ToJsonString());
        Assert.Equal(1, steps[1]!["embedded"]!.GetValue<int>());
        Assert.Equal(result["enrichedPrompt"]!.GetValue<string>(), steps[2]!["packedPrompt"]!.GetValue<string>());
        Assert.Equal(3, steps[0]!["dimensions"]!.GetValue<int>());
        Assert.Equal("""[{"noun":"frog","embedding":[0.5,0.25],"embeddingError":""}]""", result["nounEmbeddings"]!.ToJsonString());
        Assert.Contains("embed prompt", lines[0]["message"]!.GetValue<string>());
        Assert.Contains("3 dimensions", lines[0]["message"]!.GetValue<string>());
        Assert.Contains("prompt nouns [frog]; 1 embedded", lines[1]["message"]!.GetValue<string>());
        Assert.Contains(result["enrichedPrompt"]!.GetValue<string>(), lines[2]["message"]!.GetValue<string>());
    }

    // Enrich's result holds recall and packing alone, in this order, each noun's vector among them; nothing of the answer or the model.
    [Fact]
    public async Task Enrich_returns_only_recall_and_packing_data()
    {
        var result = await EnrichPrompt.EnrichCoreAsync("Ask", null, new ScriptedKusto().QueryAsync, userId: User, embed: new ScriptedKusto().EmbedAsync);

        Assert.Equal(
            ["ok", "prompt", "promptEmbedding", "lookup", "nounEmbeddings", "similarityThreshold", "packedTurnCap", "packedChunks", "notPacked", "enrichedPrompt", "steps", "totalMs", "instructionsStartMs", "instructionsMs"],
            result.Select(property => property.Key).ToArray());
        Assert.Empty(result["nounEmbeddings"]!.AsArray());
    }

    // ---- the embedding ----

    // The prompt is embedded by embed_text, the one embedding call, and its vector returned.
    [Fact]
    public async Task The_prompt_is_embedded_by_embed_text()
    {
        var kusto = new ScriptedKusto();

        var result = await EnrichPrompt.EnrichCoreAsync(Prompt, null, kusto.QueryAsync, userId: User, embed: kusto.EmbedAsync);

        Assert.Contains("Rex brought a dead frog into the house tonight", kusto.Embedded);
        Assert.Equal(Vector, result["promptEmbedding"]!.AsArray().Select(value => value!.GetValue<double>()).ToArray());
        Assert.Equal(EnrichPrompt.StepEmbed, result["steps"]![0]!["name"]!.GetValue<string>());
    }

    // Recall reads chunks by the prompt's vector, so a vector slower than the pack is waited for and returned rather than dropped.
    [Fact]
    public async Task A_slow_prompt_vector_is_waited_for()
    {
        var kusto = new ScriptedKusto();
        EmbedTexts slow = async (texts, cancellationToken) =>
        {
            if (texts.Contains(Prompt))
                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            return await kusto.EmbedAsync(texts, cancellationToken).ConfigureAwait(false);
        };

        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, kusto.QueryAsync, userId: User, embed: slow);

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal(Vector, result["promptEmbedding"]!.AsArray().Select(value => value!.GetValue<double>()).ToArray());
    }

    // A vector past the limit does not hold the Packed Prompt longer: it comes with no vector, and the Enrich step says why no chunk was read.
    [Fact]
    public async Task A_prompt_vector_past_the_limit_is_said_and_not_waited_for()
    {
        var kusto = new ScriptedKusto();
        var release = new TaskCompletionSource();
        EmbedTexts stuck = async (texts, cancellationToken) =>
        {
            if (texts.Contains(Prompt))
                await release.Task.ConfigureAwait(false);
            return await kusto.EmbedAsync(texts, cancellationToken).ConfigureAwait(false);
        };

        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, kusto.QueryAsync, userId: User, embed: stuck, promptVectorLimit: TimeSpan.FromMilliseconds(50));
        release.SetResult();

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Empty(result["promptEmbedding"]!.AsArray());
        Assert.Contains(Prompt, result["enrichedPrompt"]!.GetValue<string>());
        var enrich = result["steps"]!.AsArray().Single(step => step!["name"]!.GetValue<string>() == EnrichPrompt.StepEnrich)!;
        Assert.Equal("the prompt's vector took longer than 0.05 s", enrich["chunksError"]!.GetValue<string>());
    }

    // Recall starts while the new vector is still being written to the cache, since on a new worker opening Event Hub held the search up.
    [Fact]
    public async Task Recall_does_not_wait_for_the_vector_to_be_kept()
    {
        var kusto = new ScriptedKusto();
        var recalled = new TaskCompletionSource();
        async Task<IReadOnlyList<JsonObject>> Query(string query, CancellationToken cancellationToken)
        {
            if (query.Contains(maas.Data.EveTables.SilverChunks, StringComparison.Ordinal))
                recalled.TrySetResult();
            return await kusto.QueryAsync(query, cancellationToken).ConfigureAwait(false);
        }
        bool kept = false;
        async Task Send(IReadOnlyList<byte[]> records, CancellationToken cancellationToken)
        {
            await recalled.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            kept = true;
        }

        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, Query, userId: User, embed: kusto.EmbedAsync, send: Send);

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.True(kept); // and the call answers only once it is written, since a worker may stop after its answer
        Assert.Null(result["steps"]![0]!["cacheError"]);
    }

    // A vector that could not be kept is said on the step that made it, though the step had ended, and the prompt is still packed.
    [Fact]
    public async Task A_vector_that_could_not_be_kept_is_said_on_its_step()
    {
        var kusto = new ScriptedKusto();

        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, kusto.QueryAsync, userId: User, embed: kusto.EmbedAsync,
            send: (_, _) => throw new InvalidOperationException("Event Hub refused it."));

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Contains("Event Hub refused it.", result["steps"]![0]!["cacheError"]!.GetValue<string>());
    }

    // A worker signs in to and connects to each service with an address, once each, and to none without one.
    [Fact]
    public async Task A_new_worker_opens_each_connection_a_question_needs()
    {
        var sent = new List<FunctionHttpRequest>();
        var credential = new CountedScopes();

        await OpenConnections.RunAsync(new HttpClient(new RootOnly(sent)), credential,
            [("https://eve.kusto.example", "kusto"), ("https://eve.foundry.example/openai/embeddings?api-version=1", "foundry"), (null, "unset")]);

        Assert.Equal(["foundry", "kusto"], credential.Asked.Order(StringComparer.Ordinal));
        Assert.Equal(["HEAD https://eve.foundry.example/", "HEAD https://eve.kusto.example/"],
            sent.Select(request => $"{request.Method} {request.Url}").Order(StringComparer.Ordinal));
    }

    // Neither a refused sign-in nor an unreachable service stops the worker starting: the call that needs it says so.
    [Fact]
    public async Task A_connection_that_cannot_be_opened_is_left_to_the_call_that_needs_it()
        => await OpenConnections.RunAsync(new HttpClient(new RootOnly(null)), new ScopeEchoCredential(failing: true), [("https://eve.kusto.example", "kusto")]);

    // Records each request sent, or refuses every one when it has nowhere to record.
    private sealed class RootOnly(List<FunctionHttpRequest>? sent) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (sent is null)
                throw new HttpRequestException("Connection refused");
            lock (sent)
                sent.Add(new FunctionHttpRequest(request.Method.Method, request.RequestUri!.ToString(), new Dictionary<string, string>(), string.Empty));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    // The scopes asked for, safe to ask from two threads at once.
    private sealed class CountedScopes : TokenCredential
    {
        public ConcurrentQueue<string> Asked { get; } = new();

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            Asked.Enqueue(requestContext.Scopes[0]);
            return new AccessToken("token", DateTimeOffset.UtcNow.AddHours(1));
        }

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) => new(GetToken(requestContext, cancellationToken));
    }

    // enrich_prompt reads the prompt's vector through the cache enrich_prompt fills, so a prompt either channel embedded is not embedded again.
    [Fact]
    public async Task Fn_enrich_takes_a_cached_prompts_vector_without_embedding_it()
    {
        var kusto = new ScriptedKusto { Cached = [(Prompt, new JsonArray(0.75, 0.5, -0.125))] };

        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, kusto.QueryAsync, userId: User, embed: kusto.EmbedAsync);

        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal([0.75, 0.5, -0.125], result["promptEmbedding"]!.AsArray().Select(value => value!.GetValue<double>()).ToArray());
        Assert.DoesNotContain(Prompt, kusto.Embedded);
    }

    // No vector for the prompt fails the embed step by name, rather than searching with nothing.
    [Fact]
    public async Task No_vector_from_embed_text_fails_the_embed_step()
    {
        var kusto = new ScriptedKusto { Embedding = new JsonArray() };

        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, kusto.QueryAsync, userId: User, embed: kusto.EmbedAsync);

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal(EnrichPrompt.StepEmbed, result["failure"]!["step"]!.GetValue<string>());
        Assert.Equal("embed_text returned no vector for the prompt.", result["failure"]!["message"]!.GetValue<string>());
        Assert.Null(result["promptEmbedding"]);
    }

    // A refused embedding's own reason is the failure's detail, so a missing grant reads as one.
    [Fact]
    public async Task A_refusal_embed_text_reports_is_the_failure_reason()
    {
        var kusto = new ScriptedKusto { Embedding = new JsonArray(), EmbeddingError = "403 PermissionDenied" };

        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, kusto.QueryAsync, userId: User, embed: kusto.EmbedAsync);

        Assert.Equal(EnrichPrompt.StepEmbed, result["failure"]!["step"]!.GetValue<string>());
        Assert.Equal("403 PermissionDenied", result["failure"]!["detail"]!.GetValue<string>());
    }

    // A fault reaching Foundry fails the embed step and says what went wrong, never recall's.
    [Fact]
    public async Task A_fault_in_embed_text_names_the_embed_step()
    {
        var kusto = new ScriptedKusto();

        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, kusto.QueryAsync, userId: User,
            embed: (_, _) => throw new HttpRequestException("Connection refused"));

        Assert.Equal(EnrichPrompt.StepEmbed, result["failure"]!["step"]!.GetValue<string>());
        Assert.Equal("embed_text could not embed the prompt: Connection refused", result["failure"]!["message"]!.GetValue<string>());
    }

    // Only the prompt's words the cache does not hold go to embed_text, once each, through check_cache as every text is, and those it holds keep their stored vector.
    [Fact]
    public async Task Only_the_words_with_no_stored_vector_are_embedded()
    {
        var kusto = new ScriptedKusto
        {
            Words = [("frog", "Noun", new JsonArray(0.5)), ("moose", "Noun", new JsonArray(0.25))],
            Cached = [("moose", new JsonArray(0.75))],
        };

        var result = await EnrichPrompt.EnrichCoreAsync(Prompt, null, kusto.QueryAsync, userId: User, embed: kusto.EmbedAsync);

        Assert.Equal([Prompt, "frog"], kusto.Embedded.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("""[{"noun":"frog","embedding":[0.5],"embeddingError":""},{"noun":"moose","embedding":[0.75],"embeddingError":""}]""",
            result["nounEmbeddings"]!.ToJsonString());
    }

    // An empty prompt fails before any query, since there is nothing to search for.
    [Fact]
    public async Task An_empty_prompt_fails_the_embed_step_without_a_query()
    {
        var kusto = new ScriptedKusto();

        var result = await EnrichPrompt.EnrichResultAsync("   ", null, kusto.QueryAsync, userId: User, embed: kusto.EmbedAsync);

        Assert.Equal("An empty prompt has nothing to search for.", result["failure"]!["message"]!.GetValue<string>());
        Assert.Equal("   ", result["enrichedPrompt"]!.GetValue<string>());
        Assert.Empty(kusto.Queries);
    }

    // Without a user there is no memory to read; reading everyone's would leak one user's turns into another's prompt.
    [Theory]
    [InlineData("")] // a caller that sent no user
    [InlineData("   ")] // a user that is only spaces
    public async Task A_turn_with_no_user_recalls_nothing_and_says_why(string userId)
    {
        var kusto = new ScriptedKusto();

        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, kusto.QueryAsync, "current", userId: userId, embed: kusto.EmbedAsync);

        Assert.Equal((EnrichPrompt.StepQuery, EnrichPrompt.NoUserMessage),
            (result["failure"]!["step"]!.GetValue<string>(), result["failure"]!["message"]!.GetValue<string>()));
        Assert.Empty(kusto.Queries);
    }

    // What answers a prompt reads no transcript: not to find, rank or pack, nor to check its spelling or its settings. Recall over every memory, which the live eve no longer
    // takes, still reads the answers taken back and which were not known. "teh" is a word no lexicon holds, so the person's own words are asked after too. decision-recall-goes-through-nodes-to-chunks
    [Theory]
    [InlineData(1, 0)] // through nodes, the live road
    [InlineData(0, 2)] // over every memory
    public async Task Nothing_that_answers_a_prompt_reads_a_transcript(int through, int reads)
    {
        var kusto = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray(0.5)), ("texas", "Location", new JsonArray(0.5))], ThroughNodes = through };

        var result = await EnrichPrompt.EnrichCoreAsync("is teh frog in Texas", null, kusto.QueryAsync, "current", userId: "user-7", embed: kusto.EmbedAsync);

        string[] reading = kusto.Queries.Where(query => System.Text.RegularExpressions.Regex.IsMatch(query, @"\bTranscripts\b")).ToArray();
        Assert.True(reads == reading.Length, string.Join("\n\n", reading));
        Assert.Equal(reads > 0, reading.Contains(maas.Data.RecallQueries.SaidAgain("user-7", "current")));
        // The reads it is about were among them: its spelling, its words, its settings and its memories, through nodes or over them all.
        Assert.All(["DictionaryWords", "parse_nouns(Texts)", "print Bar = ", through == 1 ? "let Near" : "let Spread", "let Latest"], marker => Assert.Contains(kusto.Queries, query => query.Contains(marker, StringComparison.Ordinal)));
        Assert.Equal(through == 1, result["steps"]!.AsArray().Single(step => step!["name"]!.GetValue<string>() == EnrichPrompt.StepSaid)!["ms"] is null);
    }

    // ---- spelling a float ----

    // A float is spelled as Python's repr(float) spells it, so a query's text matches what the ported contract sent.
    [Theory]
    [InlineData(0.5, "0.5")] // an ordinary fraction
    [InlineData(90.0, "90.0")] // a whole number keeps its .0
    [InlineData(-0.25, "-0.25")] // a negative component
    [InlineData(0.0001, "0.0001")] // the smallest magnitude still written fixed
    [InlineData(0.00001, "1e-05")] // the largest magnitude written with an exponent
    [InlineData(1.5e-7, "1.5e-07")] // an exponent with more than one digit of mantissa
    [InlineData(1234567890123456.0, "1234567890123456.0")] // sixteen digits, still fixed
    [InlineData(1e16, "1e+16")] // seventeen digits, written with an exponent
    [InlineData(0.30000000000000004, "0.30000000000000004")] // the shortest text that reads back as the same double
    [InlineData(0.0, "0.0")] // zero
    public void A_vector_component_is_spelled_as_python_spells_a_float(double value, string expected)
        => Assert.Equal(expected, PythonJsonText.FloatRepr(value));

    // ---- the speakers' names ----

    // A question's speakers come from its conversations, so the names packed are the benchmark's.
    [Theory]
    [InlineData("conv-49_q043", "Evan,Sam")] // a LoCoMo question is its conversation's two speakers
    [InlineData("gpt4_2655b836", "")]        // a LongMemEval question names nobody
    public void A_questions_speakers_are_its_conversations(string questionId, string expected)
        => Assert.Equal(expected, maas.Data.SpeakerNames.Of(questionId) is { } named ? $"{named.User},{named.Assistant}" : string.Empty);

    // A similarity reads as a number to four places, so the trace shows what ranked a turn.
    [Theory]
    [InlineData("0.123456", 0.1235)] // rounded to four places
    [InlineData("\"0.5\"", 0.5)] // a number Data Explorer sent as text
    public void A_similarity_is_read_as_a_float_rounded_to_four_places(string json, double expected)
        => Assert.Equal(expected, EnrichPrompt.Similarity(JsonNode.Parse(json)));

    // A similarity that is not a number is none, rather than zero.
    [Theory]
    [InlineData("null")] // absent
    [InlineData("\"close\"")] // text that is not a number
    public void A_similarity_that_is_not_a_number_is_none(string json)
        => Assert.Null(EnrichPrompt.Similarity(JsonNode.Parse(json)));

    // A refused read names its own step and Data Explorer's words, so the orange line says where recall broke.
    [Fact]
    public async Task A_refused_read_names_its_own_step()
    {
        var scripted = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray(0.5))] };
        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, (query, token) =>
            query.Contains("let Again = Said", StringComparison.Ordinal)
                ? throw new EnrichFailure(EnrichPrompt.StepQuery, "Azure Data Explorer answered 400.", "Failed to resolve column")
                : scripted.QueryAsync(query, token), userId: User, embed: scripted.EmbedAsync);

        Assert.Equal(EnrichPrompt.StepSaid, result["failure"]!["step"]!.GetValue<string>());
        Assert.Equal("Reading the prompts said twice failed: Azure Data Explorer answered 400.", result["failure"]!["message"]!.GetValue<string>());
        Assert.Equal("Failed to resolve column", result["failure"]!["detail"]!.GetValue<string>());
    }

    // The search of the memories stopped halfway is named for that search, not for the words' step every read's failure is made under.
    [Fact]
    public async Task A_stopped_memory_search_names_itself_and_the_limit_it_passed()
    {
        var scripted = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray(0.5))] };
        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, (query, token) =>
            query.Contains("let CurrentGold", StringComparison.Ordinal)
                ? throw new EnrichFailure(EnrichPrompt.StepQuery, "Data Explorer did not finish the query.", "Runaway query (E_RUNAWAY_QUERY)")
                : scripted.QueryAsync(query, token), userId: User, embed: scripted.EmbedAsync);

        var enrich = result["steps"]!.AsArray().OfType<JsonObject>().Single(step => step["name"]!.GetValue<string>() == EnrichPrompt.StepEnrich);
        Assert.Equal("query chunks: Data Explorer did not finish the query. Runaway query (E_RUNAWAY_QUERY)", enrich["chunksError"]!.GetValue<string>());
    }

    // An embed failure outranks an fnPack failure even when both happen, because the embedding is read first.
    [Fact]
    public async Task An_embed_failure_is_reported_before_an_fnpack_failure()
    {
        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, (_, _) => throw new HttpRequestException("parse unreachable"), userId: User,
            embed: (_, _) => throw new InvalidOperationException("embed refused"));

        Assert.Equal(EnrichPrompt.StepEmbed, result["failure"]!["step"]!.GetValue<string>());
    }

    // ---- a fault in fnPack's call is a named failure, never a 500 ----

    // A timeout or a refused connection while recalling is a recall failure, not a crash, so the turn still answers.
    [Theory]
    [InlineData("connection")] // the socket could not be opened
    [InlineData("timeout")] // Data Explorer did not answer in time
    public async Task A_transport_fault_while_packing_is_a_recall_failure_not_a_crash(string fault)
    {
        Exception error = fault == "timeout"
            ? new TimeoutException("Azure Data Explorer did not answer within 150 s.")
            : new HttpRequestException("Connection refused");
        var scripted = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray(0.5))] };

        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, (query, token) =>
            query.Contains("let Again = Said", StringComparison.Ordinal) ? throw error : scripted.QueryAsync(query, token), userId: User, embed: scripted.EmbedAsync);

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal(EnrichPrompt.StepSaid, result["failure"]!["step"]!.GetValue<string>());
        Assert.Equal("Reading the prompts said twice failed: " + error.Message, result["failure"]!["message"]!.GetValue<string>());
        Assert.Equal(Prompt, result["enrichedPrompt"]!.GetValue<string>());
    }

    // A failure reports only the steps that ran, and the total is their sum, so the time shown is time spent.
    [Fact]
    public async Task A_failure_reports_only_the_steps_that_ran_and_their_summed_time()
    {
        var scripted = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray(0.5))] };

        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, (query, token) =>
            query.Contains("let Again = Said", StringComparison.Ordinal)
                ? throw new InvalidOperationException("refused")
                : scripted.QueryAsync(query, token), userId: User, embed: scripted.EmbedAsync);

        var steps = result["steps"]!.AsArray();
        Assert.DoesNotContain(EnrichPrompt.StepSaid, steps.Select(step => step!["name"]!.GetValue<string>()));
        Assert.Equal(steps.Sum(step => step!["ms"]!.GetValue<long>()), result["totalMs"]!.GetValue<long>());
    }

    // ---- support ----

    // Info step lines are not written to Logs, so the table holds what needs reading.
    [Fact]
    public void Info_step_lines_are_not_written_to_logs()
    {
        Assert.Empty(EnrichPrompt.WrittenOnly([new JsonObject { ["level"] = "INFO" }]));
        Assert.Single(EnrichPrompt.WrittenOnly([new JsonObject { ["level"] = "ERROR" }]));
    }

    // Each log line is one record with the turn, channel and source, so Logs can be filtered by turn.
    [Fact]
    public void Log_records_carry_one_row_per_line()
    {
        using var source = maas.Diagnostics.AppLog.From("WORKSTATION");
        var rows = EnrichPrompt.BuildLogRecords(
            [new JsonObject { ["level"] = "ERROR", ["message"] = "one\ntwo", ["durationMs"] = 12 }, new JsonObject { ["message"] = "three" }],
            "windows", "turn-1", new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero), ["id-1", "id-2"]);

        Assert.Equal(
            [("id-1", "enrich", "ERROR", "one\ntwo", 12L, "windows", "turn-1", "WORKSTATION"), ("id-2", "enrich", "INFO", "three", 0L, "windows", "turn-1", "WORKSTATION")],
            rows.Select(row => (row.LogId, row.Type, row.Level, row.Message, row.DurationMs, row.Channel, row.TranscriptId, row.Source)));
        Assert.All(rows, row => Assert.Equal(new DateTimeOffset(2026, 10, 2, 12, 0, 0, TimeSpan.Zero), row.Timestamp));
    }

    // The client reads steps by these names, so the function and EnrichClient must spell them alike.
    [Fact]
    public void The_step_names_are_the_ones_the_client_reads()
        => Assert.Equal(
            [EnrichSteps.EmbedPrompt, EnrichSteps.RecallTurns, EnrichSteps.PackPrompt, EnrichSteps.ParsePrompt, EnrichSteps.EmbedWords,
             EnrichSteps.ReadTurns, EnrichSteps.ReadSettings, EnrichSteps.ReadInstructions, EnrichSteps.MatchNodes, EnrichSteps.QueryChunks, EnrichSteps.NameThings],
            EnrichPrompt.Steps.ToArray());

    // ---- the entry point: Data Explorer, the findings, the logs outcome ----

    // Analyze's findings are read when sent as a JSON string.
    [Theory]
    [InlineData("""[{"question":"when, said","finding":"2026-10-12 14:00","score":1,"rank":1}]""", 1)] // a JSON string, as EnrichClient sends it
    [InlineData("""[{"question":"when, said","finding":"x"},"not a row",3]""", 1)] // only object rows are kept
    [InlineData("""   """, 0)] // a blank string
    [InlineData("""not json""", 0)] // an unparseable string
    [InlineData("""{"question":"when, said"}""", 0)] // JSON that is not a list
    public void The_findings_are_read_from_a_json_string(string text, int count)
        => Assert.Equal(count, EnrichEntryPoints.ReadFindings(JsonValue.Create(text)).Count);

    // Analyze's findings are read when sent as a list, and an entry that is not an object is skipped.
    [Fact]
    public void The_findings_are_read_from_a_list()
        => Assert.Single(EnrichEntryPoints.ReadFindings(new JsonArray(new JsonObject { ["question"] = "when, said" }, "skipped")));

    // Recall for no one asks for nobody's turns, never everyone's.
    [Theory]
    [InlineData("", "dynamic([])", "no user")]
    [InlineData("  ", "dynamic([])", "a blank user")]
    [InlineData("4c2b6e1a", "dynamic([\"4c2b6e1a\"])", "one user")]
    public void Recall_asks_only_for_the_user_named(string userId, string users, string equivalenceClass)
        => Assert.True(maas.Data.RecallQueries.SaidAgain(userId, "current").Contains($"let userIds = {users};", StringComparison.Ordinal), equivalenceClass);

    // The memories come first and the prompt last, as long-context practice puts the question after its material, and the last memory ends at its
    // blank line, so the prompt is not read into it.
    [Fact]
    public void Memories_are_packed_best_score_first()
    {
        var older = new maas.Data.RecalledChunk("t1", new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero), "Alex's favorite band is Queen.", 0.62, maas.Data.ChunkKinds.Preference);
        var newer = new maas.Data.RecalledChunk("t2", new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero), "Alex's favorite band is the Beatles.", 0.58, maas.Data.ChunkKinds.Preference);

        string packed = EnrichPrompt.PackPrompt("what is my favorite band?", chunks: [newer, older]);

        Assert.Equal(maas.Data.PackedMemories.Header + "\n\n" + "#1, Preference (202611010900): Alex's favorite band is Queen.\n\n"
            + "#2, Preference (202612060900): Alex's favorite band is the Beatles.\n\n"
            + "what is my favorite band?", packed);
        Assert.All(maas.Data.PackedMemories.Read(packed), memory => Assert.True(memory.IsChunk));
        Assert.Equal("what is my favorite band?", maas.Data.PackedMemories.Lead(packed));
        Assert.False(maas.Data.PackedMemories.Holds(EnrichPrompt.PackPrompt("what is my favorite band?")));
    }

    // The report shows the Packed Prompt word for word between banners, then, not sent, each memory's place, score and what packed it, so nothing a
    // reader is shown about the prompt is mistaken for what the model paid for.
    [Fact]
    public void The_report_shows_the_packed_prompt_verbatim_then_why_each_memory_was_packed()
    {
        var chunk = new maas.Data.RecalledChunk("t1", new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero), "Moose is a bloodhound.", 0.9, maas.Data.ChunkKinds.Fact)
            { Reason = "Word Score 0.9000 by dogs 1", WordScore = 0.9, PromptScore = 0.4 };
        var turn = new JsonObject { ["turnId"] = "t2", ["dateTime"] = "2026-10-10T18:00:00Z", ["prompt"] = "My dog Max", ["response"] = "Noted", ["packScore"] = "0.7000",
            ["packReason"] = "prompt 0.7000", ["packWordScore"] = 0.3, ["packPromptScore"] = 0.7 };
        // A transcript is packed no more, but the prompts kept from when one was are still read.
        string packed = maas.Data.PackedMemories.Header + "\n\n#1, Statement (202612060900): Moose is a bloodhound.\n\n#2, Transcript (202610101800): you: My dog Max\neve: Noted\n\nhow many dogs";
        var recall = new JsonObject
        {
            ["packedTurnCap"] = 5,
            ["similarityThreshold"] = 0.5,
            ["packedTurns"] = new JsonArray(turn.DeepClone()),
            ["packedChunks"] = new JsonArray(maas.Data.ChunkRecall.ToJson(chunk)),
            ["notPacked"] = new JsonArray(new JsonObject { ["kind"] = "transcript", ["said"] = "2026-10-09T08:00:00Z", ["text"] = "My cat", ["score"] = 0.45,
                ["wordScore"] = 0.45, ["promptScore"] = 0.2, ["why"] = "under the 0.5 bar" }),
        };

        Assert.Equal(
            $"===== Packed Prompt: sent to the model, {packed.Length:N0} characters =====\n" + packed + "\n\n===== Not sent to the model =====\n"
            + string.Join("\n", maas.Data.PackedPromptReport.HowPicked(5, 0.5, byWords: true)) + "\n"
            + "\nMemory 1, a saved statement: score 0.9000, from its words\n  Its words: 0.9000, closest words dogs 1\n  Its meaning: 0.4000\n"
            + "\nMemory 2, a past conversation: score 0.7000, from its meaning\n  Its words: 0.3000\n  Its meaning: 0.7000\n"
            + "\nNot packed, the next 1:\n  0.4500, a past conversation from 2026-10-09 08:00 UTC: \"My cat\"; words 0.4500, meaning 0.2000; under the 0.5 bar",
            maas.Data.PackedPromptReport.Of(packed, recall.ToJsonString()).Text());
    }
    // The chunk pile reads only the person's own memories, never this turn's, scores every tier by cosine and nothing else, and measures them all before any goes.
    [Theory]
    [InlineData(1)] // one thing said
    [InlineData(3)] // several, the second with no vector
    public void The_chunk_pile_scores_every_tier_by_cosine_alone(int promptChunks)
    {
        var vectors = Enumerable.Range(0, promptChunks).Select(index => index == 1 ? Array.Empty<double>() : (IReadOnlyList<double>)new[] { 0.1, -0.2 }).ToList();

        string query = maas.Data.ChunkRecall.Pile(vectors, "ash", "current");

        Assert.StartsWith("let PromptVector1 = dynamic([0.1,-0.2]);", query, StringComparison.Ordinal);
        Assert.Contains("| where UserId == \"ash\" and Author in (\"UserSummary\", \"EveSummary\") and TranscriptId != \"current\"", query, StringComparison.Ordinal);
        // Bronze by its own vector, Gold and Silver by the one kept for their words, and no other score anywhere.
        Assert.Equal(2, query.Split("P1 = round(coalesce(series_cosine_similarity(Embedding, PromptVector1), 0.0), 4)").Length - 1);
        Assert.Equal(2 * vectors.Count(vector => vector.Count > 0), query.Split("series_cosine_similarity(").Length - 1);
        Assert.Contains($"Entity = {maas.Data.MemoryVectors.Text("Chunk")}", query, StringComparison.Ordinal);
        // Every vector is dropped before the tiers are joined; carried on, they once ran the cluster out of memory.
        Assert.DoesNotContain("Embedding", query[query.IndexOf("| project-away Embedding);", StringComparison.Ordinal)..].Replace("| project-away Embedding);", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(query.IndexOf("let Spread = Memories", StringComparison.Ordinal) < query.IndexOf("| top ", StringComparison.Ordinal));
        // A chunk Re-Chunk found its turn does not bear out is never recalled, whether or not the Silver that mends it is.
        Assert.Contains($"let Misread = {maas.Data.ChunkRechunking.MisreadRows("ash")} | project Key, ChunkText;", query, StringComparison.Ordinal);
        Assert.Contains("| join kind=leftanti Misread on Key, ChunkText", query, StringComparison.Ordinal);
        Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(query));
        Assert.DoesNotContain("\n\n", query, StringComparison.Ordinal);
    }

    private static maas.Data.NodeRecall.Asked Asked(double bar, params string[] words)
        => maas.Data.NodeRecall.Asked.Of(words.Select(word => new maas.Data.PromptWord(word, "noun", word.Length == 0 ? null : new JsonArray(0.1, -0.2), string.Empty)), bar);

    // The nodes those words matched: each named with a Silver and a Bronze node of its own word, which comes close to that word alone.
    private static maas.Data.NodeRecall.Matches Matched(maas.Data.NodeRecall.Asked asked)
        => new(asked, asked.Words.SelectMany((word, at) => new[] { 1, 2 }.Select(tier => new JsonObject { [maas.Data.NodeRecall.PathColumn] = new JsonArray(
            [JsonValue.Create("node"), JsonValue.Create(word.Word), JsonValue.Create(tier), JsonValue.Create(tier == 2 ? 3 : 0), new JsonArray(tier == 2 ? [] : [JsonValue.Create("|" + word.Word + "s")]), .. asked.Words.Select((_, other) => (JsonNode?)JsonValue.Create(other == at ? 1.0 : 0.1))]) })).ToList());

    // Through nodes, only what stands on a chunk of a matched node is scored, the mean and deviation with it, and no rule the page does not draw takes part.
    [Fact]
    public void Through_nodes_only_what_they_lead_to_is_scored()
    {
        var asked = Asked(0.7, "dogs", "lake", "dogs");
        string nodes = maas.Data.NodeRecall.MatchedQuery(asked, "ash"), query = maas.Data.ChunkRecall.Pile([[0.1, -0.2]], "ash", "current", maas.Data.NodeRecall.PageRules, Matched(asked));

        Assert.Contains("by Words = Home, NodeTier | where (W1 >= 0.7 or W2 >= 0.7)\n", nodes, StringComparison.Ordinal);
        Assert.DoesNotContain("WordVector3", nodes, StringComparison.Ordinal);
        // A Bronze node with a better one made from it that matched too is left to it, where the nodes are matched and where they lead; so is a Bronze memory.
        Assert.Contains("| sort by Key asc, NodeTier asc | where not(NodeTier == 2 and Key == prev(Key))", nodes, StringComparison.Ordinal);
        Assert.Contains("| summarize Takes = countif(Taken) by Words, NodeTier, TranscriptId, Theirs, Key | where Takes == 0 and strcat(NodeTier, \"|\", Words) in (\"1|dogs\", \"2|dogs\", \"1|lake\", \"2|lake\")", query, StringComparison.Ordinal);
        // A saying silver called no thing leads to no memory.
        Assert.Contains($"| where NodeTier == 2 {maas.Data.NodeJudging.LeaveOutSaid("Words")})", query, StringComparison.Ordinal);
        Assert.Contains("| extend Best = row_rank_dense(Tier, Key != prev(Key)) | where Tier < 2 or Best == 1", query, StringComparison.Ordinal);
        Assert.Equal([("dogs", "Silver", 0, "dogss"), ("dogs", "Bronze", 3, ""), ("lake", "Silver", 0, "lakes"), ("lake", "Bronze", 3, "")], Matched(asked).Nodes.Select(node => (node.Node, node.Tier, node.Said, string.Join(",", node.Behind))));
        // The memories' read is given the nodes by name and no word's vector, and scores no Gold or Silver but those led to.
        Assert.Contains("where NodeId in (\"dogs\", \"lake\")", query, StringComparison.Ordinal);
        Assert.DoesNotContain("WordVector", query, StringComparison.Ordinal);
        Assert.DoesNotContain("let Memories", query, StringComparison.Ordinal);
        Assert.Contains($"where Entity in (({maas.Data.NodeRecall.Led} | where Tier < 2 | distinct Entity))", query, StringComparison.Ordinal);
        Assert.True(query.IndexOf($"let {maas.Data.NodeRecall.Led} =", StringComparison.Ordinal) < query.IndexOf("let Close =", StringComparison.Ordinal));
        // No chunk is read but those of the turns the matched nodes lead to, so what a prompt waits doesn't grow with everything ever said.
        Assert.True(query.IndexOf($"let {maas.Data.NodeRecall.LedNodes} =", StringComparison.Ordinal) < query.IndexOf("let Mine =", StringComparison.Ordinal));
        Assert.Contains($"and TranscriptId != \"current\" and TranscriptId in (({maas.Data.NodeRecall.LedNodes} | distinct TranscriptId))", query, StringComparison.Ordinal);
        Assert.DoesNotContain(maas.Data.NodeRecall.LedNodes, maas.Data.ChunkRecall.Pile([[0.1, -0.2]], "ash", "current"), StringComparison.Ordinal);
        Assert.DoesNotContain("let Spread", query, StringComparison.Ordinal);
        Assert.DoesNotContain("NotKnown", query, StringComparison.Ordinal);
        Assert.DoesNotContain("Misread", query, StringComparison.Ordinal);
        Assert.Contains("| where Kind !in (\"figurative\", \"joke\"))", query, StringComparison.Ordinal);
        Assert.All(new[] { nodes, query, maas.Data.NodeRecall.NearestQuery(Asked(0.7, "dogs", "lake"), "ash") }, each => { Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(each)); Assert.DoesNotContain("\n\n", each, StringComparison.Ordinal); });
    }

    // Data Explorer works a name out again wherever it is used, so what the search waits for grows with the operators it unfolds to. At 9,775 a copy of eve holding one
    // memory took 7.5 seconds, about a millisecond each; this holds the search, whole or in parts, under what it was before it went through nodes four times over.
    [Theory]
    [InlineData(1)] // one question
    [InlineData(2)] // two in one message, each scored apart
    public void The_search_through_nodes_stays_short_once_its_names_are_unfolded(int parts)
    {
        var asked = Asked(0.7, "dogs", "lake");
        string query = maas.Data.ChunkRecall.Pile(Enumerable.Repeat<IReadOnlyList<double>>([0.1, -0.2], parts).ToList(), "ash", "current", maas.Data.NodeRecall.PageRules, Matched(parts == 1 ? asked : asked.Split(["How are my dogs?", "Is the lake cold?"])));

        // Both were three times this while each part of the answer named the memories, or the matched nodes, again.
        Assert.InRange(Unfolded(query), 1, 450);
        Assert.InRange(Unfolded(maas.Data.NodeRecall.MatchedQuery(asked, "ash")), 1, 90);
    }

    // With the prompt's names read, both reads go by them, a node no memory names is looked for by its own words, and the search is still short once unfolded. Off, neither read knows of them.
    [Fact]
    public void The_search_goes_by_the_prompts_names_once_they_are_read()
    {
        var off = Asked(0.7, "hand pictures", "lake");
        var on = off with { Rows = new maas.Data.BronzeRows(true, "ash", "Alex Lee") };
        string Search(maas.Data.NodeRecall.Asked asked) => maas.Data.ChunkRecall.Pile([[0.1, -0.2]], "ash", "current", maas.Data.NodeRecall.PageRules, Matched(asked));

        Assert.All([maas.Data.NodeRecall.MatchedQuery(off, "ash"), Search(off)], query => { Assert.DoesNotContain("BronzeNodes", query.Replace("BronzeNodeIds", "", StringComparison.Ordinal), StringComparison.Ordinal); Assert.DoesNotContain("OwnWords", query, StringComparison.Ordinal); });
        Assert.All([maas.Data.NodeRecall.MatchedQuery(on, "ash"), Search(on)], query => { Assert.Contains("(BronzeNodes | where UserId == \"ash\"", query, StringComparison.Ordinal); Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(query)); });
        Assert.Contains("\"hand pictures\", 0, \"hand\", \"hand pictures\", 0, \"hands\"", Search(on), StringComparison.Ordinal);
        Assert.Contains("\"hand pictures\", 1, \"picture\"", Search(on), StringComparison.Ordinal);
        Assert.InRange(Unfolded(Search(on)), 1, 600);
        Assert.InRange(Unfolded(maas.Data.NodeRecall.MatchedQuery(on, "ash")), 1, 120);
    }

    private static int Unfolded(string query)
    {
        var sizes = new Dictionary<string, int>(StringComparer.Ordinal);
        int size = 0;
        foreach (string part in query.Split(";\n"))
        {
            var named = System.Text.RegularExpressions.Regex.Match(part, @"^let (\w+) =\s*");
            string body = System.Text.RegularExpressions.Regex.Replace(part[named.Length..], "\"[^\"]*\"|'[^']*'", string.Empty);
            size = 1 + body.Count(letter => letter == '|') + System.Text.RegularExpressions.Regex.Matches(body, @"\w+").Sum(word => sizes.GetValueOrDefault(word.Value));
            if (named.Success)
                sizes[named.Groups[1].Value] = size;
        }
        return size;
    }

    // The search is timed part by part by cutting it off after each thing it keeps: every cut is a whole query that ends by reading that part, in the order written.
    [Fact]
    public void The_search_is_cut_after_each_part_it_keeps()
    {
        string query = maas.Data.ChunkRecall.Pile([[0.1, -0.2]], "ash", "current", maas.Data.NodeRecall.PageRules, Matched(Asked(0.7, "dogs", "lake")));
        var steps = maas.Data.NodeRecall.Steps(query);

        Assert.Equal(query.Split("= materialize(").Length - 1, steps.Count);
        Assert.Equal([maas.Data.NodeRecall.LedNodes, "CurrentSilver", "CurrentGold", "Mine", "Latest", "Leads", maas.Data.NodeRecall.Led], steps.Select(step => step.Step));
        Assert.All(steps, step =>
        {
            string upTo = step.Query[..step.Query.LastIndexOf('\n')];
            Assert.StartsWith(upTo, query, StringComparison.Ordinal);
            Assert.EndsWith($";\n{step.Step} | consume decodeblocks=true", step.Query, StringComparison.Ordinal);
        });
    }

    // A prompt split in two is one read: each child is scored against what its own words led to alone, so its mean and deviation are its own, and a word no child says goes to both.
    [Fact]
    public void Each_child_is_scored_against_what_its_own_words_lead_to()
    {
        var asked = Asked(0.7, "dogs", "lake", "oslo").Split(["How are my dogs?", "Is the lake cold?"]);
        Assert.Equal([[0, 2], [1, 2]], asked.Children.Select(child => child.ToArray()));
        Assert.Empty(Asked(0.7, "dogs").Split(["How are my dogs?"]).Children);

        string query = maas.Data.ChunkRecall.Pile([[0.1, -0.2], [0.3, 0.1]], "ash", "current", maas.Data.NodeRecall.PageRules, Matched(asked));

        Assert.Contains("datatable(Words: string, NodeTier: int, C1: long, C2: long)[\"dogs\", 1, 1, 0, \"dogs\", 2, 1, 0, \"lake\", 1, 0, 1, \"lake\", 2, 0, 1, \"oslo\", 1, 1, 1, \"oslo\", 2, 1, 1]", query, StringComparison.Ordinal);
        Assert.EndsWith("P2 = iff(Tier == 2, P2, NearP2), C1, C2", query, StringComparison.Ordinal);
        Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(query));
        Assert.DoesNotContain("\n\n", query, StringComparison.Ordinal);
    }

    // A memory as the read through nodes gives it, on so many turns and led to for both of a prompt's children.
    private static JsonObject PulledRow(int tier, string chunk, int turns, double[] scores, string[] nodes, int silvers = 0, params int[] ledFor)
    {
        var row = new JsonObject { ["MemoryId"] = 9, ["Tier"] = tier, ["Chunk"] = chunk, ["Kind"] = "fact", ["Created"] = "2026-12-01T00:00:00Z", ["Position"] = tier == 2 ? 1 : 0, ["Silvers"] = tier == 0 ? silvers : null,
            ["Evidence"] = new JsonArray(Enumerable.Range(1, turns).Select(turn => (JsonNode?)JsonValue.Create($"t{turn}|UserSummary|1")).ToArray()), ["TurnIds"] = new JsonArray(Enumerable.Range(1, turns).Select(turn => (JsonNode?)JsonValue.Create($"t{turn}")).ToArray()),
            ["Nodes"] = new JsonArray(nodes.Select(node => (JsonNode?)JsonValue.Create(node)).ToArray()) };
        foreach (var (score, at) in scores.Select((score, at) => (score, at)))
            (row[$"P{at + 1}"], row[$"C{at + 1}"]) = (score, ledFor.Length == 0 ? 1 : ledFor[at]);
        return row;
    }

    // The memories are spread, cut, numbered and hung on their nodes from one read of them: a child's spread is of the memories its own words led to, while a
    // node shows each memory by its best score for any child.
    [Fact]
    public void The_memories_led_to_are_spread_numbered_and_hung_on_their_nodes()
    {
        var matches = Matched(Asked(0.7, "dogs", "lake").Split(["How are my dogs?", "Is the lake cold?"]));
        JsonObject[] rows = [PulledRow(2, " Rex swam. ", 1, [0.4, 0.8], ["2|dogs", "2|lake"]), PulledRow(1, "Rex is six.", 3, [0.6, 0.9], ["1|dogs"], 0, 1, 0), PulledRow(0, "Rex is a husky.", 2, [0.2, 0.1], ["1|dogs"], 2, 1, 0)];

        var (chunks, spreads, path) = maas.Data.NodeRecall.ReadPulled(matches, rows, 2, closestAlone: true);

        // The most said first, each numbered within its tier, a Bronze one by its own place in its turn.
        Assert.Equal([("Rex is six.", "t3", 5001, "0.6,0", 3), ("Rex is a husky.", "t2", 2002, "0.2,0", 2), ("Rex swam.", "t1", 1, "0.4,0.8", 0)],
            chunks.Select(chunk => (chunk.Chunk, chunk.TurnId, chunk.Position, string.Join(",", chunk.PromptSimilarities), chunk.TurnIds.Count)));
        Assert.Equal([(3, 0.4, 0.1633), (1, 0.8, 0)], spreads.Select(spread => (spread.Count, Math.Round(spread.Mean, 4), Math.Round(spread.Deviation, 4))));
        Assert.Equal(["dogs Silver 2: 1|9 0.9, 0|9 0.2", "dogs Bronze 1: t1|UserSummary|1 0.8", "lake Bronze 1: t1|UserSummary|1 0.8"],
            path.Pulled.Select(pull => $"{pull.Node} {pull.Tier} {pull.Count}: {string.Join(", ", pull.Chunks.Select(chunk => $"{chunk.Key} {chunk.Score}"))}"));
        Assert.Equal([new(0, 3), new(2, 2)], path.Pulled[0].Chunks.Select(chunk => chunk.InPlaceOf));
        Assert.Empty(maas.Data.NodeRecall.ReadPulled(matches, [], 2, closestAlone: true).Spreads);
    }

    // A Gold node keeps its Silver behind it with the Bronze of each, and is matched in their place; a memory it led to is not hung on that Silver's word as well, but one only an unheld Silver of the word led to is.
    [Fact]
    public void A_gold_node_stands_for_its_silver()
    {
        JsonObject Node(string word, int tier, int said, params string[] behind) => new() { [maas.Data.NodeRecall.PathColumn] = new JsonArray("node", word, tier, said, new JsonArray(behind.Select(pair => (JsonNode?)JsonValue.Create(pair)).ToArray()), 1.0) };
        var matches = new maas.Data.NodeRecall.Matches(Asked(0.7, "tab"), [Node("tab", 0, 0, "|tab", "|tabs", "tab|tab", "tab|tabs"), Node("tab", 1, 0, "|tab")]);

        var other = PulledRow(1, "A tab was paid.", 1, [0.6], ["1|tab"]);
        other["MemoryId"] = 8;

        var path = maas.Data.NodeRecall.ReadPulled(matches, [PulledRow(1, "The tab is blue.", 1, [0.9], ["0|tab", "1|tab"]), other], 1, closestAlone: true).Path;
        var read = maas.Data.RecallPath.Read("• recall path: " + path.Line(), packed: true).Path!;

        Assert.Equal(["tab Gold, tab: tab tabs / tab tabs", "tab Silver, : / tab"], read.Words[0].Nodes.Select(node => $"{node.Node} {node.Tier}, {string.Join("; ", node.Silver!.Select(silver => $"{silver.Word}: {string.Join(" ", silver.Behind)}"))}{(node.Silver!.Count == 0 ? ":" : string.Empty)} / {string.Join(" ", node.Behind!)}"));
        Assert.Equal(["tab Gold: The tab is blue.", "tab Silver: A tab was paid."], read.Pulled.Select(pull => $"{pull.Node} {pull.Tier}: {string.Join(" ", pull.Chunks.Select(chunk => chunk.Words))}"));
    }

    // The try gives each road's own answer for one prompt, and says so when the prompt names nothing a node could be matched by.
    [Theory]
    [InlineData("How are my dogs?", "dogs", "")]
    [InlineData("How are you?", "", maas.Data.NodeRecall.NamesNothing)]
    public async Task Both_roads_are_shown_for_one_prompt(string prompt, string noun, string why)
    {
        var asked = new List<string>();
        JsonObject Row(string chunk, double score, int count) => new() { ["TurnId"] = "t1", ["Position"] = 1, ["Chunk"] = chunk, ["Kind"] = "fact", ["PromptSimilarities"] = new JsonArray(score), ["Evidence"] = new JsonArray("t1|UserSummary|1"), ["Spreads"] = new JsonArray(new JsonArray(count, 0.1, 0.1)) };
        Task<IReadOnlyList<JsonObject>> Kusto(string query, CancellationToken token)
        {
            lock (asked)
                asked.Add(query);
            IReadOnlyList<JsonObject> rows = query.Contains("let AllNodes", StringComparison.Ordinal)
                ? [new() { ["Word"] = 1, ["Node"] = "rex", ["Tier"] = 1, ["Score"] = 0.8 }, new() { ["Word"] = 1, ["Node"] = "", ["Tier"] = -1, ["Counts"] = "[9,5,2,1,0]" }]
                : query.Contains("let Near", StringComparison.Ordinal) ? [new() { [maas.Data.NodeRecall.PathColumn] = new JsonArray("node", "dog", 1, 0, new JsonArray("dogs"), 0.91) }]
                : query.Contains($"let {maas.Data.NodeRecall.Led} =", StringComparison.Ordinal) ? [PulledRow(2, "Rex is a husky.", 1, [0.7], ["2|dog"])]
                : query.Contains("let Spread", StringComparison.Ordinal) ? [Row("Alex asked how the dogs are.", 0.9, 40)]
                : noun.Length > 0 && query == maas.Data.RecallQueries.ParseNouns(prompt) ? [new() { ["Noun"] = noun }] : [];
            return Task.FromResult(rows);
        }

        var answer = await EnrichPrompt.TryRecallAsync(prompt, "ash", 0.75, Kusto, (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding([0.1, -0.2], string.Empty)).ToList()), CancellationToken.None);

        Assert.Equal("Alex asked how the dogs are.", answer["today"]!["packed"]![0]!["chunk"]!.GetValue<string>());
        Assert.Equal(why, answer["throughNodes"]!["why"]!.GetValue<string>());
        Assert.Equal(noun.Length > 0 ? "Rex is a husky." : null, answer["throughNodes"]!["packed"]!.AsArray().FirstOrDefault()?["chunk"]?.GetValue<string>());
        if (noun.Length > 0)
            Assert.Equal("""{"word":"dogs","nearest":[{"node":"rex","tier":"Silver","score":0.8}],"nodesAt":{"0.5":9,"0.6":5,"0.7":2,"0.8":1,"0.9":0}}""", answer["words"]![0]!.ToJsonString());
        Assert.Contains(asked, query => query.Contains("W1 >= 0.75", StringComparison.Ordinal) == (noun.Length > 0));
        Assert.Null(answer[maas.Data.NodeRecall.TimedField]);
        Assert.DoesNotContain(asked, query => query.Contains("| consume", StringComparison.Ordinal));
        // Timed only when it is asked for, the whole search last.
        var timed = await EnrichPrompt.TryRecallAsync(prompt, "ash", 0.75, Kusto, (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding([0.1, -0.2], string.Empty)).ToList()), CancellationToken.None, timed: true);
        Assert.Equal(noun.Length > 0 ? "Whole" : null, (timed[maas.Data.NodeRecall.TimedField] as JsonArray)?.Last()?["step"]?.GetValue<string>());
    }

    // A try is packed by the steps a prompt is and drawn as a turn is, with nothing sent to be kept and nothing said to have been answered.
    [Fact]
    public async Task A_try_comes_back_as_a_turn()
    {
        const string prompt = "How are my dogs?";
        Task<IReadOnlyList<JsonObject>> Kusto(string query, CancellationToken token)
        {
            IReadOnlyList<JsonObject> rows = query.Contains("print Bar", StringComparison.Ordinal) ? [new() { ["Bar"] = 0.5, ["Cap"] = 3, ["ThroughNodes"] = 1, ["NodeScore"] = 0.75 }]
                : query.Contains("let Near", StringComparison.Ordinal) ? [new() { [maas.Data.NodeRecall.PathColumn] = new JsonArray("node", "dog", 1, 0, new JsonArray("dogs"), 0.91) }]
                : query == maas.Data.RecallQueries.ParseNouns(prompt) ? [new() { ["Noun"] = "dogs" }] : [];
            return Task.FromResult(rows);
        }

        var answer = await EnrichEntryPoints.TryTurnAsync(prompt, "ash", string.Empty, Kusto, (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding([0.1, -0.2], string.Empty)).ToList()), DateTimeOffset.UnixEpoch, CancellationToken.None);

        var turn = answer["turn"]!;
        Assert.Equal(prompt, turn["prompt"]!["text"]!.GetValue<string>());
        Assert.Equal(["dogs"], turn["prompt"]!["entities"]!.AsArray().Select(entity => entity!["entity"]!.GetValue<string>()));
        Assert.Equal("dog", turn["path"]!["matched"]![0]!["nodes"]![0]!["node"]!.GetValue<string>());
        Assert.True(turn["packed"]!["has"]!.GetValue<bool>());
        Assert.Equal(string.Empty, turn["response"]!["text"]!.GetValue<string>());
    }

    // Off, recall scores every memory and keeps no path. On, only what the matched nodes lead to is read, by the page's rules, and the path that led there is kept;
    // a prompt that names nothing packs no memory and asks for none.
    [Theory]
    [InlineData(0, "How are my dogs? They ate the couch again today.", "dogs", "Alex asked how the dogs are.", false)]
    [InlineData(1, "How are my dogs? They ate the couch again today.", "dogs", "Rex is a husky.", true)]
    [InlineData(1, "How are you?", "", null, true)]
    [InlineData(1, "Is there fog?", "fog", null, true)] // named, and close to no node, so no memory is read for
    public async Task The_switch_sends_recall_through_nodes_and_keeps_its_path(int on, string prompt, string noun, string? packed, bool kept)
    {
        var piles = new ConcurrentQueue<string>();
        Task<IReadOnlyList<JsonObject>> Kusto(string query, CancellationToken token)
        {
            JsonObject Row(string chunk) => new() { ["TurnId"] = "t1", ["Position"] = 1, ["Chunk"] = chunk, ["Kind"] = "fact", ["PromptSimilarities"] = new JsonArray(0.7), ["Evidence"] = new JsonArray("t1|UserSummary|1"), ["Spreads"] = new JsonArray(new JsonArray(40, 0.1, 0.1)) };
            bool nodes = query.Contains("let Near", StringComparison.Ordinal), through = query.Contains($"let {maas.Data.NodeRecall.Led} =", StringComparison.Ordinal), pile = through || query.Contains("let Spread", StringComparison.Ordinal);
            if (pile)
                piles.Enqueue(query);
            IReadOnlyList<JsonObject> rows = query.Contains("print Bar", StringComparison.Ordinal) ? [new() { ["Bar"] = 0.5, ["Cap"] = 3, ["ThroughNodes"] = on, ["NodeScore"] = 0.75 }]
                : nodes ? noun == "fog" ? [] : [new() { [maas.Data.NodeRecall.PathColumn] = new JsonArray("node", "dog", 1, 0, new JsonArray("dogs"), 0.91) }]
                : through ? [PulledRow(0, "Rex is a husky who is six.", 5, [0.1, 0.3], ["1|dog"], silvers: 2), PulledRow(2, "Rex is a husky.", 1, [0.7, 0.2], ["1|dog"]), .. Enumerable.Repeat(0, 20).Select(_ => PulledRow(2, "Alex waved.", 1, [0.1, 0.1], []))]
                : pile ? [Row("Alex asked how the dogs are.")]
                : noun.Length > 0 && query == maas.Data.RecallQueries.ParseNouns(prompt) ? [new() { ["Noun"] = noun }] : [];
            return Task.FromResult(rows);
        }

        var result = await EnrichPrompt.EnrichResultAsync(prompt, null, Kusto, userId: "ash", embed: (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding([0.1, -0.2], string.Empty)).ToList()));

        Assert.True(result["ok"]!.GetValue<bool>(), result.ToJsonString());
        Assert.Equal(packed, result["packedChunks"]!.AsArray().FirstOrDefault()?["chunk"]?.GetValue<string>());
        Assert.Equal(packed is null ? 0 : 1, piles.Count);
        Assert.All(piles, pile => Assert.Equal(on == 1, pile.Contains("where NodeId in (\"dog\")", StringComparison.Ordinal) && pile.EndsWith(", C1, C2", StringComparison.Ordinal)));
        string? line = result["steps"]!.AsArray().Select(step => step?[maas.Data.RecallPath.Key]?.ToString()).FirstOrDefault(text => text is not null);
        Assert.Equal(kept, line is not null);
        // The nodes' read has a time of its own, and is none where recall reads none.
        Assert.Equal(on == 1 && noun.Length > 0, result["steps"]!.AsArray().Single(step => step!["name"]!.GetValue<string>() == EnrichPrompt.StepMatchNodes)!["ms"] is not null);
        if (line is null)
            return;
        var (path, state) = maas.Data.RecallPath.Read($"• {maas.Data.RecallPath.Label}: {line}", packed: true);
        Assert.Equal((string.Empty, noun.Length > 0 && noun != "fog" ? 0.75 : path!.NodeLine), (state, path!.NodeLine));
        Assert.Equal(noun == "fog" ? ["fog>"] : noun.Length > 0 ? ["dogs>dog Silver 0.91"] : [], path!.Words.Select(word => $"{word.Word}>{string.Join(",", word.Nodes.Select(node => $"{node.Node} {node.Tier} {node.Score}"))}"));
        // Only a memory made from others stands for any; a Bronze chunk is its own.
        Assert.Equal(packed is not null ? [new(0, 0), new(2, 5)] : [], path.Pulled.SelectMany(pull => pull.Chunks).Select(chunk => chunk.InPlaceOf));
        Assert.Equal(packed is not null ? ["dog 2 Rex is a husky."] : [], path.Pulled.Select(pull => $"{pull.Node} {pull.Count} {pull.Chunks[0].Words}"));
    }

    // What the Tin Node prompt names is looked for in place of the dictionaries' words, a place still known as one. Theirs stand, and the turn says why, when it fails, is late at any step or too much was said, and nobody is told where it is off.
    [Theory]
    [InlineData("War Room\nTexas\ntexas", "", "", "texas, war room", "texas", null, "names of its own")]
    [InlineData("NONE", "", "", "", "", null, "nothing named, which is an answer")]
    [InlineData("", "overloaded", "", "room, texas, war", "texas", "overloaded", "a call that failed")]
    [InlineData("Texas", "", "asking", "room, texas, war", "texas", "it took longer than 0.05 s", "one that is late")]
    [InlineData("Texas", "", "reading", "room, texas, war", "texas", "reading the prompt took longer than 0.05 s", "a read of the prompt that never ends")]
    [InlineData("Texas", "", "", "room, texas, war", "texas", "20,025 characters were said, and it is asked about 20,000 at most", "a message too long to ask about")]
    [InlineData(null, "", "", "room, texas, war", "texas", null, "no prompt in use")]
    public async Task The_things_named_take_the_dictionaries_words_place(string? reply, string error, string late, string terms, string places, string? why, string equivalenceClass)
    {
        string prompt = "Is the war room in Texas?" + (equivalenceClass.StartsWith("a message too long", StringComparison.Ordinal) ? new string('!', maas.Data.PromptTrial.MostCharacters) : string.Empty);
        Task<IReadOnlyList<JsonObject>> Kusto(string query, CancellationToken token) => Task.FromResult<IReadOnlyList<JsonObject>>(
            query.Contains("print Bar", StringComparison.Ordinal) ? [new() { ["Bar"] = 0.5, ["Cap"] = 3, ["ThroughNodes"] = 1, ["NodeScore"] = 0.75 }]
            : query == maas.Data.RecallQueries.ParseNouns(prompt) ? [new() { ["Noun"] = "war" }, new() { ["Noun"] = "room" }]
            : query == maas.Data.RecallQueries.ParseLocations(prompt) ? [new() { ["Name"] = "texas", ["Location"] = "texas, united states" }] : []);
        var (neverRead, neverAnswered) = (new TaskCompletionSource<IReadOnlyList<maas.Data.ModelPrompt>>(), new TaskCompletionSource<(string, string)>());
        var names = new NameThings(_ => late == "reading" ? neverRead.Task : Task.FromResult<IReadOnlyList<maas.Data.ModelPrompt>>(reply is null ? [] : [maas.Data.ThingPrompts.TinNode]),
            (_, _, _, _) => late == "asking" ? neverAnswered.Task : Task.FromResult((reply!, error)),
            late.Length > 0 ? TimeSpan.FromMilliseconds(50) : TimeSpan.FromMinutes(1));

        var result = await EnrichPrompt.EnrichResultAsync(prompt, null, Kusto, userId: "ash", embed: (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding([0.1, -0.2], string.Empty)).ToList()), nameThings: names.RunAsync);

        Assert.True(result["ok"]!.GetValue<bool>(), result.ToJsonString());
        Assert.Equal((terms, places), (string.Join(", ", result["lookup"]!["terms"]!.AsArray().Select(term => term!.ToString()).Order(StringComparer.Ordinal)), string.Join(", ", result["lookup"]!["places"]!.AsArray().Select(place => place!["name"]!.ToString()))));
        var step = result["steps"]!.AsArray().Single(each => each!["name"]!.GetValue<string>() == EnrichPrompt.StepNameThings)!;
        Assert.True((reply is not null, why) == (step["ms"] is not null, step[NameThings.WhyKey]?.GetValue<string>()), $"{equivalenceClass}: {step}");
    }

    // A turn that went on without the names is over for Tin Node, so what comes back late asks no model and costs nothing.
    [Fact]
    public async Task A_prompt_read_after_the_limit_asks_no_model()
    {
        var (read, asked) = (new TaskCompletionSource<IReadOnlyList<maas.Data.ModelPrompt>>(), 0);
        var names = new NameThings(_ => read.Task, (_, _, _, _) => { asked++; return Task.FromResult(("Texas", string.Empty)); }, TimeSpan.FromMilliseconds(50));

        var late = await names.RunAsync("Is it in Texas?", string.Empty, CancellationToken.None);
        read.SetResult([maas.Data.ThingPrompts.TinNode]);
        var inTime = await names.RunAsync("Is it in Texas?", string.Empty, CancellationToken.None);

        Assert.Equal(("reading the prompt took longer than 0.05 s", "Texas", 1), (late!.Why, Assert.Single(inTime!.Names), asked));
    }

    // The most rows a prompt of the most chunks brings back number within their own tier, so a Gold row is never read as Silver.
    [Fact]
    public void A_full_pile_keeps_its_tiers_apart()
        => Assert.True(maas.Data.ChunkRecall.GoldPositions + maas.Data.ChunkRecall.MostShown * maas.Data.ChunkPrompt.MostChunks < maas.Data.ChunkRecall.SilverPositions);

    // A pile row reads back with its cosines, what it stands on and how every score spread, sent as arrays or, as the cluster may, as their text.
    [Theory]
    [InlineData(false)] // arrays
    [InlineData(true)]  // their text
    public void A_pile_row_reads_back_with_its_scores_and_their_spread(bool asText)
    {
        JsonNode Sent(string json) => asText ? JsonValue.Create(json)! : JsonNode.Parse(json)!;
        var row = new JsonObject { ["TurnId"] = "t1", ["Position"] = 2001, ["Chunk"] = "Rex is a husky.", ["Kind"] = "fact", ["PromptSimilarities"] = Sent("[0.62,0.4]"),
            ["Evidence"] = Sent("[\"t1|UserSummary|1\"]"), ["Spreads"] = Sent("[[40,0.2,0.1],[40,0.3,0.05]]") };

        var memory = Assert.Single(maas.Data.ChunkRecall.ReadPile([row]));

        Assert.Equal([0.62, 0.4], memory.PromptSimilarities);
        Assert.Equal(["t1|UserSummary|1"], memory.Evidence);
        Assert.Equal([new(40, 0.2, 0.1), new(40, 0.3, 0.05)], maas.Data.ChunkRecall.ReadSpreads([row]));
        Assert.Empty(maas.Data.ChunkRecall.ReadSpreads([]));
    }

    // A rambling prompt is cut where its speaker paused, no word lost, so each thing said can be recalled for on its own.
    [Theory]
    [InlineData("How many dogs do I have?", "How many dogs do I have?", "one thing said is one chunk")]
    [InlineData("the garage is next... what about the loan payments... and is the lease signed?", "the garage is next...|what about the loan payments...|and is the lease signed?", "trailing dots")]
    [InlineData("Okay. The arm showed up today. Thanks.", "Okay. The arm showed up today. Thanks.", "fragments join their neighbour")]
    [InlineData("I see Dr. George at two today. Remind me about the lease.", "I see Dr. George at two today.|Remind me about the lease.", "an abbreviation ends nothing")]
    [InlineData("Version 5.5 costs too much\nmove the workers to Haiku", "Version 5.5 costs too much|move the workers to Haiku", "a line break ends, a number's point does not")]
    [InlineData("which photos of the dogs do I have for Christmas, what did we decide about Hearth, and how much did eve cost me this month?", "which photos of the dogs do I have for Christmas,|what did we decide about Hearth,|and how much did eve cost me this month?", "questions run together by commas")]
    [InlineData("so what did we pay for the roof and who is painting the garage?", "so what did we pay for the roof|and who is painting the garage?", "questions run together by a joining word")]
    [InlineData("How old is Rex, who is the older one?", "How old is Rex, who is the older one?", "a comma that tells more of a name asks nothing")]
    [InlineData("What did we decide about Hearth, and how much did it cost?", "What did we decide about Hearth, and how much did it cost?", "a question leaning on the one before stays with it")]
    [InlineData("Do you have questions for me or are you ready to start?", "Do you have questions for me or are you ready to start?", "an either or is one question")]
    [InlineData("What do you know about Rex, Bella and the garden shed?", "What do you know about Rex, Bella and the garden shed?", "a list is one question")]
    [InlineData("When I get home tonight, what should I cook for dinner?", "When I get home tonight, what should I cook for dinner?", "a clause before a question asks nothing")]
    [InlineData("What do you know about the house and where we lived before?", "What do you know about the house and where we lived before?", "a clause after a question asks nothing")]
    [InlineData("", "", "nothing said")]
    public void A_prompt_is_cut_into_its_chunks(string prompt, string expected, string equivalenceClass)
        => Assert.True(string.Join("|", maas.Data.ChunkPrompt.Split(prompt)) == expected, equivalenceClass + ": " + string.Join("|", maas.Data.ChunkPrompt.Split(prompt)));

    // Speech with no stops in it is cut at a pause near its middle, and a pasted page stops at the most chunks, neither losing a word.
    [Fact]
    public void A_run_on_is_cut_at_a_pause_and_a_page_stops_at_the_most_chunks()
    {
        string first = string.Join(" ", Enumerable.Repeat("garage", 25)), second = "and the lease " + string.Join(" ", Enumerable.Repeat("waits", 25));
        Assert.Equal(new[] { first, second }, maas.Data.ChunkPrompt.Split(first + " " + second));

        string page = string.Join(" ", Enumerable.Range(1, 30).Select(line => $"This is line number {line}."));
        var chunks = maas.Data.ChunkPrompt.Split(page);
        Assert.Equal(maas.Data.ChunkPrompt.MostChunks, chunks.Count);
        Assert.Equal(page, string.Join(" ", chunks));
    }

    // Each Prompt Chunk gets the memories closest to it, with nothing added across them: one that two want stands once, under the closer, or under the other when
    // the closer has no place left; a chunk's own best is held to the same line as any other; a chunk with no memory is set out too.
    [Fact]
    public void Each_prompt_chunk_gets_its_own_closest_memories()
    {
        maas.Data.ChunkCandidate Memory(string id, string text, params double[] close) => new(id, 1, null, text, maas.Data.ChunkKinds.Fact, close);
        string[] promptChunks = ["how are my dogs doing", "is the lease signed yet", "nothing matches this one"];
        var read = new EnrichPrompt.PackRead([], [], 0.5, 1) { PromptChunks = promptChunks };
        maas.Data.ChunkCandidate[] pile =
        [
            Memory("d1", "Moose is a dog.", 0.9, 0.1, 0.1), Memory("both", "The lease allows dogs.", 0.85, 0.7, 0.1),
            Memory("l1", "The lease runs a year.", 0.1, 0.65, 0.1), Memory("broad", "Everything is somewhat fine.", 0.5, 0.5, 0.49), Memory("lone", "Nothing is here.", 0.1, 0.1, 0.6), Memory("far", "Rain fell.", 0.1, 0.4, 0.1),
        ];
        maas.Data.ScoreSpread[] spreads = [new(40, 0.3, 0.1), new(40, 0.3, 0.1), new(40, 0.5, 0.1)];

        var (chunks, notPacked) = EnrichPrompt.PackList(read, pile, spreads);

        Assert.Equal(new[] { ("d1", 1, 0.9), ("both", 2, 0.7) }, chunks.Select(chunk => (chunk.TurnId, chunk.PromptChunk, chunk.Similarity)));
        Assert.Equal("Sᵢ = 0.85, 0.7, 0.1 | S2 = 0.7", chunks[1].Equation);
        Assert.Equal(new[] { "The lease runs a year.: past the 1 packed for Prompt Chunk 2", "Nothing is here.: under Prompt Chunk 3's line of 0.7", "Everything is somewhat fine.: past the 1 packed for Prompt Chunk 1", "Rain fell.: under the 0.5 bar for Prompt Chunk 2" },
            notPacked.Select(memory => $"{memory!["text"]}: {memory["why"]}"));

        string packed = EnrichPrompt.PackPrompt("the whole prompt", chunks: chunks, promptChunks: promptChunks);
        Assert.Equal(maas.Data.PackedMemories.EachHeader + "\n\nPrompt Chunk 1: how are my dogs doing\n\n#1, Statement (undated): Moose is a dog.\n\n"
            + "Prompt Chunk 2: is the lease signed yet\n\n#2, Statement (undated): The lease allows dogs.\n\nPrompt Chunk 3: nothing matches this one\n\nthe whole prompt", packed);
        Assert.Equal(new[] { "Prompt Chunk 1: how are my dogs doing", "Prompt Chunk 2: is the lease signed yet" },
            maas.Data.PackedMemories.Read(packed).Select(memory => memory.PromptChunk));
        Assert.Equal("the whole prompt", maas.Data.PackedMemories.Lead(packed));
    }

    // A Gold or Silver that matches comes back alone for what it was made from, whichever is closer, and says how many Silver and Bronze that kept out. decision-recall-uses-only-what-the-recall-rule-set-shows
    [Theory]
    [InlineData(0.8, 0.8, 0.7, "gold", 1, 1, "Gold as close as what it was made from")]
    [InlineData(0.6, 0.7, 0.8, "gold", 1, 1, "Gold less close than all it was made from")]
    [InlineData(0.8, 0.4, 0.7, "gold", 0, 1, "Silver would not have come back, so it was not kept out")]
    [InlineData(0.4, 0.7, 0.8, "silver", 0, 1, "Gold does not match, so Silver stands in for its Bronze")]
    [InlineData(0.4, 0.4, 0.7, "bronze", 0, 0, "neither matches, so the Bronze comes back itself")]
    public void A_memory_stands_in_for_what_it_was_made_from(double gold, double silver, double bronze, string packed, int silverOut, int bronzeOut, string equivalenceClass)
    {
        maas.Data.ChunkCandidate[] pile =
        [
            new("bronze", 1, null, "Alex's dogs are Rex and Bella.", "fact", [bronze]) { Evidence = ["a|UserSummary|1"] },
            new("silver", maas.Data.ChunkRecall.SilverPositions + 1, null, "Alex has the dogs Rex and Bella.", "fact", [silver]) { Evidence = ["a|UserSummary|1"] },
            new("gold", maas.Data.ChunkRecall.GoldPositions + 1, null, "Alex has two dogs.", "fact", [gold]) { Evidence = ["a|UserSummary|1", "b|UserSummary|1"] },
        ];

        var result = maas.Data.RecallList.Pack(pile, [], 1, 0.5, 3);

        Assert.True(string.Join(",", result.Chunks.Select(chunk => chunk.TurnId)) == packed, $"{equivalenceClass}: {string.Join(",", result.Chunks.Select(chunk => chunk.TurnId))}");
        Assert.True(new maas.Data.MemoriesByTier(silverOut, bronzeOut) == result.Chunks[0].LeftOut, $"{equivalenceClass}: {result.Chunks[0].LeftOut}");
    }

    // Gold and a Silver it was not made from both come back, even where they share a chunk.
    [Theory]
    [InlineData("c|UserSummary|1", "nothing shared")]
    [InlineData("a|UserSummary|1,c|UserSummary|1", "one chunk shared and one of its own")]
    public void A_memory_made_from_something_else_comes_back_too(string evidence, string equivalenceClass)
    {
        maas.Data.ChunkCandidate[] pile =
        [
            new("silver", maas.Data.ChunkRecall.SilverPositions + 1, null, "Alex walks the dogs.", "fact", [0.8]) { Evidence = evidence.Split(',') },
            new("gold", maas.Data.ChunkRecall.GoldPositions + 1, null, "Alex has two dogs.", "fact", [0.6]) { Evidence = ["a|UserSummary|1", "b|UserSummary|1"] },
        ];

        var result = maas.Data.RecallList.Pack(pile, [], 1, 0.5, 3);

        Assert.True(string.Join(",", result.Chunks.Select(chunk => chunk.TurnId)) == "silver,gold", equivalenceClass);
    }

    // A prompt of one chunk goes by the same line, the same bar and the same cap, whatever it asks for. decision-recall-uses-only-what-the-recall-rule-set-shows
    [Theory]
    [InlineData(12, 0.8, 0.2, 3, "more stand out than there are places")]
    [InlineData(2, 0.8, 0.2, 2, "fewer than there are places")]
    [InlineData(12, 0.8, 0.7, 0, "none stands out from the rest, the best among them")]
    [InlineData(12, 0.45, 0.1, 0, "standing out from a bad list is not enough")]
    public void A_prompt_of_one_chunk_packs_the_top_three_that_stand_out(int matching, double close, double mean, int packed, string equivalenceClass)
    {
        var pile = Enumerable.Range(0, 40).Select(index => new maas.Data.ChunkCandidate($"t{index:00}", 1, null, $"Kit {index}.", maas.Data.ChunkKinds.Fact, [index < matching ? close : 0.1])).ToArray();
        var read = new EnrichPrompt.PackRead([], [], 0.5, 3) { PromptChunks = ["How many model kits have I bought?"] };

        var (chunks, _) = EnrichPrompt.PackList(read, pile, [new(40, mean, 0.1)]);

        Assert.True(chunks.Count == packed, $"{equivalenceClass}: {chunks.Count}");
        Assert.All(chunks, chunk => Assert.Equal((0, "S = cos(P, M) = 0.8", "Cosine Similarity"), (chunk.PromptChunk, chunk.Equation, chunk.MatchReason)));
    }

    // A prompt of several chunks is embedded whole and chunk by chunk in one call, and the one pile read scores every chunk.
    [Fact]
    public async Task Each_prompt_chunk_is_embedded_and_scored_in_one_read()
    {
        var kusto = new ScriptedKusto();
        const string rambling = "How are my dogs doing? Is the lease signed yet?";

        var result = await EnrichPrompt.EnrichCoreAsync(rambling, null, kusto.QueryAsync, "current", userId: User, embed: kusto.EmbedAsync);

        Assert.Equal([rambling, "How are my dogs doing?", "Is the lease signed yet?"], kusto.Embedded.ToArray());
        Assert.Contains("PromptSimilarities = pack_array(P1, P2)", kusto.Query("let PromptVector1 = "), StringComparison.Ordinal);
        Assert.Contains("Prompt Chunk 2: Is the lease signed yet?", result["enrichedPrompt"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.EndsWith(rambling, result["enrichedPrompt"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // An answer eve took back is a mistake kept beside the truth, so only the later turn counts; the same word said twice with two different answers is two sayings.
    [Theory]
    [InlineData(11, "Who is he?", "I tried to wake him up just now, but it was blocked.", "first", "nearly the same answer 11 seconds later")]
    [InlineData(60, "Who is he?", "I tried to wake him up just now, but it was blocked.", "first", "the last second it still counts")]
    [InlineData(61, "Who is he?", "I tried to wake him up just now, but it was blocked.", "", "a second too late")]
    [InlineData(11, "Who is she?", "I tried to wake him up just now, but it was blocked.", "", "another prompt")]
    [InlineData(11, "Who is he?", "Queued behind two other changes.", "", "the same words again, answered with something else")]
    [InlineData(11, "Who is he?", "", "", "an answer that holds no words")]
    public void Only_an_answer_given_again_within_a_minute_replaces_the_one_before(int seconds, string prompt, string response, string replaced, string equivalenceClass)
    {
        var at = new DateTimeOffset(2026, 12, 24, 22, 48, 11, TimeSpan.Zero);

        var found = maas.Data.ReplacedTurns.Among([("second", at.AddSeconds(seconds), prompt, response), ("first", at, "Who is he?", "I just woke him up.")]);

        Assert.True(string.Join(",", found) == replaced, equivalenceClass);
    }

    // The whole of enrich_prompt: a memory that stands on the answer taken back alone is not packed, whatever its tier, one that stands on both turns is.
    [Fact]
    public async Task An_answer_taken_back_is_not_recalled()
    {
        const string asked = "Did you wake him up?";
        var kusto = new ScriptedKusto
        {
            Said =
            [
                SaidRow("t1", "2026-12-24T22:48:11Z", asked, "I just woke him up."),
                SaidRow("t2", "2026-12-24T22:48:22Z", asked, "I tried to wake him up just now, but it was blocked."),
            ],
        };
        static JsonObject Pile(string turn, int position, string chunk, params string[] turns) => new()
        {
            ["TurnId"] = turn, ["Position"] = position, ["Created"] = "2026-12-24T22:48:11Z", ["Chunk"] = chunk, ["Kind"] = "fact", ["PromptSimilarities"] = new JsonArray(0.9),
            ["TurnIds"] = turns.Length == 0 ? null : new JsonArray(turns.Select(id => (JsonNode?)id).ToArray()),
        };
        Task<IReadOnlyList<JsonObject>> Query(string query, CancellationToken token) => !query.StartsWith("let PromptVector", StringComparison.Ordinal) ? kusto.QueryAsync(query, token)
            : Task.FromResult<IReadOnlyList<JsonObject>>(
            [
                Pile("t1", 1001, "The reader was woken up."),
                Pile("t2", 1001, "Waking the reader was blocked."),
                Pile("t1", maas.Data.ChunkRecall.SilverPositions + 1, "The reader is awake.", "t1"),
                Pile("t1", maas.Data.ChunkRecall.SilverPositions + 2, "The reader sleeps.", "t2", "t1"),
            ]);

        var result = await EnrichPrompt.EnrichCoreAsync("Is the reader awake?", null, Query, "current", userId: User, embed: kusto.EmbedAsync);

        string packed = result["enrichedPrompt"]!.GetValue<string>();
        Assert.Contains("Waking the reader was blocked.", packed, StringComparison.Ordinal);
        Assert.Contains("The reader sleeps.", packed, StringComparison.Ordinal);
        Assert.DoesNotContain("The reader was woken up.", packed, StringComparison.Ordinal);
        Assert.DoesNotContain("The reader is awake.", packed, StringComparison.Ordinal);
        Assert.DoesNotContain("I just woke him up.", packed, StringComparison.Ordinal);
    }

    // Both sides number their chunks from 1, so the answer's are moved past the person's; one recorded as not known, a question or a joke is never a memory.
    [Fact]
    public void The_chunk_pile_keeps_both_sides_and_leaves_out_what_is_no_memory()
    {
        string query = maas.Data.ChunkRecall.Pile([[0.1]], "ash", "current");

        Assert.Contains("Position = iff(Author == \"EveSummary\", Position + 1000, Position)", query, StringComparison.Ordinal);
        Assert.Contains("| where Kind !in (\"question\", \"figurative\", \"joke\"));", query, StringComparison.Ordinal);
        Assert.Contains("and Answered == false | distinct TranscriptId;", query, StringComparison.Ordinal);
        Assert.Contains("| where Author != \"EveSummary\" or TranscriptId !in (NotKnown)", query, StringComparison.Ordinal);
        Assert.DoesNotContain("Payload", query, StringComparison.Ordinal);
    }

    // What a list of rules makes of one pile that every rule has something to say to, and of the read and the prompt around it.
    private static string Recalled(IReadOnlyList<maas.Data.RecallRule> rules)
    {
        static maas.Data.ChunkCandidate Memory(string turn, int position, double first, double second, params string[] evidence) => new(turn, position, null, turn, "fact", [first, second]) { Evidence = evidence };
        maas.Data.ChunkCandidate[] pile =
        [
            Memory("both parts", 1, 0.96, 0.94, "a"), Memory("silver from it", maas.Data.ChunkRecall.SilverPositions + 9, 0.95, 0.1, "b"), Memory("silver said more", maas.Data.ChunkRecall.SilverPositions + 2, 0.95, 0.1, "c"),
            Memory("ties with silver", 2, 0.95, 0.1, "d"), Memory("beneath silver", 3, 0.9, 0.1, "b"), Memory("the fifth", 4, 0.85, 0.1, "e"), Memory("past the most", 5, 0.8, 0.1, "f"),
            Memory("does not stand out", 6, 0.1, 0.6, "g"), Memory("under the bar", 7, 0.1, 0.45, "h"), Memory("taken back", 8, 0.1, 0.97, "i"),
        ];
        var standing = maas.Data.RecallRules.Standing(pile, new HashSet<string> { "taken back" }, rules);
        // The first part's scores are too few to measure; the second's are enough, and its line is 0.7.
        var packed = maas.Data.RecallList.Pack(standing, [new(29, 0.9, 0.1), new(40, 0.5, 0.1)], 2, 0.5, 5, rules);
        var low = maas.Data.RecallList.Pack([Memory("low", 1, 0.45, 0)], [], 1, 0.5, 5, rules);
        return string.Join("\n", packed.Chunks.Concat(low.Chunks).Select(chunk => $"{chunk.PromptChunk} {chunk.TurnId}")) + "\n"
            + string.Join("|", maas.Data.RecallRules.Parts("How are my dogs doing? Is the lease signed yet?", rules)) + "\n" + maas.Data.ChunkRecall.Pile([[0.1]], "ash", "current", rules);
    }

    // Every rule the page lists is one recall reads: taken off the list, what recall does changes. Cosine similarity is the score itself, so it has no off.
    [Fact]
    public void Every_rule_listed_is_one_recall_goes_by()
    {
        string all = Recalled(maas.Data.RecallRules.All);

        Assert.Same(maas.Data.RecallRules.CosineSimilarity, maas.Data.RecallRules.All[0]);
        Assert.Empty(maas.Data.RecallRules.All.Skip(1).Where(rule => Recalled(maas.Data.RecallRules.All.Where(other => other != rule).ToList()) == all).Select(rule => rule.Name));
    }

    // With no rules listed nothing is left out, so a rule written past the list is caught here: every memory comes back for every part, closest first.
    [Fact]
    public void No_rule_acts_that_is_not_listed()
    {
        string none = Recalled([]);

        var packed = none.Split('\n').TakeWhile(line => line.Length > 1 && char.IsDigit(line[0])).ToList();
        Assert.Equal(21, packed.Count);
        Assert.Equal(["2 taken back", "1 both parts"], packed.Take(2));
        // Of the read, only whose memories, the latest writing of each, and the vectors asked for are left.
        string query = none[none.IndexOf("let Mine", StringComparison.Ordinal)..];
        Assert.DoesNotContain("!in", query, StringComparison.Ordinal);
        Assert.DoesNotContain("!=", query, StringComparison.Ordinal);
        Assert.DoesNotContain("leftanti", query, StringComparison.Ordinal);
        Assert.DoesNotContain("| top ", query, StringComparison.Ordinal);
    }

    // One list, the closest first, the best Cap packed and nothing under the bar, each left out saying why.
    [Fact]
    public void The_recall_list_packs_the_best_of_the_chunks()
    {
        var chunks = new[]
        {
            new maas.Data.ChunkCandidate("t1", 1, null, "Rick Remender is a citizen of Italy.", "fact", [0.70]),
            new maas.Data.ChunkCandidate("t2", 4, null, "Hal Erickson is a citizen of the United States.", "fact", [0.40]),
            new maas.Data.ChunkCandidate("t3", 1, null, "Hal Erickson writes films.", "fact", [0.55]),
            new maas.Data.ChunkCandidate("t4", 1, null, "A citizen votes.", "fact", [0.51]),
        };

        var packed = maas.Data.RecallList.Pack(chunks, [], 1, 0.5, 2);

        Assert.Equal(["t1", "t3"], packed.Chunks.Select(chunk => chunk.TurnId));
        Assert.Equal(["", "", "past the 2 packed", "under the 0.5 bar"], packed.Entries.Select(item => item.Why));
        // The cosine is its one score, carried through the recall record to the page.
        var kept = maas.Data.ChunkRecall.Read(new JsonArray(maas.Data.ChunkRecall.ToJson(packed.Chunks[0])))[0];
        Assert.Equal((0.70, null, "prompt 0.7", "Cosine Similarity"), (kept.PromptScore, kept.WordScore, kept.Reason, kept.MatchReason));
    }

    // A tie goes Gold, then Silver, then Bronze, whatever the turn ids, and among Gold to the one the most turns said, which the pile numbers first.
    [Fact]
    public void A_tie_in_the_recall_list_goes_to_the_purer_tier()
    {
        var chunks = new[]
        {
            new maas.Data.ChunkCandidate("a-bronze", 3, null, "Typing Blu shows only chunks with Blu in them.", "fact", [0.6]),
            new maas.Data.ChunkCandidate("b-silver", maas.Data.ChunkRecall.SilverPositions + 1, null, "Blu will be asked about.", "plan", [0.6]),
            new maas.Data.ChunkCandidate("c-gold", maas.Data.ChunkRecall.GoldPositions + 2, null, "Blu is not obedient.", "fact", [0.6]),
            new maas.Data.ChunkCandidate("z-gold", maas.Data.ChunkRecall.GoldPositions + 1, null, "Blu is a husky.", "fact", [0.6]),
        };

        var packed = maas.Data.RecallList.Pack(chunks, [], 1, 0.5, 3);

        Assert.Equal(["z-gold", "c-gold", "b-silver"], packed.Chunks.Select(chunk => chunk.TurnId));
        Assert.Equal(["Gold", "Gold", "Silver"], packed.Chunks.Select(chunk => chunk.Tier));
    }

    // A kept report reads back in two halves, so the Transcript page shows what the model was sent apart from why, the times and what failed.
    [Theory]
    [InlineData("===== Packed Prompt: sent to the model, 9 characters =====\nmy dogs?\n\n===== Not sent to the model =====\nMemory 1: score 0.62\n----\nTook 80 ms\n• recall failed: 400", "my dogs?", "Memory 1: score 0.62\n----\nTook 80 ms\n• recall failed: 400")] // both halves, failures kept
    [InlineData("my dogs?", "my dogs?", "")] // kept before the banners: all sent, no why
    [InlineData("", "", "")] // nothing kept
    public void A_kept_report_reads_back_as_what_was_sent_and_why(string kept, string sent, string notSent)
        => Assert.Equal((sent, notSent), maas.Data.PackedPromptReport.Halves(kept));

    // The assistant answers to the name its person chose, eve when none was chosen, a blank save or a failed read; the name leads the instructions.
    [Fact]
    public void The_assistant_answers_to_the_name_its_person_chose()
    {
        Assert.Equal("You are eve.", maas.Data.AssistantNames.Instruction(maas.Data.AssistantNames.Chosen([])));
        Assert.Equal("You are eve.", maas.Data.AssistantNames.Instruction(maas.Data.AssistantNames.Chosen(["  "])));
        Assert.Equal("You are eve.", maas.Data.AssistantNames.Instruction(maas.Data.AssistantNames.Chosen([" eve "])));
        Assert.Contains("where UserId == \"alex-object-id\"", maas.Data.AssistantNames.LatestQuery("alex-object-id"), StringComparison.Ordinal);
    }

    // The Transcript page names each part of a score, Words (W), Meaning (P) and Score (S), from the equation as written; one in another shape is drawn as written.
    [Theory]
    [InlineData("W = (0.9·0.8 + 0.5·0.2) / 2 = 0.41 | P = 0.61 | S = max(W, P) = 0.61", "= (0.9·0.8 + 0.5·0.2) / 2 = 0.41|= 0.61|= max(W, P) = |0.61")] // as an older turn kept it
    [InlineData("score 0.61", null)] // an older turn's text, not in three parts
    public void A_score_is_drawn_in_its_named_parts(string equation, string? expected)
        => Assert.Equal(expected, maas.Data.RecallEquation.Parts(equation) is { } parts ? $"{parts.Words}|{parts.Meaning}|{parts.Formula}|{parts.Score}" : null);

    // The Transcripts page shows a prompt of several Prompt Chunks as its math: each chunk with the memories packed under it, each memory's score
    // for every chunk read from its Σ line and their sum; one with no Σ line keeps its score as its sum, and a prompt of one chunk shows none.
    [Fact]
    public void Each_Prompt_Chunk_shows_its_memories_scores_and_sums()
    {
        string packed = string.Join("\n", maas.Data.PackedMemories.EachHeader,
            "Prompt Chunk 1: what about the dogs", "", "#1, Preference (202612061706): the dogs eat at six", "",
            "Prompt Chunk 2: and the lease", "", "#2, Statement (202612070900): the lease ends in May", "",
            "Prompt Chunk 3: and the weather", "");
        string notSent = string.Join("\n",
            "Memory 1, a saved statement: score 1.3000, from its words", "  Recalled for Prompt Chunk 1: what about the dogs", "  Its words: 0.9000", "  Its meaning: 0.5000",
            "  Equation: Σ Sᵢ = 0.9 + 0.4 + 0 = 1.3",
            "  Match Reason: Subject Name: dogs", "", "Memory 2, a saved statement: score 1.2000, from its meaning", "  Its words: 0.1000", "  Its meaning: 1.0000");

        var chunks = maas.Data.PromptChunkSums.Of(packed, maas.Data.RecallScoreLines.Read(notSent));

        Assert.Equal(["1 what about the dogs: #1 preference the dogs eat at six 0.9+0.4+0=1.3 Subject Name: dogs", "2 and the lease: #2 statement the lease ends in May =1.2 Cosine Similarity", "3 and the weather: "],
            chunks.Select(chunk => $"{chunk.Number} {chunk.Text}: " + string.Join(" ", chunk.Memories.Select(memory => $"#{memory.Place} {memory.Kind} {memory.Chunk} {string.Join("+", memory.Scores)}={memory.Sum} {memory.MatchReason}"))));
        Assert.Empty(maas.Data.PromptChunkSums.Of("Prompt Chunk 1: what about the dogs\n\n#1, Preference (202612061706): the dogs eat at six", []));
        Assert.Equal(("0.62+0.41", "0.41"), maas.Data.PromptChunkSums.Parts("Sᵢ = 0.62, 0.41 | S2 = 0.41") is { } parts ? (string.Join("+", parts.Scores), parts.Sum) : default);
        Assert.Null(maas.Data.PromptChunkSums.Parts("W = 0.41 | P = 0.61 | S = max(W, P) = 0.61"));
    }

    // The sum an older turn kept, each matched word's similarity times its rarity over every word's rarity, beside the prompt's cosine, is read
    // back onto the packed memory it sits under with its tier, never onto one left out, so the Transcript page shows how each score was made.
    [Fact]
    public void An_older_turns_equation_is_read_back()
    {
        const string equation = "W = (0.9·0.8 + 0.5·0.2) / 2 = 0.41 | P = 0.61 | S = max(W, P) = 0.61";

        string notSent = "Memory 1, a saved fact: score 0.6100, from its meaning\n"
            + "  Its words: 0.4100\n  Its meaning: 0.6100\n  Equation: " + equation + "\n  Tier: Gold\n  Match Reason: Cosine Similarity\n\n"
            + "Not packed, the next 1:\n"
            + "  0.3000, a saved fact: \"Alex has a husky.\"; words 0.3000, meaning 0.2000; past the 3 packed\n"
            + "    Equation: W = 0.6·0.5 / 1 = 0.3 | P = 0.2 | S = max(W, P) = 0.3\n";
        var lines = maas.Data.RecallScoreLines.Read(notSent);
        Assert.Equal(equation, Assert.Single(lines).Equation);
        Assert.Equal(("Gold", "Cosine Similarity"), (lines[0].Tier, lines[0].MatchReason));
    }

    // Not Sent's scores read back from the kept text, a line per memory packed and none for those left out, so the Transcript page draws them.
    [Fact]
    public void Each_memorys_scores_are_read_back_from_not_sent()
    {
        string notSent = "How memories were picked: every past conversation and every saved fact got a score from 0 to 1.\n\n"
            + "Memory 1, a past conversation: score 0.5963, from its words\n"
            + "  Its words: Each of your words was matched to the closest word in this memory. Added up, the matches came to 14.0343 out of a possible 23.5339.\n"
            + "  14.0343 ÷ 23.5339 = 0.5963\n"
            + "    diagonal matched \"diagonal\" exactly in what you said: 1.000 × 3.9218 = 3.9218\n"
            + "  Its meaning: 0.5242\n\n"
            + "Memory 2, a past conversation: score 0.5783, from its words\n"
            + "  Its words: 13.6091 ÷ 23.5339 = 0.5783\n"
            + "  Its meaning: 0.4457\n\n"
            + "Memory 3, a saved statement: score 0.5800, from its words\n"
            + "  Its words: 0.5800, closest words times 1\n"
            + "  Its meaning: 0.1521\n\n"
            + "Not packed, the next 1:\n"
            + "  0.5421, a saved fact from 2026-12-08 12:46 UTC: \"Alex wants the legend aligned.\"; words 0.3755, meaning 0.5421; past the 3 packed\n"
            + "----------------------------\nTook 11069 ms";

        Assert.Equal(new[]
        {
            new maas.Data.RecallScoreLine("Memory 1", 0.5963, 0.5963, 0.5242, "its words", "a past conversation", WordsSum: "14.0343 ÷ 23.5339") { MatchReason = "Words" }, // kept before match reasons, and no closest word named
            new maas.Data.RecallScoreLine("Memory 2", 0.5783, 0.5783, 0.4457, "its words", "a past conversation", WordsSum: "13.6091 ÷ 23.5339") { MatchReason = "Words" }, // a sum on its heading's line
            new maas.Data.RecallScoreLine("Memory 3", 0.58, 0.58, 0.1521, "its words", "a saved statement") { MatchReason = "Words: times" }, // the words it names, without their scores
        }, maas.Data.RecallScoreLines.Read(notSent));
    }

    // A run stored before its recall record kept its chunks still shows them, read back from the Packed Prompt's Chunks block.
    [Fact]
    public void A_packed_prompts_chunks_are_read_back_from_its_chunks_block()
    {
        string packed = "What is the country of citizenship of Rick Remender?\n\nChunks:\n2026-12-06 · fact · Rick Remender is a citizen of Italy.\n2026-12-05 · fact · Rick Remender was born in California.";

        var report = maas.Data.PackedPromptReport.Of(packed, string.Empty);

        Assert.Equal(new[] { ("statement", "Rick Remender is a citizen of Italy.", "2026-12-06"), ("statement", "Rick Remender was born in California.", "2026-12-05") },
            report.Chunks.Select(chunk => (chunk.Kind, chunk.Chunk, maas.Data.ChunkRecall.Day(chunk.Said))));
        Assert.Empty(maas.Data.ChunkRecall.ReadBlock("no chunks here"));
    }

    // The report names each packed chunk with how close it came and its kind, and says nothing was packed only when neither chunks nor turns were.
    [Fact]
    public void The_report_says_why_each_chunk_was_packed()
    {
        var fact = maas.Data.ChunkRecall.ToJson(new maas.Data.RecalledChunk("t2", new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero), "Alex's favorite band is the Beatles.", 0.5812));
        var record = new JsonObject { ["packedChunks"] = new JsonArray(fact) }.ToJsonString();

        string text = maas.Data.PackedPromptReport.Of("what is my favorite band?\n\nChunks:\n2026-12-06 · fact · Alex's favorite band is the Beatles.", record).Text();

        Assert.Contains("  0.5812 · 2026-12-06 · statement · Alex's favorite band is the Beatles.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing was packed.", text, StringComparison.Ordinal);
    }

    // A memory packed tight reads back as the screens read every memory: a transcript's time and sides, a chunk's time, kind and words.
    [Fact]
    public void A_tight_memory_reads_back_as_its_time_sides_and_kind()
    {
        var memories = maas.Data.PackedMemories.Read("#1, Preference (202612061706): Alex likes Queen.\n\n#2, Transcript (202612041011): you: How many?\neve: Three\n\nAsk");

        Assert.Equal(new[] { true, false }, memories.Select(memory => memory.IsChunk));
        Assert.Equal("2026-12-06 17:06 · preference · Alex likes Queen.", memories[0].Lines[0]);
        Assert.Equal(new[] { ("2026-12-04 10:11", "you", "How many?"), ("2026-12-04 10:11", "eve", "Three") }, memories[1].Rows);
        Assert.Equal("Ask", maas.Data.PackedMemories.Lead("#1, Preference (202612061706): Alex likes Queen.\n\nAsk"));
    }

    // get_citation reads only the caller's own turns, its words quoted rather than spliced, and says plainly when none holds them.
    [Fact]
    public async Task A_citation_is_the_callers_own_exchange_found_by_the_memorys_words()
    {
        string? asked = null;
        var cite = new GetCitation((query, _) =>
        {
            asked = query;
            return Task.FromResult<IReadOnlyList<JsonObject>>([new JsonObject { ["TranscriptId"] = "t1", ["Timestamp"] = "2026-12-06T17:06:00Z", ["Prompt"] = "Blu is a husky", ["Response"] = "Noted" }]);
        });

        var found = await cite.CiteAsync(new JsonObject { ["userId"] = "alex", ["words"] = "Blu is \"a\" husky" }, CancellationToken.None);
        var nobody = await cite.CiteAsync(new JsonObject { ["words"] = "Blu is a husky" }, CancellationToken.None);

        Assert.Equal("Turn t1, 2026-12-06 17:06 UTC\nyou: Blu is a husky\neve: Noted", found!.GetValue<string>());
        Assert.Contains("let user = \"alex\";", asked, StringComparison.Ordinal);
        Assert.DoesNotContain("Blu is \"a\" husky\";", asked, StringComparison.Ordinal); // the quote inside the words is escaped, never closes the string
        Assert.StartsWith("No one was named", nobody!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("No exchange of yours holds those words.", maas.Data.Citations.Text([]));
    }

    private static IReadOnlyList<maas.Data.KustoRow> AnswerRows(string columns, string rows)
        => maas.Data.KustoTable.Read("""[{"FrameType":"DataTable","TableKind":"PrimaryResult","Columns":[COLUMNS],"Rows":[ROWS]}]"""
            .Replace("COLUMNS", string.Join(",", columns.Split(',').Select(name => $$"""{"ColumnName":"{{name}}"}""")), StringComparison.Ordinal).Replace("ROWS", rows, StringComparison.Ordinal));

    // A question eve is about to ask is answered from what was already said and approved, nearest first, and what is far from it is left out;
    // a place that could not be read is named, since silence there would read as nothing said.
    [Theory]
    [InlineData(false)] // every place read
    [InlineData(true)]  // Decisions refused the read
    public async Task A_question_is_looked_up_before_it_is_asked(bool decisionsFail)
    {
        var asked = new List<string>();
        var find = new FindAnswer((query, _) =>
        {
            lock (asked) asked.Add(query);
            if (query.StartsWith("Decisions", StringComparison.Ordinal))
                return decisionsFail ? throw new InvalidOperationException("cluster busy")
                    : Task.FromResult(AnswerRows("Source,Said,Heading,Line", """["decision-ships-at-dawn","2026-12-20T10:00:00Z","Ships leave at dawn","No approval is needed."]"""));
            return Task.FromResult(query.StartsWith("QueueItems", StringComparison.Ordinal)
                ? AnswerRows("Source,Said,Heading,Line", """["queue q-1","2026-12-23T10:00:00Z","The harbor lamp","The owner said the lamp may go green."],["queue q-2","2026-12-23T10:00:00Z","The harbor bell","The owner likes far things."]""")
                : AnswerRows("Said,Chunk,Prompt,Similarity", """["2026-12-24T10:00:00Z","Alex approved the green lamp.","yes, \"green\" is fine",0.9]"""));
        }, (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(text => new TextEmbedding(text.Contains("far", StringComparison.Ordinal) ? [0, 1] : text.Contains("dawn", StringComparison.Ordinal) ? [0.5, 0.5] : [1, 0], "")).ToArray()));

        string text = (await find.FindAsync(new JsonObject { ["userId"] = "alex", ["question"] = "Do you approve turning the harbor lamp \"green\"?", ["timeZone"] = "America/Chicago" }, CancellationToken.None))!.GetValue<string>();

        Assert.Contains("1. queue q-1, 2026-12-23 04:00, 1.00: The harbor lamp: The owner said the lamp may go green.", text, StringComparison.Ordinal);
        Assert.Contains("2. they said, 2026-12-24 04:00, 0.90: Alex approved the green lamp. Their words: \"yes, \"green\" is fine\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("q-2", text, StringComparison.Ordinal);
        Assert.Equal(!decisionsFail, text.Contains("3. decision-ships-at-dawn", StringComparison.Ordinal));
        Assert.Equal(decisionsFail, text.Contains(maas.Data.EarlierAnswers.NotSearched + "Decisions, ", StringComparison.Ordinal));
        Assert.Contains(asked, query => query.Contains("UserId == \"alex\"", StringComparison.Ordinal));
    }

    // Each question an answer closed with is looked up in what stood before it was put, since the reply to it is no earlier answer; an answer that asked
    // nothing is left out, and the time is the person's own.
    [Fact]
    public async Task Each_question_asked_is_looked_up_in_what_stood_before_it()
    {
        var asked = new List<string>();
        int embeddingCalls = 0;
        var find = new FindAnswer((query, _) =>
        {
            lock (asked) asked.Add(query);
            return Task.FromResult(query.StartsWith("Transcripts", StringComparison.Ordinal)
                ? AnswerRows("AskedAt,Response", """["2026-12-24T22:00:00Z","The lamp is built. Shall it go green?"],["2026-12-24T21:00:00Z","It is drawn at https://harbor.example/?lamp=1 now."],["2026-12-24T20:00:00Z","Shall the bell ring?"]""")
                : query.StartsWith("QueueItems", StringComparison.Ordinal) ? AnswerRows("Source,Said,Heading,Line", """["queue q-1","2026-12-23T10:00:00Z","The harbor lamp","The owner said green is fine."]""") : []);
        }, (texts, _) =>
        {
            Interlocked.Increment(ref embeddingCalls);
            return Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(text => new TextEmbedding(text.Contains("bell", StringComparison.Ordinal) ? [0, 1] : [1, 0], "")).ToArray());
        });

        string text = (await find.AskedAsync(new JsonObject { ["userId"] = "alex", ["timeZone"] = "America/Chicago" }, CancellationToken.None))!.GetValue<string>();

        Assert.StartsWith("2 questions put to them in the last 24 hours", text, StringComparison.Ordinal);
        Assert.Contains("1. 2026-12-24 14:00: Shall the bell ring?\n   Nothing near was said or decided before it.", text, StringComparison.Ordinal);
        Assert.Contains("2. 2026-12-24 16:00: The lamp is built. Shall it go green?\n   queue q-1, 2026-12-23 04:00, 1.00: The harbor lamp: The owner said green is fine.", text, StringComparison.Ordinal);
        Assert.Equal(2, asked.Count(query => query.StartsWith("QueueItems | where SavedAt < datetime(2026-12-24T2", StringComparison.Ordinal)));
        Assert.Equal(2, asked.Count(query => query.Contains("and Created < datetime(2026-12-24T2", StringComparison.Ordinal)));
        Assert.Equal(2, embeddingCalls); // the questions, then the lines, however many questions there are
    }

    // A line that got no vector was never compared, so it is named as not searched rather than passed over as nothing decided.
    [Fact]
    public async Task A_line_that_got_no_vector_is_not_called_nothing_said()
    {
        var find = new FindAnswer((query, _) => Task.FromResult(query.StartsWith("QueueItems", StringComparison.Ordinal)
                ? AnswerRows("Source,Said,Heading,Line", """["queue q-1","2026-12-23T10:00:00Z","The harbor lamp","The owner said green is fine."]""") : []),
            (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(text => text.StartsWith("The harbor lamp", StringComparison.Ordinal) ? new TextEmbedding(null, "Foundry answered 429") : new TextEmbedding([1, 0], "")).ToArray()));

        string text = (await find.FindAsync(new JsonObject { ["userId"] = "alex", ["question"] = "Shall the harbor lamp go green?" }, CancellationToken.None))!.GetValue<string>();

        Assert.Contains(maas.Data.EarlierAnswers.NotSearched + "some of the queue and Decisions, Foundry answered 429", text, StringComparison.Ordinal);
        Assert.DoesNotContain(maas.Data.EarlierAnswers.NothingNear, text, StringComparison.Ordinal);
    }

    // A developer can save a decision saying the owner agreed, so each says who wrote it down, and one of eve's own only proposes.
    [Theory]
    [InlineData("23bee914-0000-0000-0000-000000000000", "23bee914-0000-0000-0000-000000000000|eve", ", written by the owner or eve")] // his and eve's rows are one voice
    [InlineData("Developer 3", "Developer 3", ", written by Developer 3, a proposal that settles nothing")]                             // one of eve's own
    [InlineData("Worker 3", "Worker 3|Developer 3", ", written by Developer 3, a proposal that settles nothing")]                       // the same one by its former name
    [InlineData("eve", "Cost Manager|eve", ", written by the owner or eve, an earlier version by Cost Manager")]                        // taken over by eve
    public async Task A_decision_says_who_wrote_it_down(string savedBy, string savers, string expected)
    {
        var find = new FindAnswer((query, _) => Task.FromResult(query.StartsWith("Decisions", StringComparison.Ordinal)
                ? AnswerRows("Source,Said,Heading,Line,SavedBy,Savers", $$"""["decision-green-lamp","2026-12-23T10:00:00Z","The harbor lamp","He agreed to green.","{{savedBy}}","{{savers}}"]""") : []),
            (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding([1, 0], "")).ToArray()));

        string text = (await find.FindAsync(new JsonObject { ["userId"] = "alex", ["question"] = "Shall the harbor lamp go green?" }, CancellationToken.None))!.GetValue<string>();

        Assert.Contains($"1. decision-green-lamp{expected}, 2026-12-23", text, StringComparison.Ordinal);
    }

    // A day's count reads the same hundreds of lines every day, so only what the cache lacks is embedded, and it is kept for the next count.
    [Theory]
    [InlineData(false, "new", 0)]      // the cache holds one of the two
    [InlineData(true, "kept,new", 1)]  // a cache that cannot be read costs the embedding and says so
    public async Task A_text_already_cached_is_not_embedded_again(bool unread, string embedded, int warnings)
    {
        var asked = new List<string>();
        var sent = new List<byte[]>();
        var warned = new List<string>();
        var embed = EmbedOnce.Over(
            (_, _) => unread ? throw new InvalidOperationException("cluster busy") : Task.FromResult<IReadOnlyList<JsonObject>>([new JsonObject { ["Text"] = "kept", ["Embedding"] = new JsonArray(1.0, 0.0) }]),
            (texts, _) => { asked.AddRange(texts); return Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding([0, 1], "")).ToArray()); },
            (records, _) => { sent.AddRange(records); return Task.CompletedTask; }, warned.Add);

        var vectors = await embed(["kept", "new", "kept"], CancellationToken.None);

        Assert.Equal(embedded, string.Join(",", asked));
        Assert.Equal(asked.Count, sent.Count);
        Assert.Equal([0, 1], vectors[1].Vector!);
        Assert.Equal(unread ? [0, 1] : [1, 0], vectors[2].Vector!);
        Assert.Equal(warnings, warned.Count);
    }

    // Every answer's memory search shares the embedding allowance, so being told to wait is said once, with Foundry's words and headers and none of the text.
    [Theory]
    [InlineData(0, null)]                       // never turned away, so nothing is said
    [InlineData(1, "it then passed")]           // passed on the second try
    [InlineData(3, "it ended refused, 429")]    // refused each time it was tried
    public async Task Being_told_to_wait_for_a_vector_is_a_line_in_logs(int refusals, string? ending)
    {
        var warned = new List<string>();
        var embed = new EmbedText(new HttpClient(new ThrottlingFoundry(refusals)), new ScopeEchoCredential(), ScriptedFoundry.Uri, warned.Add);

        await embed.EmbedAsync("the harbor lamp", CancellationToken.None);

        Assert.Equal(ending is null ? 0 : 1, warned.Count);
        Assert.All(warned, line =>
        {
            Assert.Contains("1 texts of 15 characters", line, StringComparison.Ordinal);
            Assert.Contains($"{ending}. Foundry answered 429: slow down | ", line, StringComparison.Ordinal);
            Assert.Contains("x-ratelimit-remaining-tokens: 0", line, StringComparison.Ordinal);
            Assert.DoesNotContain("harbor", line, StringComparison.Ordinal);
        });
    }

    private sealed class ThrottlingFoundry(int refusals) : HttpMessageHandler
    {
        private int _asked;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_asked++ >= refusals)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[{"index":0,"embedding":[1,0]}]}""") });
            var refused = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("""{"error":{"message":"slow down"}}""") };
            refused.Headers.Add("retry-after-ms", "1");
            refused.Headers.Add("x-ratelimit-remaining-tokens", "0");
            return Task.FromResult(refused);
        }
    }

    // A busy day's lines are cut to what the embedding model can take beside everybody else, every question's best line before any one's second.
    [Fact]
    public void A_busy_days_lines_are_cut_to_the_room_there_is_each_questions_best_first()
    {
        static string Line(string name) => name.PadRight(maas.Data.EarlierAnswers.MostCharacters, '.');
        var written = Enumerable.Range(0, 30).Select(question => (IReadOnlyList<string>)Enumerable.Range(0, 50).Select(rank => Line(rank == 0 ? $"best of {question}" : rank == 1 ? "shared" : $"{question} at {rank}")).ToArray()).ToArray();

        var (texts, leftOut) = maas.Data.EarlierAnswers.ToCompare(written);

        Assert.All(Enumerable.Range(0, 30), question => Assert.Contains(Line($"best of {question}"), texts));
        Assert.Single(texts, Line("shared"));
        Assert.True(texts.Sum(line => line.Length) <= maas.Data.EarlierAnswers.MostCompared);
        Assert.Equal(30 + 1 + 30 * 48, texts.Count + leftOut);
        Assert.Contains($"{leftOut} lines", maas.Data.EarlierAnswers.AskedText([new maas.Data.AskedQuestion(DateTimeOffset.UnixEpoch, "Shall it ring?", [], [])], 0, 24, _ => "", leftOut), StringComparison.Ordinal);
    }

    // Words every question holds would bring back whatever is longest, and "approve" must find "approved" and "approval".
    [Theory]
    [InlineData("Do you approve deleting the harbor lamps?", "approv,delet,harbor,lamp")] // other forms share a stem
    [InlineData("Shall that go before this?", "")]                                          // nothing but common words
    public void A_question_is_searched_by_its_own_words(string question, string expected)
        => Assert.Equal(expected, string.Join(",", maas.Data.EarlierAnswers.Words(question)));

    // Only when every place was read and none answered may the question be asked.
    [Theory]
    [InlineData(null, true)]              // searched everywhere, nothing near
    [InlineData("the queue, 503", false)] // one place unread
    public void Nothing_near_is_said_only_when_everything_was_searched(string? failure, bool mayAsk)
        => Assert.Equal(mayAsk, maas.Data.EarlierAnswers.Text([], failure is null ? [] : [failure], _ => "").Contains(maas.Data.EarlierAnswers.NothingNear, StringComparison.Ordinal));

    // A chat is handed the Packed Prompt alone, the scores and times kept with the turn; what failed follows it, so the model can say recall did not run.
    [Fact]
    public void A_chat_is_handed_the_packed_prompt_and_only_what_failed()
    {
        var clean = new JsonObject { ["enrichedPrompt"] = "Ask", ["nouns"] = "dogs", ["totalMs"] = 80, ["report"] = "long report" };
        var failed = new JsonObject { ["enrichedPrompt"] = "Ask", ["recallError"] = "400" };

        Assert.Equal("Ask", EnrichEntryPoints.ChatText(clean));
        Assert.Equal("Ask\n" + EnrichEntryPoints.SectionRule + "\nrecall failed: 400", EnrichEntryPoints.ChatText(failed));
    }

    // While the database is stopped a chat hears it once and in plain words, however the stop showed itself; any other failure keeps its own.
    [Theory]
    [InlineData("state", true)]       // Azure said it is stopping, so an unanswered read was given up
    [InlineData("host", true)]        // its host name is withdrawn
    [InlineData("connection", false)] // it is there and refused the connection
    public async Task A_chat_hears_the_nightly_stop_in_one_sentence(string fault, bool stopped)
    {
        Exception error = fault switch
        {
            "state" => new maas.Diagnostics.DataExplorerStoppedException("evedec", "Stopping"),
            "host" => new HttpRequestException("Name or service not known (evedec.westus3.kusto.windows.net:443)"),
            _ => new HttpRequestException("Connection refused"),
        };

        var shown = await EnrichEntryPoints.EnrichPromptCoreAsync(Prompt, (_, _) => throw error, CancellationToken.None, new ScriptedKusto().EmbedAsync, userId: User);

        string sentence = $"{Prompt}\n{EnrichEntryPoints.SectionRule}\n{EnrichEntryPoints.NotReadLabel}: {maas.Diagnostics.DataExplorerStoppedFailure.Sentence}";
        Assert.Equal(stopped, EnrichEntryPoints.ChatText(shown) == sentence);
        Assert.Equal("WARN", EnrichEntryPoints.CallLine(shown)["level"]!.GetValue<string>());
    }

    // A transcript's sides read back with the turn's time, whether the time stands on its own line, as packed now, or leads each side, as 559 packed.
    [Theory]
    [InlineData("2026-12-04 01:11 UTC\nyou: How many?\neve: Three: two hounds · one husky")] // the time once, then each side
    [InlineData("2026-12-04 01:11 UTC · you: How many?\n2026-12-04 01:11 UTC · eve: Three: two hounds · one husky")] // 1.2026.1207.559's lines
    [InlineData("(2026-12-04 01:11 UTC, you): How many?\neve: Three: two hounds · one husky")] // when and who before what was said, as 804 packed
    public void A_transcripts_sides_read_back_with_their_time(string lines)
    {
        var memory = Assert.Single(maas.Data.PackedMemories.Read("Ask\n\n----- Memory 1\n" + lines));

        Assert.Equal(new[] { ("2026-12-04 01:11 UTC", "you", "How many?"), ("2026-12-04 01:11 UTC", "eve", "Three: two hounds · one husky") }, memory.Rows);
    }

    // A transcript's Word Sum is shown over what every word could have added, and each word's part as the sum it adds, so its Word Score is read,
    // not guessed; a word met twice counts its weight once.
    [Fact]
    public void A_word_sum_is_shown_over_what_every_word_could_add()
    {
        var ranking = new maas.Data.PackRanking(
        [
            new maas.Data.TermScore("dogs", 1.0, "Noun>Noun") { Weight = 0.4975 },
            new maas.Data.TermScore("how", 0.436, "Noun>Noun") { Weight = 0.1555 },
            new maas.Data.TermScore("how", 0.2, "Noun>Noun") { Weight = 0.1555 },
        ], 1, 2, null, 0.5) { WordSum = 0.5653 };

        Assert.Equal((0.5653, 0.653), maas.Data.PackedPromptReport.WordSumParts(ranking)!.Value with { Whole = Math.Round(maas.Data.PackedPromptReport.WordSumParts(ranking)!.Value.Whole, 4) });
        Assert.Equal("how matched \"details\" in what you said: 0.436 × 0.1555 = 0.0678", maas.Data.PackedPromptReport.Part(new maas.Data.TermScore("how", 0.436, "Noun>Noun") { Weight = 0.1555, Matched = "details", Lane = "Prompt" }));
        Assert.Null(maas.Data.PackedPromptReport.WordSumParts(null));
    }

    // Chunks are made with no cap: a long side is summarized in pieces that together hold every word, each ending at a line or a space and each
    // naming who spoke and to whom; a short side is one piece.
    [Theory]
    [InlineData(1, "a short side")]
    [InlineData(5, "a side five pieces long")]
    public void A_long_side_is_summarized_in_pieces_that_keep_every_word(int pieceCount, string equivalenceClass)
    {
        string line = new string('x', 99);
        int lines = pieceCount == 1 ? 3 : (maas.Data.TurnSummary.PieceLength / 100) * pieceCount - 1;
        string text = string.Join("\n", Enumerable.Repeat(line, lines));

        var prompts = maas.Data.ChunkQuestions.OfPerson(new maas.Data.ChunkQuestions.Turn("Alex", text, string.Empty, [])).Select(question => question.Prompt).ToArray();
        var pieces = maas.Data.TurnSummary.Pieces(text);

        Assert.True(prompts.Length == pieceCount, $"{equivalenceClass}: {prompts.Length}");
        Assert.All(prompts, prompt => Assert.StartsWith("Speaking: Alex\nSpeaking to: Eve\n", prompt, StringComparison.Ordinal));
        Assert.All(pieces, piece => Assert.True(piece.Length <= maas.Data.TurnSummary.PieceLength));
        Assert.Equal(text.Replace("\n", string.Empty), string.Concat(pieces).Replace("\n", string.Empty));
    }

    // A long prompt's pile stays under Data Explorer's request size: each vector's numbers are cut to five places.
    [Fact]
    public void A_long_prompts_pile_keeps_its_vectors_short()
    {
        double[] vector = Enumerable.Range(0, 3072).Select(index => -0.0123456789 + index * 1e-9).ToArray();

        string pile = maas.Data.ChunkRecall.Pile(Enumerable.Repeat<IReadOnlyList<double>>(vector, maas.Data.ChunkPrompt.MostChunks).ToList(), "ash", "current");

        Assert.Equal(maas.Data.ChunkPrompt.MostChunks, pile.Split("dynamic([-0.01235,", StringSplitOptions.None).Length - 1);
        Assert.True(pile.Length < 1_200_000, $"{pile.Length:N0} characters");
    }

    // A run that names its own settings is ranked with them; one that names none reads Packing's.
    [Theory]
    [InlineData(0.25, 8, "real(0.25)|8")] // a run's own settings, every one
    [InlineData(null, null, "real(-1.0)|0")] // chat, which names none
    public void A_runs_own_settings_are_what_recall_reads(double? similarity, int? cap, string settings)
    {
        var lines = maas.Data.RecallQueries.Settings(new maas.Data.RecallOverrides(similarity, cap)).Split('\n');
        var values = settings.Split('|');

        Assert.Equal([$"let similarity = {values[0]};", $"let packedTurns = {values[1]};"], lines.Take(2));
    }

    // A run's recall settings are read from the request and Chat's absent ones are none, so a trial can override recall and Chat uses Configure's.
    [Fact]
    public void The_run_recall_settings_are_read_from_the_enrich_request()
    {
        var read = EnrichEntryPoints.ReadRecallOverrides(new JsonObject { ["prompt"] = "p", ["recallSimilarity"] = 0.25, ["recallPackedTurns"] = 8, ["recallEveWeight"] = 0.5, ["recallTurnsBefore"] = 1, ["recallMethod"] = "both" });

        Assert.Equal(new maas.Data.RecallOverrides(0.25, 8), read); // a method, a weight or a count of turns before sent by an older client is not read
        Assert.Null(EnrichEntryPoints.ReadRecallOverrides(new JsonObject { ["prompt"] = "chat sends neither" }));
    }

    // Enrich reads Data Explorer and Foundry as the app's own identity, so no key is held.
    [Fact]
    public async Task Enrich_answers_through_data_explorer_as_the_managed_identity()
    {
        var host = Host();

        var result = await host.EntryPoints.EnrichAsync(Wire("Ask about a frog"), CancellationToken.None);

        Assert.True(result["ok"]!.GetValue<bool>(), result.ToJsonString());
        Assert.All(host.Kusto.Sent, request =>
        {
            Assert.Equal(KustoUri + "/v2/rest/query", request.Url);
            Assert.Equal("Bearer token-for-https://api.kusto.windows.net/.default", request.Headers["Authorization"]);
            Assert.Equal("evededb", JsonNode.Parse(request.Body)!["db"]!.GetValue<string>());
        });
        // The prompt and its noun are embedded by Foundry directly, as the same identity, not through Data Explorer.
        Assert.All(host.Foundry.Sent, request => Assert.Equal("Bearer token-for-" + EmbedText.Scope, request.Headers["Authorization"]));
        Assert.Equal(2, host.Foundry.Sent.Count);
        Assert.Empty(result["packedChunks"]!.AsArray());
        Assert.Equal("""{"channel":"windows","turnId":"turn-9","queryUri":"https://evedec.westus3.kusto.windows.net"}""",
            result["_meta"]!.ToJsonString());
    }

    // The desktop calls enrich_prompt as Claude does, asking with detail for the whole record its prompt bubble draws; the same steps either way.
    [Fact]
    public async Task Enrich_prompt_with_detail_answers_the_whole_record()
    {
        var host = Host();
        var body = Wire("Ask about a frog");
        body["detail"] = true;

        var result = (await host.EntryPoints.EnrichPromptAsync(body, CancellationToken.None))!.AsObject();

        Assert.True(result["ok"]!.GetValue<bool>(), result.ToJsonString());
        Assert.Empty(result["packedChunks"]!.AsArray());
        Assert.NotNull(result["_meta"]);
    }

    // A scheduled run's prompt is packed but leaves only its Logs row behind: no cache row and no kept Packed Prompt, since it is not the person's.
    [Theory]
    [InlineData("(scheduled task: Hourly 15) run of 4:17 PM", false, "a developer's run keeps nothing")]
    [InlineData("Ask about a frog", true, "the person's prompt keeps its Packed Prompt")]
    public async Task Enrich_prompt_keeps_nothing_of_a_scheduled_run(string prompt, bool kept, string equivalenceClass)
    {
        var sent = new ConcurrentQueue<byte[]>();
        var host = Host(sent: sent);

        await host.EntryPoints.EnrichPromptAsync(Wire(prompt), CancellationToken.None);

        var kinds = sent.Select(record => JsonNode.Parse(record)![maas.Data.SendEvent.RecordKindField]?.GetValue<string>()).ToList();
        Assert.True(kept == kinds.Contains(maas.Data.SendEvent.PackedPromptKind), equivalenceClass);
        if (!kept)
            Assert.All(kinds, kind => Assert.Equal(maas.Data.SendEvent.LogKind, kind));
    }

    // While prompts are kept at once, one goes to embed_turn in the send that carries its Packed Prompt, under the one id, and after it; a run's, a switch off and a refused send leave none waiting.
    [Theory]
    [InlineData("Ask about a frog", true, false, true, "kept")]
    [InlineData("Ask about a frog", false, false, false, "the switch is off")]
    [InlineData("(scheduled task: Hourly 15) run of 4:17 PM", true, false, false, "a developer's run is nobody's words")]
    [InlineData("Ask about a frog", true, true, false, "the hub refused it, so its turn is kept whole")]
    public async Task Enrich_prompt_keeps_what_was_said_before_it_is_answered(string prompt, bool on, bool refuses, bool kept, string equivalenceClass)
    {
        var sent = new ConcurrentQueue<byte[]>();
        var prompts = new PromptsKept(new ManagerJobTests.Shelf(), _ => Task.FromResult("a secret"));
        var host = Host(sent: sent, promptsKept: prompts, keeps: on, refuses: refuses);

        await host.EntryPoints.EnrichPromptAsync(Wire(prompt), CancellationToken.None);

        var claimed = (await prompts.ClaimAsync(User, [prompt], CancellationToken.None))[0];
        Assert.True(kept == claimed is not null, equivalenceClass);
        if (!kept)
            return;
        var records = sent.Select(record => JsonNode.Parse(record)!).ToList();
        int packed = records.FindIndex(record => record["RecordKind"]!.GetValue<string>() == maas.Data.SendEvent.PackedPromptKind);
        Assert.Equal(maas.Data.SendEvent.PromptKind, records[packed + 1]["RecordKind"]!.GetValue<string>());
        Assert.Equal([claimed!.TurnId, claimed.TurnId, claimed.TurnId, prompt], [records[packed]["TranscriptId"]!.GetValue<string>(), records[packed + 1]["TurnId"]!.GetValue<string>(), records[packed + 1]["Turn"]!["TurnId"]!.GetValue<string>(), records[packed + 1]["Turn"]!["Prompt"]!.GetValue<string>()]);
    }

    // An MCP client is shown plain text in sections a rule apart: the Packed Prompt with its recalled turns a line each, the time taken and each step
    // slowest first, then a bullet for each thing that made it, and no table, since a chat shows one as raw pipes.
    [Fact]
    public void Enrich_prompt_shows_an_mcp_client_the_packed_prompt_then_its_time_then_a_bullet_each()
    {
        var shown = new JsonObject
        {
            ["ok"] = true,
            ["enrichedPrompt"] = "how many dogs\n\nInstructions: Be brief. | Answer first.\n\n| When | Who | Said |\n| --- | --- | --- |\n| 2026-10-10 18:00 UTC | you | My dog \\| Max |",
            ["nouns"] = "dogs",
            ["turns"] = "1 chunk",
            ["embedding"] = "",
            ["steps"] = EnrichEntryPoints.StepsShown([("read instructions", 2, 60), ("parse nouns", 0, 80)]),
            ["totalMs"] = 81,
        };

        Assert.Equal(
            "Packed Prompt\nhow many dogs\n\nInstructions: Be brief. | Answer first.\n\nRemembered\n2026-10-10 18:00 UTC · you: My dog | Max\n" + EnrichEntryPoints.SectionRule + "\n"
            + "Took 81 ms\n• parse nouns: 80 ms (0–80)\n• read instructions: 58 ms (2–60)\n" + EnrichEntryPoints.SectionRule + "\n• nouns: dogs\n• turns: 1 chunk",
            EnrichEntryPoints.ShownText(shown));
    }

    // The instructions in force go on one line before the prompt, the label sent once, so the question is last; none in force packs no line.
    [Theory]
    [InlineData(new[] { "Be brief.", "Answer first." }, "Instructions: Be brief. | Answer first.\n\nAsk", "two instructions, one line")]
    [InlineData(new string[0], "Ask", "none in force, no line")]
    public void The_instructions_are_one_line_before_the_prompt(string[] instructions, string expected, string equivalenceClass)
        => Assert.True(expected == EnrichPrompt.WithInstructions("Ask", instructions), equivalenceClass);

    // One INFO line a call keeps enrich_prompt's time in Logs, its total and three slowest steps, so a slow voice turn can be read back.
    [Fact]
    public void The_timing_line_gives_the_total_and_the_three_slowest_steps()
    {
        var result = new JsonObject
        {
            ["totalMs"] = 2127,
            ["steps"] = new JsonArray(
                new JsonObject { ["name"] = "parse prompt", ["ms"] = 139 },
                new JsonObject { ["name"] = "query transcripts", ["ms"] = 1306 },
                new JsonObject { ["name"] = "read settings", ["ms"] = 44 },
                new JsonObject { ["name"] = "embed prompt", ["ms"] = 277 }),
        };

        var line = EnrichPrompt.TimingLine(result)!;

        Assert.Equal("Enriched a prompt in 2127 ms: query transcripts 1306 ms, embed prompt 277 ms, parse prompt 139 ms", line["message"]!.GetValue<string>());
        Assert.Equal(EnrichPrompt.LevelInfo, line["level"]!.GetValue<string>());
        Assert.Equal(2127, line["durationMs"]!.GetValue<long>());
    }

    // Every enrich_prompt call leaves one Logs row, so a turn with no Packed Prompt is told apart: none means the chat never called it, a WARN that it
    // failed and why.
    [Theory]
    [InlineData(null, false, "Packed a prompt in 412 ms", "INFO", "packed, no step timed")]
    [InlineData(null, true, "Packed a prompt in 412 ms, query chunks 300 ms, parse prompt 80 ms, read turns 20 ms", "INFO", "packed, its three slowest steps named")]
    [InlineData("parse_nouns timed out", true, "Packed a prompt in 412 ms: parse_nouns timed out", "WARN", "failed, its steps left off so the same failure is one cause")]
    public void Every_enrich_prompt_call_leaves_one_logs_row(string? failure, bool timed, string message, string level, string equivalenceClass)
    {
        var shown = new JsonObject { ["totalMs"] = 412 };
        if (timed)
            shown["steps"] = EnrichEntryPoints.StepsShown([("read turns", 0, 20), ("read settings", 0, 10), ("parse prompt", 0, 80), ("query chunks", 100, 400)]);
        if (failure is not null)
            shown["failure"] = new JsonObject { ["message"] = failure };

        var line = EnrichEntryPoints.CallLine(shown);

        Assert.True(message == line["message"]!.GetValue<string>(), equivalenceClass);
        Assert.Equal(level, line["level"]!.GetValue<string>());
        Assert.Equal(EnrichPrompt.LogTypeEnrich, line["type"]!.GetValue<string>());
    }

    // A recall or chunk read that failed still answers, with the instructions alone, so its row is a WARN with the reason, never a clean INFO.
    [Theory]
    [InlineData("recallError", "Packed a prompt in 412 ms: 400", "the whole recall failed")]
    [InlineData(EnrichEntryPoints.ChunksErrorKey, "Packed a prompt in 412 ms: 400", "only the chunk read failed")]
    public void A_failed_read_makes_the_logs_row_a_warning(string key, string message, string equivalenceClass)
    {
        var line = EnrichEntryPoints.CallLine(new JsonObject { ["totalMs"] = 412, [key] = "400" });

        Assert.True(message == line["message"]!.GetValue<string>(), equivalenceClass);
        Assert.Equal(EnrichPrompt.LevelWarn, line["level"]!.GetValue<string>());
    }

    // A chunk read that failed packs no memories; the chat is told why, so an empty Packed Prompt is not read as nothing matching.
    [Fact]
    public void A_failed_chunk_read_is_shown_to_the_chat()
    {
        var pack = new JsonObject { ["name"] = EnrichPrompt.StepEnrich, ["startMs"] = 0, ["ms"] = 2, ["chunksError"] = "Semantic error" };
        var shown = EnrichEntryPoints.RecallShown(new JsonObject { ["enrichedPrompt"] = "Ask", ["steps"] = new JsonArray(pack) });

        Assert.Equal("Ask\n" + EnrichEntryPoints.SectionRule + "\nmemories not read: Semantic error", EnrichEntryPoints.ChatText(shown));
    }

    // A call that timed nothing has no time to keep, so no line is made.
    [Fact]
    public void No_timed_step_makes_no_timing_line()
        => Assert.Null(EnrichPrompt.TimingLine(new JsonObject { ["steps"] = new JsonArray(new JsonObject { ["name"] = "parse prompt" }) }));

    // A refused embedding carries Foundry's own words, so the reason is not paraphrased away.
    [Fact]
    public async Task A_refused_embedding_carries_foundrys_own_words()
    {
        var host = Host(foundryStatus: 403);

        var result = await host.EntryPoints.EnrichAsync(Wire("Ask about a frog"), CancellationToken.None);

        Assert.Equal(EnrichPrompt.StepEmbed, result["failure"]!["step"]!.GetValue<string>());
        Assert.Equal("embed_text could not embed the prompt: Foundry answered 403: Principal is not authorized", result["failure"]!["message"]!.GetValue<string>());
        Assert.Equal("Foundry answered 403: Principal is not authorized", result["failure"]!["detail"]!.GetValue<string>());
    }

    // An unreachable cluster is an Enrich failure with its reason, not a server error.
    [Fact]
    public async Task A_cluster_that_cannot_be_reached_is_an_enrich_failure_not_a_500()
    {
        var host = Host(unreachable: true);

        var result = await host.EntryPoints.EnrichAsync(Wire("Ask about a frog"), CancellationToken.None);

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal(EnrichPrompt.StepParse, result["failure"]!["step"]!.GetValue<string>());
        Assert.Contains("Connection refused", result["failure"]!["message"]!.GetValue<string>());
    }

    // Diagnose names the identity from its token's claims and never returns the token itself.
    [Fact]
    public async Task Diagnose_names_the_identity_from_its_token_and_never_returns_the_token()
    {
        var host = Host(credential: new JwtCredential(new JsonObject { ["appid"] = "mi-app", ["oid"] = "mi-object", ["aud"] = "https://api.kusto.windows.net" }));

        var report = await host.EntryPoints.DiagnoseAsync(CancellationToken.None);

        Assert.Equal("mi-app", report["kustoTokenClaims"]!["appid"]!.GetValue<string>());
        Assert.Null(report["kustoTokenClaims"]!["azp"]);
        Assert.DoesNotContain(JwtCredential.Signature, report.ToJsonString());
    }

    // ---- helpers ----

    private static JsonObject Finding(string question, string finding, double score = 1, int rank = 1)
        => new() { ["question"] = question, ["finding"] = finding, ["score"] = score, ["rank"] = rank };

    private static JsonObject Wire(string prompt) => new()
    {
        ["prompt"] = prompt,
        ["channel"] = "windows",
        ["turnId"] = "turn-9",
        ["findings"] = "[]",
        ["timeZone"] = "America/Chicago",
        ["userId"] = User,
    };

    private sealed record EnrichHost(EnrichEntryPoints EntryPoints, RoutedKustoScript Kusto, ScriptedFoundry Foundry);

    private static EnrichHost Host(int foundryStatus = 200, bool unreachable = false, TokenCredential? credential = null, ConcurrentQueue<byte[]>? sent = null, PromptsKept? promptsKept = null, bool keeps = false, bool refuses = false)
    {
        var kusto = new RoutedKustoScript();
        var foundry = new ScriptedFoundry(text => text == "frog" ? [0.5] : [0.125, -0.25, 0.5], foundryStatus);
        if (unreachable)
        {
            kusto.Throw(_ => true, new HttpRequestException("Connection refused"));
        }
        else
        {
            // enrich_prompt's reads, each by what it is: the words, the settings, the user's turns and the pile; the cache answers nothing, so every text is embedded.
            kusto.Reply(csl => csl.Contains("parse_nouns(Texts)", StringComparison.Ordinal), 200, RoutedKustoScript.Frames(["Noun"], [["frog"]]));
            kusto.Reply(csl => csl.Contains("parse_locations(Texts)", StringComparison.Ordinal), 200, RoutedKustoScript.Frames(["Name", "Location"], []));
            kusto.Reply(csl => csl.Contains("print Bar = ", StringComparison.Ordinal), 200,
                RoutedKustoScript.Frames(["Bar", "Cap"], [[0.5, 5]]));
            kusto.Reply(csl => csl.Contains("let Again = Said", StringComparison.Ordinal), 200, RoutedKustoScript.Frames(
                ["TurnId", "Timestamp", "Prompt", "Response"],
                [["past-1", "2026-10-10T18:00:00Z", "A frog visited", "I remember it"]]));
            kusto.Reply(csl => csl == "print Ready = 1", 200, RoutedKustoScript.Frames(["Ready"], [[1]]));
        }

        var client = new NonRetryingKustoClient(new HttpClient(kusto), credential ?? new ScopeEchoCredential(), KustoUri, "evededb");
        var embed = foundry.Embed(credential ?? new ScopeEchoCredential());
        Func<IReadOnlyList<byte[]>, CancellationToken, Task> send = (records, _) =>
        {
            foreach (var record in records)
                sent?.Enqueue(record);
            return refuses ? Task.FromException(new InvalidOperationException("the hub was busy")) : Task.CompletedTask;
        };
        return new EnrichHost(new EnrichEntryPoints(client, embed, send, () => new DateTime(2026, 10, 2, 12, 0, 0, DateTimeKind.Utc), () => "log-1", promptsKept, _ => Task.FromResult(keeps)), kusto, foundry);
    }

    // Data Explorer as enrich_prompt's steps read it, each query answered by what it contains rather than by its turn, since the embedding and the
    // packing run in parallel.
    private sealed class ScriptedKusto
    {
        public List<JsonObject> Instructions { get; init; } = [];
        public JsonNode? Embedding { get; init; } = new JsonArray(0.125, -0.25, 0.5);
        public string EmbeddingError { get; init; } = "";
        public List<(string Noun, string Kind, JsonNode? Vector)> Words { get; init; } = [];
        public List<JsonObject> Said { get; init; } = [];
        public int ThroughNodes { get; init; }
        public ConcurrentQueue<string> Queries { get; } = new();
        public ConcurrentQueue<string> Embedded { get; } = new();
        public List<(string Text, JsonNode Vector)> Cached { get; init; } = [];
        public List<JsonObject> Asked { get; init; } = [];
        public List<JsonObject> Waiting { get; init; } = [];
        public bool WaitingRefused { get; init; }

        // embed_text as Enrich calls it: a word scripted in Words gets its vector, anything else is the prompt and gets Embedding.
        public Task<IReadOnlyList<TextEmbedding>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            foreach (var text in texts)
                Embedded.Enqueue(text);
            static TextEmbedding Of(JsonNode? vector, string error)
                => vector is JsonArray { Count: > 0 } values ? new(values.Select(value => value!.GetValue<double>()).ToList(), string.Empty) : new(null, error);
            IReadOnlyList<TextEmbedding> embedded = texts.Select(text => Words.Any(word => word.Noun == text)
                ? Of(Words.First(word => word.Noun == text).Vector, string.Empty)
                : Of(Embedding, EmbeddingError)).ToList();
            return Task.FromResult(embedded);
        }

        public Task<IReadOnlyList<JsonObject>> QueryAsync(string query, CancellationToken cancellationToken)
        {
            Queries.Enqueue(query);
            if (WaitingRefused && query.Contains("WaitingTitle", StringComparison.Ordinal))
                throw new HttpRequestException("Connection refused");
            IReadOnlyList<JsonObject> rows =
                query.Contains("AskedAt", StringComparison.Ordinal) ? Copy(Asked) :
                query.Contains("WaitingTitle", StringComparison.Ordinal) ? Copy(Waiting) :
                query.StartsWith(maas.Data.TextCache.CheckFunction + "(", StringComparison.Ordinal)
                    ? Cached.Select(cached => new JsonObject { ["Text"] = cached.Text, ["Embedding"] = cached.Vector.DeepClone() }).ToList()
                : query.Contains("parse_nouns(Texts)", StringComparison.Ordinal)
                    ? Words.Where(word => word.Kind != maas.Data.TranscriptEntities.LocationKind).Select(word => new JsonObject { ["Noun"] = word.Noun }).ToList()
                : query.Contains("parse_locations(Texts)", StringComparison.Ordinal)
                    ? Words.Where(word => word.Kind == maas.Data.TranscriptEntities.LocationKind).Select(word => new JsonObject { ["Name"] = word.Noun, ["Location"] = "" }).ToList()
                : query.Contains("print Bar = ", StringComparison.Ordinal)
                    ? [new JsonObject { ["Bar"] = 0.5, ["Cap"] = 5, ["ThroughNodes"] = ThroughNodes }]
                : query.Contains("let Near", StringComparison.Ordinal) ? [new() { [maas.Data.NodeRecall.PathColumn] = new JsonArray("node", "frog", 1, 0, new JsonArray("|frog"), 0.91, 0.1) }]
                : query.Contains("let Again = Said", StringComparison.Ordinal) ? Copy(Said)
                : query.StartsWith(maas.Data.InstructionTable.ActiveQuery, StringComparison.Ordinal) ? Copy(Instructions)
                : [];
            return Task.FromResult(rows);
        }

        public string Query(string marker)
        {
            var found = Queries.Where(query => query.Contains(marker, StringComparison.Ordinal)).ToList();
            Assert.Single(found);
            return found[0];
        }

        public int Count(string marker) => Queries.Count(query => query.Contains(marker, StringComparison.Ordinal));

        private static IReadOnlyList<JsonObject> Copy(List<JsonObject> rows) => rows.Select(row => row.DeepClone().AsObject()).ToList();
    }

    private static JsonObject SaidRow(string turnId, string timestamp = "2026-10-10T18:00:00Z", string prompt = "", string response = "")
        => new() { ["TurnId"] = turnId, ["Timestamp"] = timestamp, ["Prompt"] = prompt, ["Response"] = response };

    // What enrich_prompt packed is kept for a named person as one packedprompt record; no person, nothing packed or a failed send keeps nothing and,
    // for the failure, says why.
    [Theory]
    [InlineData("ash", "packed", false, 1, false)] // a person and a Packed Prompt: one record
    [InlineData("", "packed", false, 0, false)] // no one named: nothing kept, since nothing is anyone's
    [InlineData("ash", "", false, 0, false)] // nothing packed: nothing kept
    [InlineData("ash", "packed", true, 0, true)] // the hub refuses: the reason comes back
    public async Task EnrichPromptKeepsWhatItPackedForThePerson(string userId, string packedPrompt, bool refuse, int kept, bool failed)
    {
        var sent = new List<JsonNode>();
        Task Send(IReadOnlyList<byte[]> records, CancellationToken token)
        {
            if (refuse)
                throw new InvalidOperationException("refused");
            sent.AddRange(records.Select(record => JsonNode.Parse(Encoding.UTF8.GetString(record))!));
            return Task.CompletedTask;
        }

        string? error = await EnrichEntryPoints.RecordPackedPromptAsync(Send, userId, " my dogs ", packedPrompt, DateTimeOffset.UnixEpoch, CancellationToken.None);

        Assert.Equal(kept, sent.Count);
        Assert.Equal(failed, error is not null);
        Assert.All(sent, record => Assert.Equal((maas.Data.SendEvent.PackedPromptKind, "my dogs", "ash"),
            (record[maas.Data.SendEvent.RecordKindField]!.GetValue<string>(), record["Prompt"]!.GetValue<string>(), record["UserId"]!.GetValue<string>())));
    }

}

// Data Explorer for the function cores, answering each request by its csl rather than its position, since Enrich's chains run in parallel.
// correct_prompt's pure pieces: which words it may change, how a change lands, and which suggestions it keeps.
public sealed class CorrectPromptTests
{
    [Theory]
    [InlineData("teh dog barked", "teh,dog,barked")] // lower-case words of three letters or more are the candidates
    [InlineData("Blu and Anz ran", "and,ran")] // a capitalized word is a name and is never changed
    [InlineData("I don't go", "")] // a contraction's halves and a two-letter word are left alone
    [InlineData("mail me at someone@example.com or example.org/path", "mail")] // an address, a domain or a path is not a word
    [InlineData("abc123 x2 rex rex", "rex")] // a word beside digits is a code, and a word said twice is one candidate
    public void CandidatesAreTheLowerCaseWordsStandingAlone(string text, string expected)
        => Assert.Equal(expected, string.Join(",", CorrectPrompt.Candidates(text)));

    // A fix lands where the word stood, the sentence's capitals and punctuation untouched, and a word inside a longer one is not touched.
    [Fact]
    public void ApplyReplacesOnlyWholeWords()
        => Assert.Equal("Where did the dog go? the dogs, the.",
            CorrectPrompt.Apply("Where did teh dgo go? teh dogs, teh.", new Dictionary<string, string> { ["teh"] = "the", ["dgo"] = "dog" }));

    // Only a different word at a distance is a fix; no suggestion, or the word itself, leaves it as typed.
    [Fact]
    public void SuggestKeepsOnlyARealChange()
    {
        var fixes = CorrectPrompt.Suggest(["teh", "zzqx", "frog"], word => word switch
        {
            "teh" => ("the", 1),
            "frog" => ("frog", 0),
            _ => (null, 0),
        });
        Assert.Equal(new Dictionary<string, string> { ["teh"] = "the" }, fixes);
    }

    // A word typed twice in a row is said once, its first spelling kept; a word English says twice on purpose, or a word inside another, stays.
    [Theory]
    [InlineData("It it takes us", "It takes us", "It it")]      // a doubled word: said once
    [InlineData("I know that that works", "I know that that works", "")] // that that is English
    [InlineData("the theme is there", "the theme is there", "")] // a word that begins the next is not doubled
    [InlineData("go\ngo home", "go home", "go\ngo")]           // a doubled word across a line break
    public void RemoveDoubledWords_SaysEachOnce(string text, string expected, string typed)
    {
        var (undoubled, fixes) = CorrectPrompt.RemoveDoubledWords(text);
        Assert.Equal(expected, undoubled);
        Assert.Equal(typed, string.Join(",", fixes.Keys));
    }

    [Theory]
    [InlineData("teh", 1)] // a short word moves one letter, since two would reach too many other words
    [InlineData("recieve", 2)] // a longer word may move two
    public void ALongerWordMayMoveFurther(string word, int expected)
        => Assert.Equal(expected, CorrectPrompt.MaxDistance(word));

    // A run-together word is split only into common words with every letter kept; anything less leaves the word to the spelling fix.
    [Theory]
    [InlineData("thedog", "the dog", "the dog")]       // two common words: split
    [InlineData("iwalkedthedog", "i walked the dog", "i walked the dog")] // i and a stand alone as words
    [InlineData("dogg", "dog g", null)]                // too short to be two words
    [InlineData("thedgo", "the dgo", null)]            // a part no dictionary holds: not a split
    [InlineData("thedog", "the dig", null)]            // letters changed: a correction, not a split
    [InlineData("doggos", "doggos", null)]             // one word: nothing to split
    [InlineData("xthedog", "x the dog", null)]         // a lone letter other than a or i is a fragment
    [InlineData("becuase", "be cu a se", null)]        // mostly short pieces: a misspelling, not words run together
    public void Split_KeepsOnlyCommonWordsWithEveryLetter(string word, string segmented, string? expected)
    {
        var common = new HashSet<string> { "the", "dog", "walked", "i", "x", "g", "dig", "be", "cu", "a", "se" };
        Assert.Equal(expected, CorrectPrompt.Split(word, segmented, common.Contains));
    }

    // A word that splits into common words takes the split before any one-word suggestion.
    [Fact]
    public void Suggest_PrefersASplitToASpellingFix()
    {
        var fixes = CorrectPrompt.Suggest(["thedog", "teh"], _ => ("the", 1), word => word == "thedog" ? "the dog" : null);
        Assert.Equal("the dog", fixes["thedog"]);
        Assert.Equal("the", fixes["teh"]);
    }

    // A name the person's own turns write with a capital stays as typed in lower case; without a person, the same word is a misspelling.
    [Theory]
    [InlineData("person-1", "the blu dog")] // the person's own name, typed in lower case: kept
    [InlineData("", "the blue dog")]        // no person, so no names of theirs: fixed to the common word
    public async Task CorrectAsync_KeepsThePersonsOwnNames(string userId, string expected)
    {
        Task<IReadOnlyList<JsonObject>> Kusto(string query, CancellationToken _)
        {
            IReadOnlyList<JsonObject> rows = query == CorrectPrompt.DictionaryQuery
                ? [new() { ["Word"] = "the", ["Count"] = 1000 }, new() { ["Word"] = "blue", ["Count"] = 100 }, new() { ["Word"] = "dog", ["Count"] = 100 }]
                : query.StartsWith("let Said", StringComparison.Ordinal) ? [new() { ["Known"] = "blu" }] : [];
            return Task.FromResult(rows);
        }
        var (corrected, _, error, _) = await CorrectPrompt.CorrectAsync("the blu dog", Kusto, CancellationToken.None, userId, new CorrectPrompt.SpellingDictionary());
        Assert.Null(error);
        Assert.Equal(expected, corrected);
    }

    // A dictionary still loading holds up only a prompt that needs it: words the lexicons hold are answered at once, a misspelling waits and is fixed.
    [Theory]
    [InlineData("the dog barked", "the dog barked", false)] // every word is one a lexicon holds: no wait
    [InlineData("teh dog barked", "the dog barked", true)]  // a word none holds: waits for the dictionary that mends it
    public async Task CorrectAsync_WaitsForTheDictionaryOnlyForAMisspelling(string text, string expected, bool waits)
    {
        var words = new TaskCompletionSource<IReadOnlyList<JsonObject>>();
        int loads = 0;
        Task<IReadOnlyList<JsonObject>> Kusto(string query, CancellationToken _)
        {
            if (query != CorrectPrompt.DictionaryQuery)
                return Task.FromResult<IReadOnlyList<JsonObject>>(new[] { "the", "dog", "barked" }.Where(word => query.Contains($"'{word}'") || query.Contains($"\"{word}\""))
                    .Select(word => new JsonObject { ["Known"] = word }).ToList());
            Interlocked.Increment(ref loads);
            return words.Task;
        }
        var dictionary = new CorrectPrompt.SpellingDictionary();
        var correcting = CorrectPrompt.CorrectAsync(text, Kusto, CancellationToken.None, dictionary: dictionary);
        if (waits)
            Assert.False(correcting.IsCompleted);
        else
            Assert.Equal(expected, (await correcting.WaitAsync(TimeSpan.FromSeconds(10))).Corrected);

        words.SetResult([new() { ["Word"] = "the", ["Count"] = 1000 }, new() { ["Word"] = "dog", ["Count"] = 100 }, new() { ["Word"] = "barked", ["Count"] = 10 }]);
        Assert.Equal(expected, (await correcting.WaitAsync(TimeSpan.FromSeconds(10))).Corrected);
        await dictionary.LoadAsync(Kusto);
        Assert.Equal(1, loads);
    }

    // A load that failed is not kept, so the next prompt with a misspelling tries it again rather than going uncorrected until the worker restarts.
    [Fact]
    public async Task CorrectAsync_TriesAFailedDictionaryAgain()
    {
        int loads = 0;
        Task<IReadOnlyList<JsonObject>> Kusto(string query, CancellationToken _)
            => query != CorrectPrompt.DictionaryQuery ? Task.FromResult<IReadOnlyList<JsonObject>>([])
                : Interlocked.Increment(ref loads) == 1 ? Task.FromException<IReadOnlyList<JsonObject>>(new HttpRequestException("busy"))
                : Task.FromResult<IReadOnlyList<JsonObject>>([new() { ["Word"] = "the", ["Count"] = 1000 }]);
        var dictionary = new CorrectPrompt.SpellingDictionary();
        var first = await CorrectPrompt.CorrectAsync("teh", Kusto, CancellationToken.None, dictionary: dictionary);
        Assert.Equal(("teh", "busy"), (first.Corrected, first.Error));
        Assert.Equal("the", (await CorrectPrompt.CorrectAsync("teh", Kusto, CancellationToken.None, dictionary: dictionary)).Corrected);
    }

    // Each name asked about is a clause of its own over the person's turns, so a pasted page must not make a query of hundreds.
    [Theory]
    [InlineData("", 1, false)]         // no person: no query
    [InlineData("person-1", 0, false)] // nothing to ask about: no query
    [InlineData("person-1", 25, true)] // a prompt of many unknown words asks about no more than the cap
    public void OwnNamesQuery_AsksOnlyForAPersonAndAtMostTheCap(string userId, int words, bool asks)
    {
        var asked = Enumerable.Range(0, words).Select(index => "word" + (char)('a' + index)).ToList();
        string? query = CorrectPrompt.OwnNamesQuery(asked, userId);
        Assert.Equal(asks, query is not null);
        if (query is not null)
            Assert.Equal(CorrectPrompt.MostOwnNames, query.Split("(Said |").Length - 1);
    }

    // A word in the person's dictionary stays as typed and is one of the prompt's nouns, one kept for another reason is not made a noun by it, and a
    // misspelling beside them is still mended.
    [Fact]
    public async Task CorrectAsync_KeepsTheWordsOfThePersonsDictionaryAndSaysWhich()
    {
        Task<IReadOnlyList<JsonObject>> Kusto(string query, CancellationToken _)
        {
            IReadOnlyList<JsonObject> rows = query == CorrectPrompt.DictionaryQuery
                ? [new() { ["Word"] = "that", ["Count"] = 1000 }, new() { ["Word"] = "chapter", ["Count"] = 100 }, new() { ["Word"] = "blue", ["Count"] = 100 }]
                : query.StartsWith("let Said", StringComparison.Ordinal) ? [new() { ["Known"] = "rchapter", ["Own"] = true }, new() { ["Known"] = "blu", ["Own"] = null }] : [];
            return Task.FromResult(rows);
        }
        var (corrected, fixes, error, own) = await CorrectPrompt.CorrectAsync("taht rchapter blu", Kusto, CancellationToken.None, "person-1", new CorrectPrompt.SpellingDictionary());
        Assert.Null(error);
        Assert.Equal("that rchapter blu", corrected);
        Assert.Equal(["taht"], fixes.Keys);
        Assert.Equal(["rchapter"], own);
    }
}

internal sealed class RoutedKustoScript : HttpMessageHandler
{
    private readonly List<(Func<string, bool> Match, Func<HttpResponseMessage> Answer)> _routes = [];
    private readonly object _gate = new();
    private readonly SentRequests _sent = new();

    public IReadOnlyList<FunctionHttpRequest> Sent => _sent.All;

    public IEnumerable<string> Csl => Sent.Select(request => JsonNode.Parse(request.Body)!["csl"]!.GetValue<string>());

    public RoutedKustoScript Reply(Func<string, bool> match, int status, string body)
    {
        _routes.Add((match, () => new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8) }));
        return this;
    }

    public RoutedKustoScript Throw(Func<string, bool> match, Exception exception)
    {
        _routes.Add((match, () => throw exception));
        return this;
    }

    // A v2 frame list holding one PrimaryResult table.
    public static string Frames(string[] columns, JsonNode?[][] rows)
        => new JsonArray(
            new JsonObject { ["FrameType"] = "DataSetHeader" },
            new JsonObject
            {
                ["FrameType"] = "DataTable",
                ["TableKind"] = "PrimaryResult",
                ["Columns"] = new JsonArray(columns.Select(column => (JsonNode?)new JsonObject { ["ColumnName"] = column }).ToArray()),
                ["Rows"] = new JsonArray(rows.Select(row => (JsonNode?)new JsonArray(row.Select(value => value?.DeepClone()).ToArray())).ToArray()),
            }).ToJsonString();

    // A v1 response, the shape /v1/rest/query answers in.
    public static string Tables(string[] columns, JsonNode?[][] rows)
        => new JsonObject
        {
            ["Tables"] = new JsonArray(new JsonObject
            {
                ["TableName"] = "Table_0",
                ["Columns"] = new JsonArray(columns.Select(column => (JsonNode?)new JsonObject { ["ColumnName"] = column }).ToArray()),
                ["Rows"] = new JsonArray(rows.Select(row => (JsonNode?)new JsonArray(row.Select(value => value?.DeepClone()).ToArray())).ToArray()),
            }),
        }.ToJsonString();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.ToDictionary(header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase);
        string csl = JsonNode.Parse(body)?["csl"]?.GetValue<string>() ?? string.Empty;

        Func<HttpResponseMessage>? answer;
        lock (_gate)
        {
            _sent.Add(new FunctionHttpRequest(request.Method.Method, request.RequestUri!.ToString(), headers, body));
            answer = _routes.FirstOrDefault(route => route.Match(csl)).Answer;
        }

        return answer is null
            ? throw new InvalidOperationException("The code sent a query the test did not script: " + csl)
            : answer();
    }
}

// Foundry's embeddings route as embed_text calls it: each input's vector by its index, a refusal for them all, or a fault.
internal sealed class ScriptedFoundry : HttpMessageHandler
{
    public const string Uri = "https://evefoundry.cognitiveservices.azure.com/openai/deployments/text-embedding-3-large/embeddings?api-version=2024-06-01";

    private readonly Func<string, double[]?> _vector;
    private readonly int _status;
    private readonly Exception? _fault;

    public ScriptedFoundry(Func<string, double[]?>? vector = null, int status = 200, Exception? fault = null)
    {
        _vector = vector ?? (_ => [0.125, -0.25, 0.5]);
        _status = status;
        _fault = fault;
    }

    private readonly SentRequests _sent = new();

    public IReadOnlyList<FunctionHttpRequest> Sent => _sent.All;

    public IEnumerable<string> Inputs => Sent.SelectMany(request => JsonNode.Parse(request.Body)!["input"]!.AsArray().Select(input => input!.GetValue<string>()));

    public EmbedTexts Embed(TokenCredential? credential = null) => new EmbedTexts(new EmbedText(new HttpClient(this), credential ?? new ScopeEchoCredential(), Uri).EmbedAsync);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.ToDictionary(header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase);
        _sent.Add(new FunctionHttpRequest(request.Method.Method, request.RequestUri!.ToString(), headers, body));
        if (_fault is not null)
            throw _fault;
        if (_status != 200)
            return new HttpResponseMessage((HttpStatusCode)_status) { Content = new StringContent("""{"error":{"message":"Principal is not authorized"}}""", Encoding.UTF8) };

        var inputs = JsonNode.Parse(body)!["input"]!.AsArray().Select(input => input!.GetValue<string>()).ToArray();
        var data = new JsonArray();
        for (int index = 0; index < inputs.Length; index++)
            if (_vector(inputs[index]) is { } vector)
                data.Add(new JsonObject { ["index"] = index, ["embedding"] = new JsonArray(vector.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()) });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["data"] = data }.ToJsonString(), Encoding.UTF8) };
    }
}

// A managed identity whose token is a real three-part JWT, so a diagnosis can decode its claims.
internal sealed class JwtCredential : TokenCredential
{
    public const string Signature = "not-a-real-signature";

    private readonly string _token;

    public JwtCredential(JsonObject claims)
    {
        static string Segment(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        _token = Segment("""{"alg":"none"}""") + "." + Segment(claims.ToJsonString()) + "." + Signature;
    }

    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
        => new(_token, DateTimeOffset.UtcNow.AddHours(1));

    public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
        => new(GetToken(requestContext, cancellationToken));
}
