using System.IO;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

using maas.Deploy;

namespace maas.Import;

// A file on this machine put into the cluster's own temporary storage, as the signed-in person, through the one upload.
public static class UploadForIngestion
{
    public static async Task<string> UploadAsync(DataExplorerClient ingestion, string path, string blobName, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string resources = await ingestion.ShowAsync(BulkIngestCommands.IngestionResourcesCommand, cancellationToken);
        await using var file = File.OpenRead(path);
        return await UploadToIngestionStorage.UploadAsync(resources, file, file.Length, Path.GetFileName(path), blobName, log.Detail, cancellationToken);
    }
}
