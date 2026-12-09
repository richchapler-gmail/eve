using System;
using System.Collections.Generic;
using System.Linq;
using maas.Data;
using Xunit;

namespace maas.Tests;

// The desktop only builds Analyze's queries and reads their rows; Azure Data Explorer does the inferring, so a second reading here would be a second answer.
// The row queries' own answers are checked by AnalyzeLiveTests against the live database.
public sealed class AnalyzeQueryTests
{
    // The version a reading ran with, as the table would have given it. Written here rather than read
    // from the schema because what is under test is that the query and the merge use whatever version
    // they were handed, not that the seeded one says any particular thing.
    private static AnalyzeHeuristic SubstanceVersion(double threshold = 0, params string[] words)
    {
        string[] declared = words.Length == 0 ? ["hi", "to", "the", "and", "day"] : words;

        return new(
            AnalyzeHeuristics.Substance,
            HeuristicStages.Analyze,
            "filtering",
            "the share of the sentence's words that carry substance",
            [.. declared.Select(HeuristicEntry.Of)],
            threshold,
            new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero),
            "seed",
            "a reason");
    }

    // A reading carrying the filtering version, which is what every live turn carries.
    private static PromptAnalysis Reading(
        IReadOnlyList<AnalyzeFinding> findings,
        AnalyzeHeuristic? substance = null)
    {
        var versions = new Dictionary<string, AnalyzeHeuristic>();

        if (substance is not null)
            versions[AnalyzeHeuristics.Substance] = substance;

        return new PromptAnalysis(findings, TimeSpan.Zero, versions.Count == 0 ? null : versions);
    }

    // A prompt is not sanitised into something else before it is asked about: the sentence the function
    // reads has to be the sentence that was typed, quotes and all.
    [Theory]
    [InlineData("say \"hello\"", "\"say \\\"hello\\\"\"")] // a quote is escaped
    [InlineData("back\\slash", "\"back\\\\slash\"")] // a backslash is escaped
    [InlineData("two\nlines", "\"two\\nlines\"")] // a newline is escaped by name
    public void LiteralEscapesRatherThanStrips(string value, string expected)
        => Assert.Equal(expected, AnalyzeQuery.Literal(value));

    // A dynamic cell is read as the array Data Explorer sends, so a finding's words survive the read.
    [Fact]
    public void ReadArrayTakesTheDynamicCellAsItArrives()
        => Assert.Equal(["Maya", "Mo"], AnalyzeQuery.ReadArray("[\"Maya\",\"Mo\"]"));

    // A cell that is not an array reads as none, so one odd row cannot stop Analyze.
    [Theory]
    [InlineData("")] // an empty cell
    [InlineData("null")] // a JSON null
    [InlineData("not json at all")] // text that does not parse
    [InlineData("\"a string, not an array\"")] // valid JSON of the wrong kind
    public void ReadArrayIsEmptyRatherThanThrowingOnAnythingThatIsNotAnArray(string cell)
        => Assert.Empty(AnalyzeQuery.ReadArray(cell));

    // One row per finding is the shape: every row stays in the list with the how and the words it
    // matched still attached to it, and the summary line is composed from them rather than read.
    [Fact]
    public void ReadRowsComposesTheSummaryAndKeepsEveryFinding()
    {
        var analysis = Read(Rows(), TimeSpan.FromMilliseconds(400));

        Assert.Equal("substance 80% | who: Maya | what: invited, dinner | where: Dallas", analysis.Summary);
        Assert.True(analysis.HasSummary);
        Assert.Equal(4, analysis.Findings.Count);

        var who = analysis.Findings.First(finding => finding.Question == "who" && finding.Finding == "Maya");
        Assert.Equal("a capitalised word that is not a common word", who.How);
        Assert.Equal(["Maya"], who.Matched);
        Assert.Equal(4, who.Ordinal);
        Assert.Equal(0.9, who.Score, 3);
    }

    // Each row arrives from its own query, which travels with it so the Analyze table can show a reader
    // the text they could paste into Azure Data Explorer themselves.
    [Fact]
    public void EveryFindingCarriesTheQueryItCameFromAndWhatItCost()
    {
        var findings = AnalyzeQuery.ReadRows(Rows(), "print s = \"x\"", TimeSpan.FromMilliseconds(120));

        Assert.All(findings, finding => Assert.Equal("print s = \"x\"", finding.Query));
        Assert.All(findings, finding => Assert.Equal(TimeSpan.FromMilliseconds(120), finding.Took));
    }

    // A question may be answered twice by two techniques, so the strongest is the one Top gives back.
    [Fact]
    public void TopTakesTheHighestScoringFindingForTheQuestion()
    {
        var analysis = Read(RankedRows(), TimeSpan.Zero);

        Assert.Equal("statement", analysis.Top("telling or asking"));
        Assert.Equal(["statement", "question", "greeting"], analysis.All("telling or asking"));
        Assert.Null(analysis.Top("why"));
        Assert.Empty(analysis.All("why"));
    }

    // A result with no Rank column must read every finding as the best answer to its question, not as one
    // hidden behind a rank of zero.
    [Fact]
    public void AMissingRankColumnReadsAsTheBestRatherThanAsNone()
    {
        var analysis = Read(Rows(), TimeSpan.Zero);

        Assert.All(analysis.Findings, finding => Assert.Equal(1, finding.Rank));
        Assert.Equal(["80%"], analysis.TopNValues("substance", 2));
    }

    // A rank is never below one, so a missing or bad rank still sorts after the ranked findings.
    [Theory]
    [InlineData(null, 1)]        // the column is absent
    [InlineData("", 1)]          // the column is there and empty
    [InlineData("not a number", 1)] // a cell that does not parse
    [InlineData("0", 1)]         // zero is not a rank; one is the best
    [InlineData("3", 3)]         // a real rank is read as given
    public void ReadRankNeverReadsBelowOne(string? cell, int expected)
        => Assert.Equal(expected, AnalyzeQuery.ReadRank(cell));

    // The rows a search is shaped by are every row the map gives a live role, filters included, and
    // nothing else: a subject is a reading, not anything the query is built from. They arrive grouped
    // by purpose, so the reader of the query meets the filters before the clauses they allowed.
    [Fact]
    public void SearchFindingsAreTheRowsWithQueryOrPackPurpose()
    {
        var analysis = Read(Rows(), TimeSpan.Zero);

        Assert.Equal(
            ["substance", "who", "what, words", "where"],
            analysis.SearchFindings.Select(finding => finding.Question));
    }

    // Names and key phrases come from the findings the graph is asked about, so the speaker is never searched for as a name.
    [Fact]
    public void TheSpeakerIsAReadingOfTheSentenceRatherThanANameToAskTheGraphAbout()
    {
        var analysis = Read(Rows(), TimeSpan.Zero);

        Assert.Equal(["Maya"], analysis.Names);
        Assert.Equal(["invited", "dinner"], analysis.KeyPhrases);
    }

    // An empty analysis has no summary, so the bubble can tell an Analyze that found nothing from one that never ran.
    [Fact]
    public void EmptyHasNoSummarySoTheBubbleCanTellItRanFromItDidNot()
    {
        Assert.False(PromptAnalysis.Empty.HasSummary);
        Assert.Empty(PromptAnalysis.Empty.Findings);
        Assert.Empty(PromptAnalysis.Empty.Terms);
    }

    private static AnalyzeFinding Finding(string question, string finding, double score, int ordinal)
        => new(question, finding, string.Empty, score, [], ordinal);

    private static PromptAnalysis Read(IReadOnlyList<KustoRow> rows, TimeSpan took)
        => new(AnalyzeQuery.ReadRows(rows, string.Empty, took), took);

    // Built through KustoTable rather than by hand, because the wire shape is half of what ReadRows has
    // to survive. Nothing of Haiku's is in the shape: Analyze is KQL alone.
    private static IReadOnlyList<KustoRow> Rows()
        => KustoTable.Read("""
            [{"TableKind":"PrimaryResult",
              "Columns":[{"ColumnName":"Question"},{"ColumnName":"Finding"},{"ColumnName":"How"},{"ColumnName":"Score"},{"ColumnName":"Matched"},{"ColumnName":"Ordinal"}],
              "Rows":[
                ["substance","80%","extract_all, mv-expand, join on HeuristicEntries, avg (maya:1 invited:1 me:0 to:0 dinner:1)",80,["maya:1","invited:1"],1],
                ["who","Maya","a capitalised word that is not a common word",0.9,["Maya"],4],
                ["what, words","invited, dinner","the words left after the stop list",0.8,["invited","dinner"],6],
                ["where","Dallas","a capitalised word after a place preposition",0.7,["Dallas"],15]
              ]}]
            """);

    // The same wire shape with the Rank column the function assigns, so the rows a reader is shown and
    // the rows that still go to the graph are separable.
    private static IReadOnlyList<KustoRow> RankedRows()
        => KustoTable.Read("""
            [{"TableKind":"PrimaryResult",
              "Columns":[{"ColumnName":"Question"},{"ColumnName":"Finding"},{"ColumnName":"How"},{"ColumnName":"Score"},{"ColumnName":"Matched"},{"ColumnName":"Ordinal"},{"ColumnName":"Rank"}],
              "Rows":[
                ["telling or asking","statement","rule",0.6,["."],2,1],
                ["telling or asking","question","nearest example",0.4,["what time is it"],2,2],
                ["telling or asking","greeting","a guess",0.1,["hey"],2,3]
              ]}]
            """);

    // THE MAP. One entry per Analyze row, saying which of two things it feeds or that it is dead.
    // See eve-interface/Data/AnalyzeMap.cs.

    // Each question Analyze answers is in the map once, so no row is drawn or searched twice.
    [Fact]
    public void Every_question_analyze_can_answer_has_exactly_one_entry()
    {
        var names = AnalyzeMap.Entries.Select(entry => entry.Question).ToList();

        Assert.Equal(11, names.Count);
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    // The ordinals are Analyze's own and have gaps; renumbering them would silently rename rows whose
    // scores are already recorded.
    [Fact]
    public void The_map_is_in_analyzes_own_order_because_the_query_is_written_by_walking_it()
    {
        var ordinals = AnalyzeMap.Entries.Select(entry => entry.Ordinal).ToList();

        Assert.Equal(ordinals.OrderBy(ordinal => ordinal), ordinals);
        Assert.Equal(ordinals.Count, ordinals.Distinct().Count());
    }

    // A role added to AnalyzeRole that feeds neither the query nor the pack fails here.
    // eve-documentation/DECISIONS.md#decision-an-analyze-row-is-a-search-or-a-line
    [Fact]
    public void Every_entry_feeds_the_query_or_the_pack()
    {
        foreach (var entry in AnalyzeMap.Entries)
        {
            Assert.True(entry.FeedsQuery || entry.FeedsPack, entry.Question);
            Assert.False(string.IsNullOrWhiteSpace(entry.Reason), $"{entry.Question} has no reason");
        }
    }

    // ONE QUERY PER ROW. The map and the row queries are two halves of one table, and a row in either
    // that the other has never heard of is a row nobody can run.

    // The map and the queries name the same questions in the same order, so no row is shown without a query or run without a row.
    [Fact]
    public void Every_mapped_row_has_a_query_and_every_query_has_a_mapped_row()
    {
        Assert.Equal(
            AnalyzeMap.Entries.Select(entry => entry.Question),
            AnalyzeRowQuery.Rows.Select(row => row.Question));
    }

    // A person copies the cell, pastes it into Azure Data Explorer and gets the row back; a name the
    // query reads but never defines makes that impossible.
    [Fact]
    public void Every_row_query_defines_everything_it_reads()
    {
        foreach (var row in AnalyzeRowQuery.Rows)
        {
            var steps = AnalyzeSteps.Closure(row.Reads);
            var missing = AnalyzeSteps.Unresolved(steps, row.Emission);

            Assert.True(missing.Count == 0, $"{row.Question} reads {string.Join(", ", missing)} and never defines it");
        }
    }

    // A step no row can reach is read by the next person as something the queries still use.
    // Reachability is computed from the text, the way the builder computes it.
    [Fact]
    public void Every_declared_step_is_reached_by_some_row()
    {
        var reached = AnalyzeRowQuery.Rows
            .SelectMany(row => AnalyzeSteps.Closure(row.Reads))
            .ToHashSet();

        var orphans = AnalyzeSteps.All
            .Where(step => !reached.Contains(step))
            .SelectMany(step => step.Defines)
            .ToList();

        Assert.True(orphans.Count == 0, $"no row reaches {string.Join(", ", orphans)}");
    }

    // Nothing is left for the caller to fill in: a query with `prompt`, `saidAt` or `timeZone` still
    // standing in it is one a reader cannot run.
    [Theory]
    [InlineData("who")]                 // an assembled row, the first that still is one
    [InlineData("when, said")]          // the one row built from saidAt and timeZone
    [InlineData("contradiction")]       // the last assembled row, and the one with the deepest closure
    public void A_row_query_carries_the_sentence_and_the_moment_as_literals(string question)
    {
        string query = AnalyzeRowQuery.Build(
            question,
            "Where has Sam lived?",
            new DateTimeOffset(2026, 10, 7, 21, 30, 0, TimeSpan.FromHours(-6)),
            "America/Denver");

        Assert.Contains("print s = \"Where has Sam lived?\"", query, StringComparison.Ordinal);
        Assert.Contains($"Question = \"{question}\"", query, StringComparison.Ordinal);

        Assert.DoesNotContain(AnalyzeSteps.PromptParameter, query, StringComparison.Ordinal);
        Assert.DoesNotContain(AnalyzeSteps.SaidAtParameter, query, StringComparison.Ordinal);
        Assert.DoesNotContain(AnalyzeSteps.TimeZoneParameter, query, StringComparison.Ordinal);
    }

    // Azure Data Explorer answers a query that opens on a `//` comment with "No query was found", so a
    // row query shown in chat must open on KQL for a reader to run it.
    [Fact]
    public void A_row_query_opens_on_kql_rather_than_on_a_comment()
    {
        foreach (var row in AnalyzeRowQuery.Rows)
        {
            string query = AnalyzeRowQuery.Build(
                row.Question, "Hey, good morning", DateTimeOffset.UnixEpoch, "UTC", SubstanceVersion());

            Assert.False(
                query.TrimStart().StartsWith("//", StringComparison.Ordinal),
                $"{row.Question} opens on a comment and Data Explorer will not run it");
        }
    }

    // The substance row is the share of the sentence's words that carry substance, with each word's
    // score shown; the entries come from the version it was given.
    [Fact]
    public void The_substance_row_scores_every_word_and_shows_its_working()
    {
        string query = AnalyzeRowQuery.Build(
            AnalyzeQuery.Questions.Substance, "I'm flying to the moon and hi", DateTimeOffset.UnixEpoch, "UTC",
            SubstanceVersion());

        Assert.Contains("let heuristic = \"substance\";", query, StringComparison.Ordinal);
        Assert.Contains("let entries = HeuristicEntries", query, StringComparison.Ordinal);
        Assert.Contains("tolower(\"I'm flying to the moon and hi\")", query, StringComparison.Ordinal);
        Assert.Contains("join kind=leftouter claimed on word", query, StringComparison.Ordinal);
        Assert.Contains("Score = round(100.0 * avg(todouble(WordScore)))", query, StringComparison.Ordinal);
    }

    // The row returns spoken, Words, Phrases, Score and Threshold rather than the five columns every
    // assembled row projects, so it brings its own reader; the finding is the score as a percent and
    // the words are the working.
    [Fact]
    public void The_substance_rows_finding_is_the_score_and_its_matched_list_is_the_words()
    {
        var rows = KustoTable.Read("""
            [{"TableKind":"PrimaryResult",
              "Columns":[{"ColumnName":"Words"},{"ColumnName":"Phrases"},{"ColumnName":"Score"}],
              "Rows":[[["i:0","m:0","flying:1","to:0","the:0","moon:1","and:0","hi:0"],[],25]]}]
            """);

        var findings = AnalyzeRowQuery.Read(
            AnalyzeQuery.Questions.Substance, rows, "print s = \"x\"", TimeSpan.FromMilliseconds(90));

        var finding = Assert.Single(findings);
        Assert.Equal("25%", finding.Finding);
        Assert.Equal(25, finding.Score, 3);
        Assert.Equal(1, finding.Ordinal);
        Assert.Contains("flying:1", finding.Matched);
        Assert.Contains("HeuristicEntries", finding.How, StringComparison.Ordinal);
    }

    // The ordinal is stamped by the query rather than by the reader, so a row shown out of order would
    // be the query's fault and findable there.
    [Fact]
    public void Each_row_query_stamps_its_own_ordinal_and_ranks_within_itself()
    {
        string query = AnalyzeRowQuery.Build("who", "Maya invited me.", DateTimeOffset.UnixEpoch, "UTC");

        Assert.Contains("Ordinal = 4", query, StringComparison.Ordinal);
        Assert.Contains("Rank = row_number()", query, StringComparison.Ordinal);
        Assert.Contains("order by Score desc", query, StringComparison.Ordinal);
    }

    // Enrich gets every finding with a live role and none without, so a reading such as the subject never shapes the search.
    [Fact]
    public void Enrich_receives_every_finding_the_map_gives_a_live_role()
    {
        // A question the map has never heard of is read and shown if a deployed Analyze answers it,
        // and sent nowhere.
        var analysis = new PromptAnalysis([
            new AnalyzeFinding("subject", "home", "", 1, [], 20),
            new AnalyzeFinding("who, spelling", "maia", "", 1, [], 5),
            new AnalyzeFinding("substance", "80%", "", 80, [], 1)
        ], TimeSpan.Zero);

        Assert.Equal(
            ["substance", "who, spelling"],
            analysis.SearchFindings.Select(finding => finding.Question));
    }

    // The shown query is what ran, so the version's exact Timestamp pins it to a reading: two versions a
    // second apart write two different queries.
    [Fact]
    public void The_substance_query_carries_the_version_that_ran_and_no_entries()
    {
        string earlier = AnalyzeRowQuery.Build(
            AnalyzeQuery.Questions.Substance, "Have a good day", DateTimeOffset.UnixEpoch, "UTC",
            SubstanceVersion(0, "have a good day"));

        string later = AnalyzeRowQuery.Build(
            AnalyzeQuery.Questions.Substance, "Have a good day", DateTimeOffset.UnixEpoch, "UTC",
            SubstanceVersion(0, "have a good day") with { Timestamp = DateTimeOffset.UnixEpoch.AddSeconds(1) });

        Assert.Contains("datetime(1970-01-01T00:00:00.0000000Z)", earlier, StringComparison.Ordinal);
        Assert.Contains("datetime(1970-01-01T00:00:01.0000000Z)", later, StringComparison.Ordinal);

        // The list is nowhere in the text: that is what makes the table the one source.
        Assert.DoesNotContain("\"have a good day\"", earlier, StringComparison.Ordinal);
    }

    // There is no copy of the list in the code to fall back to, so a row that needs one and was given
    // none is not written at all rather than written against a stale second source.
    [Fact]
    public void The_substance_row_cannot_be_written_without_a_version()
        => Assert.Throws<InvalidOperationException>(() => AnalyzeRowQuery.Build(
            AnalyzeQuery.Questions.Substance, "hi", DateTimeOffset.UnixEpoch, "UTC"));

    // ---- a row that did not run -------------------------------------------------------------------

    private static PromptAnalysis WithAFailedRow(string question = "who", string reason = "The SSL connection could not be established.")
        => new(
            [
                AnalyzeFinding.Failed(question, reason, "Transcripts | take 1", TimeSpan.FromMilliseconds(40), 4, 2),
                new AnalyzeFinding("what, words", "moose", "", 1, [], 8)
            ],
            TimeSpan.Zero);

    // A failed query must not look like a query that ran and found nothing, or rows vanish with nothing
    // saying where they went.
    [Fact]
    public void A_row_that_did_not_run_is_not_a_row_that_found_nothing()
    {
        var analysis = WithAFailedRow();

        var row = Assert.Single(analysis.DidNotRun);
        Assert.Equal("who", row.Question);
        Assert.True(row.DidNotRun);
        Assert.Equal(1, analysis.DidNotRunCount);

        // It is in Findings, so the screen can draw it..
        Assert.Contains(analysis.Findings, finding => finding.Question == "who");

        // ...and it is nowhere a value is read, so nothing downstream searches for "did not run".
        Assert.Empty(analysis.All("who"));
        Assert.Null(analysis.Top("who"));
        Assert.DoesNotContain(AnalyzeFinding.DidNotRunText, string.Join(" ", analysis.TermsAt(2)), StringComparison.Ordinal);
        Assert.DoesNotContain(AnalyzeFinding.DidNotRunText, string.Join(" ", analysis.KeyPhrases), StringComparison.Ordinal);
    }

    // A row that ran carries no reason, so the concept costs nothing on a clean reading.
    [Fact]
    public void A_row_that_ran_says_nothing_about_not_running()
    {
        var clean = new PromptAnalysis([new AnalyzeFinding("who", "Sam", "", 1, [], 4)], TimeSpan.Zero);

        Assert.Empty(clean.DidNotRun);
        Assert.Equal(string.Empty, clean.DidNotRunLine);
        Assert.DoesNotContain("did not run", clean.Summary, StringComparison.Ordinal);
    }

    // THE LOSS TRAVELS WITH THE READING, because this string is what the chat label keeps.
    [Fact]
    public void The_summary_says_how_many_rows_did_not_run()
    {
        Assert.Contains("1 row did not run", WithAFailedRow().Summary, StringComparison.Ordinal);

        var two = new PromptAnalysis(
            [
                AnalyzeFinding.Failed("who", "a", "", TimeSpan.Zero, 4, 1),
                AnalyzeFinding.Failed("what, words", "b", "", TimeSpan.Zero, 8, 1)
            ],
            TimeSpan.Zero);

        Assert.Equal("2 rows did not run", two.DidNotRunLine);
    }

    // The try count is evidence about the transport and is lost the moment it is rounded to "fine".
    [Fact]
    public void A_row_that_took_two_tries_says_so()
    {
        var once = AnalyzeFinding.Failed("who", "broke", "", TimeSpan.Zero, 4, 1);
        var twice = AnalyzeFinding.Failed("who", "broke", "", TimeSpan.Zero, 4, 2);

        Assert.Equal("broke", once.Why);
        Assert.Equal("broke (after 2 tries)", twice.Why);
    }

    // PHRASES AND WORDS ARE ONE LIST, SPLIT BY ONE RULE. A person types entries into one table on the
    // Configure tab; what makes an entry a phrase is that it has a space in it, asked in one place so
    // the box, the query and the save cannot disagree about what was typed.
    [Theory]
    [InlineData("day", false)]            // a single word
    [InlineData("good day", true)]        // the shortest phrase there is
    public void AnEntryIsAPhraseWhenItHasMoreThanOneWord(string entry, bool phrase)
        => Assert.Equal(phrase, AnalyzeRowQuery.IsPhrase(entry));

    // The query names the version and joins to its entries, so it runs as pasted and no entry is
    // written into the text. A list in the query would be the second copy the entries table removes.
    [Fact]
    public void TheSubstanceQueryJoinsToTheEntriesRatherThanCarryingThem()
    {
        string built = AnalyzeRowQuery.Build(
            AnalyzeHeuristics.Substance, "Have a good day", DateTimeOffset.UtcNow, "America/Denver",
            SubstanceVersion(0, "hi", "have a good day", "day"));

        Assert.DoesNotContain(AnalyzeRowQuery.VersionMarker, built, StringComparison.Ordinal);
        Assert.DoesNotContain("\"have a good day\"", built, StringComparison.Ordinal);
        Assert.Contains("where Id == heuristic and Timestamp == version", built, StringComparison.Ordinal);
    }

}
