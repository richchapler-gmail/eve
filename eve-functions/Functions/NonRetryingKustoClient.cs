using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;

namespace maas.Functions;

// Azure Data Explorer's REST routes as the function app's managed identity, sending each request exactly once.
// KustoStore retries, and a retried .set-or-append can write a Costs or HeuristicScores row twice: decision-fngenerate-is-the-one-model-door-and-never-retries.
public sealed class NonRetryingKustoClient
{
    public const string QueryV2Path = "/v2/rest/query";
    public const string QueryV1Path = "/v1/rest/query";
    public const string CommandPath = "/v1/rest/mgmt";

    private readonly HttpClient _http;
    private readonly TokenCredential _credential;
    private readonly string? _queryUri;
    private readonly string? _database;

    public NonRetryingKustoClient(HttpClient http, TokenCredential credential, string? queryUri, string? database)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _credential = credential ?? throw new ArgumentNullException(nameof(credential));
        _queryUri = queryUri?.TrimEnd('/');
        _database = database;
    }

    // Asked for the cluster's state, and to start it if it is Stopped, when its host does not resolve or a call goes unanswered. Here, since Enrich and
    // others answer over a failed read rather than fail, so no later place sees every call that met the stop.
    public Func<Task<string?>>? AskClusterState { get; init; }

    // Longer than a healthy call takes, so Azure is asked only about a slow one, and again this often while it waits.
    public static readonly TimeSpan UnansweredFor = TimeSpan.FromSeconds(10);

    // How long a call waits before it asks; a test's is shorter.
    public TimeSpan AskAfter { get; init; } = UnansweredFor;

    public string? QueryUri => _queryUri;

    public string? Database => _database;

    // The managed identity's Data Explorer token; the "sign in to Azure Data Explorer" prepare step is this call.
    public async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        var token = await _credential.GetTokenAsync(new TokenRequestContext([DataExplorerScopes.Kusto]), cancellationToken)
            .ConfigureAwait(false);
        return token.Token;
    }

    public Task<KustoReply> QueryV2Async(string csl, TimeSpan timeout, CancellationToken cancellationToken)
        => PostAsync(QueryV2Path, csl, timeout, cancellationToken);

    public Task<KustoReply> QueryV1Async(string csl, TimeSpan timeout, CancellationToken cancellationToken)
        => PostAsync(QueryV1Path, csl, timeout, cancellationToken);

    public Task<KustoReply> CommandAsync(string csl, TimeSpan timeout, CancellationToken cancellationToken)
        => PostAsync(CommandPath, csl, timeout, cancellationToken);

    // A non-2xx is returned rather than thrown, because every caller reports it in its own words. serverLimit is when the cluster itself gives the request up,
    // since one the caller only stops waiting for goes on running there.
    public async Task<KustoReply> PostAsync(string path, string csl, TimeSpan timeout, CancellationToken cancellationToken, TimeSpan? serverLimit = null)
    {
        string queryUri = FunctionSettings.Required(_queryUri, FunctionSettings.KustoQueryUriSetting);
        string database = FunctionSettings.Required(_database, FunctionSettings.KustoDatabaseSetting);
        string token = await GetTokenAsync(cancellationToken).ConfigureAwait(false);

        var body = new JsonObject { ["db"] = database, ["csl"] = csl };
        // https://learn.microsoft.com/kusto/api/rest/request, a command's own request properties.
        if (serverLimit is { } limit)
            body["properties"] = new JsonObject { ["Options"] = new JsonObject { ["servertimeout"] = $"{limit.TotalSeconds:0}s" } };

        using var request = new HttpRequestMessage(HttpMethod.Post, queryUri + path)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        using var answered = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        string? stop = null;
        var watch = WatchForStopAsync(state =>
        {
            stop = state;
            deadline.Cancel();
        }, answered.Token);

        try
        {
            using var response = await _http.SendAsync(request, deadline.Token).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
            int status = (int)response.StatusCode;

            if (status >= 200 && status < 300)
                return new KustoReply(status, JsonNode.Parse(text), text);

            return new KustoReply(status, ParseErrorBody(text), text);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (stop is not null)
                throw new maas.Diagnostics.DataExplorerStoppedException(new Uri(queryUri).Host.Split('.')[0], stop);
            throw new TimeoutException($"Azure Data Explorer did not answer within {timeout.TotalSeconds:0} s.");
        }
        catch (HttpRequestException failure) when (maas.Diagnostics.DataExplorerStoppedFailure.Matches(failure))
        {
            _ = AskClusterState?.Invoke();
            throw;
        }
        finally
        {
            answered.Cancel();
            await watch.ConfigureAwait(false);
        }
    }

    // A cluster going down or coming up takes a call and never answers it, so while one waits Azure is asked, and a stop ends the wait.
    private async Task WatchForStopAsync(Action<string> stopped, CancellationToken cancellationToken)
    {
        if (AskClusterState is null)
            return;
        try
        {
            while (true)
            {
                await Task.Delay(AskAfter, cancellationToken).ConfigureAwait(false);
                if (await AskClusterState().WaitAsync(cancellationToken).ConfigureAwait(false) is not { } state || !maas.Diagnostics.DataExplorerStoppedFailure.IsStopState(state))
                    continue;
                stopped(state);
                return;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // A non-JSON error body, usually a gateway page, is kept truncated because it is the only evidence of what answered.
    private static JsonNode ParseErrorBody(string text)
    {
        try
        {
            return JsonNode.Parse(text) ?? new JsonObject { ["error"] = new JsonObject { ["message"] = JsonKinds.Truncate(text, 600) } };
        }
        catch (JsonException)
        {
            return new JsonObject { ["error"] = new JsonObject { ["message"] = JsonKinds.Truncate(text, 600) } };
        }
    }

    // The identity claims of a token, read from its unprotected middle segment; the diagnoses report these and never the token.
    public static JsonObject ReadTokenClaims(string token)
    {
        string payload = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        payload += new string('=', (4 - payload.Length % 4) % 4);

        var claims = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload))) as JsonObject ?? new JsonObject();

        var picked = new JsonObject();
        foreach (string name in new[] { "aud", "appid", "azp", "oid", "tid", "idtyp", "iss", "sub" })
            picked[name] = JsonKinds.Copy(claims[name]);
        return picked;
    }
}

public sealed record KustoReply(int Status, JsonNode? Body, string Text)
{
    public bool IsSuccess => Status >= 200 && Status < 300;

    // Why a reply that answered 200 did not finish, in the cluster's words, or null when it did or was refused outright.
    // platform-a-query-that-runs-out-of-memory-answers-with-no-rows
    public string? Unfinished => IsSuccess ? KustoTable.Unfinished(Text) : null;

    // This reply when the cluster finished it; one it gave up on throws with its words, so a failed read never looks like nothing found.
    public KustoReply Finished()
    {
        if (IsSuccess)
            KustoTable.Finished(Text);
        return this;
    }
}
