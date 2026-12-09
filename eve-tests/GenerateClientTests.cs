using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using maas.Data;
using maas.Providers;

namespace maas.Tests;

// The process function's client, executed with no network: it takes its transport as an HttpMessageHandler and its token as a delegate.
// A 200 is not a success, a refused call is a typed value, nothing retries (eve-documentation/DECISIONS.md#decision-fngenerate-is-the-one-model-door-and-never-retries), and a failed call still writes a ledger row.
public sealed class GenerateClientTests
{
    private const string InvokeUri = "https://evefunctionapp.azurewebsites.net/api/functions/fnGenerate/invoke";

    // An answer comes back with every token count, cache reads and writes included, so its cost can be priced.
    [Fact]
    public async Task An_inferred_response_is_returned_with_its_usage()
    {
        var client = ClientFor(Succeeded(Output(text: "Greg is your best friend.")));

        var result = await client.GenerateAsync("who is greg", "", "", "claude-sonnet-5", CostCallers.Generation);

        Assert.True(result.Ok);
        Assert.Equal("Greg is your best friend.", result.Response);
        Assert.Null(result.Failure);
        Assert.Equal(9_000, result.Usage.InputTokens);
        Assert.Equal(6_000, result.Usage.CacheWriteInputTokens);
        Assert.Equal(2_000, result.Usage.CacheReadInputTokens);
        Assert.Equal(120, result.Usage.OutputTokens);
    }

    // The model that RAN, not the alias that was asked for. The ledger has to record what was
    // billed, and a rate entered for a dated snapshot can only match if the snapshot is recorded.
    [Fact]
    public async Task The_model_reported_by_the_function_is_the_one_recorded()
    {
        var result = await ClientFor(Succeeded(Output(model: "claude-sonnet-5-20250930")))
            .GenerateAsync("p", "", "", "claude-sonnet-5", CostCallers.Generation);

        Assert.Equal("claude-sonnet-5-20250930", result.Model);
    }

    // The context is an argument, not a decision: neither client nor function assembles it, or assembly would be unmeasurable.
    [Fact]
    public async Task The_prompt_interpretation_and_context_are_all_sent_by_name()
    {
        JsonNode? sent = null;

        var client = ClientFor(async request =>
        {
            sent = JsonNode.Parse(await request.Content!.ReadAsStringAsync());
            return Ok(Succeeded(Output()));
        });

        await client.GenerateAsync("the prompt", "the interpretation", "the context", "m", CostCallers.Generation, maxTokens: 500);

        Assert.Equal("the prompt", sent!["prompt"]!.GetValue<string>());
        Assert.Equal("the interpretation", sent["interpretation"]!.GetValue<string>());
        Assert.Equal("the context", sent["promptContext"]!.GetValue<string>());
        Assert.Equal("m", sent["model"]!.GetValue<string>());
        Assert.Equal(500, sent["maxTokens"]!.GetValue<int>());
    }

    // The thread goes on the wire in the lower-case names the function reads; no thread is an empty array, an Unthreaded turn.
    [Fact]
    public async Task The_thread_is_sent_as_prompt_and_response_pairs()
    {
        var bodies = new List<JsonNode?>();

        var client = ClientFor(async request =>
        {
            bodies.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync()));
            return Ok(Succeeded(Output()));
        });

        await client.GenerateAsync("p", "", "", "m", CostCallers.Submit, thread: new[] { new ConversationTurn("sent before", "answered before") }, threadMode: ThreadModes.Threaded);
        await client.GenerateAsync("p", "", "", "m", CostCallers.Submit);

        Assert.Equal("""[{"prompt":"sent before","response":"answered before"}]""", bodies[0]!["thread"]!.ToJsonString());
        Assert.Equal("Threaded", bodies[0]!["threadMode"]!.GetValue<string>());
        Assert.Equal("[]", bodies[1]!["thread"]!.ToJsonString());
        Assert.Equal("Unthreaded", bodies[1]!["threadMode"]!.GetValue<string>());
    }

    // The function has no optional parameters, so every one is sent and it reads "" and 0 as
    // absent. A null here would be a parameter the function cannot bind.
    [Fact]
    public async Task An_absent_context_is_sent_as_an_empty_string_rather_than_omitted()
    {
        JsonNode? sent = null;

        var client = ClientFor(async request =>
        {
            sent = JsonNode.Parse(await request.Content!.ReadAsStringAsync());
            return Ok(Succeeded(Output()));
        });

        await client.GenerateAsync("p", null!, null!, "m", CostCallers.Generation);

        Assert.Equal(string.Empty, sent!["promptContext"]!.GetValue<string>());
        Assert.Equal(0, sent["maxTokens"]!.GetValue<int>());
    }

    // The desktop's token is sent as a bearer header, since the function app admits nothing else.
    [Fact]
    public async Task The_token_is_sent_as_a_bearer_header()
    {
        AuthenticationHeaderValueCapture captured = new();

        var client = new GenerateClient(
            InvokeUri,
            _ => Task.FromResult("a-token"),
            new ScriptedHandler(request =>
            {
                captured.Scheme = request.Headers.Authorization?.Scheme;
                captured.Parameter = request.Headers.Authorization?.Parameter;
                return Task.FromResult(Ok(Succeeded(Output())));
            }));

        await client.GenerateAsync("p", "", "", "m", CostCallers.Generation);

        Assert.Equal("Bearer", captured.Scheme);
        Assert.Equal("a-token", captured.Parameter);
    }

    // A failed invoke throws with its errors, so a failure is never shown as an empty answer.
    [Fact]
    public async Task A_failed_invoke_envelope_throws_rather_than_returning_an_empty_answer()
    {
        string body = new JsonObject
        {
            ["status"] = "Failed",
            ["errors"] = new JsonArray("the function raised")
        }.ToJsonString();

        var ex = await Assert.ThrowsAsync<GenerateException>(
            () => ClientFor(body).GenerateAsync("p", "", "", "m", CostCallers.Generation));

        Assert.Contains("Failed", ex.Message);
        Assert.Contains("the function raised", ex.Message);
    }

    // A refused call throws naming its status, so a 403 reads as access and not as a model problem.
    [Fact]
    public async Task A_transport_failure_throws_and_names_the_status()
    {
        var client = ClientFor(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("no", Encoding.UTF8, "application/json")
        }));

        var ex = await Assert.ThrowsAsync<GenerateException>(() => client.GenerateAsync("p", "", "", "m", CostCallers.Generation));

        Assert.Contains("403", ex.Message);
    }

    // A body that is not JSON, such as a gateway page, throws rather than becoming a null answer.
    [Fact]
    public async Task A_body_that_is_not_json_throws_rather_than_producing_a_null_answer()
        => await Assert.ThrowsAsync<GenerateException>(
            () => ClientFor("<html>gateway</html>").GenerateAsync("p", "", "", "m", CostCallers.Generation));

    // An ok:true with no text is not an answer. Returning it would put an empty assistant turn in
    // front of the user with no reason attached.
    [Fact]
    public async Task A_success_carrying_no_text_is_reported_as_a_failure_rather_than_an_empty_answer()
    {
        var result = await ClientFor(Succeeded(Output(text: ""))).GenerateAsync("p", "", "", "m", CostCallers.Generation);

        Assert.False(result.Ok);
        Assert.Null(result.Response);
        Assert.Equal("empty_response", result.Failure!.Kind);
    }

    // Anthropic answers a spend limit with the same 400 invalid_request_error as a malformed request, so a distinguished kind tells out of money from wrote the request wrong.
    [Fact]
    public async Task Out_of_credit_arrives_as_a_typed_failure_rather_than_an_exception()
    {
        string body = Succeeded(Failure(
            kind: "out_of_credit",
            status: 400,
            type: "invalid_request_error",
            message: "Your credit balance is too low to access the Anthropic API."));

        var result = await ClientFor(body).GenerateAsync("p", "", "", "m", CostCallers.Generation);

        Assert.False(result.Ok);
        Assert.Null(result.Response);
        Assert.True(result.Failure!.IsOutOfCredit);
        Assert.Equal(400, result.Failure.Status);
        Assert.Equal("invalid_request_error", result.Failure.ErrorType);
        Assert.False(result.Failure.Retryable);
        Assert.Contains("credit balance", result.Failure.Message);
    }

    // A bad request is not read as running out of credit, so the person is not told to pay when the call was wrong.
    [Fact]
    public async Task An_ordinary_bad_request_is_not_mistaken_for_running_out_of_money()
    {
        var result = await ClientFor(Succeeded(Failure("invalid_request", 400, "invalid_request_error", "max_tokens: field required")))
            .GenerateAsync("p", "", "", "m", CostCallers.Generation);

        Assert.False(result.Failure!.IsOutOfCredit);
        Assert.Equal("invalid_request", result.Failure.Kind);
    }

    // A failure with no detail still has a kind, so the turn reports a failure rather than nothing.
    [Fact]
    public async Task A_failure_with_no_detail_still_produces_a_typed_failure()
    {
        string body = Succeeded(new JsonObject { ["ok"] = false });

        var result = await ClientFor(body).GenerateAsync("p", "", "", "m", CostCallers.Generation);

        Assert.False(result.Ok);
        Assert.Equal("unknown", result.Failure!.Kind);
    }

    // NOTHING RETRIES, whatever the failure says about itself. A retry loop against a 4xx is how a
    // spend limit turns into a rate-limit ban.
    [Theory]
    [InlineData("out_of_credit")] // a failure that is never worth retrying
    [InlineData("rate_limited")] // a failure that sounds retryable
    public async Task A_refusal_is_never_retried(string kind)
    {
        int sends = 0;

        var client = ClientFor(_ =>
        {
            sends++;
            return Task.FromResult(Ok(Succeeded(Failure(kind, 429, "rate_limit_error", "slow down"))));
        });

        await client.GenerateAsync("p", "", "", "m", CostCallers.Generation);

        Assert.Equal(1, sends);
    }

    // A failed call is sent once, never retried, so a model call is never paid for twice.
    [Fact]
    public async Task A_transport_failure_is_never_retried_either()
    {
        int sends = 0;

        var client = ClientFor(_ =>
        {
            sends++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });
        });

        await Assert.ThrowsAsync<GenerateException>(() => client.GenerateAsync("p", "", "", "m", CostCallers.Generation));

        Assert.Equal(1, sends);
    }

    // A successful call is charged to the turn's ledger, so the turn's total includes it.
    [Fact]
    public async Task A_successful_call_is_charged_to_the_ledger()
    {
        var ledger = new TokenLedger();

        await ClientFor(Succeeded(Output())).GenerateAsync("p", "", "", "m", CostCallers.Generation, ledger: ledger);

        Assert.Equal(9_000, ledger.Total.InputTokens);
        Assert.Equal(120, ledger.Total.OutputTokens);
    }

    // A 429 or an overloaded_error can arrive after tokens were generated, and a ledger skipping failures would understate spend.
    [Fact]
    public async Task A_failed_call_is_still_charged_for_whatever_it_reported()
    {
        var ledger = new TokenLedger();

        string body = Succeeded(Failure("rate_limited", 429, "rate_limit_error", "slow down", usage: Usage(input: 500, output: 0)));

        await ClientFor(body).GenerateAsync("p", "", "", "m", CostCallers.Generation, ledger: ledger);

        Assert.Equal(500, ledger.Total.InputTokens);
    }

    // A result's cost entry keeps the model and the cache split, so Cost prices cached input at its own rate.
    [Fact]
    public void A_result_becomes_a_cost_entry_that_keeps_the_cache_split()
    {
        var result = new GenerateResult(
            "text",
            new TokenUsage(9_000, 120, 0, CacheReadInputTokens: 2_000, CacheWriteInputTokens: 6_000),
            "claude-sonnet-5-20250930",
            CostCallers.Generation,
            "end_turn",
            null,
            null,
            0,
            0,
            TimeSpan.Zero);

        var entry = result.ToLedgerEntry(DateTimeOffset.UnixEpoch, CostChannels.RetiredUserDataFunction);

        Assert.Equal("claude-sonnet-5-20250930", entry.Model);
        Assert.Equal(9_000, entry.InputTokens);
        Assert.Equal(6_000, entry.CacheWriteTokens);
        Assert.Equal(2_000, entry.CacheReadTokens);
        Assert.Equal(1_000, entry.UncachedInputTokens);
        Assert.True(entry.Measured);
    }

    // A reply that carried no usage block is UNMEASURED, not free. The distinction survives into
    // the ledger row, where it turns a total into an honest floor.
    [Fact]
    public async Task A_call_that_reported_no_usage_produces_an_unmeasured_ledger_row()
    {
        var result = await ClientFor(Succeeded(Output(withUsage: false))).GenerateAsync("p", "", "", "m", CostCallers.Generation);

        var entry = result.ToLedgerEntry(DateTimeOffset.UnixEpoch, CostChannels.RetiredUserDataFunction);

        Assert.False(entry.Measured);
        Assert.Equal(0, entry.TotalTokens);
    }

    // ---- where the function app answers, and the audience every caller asks for -------------------

    // Every client composes its route the same way: an fn function by its own name, the others by their item segment.
    [Theory]
    [InlineData("generate", "https://evefunctionapp.azurewebsites.net/api/functions/fnGenerate/invoke")] // the model call, by its fn name
    [InlineData("enrich", "https://evefunctionapp.azurewebsites.net/api/functions/enrich_prompt/invoke")] // recall before every arm, by its MCP name
    [InlineData("transcribe", "https://evefunctionapp.azurewebsites.net/api/functions/send_event/invoke")] // the record half of Deliver, by its MCP name
    public void EachClientComposesItsOwnItemOnTheFunctionApp(string client, string expected)
    {
        const string host = "evefunctionapp.azurewebsites.net";

        string composed = client switch
        {
            "generate" => GenerateClient.BuildFunctionAppInvokeUri(host),
            "enrich" => EnrichClient.BuildFunctionAppInvokeUri(host),
            _ => TranscribeClient.BuildFunctionAppInvokeUri(host)
        };

        Assert.Equal(expected, composed);
    }

    // The host may arrive bare, as ARM reports it, or as a person pastes it; the route is the same either way.
    [Theory]
    [InlineData("evefunctionapp.azurewebsites.net")] // as defaultHostName reports it
    [InlineData("https://evefunctionapp.azurewebsites.net/")] // pasted with the scheme and a trailing slash
    [InlineData("  http://evefunctionapp.azurewebsites.net  ")] // the wrong scheme and stray spaces, still upgraded to https
    public void AHostInAnyFormComposesTheSameRoute(string host)
        => Assert.Equal(InvokeUri, FunctionAppRoutes.FunctionUri(host, GenerateClient.FunctionName));

    // A recorded host wins over the composed one, the name alone composes App Service's default host, and neither is no host at all.
    [Theory]
    [InlineData("evefunctionapp-a1b2.westus3-01.azurewebsites.net", "evefunctionapp", "evefunctionapp-a1b2.westus3-01.azurewebsites.net")] // the site reported its own host
    [InlineData(null, "EveFunctionApp", "evefunctionapp.azurewebsites.net")] // only the name was recorded, composed in lower case
    [InlineData("   ", "evefunctionapp", "evefunctionapp.azurewebsites.net")] // a blank recorded host is no host
    [InlineData(null, null, null)] // nothing recorded, so nothing to call
    public void TheRecordedHostWinsAndTheNameIsTheFallback(string? recordedHost, string? functionAppName, string? expected)
        => Assert.Equal(expected, FunctionAppRoutes.ResolveHost(recordedHost, functionAppName));

    // A route with no host would be a well-formed string that addresses nothing, so it is refused when composed.
    [Fact]
    public void ARouteWithoutAHostIsRefused()
        => Assert.Throws<ArgumentException>(() => GenerateClient.BuildFunctionAppInvokeUri("  "));

    // The audience is the registration's application ID URI, which Easy Auth accepts; a blank client id is refused rather than sent as api:///.default.
    // A managed identity asks for .default, which carries its app roles; a person asks for the delegated scope.
    [Fact]
    public void TheTokenIsAskedForTheApplicationIdUri()
    {
        Assert.Equal("api://11110001-0000-4000-8000-000000000001/.default", FunctionAppRoutes.Scope(" 11110001-0000-4000-8000-000000000001 "));
        Assert.Equal("api://11110001-0000-4000-8000-000000000001/user_impersonation", FunctionAppRoutes.UserScope("11110001-0000-4000-8000-000000000001"));
        Assert.Throws<ArgumentException>(() => FunctionAppRoutes.Scope(""));
        Assert.Throws<ArgumentException>(() => FunctionAppRoutes.UserScope(" "));
    }

    // A platform refusal arrives with no body, so the challenge header is what says why; a body, when there is one, is the function's own words.
    [Theory]
    [InlineData("", "Bearer error=\"invalid_token\"", "WWW-Authenticate: Bearer error=\"invalid_token\"")] // Easy Auth refused the token and said so in the header
    [InlineData("", null, "")] // a refusal that says nothing anywhere stays empty, not invented
    [InlineData("{\"status\":\"Failed\"}", "Bearer", "{\"status\":\"Failed\"}")] // the function's own envelope wins over the header
    public void AFailedCallSaysWhyEvenWithNoBody(string body, string? challenge, string expected)
    {
        using var response = new HttpResponseMessage(HttpStatusCode.Forbidden);

        if (challenge is not null)
            response.Headers.TryAddWithoutValidation("WWW-Authenticate", challenge);

        Assert.Equal(expected, FunctionAppRoutes.FailureText(response, body));
    }

    // A refused knock names the claims it was judged on, and never echoes the token.
    [Theory]
    [InlineData("{\"aud\":\"11110001\",\"ver\":\"2.0\",\"roles\":[\"Functions.Invoke\"]}", "roles=Functions.Invoke")] // a token holding the invoke role
    [InlineData("{\"aud\":\"11110001\",\"ver\":\"2.0\"}", "roles=none")] // a token issued before the role was assigned
    public void ARefusedTokenIsSummarizedByItsClaims(string payload, string expectedRoles)
    {
        string encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string token = $"header.{encoded}.signature";

        string summary = FunctionAppRoutes.TokenSummary(token);

        Assert.Contains("aud=11110001", summary);
        Assert.Contains(expectedRoles, summary);
        Assert.DoesNotContain(encoded, summary);
        Assert.Equal("token: not a JWT", FunctionAppRoutes.TokenSummary("opaque"));
    }

    // Prepare is its own item on the same function app as fnGenerate, so a channel that knows fnGenerate needs no new setting.
    [Fact]
    public void PrepareIsReachedBesideProcess()
        => Assert.Equal(
            "https://evefunctionapp.azurewebsites.net/api/prepare/functions/prepare_conversation/invoke",
            PrepareClient.InvokeUriBeside(InvokeUri));

    // The function has no default model, so neither does the client. A silent default is a bill
    // charged at a price nobody chose.
    [Fact]
    public async Task A_missing_model_is_refused_before_anything_is_sent()
    {
        var client = ClientFor(_ => throw new InvalidOperationException("nothing should be sent"));

        await Assert.ThrowsAsync<ArgumentException>(() => client.GenerateAsync("p", "", "", "  ", CostCallers.Generation));
    }
    // ------------------------------------------------------------------

    private static JsonObject Usage(int input = 9_000, int write = 6_000, int read = 2_000, int output = 120)
        => new()
        {
            ["inputTokens"] = input,
            ["cacheWriteInputTokens"] = write,
            ["cacheReadInputTokens"] = read,
            ["outputTokens"] = output,
            ["measured"] = true
        };

    private static JsonObject Output(
        string text = "an answer",
        string model = "claude-sonnet-5",
        JsonObject? usage = null,
        bool withUsage = true)
    {
        var output = new JsonObject
        {
            ["ok"] = true,
            ["response"] = text,
            ["model"] = model,
            ["stopReason"] = "end_turn",
            ["_meta"] = new JsonObject { ["wallClockMs"] = 1234, ["sentBytesLength"] = 42 }
        };

        // No usage block at all is its own flag, because a null usage argument already means the standard block.
        output["usage"] = withUsage ? usage ?? Usage() : null;

        return output;
    }

    private static JsonObject Failure(string kind, int status, string type, string message, JsonObject? usage = null)
        => new()
        {
            ["ok"] = false,
            ["failure"] = new JsonObject
            {
                ["kind"] = kind,
                ["status"] = status,
                ["type"] = type,
                ["message"] = message,
                ["retryable"] = false
            },
            ["response"] = null,
            ["usage"] = usage,
            ["_meta"] = new JsonObject { ["wallClockMs"] = 12 }
        };

    private static string Succeeded(JsonObject output)
        => new JsonObject { ["status"] = "Succeeded", ["output"] = output }.ToJsonString();

    private static HttpResponseMessage Ok(string body)
        => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static GenerateClient ClientFor(string body)
        => ClientFor(_ => Task.FromResult(Ok(body)));

    private static GenerateClient ClientFor(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond)
        => new(InvokeUri, _ => Task.FromResult("token"), new ScriptedHandler(respond));

    private sealed class AuthenticationHeaderValueCapture
    {
        public string? Scheme { get; set; }
        public string? Parameter { get; set; }
    }
}
