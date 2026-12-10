using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace maas.Data;

// A lexicon's published files, each fetched from its pinned address and kept under its own name.
public sealed record LexiconFile(string Name, string Url);

// One lexicon as download_lexicon, stage_lexicon and import_lexicon load it: its files, how they are read and the table its rows go to.
// Convert is handed a way to open each file by name, so the same reading runs on the desktop's folder and the function app's blobs.
public sealed record LexiconDefinition(string Key, string Name, string License, string Table, IReadOnlyList<LexiconFile> Files,
    Func<Func<string, Stream>, IReadOnlyList<PosTagEntry>> Convert)
{
    public string StagingTable => Table + "_Staged";

    // The converted rows, one JSON object a line, which stage_lexicon ingests.
    public string RowsFile => $"{Key.ToLowerInvariant()}-word-tags.jsonl";
}

// Every lexicon eve can load, by key; a new lexicon is one more entry and its converter, and the three tools need nothing else.
// eve-documentation/DECISIONS.md#decision-a-lexicon-is-loaded-by-its-definition-alone
public static class LexiconDefinitions
{
    // The MCP tools and the functions behind them, one name each.
    public const string DownloadFunctionName = "download_lexicon";
    public const string StageFunctionName = "stage_lexicon";
    public const string ImportFunctionName = "import_lexicon";

    public const string TreebankRevision = "r2.18";

    // The commit the build's WordNet list came from, so a download fetches the same files the list was converted from.
    public const string WordNetCommit = "9b6aca775ae10ad3d2dc9956e8ad42a4ce1e076b";

    // NLTK's copy of the tagged Brown Corpus, Form C, at a fixed commit of its data repository, so every download is the same.
    public const string BrownCommit = "550b6625bcef1f2abff2ff770a5a0d272c9c6b2a";

    // Kaikki's whole English-edition dump, every language in one file, since its per-language files are no longer kept up; about 2.9 GB.
    public const string WiktionaryUrl = "https://kaikki.org/dictionary/raw-wiktextract-data.jsonl.gz";

    public static readonly IReadOnlyList<string> TreebankFileNames = ["en_ewt-ud-train.conllu", "en_ewt-ud-dev.conllu", "en_ewt-ud-test.conllu"];

    public static readonly IReadOnlyList<string> WordNetFileNames =
        ["entries-0.yaml", .. Enumerable.Range('a', 26).Select(letter => $"entries-{(char)letter}.yaml")];

    public static readonly LexiconDefinition Treebank = new(
        LexiconSources.Treebank, "Universal Dependencies English Web Treebank", "CC BY-SA 4.0", EveTables.LexiconTreebank,
        TreebankFileNames.Select(file => new LexiconFile(file, $"https://raw.githubusercontent.com/UniversalDependencies/UD_English-EWT/{TreebankRevision}/{file}")).ToArray(),
        open => ConvertTreebank.Rows(TreebankFileNames.SelectMany(file => ReadLines(open, file))));

    public static readonly LexiconDefinition WordNet = new(
        LexiconSources.WordNet, "Open English WordNet", "CC BY 4.0 and the Princeton WordNet License", EveTables.LexiconWordNet,
        WordNetFileNames.Select(file => new LexiconFile(file, $"https://raw.githubusercontent.com/globalwordnet/english-wordnet/{WordNetCommit}/src/yaml/{file}")).ToArray(),
        open => ConvertWordNet.Rows(WordNetFileNames.Select(file => ReadLines(open, file))));

    public static readonly LexiconDefinition Wiktionary = new(
        LexiconSources.Wiktionary, LexiconSources.WiktionaryName, LexiconSources.WiktionaryLicense, EveTables.LexiconWiktionary,
        [new LexiconFile("raw-wiktextract-data.jsonl.gz", WiktionaryUrl)],
        open => ConvertWiktionary.Rows(ReadGzipLines(open, "raw-wiktextract-data.jsonl.gz")));

    public static readonly LexiconDefinition Brown = new(
        LexiconSources.Brown, LexiconSources.BrownName, LexiconSources.BrownLicense, EveTables.LexiconBrown,
        [new LexiconFile("brown.zip", $"https://raw.githubusercontent.com/nltk/nltk_data/{BrownCommit}/packages/corpora/brown.zip")],
        open => ConvertBrown.Rows(ReadBrownFiles(open, "brown.zip")));

    public static readonly IReadOnlyList<LexiconDefinition> All = [Treebank, WordNet, Wiktionary, Brown];

    // A caller names a lexicon by key alone, never by address, so a tool can only fetch what is listed here.
    public static LexiconDefinition? Find(string? key)
        => All.FirstOrDefault(definition => string.Equals(definition.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Keys => string.Join(", ", All.Select(definition => definition.Key));

    public static string RowLine(PosTagEntry row) => JsonSerializer.Serialize(new { row.Word, row.Tag, row.Count });

    public static string IngestCommand(LexiconDefinition definition, string fileAddress)
        => BulkIngestCommands.IngestFromUrl(definition.StagingTable, fileAddress, "multijson",
            [new("Word", Path: "$.Word"), new("Tag", Path: "$.Tag"), new("Count", Path: "$.Count")]);

    public static string CreateStagingCommand(LexiconDefinition definition)
        => $".create table {definition.StagingTable} (Word:string, Tag:string, Count:long)";

    public static string DropStagingCommand(LexiconDefinition definition) => $".drop table {definition.StagingTable} ifexists";

    public static string StagedCountQuery(LexiconDefinition definition) => $"{definition.StagingTable} | count";

    public static string PublishCommand(LexiconDefinition definition)
        => $".set-or-replace async {definition.Table} <| {definition.StagingTable} | project Word, Tag, Count";

    private static IEnumerable<string> ReadLines(Func<string, Stream> open, string file)
    {
        using var reader = new StreamReader(open(file), Encoding.UTF8);
        while (reader.ReadLine() is { } line)
            yield return line;
    }

    // The dump read a line at a time straight from its compressed bytes, never unpacked, since it is about 25 GB unpacked.
    private static IEnumerable<string> ReadGzipLines(Func<string, Stream> open, string file)
    {
        using var gzip = new GZipStream(open(file), CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
            yield return line;
    }

    // The corpus's 500 text files, ca01 to cr09, read from the zip as it was published; its README and CONTENTS are not text.
    private static IEnumerable<IEnumerable<string>> ReadBrownFiles(Func<string, Stream> open, string file)
    {
        using var copy = new MemoryStream();
        using (var source = open(file))
            source.CopyTo(copy);
        copy.Position = 0;
        using var zip = new ZipArchive(copy, ZipArchiveMode.Read);
        foreach (var entry in zip.Entries.Where(entry => Regex.IsMatch(entry.Name, "^c[a-r][0-9]{2}$")).OrderBy(entry => entry.Name, StringComparer.Ordinal))
        {
            using var reader = new StreamReader(entry.Open());
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
                lines.Add(line);
            yield return lines;
        }
    }
}
