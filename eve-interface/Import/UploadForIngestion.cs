using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

using maas.Deploy;

namespace maas.Import;

// A file on this machine put into the cluster's own temporary storage, so the cluster can bulk-ingest it with no storage account of ours.
// The cluster lends a signed container and empties it itself; the returned address carries that signature and must never be logged.
public static class UploadForIngestion
{
    private const int BlockBytes = 8 << 20;
    private const int TriesPerBlock = 3;
    private const string StorageVersion = "2021-08-06";
    private static readonly TimeSpan ProgressEvery = TimeSpan.FromSeconds(30);

    public static async Task<string> UploadAsync(DataExplorerClient ingestion, string path, string blobName, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var roots = BulkIngestCommands.TempStorageRoots(KustoTable.Read(await ingestion.ShowAsync(BulkIngestCommands.IngestionResourcesCommand, cancellationToken)));
        if (roots.Count == 0)
            throw new InvalidOperationException("Azure Data Explorer lent no temporary storage, so the file has nowhere to go.");

        string blob = BulkIngestCommands.BlobAddress(roots[Random.Shared.Next(roots.Count)], blobName);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };

        long total = new FileInfo(path).Length;
        long sent = 0;
        var ids = new List<string>();
        var clock = Stopwatch.StartNew();
        var lastReported = TimeSpan.Zero;
        byte[] buffer = new byte[BlockBytes];

        await using (var file = File.OpenRead(path))
        {
            int read;
            while ((read = await ReadBlockAsync(file, buffer, cancellationToken)) > 0)
            {
                string id = BulkIngestCommands.BlockId(ids.Count);
                await PutAsync(http, $"{blob}&comp=block&blockid={Uri.EscapeDataString(id)}", () => new ByteArrayContent(buffer, 0, read), cancellationToken);
                ids.Add(id);
                sent += read;

                if (clock.Elapsed - lastReported >= ProgressEvery)
                {
                    lastReported = clock.Elapsed;
                    log.Detail($"Uploading {Path.GetFileName(path)}: {sent:N0} of {total:N0} bytes ({100.0 * sent / total:0}%) after {clock.Elapsed.TotalMinutes:0.0} min");
                }
            }
        }

        await PutAsync(http, $"{blob}&comp=blocklist", () => new StringContent(BulkIngestCommands.BlockListBody(ids), Encoding.UTF8, "application/xml"), cancellationToken);
        log.Detail($"Uploaded {Path.GetFileName(path)}: {total:N0} bytes in {LogDetail.Plural(ids.Count, "block")}, {clock.Elapsed.TotalMinutes:0.0} min");
        return blob;
    }

    private static async Task<int> ReadBlockAsync(Stream file, byte[] buffer, CancellationToken cancellationToken)
    {
        int filled = 0;
        while (filled < buffer.Length)
        {
            int read = await file.ReadAsync(buffer.AsMemory(filled), cancellationToken);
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
                using var response = await http.SendAsync(request, cancellationToken);
                if (response.IsSuccessStatusCode)
                    return;
                if (attempt >= TriesPerBlock || (int)response.StatusCode is >= 400 and < 500 and not 408 and not 429)
                    throw new InvalidOperationException($"The upload to Azure Data Explorer's temporary storage was refused: {(int)response.StatusCode} {response.ReasonPhrase}.");
            }
            catch (HttpRequestException ex) when (attempt < TriesPerBlock)
            {
                _ = ex;
            }

            await Task.Delay(TimeSpan.FromSeconds(2 * attempt), cancellationToken);
        }
    }
}
