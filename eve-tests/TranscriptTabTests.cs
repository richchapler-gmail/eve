namespace maas.Tests;

// Exercises transcript paging and display behavior through the pure query and view helpers.
public sealed class TranscriptTabTests
{
    // Search reads the prompt, the response, the TurnId and the turn's chunks, and filters before paging, so a match on a later page is still found.
    [Fact]
    public void SearchReadsEveryTextAndTheChunksBeforePaging()
    {
        string query = maas.Data.TranscriptPageQuery.Build("Transcripts", 50, 25, " Max ");
        const string filter = "| where Prompt contains \"Max\" or Response contains \"Max\" or TurnId contains \"Max\" or TurnId in ((Chunks | where Chunk contains \"Max\" | distinct TranscriptId))";
        Assert.Contains(filter, query);
        Assert.True(query.IndexOf("by ExchangeId", StringComparison.Ordinal) < query.IndexOf(filter, StringComparison.Ordinal));
        Assert.True(query.IndexOf(filter, StringComparison.Ordinal) < query.IndexOf("| order by Timestamp desc", StringComparison.Ordinal));
        Assert.Contains("| where RowNumber > 50", query);
        Assert.Contains("| take 26", query);
        Assert.Contains("Role == 'Exchange'", query, StringComparison.Ordinal);
    }

    // The page's rows are worked out once and kept, so each lookup reads the same cut rows rather than the whole table again.
    [Fact]
    public void APageWorksOutItsRowsOnceAndKeepsThem()
    {
        string query = maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 25);
        Assert.Contains("let TranscriptPage = materialize(Transcripts", query, StringComparison.Ordinal);
        Assert.Contains("| take 26);", query, StringComparison.Ordinal);
    }

    // Each vectorized text's cell shows its first numbers once made and pending until then.
    [Theory]
    [InlineData(3072L, "-0.0422 | -0.0076 …")] // the Prompt's vector made
    [InlineData(null, "pending")] // the Prompt not yet embedded
    public void EachVectorCellShowsItsFirstNumbersOrWhyItHasNone(long? prompt, string promptCell)
    {
        var vectors = new maas.Data.TranscriptVectors(prompt, 3072) { PromptStart = "-0.0422 | -0.0076" };

        Assert.Equal(promptCell, vectors.PromptCell);
    }

    // An empty Packed Prompt and its missing scores each say why, so a failed enrich_prompt is read on the page rather than guessed.
    [Fact]
    public void AnEmptyPackedPromptSaysWhyAndSoDoesItsScore()
    {
        Assert.StartsWith("Not Enriched: answered without memory", maas.Data.TranscriptPlaceholders.PackedPromptMissing(packerRan: false));
        Assert.StartsWith("empty: the packer ran", maas.Data.TranscriptPlaceholders.PackedPromptMissing(packerRan: true));
        Assert.Equal("not applicable", maas.Data.TranscriptPlaceholders.WhyPacked(hasPackedPrompt: false));
    }

    // A summary's facts, one to a line as the model writes them, read on one line set apart by pipes.
    [Fact]
    public void ASummaryReadsOnOneLineSetApartByPipes()
        => Assert.Equal("Rex is a bloodhound. | Max is a husky.", maas.Data.TranscriptLanes.OneLine("Rex is a bloodhound.\n\nMax is a husky.\n"));

    // The page reads the length of both vectors, so a turn shows them without a second query, and names no column Transcripts no longer has.
    [Fact]
    public void PageQueryCarriesVectorLengthsAndNoRetiredColumn()
    {
        string query = maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 50);
        foreach (string column in new[] { "array_length(PromptEmbedding)", "array_length(ResponseEmbedding)" })
            Assert.Contains(column, query);
        Assert.DoesNotContain(maas.Deploy.DataExplorerSchemaScript.ColumnDrops, drop => query.Contains(drop.Column, StringComparison.Ordinal));
    }

    // A blank search is the same query as no search, so clearing the box returns the recent turns.
    [Theory]
    [InlineData(null)] // No search preserves the normal page query
    [InlineData("   ")] // Whitespace clears the search
    public void BlankSearchPreservesTheRecentTurnPage(string? search)
    {
        Assert.Equal(maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 50),
            maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 50, search));
    }

    // Typed search text stays inside its quoted literal, so a quote or a pipe cannot change the query.
    [Fact]
    public void SearchTextCannotBreakOutOfItsKustoLiteral()
    {
        string input = "a\"\\\n' | take 1";
        string literal = maas.Data.KustoText.Quote(input);
        string query = maas.Data.TranscriptPageQuery.Build("Transcripts", -3, 500, input);
        Assert.Contains($"Prompt contains {literal}", query);
        Assert.Contains($"Response contains {literal}", query);
        Assert.Contains($"TurnId contains {literal}", query);
        Assert.Contains("| where RowNumber > 0", query);
        Assert.Contains("| take 101", query);
    }

    // The page filters on the chosen channel before it is cut, and looks up each row's answer tokens only after, so a page costs one Costs read per row it shows.
    [Theory]
    [InlineData("windows", true)] // a channel the tab offers filters the rows
    [InlineData("telephone", false)] // the phone, which the tab no longer offers, is ignored
    [InlineData("' or 1==1", false)] // anything else is ignored rather than written into the query
    public void APageReadsItsChannelAndLooksUpTokensAfterItIsCut(string channel, bool filtered)
    {
        string query = maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 25, null, channel);

        Assert.Equal(filtered, query.Contains($"| where Channel == \"{channel}\"", StringComparison.Ordinal));
        Assert.True(query.IndexOf("| take 26", StringComparison.Ordinal) < query.IndexOf("| lookup kind=leftouter (Costs", StringComparison.Ordinal));
        Assert.Contains("TimingSpans", query, StringComparison.Ordinal);
    }

    // The page lists only the chosen users' turns, filtered before the turns are grouped; no users chosen is everyone's.
    [Fact]
    public void APageListsOnlyTheChosenUsersTurns()
    {
        Assert.Contains("| where (UserId in (\"ash\", \"tr-1\") or (isempty(UserId) and tostring(Payload.UserId) in (\"ash\", \"tr-1\")))\n| extend RowPrompt",
            maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 25, null, null, ["ash", "tr-1"]), StringComparison.Ordinal);
        Assert.DoesNotContain("UserId in", maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 25), StringComparison.Ordinal);
    }

    // What is typed to find a transcript becomes the words it must hold and the day it was said; a day with no year is the last one there was.
    [Theory]
    [InlineData("  boat  shed, boat", "boat|shed", null)] // several words, each once, in the order typed
    [InlineData("\u201cgreen shed\u201d boat", "green shed|boat", null)] // a phone's quotation marks keep words together
    [InlineData("say \"green", "say|green", null)] // a mark never closed is only a mark
    [InlineData("December 22", "", "2026-12-22")] // a day alone, last year's since this year's is still to come
    [InlineData("boat dec. 22nd, 2025 shed", "boat|shed", "2025-12-22")] // a day among words, with its year
    [InlineData("1/1 boat", "boat", "2027-01-01")] // today, in numbers
    [InlineData("2026-02-28", "", "2026-02-28")] // a day as Logs writes one
    [InlineData("February 29", "", "2024-02-29")] // the last leap day
    [InlineData("February 30", "February|30", null)] // no calendar holds it, so it is two words
    [InlineData("24/7 on-call", "24/7|on-call", null)] // numbers that are no day
    [InlineData("\"December 22\"", "December 22", null)] // a day in marks is found as it stands
    [InlineData("maybe 5", "maybe|5", null)] // a month's letters inside another word
    public void WhatIsTypedIsReadIntoWordsAndADay(string typed, string words, string? day)
    {
        var search = maas.Data.TranscriptSearch.Read(typed, new DateOnly(2027, 1, 1));

        Assert.Equal((words, day), (string.Join("|", search.Words), search.Day?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
    }

    // Every search is the person's own alone and one read a page; a word is quoted, a day is the person's own midnight to midnight, and an id reads all that was pasted.
    [Fact]
    public void ASearchReadsOnlyThePersonsOwnAndKeepsItsWordsQuoted()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
        string Query(string typed, int page = 0) => maas.Data.TranscriptSearch.Read(typed, new DateOnly(2027, 1, 1)).Query("ash", page, zone);

        string found = Query("don\u2019t a\"|take", 2);
        Assert.Contains("(UserId == \"ash\" or (isempty(UserId) and tostring(Payload.UserId) == \"ash\"))", found, StringComparison.Ordinal);
        Assert.Contains("Prompt contains \"don\u2019t\" or Prompt contains \"don't\"", found, StringComparison.Ordinal);
        Assert.Contains("contains \"a\\\"|take\"", found, StringComparison.Ordinal);
        Assert.Contains("| where Row > 100\n| take 51", found, StringComparison.Ordinal);
        Assert.Equal(2, found.Split("where UserId == \"ash\" and (Chunk contains").Length - 1);
        Assert.Contains("Timestamp >= datetime(2026-07-04T05:00:00Z) and Timestamp < datetime(2026-07-05T05:00:00Z)", Query("July 4"), StringComparison.Ordinal);
        string all = Query(""), one = Query("0123456789abcdef0123456789abcdef");
        Assert.DoesNotContain("Memories", all, StringComparison.Ordinal);
        Assert.Contains("| where TurnId == \"0123456789abcdef0123456789abcdef\"", one, StringComparison.Ordinal);
        Assert.Contains("Pasted = Pasted\n", one, StringComparison.Ordinal);
    }

    // Markdown is stripped for display and nowhere else, because the stored response is evidence and a corpus tidied on the way in cannot answer what the model actually returned.
    [Theory]
    [InlineData("**Robin** and **Sam**", "Robin and Sam")] // asterisk bold
    [InlineData("*Portland*", "Portland")] // asterisk italic
    [InlineData("***both***", "both")] // bold and italic together
    [InlineData("__bold__ and _italic_", "bold and italic")] // underscore bold and italic
    [InlineData("call `Strip(text)` first", "call Strip(text) first")] // inline code
    [InlineData("### Heading", "Heading")] // heading
    [InlineData("- one", "one")] // bulleted list item
    [InlineData("1. one", "one")] // numbered list item
    [InlineData("> quoted", "quoted")] // block quote
    [InlineData("see [the docs](https://example.com/x)", "see the docs")] // link
    [InlineData("![a picture](https://example.com/p.png)", "a picture")] // image
    // Prose that only contains these characters is not markup and must come through untouched.
    [InlineData("snake_case_name stays", "snake_case_name stays")] // underscores inside a word
    [InlineData("run_test_ now", "run_test_ now")] // closing underscore before a space: the leading guard
    [InlineData("see _run_test now", "see _run_test now")] // opening underscore after a space: the trailing guard
    [InlineData("a well-known fact", "a well-known fact")] // hyphen inside a word
    [InlineData("issue #42 was closed", "issue #42 was closed")] // hash mid-line
    [InlineData("2 * 3 * 4", "2 * 3 * 4")] // spaced asterisks
    public void MarkdownComesOffTheDisplayString(string markdown, string expected)
    {
        Assert.Equal(expected, maas.Data.MarkdownPlainText.Strip(markdown));
    }

    // A fenced code block loses its fences and keeps its code, so a shown response keeps what it said.
    [Fact]
    public void AFencedBlockLosesItsFencesAndKeepsItsCode()
    {
        string stripped = maas.Data.MarkdownPlainText.Strip("before\n```csharp\nvar x = 1;\n```\nafter");

        Assert.Equal("before\nvar x = 1;\nafter", stripped);
    }

    // The spinner's "usually" is the median of how long the page's turns took to summarize; a turn sent again long after, or never summarized, does not count.
    [Fact]
    public void UsualSummarizingIsTheMedianOfRecentTurns()
    {
        var at = new System.DateTimeOffset(2026, 12, 6, 11, 0, 0, System.TimeSpan.Zero);
        maas.Data.TranscriptExchange Turn(int? seconds) => new(at, "", "", "", "", "", "", "", 0, "", "", "")
            { SummarizedAt = seconds is { } s ? at.AddSeconds(s) : null };

        Assert.Equal(System.TimeSpan.FromSeconds(8), maas.Data.TranscriptExchange.UsualSummarizing([Turn(6), Turn(8), Turn(20), Turn(null), Turn(3600)]));
        Assert.Null(maas.Data.TranscriptExchange.UsualSummarizing([Turn(null), Turn(3600)]));
    }

    // A turn with no Packed Prompt of its own, as every claude.ai turn is, is shown what enrich_prompt kept for the same person's words, or the
    // words its prompt begins with, in the half hour before it, looked up only for the page's rows.
    [Fact]
    public void APageTurnWithNoPackedPromptIsShownWhatEnrichPromptKept()
    {
        string query = maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 25);
        Assert.Contains("| where isempty(PackedPrompt)", query, StringComparison.Ordinal);
        Assert.Contains("PackedPrompts | project UserId", query, StringComparison.Ordinal);
        Assert.Contains("on UserId\n", query, StringComparison.Ordinal);
        Assert.Contains("indexof(Prompt, SavedPrompt) == 0", query, StringComparison.Ordinal);
        Assert.True(query.IndexOf("| take 26", StringComparison.Ordinal) < query.IndexOf("PackedPrompts", StringComparison.Ordinal));
        Assert.Contains("| extend PackedPrompt = iif(isempty(PackedPrompt), coalesce(SavedPackedPrompt, ''), PackedPrompt)", query, StringComparison.Ordinal);
    }

    // A summary's chunks are its lines, each read with the kind it is marked with, an unmarked line as a fact, a list marker taken off and a
    // heading such as "Salient facts:" left out, so no chunk is a heading.
    [Fact]
    public void ASummarysChunksAreItsLinesWithTheirKinds()
        => Assert.Equal(["fact Rex is a bloodhound.", "opinion Alex thinks Max is the smartest.", "fact Max is a husky.", "figurative Max runs the harbor."],
            maas.Data.Chunks.Lines("Salient facts:\n- fact: Rex is a bloodhound.\n\n* Opinion: Alex thinks Max is the smartest.\nMax is a husky.\njoke: Max runs the harbor.\n").Select(line => $"{line.Kind} {line.Text}"));

    // The chunking model once wrote its own thinking as chunks, about one a day, and said a line twice; neither is a memory, and a true one using its words is.
    [Theory]
    [InlineData("Wait, I need to follow rules: the speaker is Alex.", false)]                             // opens by taking itself back
    [InlineData("fact: Hmm \u2014 let me reconsider: the text names no place.", false)]                  // marked with a kind, and a dash
    [InlineData("The speaker is \"the answer\", so claims are written without attribution.", false)]    // says who the speaker is
    [InlineData("Rex is a beagle. NONE. Wait, the format requires one line.", false)]                     // takes back its NONE
    [InlineData("The memory \"Wait, I need to follow rules\" was a model talking to itself.", true)]    // quotes it
    [InlineData("The speaker's fonts are not the problem.", true)]                                        // a true memory of a speaker
    [InlineData("Wait-listed guests are told on Friday.", true)]                                          // a word that opens the same way
    [InlineData("Waiting on checks shows at the top.", true)]                                             // and another
    public void AModelsTalkToItselfIsNoChunk(string line, bool kept)
        => Assert.Equal(kept ? ["Rex barks.", line] : ["Rex barks."], maas.Data.Chunks.Of($"Rex barks.\n{line}\nfact: rex  barks"));

    // A page's chunks arrive as Data Explorer packed them, in any order, and are shown in their place order; what cannot be read is none.
    [Theory]
    [InlineData("""[{"Position":2,"Chunk":"Max is a husky.","Kind":"fact","VectorStart":"0.1 | 0.2"},{"Position":1,"Chunk":"Rex is a bloodhound.","VectorStart":"0.3 | 0.4"}]""", "Rex is a bloodhound.|Max is a husky.")] // out of order
    [InlineData("", "")] // a turn summarized before the table
    [InlineData("not json", "")] // a cell that cannot be read
    public void APagesChunksReadInTheirPlaceOrder(string json, string expected)
        => Assert.Equal(expected, string.Join("|", maas.Data.Chunks.Read(json).Select(chunk => chunk.Chunk)));

    // The instructions packed read as pills, one each, and the rest of the Packed Prompt without them, so nothing is said twice.
    [Fact]
    public void The_packed_instructions_are_pills_and_not_said_twice()
    {
        const string packed = "There is a squirrel in my backyard\nInstructions: You are eve. | End the answer once it is answered.";

        Assert.Equal(["You are eve.", "End the answer once it is answered."], maas.Data.PackedInstructions.Of(packed));
        Assert.Equal("There is a squirrel in my backyard", maas.Data.PackedInstructions.Without(packed));
        Assert.Empty(maas.Data.PackedInstructions.Of("No instructions here"));
    }

    // The owner, on what recall packs: nothing kept is a fact, so a kind kept as fact reads statement everywhere it is shown, and goes back to its row as it was kept.
    [Theory]
    [InlineData("fact", "statement", "fact")] // the kind renamed
    [InlineData("", "statement", "fact")]     // a chunk from before kinds were kept
    [InlineData("opinion", "opinion", "opinion")] // any other kind keeps its word
    public void AFactIsShownAsAStatement(string kept, string shown, string back)
    {
        Assert.Equal((shown, back), (maas.Data.ChunkKinds.Shown(kept), maas.Data.ChunkKinds.Kept(shown)));
        Assert.Equal(shown, maas.Data.Chunks.Read($$"""[{"Position":1,"Chunk":"Rex barks.","Kind":"{{kept}}"}]""").Single().Kind);
        var rows = maas.Data.KustoTable.Read($$"""[{"TableKind":"PrimaryResult","Columns":[{"ColumnName":"Kind","ColumnType":"string"}],"Rows":[["{{kept}}"]]}]""");
        Assert.Equal(shown, maas.Data.OperationalAnswer.Rows(rows, 0, ["Kind"], [])["rows"]![0]!["Kind"]!.GetValue<string>());
    }

    // The memories packed read as pills of their kind, whole with place and stamp on hover, and the rest of the Packed Prompt without them.
    [Fact]
    public void The_packed_memories_are_pills_and_not_said_twice()
    {
        const string packed = "#1, Summary (202612100631): Asked: what next?\n#2, Fact (202612100558): The man asks true false questions\n\nnext question?";

        var pills = maas.Data.PackedMemoryPills.Of(packed);
        Assert.Equal(["summary Asked: what next?", "statement The man asks true false questions"], pills.Select(pill => $"{pill.Kind} {pill.Chunk}"));
        Assert.StartsWith("#1, ", pills[0].Tip, StringComparison.Ordinal);
        Assert.Equal("next question?", maas.Data.PackedMemories.Lead(packed));
    }

    // Why is one brief line, not the times the chart draws nor each memory's score the Scores show; nothing packed says why from the nouns.
    [Theory]
    [InlineData("Nothing was packed.\n----------------------------\nTook 696 ms\n• parse prompt: 108 ms\n----------------------------\n• nouns: squirrel | backyard\n• turns: 0 packed",
        "Nothing was packed: no memory of yours shares squirrel or backyard, and none came close enough to the prompt in meaning.")] // nothing packed, nouns looked for
    [InlineData("Nothing was packed.\n----------------------------\nTook 696 ms",
        "Nothing was packed: the prompt named nothing to look for, and no memory of yours came close enough to it in meaning.")] // nothing packed, no nouns
    [InlineData("How memories were picked: the 5 best.\n\nMemory 1, a saved fact: score 0.61\n----------------------------\nTook 1200 ms",
        "How memories were picked: the 5 best.")] // packed: how they were picked, the scores and times left to their own boxes
    public void Why_is_one_brief_line(string notSent, string expected)
        => Assert.Equal(expected, maas.Data.TranscriptPlaceholders.WhyBrief(notSent));

    // A turn's nouns and locations read as pills, nouns before locations, each saying whether its vector was cached, made for the turn, or missing.
    [Theory]
    [InlineData("""[{"Entity":"Ohio","Kind":"Location","Cache":"embedded"},{"Entity":"squirrel","Kind":"Noun","Cache":"missing"},{"Entity":"backyard","Kind":"Noun","Cache":"cached"}]""",
        "noun backyard, cached|noun squirrel, missing|location Ohio, embedded")] // nouns first, alphabetical, then locations
    [InlineData("", "")] // a turn with no nouns or locations
    [InlineData("not json", "")] // a cell that cannot be read
    public void A_turns_nouns_and_locations_say_whether_their_vectors_were_cached(string json, string expected)
        => Assert.Equal(expected, string.Join("|", maas.Data.TranscriptEntities.ReadShown(json).Select(entity => $"{entity.Kind} {entity.Entity}, {entity.Cache}")));

    // An entity's hover says it is about its vector, with the vector's first three numbers and where it stood.
    [Fact]
    public void An_entitys_hover_shows_its_vector()
    {
        var shown = maas.Data.TranscriptEntities.ReadShown("""[{"Entity":"squirrel","Kind":"Noun","Cache":"cached","VectorStart":"-0.0033, -0.0253, 0.01, ..."}]""");

        Assert.Equal("Vector -0.0033, -0.0253, 0.01, ...: already in the cache, so nothing was embedded", shown[0].Tip);
    }

    // The pressed list says each word in a line short enough to read down, in the legend's words.
    [Theory]
    [InlineData("cached", "squirrel, a noun: vector cached")]                                        // in the cache
    [InlineData("missing", "squirrel, a noun: no vector, so recall cannot find this turn by it")]   // never embedded
    public void An_entitys_line_is_short(string cache, string expected)
        => Assert.Equal(expected, maas.Data.TranscriptEntities.ReadShown($$"""[{"Entity":"squirrel","Kind":"Noun","Cache":"{{cache}}"}]""")[0].Line);

    // The page reads each turn's nouns and places with their vectors' standing, for the page's turns only, the person's and eve's apart.
    [Fact]
    public void The_page_reads_each_turns_entities_with_their_cache()
    {
        string query = maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 50);

        Assert.Contains("| where TranscriptId in ((TranscriptPage | project TurnId)) and Author in ('User', 'Eve')", query);
        Assert.Contains("Vectored < Said, 'cached', 'embedded'", query);
        Assert.Contains("PromptEntities, ResponseEntities", query);
    }

    // The page reads each turn's chunks from Chunks for the page's turns only, after the page is cut, each from its last summarizing.
    [Fact]
    public void ThePageReadsEachTurnsChunks()
    {
        string query = maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 25);
        Assert.Contains("(Chunks | where TranscriptId in ((TranscriptPage | project TurnId)) | extend Written = ingestion_time())", query, StringComparison.Ordinal);
        Assert.Contains("PromptChunks, ResponseChunks", query, StringComparison.Ordinal);
    }

    // Stripping markdown a second time changes nothing, so text that passes through twice is not damaged.
    [Fact]
    public void StrippingTwiceIsTheSameAsStrippingOnce()
    {
        string[] cases =
        [
            "**Robin** and **Sam**", // bold, twice on one line
            "***both***",                // bold and italic together
            "`**not bold**`",            // markers inside code stay
            "- **bold bullet**",         // a list item carrying bold
            "[label](http://x)",         // a link keeps its label
            "snake_case_name",           // underscores inside a word are not italics
            "text with ** stray",        // an unpaired marker
            "**a\nb**"                   // a span across a line break
        ];

        foreach (string original in cases)
        {
            string once = maas.Data.MarkdownPlainText.Strip(original);
            Assert.Equal(once, maas.Data.MarkdownPlainText.Strip(once));
        }
    }
}
