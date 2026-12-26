using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace maas.Functions;

// The export container in the function app's storage account, only listed and read, as the app's identity through its network.
public sealed class BackupExportStorage : IBackupSource
{
    private readonly BlobContainerClient _container;

    public BackupExportStorage(string accountName, string containerName, TokenCredential credential)
        => _container = new BlobServiceClient(new Uri($"https://{accountName}.blob.core.windows.net"), credential).GetBlobContainerClient(containerName);

    public async Task<IReadOnlyList<ExportedFile>> ListAsync(CancellationToken cancellationToken)
    {
        var files = new List<ExportedFile>();
        await foreach (BlobItem item in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, null, cancellationToken).ConfigureAwait(false))
            files.Add(new ExportedFile(item.Name, item.Properties.ContentLength ?? 0, item.Properties.ETag?.ToString() ?? ""));
        return files;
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
}
