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

namespace maas.Functions;

// A lexicon's files in the function app's own storage account, as its identity, reached through the app's network as its host's are.
public sealed class LexiconStorage : ILexiconStore
{
    private readonly BlobContainerClient _container;
    private readonly HttpClient _http;

    public LexiconStorage(string accountName, TokenCredential credential, HttpClient http)
    {
        _container = new BlobServiceClient(new Uri($"https://{accountName}.blob.core.windows.net"), credential).GetBlobContainerClient(LoadLexicon.ContainerName);
        _http = http;
    }

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var blob = _container.GetBlobClient(path);
        if (!(await blob.ExistsAsync(cancellationToken).ConfigureAwait(false)).Value)
            return false;
        BlobProperties properties = (await blob.GetPropertiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Value;
        return properties.ContentLength > 0;
    }

    // Streamed from the source into a block blob, which is committed only when every block is up, so a cut fetch leaves no file behind.
    public async Task FetchAsync(string url, string path, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await _container.GetBlobClient(path).UploadAsync(source, overwrite: true, cancellationToken).ConfigureAwait(false);
    }

    public Stream OpenRead(string path) => _container.GetBlobClient(path).OpenRead(new BlobOpenReadOptions(allowModifications: false));

    public async Task WriteLinesAsync(string path, IEnumerable<string> lines, CancellationToken cancellationToken)
    {
        await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await using (var writer = new StreamWriter(buffer, new UTF8Encoding(false), leaveOpen: true))
        {
            foreach (string line in lines)
                await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        buffer.Position = 0;
        await _container.GetBlobClient(path).UploadAsync(buffer, overwrite: true, cancellationToken).ConfigureAwait(false);
    }
}
