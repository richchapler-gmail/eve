using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Azure;

namespace maas.Data;

// How every store sends a query or a command to Data Explorer: a token for the cluster, HTTP/1.1 exactly, and the runtime retry policy,
// in one place so the stores cannot drift on any of the three.
public static class KustoRequest
{
    private static readonly HttpClient SharedClient = new();

    // A store's v2 read on the desktop: one client for every store, the cached credential, the runtime retry policy.
    // The function app passes its own KustoQuery instead, so its process keeps one client: eve-documentation/DECISIONS.md#decision-the-function-app-reads-data-explorer-through-one-client
    public static KustoQuery Query(string queryUri, string database, TokenCredential credential)
    {
        var endpoint = new Uri(queryUri.TrimEnd('/') + "/v2/rest/query");
        var cached = CachingTokenCredential.Wrap(credential);

        return async (csl, cancellationToken) =>
        {
            string requestJson = JsonSerializer.Serialize(new { db = database, csl });
            using var response = await SendAsync(SharedClient, cached, endpoint, requestJson, cancellationToken).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new KustoAnswer((int)response.StatusCode, response.ReasonPhrase, text);
        };
    }

    public static async Task<HttpResponseMessage> SendAsync(HttpClient client, TokenCredential credential, Uri endpoint, string requestJson, CancellationToken cancellationToken)
    {
        var token = await credential.GetTokenAsync(
            new TokenRequestContext([DataExplorerScopes.Kusto]),
            cancellationToken);

        return await KustoRetry.SendAsync(
            innerToken => client.SendAsync(Create(endpoint, requestJson, token.Token), innerToken),
            KustoRetryPolicy.Runtime,
            cancellationToken: cancellationToken);
    }

    private static HttpRequestMessage Create(Uri endpoint, string requestJson, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(requestJson, Encoding.UTF8, "application/json"),
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }
}

// A v2 read sent and its answer read whole; a refusal comes back rather than thrown, because each store reports it in its own words.
public delegate Task<KustoAnswer> KustoQuery(string csl, CancellationToken cancellationToken);

public sealed record KustoAnswer(int Status, string? Reason, string Text)
{
    public bool IsSuccess => Status is >= 200 and < 300;
}
