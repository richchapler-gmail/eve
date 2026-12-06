using System.Collections.Generic;
using System.IO;
using System.Linq;
using System;
using Xunit;
using eve.Data;
using eve.Providers;
using eve;

namespace eve.Tests;

// EVERY STAGE BOX OPENS WITH ITS RESULT. The header line says how the stage went; the result says
// what it produced, in the stage's own noun, above the steps that produced it.
// A stage that changed nothing says so in words, because an empty line reads as a stage that did not report.
public sealed class StageResultTests
{
    // ---- Enrich: the enriched prompt, or the words saying nothing was added ------------------------

    // ---- Submit: what the answer cost, not the answer ----------------------------------------------

    // ---- Deliver's second half: the record ---------------------------------------------------------

    // ---- Deliver's first half: the text -------------------------------------------------------------

    // ---- the Chat panel prices its own rows --------------------------------------------------------

    // ---- fixtures ----------------------------------------------------------------------------------

    private static readonly DateTimeOffset PricedAt = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    // A million fresh input tokens and a million out, so the figure is the per-million rates added up.
    private static CostRateTable Rates()
        => new([new CostRate("claude-sonnet-5-5", PricedAt.AddYears(-1), 3m, 0m, 0m, 15m)]);

    private static Completion AnsweredOnOneCall()
    {
        var tokens = new CompletionTokens(1_000_000, 0, 0, 1_000_000);

        var sent = new CompletionSubmit(
            "the enriched prompt",
            TurnPromptSource.Enriched,
            "You lived in Springfield.",
            [new CompletionCall(StageNames.Submit, "claude-sonnet-5-5", "evefunction_process", tokens, CompletionCost.Unpriced, 900)],
            tokens,
            CompletionCost.Unpriced,
            900);

        return new Completion(
            sent.Response,
            "the answer was delivered",
            TurnSteps.Answer,
            string.Empty,
            "claude-sonnet-5-5",
            "where did I live?",
            sent.Prompt,
            sent,
            tokens,
            CompletionCost.Unpriced,
            2400,
            new string('0', 64),
            TimeSpan.FromSeconds(2.4));
    }

    private static Enrichment EnrichmentRun()
        => EnrichmentOf("where did I live?", "2026-10-10T18:00:00Z\nYou said: I moved from Springfield\nEve said: You moved to Washington") with
        {
            Steps =
            [
                Step(1, EnrichSteps.RecallTurns),
                Step(2, EnrichSteps.PackPrompt)
            ]
        };

    private static EnrichStep Step(int number, string name)
        => new(number, name, 40, []);

    private static Enrichment EnrichmentOf(string prompt, string enrichedPrompt)
        => new(
            prompt,
            new PromptInterpretation(null, null, null, null, null, null, false, null),
            [],
            string.Empty,
            enrichedPrompt,
            [],
            TimeSpan.FromMilliseconds(120));

    // Transcribe reports the response embedding beside the record; each shape it can send reads as one plain phrase.
    [Theory]
    [InlineData("""{"embedded": true, "dimensions": 3072}""", "response embedded, 3072 dimensions")] // Embedded
    [InlineData("""{"embedded": false, "error": "429 Too Many Requests"}""", "response not embedded: 429 Too Many Requests")] // Refused by the model
    [InlineData("""{"embedded": false, "reason": "the turn has no response to embed"}""", "response not embedded: the turn has no response to embed")] // Nothing to embed
    [InlineData(null, "")] // An older Transcribe that does not report it
    public void TheResponseEmbeddingTranscribeReportsIsReadAsOnePhrase(string? embedding, string expected)
    {
        string json = embedding is null ? "{}" : "{\"responseEmbedding\": " + embedding + "}";
        using var document = System.Text.Json.JsonDocument.Parse(json);

        Assert.Equal(expected, TranscribeClient.DescribeResponseEmbedding(document.RootElement));
    }
}

public sealed class SharedAnswerStripTests
{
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
            string once = MarkdownPlainText.Strip(original);
            string twice = MarkdownPlainText.Strip(once);

            Assert.Equal(once, twice);
        }
    }
}
