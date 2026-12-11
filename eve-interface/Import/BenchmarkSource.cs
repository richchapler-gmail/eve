using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

using maas.Deploy;

namespace maas.Import;

// What Hugging Face serves for one LongMemEval file: the commit it names and the size of the file behind its redirect.
public sealed record LongMemEvalServed(string? Revision, long? Bytes);

// What a benchmark set's source serves now, read for the Benchmarks page; the downloading itself is download_benchmark's, in Azure.
public static class BenchmarkSource
{
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(30);

    // Read without following the redirect to the file store, where the commit and the stored size are named.
    public static async Task<LongMemEvalServed> ReadServedAsync(LongMemEvalFlavor flavor, CancellationToken cancellationToken)
    {
        // BEAM is read at a fixed commit, which is its revision; it has no one file to ask the size of.
        if (flavor.Benchmark == BEAMConversion.Benchmark)
            return new LongMemEvalServed(BEAMConversion.Commit, null);

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = HeaderTimeout };
        string url = LongMemEvalPublication.FileUrl(flavor);
        using var request = new HttpRequestMessage(HttpMethod.Head, url);
        using var response = await client.SendAsync(request, cancellationToken);
        ThrowUnlessServed(response, url);

        string? revision = Header(response, "X-Repo-Commit") ?? response.Headers.ETag?.Tag?.Trim('"');
        long? bytes = long.TryParse(Header(response, "X-Linked-Size"), out long linked) ? linked
            : response.IsSuccessStatusCode ? response.Content.Headers.ContentLength
            : null;
        return new LongMemEvalServed(revision, bytes);
    }

    private static void ThrowUnlessServed(HttpResponseMessage response, string url)
    {
        if (response.IsSuccessStatusCode || (int)response.StatusCode is >= 300 and < 400)
            return;

        throw new InvalidOperationException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                $"Hugging Face refused {url} ({(int)response.StatusCode}). The dataset may require its terms to be accepted at {LongMemEvalPublication.SourcePage} while signed in; MaaS sends no Hugging Face token.",
            HttpStatusCode.NotFound => $"Hugging Face has no file at {url} (404); the release may have renamed it.",
            _ => $"Hugging Face answered {(int)response.StatusCode} for {url}."
        });
    }

    private static string? Header(HttpResponseMessage response, string name)
        => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;
}
