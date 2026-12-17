using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// In a question, the noun a possessive or another noun leads into is what the answer is, not where it is: "my dogs' names" asks for names and is
// about dogs, so recall weighs "names" at AskedForShare and finds the dogs. eve-documentation/DECISIONS.md#decision-a-question-is-about-its-owner-not-what-it-asks-for
public static class AskedFor
{
    // How much of its Noun Share an asked-for noun keeps: enough to break a tie, never enough to lead.
    public const double AskedForShare = 0.1;

    private static readonly Regex Question = new(@"\?\s*$|^\s*(who|what|which|when|where|why|how|whose|is|are|do|does|did|can|could|will|would)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A noun, then a possessive mark or none, then the noun it leads into: "dogs' names", "dog's name", "dogs names".
    private static readonly Regex Pair = new(@"\b([A-Za-z]+?)(?:'s|’s|s'|s’|')?\s+([A-Za-z]+)\b", RegexOptions.CultureInvariant);

    // The prompt's nouns that a question asks for, each led into by another of its nouns; none when the prompt is not a question.
    public static IReadOnlySet<string> Heads(string prompt, IEnumerable<string> nouns)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(prompt) || !Question.IsMatch(prompt))
            return found;
        var known = new HashSet<string>(nouns ?? [], StringComparer.OrdinalIgnoreCase);
        for (var match = Pair.Match(prompt); match.Success; match = Pair.Match(prompt, match.Groups[2].Index))
        {
            string owner = match.Groups[1].Value, head = match.Groups[2].Value;
            if (!string.Equals(owner, head, StringComparison.OrdinalIgnoreCase) && (known.Contains(owner) || known.Contains(owner + "s")) && known.Contains(head))
                found.Add(head);
        }
        return found;
    }

    // The Noun Shares of the prompt's nouns, 1 for a noun the lexicons gave none, each asked-for noun's cut to AskedForShare of itself.
    public static Dictionary<string, double> Weighed(string prompt, IEnumerable<string> nouns, IReadOnlyDictionary<string, double> shares)
    {
        var all = (nouns ?? []).Distinct(StringComparer.Ordinal).ToList();
        var heads = Heads(prompt, all);
        return all.ToDictionary(noun => noun, noun =>
        {
            double share = shares.TryGetValue(noun, out double given) ? given : 1.0;
            return heads.Contains(noun) ? Math.Round(share * AskedForShare, 6) : share;
        }, StringComparer.Ordinal);
    }
}
