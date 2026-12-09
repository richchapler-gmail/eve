using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

using maas.Deploy;

namespace maas.Import;

// A downloaded lexicon's converted list, Wiktionary's or Brown's, loaded the benchmarks' way, uploaded and ingested in bulk, since the build
// does not carry it; through staging, so fnParse never reads half a list.
public static class ImportDownloadedLexicon
{
    public static string Table(string key) => key == LexiconSources.Brown ? EveTables.LexiconBrown : EveTables.LexiconWiktionary;

    public static string StagingTable(string key) => Table(key) + "_Staged";

    public static string IngestCommand(string key, string fileAddress)
        => BulkIngestCommands.IngestFromUrl(StagingTable(key), fileAddress, "multijson",
            [new("Word", Path: "$.Word"), new("Tag", Path: "$.Tag"), new("Count", Path: "$.Count")]);

    public static string PublishCommand(string key)
        => $".set-or-replace async {Table(key)} <| {StagingTable(key)} | project Word, Tag, Count";

    public static async Task<string> RunAsync(string key, DataExplorerClient kusto, DataExplorerClient ingestion, string root, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var (listFile, ingestFile) = DownloadLexicon.DownloadedFiles(key);
        string path = Path.Combine(DownloadLexicon.Folder(root, key), ingestFile);
        if (!File.Exists(path))
            return $"Download {key} first; Import loads the list Download converts.";
        var list = DownloadLexicon.ReadDownloaded(root, key)
            ?? throw new InvalidDataException($"{listFile} is missing beside {ingestFile}; Download again.");
        string staging = StagingTable(key);

        await kusto.ExecuteAsync($"emptying {staging}", $".drop table {staging} ifexists", cancellationToken);
        await kusto.EnsureTableAsync(staging, "Word:string, Tag:string, Count:long", cancellationToken);
        log.Step($"Uploading {ingestFile} to Azure Data Explorer's temporary storage");
        string blob = await UploadForIngestion.UploadAsync(ingestion, path, $"{key.ToLowerInvariant()}-{Guid.NewGuid():N}.jsonl", log, cancellationToken);
        await IngestInBulk.RunAsync(kusto, $"ingesting {list.Words.Count:N0} {key} word and part rows", IngestCommand(key, blob), log, cancellationToken);
        await IngestInBulk.RunAsync(kusto, $"publishing {Table(key)}", PublishCommand(key), log, cancellationToken);
        await kusto.ExecuteAsync($"removing temporary table {staging}", $".drop table {staging} ifexists", cancellationToken);
        return $"Imported {list.Words.Count:N0} {key} word and part rows into {Table(key)}.";
    }
}
