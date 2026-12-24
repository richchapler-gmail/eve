using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using maas.Data;

namespace maas.Functions;

// The pictures as blobs in a private container of their own in the app's storage account, which allows no public access, reached as its identity.
public sealed class PhotoStorage : IPhotoStore
{
    private readonly BlobContainerClient _container;

    public PhotoStorage(string accountName, string containerName, TokenCredential credential)
        => _container = new BlobServiceClient(new Uri($"https://{accountName}.blob.core.windows.net"), credential).GetBlobContainerClient(containerName);

    public async Task WriteAsync(string name, byte[] content, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await _container.GetBlobClient(name).UploadAsync(BinaryData.FromBytes(content), overwrite: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task<byte[]?> ReadAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            var content = await _container.GetBlobClient(name).DownloadContentAsync(cancellationToken).ConfigureAwait(false);
            return content.Value.Content.ToArray();
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    }

    // Each file under a folder, whole; a container nothing was put in yet holds none.
    public async Task<IReadOnlyList<(string Name, byte[] Content)>> ReadFolderAsync(string folder, CancellationToken cancellationToken)
    {
        var names = new List<string>();
        try
        {
            await foreach (var blob in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, folder, cancellationToken).ConfigureAwait(false))
                names.Add(blob.Name);
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return [];
        }
        var contents = await Task.WhenAll(names.Select(name => ReadAsync(name, cancellationToken))).ConfigureAwait(false);
        return names.Zip(contents).Where(file => file.Second is not null).Select(file => (file.First, file.Second!)).ToArray();
    }

    public Task DeleteAsync(string name, CancellationToken cancellationToken)
        => _container.GetBlobClient(name).DeleteIfExistsAsync(cancellationToken: cancellationToken);
}
