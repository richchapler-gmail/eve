using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using maas.Data;

namespace maas.Functions;

// Downloads in the function app's own storage account, one container per kind, as its identity, reached through the app's network as its
// host's are; the version a file was fetched at is kept on its blob.
public sealed class DownloadStorage : IDownloadStore
{
    private const string TagMetadata = "sourcetag";

    private readonly BlobContainerClient _container;
    private readonly HttpClient _http;

    public DownloadStorage(string accountName, string containerName, TokenCredential credential, HttpClient http)
    {
        _container = new BlobServiceClient(new Uri($"https://{accountName}.blob.core.windows.net"), credential).GetBlobContainerClient(containerName);
        _http = http;
    }

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken)
        => await ReadKeptAsync(path, cancellationToken).ConfigureAwait(false) is not null;

    public async Task<ServedVersion> ReadServedAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new ServedVersion(null, null);
            return new ServedVersion(response.Headers.ETag?.Tag, response.Content.Headers.LastModified);
        }
        catch (HttpRequestException)
        {
            // A source that will not answer a HEAD says nothing, so a kept copy stays and a missing one is fetched, where any refusal shows.
            return new ServedVersion(null, null);
        }
    }

    // An empty blob is a fetch that never finished, so it reads as nothing kept.
    public async Task<KeptVersion?> ReadKeptAsync(string path, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var blob = _container.GetBlobClient(path);
        if (!(await blob.ExistsAsync(cancellationToken).ConfigureAwait(false)).Value)
            return null;
        BlobProperties properties = (await blob.GetPropertiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Value;
        if (properties.ContentLength <= 0)
            return null;
        return new KeptVersion(properties.LastModified, properties.Metadata.TryGetValue(TagMetadata, out string? tag) ? tag : null);
    }

    // Streamed from the source into a block blob, which is committed only when every block is up, so a cut fetch leaves no file behind.
    public async Task FetchAsync(string url, string path, string? tag, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var options = new BlobUploadOptions();
        if (tag is { Length: > 0 })
            options.Metadata = new Dictionary<string, string> { [TagMetadata] = tag };
        await _container.GetBlobClient(path).UploadAsync(source, options, cancellationToken).ConfigureAwait(false);
    }

    public Stream OpenRead(string path) => _container.GetBlobClient(path).OpenRead(new BlobOpenReadOptions(allowModifications: false));

    public async Task<Stream> OpenWriteAsync(string path, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        return await _container.GetBlobClient(path).OpenWriteAsync(overwrite: true, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task WriteLinesAsync(string path, IEnumerable<string> lines, CancellationToken cancellationToken)
    {
        await using var target = await OpenWriteAsync(path, cancellationToken).ConfigureAwait(false);
        await using var writer = new StreamWriter(target, new UTF8Encoding(false));
        foreach (string line in lines)
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
    }
}
