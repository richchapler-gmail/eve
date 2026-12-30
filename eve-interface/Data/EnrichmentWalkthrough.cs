using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using maas.Providers;

namespace maas.Data;

// A packed prompt read back into its past turns, each the time, what the person said and what was answered, whichever packer wrote it.
public static class EnrichmentWalkthrough
{
    // Since packer v8 the past turns are a table's rows, a turn's two sides one after the other; before it the packed prompt was one line of " | "-joined
    // parts, a past turn a "**when, you said**:" part followed by an "**Eve said**:" part, or headed by the speakers' names when a benchmark names them.
    private static readonly System.Text.RegularExpressions.Regex SaidPart = new(@"^\*\*(?<when>.+), (?<who>[^,*]+) said\*\*: (?<text>.*)$", System.Text.RegularExpressions.RegexOptions.Singleline);
    private static readonly System.Text.RegularExpressions.Regex ReplyPart = new(@"^\*\*(?<who>[^,*]+) said\*\*: (?<text>.*)$", System.Text.RegularExpressions.RegexOptions.Singleline);

    public static IReadOnlyList<(string When, string You, string Eve)> ReadPackedItems(string packedPrompt)
    {
        // Since packer v9 each transcript is a memory of its own, its sides a line each, a pair to a turn.
        if (PackedMemories.Holds(packedPrompt))
            return PackedMemories.Read(packedPrompt).Where(memory => !memory.IsChunk).SelectMany(memory =>
            {
                var rows = memory.Rows;
                return Enumerable.Range(0, (rows.Count + 1) / 2)
                    .Select(pair => (rows[2 * pair].When, rows[2 * pair].Said, 2 * pair + 1 < rows.Count ? rows[2 * pair + 1].Said : string.Empty));
            }).ToArray();

        if (PackedTable.Holds(packedPrompt))
        {
            var rows = PackedTable.Rows(packedPrompt);
            return Enumerable.Range(0, (rows.Count + 1) / 2)
                .Select(pair => (rows[2 * pair].When, rows[2 * pair].Said, 2 * pair + 1 < rows.Count ? rows[2 * pair + 1].Said : string.Empty))
                .ToArray();
        }

        var parts = (packedPrompt ?? string.Empty).Split(" | ");
        var items = new List<(string, string, string)>();
        for (int index = 0; index < parts.Length; index++)
        {
            var said = SaidPart.Match(parts[index]);
            if (!said.Success)
                continue;
            var reply = index + 1 < parts.Length ? ReplyPart.Match(parts[index + 1]) : System.Text.RegularExpressions.Match.Empty;
            items.Add((said.Groups["when"].Value, said.Groups["text"].Value, reply.Success ? reply.Groups["text"].Value : string.Empty));
        }
        return items;
    }
}

// One word as fnParse tagged it: every part any lexicon gives it, and whether the lexicons, the stop list or nothing decided that.
public sealed record ParsedWord(int Sentence, int Position, string Word, IReadOnlyList<string> Tags, TagSource Source)
{
    public bool IsNoun => QuestionWords.IsNoun(Tags);

    public bool IsVerb => Tags.Any(QuestionWords.VerbTags.Contains);
}

// A verb's badge: the nouns either side of it when it made an edge, or why it made none.
public sealed record VerbBadge(string Verb, string? Source, string? Target, string Why)
{
    public bool Kept => Source is not null && Target is not null;
}

// Every word of the question as a badge, so a word left out says why rather than vanishing; the noun and edge rules are the update policy's, as in
// DataExplorerTables' NounQuery and EdgeQuery: a noun or name is a node, and a verb is an edge from the nearest noun before it to the nearest after it.
public static class QuestionWords
{
    // The parts a lexicon must give a noun; a place is found by its own rule, and a name, which no lexicon knows, by IsNameKql.
    public static readonly IReadOnlyList<string> NounParts = ["NOUN"];
    public static readonly IReadOnlyList<string> VerbParts = ["VERB", "AUX"];
    public static readonly IReadOnlySet<string> NounTags = new HashSet<string>(NounParts, StringComparer.Ordinal);
    public static readonly IReadOnlySet<string> VerbTags = new HashSet<string>(VerbParts, StringComparer.Ordinal);

    // The parts of grammar the noun rule keeps out: a word any lexicon gives one of these is not a thing to remember.
    public static readonly IReadOnlyList<string> GrammarParts = ["AUX", "DET", "PRON", "ADP", "CCONJ", "SCONJ", "PART"];
    public static readonly IReadOnlySet<string> GrammarTags = new HashSet<string>(GrammarParts, StringComparer.Ordinal);

    // fnParse's Tags hold any of these parts: the one test every reader of fnParse asks, in Data Explorer and in the function app alike.
    public static string TagsInclude(IReadOnlyList<string> parts)
        => $"array_length(set_intersect(Tags, dynamic([{Quoted(parts)}]))) > 0";

    // The content parts and number the tagged corpora count, and the corpora: a word's Leans is the one they count most, empty where neither
    // holds it; NUM is counted so "two", a noun to Wiktionary and a number in use, leans number and is never a node.
    public static readonly IReadOnlyList<string> CountedParts = ["NOUN", "VERB", "ADJ", "ADV", "NUM"];
    public static readonly IReadOnlyList<string> CountedLexicons = [LexiconSources.Brown, LexiconSources.Treebank];

    // The shortest word that can be a node or an edge: "is", "it" and the stubs a contraction leaves are never one.
    public const int ShortestWord = 3;

    public static string LeaningQuery(string lexicon)
        => $"{lexicon} | where Word in~ (Said) and Tag in ({Quoted(CountedParts)}) and Source in ({Quoted(CountedLexicons)}) "
           + "| summarize Counted = sum(Count) by Lowered = tolower(Word), Tag | summarize arg_max(Counted, Tag) by Lowered | project Lowered, Leans = Tag";

    private static string NoGrammarKql => $"array_length(set_intersect(Tags, dynamic([{Quoted(GrammarParts)}]))) == 0";

    // A noun that no lexicon also calls a word of grammar (Wiktionary has a noun for and, in, is, a and we, each grammar to Treebank), that the
    // corpora do not mostly use as another part ("think", "going"), and long enough to name a thing. The rule Nodes, Edges, compounds and recall ask.
    public static string IsNounKql => $"{TagsInclude(NounParts)} and {NoGrammarKql} and Leans in (\"\", \"NOUN\") and strlen(Word) >= {ShortestWord}";

    // The parts that make a word an ordinary one, though no noun: "queued" opening a sentence is no name.
    public static readonly IReadOnlyList<string> OrdinaryParts = ["VERB", "ADJ", "ADV", "NUM", "INTJ"];
    public const string NamePart = "PROPN";

    // What parse_nouns reads a lexicon for: the noun rule's parts, and the ones that tell an ordinary word from a name.
    public static readonly IReadOnlyList<string> KnownParts = [.. NounParts, .. GrammarParts, .. OrdinaryParts, NamePart];

    // Whether a lexicon decides the word. One it holds as a name, and as no noun or grammar, is left to the name rule: else Juliet and London go.
    public static string TaggedByKql
        => $"iff(isnull(Tags) or (set_has_element(Tags, \"{NamePart}\") and not({TagsInclude([.. NounParts, .. GrammarParts])})), \"none\", \"lexicon\")";

    // A name is a kind of noun: a capitalized word no lexicon knows as anything but a name, off the stop list, such as Blu or XOXO.
    // decision-a-name-is-a-capitalized-word-no-lexicon-knows
    public const int ShortestName = 2;
    public static string IsNameKql => $"TaggedBy == \"none\" and Capitalized and strlen(Word) >= {ShortestName}";

    // A verb by the same tests, so an edge is labelled by what was done and never by "and", "to" or "is".
    public static string IsVerbKql => $"{TagsInclude(["VERB"])} and {NoGrammarKql} and Leans in (\"\", \"VERB\") and strlen(Word) >= {ShortestWord}";

    public static bool IsNoun(IEnumerable<string> tags, string? word = null, string? leans = null)
    {
        var all = (tags ?? []).ToArray();
        return all.Any(NounTags.Contains) && !all.Any(GrammarTags.Contains)
            && (string.IsNullOrEmpty(leans) || leans == "NOUN")
            && (word is null || word.Length >= ShortestWord);
    }

    private static string Quoted(IReadOnlyList<string> parts) => string.Join(", ", parts.Select(part => "\"" + part + "\""));

    public static IReadOnlyList<VerbBadge> Verbs(IReadOnlyList<ParsedWord> words)
    {
        var all = (words ?? []).ToArray();
        return all.Where(word => word.IsVerb).Select(verb =>
        {
            var nouns = all.Where(word => word.Sentence == verb.Sentence && word.IsNoun).ToArray();
            string? source = nouns.Where(noun => noun.Position < verb.Position).OrderByDescending(noun => noun.Position).FirstOrDefault()?.Word;
            string? target = nouns.Where(noun => noun.Position > verb.Position).OrderBy(noun => noun.Position).FirstOrDefault()?.Word;
            string why = (source, target) switch
            {
                (null, null) => "no noun before or after it in its sentence",
                (null, _) => "no noun before it in its sentence",
                (_, null) => "no noun after it in its sentence",
                _ => string.Empty
            };
            return new VerbBadge(verb.Word, source, target, why);
        }).ToArray();
    }

    // The UD tag in plain words, so "AUX" reads as what it claims the word is.
    public static string TagName(string tag) => tag switch
    {
        "NOUN" => "noun",
        "PROPN" => "name",
        "VERB" => "verb",
        "AUX" => "helper verb",
        "PRON" => "pronoun",
        "DET" => "determiner",
        "ADP" => "preposition",
        "ADJ" => "adjective",
        "ADV" => "adverb",
        "CCONJ" or "SCONJ" => "conjunction",
        "PART" => "particle",
        "NUM" => "number",
        "INTJ" => "interjection",
        "" => "untagged",
        _ => "other (" + tag + ")"
    };

    // Every part a word has, in plain words, or untagged when it has none.
    public static string TagNames(IReadOnlyList<string> tags)
        => tags.Count == 0 ? TagName(string.Empty) : string.Join(" or ", tags.Select(TagName).Distinct(StringComparer.Ordinal));

    public static string TaggedBy(ParsedWord word) => word.Source switch
    {
        TagSource.Lexicon => "as the lexicons give it",
        TagSource.NotGiven => "the fnParse in Data Explorer gives each word one part; Deploy All brings the one that gives every part",
        TagSource.Excluded => "on the exclusion list, so left out whatever the lexicons say",
        _ => "in none of the four lexicons"
    };
}
