using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace maas.Data;

// The facts already in Silver that a Re-Chunk call is shown beside its chunks, so a thing said again in other words joins the fact that says it instead of making a
// second. decision-a-fact-said-again-joins-the-silver-that-says-it
public static class KnownSilver
{
    // The Silver nearest each chunk by meaning, and the most a call is shown: about 25 tokens each beside a call of some thousands.
    public const int NearestPerChunk = 3;
    public const int MostShown = 60;

    // How near a chunk's own Bronze must stand to be shown at all: generous, since the reply and SaysTheSame decide, not the distance.
    public const double Near = 0.5;

    // A vector's first dimensions stand for the whole of it, so a call's chunks are compared with a person's whole Bronze without carrying whole vectors.
    // platform-a-self-join-carrying-whole-vectors-runs-data-explorer-out-of-memory
    public const int ComparedDimensions = 256;

    // Past this many chunks, a turn of its own, the first are compared.
    public const int MostChunksCompared = 100;

    // The person's current Silver whose Bronze is near a chunk the call reads, said in most turns first. A fact standing on the chunks read alone is left
    // out, so a second reading judges a chunk afresh and not by what the first made of it.
    public static string Query(string userId, IReadOnlyList<ChunkRechunking.Bronze> read)
    {
        string user = KustoText.Quote(userId), key = "strcat(TranscriptId, '|', Author, '|', tostring(Position))";
        var compared = read.Take(MostChunksCompared).ToList();
        string shortened = $"array_slice(Embedding, 0, {(ComparedDimensions - 1).ToString(CultureInfo.InvariantCulture)})";
        return string.Join("\n",
            $"let ReadKeys = dynamic([{string.Join(", ", read.Select(chunk => KustoText.Quote(chunk.Key)).Distinct(StringComparer.Ordinal))}]);",
            $"let Vectors = toscalar({EveTables.Chunks} | where UserId == {user} and TranscriptId in ({string.Join(", ", compared.Select(chunk => KustoText.Quote(chunk.TranscriptId)).Distinct(StringComparer.Ordinal))})",
            $"  | extend Key = {key}, Written = ingestion_time() | where set_has_element(ReadKeys, Key) and isnotempty(Embedding)",
            $"  | summarize arg_max(Written, Embedding) by Key | take {compared.Count.ToString(CultureInfo.InvariantCulture)} | summarize make_list({shortened}));",
            $"let Held = materialize({ChunkRechunking.CurrentRows} | where UserId == {user} and isnotempty(Chunk) and array_length(set_difference(BronzeKeys, ReadKeys)) > 0",
            "  | project SilverId, Subject, Chunk, Kind, Lasting, BronzeKeys, TranscriptIds, ValidFrom, Model, Rechunked);",
            "let HeldKeys = materialize(Held | mv-expand Key = BronzeKeys to typeof(string) | project SilverId, Key);",
            $"let Close = {EveTables.Chunks} | where UserId == {user} and isnotempty(Embedding) | extend Key = {key} | where Key in ((HeldKeys | distinct Key))",
            $"  | extend Shortened = {shortened}",
            $"  | project Key, Similarities = pack_array({string.Join(", ", compared.Select((_, index) => $"series_cosine_similarity(Shortened, Vectors[{index.ToString(CultureInfo.InvariantCulture)}])"))})",
            $"  | mv-expand with_itemindex=Place Similarity = Similarities to typeof(real) | where Similarity >= {Near.ToString("0.0#", CultureInfo.InvariantCulture)}",
            "  | summarize Similarity = max(Similarity) by Key, Place;",
            "HeldKeys | join kind=inner Close on Key | summarize Similarity = max(Similarity) by SilverId, Place",
            "| order by Place asc, Similarity desc | extend Nth = row_number(1, prev(Place) != Place)",
            $"| where Nth <= {NearestPerChunk.ToString(CultureInfo.InvariantCulture)} | summarize Similarity = max(Similarity) by SilverId",
            $"| top {MostShown.ToString(CultureInfo.InvariantCulture)} by Similarity desc",
            "| join kind=inner Held on SilverId",
            "| order by array_length(TranscriptIds) desc, ValidFrom asc",
            "| project SilverId, Subject, Chunk, Kind, Lasting, BronzeKeys, TranscriptIds, ValidFrom, Model, Rechunked");
    }

    // The list as the call reads it, ahead of the turns; nothing at all when nothing is known.
    public static string Block(IReadOnlyList<ChunkRechunking.SilverRow> known)
    {
        if (known.Count == 0)
            return string.Empty;
        var text = new StringBuilder("Already known\n");
        for (int index = 0; index < known.Count; index++)
            text.Append(CultureInfo.InvariantCulture, $"   Known {index + 1}. [{Speaker(known[index])}, about {known[index].Subject}] {known[index].Chunk}\n");
        return text.ToString();
    }

    // The known fact a reply says a new one repeats, when code finds nothing against it: another speaker, figure, name, thing listed or a denial makes it a fact of its own.
    public static ChunkRechunking.SilverRow? Repeated(IReadOnlyList<ChunkRechunking.SilverRow> known, int number, string fact, IReadOnlyList<ChunkRechunking.Bronze> behind)
        => number >= 1 && number <= known.Count && behind.All(chunk => ChunkDistilling.Speaker(chunk.Author) == Speaker(known[number - 1])) && SaysTheSame(known[number - 1].Chunk, fact)
            ? known[number - 1] : null;

    // Who a Silver fact stands on, read from the author in its first Bronze key, since a fact never joins speakers.
    private static string Speaker(ChunkRechunking.SilverRow row)
        => row.BronzeKeys.Count > 0 && row.BronzeKeys[0].Split('|') is { Length: 3 } parts ? ChunkDistilling.Speaker(parts[1]) : string.Empty;

    // Whether two sentences could be one fact in other words: the same figures, both or neither denied, and every name and every thing listed in one said
    // in the other, so "blue, green or white" is never "red, black or gold". One refused wrongly costs a second row; one joined wrongly loses a memory.
    public static bool SaysTheSame(string one, string other)
    {
        var first = Words(one);
        var second = Words(other);
        return Figures(first).SetEquals(Figures(second)) && first.Any(Denies) == second.Any(Denies) && NamesIn(first, second) && NamesIn(second, first)
            && Listed(one).All(thing => second.Contains(thing, StringComparer.OrdinalIgnoreCase)) && Listed(other).All(thing => first.Contains(thing, StringComparer.OrdinalIgnoreCase));
    }

    private static readonly string[] Counted = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve"];
    private static readonly HashSet<string> Denials = new(StringComparer.OrdinalIgnoreCase) { "not", "no", "never", "none", "neither", "nor", "without", "cannot", "nothing", "nobody" };
    // Words that open a sentence with a capital and name nothing.
    private static readonly HashSet<string> Openers = new(StringComparer.OrdinalIgnoreCase)
        { "the", "a", "an", "this", "that", "these", "those", "there", "their", "his", "her", "its", "each", "every", "all", "some", "in", "on", "at", "for", "to", "when", "if", "as", "with", "by" };

    private static List<string> Words(string sentence)
        => sentence.Replace('\u2019', '\'').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Trim('.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '\u201C', '\u201D'))
            .Select(word => word.EndsWith("'s", StringComparison.OrdinalIgnoreCase) ? word[..^2] : word)
            .Where(word => word.Length > 0).ToList();

    // The things a sentence lists: the word before each comma, and those on either side of an "and" or an "or".
    private static IReadOnlyList<string> Listed(string sentence)
    {
        var said = sentence.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(word => Words(word) is { Count: > 0 } bare && !Articles.Contains(bare[0])).ToList();
        bool Joins(int at) => at >= 0 && at < said.Count && Words(said[at])[0].ToLowerInvariant() is "and" or "or";
        return Enumerable.Range(0, said.Count).Where(at => !Joins(at) && (said[at].EndsWith(',') || Joins(at + 1) || Joins(at - 1))).Select(at => Words(said[at])[0]).ToList();
    }

    private static readonly HashSet<string> Articles = new(StringComparer.OrdinalIgnoreCase) { "a", "an", "the" };

    // Every word holding a digit, and a count written out as its digits; "one" is left out, being as often a pronoun.
    private static HashSet<string> Figures(IEnumerable<string> words)
        => words.Select(word => Array.IndexOf(Counted, word.ToLowerInvariant()) is int count && count != 1 && count >= 0 ? count.ToString(CultureInfo.InvariantCulture) : word.ToLowerInvariant())
            .Where(word => word.Any(char.IsDigit)).ToHashSet(StringComparer.Ordinal);

    private static bool Denies(string word) => Denials.Contains(word) || word.EndsWith("n't", StringComparison.OrdinalIgnoreCase);

    private static bool NamesIn(IReadOnlyList<string> said, IReadOnlyList<string> other)
        => said.Where(word => char.IsUpper(word[0]) && !Openers.Contains(word)).All(name => other.Contains(name, StringComparer.OrdinalIgnoreCase));
}
