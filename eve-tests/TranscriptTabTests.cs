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

    // Each vectorized text's cell shows its first numbers once made, pending until then, and a summary the model found nothing in reads no meaningful chunks.
    [Theory]
    [InlineData(3072L, null, "-0.0422 | -0.0076 …", "pending")] // the Prompt made, nothing summarized yet
    [InlineData(3072L, 3072L, "-0.0422 | -0.0076 …", "no meaningful chunks")] // summarizing ran and found nothing in the Prompt
    public void EachVectorCellShowsItsFirstNumbersOrWhyItHasNone(long? prompt, long? responseSummary, string promptCell, string promptSummaryCell)
    {
        var vectors = new maas.Data.TranscriptVectors(prompt, 3072, null, responseSummary) { PromptStart = "-0.0422 | -0.0076", ResponseSummaryStart = "0.1 | 0.2" };

        Assert.Equal((promptCell, promptSummaryCell), (vectors.PromptCell, vectors.PromptSummaryCell));
    }

    // A side of the turn's summary is always shown: its words, else what is happening instead, so the turn keeps its shape as it fills.
    [Theory]
    [InlineData("Alex asked about the dog.", true, false, "Alex asked about the dog.")] // made: its words
    [InlineData("", false, true, "summarizing")] // being made now
    [InlineData("", true, false, "no summary made")] // made, with nothing on this side
    [InlineData("", false, false, "pending")] // not run yet
    public void ASummarySideReadsItsWordsOrWhatIsHappening(string half, bool summarized, bool summarizing, string shown)
        => Assert.Equal(shown, maas.Data.TranscriptPlaceholders.Summary(half, summarized, summarizing));

    // An empty Packed Prompt and its missing scores each say why, so a failed enrich_prompt is read on the page rather than guessed.
    [Fact]
    public void AnEmptyPackedPromptSaysWhyAndSoDoesItsScore()
    {
        Assert.StartsWith("Not Enriched: answered without memory", maas.Data.TranscriptPlaceholders.PackedPromptMissing(packerRan: false));
        Assert.StartsWith("empty: the packer ran", maas.Data.TranscriptPlaceholders.PackedPromptMissing(packerRan: true));
        Assert.Equal("nothing packed, so nothing scored", maas.Data.TranscriptPlaceholders.WhyPacked(hasPackedPrompt: false));
    }

    // A summary's facts, one to a line as the model writes them, read on one line set apart by pipes.
    [Fact]
    public void ASummaryReadsOnOneLineSetApartByPipes()
        => Assert.Equal("Rex is a bloodhound. | Max is a husky.", maas.Data.TranscriptLanes.OneLine("Rex is a bloodhound.\n\nMax is a husky.\n"));

    // The page reads each speaker's summary and the length of all four vectors, so a turn shows them without a second query.
    [Fact]
    public void PageQueryCarriesSummariesAndVectorLengths()
    {
        string query = maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 50);
        foreach (string column in new[] { "PromptSummary", "ResponseSummary", "array_length(PromptEmbedding)", "array_length(ResponseSummaryEmbedding)" })
            Assert.Contains(column, query);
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
        Assert.Contains("| where (UserId in (\"rich\", \"tr-1\") or (isempty(UserId) and tostring(Payload.UserId) in (\"rich\", \"tr-1\")))\n| extend RowPrompt",
            maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 25, null, null, ["rich", "tr-1"]).Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.DoesNotContain("UserId in", maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 25), StringComparison.Ordinal);
    }

    // A page holds as many whole rows as the list's height takes, never fewer than one or more than the store serves, and five before the list is measured.
    [Theory]
    [InlineData(900.0, 240.0, 100, 3)]   // three whole rows fit; the fourth would run past the fold
    [InlineData(100.0, 240.0, 100, 1)]   // a list shorter than a row still shows one
    [InlineData(0.0, 240.0, 100, 5)]     // not yet measured: the opening page
    [InlineData(99999.0, 240.0, 100, 100)] // a very tall list is capped at what the store serves
    public void APageHoldsTheRowsThatFit(double listHeight, double rowHeight, int maximum, int expected)
        => Assert.Equal(expected, maas.Data.RowPaging.RowsThatFit(listHeight, rowHeight, maximum));

    // The pager names the rows on screen, so a person knows where they are in the turns.
    [Theory]
    [InlineData(0, 4, "Rows 1–4")]  // the newest page
    [InlineData(8, 4, "Rows 9–12")] // a page further back
    [InlineData(0, 0, "No rows")]   // nothing matched
    public void ThePagerSaysWhichRowsAreShown(int skip, int count, string expected)
        => Assert.Equal(expected, maas.Data.RowPaging.RowsShown(skip, count));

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

    // The packed prompt's bold headers draw as bold with their markers gone; "[x]" marks a bold piece below.
    [Theory]
    [InlineData("Ask | **when**: 08:55", "Ask | ,[when],: 08:55")]          // a header mid-line
    [InlineData("**eve said**: hi", "[eve said],: hi")]                     // a header that opens the text
    [InlineData("no markers at all", "no markers at all")]                 // plain text is one piece
    [InlineData("a ** left open", "a ** left open")]                       // an unpaired marker stays as typed
    public void ThePackedPromptsBoldHeadersAreDrawnBold(string text, string expected)
        => Assert.Equal(expected, string.Join(",", maas.Data.MarkdownBold.Split(text).Select(piece => piece.Marked ? $"[{piece.Text}]" : piece.Text)));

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
        string query = maas.Data.TranscriptPageQuery.Build("Transcripts", 0, 25).Replace("\r\n", "\n");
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
        => Assert.Equal(["fact Rex is a bloodhound.", "opinion Alex thinks Max is the smartest.", "fact Max is a husky."],
            maas.Data.Chunks.Lines("Salient facts:\n- fact: Rex is a bloodhound.\n\n* Opinion: Alex thinks Max is the smartest.\nMax is a husky.\n").Select(line => $"{line.Kind} {line.Text}"));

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

    // The memories packed read as pills of their kind, whole with place and stamp on hover, and the rest of the Packed Prompt without them.
    [Fact]
    public void The_packed_memories_are_pills_and_not_said_twice()
    {
        const string packed = "#1, Summary (202612100631): Asked: what next?\n#2, Fact (202612100558): The man asks true false questions\n\nnext question?";

        var pills = maas.Data.PackedMemoryPills.Of(packed);
        Assert.Equal(["summary Asked: what next?", "fact The man asks true false questions"], pills.Select(pill => $"{pill.Kind} {pill.Chunk}"));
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

    // A summary half reads as a pill per fact, whether the facts came a line each or set apart by bars.
    [Theory]
    [InlineData("Alex says there is a squirrel in the backyard.\n- Alex says the squirrel teases Rex.", "Alex says there is a squirrel in the backyard.|Alex says the squirrel teases Rex.")] // a line each, a bullet dropped
    [InlineData("Rex is a bloodhound. | Max is a husky.", "Rex is a bloodhound.|Max is a husky.")] // set apart by bars
    [InlineData("", "")] // not summarized yet
    public void A_summary_half_is_a_pill_per_fact(string half, string expected)
        => Assert.Equal(expected, string.Join("|", maas.Data.TranscriptPlaceholders.SummaryFacts(half)));

    // A turn's nouns and places read as pills, nouns before places, each saying whether its vector was cached, made for the turn, or missing.
    [Theory]
    [InlineData("""[{"Entity":"Ohio","Kind":"Location","Cache":"embedded"},{"Entity":"squirrel","Kind":"Noun","Cache":"missing"},{"Entity":"backyard","Kind":"Noun","Cache":"cached"}]""",
        "noun backyard, cached|noun squirrel, missing|place Ohio, embedded")] // nouns first, alphabetical, then places
    [InlineData("", "")] // a turn with no nouns or places
    [InlineData("not json", "")] // a cell that cannot be read
    public void A_turns_nouns_and_places_say_whether_their_vectors_were_cached(string json, string expected)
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

    // A turn's summary shows under each side: what was asked under Prompt, what was answered under Response, each without its label; a summary
    // not in that shape is all asked.
    [Theory]
    [InlineData("Asked: how many dogs. Answered: three, XOXO, Moose and Blu.", "how many dogs.", "three, XOXO, Moose and Blu.")] // the shape asked for
    [InlineData("The person said hello.", "The person said hello.", "")]                                                         // no labels
    [InlineData("", "", "")]                                                                                                      // a turn from before summaries
    public void A_turns_summary_shows_under_each_side(string summary, string asked, string answered)
        => Assert.Equal((asked, answered), maas.Data.TurnSummary.Halves(summary));
}
