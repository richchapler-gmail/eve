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
    public const string TreebankRevision = "r2.18";

    public static readonly IReadOnlyList<string> TreebankFiles = ["en_ewt-ud-train.conllu", "en_ewt-ud-dev.conllu", "en_ewt-ud-test.conllu"];

    public static readonly IReadOnlyList<string> WordNetFiles =
        ["entries-0.yaml", .. Enumerable.Range('a', 26).Select(letter => $"entries-{(char)letter}.yaml")];

    // Kaikki's whole English-edition dump, every language in one file, since its per-language files are no longer kept up; about 2.9 GB.
    public const string WiktionaryFile = "raw-wiktextract-data.jsonl.gz";
    public const string WiktionaryUrl = "https://kaikki.org/dictionary/raw-wiktextract-data.jsonl.gz";
    public const string WiktionaryList = "wiktionary-word-tags.json";
    public const string WiktionaryIngest = "wiktionary-word-tags.jsonl";

    // NLTK's copy of the tagged Brown Corpus, Form C, at a fixed commit of its data repository, so the list is the same every Download.
    public const string BrownCommit = "550b6625bcef1f2abff2ff770a5a0d272c9c6b2a";
    public const string BrownFile = "brown.zip";
    public const string BrownUrl = $"https://raw.githubusercontent.com/nltk/nltk_data/{BrownCommit}/packages/corpora/{BrownFile}";
    public const string BrownList = "brown-word-tags.json";
    public const string BrownIngest = "brown-word-tags.jsonl";

    public static string Folder(string root, string key) => Path.Combine(root, FolderName, key);

    public static IReadOnlyList<string> Files(string key) => key switch
    {
        LexiconSources.WordNet => WordNetFiles,
        LexiconSources.Wiktionary => [WiktionaryFile],
        LexiconSources.Brown => [BrownFile],
        _ => TreebankFiles
    };

    // The WordNet commit the build's list came from, read from its source address, so the download fetches the same files.
    public static string WordNetCommit(WordListData wordNet)
        => wordNet.SourceUrl[(wordNet.SourceUrl.LastIndexOf('/') + 1)..];

    public static string FileUrl(string key, string file, WordListData wordNet) => key switch
    {
        LexiconSources.WordNet => $"https://raw.githubusercontent.com/globalwordnet/english-wordnet/{WordNetCommit(wordNet)}/src/yaml/{file}",
        LexiconSources.Wiktionary => WiktionaryUrl,
        LexiconSources.Brown => BrownUrl,
        _ => $"https://raw.githubusercontent.com/UniversalDependencies/UD_English-EWT/{TreebankRevision}/{file}"
    };

    // The converted list and the file Import ingests, for a lexicon the build does not carry: Wiktionary's or Brown's.
    public static (string List, string Ingest) DownloadedFiles(string key)
        => key == LexiconSources.Brown ? (BrownList, BrownIngest) : (WiktionaryList, WiktionaryIngest);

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
        string folder = Folder(root, key);
        Directory.CreateDirectory(folder);
        using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        foreach (string file in Files(key))
        {
            string path = Path.Combine(folder, file);
            if (File.Exists(path) && new FileInfo(path).Length > 0)
                continue;
            log.Step($"downloading {file}");
            await FetchFile.ToFileAsync(client, FileUrl(key, file, wordNet), path, null, log, cancellationToken);
        }

        log.Step("converting");
        string Paths(string file) => Path.Combine(folder, file);
        // The converted lists are written beside the sources in the embedded files' form, so a new release can be copied into the build.
        if (key == LexiconSources.Wiktionary)
        {
            var words = ConvertWiktionary.Rows(ReadGzipLines(Paths(WiktionaryFile), log, cancellationToken));
            await WriteDownloadedAsync(folder, key, LexiconSources.WiktionaryName, WiktionaryUrl, LexiconSources.WiktionaryLicense, words, cancellationToken);
            return $"Downloaded and converted: {words.Count:N0} English word and part rows; Import loads them.";
        }
        if (key == LexiconSources.Brown)
        {
            var words = ConvertBrown.Rows(ReadBrownFiles(Paths(BrownFile)));
            await WriteDownloadedAsync(folder, key, LexiconSources.BrownName, BrownUrl, LexiconSources.BrownLicense, words, cancellationToken);
            return $"Downloaded and converted: {words.Count:N0} word and part rows; Import loads them.";
        }
        if (key == LexiconSources.WordNet)
        {
            var words = ConvertWordNet.Rows(WordNetFiles.Select(file => File.ReadLines(Paths(file))));
            await File.WriteAllTextAsync(Paths("wordnet-word-tags.json"),
                LexiconRows.ToJson(wordNet.Source, wordNet.SourceUrl, wordNet.License, wordNet.Tagset, words), cancellationToken);
            return $"Downloaded and converted: {words.Count:N0} word and part rows, {(LexiconRows.Same(words, wordNet.Words) ? "the same as" : "not the same as")} this build's list.";
        }

        var treebankWords = ConvertTreebank.Rows(TreebankFiles.SelectMany(file => File.ReadLines(Paths(file))));
        await File.WriteAllTextAsync(Paths("pos-word-tags.json"),
            LexiconRows.ToJson(treebank.Source, treebank.SourceUrl, treebank.License, treebank.Tagset, treebankWords), cancellationToken);
        bool same = LexiconRows.Same(treebankWords, treebank.Words);
        return $"Downloaded and converted: {treebankWords.Count:N0} word and part rows, {(same ? "the same as" : "not the same as")} this build's list.";
    }

    // The list in the embedded files' form, and a line per word for bulk ingestion, beside the source.
    private static async Task WriteDownloadedAsync(string folder, string key, string name, string url, string license, IReadOnlyList<PosTagEntry> words, CancellationToken cancellationToken)
    {
        var (list, ingest) = DownloadedFiles(key);
        await File.WriteAllTextAsync(Path.Combine(folder, list), LexiconRows.ToJson(name, url, license, "Universal Dependencies UPOS", words), cancellationToken);
        await File.WriteAllLinesAsync(Path.Combine(folder, ingest), words.Select(word => System.Text.Json.JsonSerializer.Serialize(new { word.Word, word.Tag, word.Count })), cancellationToken);
    }

    // The corpus's 500 text files, ca01 to cr09, read from the zip as it was downloaded; its README and CONTENTS are not text.
    private static IEnumerable<IEnumerable<string>> ReadBrownFiles(string path)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries.Where(entry => System.Text.RegularExpressions.Regex.IsMatch(entry.Name, "^c[a-r][0-9]{2}$")).OrderBy(entry => entry.Name, StringComparer.Ordinal))
        {
            using var reader = new StreamReader(entry.Open());
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
                lines.Add(line);
            yield return lines;
        }
    }

    // The dump read a line at a time straight from its compressed file, never unpacked to disk, since it is about 25 GB unpacked.
    private static IEnumerable<string> ReadGzipLines(string path, IDeployStepLog log, CancellationToken cancellationToken)
    {
        using var file = File.OpenRead(path);
        using var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        long lines = 0;
        while (reader.ReadLine() is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++lines % 1_000_000 == 0)
                log.Detail($"converting: {lines:N0} entries read, {file.Position >> 20:N0} of {file.Length >> 20:N0} MB");
            yield return line;
        }
    }
}
