using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using maas.Data;

namespace maas.Functions;

// Hearth's requests and answers as blobs in a container of their own in the app's storage account, reached as its identity;
// requests/<id> waits for Hearth, answers/<id> for the asker, and hearth/<name> is what is kept about Hearth itself.
public sealed class HearthWorkStorage : IHearthWorkStore
{
    private const string RequestFolder = "requests/";
    private const string AnswerFolder = "answers/";
    private const string RecordFolder = "hearth/";

    private readonly BlobContainerClient _container;

    public HearthWorkStorage(string accountName, string containerName, TokenCredential credential)
        => _container = new BlobServiceClient(new Uri($"https://{accountName}.blob.core.windows.net"), credential).GetBlobContainerClient(containerName);

    public async Task WriteRequestAsync(string id, string request, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await _container.GetBlobClient(RequestFolder + id).UploadAsync(BinaryData.FromString(request), overwrite: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(string Id, string Request, DateTimeOffset Written)>> ListRequestsAsync(CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var found = new List<(string Id, DateTimeOffset Written)>();
        await foreach (BlobItem item in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, RequestFolder, cancellationToken).ConfigureAwait(false))
            found.Add((item.Name[RequestFolder.Length..], item.Properties.CreatedOn ?? item.Properties.LastModified ?? DateTimeOffset.MinValue));
        found.Sort((a, b) => a.Written.CompareTo(b.Written));

        var requests = new List<(string Id, string Request, DateTimeOffset Written)>();
        foreach (var (id, written) in found)
        {
            try
            {
                var content = await _container.GetBlobClient(RequestFolder + id).DownloadContentAsync(cancellationToken).ConfigureAwait(false);
                requests.Add((id, content.Value.Content.ToString(), written));
            }
            catch (RequestFailedException exception) when (exception.Status == 404)
            {
                // Answered or given up on between the list and the read.
            }
        }
        return requests;
    }

    public Task DeleteRequestAsync(string id, CancellationToken cancellationToken)
        => _container.GetBlobClient(RequestFolder + id).DeleteIfExistsAsync(cancellationToken: cancellationToken);

    public async Task WriteAnswerAsync(string id, string answer, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await _container.GetBlobClient(AnswerFolder + id).UploadAsync(BinaryData.FromString(answer), overwrite: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> TakeAnswerAsync(string id, CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(AnswerFolder + id);
        try
        {
            var content = await blob.DownloadContentAsync(cancellationToken).ConfigureAwait(false);
            await blob.DeleteIfExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            return content.Value.Content.ToString();
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    }

    // Only a missing record reads as none: any other failure is thrown, so a stop that cannot be read is never taken for no stop.
    public async Task<string?> ReadRecordAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            var content = await _container.GetBlobClient(RecordFolder + name).DownloadContentAsync(cancellationToken).ConfigureAwait(false);
            return content.Value.Content.ToString();
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    }

    public async Task WriteRecordAsync(string name, string record, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await _container.GetBlobClient(RecordFolder + name).UploadAsync(BinaryData.FromString(record), overwrite: true, cancellationToken).ConfigureAwait(false);
    }

    public Task DeleteRecordAsync(string name, CancellationToken cancellationToken)
        => _container.GetBlobClient(RecordFolder + name).DeleteIfExistsAsync(cancellationToken: cancellationToken);
}
