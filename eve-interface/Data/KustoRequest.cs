using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;

namespace maas.Data;

// How every store sends a query or a command to Data Explorer: a token for the cluster, HTTP/1.1 exactly, and the runtime retry policy,
// in one place so the stores cannot drift on any of the three.
public static class KustoRequest
{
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
