using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// The clients' HTTP calls answered inside this function app by the same entry points the routes call, with the same envelope.
// run_turn drives the desktop's EnrichClient, GenerateClient and TranscribeClient through this, so their parsing is the one the channels use.
public sealed class InvokeInProcess : HttpMessageHandler
{
    // A host that resolves nowhere, so a request this handler does not answer can never leave the process.
    public const string Host = "in-process.invalid";

    private readonly IReadOnlyDictionary<string, Func<JsonObject, CancellationToken, Task<JsonObject>>> _routes;

    // Keyed by "item/function", the two segments of /api/{item}/functions/{function}/invoke, or by the function's own name for an fn function at
    // /api/functions/{function}/invoke.
    public InvokeInProcess(IReadOnlyDictionary<string, Func<JsonObject, CancellationToken, Task<JsonObject>>> routes)
    {
        _routes = routes ?? throw new ArgumentNullException(nameof(routes));
    }

    public static string Key(string item, string function) => $"{item}/{function}";

    public static string Key(string function) => function;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string[] segments = request.RequestUri?.AbsolutePath.Trim('/').Split('/') ?? [];

        // api, item, functions, function, invoke; or api, functions, function, invoke
        string? key = segments switch
        {
            ["api", var item, "functions", var function, "invoke"] => Key(item, function),
            ["api", "functions", var function, "invoke"] => Key(function),
            _ => null,
        };
        if (key is null || !_routes.TryGetValue(key, out var work))
            return Respond(HttpStatusCode.NotFound, InvokeEnvelope.Refused($"No in-process route answers {request.RequestUri}."));

        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var output = await work(AnswerInvoke.ReadBody(body), cancellationToken).ConfigureAwait(false);
            return Respond(HttpStatusCode.OK, InvokeEnvelope.Succeeded(output));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Respond(HttpStatusCode.InternalServerError, InvokeEnvelope.Failed(exception));
        }
    }

    private static HttpResponseMessage Respond(HttpStatusCode status, JsonObject envelope)
        => new(status) { Content = new StringContent(envelope.ToJsonString(), Encoding.UTF8, "application/json") };
}
