using System;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace maas.Functions;

// A blob a reading, in a private container of their own in the app's storage account, reached as its identity.
public sealed class ReadingStorage : IReadingStore
{
    public const string ContainerName = "manager-readings";

    private readonly BlobContainerClient _container;

    public ReadingStorage(string accountName, string containerName, TokenCredential credential)
        => _container = new BlobServiceClient(new Uri($"https://{accountName}.blob.core.windows.net"), credential).GetBlobContainerClient(containerName);

    public async Task<(string Text, string Version)?> ReadAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            var kept = (await _container.GetBlobClient(id).DownloadContentAsync(cancellationToken).ConfigureAwait(false)).Value;
            return (kept.Content.ToString(), kept.Details.ETag.ToString());
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    }

    public async Task<string?> WriteAsync(string id, string text, string? version, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var unchanged = version is null ? new BlobRequestConditions { IfNoneMatch = ETag.All } : new BlobRequestConditions { IfMatch = new ETag(version) };
        try
        {
            return (await _container.GetBlobClient(id).UploadAsync(BinaryData.FromString(text), new BlobUploadOptions { Conditions = unchanged }, cancellationToken).ConfigureAwait(false)).Value.ETag.ToString();
        }
        catch (RequestFailedException exception) when (exception.Status is 409 or 412)
        {
            return null;
        }
    }
}
