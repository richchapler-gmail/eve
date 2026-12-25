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

    // ---- reading fnPack's choice ----

    // Enrich keeps no more of fnPack's closest turns than fnPack returns, and falls back to the same settings fnPack chose with.
    [Fact]
    public void EnrichReadsFnPacksTurnsAndFallsBackToTheSameSettings()
    {
        Assert.True(maas.Data.PackFunction.MeaningShown >= EnrichPrompt.MaxSimilarCandidates);
        var empty = EnrichPrompt.ReadPack([]);
        Assert.Equal((maas.Data.RecallSimilarity.Default, maas.Data.RecallPackedTurns.Default, maas.Data.RecallEveWeight.Default),
            (empty.Threshold, empty.Cap, empty.EveWeight));
    }

    // The record says how many turns before fnPack walked back, as fnPack read the setting, and Packing's default when fnPack did not say.
    [Theory]
    [InlineData(1, 1)] // fnPack's own Before
    [InlineData(null, maas.Data.RecallPrecedingTurns.Default)] // an fnPack that does not yet write it
    public void The_record_says_how_many_turns_before_fnpack_packed(int? before, int expected)
    {
        var row = Pack("packed", "t1", order: 1, similarity: 0.6);
        row["Before"] = before;

        Assert.Equal(expected, EnrichPrompt.ReadPack([row]).TurnsBefore);
    }

    // A packed turn keeps fnPack's ranking of it: Hits, Score By Sentence and each word's best score with its pair.
    [Fact]
    public void A_packed_turn_keeps_how_fnpack_ranked_it()
    {
        var row = Pack("packed", "t1", order: 1, similarity: 1.0, noun: "maria");
        row["Hits"] = 1;
        row["SentenceSimilarity"] = 0.405;
        row["Terms"] = new JsonArray(
            new JsonObject { ["Word"] = "maria", ["Similarity"] = 1.0, ["Match"] = "Noun>Noun" },
            new JsonObject { ["Word"] = "european", ["Similarity"] = 0.312, ["Match"] = "Location>Sentence" });

        var turn = EnrichPrompt.ReadPack([row]).Packed[0];

        Assert.Equal(1, turn["hits"]!.GetValue<int>());
        Assert.Equal(0.405, turn["sentenceSimilarity"]!.GetValue<double>());
        Assert.Equal("european Location>Sentence 0.312", $"{turn["terms"]![1]!["word"]} {turn["terms"]![1]!["match"]} {turn["terms"]![1]!["similarity"]}");
    }

    // A packed turn keeps the Word Sum fnPack ranked it by, and each word's share of turns and the weight that share gives it.
    [Fact]
    public void A_packed_turn_keeps_its_word_sum_and_each_words_weight()
    {
        var row = Pack("packed", "t1", order: 1, similarity: 1.0, noun: "european");
        row["WordSum"] = 1.0538;
        row["Terms"] = new JsonArray(new JsonObject { ["Word"] = "european", ["Similarity"] = 1.0, ["Match"] = "Location>Within", ["Share"] = 0.96, ["Weight"] = 1.041667 });

        var turn = EnrichPrompt.ReadPack([row]).Packed[0];

        Assert.Equal(1.0538, turn["wordSum"]!.GetValue<double>());
        Assert.Equal(0.96, turn["terms"]![0]!["share"]!.GetValue<double>());
        Assert.Equal(1.041667, turn["terms"]![0]!["weight"]!.GetValue<double>());
    }

    // A packed transcript is packed whole, however long, so the model reads what was said rather than its first 400 characters.
    [Fact]
    public void A_packed_transcript_is_packed_whole()
    {
        string text = new('x', 401);

        var turn = EnrichPrompt.ReadPack([Pack("packed", "past", order: 1, similarity: 0.6, prompt: text, response: text)]).Packed[0];
        Assert.Equal(text, turn["prompt"]!.GetValue<string>());
        Assert.Equal(text, turn["response"]!.GetValue<string>());
    }

    // ---- ranking in C# ----

    private static maas.Data.SaidTurn Turn(string id, int minute, string previous = "")
        => new(id, new DateTimeOffset(2026, 10, 10, 18, minute, 0, TimeSpan.Zero), $"2026-10-10T18:{minute:00}:00Z", "c1", previous, id + " said", id + " heard", true);

    private static List<JsonObject> Ranked(IReadOnlyList<maas.Data.SaidTurn> said, IReadOnlyList<maas.Data.PileScore> pile, int cap = 5, int before = 0,
        IReadOnlyList<(string, string, string)>? within = null, double rarityBar = 0.9, double deviations = 0)
        => maas.Data.RankTurns.Rank(new maas.Data.RankInputs([], ["maria", "european"], said, pile, within ?? [], [("european", "europe")], [],
            new maas.Data.RankSettings(0.3, cap, 1.0, before, rarityBar, deviations)));

    // A noun counts as much as the lexicons agree it is one: a word one lexicon in five calls a noun weighs a fifth of one all five do, on a
    // transcript and on a chunk alike; a word with no share counts whole.
    [Fact]
    public void A_noun_counts_as_much_as_the_lexicons_agree()
    {
        var pile = new List<maas.Data.PileScore> { new("t1", "Noun>Noun", "maria", "maria", 1.0, null, null), new("t1", "Noun>Noun", "european", "europe", 1.0, null, null) };
        var inputs = new maas.Data.RankInputs([], ["maria", "european"], [Turn("t1", 1)], pile, [], [], [], new maas.Data.RankSettings(0.3, 5, 1.0, 0))
        {
            NounShares = new Dictionary<string, double> { ["maria"] = 0.2 },
        };

        var terms = maas.Data.RankTurns.Rank(inputs).First(row => row["TurnId"]?.ToString() == "t1")["Terms"]!.AsArray().OfType<JsonObject>()
            .ToDictionary(term => term["Word"]!.GetValue<string>(), term => term["Weight"]!.GetValue<double>());
        var chunkWeights = maas.Data.RecallList.ChunkWeights([], ["maria", "european"], 0.9, new Dictionary<string, double> { ["maria"] = 0.2 });

        Assert.Equal(0.2, terms["maria"] / terms["european"], 6);
        Assert.Equal(0.2, chunkWeights["maria"] / chunkWeights["european"], 6);
    }

    // The record's defaults are Packing's defaults, so a caller that names neither ranks as a turn with nothing saved does.
    [Fact]
    public void The_rank_settings_defaults_are_the_saved_settings_defaults()
    {
        var settings = new maas.Data.RankSettings(0.3, 5, 1.0, 0);

        Assert.Equal(maas.Data.RecallRankSetting.RarityBar.Default, settings.RarityBar);
        Assert.Equal(0, settings.PackDeviations);
    }

    // A word's weight counts only the turns it is found in at the rarity bar, so a word every turn holds loosely but one turn holds exactly
    // weighs as rare; at the pack bar it would be in every turn and weigh the same as any other.
    [Theory]
    [InlineData(0.9, 50.0)]  // near-exact: found in one of the two turns
    [InlineData(0.3, 100.0)] // the pack bar: found in both
    public void A_words_share_counts_turns_at_the_rarity_bar(double rarityBar, double share)
    {
        var said = new[] { Turn("a", 1), Turn("b", 2) };
        var pile = new[] { new maas.Data.PileScore("a", "Noun>Noun", "maria", "maria", 1.0, 1.0, null), new maas.Data.PileScore("b", "Noun>Noun", "maria", "mary", 0.5, 0.5, null) };

        var rows = Ranked(said, pile, rarityBar: rarityBar);

        Assert.Equal(share, rows.First(row => row["TurnId"]?.GetValue<string>() == "a")["Terms"]![0]!["Share"]!.GetValue<double>());
    }

    // Above zero deviations a turn that cleared the similarity bar is still not packed when its Word Sum is under the mean plus that spread.
    [Theory]
    [InlineData(0.0, new[] { "packed", "packed" })]     // none: the cap alone decides
    [InlineData(0.5, new[] { "packed", "not picked" })] // the weaker turn stands under the line
    public void A_turn_under_the_deviation_line_is_not_packed(double deviations, string[] outcomes)
    {
        var said = new[] { Turn("a", 1), Turn("b", 2) };
        var pile = new[] { new maas.Data.PileScore("a", "Noun>Noun", "maria", "maria", 0.9, 0.9, null), new maas.Data.PileScore("b", "Noun>Noun", "maria", "maria", 0.5, 0.5, null) };

        var rows = Ranked(said, pile, deviations: deviations);

        Assert.Equal(outcomes, rows.Select(row => row["Outcome"]!.GetValue<string>()).ToArray());
    }

    // The line is the mean plus that many population standard deviations of the Word Sums.
    [Fact]
    public void The_pack_line_is_the_mean_plus_the_deviations()
        => Assert.Equal(3.0, maas.Data.RankTurns.PackLine([1.0, 3.0], 1.0));

    // A word found in most turns counts for little and a rare one decides, so the turn that names a place in Europe outranks the turns that
    // only name Maria, though both match one word perfectly.
    [Fact]
    public void The_rare_words_turn_outranks_the_common_words_turns()
    {
        var said = new[] { Turn("spain", 1), Turn("maria-1", 2), Turn("maria-2", 3) };
        var pile = new[]
        {
            new maas.Data.PileScore("maria-1", "Noun>Noun", "maria", "maria", 1.0, 1.0, null),
            new maas.Data.PileScore("maria-2", "Noun>Noun", "maria", "maria", 1.0, 1.0, null),
            new maas.Data.PileScore("spain", "Noun>Noun", "maria", "she", 0.29, 0.29, null),
        };

        var rows = Ranked(said, pile, within: [("spain", "spain", "europe")]);

        Assert.Equal("spain", rows.First(row => row["Outcome"]!.GetValue<string>() == "packed")["TurnId"]!.GetValue<string>());
        Assert.Equal(1, rows.Single(row => row["TurnId"]?.GetValue<string>() == "spain")["MeaningRank"]!.GetValue<int>());
    }

    // Past the cap a picked turn is cut, not packed, and says so.
    [Fact]
    public void A_turn_past_the_cap_is_cut()
    {
        var said = new[] { Turn("a", 1), Turn("b", 2) };
        var pile = new[] { new maas.Data.PileScore("a", "Noun>Noun", "maria", "maria", 0.9, 0.9, null), new maas.Data.PileScore("b", "Noun>Noun", "maria", "maria", 0.8, 0.8, null) };

        var rows = Ranked(said, pile, cap: 1);

        Assert.Equal(["packed", "cut"], rows.Select(row => row["Outcome"]!.GetValue<string>()).ToArray());
        Assert.StartsWith("cut, picked 2 with a cap of 1", rows[1]["Reason"]!.GetValue<string>());
    }

    // A packed turn brings the turns before it, by the turn it recorded following or else the one before it in its conversation.
    [Theory]
    [InlineData("", "two")]     // no turn recorded: the latest earlier one in the conversation
    [InlineData("one", "one")] // the turn it recorded following, though another came between
    public void The_turn_before_is_the_recorded_one_or_the_one_before_it(string previous, string expected)
    {
        var said = new[] { Turn("one", 1), Turn("two", 2), Turn("three", 3, previous) }.ToDictionary(turn => turn.TurnId);

        Assert.Equal([(expected, 1)], maas.Data.RankTurns.WalkBack("three", said, 1));
    }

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
    {
        var turn = new JsonObject { ["dateTime"] = "2026-10-13T00:27:27.5147925Z", ["prompt"] = "A frog", ["response"] = "I remember it" };

        Assert.Contains("#1, Transcript (202610130027): you: A frog", EnrichPrompt.PackPrompt("Ask", [turn], timeZone: zone));
    }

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
        var findings = new JsonObject?[]
        {
            Finding("when, said", "2026-10-12 14:00"),
            Finding("when, happens", "Mon 2026-10-19 09:00"),
        };
        var turn = new JsonObject
        {
            ["turnId"] = "old-1",
            ["timestamp"] = "2026-10-10T18:00:00Z",
            ["dateTime"] = "2026-10-10T18:00:00Z",
            ["score"] = 2,
            ["sharedNouns"] = new JsonArray("frog", "moose"),
            ["prompt"] = "A frog and moose",
            ["response"] = "They were in the yard",
        };

        Assert.Equal(
            maas.Data.PackedMemories.Header + "\n\n" + "#1, Transcript (202610101800): you: A frog and moose\neve: They were in the yard\n\n"
                + "**when**: 2026-10-12 14:00\n**when, happens**: Mon 2026-10-19 09:00\n\nAsk",
            EnrichPrompt.PackPrompt("Ask", [turn], findings));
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
    [InlineData(true, false, "Where we are, to read the prompt by and not to bring up:\neve last asked, 2026-12-24 07:02: Three ideas are waiting. Build all three?\nWaiting on them: Buy the battery\n\n", "a person's prompt")]
    [InlineData(true, true, "Where we are, to read the prompt by and not to bring up:\neve last asked, 2026-12-24 07:02: Three ideas are waiting. Build all three?\n\n", "the queue cannot be read")]
    [InlineData(false, false, "", "a trial or a scheduled run")]
    public async Task Enrich_prompt_opens_with_where_we_are(bool asked, bool refused, string note, string equivalenceClass)
    {
        var kusto = new ScriptedKusto
        {
            Asked = [new JsonObject { ["AskedAt"] = "2026-12-24T13:04:00Z", ["Response"] = "Done." }, new JsonObject { ["AskedAt"] = "2026-12-24T13:02:00Z", ["Response"] = "All live.\n\nThree ideas are waiting. **Build all three?**" }],
            Waiting = [new JsonObject { ["WaitingTitle"] = "Buy the battery", ["Description"] = "" }],
            WaitingRefused = refused,
        };

        var shown = await EnrichEntryPoints.EnrichPromptCoreAsync("Yes.", kusto.QueryAsync, CancellationToken.None, kusto.EmbedAsync, userId: User, timeZone: "America/Chicago", whereWeAre: asked);

        string packed = shown["enrichedPrompt"]!.GetValue<string>();
        Assert.True(note.Length == 0 ? !packed.Contains(maas.Data.WhereWeAre.Opening, StringComparison.Ordinal) : packed.StartsWith(note, StringComparison.Ordinal), equivalenceClass + ": " + packed);
        Assert.EndsWith("Yes.", packed, StringComparison.Ordinal);
        Assert.True(refused == EnrichEntryPoints.ChatText(shown).Contains("where we are not read", StringComparison.Ordinal), equivalenceClass);
    }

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

    // What waits is each numbered line's first sentence on the person's one list, else their items' titles, cut to what every answer can afford.
    [Theory]
    [InlineData("Say yes or no:\n1. A button only you can press. Four things need it.\n\nWith your hands:\n1. Buy the battery.\n\nFor the workers:\n1. Read the items.", "A button only you can press; Buy the battery", "a numbered list, the workers' part left out")]
    [InlineData("Nothing numbered here.", "The list; The picture", "titles")]
    public void What_waits_on_the_person_is_read_from_their_first_item(string description, string expected, string equivalenceClass)
        => Assert.True(maas.Data.WhereWeAre.WaitingIn([("The list", description), ("The picture", "")]) == expected, equivalenceClass + ": " + maas.Data.WhereWeAre.WaitingIn([("The list", description), ("The picture", "")]));

    [Fact] // a list longer than the note may be says how many it left out
    public void A_long_list_says_how_many_more_wait()
        => Assert.EndsWith("; and 7 more", maas.Data.WhereWeAre.WaitingIn([("The list", string.Join("\n", Enumerable.Range(1, 9).Select(number => $"{number}. {new string('a', 100)}.")))]), StringComparison.Ordinal);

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

    // The prompt the parse read is kept with the turn as two bullets of its text, so the Transcripts page's Corrected row can show it.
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
        Assert.Empty(result["packedTurns"]!.AsArray());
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
        Assert.Empty(steps[2]!["turns"]!.AsArray()); // no transcript is searched, so no turn is close
        Assert.Equal(result["enrichedPrompt"]!.GetValue<string>(), steps[3]!["packedPrompt"]!.GetValue<string>());
        Assert.Equal(3, steps[0]!["dimensions"]!.GetValue<int>());
        Assert.Equal("""[{"noun":"frog","embedding":[0.5,0.25],"embeddingError":""}]""", result["nounEmbeddings"]!.ToJsonString());
        Assert.Contains("embed prompt", lines[0]["message"]!.GetValue<string>());
        Assert.Contains("3 dimensions", lines[0]["message"]!.GetValue<string>());
        Assert.Contains("prompt nouns [frog]; 1 embedded", lines[1]["message"]!.GetValue<string>());
        Assert.Contains("threshold 0.5; candidates: none", lines[2]["message"]!.GetValue<string>());
        Assert.Contains(result["enrichedPrompt"]!.GetValue<string>(), lines[3]["message"]!.GetValue<string>());
    }

    // Enrich's result holds recall and packing alone, in this order, each noun's vector among them; nothing of the answer or the model.
    [Fact]
    public async Task Enrich_returns_only_recall_and_packing_data()
    {
        var result = await EnrichPrompt.EnrichCoreAsync("Ask", null, new ScriptedKusto().QueryAsync, userId: User, embed: new ScriptedKusto().EmbedAsync);

        Assert.Equal(
            ["ok", "prompt", "promptEmbedding", "lookup", "nounEmbeddings", "similarTurns", "similarCandidates", "similarityThreshold", "packedTurnCap", "eveWeight", "turnsBefore", "packedTurns", "packedChunks", "cutTurns", "notPacked", "enrichedPrompt", "steps", "totalMs", "instructionsStartMs", "instructionsMs"],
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

    // Enrich reads the asking user's turns alone, the turn being asked left out, so a test cell never recalls another cell or a person; and it
    // searches no transcript, since recall reads chunks alone.
    [Fact]
    public async Task Enrich_reads_the_asking_users_turns_alone_and_searches_no_transcript()
    {
        var kusto = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray(0.5))] };

        await EnrichPrompt.EnrichCoreAsync(Prompt, null, kusto.QueryAsync, "current", userId: "user-7", embed: kusto.EmbedAsync);

        Assert.Equal(maas.Data.RecallQueries.Said("user-7", "current"), kusto.Query("| project TurnId, Timestamp, ConversationId"));
        Assert.DoesNotContain(kusto.Queries, query => query.Contains("query_transcript(", StringComparison.Ordinal) || query.Contains("PromptSummaryLane", StringComparison.Ordinal));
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

    // A benchmark's turns are headed with its speakers' names, so a recalled turn says who spoke.
    [Theory]
    [InlineData(null, null, "(when): you: hello\neve: hi")]     // chat, or a benchmark that names nobody
    [InlineData("Evan", "Sam", "(when): Evan: hello\nSam: hi")]  // LoCoMo names both speakers
    public void A_named_benchmark_heads_each_side_with_its_speaker(string? user, string? assistant, string expected)
    {
        var turn = new JsonObject { ["dateTime"] = "when", ["prompt"] = "hello", ["response"] = "hi" };
        var speakers = user is null ? null : new maas.Data.SpeakerNames(user, assistant!);

        Assert.Equal(maas.Data.PackedMemories.Header + "\n\n" + "#1, Transcript " + expected + "\n\nAsk", EnrichPrompt.PackPrompt("Ask", [turn], speakers: speakers));
    }

    // A recorded name that carries its sign-in in parentheses is packed as the name alone.
    [Theory]
    [InlineData("Alex Doe (alex@example.com)", "Alex Doe")] // a name with its sign-in
    [InlineData("Alex Doe", "Alex Doe")] // a name alone
    public void A_name_is_packed_without_its_sign_in(string recorded, string packed)
        => Assert.Equal(packed, maas.Data.PackedMemories.NameOnly(recorded));

    // A chat sends no name, so the person's side of each memory carries the name their turns were recorded with, where one was.
    [Fact]
    public void A_memory_names_the_person_from_their_turns()
    {
        var turn = new JsonObject { ["dateTime"] = "when", ["prompt"] = "hello", ["response"] = "hi" };

        Assert.Equal(maas.Data.PackedMemories.Header + "\n\n" + "#1, Transcript (when): Alex Doe: hello\neve: hi\n\nAsk", EnrichPrompt.PackPrompt("Ask", [turn], personName: "Alex Doe"));
    }

    // A line break in what was said stays inside its line, and the screens read it back as it was said, spacing evened.
    [Fact]
    public void A_line_break_in_a_recalled_turn_stays_on_its_line()
    {
        var turn = new JsonObject { ["dateTime"] = "when", ["prompt"] = "a | b", ["response"] = "line one\nline two" };

        string packed = EnrichPrompt.PackPrompt("Ask", [turn]);

        Assert.Contains("\neve: line one line two", packed);
        Assert.Equal(new[] { ("when", "a | b", "line one line two") }, maas.Data.EnrichmentWalkthrough.ReadPackedItems(packed));
    }

    // A question's speakers come from its conversations, so the names packed are the benchmark's.
    [Theory]
    [InlineData("conv-49_q043", "Evan,Sam")] // a LoCoMo question is its conversation's two speakers
    [InlineData("gpt4_2655b836", "")]        // a LongMemEval question names nobody
    public void A_questions_speakers_are_its_conversations(string questionId, string expected)
        => Assert.Equal(expected, maas.Data.SpeakerNames.Of(questionId) is { } named ? $"{named.User},{named.Assistant}" : string.Empty);

    // The speakers are read from the request, so a channel can name them.
    [Theory]
    [InlineData("{\"User\":\"Evan\",\"Assistant\":\"Sam\"}", "Evan,Sam")] // as EnrichClient sends them
    [InlineData("{\"User\":\"Evan\"}", "")]                                   // one side missing is none
    [InlineData("null", "")]                                                      // chat sends none
    public void The_speakers_are_read_from_the_enrich_request(string speakers, string expected)
    {
        var body = new JsonObject { ["prompt"] = "p", ["speakers"] = JsonNode.Parse(speakers) };

        Assert.Equal(expected, EnrichEntryPoints.ReadSpeakers(body) is { } named ? $"{named.User},{named.Assistant}" : string.Empty);
    }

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
            query.Contains("PreviousTurnId, Prompt, Response, Answered", StringComparison.Ordinal)
                ? throw new EnrichFailure(EnrichPrompt.StepQuery, "Azure Data Explorer answered 400.", "Failed to resolve column")
                : scripted.QueryAsync(query, token), userId: User, embed: scripted.EmbedAsync);

        Assert.Equal(EnrichPrompt.StepSaid, result["failure"]!["step"]!.GetValue<string>());
        Assert.Equal("Reading the user's turns failed: Azure Data Explorer answered 400.", result["failure"]!["message"]!.GetValue<string>());
        Assert.Equal("Failed to resolve column", result["failure"]!["detail"]!.GetValue<string>());
    }

    // The search of the memories stopped halfway is named for that search, not for the words' step every read's failure is made under.
    [Fact]
    public async Task A_stopped_memory_search_names_itself_and_the_limit_it_passed()
    {
        var scripted = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray(0.5))] };
        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, (query, token) =>
            query.Contains("union Bronze, Silver, Gold", StringComparison.Ordinal)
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
            query.Contains("PreviousTurnId, Prompt, Response, Answered", StringComparison.Ordinal) ? throw error : scripted.QueryAsync(query, token), userId: User, embed: scripted.EmbedAsync);

        Assert.False(result["ok"]!.GetValue<bool>());
        Assert.Equal(EnrichPrompt.StepSaid, result["failure"]!["step"]!.GetValue<string>());
        Assert.Equal("Reading the user's turns failed: " + error.Message, result["failure"]!["message"]!.GetValue<string>());
        Assert.Equal(Prompt, result["enrichedPrompt"]!.GetValue<string>());
    }

    // A failure reports only the steps that ran, and the total is their sum, so the time shown is time spent.
    [Fact]
    public async Task A_failure_reports_only_the_steps_that_ran_and_their_summed_time()
    {
        var scripted = new ScriptedKusto { Words = [("frog", "Noun", new JsonArray(0.5))] };

        var result = await EnrichPrompt.EnrichResultAsync(Prompt, null, (query, token) =>
            query.Contains("PreviousTurnId, Prompt, Response, Answered", StringComparison.Ordinal)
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
            [EnrichSteps.EmbedPrompt, EnrichSteps.RecallTurns, EnrichSteps.RecallSimilarTurns, EnrichSteps.PackPrompt, EnrichSteps.ParsePrompt, EnrichSteps.EmbedWords,
             EnrichSteps.FindLocations, EnrichSteps.ReadTurns, EnrichSteps.ReadSettings, EnrichSteps.ReadInstructions, EnrichSteps.QueryChunks],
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
        => Assert.True(maas.Data.RecallQueries.Said(userId, "current").Contains($"let userIds = {users};", StringComparison.Ordinal), equivalenceClass);

    // The memories come first and the prompt last, as long-context practice puts the question after its material, and the last memory ends at its
    // blank line, so the prompt is not read into it.
    [Fact]
    public void Memories_are_packed_best_score_first_transcripts_and_chunks_together()
    {
        var older = new maas.Data.RecalledChunk("t1", new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero), "Alex's favorite band is Queen.", 0.62, maas.Data.ChunkKinds.Preference);
        var newer = new maas.Data.RecalledChunk("t2", new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero), "Alex's favorite band is the Beatles.", 0.58, maas.Data.ChunkKinds.Preference);
        var before = new JsonObject { ["dateTime"] = "when", ["prompt"] = "I like music", ["response"] = "Noted", ["precedes"] = "t3", ["packScore"] = "" };
        var turn = new JsonObject { ["dateTime"] = "when", ["prompt"] = "Concert tonight", ["response"] = "Enjoy", ["packScore"] = "0.6000" };

        string packed = EnrichPrompt.PackPrompt("what is my favorite band?", [before, turn], chunks: [older, newer]);

        Assert.Equal(maas.Data.PackedMemories.Header + "\n\n" + "#1, Preference (202611010900): Alex's favorite band is Queen.\n\n"
            + "#2, Transcript (when): you: I like music\neve: Noted\n(when): you: Concert tonight\neve: Enjoy\n\n"
            + "#3, Preference (202612060900): Alex's favorite band is the Beatles.\n\n"
            + "what is my favorite band?", packed);
        Assert.Equal(new[] { true, false, true }, maas.Data.PackedMemories.Read(packed).Select(memory => memory.IsChunk)); // a chunk reads back as one
        Assert.Equal("what is my favorite band?", maas.Data.PackedMemories.Lead(packed));
        Assert.False(maas.Data.PackedMemories.Holds(EnrichPrompt.PackPrompt("what is my favorite band?", null)));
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
        string packed = EnrichPrompt.PackPrompt("how many dogs", [turn], chunks: [chunk]);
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
            + string.Join("\n", maas.Data.PackedPromptReport.HowPicked(5, 0.5)) + "\n"
            + "\nMemory 1, a saved fact: score 0.9000, from its words\n  Its words: 0.9000, closest words dogs 1\n  Its meaning: 0.4000\n"
            + "\nMemory 2, a past conversation: score 0.7000, from its meaning\n  Its words: 0.3000\n  Its meaning: 0.7000\n"
            + "\nNot packed, the next 1:\n  0.4500, a past conversation from 2026-10-09 08:00 UTC: \"My cat\"; words 0.4500, meaning 0.2000; under the 0.5 bar",
            maas.Data.PackedPromptReport.Of(packed, recall.ToJsonString()).Text());
    }
    // The chunk pile reads only the person's own chunks, never this turn's, and scores each by the prompt's words and by the whole prompt.
    [Fact]
    public void The_chunk_pile_reads_the_persons_own_chunks_by_words_and_by_prompt()
    {
        var words = new[] { new maas.Data.PromptWord("Remender", "Noun", new JsonArray(0.5, 0.5), string.Empty) };
        string query = maas.Data.ChunkRecall.Pile([0.1, -0.2], words, "ash", "current", 0.9, "What is blue like?");

        Assert.Contains("| where UserId == \"ash\" and Author in (\"UserSummary\", \"EveSummary\") and TranscriptId != \"current\"", query, StringComparison.Ordinal);
        Assert.Contains("let PromptVector = dynamic([0.1,-0.2]);", query, StringComparison.Ordinal);
        Assert.Contains("let WordVector0 = dynamic([0.5,0.5]);\nlet Words = datatable(Index:long, Noun:string, Kind:string) [0, \"Remender\", \"Noun\"];", query, StringComparison.Ordinal);
        Assert.Contains("PromptSimilarity = series_cosine_similarity(Embedding, PromptVector)", query, StringComparison.Ordinal);
        Assert.Contains("| where Chunk contains Entity", query, StringComparison.Ordinal);
        // A subject's current Gold joins the pile when a prompt word is that subject by name or by how it sounds, its positions past both sides' Bronze.
        Assert.Contains($"| extend Spoken = {maas.Data.ChunkRecall.SpokenKey("Subject")}", query, StringComparison.Ordinal);
        Assert.Contains($"| join kind=inner SubjectWords on Spoken | where {maas.Data.ChunkRecall.SoundsLike("Subject")}", query, StringComparison.Ordinal);
        Assert.Contains($"\"Similarity\", {maas.Data.ChunkRecall.NameScore("Subject")}", query, StringComparison.Ordinal);
        // The prompt's own words join a subject too, a prompt noun keeping its spelling, since the parse makes no noun of "blue" in "What is blue like?".
        Assert.Contains("let SaidWords = datatable(Noun:string) [\"what\", \"is\", \"blue\", \"like\"];", query, StringComparison.Ordinal);
        Assert.Contains("| summarize arg_min(First, Noun) by Word", query, StringComparison.Ordinal);
        Assert.Contains($"Position = toint({maas.Data.ChunkRecall.GoldPositions} + row_number())", query, StringComparison.Ordinal);
        // A subject's Gold and Silver are numbered best-known first, by the Bronze behind each, so a tie among them goes to what was said most.
        Assert.Contains($"| order by array_length(TranscriptIds) desc, LastSaid desc\n| serialize Position = toint({maas.Data.ChunkRecall.GoldPositions}", query, StringComparison.Ordinal);
        Assert.Contains($"| order by array_length(TranscriptIds) desc, ValidFrom desc\n| serialize Position = toint({maas.Data.ChunkRecall.SilverPositions}", query, StringComparison.Ordinal);
        Assert.EndsWith("union Bronze, Silver, Gold", query, StringComparison.Ordinal);
        // A subject's current Silver joins the same way, past Gold's positions, less what a recalled Gold row already holds.
        Assert.Contains($"Position = toint({maas.Data.ChunkRecall.SilverPositions} + row_number())", query, StringComparison.Ordinal);
        Assert.Contains("| where array_length(set_difference(BronzeKeys, coalesce(UnderGold, dynamic([])))) > 0", query, StringComparison.Ordinal);
        // A recalled Gold or Silver row's Bronze leave the pile, keyed as rechunk_chunks and distill_chunks key them, the answer's by their own position.
        Assert.Contains("let Beneath = union Gold, Silver | mv-expand BronzeKey = Evidence to typeof(string) | distinct BronzeKey;", query, StringComparison.Ordinal);
        Assert.Contains("| extend Key = strcat(TranscriptId, \"|\", Author, \"|\", tostring(iff(Author == \"EveSummary\", Position - 1000, Position)))\n| where Key !in (Beneath)", query, StringComparison.Ordinal);
        // A chunk Re-Chunk found its turn does not bear out is never recalled, whether or not the Silver that mends it is.
        Assert.Contains($"let Misread = {maas.Data.ChunkRechunking.MisreadRows("ash")} | project Key, ChunkText;", query, StringComparison.Ordinal);
        Assert.Contains("| join kind=leftanti Misread on Key, ChunkText", query, StringComparison.Ordinal);
        // Its mend is found by its own meaning and by the prompt's words it says, where other Silver is found by its subject alone.
        Assert.Contains("PromptSimilarity = iff(Mended, round(coalesce(series_cosine_similarity(Embedding, PromptVector), 0.0), 4), 0.0)", query, StringComparison.Ordinal);
        Assert.Contains("let SilverSaid = CurrentSilver | where Mended", query, StringComparison.Ordinal);
        Assert.Contains("| where array_length(Terms) > 0 or PromptSimilarity >= 0.45", query, StringComparison.Ordinal);
        Assert.Empty(maas.Data.KustoReservedWords.ReservedNamesBound(query));
        // A Bronze chunk past the person's read-through mark that no Silver row stands on is unrefined, so it is packed with the turns before its own.
        Assert.Contains("SilverId startswith 'read-through' | summarize max(ValidFrom)", query, StringComparison.Ordinal);
        // It is asked last, of the rows already kept, and by a join: asked of all of Bronze against one set, every prompt slowed as Silver grew.
        Assert.Contains("by Closest desc\n| join kind=leftouter Refined on $left.Key == $right.BronzeKey | extend Unrefined = Created > ReadThrough and isempty(BronzeKey)", query, StringComparison.Ordinal);
        Assert.DoesNotContain("\n\n", query, StringComparison.Ordinal);
    }

    // Every closeness is worked out where the vectors are read and none is carried on, for one thing said or several, with words to match or none;
    // carried through the joins they once ran the cluster out of memory, and later were most of a prompt's wait.
    [Theory]
    [InlineData(1, 0, "one thing said, no word to match")]
    [InlineData(1, 2, "one thing said, words matched")]
    [InlineData(3, 2, "several things said, one of them naming nothing")]
    public void The_chunk_pile_drops_its_vectors_before_it_joins(int promptChunks, int wordCount, string equivalenceClass)
    {
        var words = Enumerable.Range(0, wordCount).Select(index => new maas.Data.PromptWord($"word{index}", "Noun", new JsonArray(0.5, 0.5), string.Empty)).ToList();
        var each = Enumerable.Range(0, promptChunks).Select(index => index == 1 ? Array.Empty<double>() : (IReadOnlyList<double>)new[] { 0.1, 0.2 }).ToList();

        string query = maas.Data.ChunkRecall.Pile([0.1, 0.2], words, "ash", "current", 0.9, "", each);

        int dropped = query.IndexOf("| project-away Embedding);", StringComparison.Ordinal);
        Assert.True(dropped > 0 && dropped < query.IndexOf("join", StringComparison.Ordinal), equivalenceClass);
        // After the drop the word vectors are read once more, a similarity for each word and nothing else kept of them.
        Assert.True(query[dropped..].Split("series_cosine_similarity(").Length - 1 == wordCount, equivalenceClass);
        Assert.Contains(wordCount == 0 ? "Similarities = dynamic([])" : "Similarities = pack_array(series_cosine_similarity(Embedding, WordVector0), series_cosine_similarity(Embedding, WordVector1))", query, StringComparison.Ordinal);
        if (promptChunks > 1)
            Assert.Contains("P2 = 0.0", query, StringComparison.Ordinal);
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

    // A memory's score is its scores against every Prompt Chunk added up, and the highest sums are packed after each chunk's own best, so one that two chunks
    // find rises and one that a single chunk finds is never crowded out by memories vaguely about them all; each is set under the chunk it came closest to, once, one under the bar on every chunk is left out, and a chunk with no memory is set out too.
    [Fact]
    public void A_memorys_scores_add_up_over_the_prompt_chunks()
    {
        maas.Data.ChunkCandidate Memory(string id, string text, double[] close, params maas.Data.ChunkTerm[] terms)
            => new(id, 1, null, text, maas.Data.ChunkKinds.Fact, close.Max(), terms) { PromptSimilarities = close };
        string[] promptChunks = ["how are my dogs doing", "is the lease signed yet", "nothing matches this one"];
        var read = new EnrichPrompt.PackRead([], [], [], 0.5, 1, 1.0, [], [], 0)
        {
            PromptChunks = promptChunks,
            Words = [new("dogs", "Noun", new JsonArray(0.5), ""), new("lease", "Noun", new JsonArray(0.5), "")],
        };
        maas.Data.ChunkCandidate[] pile =
        [
            Memory("d1", "Moose is a dog.", [0.9, 0.1, 0.1]), Memory("d2", "Blu is a dog.", [0.85, 0.1, 0.1]), Memory("d3", "XOXO is a dog.", [0.8, 0.1, 0.1]),
            Memory("both", "The lease allows dogs.", [0.95, 0.7, 0.1]),
            Memory("vague", "Something was signed.", [0.45, 0.45, 0.45]), Memory("broad", "Everything is somewhat fine.", [0.5, 0.5, 0.49]),
            Memory("l1", "The lease runs a year.", [0.1, 0.2, 0.1], new maas.Data.ChunkTerm("lease", 1.0, "lease")),
        ];

        var (_, _, chunks, _, notPacked) = EnrichPrompt.PackList(read, pile, new Dictionary<string, double>(StringComparer.Ordinal));

        Assert.Equal(new[] { ("both", 1, 1.65), ("l1", 2, 1.1) }, chunks.Select(chunk => (chunk.TurnId, chunk.PromptChunk, chunk.Similarity)));
        Assert.Equal("Σ Sᵢ = 0.1 + 1 + 0 = 1.1", chunks[1].Equation); // the lease chunk's own best, packed though its sum is lower; its Word Score counts the lease chunk's own word alone, not dogs, and chunk 3 names nothing so adds 0
        Assert.Equal(new[] { "Moose is a dog.", "Everything is somewhat fine.", "Blu is a dog.", "XOXO is a dog.", "Something was signed." }, notPacked.Select(memory => memory!["text"]!.ToString()));

        string packed = EnrichPrompt.PackPrompt("the whole prompt", null, chunks: chunks, promptChunks: promptChunks);
        Assert.Equal(maas.Data.PackedMemories.EachHeader + "\n\nPrompt Chunk 1: how are my dogs doing\n\n#1, Fact (undated): The lease allows dogs.\n\n"
            + "Prompt Chunk 2: is the lease signed yet\n\n#2, Fact (undated): The lease runs a year.\n\nPrompt Chunk 3: nothing matches this one\n\nthe whole prompt", packed);
        Assert.Equal(new[] { "Prompt Chunk 1: how are my dogs doing", "Prompt Chunk 2: is the lease signed yet" },
            maas.Data.PackedMemories.Read(packed).Select(memory => memory.PromptChunk));
        Assert.Equal("the whole prompt", maas.Data.PackedMemories.Lead(packed));
    }

    // A Prompt Chunk that says none of the prompt's nouns or places brings back nothing, unless no chunk names anything, when all recall as before.
    [Theory]
    [InlineData("Uh, anyway, it doesn't matter|How are the dogs doing?", "dogs", "false|true", "a filler chunk beside one that names something")]
    [InlineData("How are they doing?|Tell me more.", "", "true|true", "no chunk names anything, so all recall")]
    [InlineData("The DOGS are fine|and the lease?", "dogs|lease", "true|true", "every chunk names its own noun, case aside")]
    [InlineData("the hotdogs are cold|ok then", "dogs", "true|true", "a noun inside a longer word is not said, so no chunk names anything")]
    public void A_prompt_chunk_that_names_nothing_recalls_nothing(string chunks, string nouns, string expected, string equivalenceClass)
    {
        var names = maas.Data.RecallList.NamesSomething(chunks.Split('|'), nouns.Length == 0 ? Array.Empty<string>() : nouns.Split('|'));
        Assert.True(string.Join("|", names.Select(name => name ? "true" : "false")) == expected, equivalenceClass);
    }

    // At most cap memories are packed under one Prompt Chunk however many match it, and past its own best a memory must stand two standard deviations
    // over that chunk's mean, so a word half the memories share packs one and a rare match packs the cap.
    [Theory]
    [InlineData(5, 3)]  // five of forty stand out: the cap of them
    [InlineData(20, 1)] // half match, so none stands out: its own best alone
    public void One_prompt_chunk_packs_the_few_that_stand_out(int matching, int packed)
    {
        var chunks = Enumerable.Range(0, 40).Select(index => new maas.Data.ChunkCandidate($"t{index:00}", 1, null, $"Memory {index}.", maas.Data.ChunkKinds.Fact, 0, [])).ToArray();
        maas.Data.RecallEntry[] List(Func<int, double> score) => chunks.Select((chunk, index) => maas.Data.RecallList.Chunk(chunk with { PromptSimilarity = score(index) }, new Dictionary<string, double>())).ToArray();

        var result = maas.Data.RecallList.PackSum([List(index => index < matching ? 0.9 : 0.1), List(_ => 0.1)], chunks, 0.5, 3);

        Assert.Equal(packed, result.Chunks.Count);
        Assert.All(result.Chunks, chunk => Assert.Equal(1, chunk.PromptChunk));
    }

    // An answer that is a count, a sum, an order or a list stands on several memories, so only a chunk that asks for one gets more places.
    [Theory]
    [InlineData("How many model kits have I worked on or bought?", true, "a count")]
    [InlineData("how many times did I run this week", true, "a count spoken with no question mark")]
    [InlineData("How much have I spent on the car in total?", true, "a sum")]
    [InlineData("What is the order of the sports events I watched in January?", true, "an order")]
    [InlineData("Can you remind me what the other four options were?", true, "a numbered list")]
    [InlineData("List all the books I said I want to read", true, "a list asked for as a request")]
    [InlineData("What are all my dogs called?", true, "all of something, in a question")]
    [InlineData("Where did I attend the religious activity last week?", false, "one fact")]
    [InlineData("How much does the vet cost?", false, "an amount one memory holds")]
    [InlineData("What did I do the first two weeks?", false, "a number that measures time")]
    [InlineData("In order to finish, what is left?", false, "order meaning purpose")]
    [InlineData("I love all my dogs and there were four options.", false, "a statement that asks nothing")]
    public void A_chunk_asks_for_several_only_when_its_answer_is_a_list(string chunk, bool several, string equivalenceClass)
        => Assert.True(maas.Data.ChunkPrompt.AsksForSeveral(chunk) == several, equivalenceClass);

    // A prompt of one chunk that asks for a count packs up to three times Most Packed, over the bar as ever; any other packs Most Packed.
    [Theory]
    [InlineData("How many model kits have I bought?", 12, 9)] // more match than there are places
    [InlineData("How many model kits have I bought?", 5, 5)]  // only what is over the bar
    [InlineData("Which model kit came last?", 12, 3)]         // an ordinary question keeps three
    public void A_question_for_a_count_packs_more_memories(string prompt, int matching, int packed)
    {
        var pile = Enumerable.Range(0, 40).Select(index => new maas.Data.ChunkCandidate($"t{index:00}", 1, null, $"Kit {index}.", maas.Data.ChunkKinds.Fact, index < matching ? 0.8 : 0.1, [])).ToArray();
        var read = new EnrichPrompt.PackRead([], [], [], 0.5, 3, 1.0, [], [], 0) { PromptChunks = [prompt] };

        var (_, _, chunks, _, _) = EnrichPrompt.PackList(read, pile, new Dictionary<string, double>(StringComparer.Ordinal));

        Assert.Equal(packed, chunks.Count);
    }

    // The places a chunk asks for go to it, or to the nearest that recalled something when it did not, since "the other four options" names nothing itself.
    [Theory]
    [InlineData("You suggested a term.|What were the other four options?", "true|false", "true|false", "the asking chunk recalled nothing: the one before it")]
    [InlineData("What were the other four options?|You suggested a term.", "false|true", "false|true", "nothing before it recalled: the one after")]
    [InlineData("How are my dogs?|How many kits do I have?", "true|true", "false|true", "the asking chunk recalled: its own")]
    [InlineData("How many kits do I have?|Tell me more.", "false|false", "false|false", "nothing recalled anywhere")]
    [InlineData("How are my dogs?|Is the lease signed?", "true|true", "false|false", "no chunk asks for several")]
    public void The_places_for_several_go_where_the_memories_are(string chunks, string recalled, string expected, string equivalenceClass)
        => Assert.True(string.Join("|", maas.Data.RecallList.FillsSeveral(chunks.Split('|'), recalled.Split('|').Select(bool.Parse).ToArray()).Select(more => more ? "true" : "false")) == expected, equivalenceClass);

    // Six terms of a list among forty memories: beside a chunk that asks for the other four they are all packed, beside one that asks for one thing, three.
    [Theory]
    [InlineData("What were the other four options?", 6)]
    [InlineData("What was the other option?", 3)]
    public void A_list_is_packed_whole_under_the_chunk_that_found_it(string asking, int packed)
    {
        var chunks = Enumerable.Range(0, 40).Select(index => new maas.Data.ChunkCandidate($"t{index:00}", 1, null, $"Term {index}.", maas.Data.ChunkKinds.Fact, 0, [])).ToArray();
        var found = chunks.Select((chunk, index) => maas.Data.RecallList.Chunk(chunk with { PromptSimilarity = index < 6 ? 0.9 : 0.1 }, new Dictionary<string, double>())).ToArray();

        var result = maas.Data.RecallList.PackSum([found, []], chunks, 0.5, 3, ["You suggested a term and a few others.", asking]);

        Assert.Equal(packed, result.Chunks.Count);
        Assert.All(result.Chunks, chunk => Assert.Equal(1, chunk.PromptChunk));
    }

    // A prompt of several chunks is embedded whole and chunk by chunk in one call, and the one pile read scores every chunk.
    [Fact]
    public async Task Each_prompt_chunk_is_embedded_and_scored_in_one_read()
    {
        var kusto = new ScriptedKusto();
        const string rambling = "How are my dogs doing? Is the lease signed yet?";

        var result = await EnrichPrompt.EnrichCoreAsync(rambling, null, kusto.QueryAsync, "current", userId: User, embed: kusto.EmbedAsync);

        Assert.Equal([rambling, "How are my dogs doing?", "Is the lease signed yet?"], kusto.Embedded.ToArray());
        Assert.Contains("PromptSimilarities = pack_array(P1, P2), PromptSimilarity = max_of(P1, P2)", kusto.Query("let PromptVector1 = "), StringComparison.Ordinal);
        Assert.Contains("Prompt Chunk 2: Is the lease signed yet?", result["enrichedPrompt"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.EndsWith(rambling, result["enrichedPrompt"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // A Bronze chunk no Silver covers yet is packed with the two turns said before its own, as Re-Chunk reads it; a refined one, and a Gold row, stand alone.
    [Fact]
    public void An_unrefined_bronze_chunk_is_packed_with_the_two_turns_before_its_own()
    {
        maas.Data.SaidTurn Turn(string id, string previous, int hour) => new(id, new DateTimeOffset(2026, 12, 21, hour, 0, 0, TimeSpan.Zero),
            $"2026-12-21T{hour:00}:00:00Z", "c", previous, $"asked {id}", $"answered {id}", true);
        var said = new[] { Turn("t0", "", 1), Turn("t1", "t0", 2), Turn("t2", "t1", 3), Turn("t3", "t2", 4), Turn("t8", "", 8), Turn("t9", "t8", 9) }
            .ToDictionary(turn => turn.TurnId, StringComparer.Ordinal);
        var read = new EnrichPrompt.PackRead([], [], [], 0.0, 5, 1.0, [], [], 0) { Said = said };
        var unrefined = new maas.Data.ChunkCandidate("t3", 1, null, "When I get back the HOA is next.", maas.Data.ChunkKinds.Fact, 0.8, []) { Unrefined = true };
        var refined = new maas.Data.ChunkCandidate("t9", 1, null, "Blu is a husky.", maas.Data.ChunkKinds.Fact, 0.7, []);
        var gold = new maas.Data.ChunkCandidate("t9", maas.Data.ChunkRecall.GoldPositions + 1, null, "Blu is sweet.", maas.Data.ChunkKinds.Fact, 0.6, []) { Unrefined = true };

        var (packed, _, chunks, leadIns, _) = EnrichPrompt.PackList(read, [unrefined, refined, gold], new Dictionary<string, double>(StringComparer.Ordinal));

        Assert.Equal(new[] { "t1", "t2" }, packed.Select(turn => turn["turnId"]!.ToString()));
        Assert.All(packed, turn => Assert.Equal("t3", turn["precedes"]!.ToString()));
        Assert.Equal(2, leadIns);
        string prompt = EnrichPrompt.PackPrompt("when i get back", packed, chunks: chunks);
        Assert.Contains("When I get back the HOA is next.\n" + maas.Data.PackedMemories.SaidBefore + "\n", prompt, StringComparison.Ordinal);
        Assert.Contains("you: asked t1\neve: answered t1\n", prompt, StringComparison.Ordinal);
        Assert.Contains("Blu is a husky.\n\n", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Transcript", prompt, StringComparison.Ordinal);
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

    // The whole of enrich_prompt: a memory that stands on the answer taken back alone is not packed, whatever its tier, one that stands on both turns is, and
    // the turns before a chunk walk past the replaced one.
    [Fact]
    public async Task An_answer_taken_back_is_not_recalled()
    {
        const string asked = "Did you wake him up?";
        var kusto = new ScriptedKusto
        {
            Said =
            [
                SaidRow("t0", "2026-12-24T22:40:00Z", "Who reads the locks?", "The reader does."),
                SaidRow("t1", "2026-12-24T22:48:11Z", asked, "I just woke him up."),
                SaidRow("t2", "2026-12-24T22:48:22Z", asked, "I tried to wake him up just now, but it was blocked."),
            ],
        };
        static JsonObject Pile(string turn, int position, string chunk, bool unrefined, params string[] turns) => new()
        {
            ["TurnId"] = turn, ["Position"] = position, ["Created"] = "2026-12-24T22:48:11Z", ["Chunk"] = chunk, ["Kind"] = "fact", ["PromptSimilarity"] = 0.9, ["Unrefined"] = unrefined,
            ["TurnIds"] = turns.Length == 0 ? null : new JsonArray(turns.Select(id => (JsonNode?)id).ToArray()),
        };
        Task<IReadOnlyList<JsonObject>> Query(string query, CancellationToken token) => !query.StartsWith("let PromptVector", StringComparison.Ordinal) ? kusto.QueryAsync(query, token)
            : Task.FromResult<IReadOnlyList<JsonObject>>(
            [
                Pile("t1", 1001, "The reader was woken up.", false),
                Pile("t2", 1001, "Waking the reader was blocked.", true),
                Pile("t1", maas.Data.ChunkRecall.SilverPositions + 1, "The reader is awake.", false, "t1"),
                Pile("t1", maas.Data.ChunkRecall.SilverPositions + 2, "The reader sleeps.", false, "t2", "t1"),
            ]);

        var result = await EnrichPrompt.EnrichCoreAsync("Is the reader awake?", null, Query, "current", userId: User, embed: kusto.EmbedAsync);

        string packed = result["enrichedPrompt"]!.GetValue<string>();
        Assert.Contains("Waking the reader was blocked.", packed, StringComparison.Ordinal);
        Assert.Contains("The reader sleeps.", packed, StringComparison.Ordinal);
        Assert.Contains("The reader does.", packed, StringComparison.Ordinal);
        Assert.DoesNotContain("The reader was woken up.", packed, StringComparison.Ordinal);
        Assert.DoesNotContain("The reader is awake.", packed, StringComparison.Ordinal);
        Assert.DoesNotContain("I just woke him up.", packed, StringComparison.Ordinal);
    }

    // The turn after a replaced one names it as the turn before; the walk goes on from what the replaced one followed rather than stopping there.
    [Fact]
    public void The_turns_before_walk_past_a_replaced_turn()
    {
        maas.Data.SaidTurn Turn(string id, string previous) => new(id, null, string.Empty, "c", previous, id, id, true);
        var said = maas.Data.ReplacedTurns.Without([Turn("t0", ""), Turn("t1", "t0"), Turn("t2", "t1"), Turn("t3", "t2")], new HashSet<string> { "t1", "t2" });

        Assert.Equal([("t0", 1)], maas.Data.RankTurns.WalkBack("t3", said.ToDictionary(turn => turn.TurnId, StringComparer.Ordinal), 2));
    }

    // A word that named a recalled Gold or Silver row weighs in the chunks' Word Score; a word that only reached a Bronze chunk is already a prompt noun or nothing.
    [Theory]
    [InlineData(2001, true, "a Gold row")]
    [InlineData(5001, true, "a Silver row")]
    [InlineData(1001, false, "an answer's Bronze chunk")]
    [InlineData(3, false, "the person's Bronze chunk")]
    public void A_word_that_names_a_recalled_subject_weighs_in_its_word_score(int position, bool weighs, string equivalenceClass)
    {
        var chunk = new maas.Data.ChunkCandidate("t", position, null, "Blu is a husky.", "fact", 0, [new maas.Data.ChunkTerm("blue", 0.95, "blu")]);
        Assert.True(maas.Data.ChunkRecall.SubjectWords([chunk]).Contains("blue") == weighs, equivalenceClass);
    }

    // In a question, the noun another noun leads into is what is asked for, and recall weighs it down to look for its owner instead.
    [Theory]
    [InlineData("What are my dogs' names?", "names", "a plural possessive")]
    [InlineData("What are my dogs names", "names", "no apostrophe, a question by its first word")]
    [InlineData("What is my dog's name?", "name", "a singular possessive")]
    [InlineData("When is my daughter's birthday?", "birthday", "another attribute")]
    [InlineData("My dogs names are Moose and XOXO.", "", "a statement asks for nothing")]
    public void A_question_weighs_down_what_it_asks_for(string prompt, string askedFor, string equivalenceClass)
    {
        string[] nouns = ["dogs", "dog", "names", "name", "daughter", "birthday"];
        var weighed = maas.Data.AskedFor.Weighed(prompt, nouns, new Dictionary<string, double> { ["dogs"] = 0.9 });

        Assert.True(string.Join(",", maas.Data.AskedFor.Heads(prompt, nouns).OrderBy(noun => noun, StringComparer.Ordinal)) == askedFor, equivalenceClass);
        if (askedFor.Length > 0)
            Assert.Equal(maas.Data.AskedFor.AskedForShare, weighed[askedFor]);
        Assert.Equal(0.9, weighed["dogs"]);
    }

    // An answer from before confidence was kept reads as not knowing only when its words say so; anything else is Unrated.
    [Theory]
    [InlineData("I don't know. You've mentioned picking up the dogs, but you've never told me their names.", true, "the dog question's own non-answer")]
    [InlineData("I do not have that in memory.", true, "not having it, spelled out")]
    [InlineData("The names of the dogs were never given.", true, "never given")]
    [InlineData("Moose and XOXO are littermate bloodhounds.", false, "an answer")]
    [InlineData("Nothing in the notes is known to be wrong.", false, "a negative that is still an answer")]
    public void An_old_answer_reads_as_not_knowing_only_from_its_words(string response, bool didNotKnow, string equivalenceClass)
        => Assert.True(System.Text.RegularExpressions.Regex.IsMatch(response, maas.Data.ChunkRecall.DidNotKnow) == didNotKnow, equivalenceClass);

    // Both sides number their chunks from 1, so the answer's are moved past the person's; an answer's chunks count as far as it was sure; a question is never a memory.
    [Fact]
    public void The_chunk_pile_keeps_both_sides_and_trusts_an_answer_as_far_as_it_was_sure()
    {
        string query = maas.Data.ChunkRecall.Pile([0.1], [], "ash", "current", 0.9);

        Assert.Contains("Position = iff(Author == \"EveSummary\", Position + 1000, Position)", query, StringComparison.Ordinal);
        Assert.Contains("Trust = iff(Author == \"EveSummary\", iff(Answered == false, 0.0, Confidence / 100.0), 1.0)", query, StringComparison.Ordinal);
        Assert.Contains("| extend Confidence = coalesce(Confidence, iff(Response matches regex", query, StringComparison.Ordinal);
        Assert.Contains($", 0, {maas.Data.ChunkRecall.Unrated}));", query, StringComparison.Ordinal);
        Assert.Contains("| where Trust > 0", query, StringComparison.Ordinal);
        Assert.Contains("| where Kind != \"question\");", query, StringComparison.Ordinal);
        Assert.Contains("* Trust", query, StringComparison.Ordinal);
    }

    // A Word Score is the Word Sum over what every prompt word could add, so it reads on a cosine's 0 to 1.
    [Theory]
    [InlineData(1.0, 1.0, 1.0, "every word found exactly")]
    [InlineData(1.0, 0.0, 0.8, "the rarer word found, the common one not")]
    [InlineData(0.0, 1.0, 0.2, "the common word found, the rarer one not")]
    public void A_word_score_is_its_word_sum_over_every_words_weight(double rare, double common, double expected, string equivalenceClass)
    {
        var weights = new Dictionary<string, double>(StringComparer.Ordinal) { ["remender"] = 0.8, ["citizen"] = 0.2 };

        double score = maas.Data.RecallList.WordScore([("remender", rare), ("citizen", common)], weights);

        Assert.True(Math.Abs(score - expected) < 0.0001, $"{equivalenceClass}: {score}");
    }

    // One list, transcripts and chunks alike, each by its best comparison, the best Cap packed; nothing under the bar, and a chunk whose transcript
    // is packed passed over.
    [Fact]
    public void The_recall_list_packs_the_best_of_transcripts_and_chunks_together()
    {
        var chunks = new[]
        {
            new maas.Data.ChunkCandidate("t1", 1, null, "Rick Remender is a citizen of Italy.", "fact", 0.62, []),
            new maas.Data.ChunkCandidate("t2", 4, null, "Hal Erickson is a citizen of the United States.", "fact", 0.40, []),
        };
        var entries = new List<maas.Data.RecallEntry>
        {
            maas.Data.RecallList.Transcript("t1", 0.70, "remender 0.9", 0.30),
            maas.Data.RecallList.Transcript("t3", null, string.Empty, 0.55),
            maas.Data.RecallList.Transcript("t4", 0.51, "citizen 0.6", null),
            maas.Data.RecallList.Transcript("t5", 0.20, "citizen 0.3", 0.10),
        };
        entries.AddRange(chunks.Select(chunk => maas.Data.RecallList.Chunk(chunk, new Dictionary<string, double>())));

        var packed = maas.Data.RecallList.Pack(entries, chunks, 0.5, 2);

        Assert.Equal(["t1", "t3"], packed.TurnIds);
        Assert.Empty(packed.Chunks);
        Assert.Equal("past the 2 packed", packed.Entries.Single(item => item.Entry.TurnId == "t4").Why);
        Assert.All(packed.Entries.Where(item => item.Entry.TurnId is "t2" or "t5"), item => Assert.Equal("under the 0.5 bar", item.Why));
        Assert.Equal((0.70, 0.30), (packed.Entries.First(item => item.Entry.TurnId == "t1" && !item.Entry.IsChunk).Entry.WordScore, packed.Entries.First(item => item.Entry.TurnId == "t1" && !item.Entry.IsChunk).Entry.PromptScore));
    }

    // A Gold row matched by its subject's name ties a Bronze chunk that merely names the subject; the tie goes Gold, then Silver, then Bronze,
    // whatever the turn ids, so a subject's distilled facts are packed ahead of chatter about it.
    [Fact]
    public void A_tie_in_the_recall_list_goes_to_the_purer_tier()
    {
        var subject = new[] { new maas.Data.ChunkTerm("Blu", 1.0, "blu") };
        var chunks = new[]
        {
            new maas.Data.ChunkCandidate("a-bronze", 3, null, "Typing Blu on the Chunks page shows only chunks with Blu in them.", "fact", 0.2, subject),
            new maas.Data.ChunkCandidate("b-silver", maas.Data.ChunkRecall.SilverPositions + 1, null, "Blu will be asked about.", "plan", 0.0, subject),
            new maas.Data.ChunkCandidate("c-gold", maas.Data.ChunkRecall.GoldPositions + 1, null, "Blu is a husky.", "fact", 0.0, subject),
        };
        var weights = new Dictionary<string, double> { ["Blu"] = 1.0 };
        var entries = chunks.Select(chunk => maas.Data.RecallList.Chunk(chunk, weights)).ToList();

        var packed = maas.Data.RecallList.Pack(entries, chunks, 0.5, 2);

        Assert.Equal(["Blu is a husky.", "Blu will be asked about."], packed.Chunks.Select(chunk => chunk.Chunk));
        Assert.Equal(["Gold", "Silver"], packed.Chunks.Select(chunk => chunk.Tier));
        Assert.Equal("past the 2 packed", packed.Entries.Single(item => item.Entry.TurnId == "a-bronze").Why);
    }

    // Every Gold fact of a subject scores the same by its name, so the tie goes to its position, the fact with the most Bronze behind it first,
    // never to its turn id: "Blu is a husky", said seven times, is packed ahead of a one-off plan whose turn id happens to sort first.
    [Fact]
    public void A_tie_among_a_subjects_Gold_goes_to_the_best_known_fact()
    {
        var subject = new[] { new maas.Data.ChunkTerm("Blu", 1.0, "blu") };
        var chunks = new[]
        {
            new maas.Data.ChunkCandidate("a-plan", maas.Data.ChunkRecall.GoldPositions + 3, null, "Blu's owner should ask how she did after boarding.", "plan", 0.0, subject),
            new maas.Data.ChunkCandidate("b-trait", maas.Data.ChunkRecall.GoldPositions + 2, null, "Blu is not obedient.", "fact", 0.0, subject),
            new maas.Data.ChunkCandidate("z-breed", maas.Data.ChunkRecall.GoldPositions + 1, null, "Blu is a husky.", "fact", 0.0, subject),
        };
        var weights = new Dictionary<string, double> { ["Blu"] = 1.0 };
        var entries = chunks.Select(chunk => maas.Data.RecallList.Chunk(chunk, weights)).ToList();

        var packed = maas.Data.RecallList.Pack(entries, chunks, 0.5, 2);

        Assert.Equal(["Blu is a husky.", "Blu is not obedient."], packed.Chunks.Select(chunk => chunk.Chunk));
        Assert.Equal("past the 2 packed", packed.Entries.Single(item => item.Entry.TurnId == "a-plan").Why);
    }

    // Bronze matched by the one word a prompt says all scores 1, so the tie goes to the closest in meaning, for a prompt of one chunk and of several.
    [Fact]
    public void A_tie_among_Bronze_goes_to_the_closest_in_meaning()
    {
        var word = new[] { new maas.Data.ChunkTerm("instance", 1.0, "instance") };
        var chunks = new[]
        {
            new maas.Data.ChunkCandidate("a-far", 1, null, "An instance of rust was found on the gate.", "fact", 0.2, word),
            new maas.Data.ChunkCandidate("z-near", 1, null, "A second instance runs only where it is needed.", "fact", 0.4, word),
        };
        var entries = chunks.Select(chunk => maas.Data.RecallList.Chunk(chunk, new Dictionary<string, double> { ["instance"] = 1.0 })).ToList();

        Assert.Equal("z-near", Assert.Single(maas.Data.RecallList.Pack(entries, chunks, 0.5, 1).Chunks).TurnId);
        Assert.Equal("z-near", Assert.Single(maas.Data.RecallList.PackSum([entries, []], chunks, 0.5, 1).Chunks).TurnId);
    }

    // A word no memory holds is weighed as the held ones are on average, so it cannot sink a memory that holds the rest of the prompt; one word
    // held by few still outweighs one held by many, and where none is held all weigh alike.
    [Theory]
    [InlineData("goodness|security|cost", "security|cost", 0.6667, "the words held carry the score, not the one that is nowhere")]
    [InlineData("goodness|security", "", 0, "a memory holding none of the words")]
    [InlineData("security|cost", "security|cost", 1, "every word held")]
    [InlineData("devops|cost", "cost", 0.2, "the rare word, held by one, still leads the common one, held by four")]
    public void A_word_no_memory_holds_does_not_sink_the_rest(string prompt, string held, double expected, string equivalenceClass)
    {
        maas.Data.ChunkCandidate Memory(string id, string words) => new(id, 1, null, id, maas.Data.ChunkKinds.Fact, 0,
            words.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(word => new maas.Data.ChunkTerm(word, 1.0, word)).ToArray());
        maas.Data.ChunkCandidate[] pile = [Memory("asked", held), .. Enumerable.Range(1, 4 - (held.Contains("cost") ? 1 : 0)).Select(index => Memory($"m{index}", "security|cost")), Memory("rare", "devops")];

        double score = maas.Data.RecallList.Chunk(pile[0], maas.Data.RecallList.ChunkWeights(pile, prompt.Split('|'), 0.9)).Score;

        Assert.True(Math.Abs(score - expected) < 0.001, $"{equivalenceClass}: {score}");
    }

    // A chunk closer than its transcript is packed in its place, and its transcript passed over, so the fact goes in without the turn around it.
    [Fact]
    public void A_chunk_closer_than_its_transcript_is_packed_in_its_place()
    {
        var chunks = new[] { new maas.Data.ChunkCandidate("t1", 1, null, "Rick Remender is a citizen of Italy.", "fact", 0.62, []) };
        var entries = new List<maas.Data.RecallEntry> { maas.Data.RecallList.Transcript("t1", 0.52, "remender 0.9", 0.30) };
        entries.AddRange(chunks.Select(chunk => maas.Data.RecallList.Chunk(chunk, new Dictionary<string, double>())));

        var packed = maas.Data.RecallList.Pack(entries, chunks, 0.5, 5);

        Assert.Empty(packed.TurnIds);
        Assert.Equal(("Rick Remender is a citizen of Italy.", "prompt 0.62"), (Assert.Single(packed.Chunks).Chunk, packed.Chunks[0].Reason));
        Assert.Equal("its chunk is packed", packed.Entries.Single(item => !item.Entry.IsChunk).Why);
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
    [InlineData("W = (0.9·0.8 + 0.5·0.2) / 2 = 0.41 | P = 0.61 | S = max(W, P) = 0.61", "= (0.9·0.8 + 0.5·0.2) / 2 = 0.41|= 0.61|= max(W, P) = |0.61")] // as RecallList writes it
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
            "Prompt Chunk 2: and the lease", "", "#2, Fact (202612070900): the lease ends in May", "",
            "Prompt Chunk 3: and the weather", "");
        string notSent = string.Join("\n",
            "Memory 1, a saved fact: score 1.3000, from its words", "  Recalled for Prompt Chunk 1: what about the dogs", "  Its words: 0.9000", "  Its meaning: 0.5000",
            "  Equation: Σ Sᵢ = 0.9 + 0.4 + 0 = 1.3",
            "", "Memory 2, a saved fact: score 1.2000, from its meaning", "  Its words: 0.1000", "  Its meaning: 1.0000");

        var chunks = maas.Data.PromptChunkSums.Of(packed, maas.Data.RecallScoreLines.Read(notSent));

        Assert.Equal(["1 what about the dogs: #1 preference the dogs eat at six 0.9+0.4+0=1.3", "2 and the lease: #2 fact the lease ends in May =1.2", "3 and the weather: "],
            chunks.Select(chunk => $"{chunk.Number} {chunk.Text}: " + string.Join(" ", chunk.Memories.Select(memory => $"#{memory.Place} {memory.Kind} {memory.Chunk} {string.Join("+", memory.Scores)}={memory.Sum}"))));
        Assert.Empty(maas.Data.PromptChunkSums.Of("Prompt Chunk 1: what about the dogs\n\n#1, Preference (202612061706): the dogs eat at six", []));
        Assert.Null(maas.Data.PromptChunkSums.Parts("W = 0.41 | P = 0.61 | S = max(W, P) = 0.61"));
    }

    // A score written as its sum, each matched word's similarity times its rarity over every word's rarity, beside the prompt's cosine, and read
    // back onto the packed memory it sits under with its tier, never onto one left out, so the Transcript page shows how each score was made.
    [Fact]
    public void Each_score_is_written_as_its_equation_and_read_back()
    {
        var weights = new Dictionary<string, double>(StringComparer.Ordinal) { ["remender"] = 0.8, ["citizen"] = 0.2, ["unmatched"] = 1.0 };
        string equation = maas.Data.RecallList.Equation([("citizen", 0.5), ("remender", 0.9)], weights, 0.61);
        Assert.Equal("W = (0.9·0.8 + 0.5·0.2) / 2 = 0.41 | P = 0.61 | S = max(W, P) = 0.61", equation);

        string notSent = "Memory 1, a saved fact: score 0.6100, from its meaning\n"
            + "  Its words: 0.4100\n  Its meaning: 0.6100\n  Equation: " + equation + "\n  Tier: Gold\n\n"
            + "Not packed, the next 1:\n"
            + "  0.3000, a saved fact: \"Alex has a husky.\"; words 0.3000, meaning 0.2000; past the 3 packed\n"
            + "    Equation: W = 0.6·0.5 / 1 = 0.3 | P = 0.2 | S = max(W, P) = 0.3\n";
        var lines = maas.Data.RecallScoreLines.Read(notSent);
        Assert.Equal(equation, Assert.Single(lines).Equation);
        Assert.Equal("Gold", lines[0].Tier);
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
            + "Memory 3, a saved fact: score 0.5800, from its words\n"
            + "  Its words: 0.5800, closest words times 1\n"
            + "  Its meaning: 0.1521\n\n"
            + "Not packed, the next 1:\n"
            + "  0.5421, a saved fact from 2026-12-08 12:46 UTC: \"Alex wants the legend aligned.\"; words 0.3755, meaning 0.5421; past the 3 packed\n"
            + "----------------------------\nTook 11069 ms";

        Assert.Equal(new[]
        {
            new maas.Data.RecallScoreLine("Memory 1", 0.5963, 0.5963, 0.5242, "its words", "a past conversation", WordsSum: "14.0343 ÷ 23.5339"),
            new maas.Data.RecallScoreLine("Memory 2", 0.5783, 0.5783, 0.4457, "its words", "a past conversation", WordsSum: "13.6091 ÷ 23.5339"), // a sum on its heading's line
            new maas.Data.RecallScoreLine("Memory 3", 0.58, 0.58, 0.1521, "its words", "a saved fact"),
        }, maas.Data.RecallScoreLines.Read(notSent));
    }

    // A run stored before its recall record kept its chunks still shows them, read back from the Packed Prompt's Chunks block.
    [Fact]
    public void A_packed_prompts_chunks_are_read_back_from_its_chunks_block()
    {
        string packed = "What is the country of citizenship of Rick Remender?\n\nChunks:\n2026-12-06 · fact · Rick Remender is a citizen of Italy.\n2026-12-05 · fact · Rick Remender was born in California.";

        var report = maas.Data.PackedPromptReport.Of(packed, string.Empty);

        Assert.Equal(new[] { ("fact", "Rick Remender is a citizen of Italy.", "2026-12-06"), ("fact", "Rick Remender was born in California.", "2026-12-05") },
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

        Assert.Contains("  0.5812 · 2026-12-06 · fact · Alex's favorite band is the Beatles.", text, StringComparison.Ordinal);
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
                    : Task.FromResult(AnswerRows("Source,Said,Heading,Line,SavedBy", """["decision-ships-at-dawn","2026-12-20T10:00:00Z","Ships leave at dawn","No approval is needed.","eve"]"""));
            return Task.FromResult(query.Contains("QueueItems", StringComparison.Ordinal)
                ? AnswerRows("Source,Said,Heading,Line,SavedBy,TitleBy", """["queue q-1","2026-12-23T10:00:00Z","The harbor lamp","The owner said the lamp may go green.","eve","eve"],["queue q-2","2026-12-23T10:00:00Z","The harbor bell","The owner likes far things.","eve","eve"]""")
                : AnswerRows("Said,Chunk,Prompt,Similarity", """["2026-12-24T10:00:00Z","Alex approved the green lamp.","yes, \"green\" is fine",0.9]"""));
        }, (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(text => new TextEmbedding(text.Contains("far", StringComparison.Ordinal) ? [0, 1] : text.Contains("dawn", StringComparison.Ordinal) ? [0.5, 0.5] : [1, 0], "")).ToArray()));

        string text = (await find.FindAsync(new JsonObject { ["userId"] = "alex", ["question"] = "Do you approve turning the harbor lamp \"green\"?", ["timeZone"] = "America/Chicago" }, CancellationToken.None))!.GetValue<string>();

        Assert.Contains("1. queue q-1, written by the owner or eve, 2026-12-23 04:00, 1.00: The harbor lamp: The owner said the lamp may go green.", text, StringComparison.Ordinal);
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
                : query.Contains("QueueItems", StringComparison.Ordinal) ? AnswerRows("Source,Said,Heading,Line,SavedBy,TitleBy", """["queue q-1","2026-12-23T10:00:00Z","The harbor lamp","The owner said green is fine.","eve","eve"]""") : []);
        }, (texts, _) =>
        {
            Interlocked.Increment(ref embeddingCalls);
            return Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(text => new TextEmbedding(text.Contains("bell", StringComparison.Ordinal) ? [0, 1] : [1, 0], "")).ToArray());
        });

        string text = (await find.AskedAsync(new JsonObject { ["userId"] = "alex", ["timeZone"] = "America/Chicago" }, CancellationToken.None))!.GetValue<string>();

        Assert.StartsWith("2 questions put to them in the last 24 hours", text, StringComparison.Ordinal);
        Assert.Contains("1. 2026-12-24 14:00: Shall the bell ring?\n   Nothing near was said or decided before it.", text, StringComparison.Ordinal);
        Assert.Contains("2. 2026-12-24 16:00: The lamp is built. Shall it go green?\n   queue q-1, written by the owner or eve, 2026-12-23 04:00, 1.00: The harbor lamp: The owner said green is fine.", text, StringComparison.Ordinal);
        // Both of the queue's reads, the lines and who first wrote them, end at the question's own moment.
        Assert.Equal(2, asked.Count(query => query.Split("QueueItems | where SavedAt < datetime(2026-12-24T2").Length == 3));
        Assert.Equal(2, asked.Count(query => query.Contains("and Created < datetime(2026-12-24T2", StringComparison.Ordinal)));
        Assert.Equal(2, embeddingCalls); // the questions, then the lines, however many questions there are
    }

    // A line that got no vector was never compared, so it is named as not searched rather than passed over as nothing decided.
    [Fact]
    public async Task A_line_that_got_no_vector_is_not_called_nothing_said()
    {
        var find = new FindAnswer((query, _) => Task.FromResult(query.Contains("QueueItems", StringComparison.Ordinal)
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
    [InlineData("DECISIONS.md", "DECISIONS.md", ", written by the owner or eve")]                                                       // the file the first ones came from
    [InlineData("Harbor Pilot 3", "Harbor Pilot 3", ", written by Harbor Pilot 3, a proposal that settles nothing")]                    // a kind of name not known yet
    public async Task A_decision_says_who_wrote_it_down(string savedBy, string savers, string expected)
    {
        var find = new FindAnswer((query, _) => Task.FromResult(query.StartsWith("Decisions", StringComparison.Ordinal)
                ? AnswerRows("Source,Said,Heading,Line,SavedBy,Savers", $$"""["decision-green-lamp","2026-12-23T10:00:00Z","The harbor lamp","He agreed to green.","{{savedBy}}","{{savers}}"]""") : []),
            (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding([1, 0], "")).ToArray()));

        string text = (await find.FindAsync(new JsonObject { ["userId"] = "alex", ["question"] = "Shall the harbor lamp go green?" }, CancellationToken.None))!.GetValue<string>();

        Assert.Contains($"1. decision-green-lamp{expected}, 2026-12-23", text, StringComparison.Ordinal);
    }

    // A line of the queue, and the title read with it, say who first wrote them, so one of eve's own is never taken for the owner.
    [Theory]
    [InlineData("23bee914-0000-0000-0000-000000000000", "eve", ", written by the owner or eve")]                                                                                  // both his or eve's
    [InlineData("Developer 3", "eve", ", written by Developer 3, a proposal that settles nothing")]                                                                               // the line one of eve's own
    [InlineData("eve", "Developer 3", ", written by the owner or eve, its title by Developer 3, a proposal that settles nothing")]                                                // the title alone
    [InlineData("Worker 3", "Developer 3", ", written by Developer 3, a proposal that settles nothing")]                                                                          // both the same one's
    [InlineData("", "eve", ", written by somebody unnamed, a proposal that settles nothing")]                                                                                     // no writer kept
    public async Task A_line_of_the_queue_says_who_wrote_it(string savedBy, string titleBy, string expected)
    {
        var find = new FindAnswer((query, _) => Task.FromResult(query.Contains("QueueItems", StringComparison.Ordinal)
                ? AnswerRows("Source,Said,Heading,Line,SavedBy,TitleBy", $$"""["queue q-1","2026-12-23T10:00:00Z","The harbor lamp","The owner agreed to green.","{{savedBy}}","{{titleBy}}"]""") : []),
            (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding([1, 0], "")).ToArray()));

        string text = (await find.FindAsync(new JsonObject { ["userId"] = "alex", ["question"] = "Shall the harbor lamp go green?" }, CancellationToken.None))!.GetValue<string>();

        Assert.Contains($"1. queue q-1{expected}, 2026-12-23", text, StringComparison.Ordinal);
    }

    // The line written when an item is freed quotes another's words in the name of whoever ended it, so it is known by its opening and never read as an answer.
    [Fact]
    public void The_line_that_frees_an_item_is_left_out_of_the_answers()
    {
        var waiting = new maas.Data.QueueItem("q-1", DateTimeOffset.UnixEpoch, "Developer 3", "Eve", "harbor", "The lamp", "", 1, "Waiting", "The owner agreed to green", "", "", ["q-2"]);
        var ended = waiting with { ItemId = "q-2", Title = "The bell", Status = "Done", WaitsOn = [] };

        string line = Assert.Single(maas.Data.QueueTable.Freed([waiting, ended], ended, "eve", DateTimeOffset.UnixEpoch)).Comment;

        Assert.StartsWith(maas.Data.EarlierAnswers.Freed, line, StringComparison.Ordinal);
        Assert.Contains($"not(Line startswith \"{maas.Data.EarlierAnswers.Freed}\")", maas.Data.EarlierAnswers.QueueQuery(["lamp"]), StringComparison.Ordinal);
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

    // The summarizer is told who spoke, so a fact names the person rather than "the speaker"; with no name the words go alone.
    [Theory]
    [InlineData("Alex Doe", "Speaking: Alex Doe\nMy favorite band is the Beatles.")] // a named person
    [InlineData("", "My favorite band is the Beatles.")] // no name known
    public void The_summarizer_is_told_who_spoke(string speaker, string expected)
        => Assert.Equal(expected, maas.Data.TurnSummary.Prompt("My favorite band is the Beatles.", speaker));

    // The day a side was said goes on its own line after who said it, so a chunk about what someone did or planned can say when.
    [Fact]
    public void The_summarizer_is_told_the_day_it_was_said()
        => Assert.Equal("Speaking: Alex\nOn: 2026-12-07\nI am working through a checklist.", maas.Data.TurnSummary.Prompt("I am working through a checklist.", "Alex", "2026-12-07"));

    // Chunks are made with no cap: a long side is summarized in pieces that together hold every word, each ending at a line or a space and each
    // naming who spoke; a short side is one piece.
    [Theory]
    [InlineData(1, "a short side")]
    [InlineData(5, "a side five pieces long")]
    public void A_long_side_is_summarized_in_pieces_that_keep_every_word(int pieceCount, string equivalenceClass)
    {
        string line = new string('x', 99);
        int lines = pieceCount == 1 ? 3 : (maas.Data.TurnSummary.PieceLength / 100) * pieceCount - 1;
        string text = string.Join("\n", Enumerable.Repeat(line, lines));

        var prompts = maas.Data.TurnSummary.Prompts(text, "Alex");
        var pieces = maas.Data.TurnSummary.Pieces(text);

        Assert.True(prompts.Count == pieceCount, $"{equivalenceClass}: {prompts.Count}");
        Assert.All(prompts, prompt => Assert.StartsWith("Speaking: Alex\n", prompt, StringComparison.Ordinal));
        Assert.All(pieces, piece => Assert.True(piece.Length <= maas.Data.TurnSummary.PieceLength));
        Assert.Equal(text.Replace("\n", string.Empty), string.Concat(pieces).Replace("\n", string.Empty));
    }

    // A long prompt's pile stays under Data Explorer's request size: at most MostWordsSearched words, each vector's numbers cut to five places.
    [Fact]
    public void A_long_prompts_pile_is_capped_and_its_vectors_shortened()
    {
        var vector = new JsonArray(Enumerable.Range(0, 3072).Select(index => (JsonNode?)JsonValue.Create(-0.0123456789 + index * 1e-9)).ToArray());
        var words = Enumerable.Range(0, 40).Select(index => new maas.Data.PromptWord($"word{index}", "Noun", vector.DeepClone(), string.Empty)).ToList();

        string pile = maas.Data.ChunkRecall.Pile([0.1], words, "ash", "current", 0.9);

        Assert.Equal(maas.Data.RecallQueries.MostWordsSearched, pile.Split("dynamic([-0.01235,", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("word30", pile, StringComparison.Ordinal);
        Assert.True(pile.Length < 1_200_000, $"{pile.Length:N0} characters");
    }

    // A run that names its own settings is ranked with them; one that names none reads Packing's.
    [Theory]
    [InlineData(0.25, 8, 0.5, 1, "real(0.25)|8|real(0.5)|1")] // a run's own settings, every one
    [InlineData(null, null, null, 0, "real(-1.0)|0|real(-1.0)|0")] // a turn packed alone, the rest Packing's
    [InlineData(null, null, null, null, "real(-1.0)|0|real(-1.0)|-1")] // chat, which names none
    public void A_runs_own_settings_are_what_recall_reads(double? similarity, int? cap, double? eveWeight, int? turnsBefore, string settings)
    {
        var lines = maas.Data.RecallQueries.Settings(new maas.Data.RecallOverrides(similarity, cap, eveWeight, turnsBefore)).Split('\n');
        var values = settings.Split('|');

        Assert.Equal([$"let similarity = {values[0]};", $"let packedTurns = {values[1]};", $"let eveWeight = {values[2]};", $"let turnsBefore = {values[3]};"], lines.Take(4));
    }

    // A packed turn says which of the prompt's nouns its meaning is close to; a noun's own row is its vector, never a turn.
    [Fact]
    public void A_packed_turn_names_its_noun_and_a_nouns_row_is_its_vector()
    {
        var read = EnrichPrompt.ReadPack([NounRow("frog", [0.5]), NounRow("moose", null, "throttled"), Pack("packed", "t1", order: 1, similarity: 0.6, noun: "frog")]);

        Assert.StartsWith("its meaning is 0.600 similar to the prompt's noun frog, at or over the threshold 0.500", read.Packed.Single()["packReason"]!.GetValue<string>());
        Assert.Equal(["frog", "moose"], read.NounEmbeddings.Select(noun => noun["noun"]!.GetValue<string>()).ToArray());
        Assert.Equal("throttled", read.NounEmbeddings[1]["embeddingError"]!.GetValue<string>());
        Assert.Equal(["t1"], read.SimilarCandidates.Select(turn => turn["turnId"]!.GetValue<string>()).ToArray());
        Assert.Equal("frog", read.SimilarCandidates.Single()["noun"]!.GetValue<string>());
    }

    // fnPack's packed turns in its order, each with its turns before just ahead of it, earliest first, and the turns the cap cut; every row
    // carries the same cap, as fnPack writes it.
    [Fact]
    public void Each_packed_turn_reads_after_its_turns_before_and_the_cut_say_why()
    {
        var read = EnrichPrompt.ReadPack(
        [
            Pack("packed", "second", order: 2, similarity: 0.5, cap: 2),
            Pack("packed", "first", order: 1, similarity: 0.7, cap: 2),
            Pack("turn before", "first-1", precedes: "first", hop: 1, cap: 2),
            Pack("turn before", "first-2", precedes: "first", hop: 2, cap: 2),
            Pack("cut", "third", order: 3, similarity: 0.45, cap: 2),
        ]);

        Assert.Equal("first-2,first-1,first,second", string.Join(",", read.Packed.Select(turn => turn["turnId"]!.GetValue<string>())));
        Assert.Equal(2, read.LeadIns);
        Assert.EndsWith("cut, because only the first 2 recalled turn(s) are packed", read.Cut.Single()["packReason"]!.GetValue<string>());
    }

    // A turn recalled in its own right and also the turn before another is packed once, at its first place, so Claude never reads it twice.
    [Fact]
    public void A_turn_both_recalled_and_a_turn_before_is_packed_once()
    {
        var read = EnrichPrompt.ReadPack(
        [
            Pack("packed", "earlier", order: 1, similarity: 0.7),
            Pack("packed", "later", order: 2, similarity: 0.6),
            Pack("turn before", "earlier", precedes: "later", hop: 1),
        ]);

        Assert.Equal("earlier,later", string.Join(",", read.Packed.Select(turn => turn["turnId"]!.GetValue<string>())));
        Assert.Equal(0, read.LeadIns);
    }

    // A close turn is marked packed only when fnPack packed it, since fnPack alone applies the bar and the cap.
    [Theory]
    [InlineData("packed", true)] // over the bar, within the cap
    [InlineData("cut", false)] // over the bar, past the cap
    [InlineData("not picked", false)] // under the bar
    public void A_meaning_candidate_is_packed_only_when_fnpack_packed_it(string outcome, bool packed)
    {
        var read = EnrichPrompt.ReadPack([Pack(outcome, "t1", order: outcome == "not picked" ? null : 1, meaningRank: 1, similarity: 0.6)]);

        Assert.Equal(packed, JsonKinds.IsTruthy(read.SimilarCandidates.Single()["packed"]));
    }

    // A run's recall settings are read from the request and Chat's absent ones are none, so a trial can override recall and Chat uses Configure's.
    [Fact]
    public void The_run_recall_settings_are_read_from_the_enrich_request()
    {
        var read = EnrichEntryPoints.ReadRecallOverrides(new JsonObject { ["prompt"] = "p", ["recallSimilarity"] = 0.25, ["recallPackedTurns"] = 8, ["recallEveWeight"] = 0.5, ["recallTurnsBefore"] = 1, ["recallMethod"] = "both" });

        Assert.Equal(new maas.Data.RecallOverrides(0.25, 8, 0.5, 1), read); // a method sent by an older client is not read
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
        // No transcript is searched, so no turn is a candidate; recall reads chunks alone.
        Assert.Empty(result["similarCandidates"]!.AsArray());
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
        Assert.Empty(result["similarCandidates"]!.AsArray());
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
            ["turns"] = "1 packed, 0 Turn Before",
            ["embedding"] = "",
            ["steps"] = EnrichEntryPoints.StepsShown([("read instructions", 2, 60), ("parse nouns", 0, 80)]),
            ["totalMs"] = 81,
        };

        Assert.Equal(
            "Packed Prompt\nhow many dogs\n\nInstructions: Be brief. | Answer first.\n\nRemembered\n2026-10-10 18:00 UTC · you: My dog | Max\n" + EnrichEntryPoints.SectionRule + "\n"
            + "Took 81 ms\n• parse nouns: 80 ms (0–80)\n• read instructions: 58 ms (2–60)\n" + EnrichEntryPoints.SectionRule + "\n• nouns: dogs\n• turns: 1 packed, 0 Turn Before",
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

    // One row as fnPack returns it, its settings on every row as fnPack writes them.
    private static JsonObject Pack(string outcome, string turnId, int? order = null, int? meaningRank = null, double? similarity = null,
        string noun = "", string[]? nouns = null, string precedes = "", int? hop = null, int cap = 5,
        string timestamp = "2026-10-16T09:05:00Z", string prompt = "", string response = "") => new()
    {
        ["Outcome"] = outcome,
        ["TurnId"] = turnId,
        ["Timestamp"] = timestamp,
        ["Prompt"] = prompt.Length > 0 ? prompt : "the prompt " + turnId,
        ["Response"] = response.Length > 0 ? response : "the answer " + turnId,
        ["Precedes"] = precedes,
        ["Hop"] = hop,
        ["PackOrder"] = order,
        ["Noun"] = noun,
        ["MeaningRank"] = meaningRank ?? (similarity is null ? null : order),
        ["Similarity"] = similarity,
        ["PromptSimilarity"] = similarity,
        ["ResponseSimilarity"] = null,
        ["Bar"] = 0.5,
        ["Cap"] = cap,
        ["EveWeight"] = 1.0,
        ["Nouns"] = new JsonArray((nouns ?? []).Select(noun => (JsonNode?)JsonValue.Create(noun)).ToArray()),
        ["Before"] = 2,
    };

    // One of the prompt's nouns as fnPack returns it, ahead of the turns: its vector, or none and embed_text's reason.
    private static JsonObject NounRow(string noun, double[]? embedding, string error = "") => new()
    {
        ["Outcome"] = maas.Data.PackFunction.NounOutcome,
        ["Noun"] = noun,
        ["Embedding"] = embedding is null ? null : new JsonArray(embedding.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
        ["EmbeddingError"] = error,
        ["Bar"] = 0.5,
        ["Cap"] = 5,
        ["EveWeight"] = 1.0,
    };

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

    private static EnrichHost Host(int foundryStatus = 200, bool unreachable = false, TokenCredential? credential = null, ConcurrentQueue<byte[]>? sent = null)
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
                RoutedKustoScript.Frames(["Bar", "Cap", "EveWeight", "TurnsBefore"], [[0.5, 5, 1.0, 2]]));
            kusto.Reply(csl => csl.Contains("| project TurnId, Timestamp, ConversationId", StringComparison.Ordinal), 200, RoutedKustoScript.Frames(
                ["TurnId", "Timestamp", "ConversationId", "PreviousTurnId", "Prompt", "Response", "Answered"],
                [["past-1", "2026-10-10T18:00:00Z", "c1", "", "A frog visited", "I remember it", true]]));
            kusto.Reply(csl => csl == "print Ready = 1", 200, RoutedKustoScript.Frames(["Ready"], [[1]]));
        }

        var client = new NonRetryingKustoClient(new HttpClient(kusto), credential ?? new ScopeEchoCredential(), KustoUri, "evededb");
        var embed = foundry.Embed(credential ?? new ScopeEchoCredential());
        Func<IReadOnlyList<byte[]>, CancellationToken, Task> send = (records, _) =>
        {
            foreach (var record in records)
                sent?.Enqueue(record);
            return Task.CompletedTask;
        };
        return new EnrichHost(new EnrichEntryPoints(client, embed, send, () => new DateTime(2026, 10, 2, 12, 0, 0, DateTimeKind.Utc), () => "log-1"), kusto, foundry);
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
                    ? [new JsonObject { ["Bar"] = 0.5, ["Cap"] = 5, ["EveWeight"] = 1.0, ["TurnsBefore"] = 2 }]
                : query.Contains("| project TurnId, Timestamp, ConversationId", StringComparison.Ordinal) ? Copy(Said)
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
        => new() { ["TurnId"] = turnId, ["Timestamp"] = timestamp, ["ConversationId"] = "c1", ["PreviousTurnId"] = "", ["Prompt"] = prompt, ["Response"] = response, ["Answered"] = true };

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
