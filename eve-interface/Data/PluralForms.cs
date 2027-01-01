using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// The one rule for a word and its plural, by spelling and with no model: the graph draws the two as one node, and a fact names its subject in either.
// decision-a-word-and-its-plural-are-one-node-on-the-graph
public static class PluralForms
{
    // Plurals that are a thing of their own, so glasses is not more than one glass.
    private static readonly HashSet<string> OwnThing = new(StringComparer.Ordinal)
    {
        "arms", "clothes", "customs", "glasses", "goods", "lens", "means", "news", "pants", "series", "species", "stairs", "thanks"
    };

    private static readonly Dictionary<string, string> Irregular = new(StringComparer.Ordinal)
    {
        ["children"] = "child", ["feet"] = "foot", ["men"] = "man", ["mice"] = "mouse", ["teeth"] = "tooth", ["women"] = "woman"
    };

    private static readonly string[] AddsEs = ["s", "x", "z", "ch", "sh", "o"];

    // Every word this one could be the plural of, the likeliest first; which of them is meant is the caller's to say, from the words it holds.
    public static IEnumerable<string> SingularsOf(string word)
    {
        if (OwnThing.Contains(word))
            yield break;
        if (Irregular.TryGetValue(word, out string? irregular))
            yield return irregular;
        if (word.Length < 4 || !word.EndsWith('s') || word.EndsWith("ss", StringComparison.Ordinal))
            yield break;
        if (word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal))
            yield return word[..^3] + "y";
        if (word.Length > 4 && word.EndsWith("ves", StringComparison.Ordinal))
        {
            yield return word[..^3] + "f";
            yield return word[..^3] + "fe";
        }
        if (word.Length > 4 && word.EndsWith("es", StringComparison.Ordinal) && AddsEs.Any(ending => word[..^2].EndsWith(ending, StringComparison.Ordinal)))
            yield return word[..^2];
        yield return word[..^1];
    }

    // What a word's own plural may be spelled as, for looking up what stands under it: each is one the rule above reads back to the word.
    public static IReadOnlyList<string> PluralsOf(string word)
        => new[] { word + "s", word + "es", word[..^Math.Min(1, word.Length)] + "ies", word[..^Math.Min(1, word.Length)] + "ves", word[..^Math.Min(2, word.Length)] + "ves" }
            .Concat(Irregular.Where(pair => pair.Value == word).Select(pair => pair.Key)).Where(plural => SingularsOf(plural).Contains(word)).ToList();

    public static bool Same(string one, string other)
        => string.Equals(one, other, StringComparison.Ordinal) || SingularsOf(one).Contains(other) || SingularsOf(other).Contains(one);

    // Each plural on the graph whose singular is there too, under that singular. A name or a place is never cut, nor is anything joined to the
    // person's node or eve's, whose plurals are not them; kinds that were not read join nothing, since a name could not be told.
    public static IReadOnlyDictionary<string, string> Joined(IReadOnlyDictionary<string, string>? kinds)
    {
        var words = (kinds ?? new Dictionary<string, string>()).Keys.Where(word => GraphKinds.Of(word, kinds!) == GraphKinds.Noun).ToHashSet(StringComparer.Ordinal);
        var joined = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string word in words)
            if (SingularsOf(word).FirstOrDefault(words.Contains) is { } singular)
                joined[word] = singular;
        return joined;
    }
}
