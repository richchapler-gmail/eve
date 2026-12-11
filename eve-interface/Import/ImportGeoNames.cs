using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

using maas.Deploy;

namespace maas.Import;

// The Locations lexicon brought in: GeoNames' two files fetched into the Dictionaries folder when they are not there, read into names, and
// ingested through staging the way Wiktionary's and Brown's lists are, so Locations never reads half a list.
public static class ImportGeoNames
{
    // The folder kept from when every lexicon downloaded to this machine, so a GeoNames already downloaded is still found.
    public static string Folder(string root) => Path.Combine(root, "Dictionaries", GeoNamesLocations.Source);

    public static string StagingTable => EveTables.LexiconGeoNames + "_Staged";

    public const string Columns = "Name:string, Location:string, Level:string, Country:string, Continent:string";

    public static string IngestCommand(string fileAddress)
        => BulkIngestCommands.IngestFromUrl(StagingTable, fileAddress, "multijson",
            [new("Name", Path: "$.Name"), new("Location", Path: "$.Location"), new("Level", Path: "$.Level"), new("Country", Path: "$.Country"), new("Continent", Path: "$.Continent")]);

    public static string PublishCommand()
        => $".set-or-replace async {EveTables.LexiconGeoNames} <| {StagingTable} | project Name, Location, Level, Country, Continent";

    // Emptied by Purge on Sources; the places turns already named stay in the graph's nodes.
    public static string PurgeCommand() => $".clear table {EveTables.LexiconGeoNames} data";

    public static bool IsDownloaded(string root)
        => GeoNamesLocations.Files.All(file => File.Exists(Path.Combine(Folder(root), file)) && new FileInfo(Path.Combine(Folder(root), file)).Length > 0);

    // Download on Sources, and the first part of Import when the files are not on this machine yet.
    public static async Task DownloadAsync(string root, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string folder = Folder(root);
        Directory.CreateDirectory(folder);
        using var client = new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        foreach (string file in GeoNamesLocations.Files)
        {
            string path = Path.Combine(folder, file);
            if (File.Exists(path) && new FileInfo(path).Length > 0)
                continue;
            log.Step($"Downloading {file} from GeoNames");
            await FetchFile.ToFileAsync(client, GeoNamesLocations.FileUrl(file), path, null, log, cancellationToken);
        }
    }

    public static async Task<string> RunAsync(DataExplorerClient kusto, DataExplorerClient ingestion, string root, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string folder = Folder(root);
        await DownloadAsync(root, log, cancellationToken);

        var names = GeoNamesLocations.Read(
            await File.ReadAllTextAsync(Path.Combine(folder, GeoNamesLocations.CountriesFile), cancellationToken),
            await File.ReadAllTextAsync(Path.Combine(folder, GeoNamesLocations.RegionsFile), cancellationToken));
        string ingestPath = Path.Combine(folder, GeoNamesLocations.IngestFile);
        await File.WriteAllTextAsync(ingestPath, GeoNamesLocations.ToJsonLines(names), cancellationToken);

        await kusto.ExecuteAsync($"emptying {StagingTable}", $".drop table {StagingTable} ifexists", cancellationToken);
        await kusto.EnsureTableAsync(StagingTable, Columns, cancellationToken);
        log.Step($"Uploading {GeoNamesLocations.IngestFile} to Azure Data Explorer's temporary storage");
        string blob = await UploadForIngestion.UploadAsync(ingestion, ingestPath, $"geonames-{Guid.NewGuid():N}.jsonl", log, cancellationToken);
        await IngestInBulk.RunAsync(kusto, $"ingesting {names.Count:N0} place names", IngestCommand(blob), log, cancellationToken);
        await IngestInBulk.RunAsync(kusto, $"publishing {EveTables.LexiconGeoNames}", PublishCommand(), log, cancellationToken);
        await kusto.ExecuteAsync($"removing temporary table {StagingTable}", $".drop table {StagingTable} ifexists", cancellationToken);
        // A turn's places are its place nodes, written by the graph's policies as each turn lands, so loading the names again changes only turns from now.
        // A place can go by more than one name, a continent by its adjective and a region by its plain spelling, so the names outnumber the places.
        int places = names.Select(name => (name.Location, name.Level, name.Country)).Distinct().Count();
        return $"Imported {names.Count:N0} names for {places:N0} places into {EveTables.LexiconGeoNames}, adjectives and plain spellings among them; every turn from now on is read against them.";
    }
}
