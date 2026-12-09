using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// A word given the most types by the four together, and what they are, by name.
public sealed record WordAndTypes(string Word, IReadOnlyList<string> Types);

// One word type and how many words each lexicon gives it, a segment of each lexicon's stacked bar.
public sealed record TypeCount(string Part, int Words);

// A lexicon's key and its words, as the lists on this machine hold them; a lexicon not downloaded holds none.
public sealed record LexiconEntries(string Key, IReadOnlyList<PosTagEntry> Words);

public static class LexiconCounts
{
    // The four together, each type's words added across them, as the combined Lexicon's bar.
    public static IReadOnlyList<TypeCount> Combine(IEnumerable<IReadOnlyList<TypeCount>> lexicons)
        => lexicons.SelectMany(parts => parts).GroupBy(part => part.Part, StringComparer.Ordinal)
            .Select(part => new TypeCount(part.Key, part.Sum(each => each.Words))).ToArray();

    // A Venn region in words, "18 words in Treebank and Brown and no other".
    public static string Region(int words, int mask, IReadOnlyList<string> lexicons)
    {
        var names = lexicons.Where((_, index) => (mask & (1 << index)) != 0).ToArray();
        string where = names.Length == 1 ? $"only in {names[0]}" : $"in {string.Join(", ", names[..^1])} and {names[^1]}" + (names.Length == lexicons.Count ? string.Empty : " and no other");
        return $"{words.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} words {where}";
    }

    // The words of most types across every lexicon, most first, ties to the word met most often; a word of one type is not among them.
    public static IReadOnlyList<WordAndTypes> MostTypes(IReadOnlyList<LexiconEntries> lexicons, int take)
        => lexicons.SelectMany(lexicon => lexicon.Words).GroupBy(entry => entry.Word, StringComparer.Ordinal)
            .Select(word => (word.Key, Types: word.Select(entry => QuestionWords.TagName(entry.Tag)).Distinct(StringComparer.Ordinal).ToArray(), Count: word.Sum(entry => entry.Count)))
            .Where(word => word.Types.Length > 1)
            .OrderByDescending(word => word.Types.Length).ThenByDescending(word => word.Count).ThenBy(word => word.Key, StringComparer.Ordinal)
            .Take(take).Select(word => new WordAndTypes(word.Key, word.Types)).ToArray();

    // How many words each combination of lexicons holds and no other, by mask, the first lexicon its lowest bit: the Venn diagram's regions.
    public static IReadOnlyList<int> Overlaps(IReadOnlyList<LexiconEntries> lexicons)
    {
        var regions = new int[1 << lexicons.Count];
        var masks = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < lexicons.Count; index++)
            foreach (var word in lexicons[index].Words)
                masks[word.Word] = masks.GetValueOrDefault(word.Word) | (1 << index);
        foreach (int mask in masks.Values)
            regions[mask]++;
        return regions;
    }

    // One lexicon's words per type, named as Words' Type filter names it; a type it gives no word is left out.
    public static IReadOnlyList<TypeCount> ByType(LexiconEntries lexicon)
    {
        var tags = Tags([lexicon])[0];
        return WordTypes.All
            .Select(part => (part.Label, Tags: part.Value.Split(',').ToHashSet(StringComparer.Ordinal)))
            .Select(part => new TypeCount(part.Label, tags.Values.Count(types => types.Overlaps(part.Tags))))
            .Where(part => part.Words > 0)
            .ToArray();
    }

    // Each lexicon's words, each with every part it gives it.
    private static Dictionary<string, HashSet<string>>[] Tags(IReadOnlyList<LexiconEntries> lexicons)
        => lexicons.Select(lexicon => lexicon.Words.GroupBy(word => word.Word, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(word => word.Tag).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal)).ToArray();
}

// The same three counts read from Data Explorer's Words, so the bars, the Venn and Most Types say what is imported, as the badge beside them does.
// A list held only in Data Explorer, Wiktionary or Brown never downloaded here, counted zero when they were counted from this machine.
public static class LexiconTableCounts
{
    private static string TypeCase()
        => "case(" + string.Join(", ", WordTypes.All.Select(part =>
            $"Tag in ({string.Join(", ", part.Value.Split(',').Select(tag => KustoText.Quote(tag)))}), {KustoText.Quote(part.Label)}")) + ", \"\")";

    // Each lexicon's words per type, a word counted once in a type however many of its tags fall in it.
    public static string ByTypeQuery()
        => $"{EveTables.Lexicon} | extend Type = {TypeCase()} | where isnotempty(Type) | distinct Source, Type, Word | summarize WordCount = count() by Source, Type";

    // How many words each combination of lexicons holds and no other, the lexicons named in order.
    public static string OverlapsQuery()
        => $"{EveTables.Lexicon} | distinct Source, Word | summarize Lists = make_set(Source) by Word | extend Combination = strcat_array(array_sort_asc(Lists), \",\") | summarize WordCount = count() by Combination";

    // The words of most tags across every lexicon, ties to the word met most often; sort then take, because top orders by one expression only.
    public static string MostTypesQuery(int take)
        => $"{EveTables.Lexicon} | summarize Tags = make_set(Tag), Occurrences = sum(Count) by Word | extend TagCount = array_length(Tags) | where TagCount > 1 | sort by TagCount desc, Occurrences desc, Word asc | take {take}";

    public static IReadOnlyList<IReadOnlyList<TypeCount>> ReadByType(IReadOnlyList<KustoRow> rows, IReadOnlyList<string> keys)
        => keys.Select(key => (IReadOnlyList<TypeCount>)WordTypes.All
                .Select(part => new TypeCount(part.Label, rows.Where(row => row.Text("Source") == key && row.Text("Type") == part.Label).Sum(row => row.Int("WordCount"))))
                .Where(part => part.Words > 0)
                .ToArray())
            .ToArray();

    // A combination is a mask, the first lexicon its lowest bit, as LexiconCounts.Overlaps builds it; a name not among the keys is left out.
    public static IReadOnlyList<int> ReadOverlaps(IReadOnlyList<KustoRow> rows, IReadOnlyList<string> keys)
    {
        var regions = new int[1 << keys.Count];
        foreach (var row in rows)
        {
            int mask = 0;
            foreach (string name in (row.Text("Combination") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                int index = keys.ToList().IndexOf(name);
                if (index >= 0)
                    mask |= 1 << index;
            }
            if (mask != 0)
                regions[mask] += row.Int("WordCount");
        }
        return regions;
    }

    public static IReadOnlyList<WordAndTypes> ReadMostTypes(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new WordAndTypes(row.Text("Word") ?? string.Empty, row.Strings("Tags").Select(QuestionWords.TagName).Distinct(StringComparer.Ordinal).ToArray()))
            .Where(word => word.Word.Length > 0)
            .ToArray();
}
