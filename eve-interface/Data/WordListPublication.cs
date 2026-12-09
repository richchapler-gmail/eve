using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace maas.Data;

// A word as written, one part of speech its source gives it, and how often: tokens for a corpus, senses for a dictionary.
public sealed record PosTagEntry(string Word, string Tag, long Count = 1);

// One lexicon's rows, the treebank's and every other's alike: a row per word and part.
public sealed record WordListData(string Source, string SourceUrl, string License, string Tagset, IReadOnlyList<PosTagEntry> Words);

public static class WordListPublication
{
    public const string WordNetResource = "eve.Import.PosLexicon.wordnet-word-tags.json";
    public const string WordNetStagingTable = "Words_WordNet_Staged";
    // Hundreds of thousands of rows, so larger batches than the treebank's keep the load to a few dozen commands.
    public const int WordListBatchRowCount = 2000;
    public const string WordResource = "eve.Import.PosLexicon.pos-word-tags.json";
    public const string WordStagingTable = "Words_Treebank_Staged";
    public const int LoadBatchRowCount = 256;

    public static WordListData ReadEmbedded(Assembly? assembly = null)
    {
        assembly ??= typeof(WordListPublication).Assembly;

        using Stream wordStream = assembly.GetManifestResourceStream(WordResource)
            ?? throw new InvalidOperationException($"The embedded POS asset {WordResource} was not found.");
        using var wordReader = new StreamReader(wordStream, Encoding.UTF8);
        return ParseWordList(wordReader.ReadToEnd());
    }

    public static WordListData ReadEmbeddedWordNet(Assembly? assembly = null)
    {
        assembly ??= typeof(WordListPublication).Assembly;
        using Stream stream = assembly.GetManifestResourceStream(WordNetResource)
            ?? throw new InvalidOperationException($"The embedded word list {WordNetResource} was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return ParseWordList(reader.ReadToEnd());
    }

    public static WordListData ParseWordList(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new WordListData(ReadMetadata(root, "source"), ReadMetadata(root, "sourceUrl"), ReadMetadata(root, "license"),
            ReadMetadata(root, "tagset"), ReadRows(root, minimumWordLength: 1));
    }

    public static IReadOnlyList<string> BuildWordNetLoadCommands(WordListData data)
        => BuildLoadCommands(WordNetStagingTable, "Word", data.Words, WordListBatchRowCount);

    public static string PublishWordNetFromStagingCommand
        => $".set-or-replace {EveTables.LexiconWordNet} <| {WordNetStagingTable} | project Word, Tag, Count";

    public static IReadOnlyList<string> BuildWordLoadCommands(WordListData data)
        => BuildLoadCommands(WordStagingTable, "Word", data.Words);

    public static string PublishWordsFromStagingCommand
        => $".set-or-replace {EveTables.LexiconTreebank} <| {WordStagingTable} | project Word, Tag, Count";

    public static string ExpectedWordSchema => "Word:string,Tag:string,Count:long";

    private static IReadOnlyList<string> BuildLoadCommands(string table, string keyColumn, IReadOnlyList<PosTagEntry> rows, int batchRowCount = LoadBatchRowCount)
    {
        if (rows.Count == 0)
            throw new InvalidOperationException($"The POS asset for {table} contains no rows.");

        var commands = new List<string>((rows.Count + batchRowCount - 1) / batchRowCount);

        for (int offset = 0; offset < rows.Count; offset += batchRowCount)
        {
            int end = Math.Min(offset + batchRowCount, rows.Count);
            var command = new StringBuilder(
                $"{(offset == 0 ? ".set-or-replace" : ".set-or-append")} {table} <|\ndatatable({keyColumn}:string, Tag:string, Count:long)\n[\n");

            // KustoText's literal keeps a word as its source writes it, a quote and a backslash included.
            for (int index = offset; index < end; index++)
            {
                PosTagEntry row = rows[index];
                command.Append("    ").Append(KustoText.Quote(row.Word)).Append(", ").Append(KustoText.Quote(row.Tag)).Append(", ")
                    .Append(row.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                command.AppendLine(index + 1 == end ? string.Empty : ",");
            }

            command.Append(']');
            commands.Add(command.ToString());
        }

        return commands;
    }

    private static string ReadMetadata(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidOperationException($"The POS asset is missing its {name} metadata.");

        return value.GetString()!;
    }

    private static IReadOnlyList<PosTagEntry> ReadRows(JsonElement root, int minimumWordLength)
    {
        if (!root.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("The POS asset has no rows array.");

        var result = new List<PosTagEntry>(rows.GetArrayLength());
        var keys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var row in rows.EnumerateArray())
        {
            // A list converted before every part was kept has no count, so each of its rows counts once.
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() is not (2 or 3))
                throw new InvalidOperationException("A POS asset row must contain a word, a tag and its count.");

            string word = row[0].GetString() ?? string.Empty;
            string tag = row[1].GetString() ?? string.Empty;
            long count = row.GetArrayLength() == 3 ? row[2].GetInt64() : 1;

            if (word.Length < minimumWordLength || tag.Length == 0)
                throw new InvalidOperationException("A POS asset row contains an empty word or tag.");

            if (!keys.Add(word + "\u0001" + tag))
                throw new InvalidOperationException($"The POS asset holds {word} as {tag} twice.");

            result.Add(new PosTagEntry(word, tag, count));
        }

        return result;
    }
}
