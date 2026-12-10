using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

using maas.Deploy;

namespace maas.Import;

// Fetches a lexicon's published source files into the benchmarks folder and converts them, so the lists this build carries can be shown to
// come from their source unchanged; Import still loads the build's own lists, which Deploy All checks against.
public static class DownloadLexicon
{
    public const string FolderName = "Dictionaries";

    public static string Folder(string root, string key) => Path.Combine(root, FolderName, key);

    private static LexiconDefinition Definition(string key)
        => LexiconDefinitions.Find(key) ?? LexiconDefinitions.Treebank;

    public static IReadOnlyList<string> Files(string key) => Definition(key).Files.Select(file => file.Name).ToArray();

    // The converted list and the file Import ingests, for a lexicon the build does not carry: Wiktionary's or Brown's.
    public static (string List, string Ingest) DownloadedFiles(string key)
    {
        string ingest = Definition(key).RowsFile;
        return (Path.ChangeExtension(ingest, ".json"), ingest);
    }

    // A downloaded lexicon's converted list in the folder, if a Download has written it; it is what Import loads and what the page compares against.
    public static WordListData? ReadDownloaded(string root, string key)
    {
        string path = Path.Combine(Folder(root, key), DownloadedFiles(key).List);
        return File.Exists(path) ? WordListPublication.ParseWordList(File.ReadAllText(path)) : null;
    }

    public static bool IsDownloaded(string root, string key)
        => Files(key).All(file => File.Exists(Path.Combine(Folder(root, key), file)) && new FileInfo(Path.Combine(Folder(root, key), file)).Length > 0);

    // A file already in the folder is not fetched again; each is written to a partial file first, so a cut download never stands as a finished one.
    public static async Task<string> RunAsync(string key, string root, WordListData treebank, WordListData wordNet, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var definition = Definition(key);
        string folder = Folder(root, key);
        Directory.CreateDirectory(folder);
        using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        foreach (var file in definition.Files)
        {
            string path = Path.Combine(folder, file.Name);
            if (File.Exists(path) && new FileInfo(path).Length > 0)
                continue;
            log.Step($"downloading {file.Name}");
            await FetchFile.ToFileAsync(client, file.Url, path, null, log, cancellationToken);
        }

        log.Step("converting");
        var words = definition.Convert(name => new LexiconReadProgress(File.OpenRead(Path.Combine(folder, name)), name, log.Detail));
        var (list, ingest) = DownloadedFiles(key);

        // The converted lists are written beside the sources in the embedded files' form, so a new release can be copied into the build.
        if (!LexiconSources.IsBuiltIn(key))
        {
            await File.WriteAllTextAsync(Path.Combine(folder, list), LexiconRows.ToJson(definition.Name, definition.Files[0].Url, definition.License, "Universal Dependencies UPOS", words), cancellationToken);
            await File.WriteAllLinesAsync(Path.Combine(folder, ingest), words.Select(LexiconDefinitions.RowLine), cancellationToken);
            return $"Downloaded and converted: {words.Count:N0} word and part rows; Import loads them.";
        }

        var built = key == LexiconSources.WordNet ? wordNet : treebank;
        await File.WriteAllTextAsync(Path.Combine(folder, list), LexiconRows.ToJson(built.Source, built.SourceUrl, built.License, built.Tagset, words), cancellationToken);
        return $"Downloaded and converted: {words.Count:N0} word and part rows, {(LexiconRows.Same(words, built.Words) ? "the same as" : "not the same as")} this build's list.";
    }
}
