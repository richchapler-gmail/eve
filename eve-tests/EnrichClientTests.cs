using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using maas.Data;
using maas.Providers;
using System;
using System.IO;
using System.Linq;
using maas;
using Xunit;

namespace maas.Tests;

// Enrich is a function in the function app and the clients are clients: eve-documentation/DECISIONS.md#decision-retrieval-belongs-to-enrich-not-to-any-client.
// No network: the real EnrichClient runs against a scripted endpoint.
public class EnrichClientTests
{
    private const string InvokeUri = "https://evefunctionapp.azurewebsites.net/api/functions/enrich_prompt/invoke";

    private const string Prompt = "I moved from Springfield";

    // Both channels send the same Enrich inputs, and only those.
    [Fact]
    public async Task The_call_sends_the_prompt_and_two_labels_and_nothing_else()
    {
        HttpRequestMessage? captured = null;
        string? sentBody = null;

        var handler = new ScriptedHandler(async request =>
        {
            captured = request;
            sentBody = await request.Content!.ReadAsStringAsync();
            return Respond(HttpStatusCode.OK, Enriched());
        });

        await EnrichClient
            .Create(InvokeUri, _ => Task.FromResult("token"), handler)
            .EnrichAsync("a \"quoted\" prompt\nwith {braces}", "desktop", "turn-1", timeZone: "America/Chicago", userId: "user-1");

        Assert.Equal(HttpMethod.Post, captured!.Method);
        Assert.Equal(InvokeUri, captured.RequestUri!.ToString());
        Assert.Equal("Bearer", captured.Headers.Authorization!.Scheme);
        Assert.Equal("token", captured.Headers.Authorization.Parameter);

        using var document = JsonDocument.Parse(sentBody!);
        var root = document.RootElement;

        Assert.Equal("a \"quoted\" prompt\nwith {braces}", root.GetProperty("prompt").GetString());
        Assert.Equal("desktop", root.GetProperty("channel").GetString());
        Assert.Equal("turn-1", root.GetProperty("turnId").GetString());
        Assert.Equal("America/Chicago", root.GetProperty("timeZone").GetString());
        Assert.Equal("user-1", root.GetProperty("userId").GetString());

        Assert.Equal("", root.GetProperty("findings").GetString());
        Assert.True(root.GetProperty("detail").GetBoolean()); // the desktop asks enrich_prompt for the whole record

        Assert.Equal(7, root.EnumerateObject().Count());
    }

    // Enrich is sent the speaker's time zone, so remembered times read in the person's own zone.
    [Fact]
    public async Task The_desktop_enrichment_call_sends_its_speaker_timezone()
    {
        string? sentBody = null;
        var client = EnrichClient.Create(
            InvokeUri,
            _ => Task.FromResult("token"),
            new ScriptedHandler(async request =>
            {
                sentBody = await request.Content!.ReadAsStringAsync();
                return Respond(HttpStatusCode.OK, Enriched());
            }));

        await EnrichClient.EnrichBestEffortAsync(client, Prompt, CostChannels.System, "America/Chicago", "desktop-time-zone");

        using var document = JsonDocument.Parse(sentBody!);
        Assert.Equal("America/Chicago", document.RootElement.GetProperty("timeZone").GetString());
    }

    // enrich_prompt is called by name on the function app's route, the one every channel shares.
    [Fact]
    public void The_function_is_addressed_by_name_on_the_function_app_route()
    {
        Assert.Equal("enrich_prompt", EnrichClient.FunctionName);
        Assert.Equal(InvokeUri, EnrichClient.BuildFunctionAppInvokeUri("evefunctionapp.azurewebsites.net"));
    }

    // enrich_prompt's children are routed by their own names, beside it on the same app.
    [Fact]
    public void Enrichs_children_are_routed_by_their_own_names()
        => Assert.Equal(
            "https://evefunctionapp.azurewebsites.net/api/functions/fnEnrich_Diagnose/invoke",
            EnrichClient.BuildFunctionAppInvokeUri("evefunctionapp.azurewebsites.net", EnrichClient.DiagnoseFunctionName));

    // Only Analyze's two time insertion rows cross the invoke boundary from these, because they are what packing uses.
    [Fact]
    public async Task The_call_carries_analyzes_time_insertions_for_prompt_packing()
    {
        string? sentBody = null;

        var client = EnrichClient.Create(
            InvokeUri,
            _ => Task.FromResult("token"),
            new ScriptedHandler(async request =>
            {
                sentBody = await request.Content!.ReadAsStringAsync();
                return Respond(HttpStatusCode.OK, Enriched());
            }));

        var analysis = new PromptAnalysis(
            [
                new AnalyzeFinding("when, said", "2026-10-12 14:00", "local time", 1, [], 10, 1),
                new AnalyzeFinding("when, happens", "Mon 2026-10-19 09:00", "resolved date", 1, [], 11, 1),
                new AnalyzeFinding("when", "yesterday", "unmapped", 0.5, [], 12, 1),
            ],
            TimeSpan.Zero);

        await client.EnrichAsync(Prompt, "desktop", "turn-1", analysis);

        var findings = JsonNode.Parse(
            JsonNode.Parse(sentBody!)!["findings"]!.GetValue<string>())!.AsArray();

        Assert.Equal(2, findings.Count);
        Assert.Equal("when, said", findings[0]!["question"]!.GetValue<string>());
        Assert.Equal("2026-10-12 14:00", findings[0]!["finding"]!.GetValue<string>());
        Assert.Equal("when, happens", findings[1]!["question"]!.GetValue<string>());
        Assert.Equal("Mon 2026-10-19 09:00", findings[1]!["finding"]!.GetValue<string>());
    }

    // Nothing is prepended to the rows the map gives a live role, so the first row sent is the map's first live row.
    [Fact]
    public async Task The_first_row_sent_is_the_first_live_row_of_the_map()
    {
        string? sentBody = null;

        var client = EnrichClient.Create(
            InvokeUri,
            _ => Task.FromResult("token"),
            new ScriptedHandler(async request =>
            {
                sentBody = await request.Content!.ReadAsStringAsync();
                return Respond(HttpStatusCode.OK, Enriched());
            }));

        var analysis = new PromptAnalysis(
            [
                new AnalyzeFinding(AnalyzeQuery.Questions.Substance, "75%", "how", 75, [], 1, 1),
                new AnalyzeFinding(AnalyzeQuery.Questions.WhatWords, "live", "how", 0.45, [], 6, 1),
            ],
            TimeSpan.Zero);

        await client.EnrichAsync(Prompt, "desktop", "turn-1", analysis);

        var findings = JsonNode.Parse(
            JsonNode.Parse(sentBody!)!["findings"]!.GetValue<string>())!.AsArray();

        Assert.Equal(AnalyzeQuery.Questions.Substance, findings[0]!["question"]!.GetValue<string>());
        Assert.Equal("75%", findings[0]!["finding"]!.GetValue<string>());
        Assert.Equal(2, findings.Count);
    }

    // THE ROWS THAT DID NOT RUN CROSS TOO. Enrich writes one comment per Analyze row into the query it
    // builds; a row the transport lost that is simply absent from the wire reads there as a row that ran
    // and found nothing in the sentence, which is the one thing it does not mean.
    [Fact]
    public async Task A_row_that_did_not_run_crosses_with_its_reason()
    {
        string? sentBody = null;

        var client = EnrichClient.Create(
            InvokeUri,
            _ => Task.FromResult("token"),
            new ScriptedHandler(async request =>
            {
                sentBody = await request.Content!.ReadAsStringAsync();
                return Respond(HttpStatusCode.OK, Enriched());
            }));

        var analysis = new PromptAnalysis(
            [
                AnalyzeFinding.Failed(AnalyzeQuery.Questions.WhatWords, "connection forcibly closed", "", TimeSpan.Zero, 6, 2),
                new AnalyzeFinding(AnalyzeQuery.Questions.Who, "Alex", "how", 0.9, [], 4, 1)
            ],
            TimeSpan.Zero);

        await client.EnrichAsync(Prompt, "desktop", "turn-1", analysis);

        var findings = JsonNode.Parse(
            JsonNode.Parse(sentBody!)!["findings"]!.GetValue<string>())!.AsArray();

        var lost = Assert.Single(findings, finding =>
            finding!["question"]!.GetValue<string>() == AnalyzeQuery.Questions.WhatWords);

        Assert.Equal("connection forcibly closed (after 2 tries)", lost!["unread"]!.GetValue<string>());

        // A row that ran says nothing, so the concept costs nothing on a clean reading.
        var ran = Assert.Single(findings, finding =>
            finding!["question"]!.GetValue<string>() == AnalyzeQuery.Questions.Who);

        Assert.Null(ran!["unread"]);
    }

    // An empty Analyze result contributes no time lines; Enrich still performs its own noun recall from the prompt.
    [Fact]
    public async Task A_turn_with_no_analysis_sends_no_search_words_rather_than_falling_back()
    {
        string? sentBody = null;

        var client = EnrichClient.Create(
            InvokeUri,
            _ => Task.FromResult("token"),
            new ScriptedHandler(async request =>
            {
                sentBody = await request.Content!.ReadAsStringAsync();
                return Respond(HttpStatusCode.OK, Enriched());
            }));

        await client.EnrichAsync(Prompt, "desktop", "turn-1", PromptAnalysis.Empty);

        var sent = JsonNode.Parse(sentBody!)!.AsObject();

        Assert.Equal(string.Empty, sent["findings"]!.GetValue<string>());
    }

    // Enrich's answer carries each step in order with its time, so the bubble can show where the time went.
    [Fact]
    public async Task The_answer_carries_both_steps_in_order_with_their_timings()
    {
        var enrichment = await ClientFor(Enriched()).EnrichAsync(Prompt, "desktop");

        Assert.Equal(
            ["parse and embed words", "pack prompt"],
            enrichment.Steps.Select(step => step.Name));

        Assert.Equal([1, 2], enrichment.Steps.Select(step => step.Number));
        Assert.All(enrichment.Steps, step => Assert.NotNull(step.Milliseconds));
    }

    // The matched-turn block is what the answer receives, while the typed prompt remains available for display.
    [Fact]
    public async Task The_answer_carries_the_original_prompt_and_the_enriched_one()
    {
        var enrichment = await ClientFor(Enriched()).EnrichAsync(Prompt, "desktop");

        Assert.Equal(Prompt, enrichment.Prompt);
        Assert.Equal(
            Prompt + "\n\n2026-10-10T18:00:00Z\nYou said: A frog visited\nEve said: I remember it",
            enrichment.EnrichedPrompt);
        Assert.Single(enrichment.MatchedTurns);
        Assert.True(enrichment.Changed);
    }

    // A prompt that recalled nothing comes back unchanged and is not a failure, so a turn with no memory is answered normally.
    [Fact]
    public async Task An_unchanged_prompt_is_reported_as_unchanged_rather_than_as_a_failure()
    {
        var enrichment = await ClientFor(EnrichedWithNothingFound()).EnrichAsync(Prompt, "desktop");

        Assert.Equal(Prompt, enrichment.EnrichedPrompt);
        Assert.False(enrichment.Changed);
        Assert.Empty(enrichment.MatchedTurns);
        Assert.Equal(["parse and embed words", "pack prompt"], enrichment.Steps.Select(step => step.Name));
    }

    // A recalled turn comes back with its date, id, score, shared nouns and text, so the bubble can show why it was packed.
    [Fact]
    public async Task Matched_turn_trace_deserializes_date_id_score_shared_nouns_and_text()
    {
        var turn = Assert.Single((await ClientFor(Enriched()).EnrichAsync(Prompt, "desktop")).MatchedTurns);

        Assert.Equal("2026-10-10T18:00:00Z", turn.DateTime);
        Assert.Equal("past-1", turn.TurnId);
        Assert.Equal(2, turn.Score);
        Assert.Equal(["frog", "moose"], turn.SharedNouns);
        Assert.Equal("A frog visited", turn.Prompt);
        Assert.Equal("I remember it", turn.Response);
    }

    // Recall reports the nouns it looked up, the query it ran and the turns it found, so a recall can be checked.
    [Fact]
    public async Task Recall_reports_prompt_nouns_lookup_query_and_matched_turns()
    {
        var enrichment = await ClientFor(Enriched()).EnrichAsync(Prompt, "desktop");

        Assert.Contains("Nodes", enrichment.LookupQuery, StringComparison.Ordinal);
        Assert.Contains("Transcripts", enrichment.LookupQuery, StringComparison.Ordinal);
        Assert.Equal(["frog", "moose"], enrichment.Terms);
        Assert.Equal("past-1", Assert.Single(enrichment.MatchedTurns).TurnId);
    }

    // The prompt's vector and the embed query come back as Enrich made them, so the desktop shows what really ran.
    [Fact]
    public async Task The_prompt_vector_and_the_embed_query_come_back_from_enrich_as_sent()
    {
        var enrichment = await ClientFor(Envelope(new JsonObject
        {
            ["ok"] = true,
            ["prompt"] = Prompt,
            ["promptEmbedding"] = new JsonArray { 0.125, -0.25, 0.5 },
            ["lookup"] = new JsonObject { ["terms"] = new JsonArray(), ["query"] = "" },
            ["turns"] = new JsonArray(),
            ["enrichedPrompt"] = Prompt,
            ["steps"] = new JsonArray
            {
                new JsonObject { ["step"] = 1, ["name"] = "embed prompt", ["ms"] = 40, ["dimensions"] = 3, ["query"] = "print Text = \"x\"\n| invoke fnEmbed(\"Text\", \"Embedding\")" }
            },
            ["totalMs"] = 40
        })).EnrichAsync(Prompt, "desktop");

        var vector = Assert.IsType<JsonArray>(enrichment.PromptEmbedding);
        Assert.Equal([0.125, -0.25, 0.5], vector.Select(value => value!.GetValue<double>()).ToArray());
        Assert.Contains("invoke fnEmbed", enrichment.Step(EnrichSteps.EmbedPrompt)!.Query, StringComparison.Ordinal);
        Assert.Contains("Enrich 1. embed prompt (40ms): 3 dimensions", enrichment.ToLogLines()[0], StringComparison.Ordinal);
    }

    // Every candidate comes back, packed or not, so the trace can show a threshold that is set wrong.
    [Fact]
    public async Task Similar_turns_and_the_threshold_come_back_from_enrich_as_sent()
    {
        var enrichment = await ClientFor(Envelope(new JsonObject
        {
            ["ok"] = true,
            ["prompt"] = Prompt,
            ["lookup"] = new JsonObject { ["terms"] = new JsonArray(), ["query"] = "" },
            ["turns"] = new JsonArray(),
            ["similarTurns"] = new JsonArray
            {
                new JsonObject { ["turnId"] = "close", ["dateTime"] = "2026-10-16T09:05:00Z", ["similarity"] = 0.71, ["promptSimilarity"] = 0.71, ["responseSimilarity"] = 0.42, ["packed"] = true, ["prompt"] = "p", ["response"] = "r" },
                new JsonObject { ["turnId"] = "far", ["similarity"] = 0.31, ["promptSimilarity"] = 0.31, ["responseSimilarity"] = null, ["packed"] = false }
            },
            ["similarityThreshold"] = 0.6,
            ["enrichedPrompt"] = Prompt,
            ["steps"] = new JsonArray(),
            ["totalMs"] = 40
        })).EnrichAsync(Prompt, "desktop");

        Assert.Equal(0.6, enrichment.SimilarityThreshold);
        Assert.Equal(["close", "far"], enrichment.SimilarTurns.Select(turn => turn.TurnId).ToArray());
        Assert.True(enrichment.SimilarTurns[0].Packed);
        Assert.Equal(0.42, enrichment.SimilarTurns[0].ResponseSimilarity);
        Assert.False(enrichment.SimilarTurns[1].Packed);
        Assert.Null(enrichment.SimilarTurns[1].ResponseSimilarity);
    }

    // A turn found by nouns and by meaning is packed once, so the closing line counts it once.
    [Fact]
    public async Task The_packed_count_is_the_noun_matches_plus_the_packed_similar_turns_they_do_not_already_hold()
    {
        var enrichment = await ClientFor(Envelope(new JsonObject
        {
            ["ok"] = true,
            ["prompt"] = Prompt,
            ["lookup"] = new JsonObject { ["terms"] = new JsonArray("frog"), ["query"] = "" },
            ["turns"] = new JsonArray { new JsonObject { ["turnId"] = "both", ["score"] = 1 } },
            ["similarTurns"] = new JsonArray
            {
                new JsonObject { ["turnId"] = "both", ["similarity"] = 0.8, ["packed"] = true },
                new JsonObject { ["turnId"] = "meaning", ["similarity"] = 0.7, ["packed"] = true },
                new JsonObject { ["turnId"] = "far", ["similarity"] = 0.2, ["packed"] = false }
            },
            ["similarityThreshold"] = 0.5,
            ["enrichedPrompt"] = Prompt,
            ["steps"] = new JsonArray(),
            ["totalMs"] = 40
        })).EnrichAsync(Prompt, "desktop");

        Assert.Equal(2, enrichment.PackedTurnCount);
    }

    // Under the cap, Enrich's own packed list is the count; each packed or cut turn carries Enrich's score and reason, and its card opens on its first line.
    [Fact]
    public async Task The_packed_and_cut_turns_are_read_as_enrich_sent_them()
    {
        var enrichment = await ClientFor(Envelope(new JsonObject
        {
            ["ok"] = true,
            ["prompt"] = Prompt,
            ["lookup"] = new JsonObject { ["terms"] = new JsonArray(), ["query"] = "" },
            ["turns"] = new JsonArray(),
            ["similarTurns"] = new JsonArray(),
            ["similarityThreshold"] = 0.5,
            ["packedTurnCap"] = 1,
            ["packedTurns"] = new JsonArray { new JsonObject { ["turnId"] = "kept", ["dateTime"] = "2026-10-21 18:44", ["packScore"] = "0.812", ["packReason"] = "its meaning is 0.812 similar", ["prompt"] = "My dog's name is Rex.\nHe is a bloodhound.", ["response"] = "Rex, got it." } },
            ["cutTurns"] = new JsonArray { new JsonObject { ["turnId"] = "lost", ["packScore"] = "0.701", ["packReason"] = "its meaning is 0.701 similar; cut", ["prompt"] = "", ["response"] = "A one-year-old bloodhound." } },
            ["enrichedPrompt"] = Prompt,
            ["steps"] = new JsonArray(),
            ["totalMs"] = 40
        })).EnrichAsync(Prompt, "desktop");

        Assert.Equal((1, 1, 1), (enrichment.PackedTurnCap, enrichment.PackedTurnCount, enrichment.CutTurns.Count));
        var kept = Assert.Single(enrichment.PackedTurns);
        Assert.Equal(("0.812", "You said: My dog's name is Rex."), (kept.Score, kept.FirstLine));
        Assert.Contains("Why: its meaning is 0.812 similar", kept.Body);
        Assert.Equal("MaaS said: A one-year-old bloodhound.", enrichment.CutTurns[0].FirstLine);
    }

    // With no vector sent back the prompt's embedding is null, never an empty vector taken for a real one.
    [Fact]
    public async Task An_enrichment_without_a_vector_leaves_the_prompt_embedding_null()
        => Assert.Null((await ClientFor(Enriched()).EnrichAsync(Prompt, "desktop")).PromptEmbedding);

    // A failed step is named with its reason, so the orange line says where Enrich broke.
    [Fact]
    public async Task A_failed_step_is_named_rather_than_reported_as_a_general_failure()
    {
        var ex = await Assert.ThrowsAsync<EnrichException>(
            () => ClientFor(Failed("parse and embed words", "Azure Data Explorer refused the query.")).EnrichAsync(Prompt, "desktop"));

        Assert.Equal("parse and embed words", ex.FailedStep);
        Assert.Contains("Azure Data Explorer", ex.Message, StringComparison.Ordinal);
    }

    // Every non-success status takes one path, so one stands for all.
    [Theory]
    [InlineData(HttpStatusCode.Forbidden)] // any non-success status
    public async Task A_failing_status_code_is_a_failure(HttpStatusCode code)
    {
        var client = EnrichClient.Create(
            InvokeUri,
            _ => Task.FromResult("token"),
            new ScriptedHandler(_ => Task.FromResult(Respond(code, "{}"))));

        await Assert.ThrowsAsync<EnrichException>(() => client.EnrichAsync(Prompt, "desktop"));
    }

    // A 200 THAT SAYS Failed IS NOT A SUCCESS. The platform envelope and the stage's own `ok` are
    // different claims and both have to hold.
    [Fact]
    public async Task A_two_hundred_carrying_status_Failed_is_a_failure()
    {
        string body = new JsonObject
        {
            ["status"] = "Failed",
            ["output"] = null,
            ["errors"] = new JsonArray { "the function raised" }
        }.ToJsonString();

        await Assert.ThrowsAsync<EnrichException>(() => ClientFor(body).EnrichAsync(Prompt, "desktop"));
    }

    // A body that is not JSON is an Enrich failure, not a crash.
    [Fact]
    public async Task A_body_that_is_not_json_is_a_failure_rather_than_an_unhandled_parse_error()
        => await Assert.ThrowsAsync<EnrichException>(
            () => ClientFor("<html>gateway</html>").EnrichAsync(Prompt, "desktop"));

    // A refused Enrich leaves the turn without memory and says why, so the person still gets an answer.
    [Fact]
    public async Task A_refused_invoke_records_none_and_does_not_throw()
    {
        var client = EnrichClient.Create(
            InvokeUri,
            _ => Task.FromResult("token"),
            new ScriptedHandler(_ => Task.FromResult(Respond(HttpStatusCode.Forbidden, "{}"))));

        var outcome = await EnrichClient.EnrichBestEffortAsync(client, Prompt, "desktop", "UTC");

        Assert.Equal(EnrichClient.SourceNone, outcome.Source);
        Assert.Null(outcome.Enrichment);
        Assert.Null(outcome.Interpretation);
        Assert.NotNull(outcome.Error);
    }

    // A failed step leaves the turn without memory and keeps the step's name for the orange line.
    [Fact]
    public async Task A_failed_step_records_none_and_keeps_the_step_name()
    {
        var outcome = await EnrichClient.EnrichBestEffortAsync(
            ClientFor(Failed("parse and embed words", "Azure Data Explorer refused the query.")), Prompt, "desktop", "UTC");

        Assert.Equal(EnrichClient.SourceNone, outcome.Source);
        Assert.Equal("parse and embed words", outcome.FailedStep);
    }

    // With no Enrich configured the turn goes on without memory and says it is not configured.
    [Fact]
    public async Task No_configured_client_records_none_and_does_not_throw()
    {
        var outcome = await EnrichClient.EnrichBestEffortAsync(null, Prompt, "desktop", "UTC");

        Assert.Equal(EnrichClient.SourceNone, outcome.Source);
        Assert.Contains("not configured", outcome.Error!, StringComparison.Ordinal);
    }

    // A token that cannot be had leaves the turn without memory rather than stopping it.
    [Fact]
    public async Task A_token_that_cannot_be_minted_records_none()
    {
        var client = EnrichClient.Create(
            InvokeUri,
            _ => Task.FromException<string>(new InvalidOperationException("no token")),
            new ScriptedHandler(_ => Task.FromResult(Respond(HttpStatusCode.OK, Enriched()))));

        Assert.Equal(EnrichClient.SourceNone, (await EnrichClient.EnrichBestEffortAsync(client, Prompt, "desktop", "UTC")).Source);
    }

    // A successful Enrich packs the recalled turns into the prompt without a model call, so recall costs no tokens.
    [Fact]
    public async Task A_successful_call_records_the_recalled_turn_prompt_without_a_model()
    {
        var outcome = await EnrichClient.EnrichBestEffortAsync(ClientFor(Enriched()), Prompt, "desktop", "UTC");

        Assert.Equal(EnrichClient.SourceEnrich, outcome.Source);
        Assert.True(outcome.UsedRemote);
        Assert.Null(outcome.Model);
        Assert.Contains("You said: A frog visited", outcome.PromptFor(Prompt), StringComparison.Ordinal);
    }

    // A FAILED ENRICHMENT COSTS THE TURN ITS CONTEXT, NOT ITS ANSWER.
    [Fact]
    public void An_unenriched_turn_falls_back_to_the_prompt_the_user_typed()
        => Assert.Equal(Prompt, EnrichmentOutcome.None("nothing ran").PromptFor(Prompt));

    // A CANCELLED TURN IS NOT AN ENRICH FAILURE. Recording one would put a fabricated failure in the
    // corpus for a turn the user abandoned.
    [Fact]
    public async Task A_cancelled_turn_is_not_recorded_as_an_enrich_failure()
    {
        using var cancellation = new CancellationTokenSource();

        var client = EnrichClient.Create(
            InvokeUri,
            _ => Task.FromResult("token"),
            new ScriptedHandler(_ =>
            {
                cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
                return Task.FromResult(Respond(HttpStatusCode.OK, Enriched()));
            }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => EnrichClient.EnrichBestEffortAsync(client, Prompt, "desktop", "UTC", cancellationToken: cancellation.Token));
    }

    // Enrich's log lines show each recalled turn's score and the Packed Prompt, typed Enrich, so Logs can explain a turn.
    [Fact]
    public async Task The_log_lines_show_recall_evidence_and_the_packed_prompt()
    {
        var enrichment = await ClientFor(Enriched()).EnrichAsync(Prompt, "desktop");
        var lines = enrichment.ToLogLines();

        Assert.Equal(2, lines.Count);

        Assert.StartsWith("Enrich 1. parse and embed words", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("Enrich 2. pack prompt", lines[1], StringComparison.Ordinal);

        Assert.Contains("past-1 score=2 shared=[frog, moose]", lines[0], StringComparison.Ordinal);
        Assert.Contains(enrichment.EnrichedPrompt, lines[1], StringComparison.Ordinal);
        Assert.All(enrichment.ToTypedLogLines(), entry => Assert.Equal(LogTypes.Enrich, entry.Type));
    }

    // ------------------------------------------------------------------

    private static EnrichClient ClientFor(string body)
        => EnrichClient.Create(
            InvokeUri,
            _ => Task.FromResult("token"),
            new ScriptedHandler(_ => Task.FromResult(Respond(HttpStatusCode.OK, body))));

    // ENRICH'S ENVELOPE, WRITTEN OUT THE WAY THE FUNCTION WRITES IT: the invoke envelope
    // around an output object that reports the stage's own outcome in `ok`.
    private static string Enriched() => Envelope(new JsonObject
    {
        ["ok"] = true,
        ["prompt"] = Prompt,
        ["lookup"] = new JsonObject
        {
            ["terms"] = new JsonArray { "frog", "moose" },
            ["query"] = "let promptNouns = dynamic([\"frog\", \"moose\"]);\nlet turnSpeech = Transcripts\n| where Role == \"Exchange\";\nNodes\n| join kind=inner turnSpeech on TurnId"
        },
        ["turns"] = new JsonArray
        {
            new JsonObject
            {
                ["dateTime"] = "2026-10-10T18:00:00Z",
                ["timestamp"] = "2026-10-10T18:00:00Z",
                ["turnId"] = "past-1",
                ["score"] = 2,
                ["sharedNouns"] = new JsonArray { "frog", "moose" },
                ["prompt"] = "A frog visited",
                ["response"] = "I remember it"
            }
        },
        ["enrichedPrompt"] = Prompt + "\n\n2026-10-10T18:00:00Z\nYou said: A frog visited\nEve said: I remember it",
        ["steps"] = Steps(),
        ["totalMs"] = 20
    });

    private static string EnrichedWithNothingFound() => Envelope(new JsonObject
    {
        ["ok"] = true,
        ["prompt"] = Prompt,
        ["lookup"] = new JsonObject
        {
            ["terms"] = new JsonArray { "frog" },
            ["query"] = "Nodes | join kind=inner turnSpeech on TurnId"
        },
        ["turns"] = new JsonArray(),
        ["enrichedPrompt"] = Prompt,
        ["steps"] = Steps(false),
        ["totalMs"] = 20
    });

    private static string Failed(string step, string message) => Envelope(new JsonObject
    {
        ["ok"] = false,
        ["failure"] = new JsonObject
        {
            ["step"] = step,
            ["message"] = message,
            ["detail"] = null
        },
        ["prompt"] = Prompt,
        ["parts"] = null,
        ["lookup"] = null,
        ["turns"] = new JsonArray(),
        ["enrichedPrompt"] = Prompt,
        ["steps"] = new JsonArray(),
        ["totalMs"] = 0
    });

    private static JsonArray Steps(bool hasNouns = true) => new()
    {
        new JsonObject
        {
            ["step"] = 1,
            ["name"] = "parse and embed words",
            ["ms"] = 10,
            ["terms"] = hasNouns ? new JsonArray { "frog", "moose" } : new JsonArray()
        },
        new JsonObject
        {
            ["step"] = 2,
            ["name"] = "pack prompt",
            ["ms"] = 10,
            ["packedPrompt"] = hasNouns
                ? Prompt + "\n\n2026-10-10T18:00:00Z\nYou said: A frog visited\nEve said: I remember it"
                : Prompt
        }
    };

    // ---- Prepare: one function both channels call, polled by one client ----

    private const string PrepareUri = "https://evefunctionapp.azurewebsites.net/api/prepare/functions/prepare_conversation/invoke";

    private static string PrepareEnvelope(string blockingState) => Envelope(new PrepareReport(
        "Starting",
        [new PrepareStepReport(PrepareClusterDecision.StepName, PrepareStepReport.Blocking, blockingState, 40, "evedataexplorer is Starting")],
        50).ToJson());

    // The client polls the one Prepare route until every blocking step is ready, saying each status, then says it is running.
    [Fact]
    public async Task ThePrepareClientPollsUntilReadyAndSaysEachStatus()
    {
        var called = new List<string>();
        var answers = new Queue<string>([PrepareEnvelope(PrepareStepReport.Starting), PrepareEnvelope(PrepareStepReport.Ready)]);
        var lines = new List<string>();

        var client = new PrepareClient(PrepareClient.InvokeUriBeside(InvokeUri), _ => Task.FromResult("token"), new ScriptedHandler(request =>
        {
            called.Add(request.RequestUri!.ToString());
            return Task.FromResult(Respond(HttpStatusCode.OK, answers.Dequeue()));
        }));

        var knock = await client.PrepareUntilReadyAsync(lines.Add, CancellationToken.None, delay: (_, _) => Task.CompletedTask,
            elapsed: () => TimeSpan.FromSeconds(7), wallClock: () => new DateTimeOffset(2026, 10, 19, 19, 32, 5, TimeSpan.Zero));

        Assert.True(knock.Succeeded);
        Assert.Equal(new[] { PrepareUri, PrepareUri }, called);
        Assert.Equal(new[] { "Starting Data Explorer: last check 14:32:05", PrepareStatusText.RunningLine }, lines);
    }

    // A poll that fails in passing keeps the last status and its time, and says it is retrying, so the popup never looks frozen or reset.
    [Fact]
    public async Task AFailedPollKeepsTheLastStatusAndSaysItIsRetrying()
    {
        var answers = new Queue<HttpResponseMessage>([
            Respond(HttpStatusCode.OK, PrepareEnvelope(PrepareStepReport.Starting)),
            Respond(HttpStatusCode.ServiceUnavailable, "{}"),
            Respond(HttpStatusCode.OK, PrepareEnvelope(PrepareStepReport.Starting)),
            Respond(HttpStatusCode.OK, PrepareEnvelope(PrepareStepReport.Ready))]);
        var times = new Queue<DateTimeOffset>([
            new DateTimeOffset(2026, 10, 19, 19, 32, 5, TimeSpan.Zero),
            new DateTimeOffset(2026, 10, 19, 19, 32, 15, TimeSpan.Zero),
            new DateTimeOffset(2026, 10, 19, 19, 32, 20, TimeSpan.Zero)]);
        var lines = new List<string>();

        var client = new PrepareClient(PrepareUri, _ => Task.FromResult("token"), new ScriptedHandler(_ => Task.FromResult(answers.Dequeue())));

        var knock = await client.PrepareUntilReadyAsync(lines.Add, CancellationToken.None, delay: (_, _) => Task.CompletedTask,
            elapsed: () => TimeSpan.FromSeconds(7), wallClock: times.Dequeue);

        Assert.True(knock.Succeeded);
        Assert.Equal(new[]
        {
            "Starting Data Explorer: last check 14:32:05",
            "Starting Data Explorer: last check 14:32:05, retrying",
            "Starting Data Explorer: last check 14:32:15",
            PrepareStatusText.RunningLine
        }, lines);
    }

    // A cluster already running is ready on the first answer, and nothing is said, so no popup flashes and no caller hears a word.
    [Fact]
    public async Task AReadyFirstAnswerIsSilent()
    {
        var lines = new List<string>();
        var client = new PrepareClient(PrepareUri, _ => Task.FromResult("token"),
            new ScriptedHandler(_ => Task.FromResult(Respond(HttpStatusCode.OK, PrepareEnvelope(PrepareStepReport.Ready)))));

        var knock = await client.PrepareUntilReadyAsync(lines.Add, CancellationToken.None, delay: (_, _) => Task.CompletedTask);

        Assert.True(knock.Succeeded);
        Assert.Empty(lines);
    }

    // A route that is not deployed or not allowed answers the same way every time, so it fails at once instead of holding a turn for the bound.
    [Fact]
    public async Task ARefusedRouteFailsAtOnce()
    {
        int calls = 0;
        var client = new PrepareClient(PrepareUri, _ => Task.FromResult("token"), new ScriptedHandler(_ =>
        {
            calls++;
            return Task.FromResult(Respond(HttpStatusCode.NotFound, "{}"));
        }));

        var knock = await client.PrepareUntilReadyAsync(null, CancellationToken.None, delay: (_, _) => Task.CompletedTask);

        Assert.False(knock.Succeeded);
        Assert.Equal(1, calls);
        Assert.Contains("not deployed", knock.Detail);
    }

    // Prepare is polled until ready, refused or out of time, so a turn waits for a cold start but never forever.
    [Theory]
    [InlineData("ready", false, 60, "Ready", "every blocking step is ready")]
    [InlineData("failed", false, 60, "Failed", "a blocking step failed, which asking again will not change")]
    [InlineData("starting", false, 60, "PollAgain", "still starting inside the bound")]
    [InlineData("starting", false, 1200, "GiveUp", "still starting at the bound")]
    [InlineData(null, false, 60, "PollAgain", "no answer inside the bound, as from a cold worker")]
    [InlineData(null, true, 60, "Failed", "the route refused outright")]
    public void ThePollingDecision(string? blockingState, bool refused, int seconds, string expected, string equivalenceClass)
    {
        PrepareReport? report = blockingState is null
            ? null
            : new PrepareReport("Starting", [new PrepareStepReport("step", PrepareStepReport.Blocking, blockingState, 0, "detail")], 0);

        var decision = PrepareClient.Decide(
            new PrepareClient.Attempt(report, report is null ? "no answer" : null, refused, 0),
            TimeSpan.FromSeconds(seconds),
            TimeSpan.FromMinutes(20));

        Assert.True(expected == decision.ToString(), equivalenceClass);
    }

    private static string Envelope(JsonObject output) => new JsonObject
    {
        ["functionName"] = "enrich_prompt",
        ["invocationId"] = "test",
        ["status"] = "Succeeded",
        ["output"] = output,
        ["errors"] = new JsonArray()
    }.ToJsonString();

    private static HttpResponseMessage Respond(HttpStatusCode code, string body)
        => new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

// Enrich failing is survivable and therefore invisible, so both channels say an answer was given without memory, in the same words,
// in the place the answer is read and on the row it is recorded on.
public sealed class AnsweredWithoutMemoryTests
{
    // ---- the words -------------------------------------------------------------------------------

    // The without-memory note says why after its sentence, so the orange line explains itself.
    [Fact]
    public void TheNoteCarriesTheReasonAfterTheSentence()
    {
        string note = EnrichClient.WithoutMemoryNote(
            "recall turns: Azure Data Explorer refused the query.");

        Assert.StartsWith(EnrichClient.AnsweredWithoutMemory, note, StringComparison.Ordinal);
        Assert.Contains("Azure Data Explorer refused", note, StringComparison.Ordinal);
    }

    // A failure with no reason still says the answer had no memory, so it is never mistaken for a remembered answer.
    [Fact]
    public void AFailureWithNoReasonStillSaysTheAnswerHadNoMemory()
    {
        string note = EnrichClient.WithoutMemoryNote(null);

        Assert.StartsWith(EnrichClient.AnsweredWithoutMemory, note, StringComparison.Ordinal);
        Assert.Contains("enrichment was unavailable", note, StringComparison.Ordinal);
    }

    // A route that is not deployed yet tells the person what to run; any other refusal keeps its status and detail.
    [Theory]
    [InlineData(404, "The Prepare function is not deployed yet. Run Deploy All, which publishes it.")] // the route is missing before the first deploy
    [InlineData(403, "The Prepare function answered 403: refused")] // any other refusal names its status
    public void A_prepare_refusal_reads_as_something_a_person_can_act_on(int status, string expected)
        => Assert.Equal(expected, PrepareClient.RefusalSentence(status, "refused"));

    // The Enrichment page's noun step is a calculation: your nouns times 1 plus Eve's times the weight, one row per turn in Enrich's order.
    [Fact]
    public void The_enrichment_page_shows_a_noun_match_as_its_calculation()
    {
        string text = EnrichmentWalkthrough.NounMatches(
        [
            new NounCandidate("2023-05-26 14:35", "a", 2, 1.5, [new NounWeight("plants", "User", 1), new NounWeight("tomatoes", "Eve", 0.5)], true, "I have 3 plants", ""),
            new NounCandidate("2023-05-20 05:52", "b", 1, 1, [new NounWeight("plants", "User", 1)], false, "I planted 5 tomato plants initially", ""),
        ], 0.5);

        var rows = text.Split('\n');
        Assert.Contains(rows, row => row.StartsWith("#1") && row.Contains("1 × 1 = 1") && row.Contains("+ 1 × 0.5 = 0.5") && row.Contains("= 1.5") && row.EndsWith("recalled"));
        Assert.Contains(rows, row => row.StartsWith("#2") && row.Contains("+ 0 × 0.5 = 0") && row.EndsWith("-"));
        Assert.Contains("#2 plants (you): I planted 5 tomato plants initially", text);
    }

    // The meaning step shows the response side multiplied by the weight, the number the threshold was compared with.
    [Fact]
    public void The_enrichment_page_shows_the_response_similarity_times_the_weight()
    {
        var enrichment = new Enrichment("q", PromptInterpretation.Empty, [], "", "q", [], TimeSpan.Zero)
        {
            SimilarityThreshold = 0.5,
            SimilarTurns = [new SimilarTurn("2023-05-26 14:35", "a", 0.61, 0.61, 0.7, true, "cucumbers", "")],
        };

        string text = EnrichmentWalkthrough.Similar(enrichment, 0.5);

        Assert.Contains("your prompt 0.61; MaaS's response 0.7 × 0.5 = 0.35; counts 0.61", text);
        Assert.Contains("reaches the threshold", text);
    }

    // A trial's stored ranking reads back as it was written, so the Enrichment page compares a live run with the run's own numbers.
    [Fact]
    public void A_recall_record_reads_back_as_it_was_written()
    {
        var written = new Enrichment("q", PromptInterpretation.Empty, [], "", "q", [], TimeSpan.Zero)
        {
            EveWeight = 0.5,
            SimilarityThreshold = 0.5,
            PackedTurnCap = 5,
            NounCandidates = [new NounCandidate("2023-05-26 14:35", "a", 2, 1.5, [new NounWeight("plants", "User", 1), new NounWeight("tomatoes", "Eve", 0.5)], true, "", "")],
            PackedTurns = [new PackedTurn("2023-05-26 14:35", "a", "1.5 weighted, 2 noun(s)", "it shares", "", "")],
        };

        using var document = JsonDocument.Parse(written.RecallRecord().ToJsonString());
        var read = EnrichClient.ReadRecallRecord(document.RootElement);

        Assert.Equal(0.5, read.EveWeight);
        Assert.Equal(1.5, read.NounCandidates.Single().WeightedScore);
        Assert.Equal("Eve", read.NounCandidates.Single().NounWeights[1].Author);
        Assert.Equal("a", read.PackedTurns.Single().TurnId);
    }

    // Against a run that kept its ranking, each turn reads as its score then and now, and each packed turn as then, now or both.
    [Fact]
    public void The_enrichment_page_compares_a_live_run_with_the_run_s_ranking()
    {
        static Enrichment With(double weight, double score, bool recalled) => new("q", PromptInterpretation.Empty, [], "", "q", [], TimeSpan.Zero)
        {
            EveWeight = weight,
            NounCandidates = [new NounCandidate("2023-05-20 05:52", "fact", 1, score, [], recalled, "", "")],
            PackedTurns = recalled ? [new PackedTurn("2023-05-20 05:52", "fact", "", "", "", "")] : [],
        };

        string text = EnrichmentWalkthrough.Compare(With(0.5, 1.5, true), With(1, 2, false), "", "Run 3");

        Assert.Contains("MaaS's words weighed 1 then and 0.5 now.", text);
        Assert.Contains("2023-05-20 05:52 · 2 → 1.5 recalled", text);
        Assert.Contains("2023-05-20 05:52 · now only", text);
    }

    // A trial user's id splits into its trial and question, so a trial's turn can be traced to its run.
    [Theory]
    [InlineData("tr-0123456789ab-6456829e", "tr-0123456789ab", "6456829e")] // a benchmark question's user: the trial id, a hyphen, the question id
    [InlineData("11110005-0000-4000-8000-000000000005", null, null)] // a person, not a trial user
    public void A_trial_user_splits_into_its_trial_and_question(string userId, string? trialId, string? questionId)
    {
        (string, string)? expected = trialId is null ? null : (trialId, questionId!);
        Assert.Equal(expected, EnrichmentRunQuestion.Split(userId));
    }

    // The Graph box reads the question's own nodes and edges from the trial's graph and every past turn holding one, though Enrich gave no vectors.
    [Fact]
    public void The_question_graph_lists_its_nodes_and_edges_and_the_turns_they_reach()
    {
        var memory = new TrialMemory(
            [
                new TrialMemoryTurn("t1", "I planted 5 tomato plants initially", "Nice."),
                new TrialMemoryTurn("t2", "My cucumbers and tomato plants are thriving", "Great."),
                new TrialMemoryTurn("t3", "I like kosher salt", "Sure."),
                new TrialMemoryTurn("q", "Current Date: 2023/05/28\n\nHow many plants did I initially plant for tomatoes and cucumbers?", "I don't have a record.")
            ],
            [
                new TrialGraphPart("q", "User", "plants", "", ""),
                new TrialGraphPart("q", "User", "cucumbers", "", ""),
                new TrialGraphPart("q", "User", "plants", "did", "cucumbers"),
                new TrialGraphPart("t1", "User", "plants", "", ""),
                new TrialGraphPart("t2", "User", "plants", "", ""),
                new TrialGraphPart("t2", "User", "cucumbers", "", ""),
                new TrialGraphPart("t3", "User", "salt", "", "")
            ]);

        var graph = EnrichmentWalkthrough.GraphOf(memory, "How many plants did I initially plant for tomatoes and cucumbers?", enrichment: null);

        Assert.Equal("q", graph.QuestionTurnId);
        Assert.Equal(new[] { "cucumbers", "plants" }, graph.Nodes);
        Assert.Equal(new[] { "plants → did → cucumbers" }, graph.Edges);
        // t2 shares two nodes and t1 one; t3 shares none and is not reached.
        Assert.Equal(new[] { "cucumbers (user), plants (user)", "plants (user)" }, graph.Turns.Select(turn => turn.Graph));
        Assert.Equal(new[] { "cucumbers", "plants" }, graph.Turns[0].UserParts);
        Assert.Empty(graph.Turns[0].AssistantParts);
        Assert.Equal("Meaning: no score, Enrich has not ranked past turns", graph.Turns[0].Calculation);
    }

    // A turn that shares no noun with the prompt is still a packable when recall scored it by meaning, and it shares none.
    [Fact]
    public void ATurnFoundByMeaningAloneIsAPackable()
    {
        var memory = new TrialMemory(
            [
                new TrialMemoryTurn("t1", "I planted 5 tomato plants initially", "Nice."),
                new TrialMemoryTurn("t3", "I like kosher salt", "Sure."),
                new TrialMemoryTurn("q", "How many plants did I plant?", "I don't have a record.")
            ],
            [new TrialGraphPart("q", "User", "plants", "", ""), new TrialGraphPart("t1", "User", "plants", "", ""), new TrialGraphPart("t3", "User", "salt", "", "")]);
        var enrichment = new Enrichment("q", PromptInterpretation.Empty, ["plants"], "", "q", [], TimeSpan.Zero)
        {
            SimilarCandidates = [new SimilarTurn("2023-05-20 05:52", "t3", 0.55, 0.55, null, false, "I like kosher salt", "Sure.")]
        };

        var graph = EnrichmentWalkthrough.GraphOf(memory, "How many plants did I plant?", enrichment);

        var byMeaning = Assert.Single(graph.Turns, turn => turn.You == "I like kosher salt");
        Assert.Equal(0, byMeaning.SharedCount);
        Assert.Equal(1, Assert.Single(graph.Turns, turn => turn.You.StartsWith("I planted", StringComparison.Ordinal)).SharedCount);
    }

    // A turn left out says why, from what recall recorded: the cap, the noun slots, the similarity bar, or never ranked.
    [Theory]
    [InlineData("cut", 0.7, "past the cap of 5")]                          // cut by the cap
    [InlineData("noun", 0.4, "past the 1 noun slots, and below the 0.5 similarity bar")] // lost its noun slot, under the bar too
    [InlineData("low", 0.4, "below the 0.5 similarity bar")]               // ranked by meaning only, under the bar
    [InlineData("none", null, "not among the closest in meaning, and no noun slot")] // never ranked
    public void ATurnLeftOutSaysWhy(string turnId, double? similarity, string why)
    {
        var enrichment = new Enrichment("q", PromptInterpretation.Empty, ["plants"], "", "q", [], TimeSpan.Zero)
        {
            SimilarityThreshold = 0.5,
            PackedTurnCap = 5,
            NounCandidates =
            [
                new NounCandidate("2023-05-26 14:35", "kept", 2, 2, [], true, "", ""),
                new NounCandidate("2023-05-20 05:52", "noun", 1, 1, [], false, "", "")
            ],
            CutTurns = [new PackedTurn("2023-05-20 05:52", "cut", "", "", "", "")]
        };
        var meaning = similarity is { } value ? new SimilarTurn("", turnId, value, value, null, false, "", "") : null;

        Assert.Equal(why, EnrichmentWalkthrough.WhyNotPacked(enrichment, turnId, packed: false, meaning));
        Assert.Equal(string.Empty, EnrichmentWalkthrough.WhyNotPacked(enrichment, turnId, packed: true, meaning));
    }

    // Under vector recall a turn has no noun slot to lose, so its reason is its meaning alone.
    [Theory]
    [InlineData("noun", 0.4, "below the 0.5 similarity bar")]  // a noun candidate, but vector recall packs none
    [InlineData("none", null, "not among the closest in meaning")] // never ranked by meaning
    public void UnderVectorRecallATurnLeftOutSaysWhyByMeaningAlone(string turnId, double? similarity, string why)
    {
        var enrichment = new Enrichment("q", PromptInterpretation.Empty, ["plants"], "", "q", [], TimeSpan.Zero)
        {
            SimilarityThreshold = 0.5,
            PackedTurnCap = 5,
            RecallMethod = "vector", // as recorded before recall was by each noun alone
            NounCandidates = [new NounCandidate("2023-05-20 05:52", "noun", 1, 1, [], false, "", "")]
        };
        var meaning = similarity is { } value ? new SimilarTurn("", turnId, value, value, null, false, "", "") : null;

        Assert.Equal(why, EnrichmentWalkthrough.WhyNotPacked(enrichment, turnId, packed: false, meaning));
    }

    // A turn's meaning reads as both closenesses rounded to two places, Eve's weighted, and the larger counted.
    [Fact]
    public void AMappedTranscriptsMeaningReadsRoundedAndSaysWhichCounts()
    {
        var turn = new MappedTranscript("2023-05-20 05:52", "not packed", "plants (user)", 0.4541, 0.3482, 1, 0.4541, "I planted 5 tomato plants initially", "That's fantastic!");

        Assert.Equal("Meaning: user line 0.45, assistant reply 0.35 × 1 = 0.35, the turn counts the larger, 0.45", turn.Calculation);
    }

    // The recalled turns sort by any column; similarity puts a turn with no score last whichever way it runs.
    [Theory]
    [InlineData(TurnColumn.Order, false, "a,b,c")]        // conversation order
    [InlineData(TurnColumn.Similarity, true, "b,a,c")]    // closest first, the unscored last
    [InlineData(TurnColumn.Similarity, false, "a,b,c")]   // farthest first, the unscored still last
    [InlineData(TurnColumn.Shares, true, "c,a,b")]        // most shared nouns first
    public void TheRecalledTurnsSortByAnyColumn(TurnColumn column, bool descending, string expected)
    {
        MappedTranscript Turn(string id, int order, double? total, string graph) => new(id, "not packed", graph, total, null, 1, total, id, string.Empty) { Order = order };
        var turns = new[] { Turn("c", 3, null, "x (user), y (user)"), Turn("a", 1, 0.2, "x (user)"), Turn("b", 2, 0.6, "x (user)") };

        Assert.Equal(expected, string.Join(",", EnrichmentWalkthrough.Sort(turns, column, descending).Select(turn => turn.When)));
    }

    // Q002's question as fnParse tags it: every word is a badge, the ones not nouns say why, and each verb makes an edge from the nearest noun
    // before it to the nearest after it or says which side is missing.
    [Fact]
    public void EveryQuestionWordIsABadgeAndALeftOutWordSaysWhy()
    {
        ParsedWord Word(int position, string word, string tag, bool inList = true) => new(0, position, word, tag.Length == 0 ? [] : [tag], inList ? TagSource.Lexicon : TagSource.None);
        ParsedWord[] words =
        [
            Word(0, "how", "ADV"), Word(1, "many", "ADJ"), Word(2, "plants", "NOUN"), Word(3, "did", "AUX"), Word(4, "i", "PRON"),
            Word(5, "initially", "ADV"), Word(6, "plant", "NOUN"), Word(7, "for", "ADP"), Word(8, "tomatoes", "", inList: false),
            Word(9, "and", "CCONJ"), Word(10, "cucumbers", "NOUN"), Word(11, "grow", "VERB")
        ];

        var nouns = QuestionWords.Nouns(words);
        var verbs = QuestionWords.Verbs(words);

        Assert.Equal(new[] { "plants", "plant", "cucumbers" }, nouns.Where(word => word.Kept).Select(word => word.Word));
        Assert.Equal("pronoun, as the lexicons give it", nouns.Single(word => word.Word == "i").Why);
        Assert.Equal("untagged, in none of the four lexicons", nouns.Single(word => word.Word == "tomatoes").Why);
        Assert.Equal(new[] { "plants did plant", "cucumbers grow " }, verbs.Select(verb => $"{verb.Source} {verb.Verb} {verb.Target}")); // untagged, "tomatoes" is no verb
        Assert.Equal("no noun after it in its sentence", verbs[1].Why);
        Assert.False(verbs[1].Kept);
        // Unused holds every word that is neither a kept noun nor a kept edge's verb, a verb that made no edge saying both why.
        var unused = QuestionWords.Unused(nouns, verbs);
        Assert.DoesNotContain(unused, word => word.Word is "did" or "plants");
        Assert.Contains(unused, word => word.Word == "tomatoes" && word.Why == "untagged, in none of the four lexicons"); // untagged, it is no edge's verb now
        Assert.Contains(unused, word => word.Word == "grow" && word.Why.EndsWith("no noun after it in its sentence", StringComparison.Ordinal));
    }

    // fnParse's TaggedBy column read as what decided a word's parts, or none when no lexicon holds the word.
    [Theory]
    [InlineData("lexicon", TagSource.Lexicon)]     // the parts the lexicons give it
    [InlineData("none", TagSource.None)]           // in no lexicon, so no parts
    [InlineData("excluded", TagSource.Excluded)]   // on the stop list, whatever the lexicons say
    [InlineData("word list", TagSource.NotGiven)]  // an fnParse deployed before every part, which names the lexicon it took
    [InlineData("", TagSource.NotGiven)]           // an fnParse deployed before TaggedBy, which gives no reason
    public void FnParsesTaggedByReadsAsWhereTheTagCameFrom(string taggedBy, TagSource source)
        => Assert.Equal(source, LexiconTagging.ReadTaggedBy(taggedBy));

    // A sentence tagged by fnParse, every word a row with what the graph makes of it and why, the reason as fnParse gives it.
    [Fact]
    public void EveryWordOfATaggedSentenceSaysWhatTheGraphMakesOfIt()
    {
        var rows = KustoTable.Read("""
            [{"TableKind":"PrimaryResult",
              "Columns":[{"ColumnName":"Sentence"},{"ColumnName":"Position"},{"ColumnName":"Word"},{"ColumnName":"Tags"},{"ColumnName":"TaggedBy"}],
              "Rows":[[0,0,"i",["PRON"],"lexicon"],[0,1,"planted",["VERB"],"lexicon"],[0,2,"tomatoes",["NOUN"],"lexicon"],[0,3,"for",[],"none"],[0,4,"cucumbers",["NOUN"],"lexicon"],[0,5,"katy",["PROPN"],"lexicon"]]}]
            """);

        var words = LexiconTagging.Rows(LexiconTagging.Read(rows));

        Assert.Equal(new[] { "not used", "no edge: no noun before it in its sentence", "a node", "not used", "a node", "not used" },
            words.Select(word => word.Role));
        Assert.Equal("pronoun, as the lexicons give it", words[0].Why);
        Assert.Equal("noun, as the lexicons give it", words[2].Why);
        Assert.Equal("untagged, in none of the four lexicons", words[3].Why);
        Assert.Equal("name, as the lexicons give it", words[5].Why);
    }

    // A word the lexicons call a noun and a verb is a node, and an edge too between two other nouns; a verb is never its own source.
    [Fact]
    public void AWordThatIsANounAndAVerbIsANodeAndAnEdge()
    {
        var rows = KustoTable.Read("""
            [{"TableKind":"PrimaryResult",
              "Columns":[{"ColumnName":"Sentence"},{"ColumnName":"Position"},{"ColumnName":"Word"},{"ColumnName":"Tags"},{"ColumnName":"TaggedBy"}],
              "Rows":[[0,0,"dogs",["NOUN"],"lexicon"],[0,1,"love",["NOUN","VERB"],"lexicon"],[0,2,"bones",["NOUN"],"lexicon"]]}]
            """);

        var words = LexiconTagging.Rows(LexiconTagging.Read(rows));

        Assert.Equal(new[] { "a node", "a node, and an edge, dogs to bones", "a node" }, words.Select(word => word.Role));
        Assert.Equal(["NOUN", "VERB"], words[1].Parts!);
        Assert.Equal(["NOUN"], words[0].Parts!);
        Assert.Equal("noun or verb, as the lexicons give it", words[1].Why);
    }

    // enrich_prompt's Parse box colours a lexicon's cell as the part it gave that made the word a node or an edge, and only that lexicon's.
    [Theory]
    [InlineData("NOUN,VERB", "NOUN", "NOUN")]       // the lexicon gives the part that made a node
    [InlineData("VERB", "NOUN", "")]                // the lexicon gives a part, but not the one used
    [InlineData("", "NOUN", "")]                    // the lexicon does not hold the word
    [InlineData("VERB", "NOUN,VERB", "VERB")]       // a node and an edge, the lexicon giving only the verb
    [InlineData("NOUN", "", "")]                    // a word used for nothing
    public void AUsedPartIsHighlightedOnlyWhereALexiconGivesIt(string lexicon, string used, string highlighted)
        => Assert.Equal(highlighted, new WordSources("dog", "", lexicon, "", "", "", UsedParts: WordSources.Split(used)).UsedPartIn(lexicon));

    // An fnParse not yet redeployed gives one Tag, read as a list of one so the Parse box still draws until Deploy All.
    [Fact]
    public void AnFnParseBeforeEveryPartIsReadAsOnePart()
    {
        var rows = KustoTable.Read("""
            [{"TableKind":"PrimaryResult",
              "Columns":[{"ColumnName":"Sentence"},{"ColumnName":"Position"},{"ColumnName":"Word"},{"ColumnName":"Tag"},{"ColumnName":"TaggedBy"}],
              "Rows":[[0,0,"dog","NOUN","word list"]]}]
            """);

        var word = LexiconTagging.Read(rows).Single();

        Assert.Equal(["NOUN"], word.Tags);
        Assert.Equal(TagSource.NotGiven, word.Source);
    }

    // Compounds and triples read as the page shows them, in the order said, and a sentence with none says so.
    [Fact]
    public void CompoundsAndTriplesReadInTheOrderSaid()
    {
        var compounds = LexiconTagging.ReadCompounds(KustoTable.Read("""
            [{"TableKind":"PrimaryResult","Columns":[{"ColumnName":"Sentence"},{"ColumnName":"Position"},{"ColumnName":"Compound"}],
              "Rows":[[1,9,"katy trail"],[0,3,"tomato plants"]]}]
            """));
        var triples = LexiconTagging.ReadTriples(KustoTable.Read("""
            [{"TableKind":"PrimaryResult","Columns":[{"ColumnName":"Sentence"},{"ColumnName":"Position"},{"ColumnName":"Source"},{"ColumnName":"Verb"},{"ColumnName":"Target"}],
              "Rows":[[0,2,"rich","planted","plants"]]}]
            """));

        Assert.Equal("tomato plants · katy trail", LexiconTagging.FoundLine("compounds", compounds));
        Assert.Equal("rich → planted → plants", LexiconTagging.FoundLine("triples", triples));
        Assert.Equal("No triples.", LexiconTagging.FoundLine("triples", []));
    }

    // The Words page says which words of how many it shows, and that nothing matched when nothing did.
    [Theory]
    [InlineData(0, 2, 2, "", "1–2 of 2 words.")]                                  // everything on one page
    [InlineData(1, 50, 1234, "to", "51–100 of 1,234 words holding \"to\".")]   // the second page of a search
    [InlineData(0, 0, 0, "zzz", "No words holding \"zzz\".")]                  // nothing matched
    public void TheWordsPageSaysWhichWordsItShows(int page, int shown, int total, string search, string expected)
        => Assert.Equal(expected, LexiconWords.Line(page, shown, total, search));

    // A heading pressed sorts by it ascending, pressed again descending, and each page is the next of the same order in Data Explorer.
    [Theory]
    [InlineData(WordsColumn.Word, false, WordsColumn.Tag, WordsColumn.Tag, false, "| order by Tag asc, Letters desc, Entry asc")] // another heading starts ascending
    [InlineData(WordsColumn.Tag, false, WordsColumn.Tag, WordsColumn.Tag, true, "| order by Tag desc, Letters desc, Entry asc")]  // the same heading reverses
    [InlineData(WordsColumn.Tag, true, WordsColumn.Word, WordsColumn.Word, false, "| order by Letters desc, Entry asc")]          // back to the word, ascending
    public void AHeadingPressedSortsEveryMatch(WordsColumn current, bool descending, WordsColumn pressed, WordsColumn column, bool reversed, string order)
    {
        var next = LexiconWords.Press(current, descending, pressed);

        Assert.Equal((column, reversed), next);
        Assert.Contains(order, LexiconWords.Query("to", next.Column, next.Descending), StringComparison.Ordinal);
        Assert.Contains("where Row > 50 and Row <= 100", LexiconWords.Query("to", next.Column, next.Descending, page: 1), StringComparison.Ordinal);
    }

    // Each word reads with every part each lexicon gives it, empty where a lexicon does not hold it, and the tag fnParse would give.
    [Fact]
    public void AWordReadsWithEveryLexiconsTag()
    {
        var (words, total) = LexiconWords.Read(KustoTable.Read("""
            [{"TableKind":"PrimaryResult",
              "Columns":[{"ColumnName":"Entry"},{"ColumnName":"Treebank"},{"ColumnName":"WordNet"},{"ColumnName":"Wiktionary"},{"ColumnName":"Brown"},{"ColumnName":"Tag"},{"ColumnName":"Row"},{"ColumnName":"Total"}],
              "Rows":[["salt","NOUN","NOUN","","NOUN","NOUN",1,3],["tomatoes","","NOUN","NOUN","","NOUN",2,3],["plant","NOUN,VERB","NOUN,VERB","NOUN","VERB","NOUN",3,3]]}]
            """));

        Assert.Equal(3, total);
        Assert.Equal(new WordSources("tomatoes", "NOUN", "", "NOUN", "NOUN", ""), words[1]);
        Assert.Equal(new[] { "NOUN", "VERB" }, words[2].AllTags); // a lexicon's cell holds every part it gives the word
    }

    // A searched word says how many turns made it a node, and how many of the four lexicons hold it.
    [Theory]
    [InlineData(0, "")]                      // not in the graph
    [InlineData(1, "a node in 1 turn")]      // one turn
    [InlineData(1234, "a node in 1,234 turns")] // many
    public void ASearchedWordSaysHowManyTurnsMadeItANode(int turns, string expected)
    {
        Assert.Equal(expected, LexiconWords.InGraph(turns));
        Assert.Equal(2, new WordSources("salt", "NOUN", "NOUN", "", "NOUN", "").Lexicons);
        Assert.Contains("| order by Lexicons desc, Letters desc, Entry asc", LexiconWords.Query("", WordsColumn.Lexicons, descending: true), StringComparison.Ordinal);
    }

    // An exclusion is kept lowercased, appended rather than updated, and drops out of the proposals once it stands.
    [Fact]
    public void AnExclusionIsAppendedLowercasedAndLeavesTheProposals()
    {
        var at = new DateTimeOffset(2026, 11, 19, 17, 0, 0, TimeSpan.Zero);
        string command = ExcludedWordsTable.AppendCommand([new ExcludedWord("Aaaagh", true, "rich", "a shout", at)]);

        Assert.StartsWith(".set-or-append ExcludedWords <|", command, StringComparison.Ordinal);
        Assert.Contains("\"aaaagh\", true, \"rich\", \"a shout\", datetime(2026-11-19T17:00:00.0000000Z)", command, StringComparison.Ordinal);
        Assert.Contains("arg_max(ExcludedAt", ExcludedWordsTable.StandingQuery, StringComparison.Ordinal);
        Assert.DoesNotContain(ExcludedWordsTable.Remaining([new ExcludedWord("Lolo", true, "rich", "baby talk repeated", at)]), proposal => proposal.Word == "lolo");
        Assert.Equal(ExcludedWordsTable.Proposed.Count, ExcludedWordsTable.Remaining([]).Count);
        Assert.Contains(ExcludedWordsTable.Proposed, proposal => proposal.Word == "the"); // a word of grammar is proposed
        Assert.DoesNotContain(ExcludedWordsTable.Proposed, proposal => proposal.Word is "is" or "has"); // a helper verb is left, since an edge is often one
        Assert.Equal(ExcludedWordsTable.Proposed.Count, ExcludedWordsTable.Proposed.Select(proposal => proposal.Word).Distinct().Count()); // each proposed once
    }

    // A word some lexicon calls a noun and a determiner is proposed with that reason, joined to the build's own proposals: a word both propose
    // is kept once with the build's reason, and one already excluded is not proposed.
    [Fact]
    public void ANounAndDeterminerIsProposedBesideTheBuildsOwn()
    {
        var rows = KustoTable.Read("""
            [{"TableKind":"PrimaryResult","Columns":[{"ColumnName":"Word"}],"Rows":[["A"],["umpteen"],["what"]]}]
            """);
        var found = ExcludedWordsTable.ReadNounAndDeterminer(rows);
        var at = new DateTimeOffset(2026, 11, 21, 9, 0, 0, TimeSpan.Zero);

        var remaining = ExcludedWordsTable.Remaining([new ExcludedWord("what", true, "rich", "a word of grammar", at)], found);

        Assert.Equal(["a", "umpteen", "what"], found.Select(proposal => proposal.Word));
        Assert.Equal(ExcludedWordsTable.NounAndDeterminer, remaining.Single(proposal => proposal.Word == "umpteen").Because);
        Assert.NotEqual(ExcludedWordsTable.NounAndDeterminer, remaining.Single(proposal => proposal.Word == "a").Because);
        Assert.DoesNotContain(remaining, proposal => proposal.Word == "what");
        Assert.Equal(ExcludedWordsTable.Proposed.Count + 1, ExcludedWordsTable.All(found).Count);
        Assert.Contains("dcount(Tag) by Word | where Parts == 2", ExcludedWordsTable.NounAndDeterminerQuery, StringComparison.Ordinal);
    }

    // The Part filter narrows Words to words any lexicon gives a chosen part, several at once, a verb-only choice counting edges, and a word
    // says what else the lexicons call it.
    [Theory]
    [InlineData("NOUN,PROPN", "set_intersect(split(Brown, \",\"), dynamic([\"NOUN\", \"PROPN\"]))", "by NodeId) on NodeId", "also a verb")]  // nouns and names: possible nodes
    [InlineData("VERB,AUX", "set_intersect(split(Brown, \",\"), dynamic([\"VERB\", \"AUX\"]))", "by NodeId = Type) on NodeId", "also a noun")] // verbs alone: possible edges
    [InlineData("ADJ,ADV", "set_intersect(split(Brown, \",\"), dynamic([\"ADJ\", \"ADV\"]))", "by NodeId) on NodeId", "also a noun, a verb")]  // any other parts, several at once
    public void ThePartFilterNarrowsWordsAndSaysWhatElseAWordIs(string chosen, string filter, string graphed, string also)
    {
        var tags = WordTypes.Tags(chosen.Split(','));
        string query = LexiconWords.Query("", tags: tags);
        var plant = new WordSources("plant", "NOUN", "NOUN", "VERB", "", "");

        Assert.Contains(filter, query, StringComparison.Ordinal);
        Assert.Contains(graphed, query, StringComparison.Ordinal);
        Assert.Equal(also, WordTypes.Also(tags, plant));
        Assert.Empty(WordTypes.Tags(WordTypes.All.Select(part => part.Value).ToArray())); // every part chosen is no filter
        Assert.DoesNotContain("set_intersect(split(Brown", LexiconWords.Query(""), StringComparison.Ordinal);
    }

    // A lexicon's Words button narrows Words to the words that lexicon holds, and a part chosen with it is read from the chosen lexicons only.
    [Theory]
    [InlineData("Brown", "", "\n| where isnotempty(Brown)")]                                                   // one lexicon, every part: what it holds
    [InlineData("Treebank,Wiktionary", "", "\n| where isnotempty(Treebank) or isnotempty(Wiktionary)")]       // several lexicons, every part
    [InlineData("WordNet", "ADJ", "\n| where array_length(set_intersect(split(WordNet, \",\"), dynamic([\"ADJ\"]))) > 0")] // one lexicon and one part
    [InlineData("", "", "")]                                                                                  // no lexicon chosen reads as all four
    [InlineData("Treebank,WordNet,Wiktionary,Brown", "", "")]                                                 // all four and every part: no clause
    public void TheLexiconFilterNarrowsWordsToTheLexiconsChosen(string lexicons, string tags, string clause)
    {
        string[] Split(string text) => text.Length == 0 ? [] : text.Split(',');

        Assert.Equal(clause, LexiconWords.PartFilter(Split(tags), Split(lexicons)));
    }

    // A tagged sentence takes fnParse's tag, role and reason by position beside each lexicon's own.
    [Fact]
    public void ASentencesWordsTakeFnParsesTagBesideEachLexicons()
    {
        var rows = KustoTable.Read("""
            [{"TableKind":"PrimaryResult",
              "Columns":[{"ColumnName":"Position"},{"ColumnName":"Entry"},{"ColumnName":"Treebank"},{"ColumnName":"WordNet"},{"ColumnName":"Wiktionary"},{"ColumnName":"Brown"}],
              "Rows":[[0,"Salt","","NOUN","",""]]}]
            """);
        ParsedWord[] parsed = [new(0, 0, "salt", ["NOUN", "VERB"], TagSource.Lexicon)];
        LexiconWordRow[] graphed = [new("salt", "a node", "noun or verb, as the lexicons give it", true)];

        var words = LexiconWords.ReadSentence(rows, parsed, graphed);

        Assert.Equal(new WordSources("Salt", "NOUN,VERB", "", "NOUN", "", "", "a node", "noun or verb, as the lexicons give it", true), words.Single());
        Assert.Contains("extract_all", LexiconWords.SentenceQuery("Salt it"), StringComparison.Ordinal);
    }

    // The Source column names each lexicon in a cell's width.
    [Theory]
    [InlineData("Universal Dependencies English Web Treebank v2.18 (2026-05-15)", "Treebank")]     // the treebank, in words and without its version
    [InlineData("Open English WordNet 9b6aca7 (2026-11-13)", "WordNet")]                          // WordNet, in words and without its commit
    [InlineData("Some Other List", "Some Other List")]                                             // anything else as given
    public void EachLexiconIsNamedShortForItsColumn(string source, string shortName)
        => Assert.Equal(shortName, LexiconSources.ShortName(source));

    // A running Download or Import's line, cut to what fits under its button.
    [Theory]
    [InlineData("raw-wiktextract-data.jsonl.gz: 1,600 of 2,939 MB", "1,600 of 2,939 MB")]                 // a download whose size is known
    [InlineData("brown.zip: 12 MB", "12 MB")]                                                             // a download whose size is not
    [InlineData("raw-wiktextract-data.jsonl.gz: 248.0 of 2939.7 MB, 8%, elapsed 2:00s", "248.0 of 2939.7 MB")] // FetchFile's line, its share and time after
    [InlineData("converting: 3,000,000 entries read, 410 of 2,939 MB", "converting 410 of 2,939 MB")]     // converting a big file
    [InlineData("loading Words_Treebank_Staged batch 3/41", "batch 3 of 41")]                               // a built-in list loading
    [InlineData("Words_WordNet holds 61000 of 73213 rows; waiting", "61000 of 73213 rows")]             // waiting for rows to land
    [InlineData("Uploading brown-ingest.jsonl to Azure Data Explorer's temporary storage", "uploading")]  // any other step, by its first word
    [InlineData("", "working")]                                                                           // nothing said yet
    public void A_running_download_or_import_shows_a_short_line(string line, string shown)
        => Assert.Equal(shown, LexiconProgress.Short(line));

    // Lexicons draws the four in the order fnParse reads them, each under the key the counts query names it by.
    [Fact]
    public void TheLexiconsAreDrawnInTheOrderFnParseReadsThem()
    {
        var treebank = new WordListData("Universal Dependencies English Web Treebank v2.18 (2026-05-15)", "u", "l", "t", [new("dog", "NOUN")]);
        var wordNet = new WordListData("Open English WordNet 9b6aca7 (2026-11-13)", "u", "l", "t", [new("stinky", "ADJ")]);

        var sources = LexiconSources.All(treebank, wordNet);

        Assert.Equal(new[] { LexiconSources.Treebank, LexiconSources.WordNet, LexiconSources.Wiktionary, LexiconSources.Brown }, sources.Select(source => source.Key));
        Assert.Empty(sources[3].Rows); // Brown's list is on this machine only after a Download
        Assert.Empty(sources[2].Rows); // so is Wiktionary's
        // A purge empties exactly the lexicon's own table.
        Assert.Equal(new[] { ".clear table Words_Treebank data" }, LexiconSources.PurgeCommands(sources[0]));
        Assert.Equal(new[] { ".clear table Words_WordNet data" }, LexiconSources.PurgeCommands(sources[1]));
        Assert.Equal(new[] { ".clear table Words_Wiktionary data" }, LexiconSources.PurgeCommands(sources[2]));
        Assert.Equal(new[] { ".clear table Words_Brown data" }, LexiconSources.PurgeCommands(sources[3]));
    }

    // A list not on this machine, Wiktionary's before a Download, says what Data Explorer holds rather than calling it different.
    [Fact]
    public void AListNotOnThisMachineSaysWhatDataExplorerHolds()
    {
        var held = new Dictionary<string, long> { ["NOUN"] = 3, ["VERB"] = 2 };

        Assert.Equal(LexiconTagging.ListStanding.Imported, LexiconTagging.Standing([], held));
    }

    // A list stands against Data Explorer by its rows per type: the badge reads it.
    [Theory]
    [InlineData(null, LexiconTagging.ListStanding.NotRead)]                // before the page has read it
    [InlineData("", LexiconTagging.ListStanding.NotImported)]              // an empty table
    [InlineData("DET:2,PRON:1,VERB:1", LexiconTagging.ListStanding.Imported)] // every type's count matches
    [InlineData("DET:2,PRON:1", LexiconTagging.ListStanding.Differs)]      // a type missing
    public void AListStandsAgainstWhatDataExplorerHolds(string? deployed, LexiconTagging.ListStanding standing)
    {
        IReadOnlyDictionary<string, long>? counts = deployed is null ? null
            : deployed.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split(':'))
                .ToDictionary(part => part[0], part => long.Parse(part[1]));

        Assert.Equal(standing, LexiconTagging.Standing([new("the", "DET"), new("a", "DET"), new("i", "PRON"), new("planted", "VERB")], counts));
    }

    // An empty packed prompt says whether Enrich failed, was skipped, or ran and found nothing, from the trial's own Enrich stage.
    [Theory]
    [InlineData("failed", "Vector recall could not rank past turns", 0, "Enrich failed, so MaaS was given the question alone, as Ephemeral is: Vector recall could not rank past turns")] // a Persistent trial whose Enrich failed
    [InlineData("skipped", "memory type none answers without enrichment", 0, "Enrich was skipped: memory type none answers without enrichment")] // an Ephemeral trial
    [InlineData("enriched", "", 0, "Enrich ran and packed no past turn: nothing it found passed the noun match or the similarity threshold.")] // ran and found nothing
    [InlineData("enriched", "", 2, "Enrich ran and packed 2 past turns.")] // ran and packed
    [InlineData("", "", 0, "The trial recorded no Enrich stage for this question.")] // no record of the stage
    public void The_enrich_line_says_why_a_packed_prompt_is_empty(string outcome, string error, int packed, string expected)
        => Assert.Equal(expected, new EnrichmentRunQuestion("", "", "", null) { EnrichOutcome = outcome, EnrichError = error }.EnrichLine(packed));


    // Why each turn was packed: the graph items that matched it, both vector scores and the calculation, packed turns first in their order.
    [Fact]
    public void The_enrichment_page_says_why_each_turn_was_packed()
    {
        var enrichment = new Enrichment("q", PromptInterpretation.Empty, ["plants"], "", "q", [], TimeSpan.Zero)
        {
            EveWeight = 0.5,
            SimilarityThreshold = 0.5,
            PackedTurnCap = 5,
            NounCandidates =
            [
                new NounCandidate("2023-05-26 14:35", "cucumbers", 1, 1, [new NounWeight("plants", "User", 1)], true, "I have 3 plants", "Salad ideas"),
                new NounCandidate("2023-05-20 05:52", "tomatoes", 1, 1, [new NounWeight("plants", "User", 1)], false, "I planted 5 tomato plants initially", "Great"),
            ],
            SimilarCandidates = [new SimilarTurn("2023-05-20 05:52", "tomatoes", 0.42, 0.42, 0.6, false, "I planted 5 tomato plants initially", "Great")],
            PackedTurns = [new PackedTurn("2023-05-26 14:35", "cucumbers", "1 noun(s)", "", "", "")],
        };

        string text = EnrichmentWalkthrough.WhyPacked(enrichment, 0.5);

        Assert.True(text.IndexOf("2023-05-26 14:35 · packed 1st", StringComparison.Ordinal) < text.IndexOf("2023-05-20 05:52 · not packed", StringComparison.Ordinal));
        Assert.Contains("Graph:    plants (you) 1 = 1, noun rank 2, not picked", text);
        Assert.Contains("Meaning:  you 0.42 · MaaS 0.6 × 0.5 = 0.3 → 0.42, meaning rank 1, below 0.5", text);
        Assert.Contains("Meaning:  not among the 25 closest", text);
    }

    // What a run packed is read back out of its packed prompt, each past turn as when, what was said and what Eve said, in packing order.
    [Fact]
    public void The_enrichment_page_reads_what_a_run_packed_out_of_its_packed_prompt()
    {
        string packed = "How many plants? | **Instruction**: End the answer once it is answered. | **when**: 2023-05-28 21:42"
            + " | **2023-05-26 14:35, you said**: I've got 3 plants | **eve said**: Congratulations"
            + " | **2023-05-20 05:52, you said**: My tomato plants | **eve said**: You're a quick learner";

        var items = EnrichmentWalkthrough.ReadPackedItems(packed);

        Assert.Equal(new[] { ("2023-05-26 14:35", "I've got 3 plants", "Congratulations"), ("2023-05-20 05:52", "My tomato plants", "You're a quick learner") }, items);
        Assert.Contains("2. 2023-05-20 05:52", EnrichmentWalkthrough.PackedItems(packed));
    }

    // A benchmark that names its speakers heads each side with them, and those turns are read back the same.
    [Fact]
    public void A_packed_prompt_headed_by_the_speakers_names_is_read_the_same()
    {
        string packed = "How did Evan get into painting? | **2023-05-18 13:47, Evan said**: My friend got me into it | **Sam said**: Wow!";

        Assert.Equal(new[] { ("2023-05-18 13:47", "My friend got me into it", "Wow!") }, EnrichmentWalkthrough.ReadPackedItems(packed));
    }
    // ---- Test: enrich_prompt: what Enrich returned, read into its steps and turns ----------------------------------------

    // What Enrich returns for "What European countries has Maria been to?": t2 packed with the turn before it, t5 cut by the cap, t0 not picked.
    private static Enrichment EnrichedForTest()
        => new("What European countries has Maria been to?", PromptInterpretation.Empty, ["maria", "countries"], string.Empty, "packed prompt",
            [new EnrichStep(1, EnrichSteps.EmbedPrompt, 120, []), new EnrichStep(2, EnrichSteps.RecallTurns, 900, ["maria", "countries"]),
             new EnrichStep(3, EnrichSteps.RecallSimilarTurns, 900, []), new EnrichStep(4, EnrichSteps.PackPrompt, 5, [])], TimeSpan.FromSeconds(2))
        {
            PackedTurns = [new("2023-05-04T15:18:00Z", "t1", "", PrecedingPairs.Reason("t2"), "Nice pic", "Thanks"), new("2023-05-04T15:19:00Z", "t2", "0.484", "meaning 0.484", "Your trip?", "Solitude")],
            CutTurns = [new("2023-05-04T15:20:00Z", "t5", "0.45", "meaning 0.45; cut", "Paris?", "Yes")],
            SimilarCandidates = [new("2023-05-04T15:19:00Z", "t2", 0.484, 0.484, null, true, "Your trip?", "Solitude") { Noun = "countries" },
                new("2023-05-04T15:20:00Z", "t5", 0.45, 0.45, null, false, "Paris?", "Yes") { Noun = "countries" },
                new("2023-05-04T15:17:00Z", "t0", 0.37, 0.37, null, false, "The story?", "Spain") { Noun = "maria" }],
            NounEmbeddings = [new("maria", new JsonArray(0.1, 0.2, 0.3), ""), new("countries", null, "throttled")],
            SimilarityThreshold = 0.4,
            PackedTurnCap = 5,
            EveWeight = 1.0,
            PromptEmbedding = new JsonArray(0.1, 0.2, 0.3),
        };

    // get_locations' Test box asks the deployed function with the names given as a table.
    [Fact]
    public void Get_locations_test_box_asks_the_deployed_function()
        => Assert.Equal("let Names = datatable(Name:string) [\"England\"];\nget_locations(Names) | project Key, Location, Level, Country, Continent", GeoNamesLocations.LookupQuery(["England"]));

    // A status line from enrich_prompt_stream is read into each step's state; a line that is not one is none.
    [Theory]
    [InlineData("""{"status":true,"elapsedMs":3200,"steps":[{"name":"parse prompt","state":"done","startMs":0,"ms":400},{"name":"embed words","state":"running","startMs":400,"ms":2800}]}""", "parse prompt=done, embed words=running")] // a status
    [InlineData("""{"text":"hello"}""", "")]  // not a status
    [InlineData("not json", "")]             // not JSON
    public void A_status_line_is_read_into_each_steps_state(string line, string expected)
        => Assert.Equal(expected, EnrichStatus.Read(line) is { } status ? string.Join(", ", status.Steps.Select(step => $"{step.Name}={step.State}")) : string.Empty);

    // A turn packed as the turn before another is listed under it once, not again as not picked.
    [Fact]
    public void A_turn_packed_as_the_turn_before_is_not_listed_again_as_not_picked()
    {
        static PackCandidate Turn(string outcome, string id, string precedes = "") => new(outcome, string.Empty, id, null, string.Empty, string.Empty, precedes, null, string.Empty, null, null);
        var candidates = new[] { Turn("packed", "t3"), Turn("turn before", "t8", precedes: "t3"), Turn("not picked", "t6"), Turn("not picked", "t8") };

        var groups = PackOutcome.Grouped(candidates);

        Assert.Equal(["t3", "t6"], groups.Select(group => group.Turn.TurnId).ToArray());
        Assert.Equal(["t8"], groups[0].Before.Select(candidate => candidate.TurnId).ToArray());
    }

    // A turn two before sits with the turn before inside its packed turn, nearest first.
    [Fact]
    public void Test_fnEnrich_groups_every_turn_before_a_packed_turn()
    {
        static PackCandidate Turn(string outcome, string id, string precedes = "", int? hop = null) => new(outcome, string.Empty, id, null, string.Empty, string.Empty, precedes, null, string.Empty, null, null, hop);
        var candidates = new[] { Turn("packed", "t3"), Turn("turn before", "t2", "t3", 1), Turn("turn before", "t1", "t3", 2) };

        var groups = PackOutcome.Grouped(candidates);

        Assert.Equal(["t3"], groups.Select(group => group.Turn.TurnId).ToArray());
        Assert.Equal(["t2", "t1"], groups[0].Before.Select(candidate => candidate.TurnId).ToArray());
    }

    // The Test box shows only the outcomes ticked, so a long list can be narrowed to what was packed.
    [Theory]
    [InlineData(true, false, "t3,t9", "the page as it opens: not picked hidden, a turn before shown alone counting as packed")]
    [InlineData(true, true, "t3,t5,t6,t9", "every outcome ticked")]
    [InlineData(false, true, "t5,t6", "only not picked, a turn the cap cut counting as not picked")]
    public void Test_fnEnrich_shows_the_outcomes_ticked(bool packed, bool notPicked, string expected, string _)
    {
        static PackCandidate Turn(string outcome, string id) => new(outcome, string.Empty, id, null, string.Empty, string.Empty, string.Empty, null, string.Empty, null, null);
        PackGroup[] groups = [new(Turn("packed", "t3"), []), new(Turn("cut", "t5"), []), new(Turn("not picked", "t6"), []), new(Turn("turn before", "t9"), [])];

        Assert.Equal(expected, string.Join(",", PackOutcome.Shown(groups, packed, notPicked).Select(group => group.Turn.TurnId)));
    }

}

