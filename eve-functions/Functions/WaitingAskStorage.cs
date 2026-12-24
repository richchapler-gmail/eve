using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using maas.Data;

namespace maas.Functions;

// What waits for a person's press, a blob an ask in a private container of its own in the app's storage account, reached as its identity.
public sealed class WaitingAskStorage : IWaitingAskStore
{
    private readonly BlobContainerClient _container;

    public WaitingAskStorage(string accountName, string containerName, TokenCredential credential)
        => _container = new BlobServiceClient(new Uri($"https://{accountName}.blob.core.windows.net"), credential).GetBlobContainerClient(containerName);

    public async Task WriteAsync(string id, string ask, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await _container.GetBlobClient(id).UploadAsync(BinaryData.FromString(ask), overwrite: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(string Id, string Ask)>> ListAsync(CancellationToken cancellationToken)
    {
        var asks = new List<(string Id, string Ask)>();
        try
        {
            await foreach (BlobItem item in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, null, cancellationToken).ConfigureAwait(false))
                if (await ReadAsync(_container.GetBlobClient(item.Name), cancellationToken).ConfigureAwait(false) is { } ask)
                    asks.Add((item.Name, ask));
        }
        catch (RequestFailedException exception) when (exception.ErrorCode == BlobErrorCode.ContainerNotFound)
        {
            // Made by the first ask, so before it there is nothing waiting.
        }
        return asks;
    }

    // Whoever deletes it has it: of two presses at once, one finds it gone.
    public async Task<string?> TakeAsync(string id, CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(id);
        string? ask = await ReadAsync(blob, cancellationToken).ConfigureAwait(false);
        return ask is not null && await blob.DeleteIfExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false) ? ask : null;
    }

    private static async Task<string?> ReadAsync(BlobClient blob, CancellationToken cancellationToken)
    {
        try
        {
            return (await blob.DownloadContentAsync(cancellationToken).ConfigureAwait(false)).Value.Content.ToString();
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    }
}
