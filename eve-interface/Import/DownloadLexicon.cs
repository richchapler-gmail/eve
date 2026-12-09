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
            await FetchAsync(client, FileUrl(key, file, wordNet), path, file, log, cancellationToken);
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

    // Times a dropped connection is picked up again before the download is reported as failed.
    public const int FetchAttempts = 6;

    // A file is fetched into its partial file and asks only for the rest of it after a dropped connection, so a 2.9 GB dump on a shaky line still
    // finishes. A large download has failed part way when the remote host closed the connection.
    private static async Task FetchAsync(HttpClient client, string url, string path, string file, IDeployStepLog log, CancellationToken cancellationToken)
    {
        string partial = path + ".partial";
        for (int attempt = 1; ; attempt++)
        {
            long have = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0)
                request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (have > 0 && response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    File.Move(partial, path, overwrite: true);
                    return;
                }
                response.EnsureSuccessStatusCode();
                bool resumed = KeepsPartial(have, response.StatusCode);
                long from = resumed ? have : 0;
                long? length = resumed ? response.Content.Headers.ContentRange?.Length : response.Content.Headers.ContentLength;
                await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var target = new FileStream(partial, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write))
                    await CopyWithProgressAsync(source, target, file, from, length, log, cancellationToken);
                File.Move(partial, path, overwrite: true);
                return;
            }
            catch (Exception exception) when (Retries(exception) && attempt < FetchAttempts && !cancellationToken.IsCancellationRequested)
            {
                log.Detail($"{file}: the connection dropped; picking up again, try {attempt + 1} of {FetchAttempts}");
                await Task.Delay(TimeSpan.FromSeconds(5 * attempt), cancellationToken);
            }
        }
    }

    // A dropped connection or a server's own failure is tried again; a refusal such as 404 is not, since asking again changes nothing.
    public static bool Retries(Exception exception) => exception switch
    {
        IOException => true,
        HttpRequestException { StatusCode: null } => true,
        HttpRequestException { StatusCode: { } status } => (int)status >= 500,
        _ => false
    };

    // A server that answers a range with 206 sends only the rest, so the partial file is kept; any other answer is the whole file again.
    public static bool KeepsPartial(long have, System.Net.HttpStatusCode status)
        => have > 0 && status == System.Net.HttpStatusCode.PartialContent;

    private static async Task CopyWithProgressAsync(Stream source, Stream target, string file, long from, long? length, IDeployStepLog log, CancellationToken cancellationToken)
    {
        // Reported every two seconds, so a slow line shows it is moving and a fast one does not flood the log.
        byte[] buffer = new byte[1 << 20];
        long written = from;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            written += read;
            if (clock.Elapsed >= TimeSpan.FromSeconds(2))
            {
                clock.Restart();
                log.Detail(length is > 0 ? $"{file}: {written >> 20:N0} of {length.Value >> 20:N0} MB" : $"{file}: {written >> 20:N0} MB");
            }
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
