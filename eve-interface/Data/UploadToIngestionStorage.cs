using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// A file put into the cluster's own temporary storage, so the cluster can bulk-ingest it with no storage account of ours; the desktop's Import
// and the function app's stage_lexicon both send through it. The returned address carries the cluster's signature and must never be logged.
public static class UploadToIngestionStorage
{
    private const int BlockBytes = 8 << 20;
    private const int TriesPerBlock = 3;
    private const string StorageVersion = "2021-08-06";
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromSeconds(30);

    // ingestionResources is the answer to BulkIngestCommands.IngestionResourcesCommand, sent to the cluster's ingestion endpoint.
    public static async Task<string> UploadAsync(string ingestionResources, Stream source, long? total, string name, string blobName, Action<string> detail, CancellationToken cancellationToken)
    {
        var roots = BulkIngestCommands.TempStorageRoots(KustoTable.Read(ingestionResources));
        if (roots.Count == 0)
            throw new InvalidOperationException("Azure Data Explorer lent no temporary storage, so the file has nowhere to go.");

        string blob = BulkIngestCommands.BlobAddress(roots[Random.Shared.Next(roots.Count)], blobName);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };

        long sent = 0;
        var ids = new List<string>();
        var clock = Stopwatch.StartNew();
        var lastReported = TimeSpan.Zero;
        byte[] buffer = new byte[BlockBytes];

        int read;
        while ((read = await ReadBlockAsync(source, buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            string id = BulkIngestCommands.BlockId(ids.Count);
            await PutAsync(http, $"{blob}&comp=block&blockid={Uri.EscapeDataString(id)}", () => new ByteArrayContent(buffer, 0, read), cancellationToken).ConfigureAwait(false);
            ids.Add(id);
            sent += read;

            if (clock.Elapsed - lastReported >= ProgressEvery)
            {
                lastReported = clock.Elapsed;
                detail(total is > 0
                    ? $"Uploading {name}: {sent:N0} of {total:N0} bytes ({100.0 * sent / total.Value:0}%) after {clock.Elapsed.TotalMinutes:0.0} min"
                    : $"Uploading {name}: {sent:N0} bytes after {clock.Elapsed.TotalMinutes:0.0} min");
            }
        }

        await PutAsync(http, $"{blob}&comp=blocklist", () => new StringContent(BulkIngestCommands.BlockListBody(ids), Encoding.UTF8, "application/xml"), cancellationToken).ConfigureAwait(false);
        detail($"Uploaded {name}: {sent:N0} bytes in {ids.Count:N0} blocks, {clock.Elapsed.TotalMinutes:0.0} min");
        return blob;
    }

    private static async Task<int> ReadBlockAsync(Stream source, byte[] buffer, CancellationToken cancellationToken)
    {
        int filled = 0;
        while (filled < buffer.Length)
        {
            int read = await source.ReadAsync(buffer.AsMemory(filled), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;
            filled += read;
        }
        return filled;
    }

    // A block that fails in passing is sent again; the content is built afresh each time because a sent content cannot be reused.
    private static async Task PutAsync(HttpClient http, string address, Func<HttpContent> content, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, address) { Content = content() };
            request.Headers.Add("x-ms-version", StorageVersion);
            try
            {
                using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                    return;
                if (attempt >= TriesPerBlock || (int)response.StatusCode is >= 400 and < 500 and not 408 and not 429)
                    throw new InvalidOperationException($"The upload to Azure Data Explorer's temporary storage was refused: {(int)response.StatusCode} {response.ReasonPhrase}.");
            }
            catch (HttpRequestException) when (attempt < TriesPerBlock)
            {
            }

            await Task.Delay(TimeSpan.FromSeconds(2 * attempt), cancellationToken).ConfigureAwait(false);
        }
    }
}
