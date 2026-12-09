using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// What each Analyze row is for: one entry per row, and a row stays only if it becomes a search, a filter or a line.
// eve-documentation/DECISIONS.md#decision-an-analyze-row-is-a-search-or-a-line

// The purposes in the words the screen uses, read by the map, the Analyze table and the mini-graph so a row
// cannot be called one thing in the table and another in the drawing.
public static class AnalyzePurpose
{
    public const string GraphLookup = "graph lookup";
    public const string PromptPacking = "prompt packing";
    public const string Filtering = "filtering";

    public static readonly IReadOnlyList<string> All = [Filtering, GraphLookup, PromptPacking];

    // Filtering first, because a filter decides whether the rest of the query is written at all.
    public static int Order(string purpose)
    {
        int at = All.ToList().IndexOf(purpose);
        return at < 0 ? All.Count : at;
    }
}

// THE THREE THINGS A ROW MAY BECOME. There is no role for a row that becomes nothing, because such a
// row is removed rather than labelled.
public enum AnalyzeRole
{
    // The finding becomes a term the node match is asked by.
    NodeTerm,

    // The finding surfaces a score the merge reads when it decides whether the graph is asked.
    Filter,

    // The finding is inserted in the prompt pack, because it carries something the speaker's own
    // words do not.
    PackInsertion
}

public sealed record AnalyzeMapEntry(string Question, int Ordinal, AnalyzeRole Role, string Reason)
{
    public string Purpose => Role switch
    {
        AnalyzeRole.NodeTerm => AnalyzePurpose.GraphLookup,
        AnalyzeRole.PackInsertion => AnalyzePurpose.PromptPacking,
        _ => AnalyzePurpose.Filtering
    };

    public bool FeedsQuery => Role is AnalyzeRole.NodeTerm or AnalyzeRole.Filter;

    public bool FeedsPack => Role == AnalyzeRole.PackInsertion;
}

public static class AnalyzeMap
{
    // THE ORDER IS ANALYZE'S OWN. The query is built by walking this table from the top, so a reader
    // can lay the Analyze row beside the query and follow it down. The ordinals are the stage's.
    public static readonly IReadOnlyList<AnalyzeMapEntry> Entries =
    [
        new("substance", 1, AnalyzeRole.Filter,
            "the share of the sentence's words that carry substance. A sentence that is nothing but small talk asks the graph nothing: there is no question in `hey there` for memory to answer. It is the only filtering row, so its score alone decides whether any search runs."),

        new("personal possessive", 2, AnalyzeRole.PackInsertion,
            "what `my` and `our` claim. The sentence says `my dog` and memory holds three of them by name; the model is sent the sentence, so the line it cannot write for itself is the one saying which dogs those are. It does not vote on whether the graph is asked - it packs a line or it packs nothing."),

        new("who", 4, AnalyzeRole.NodeTerm,
            "a person named in the sentence is a node label to match."),

        new("who, spelling", 5, AnalyzeRole.NodeTerm,
            "the name it may be a spelling of is matched as well, so a misspelt name still reaches its node."),

        new("what, words", 6, AnalyzeRole.NodeTerm,
            "the content words are what the sentence is about, and a node is labelled in those words."),

        new("what, phrases", 7, AnalyzeRole.NodeTerm,
            "a two or three word phrase matches a label a single word would miss."),

        new("identifiers", 8, AnalyzeRole.NodeTerm,
            "a course code or a numbered thing is a label, and an exact one."),

        new("when, said", 10, AnalyzeRole.PackInsertion,
            "the clock. A fact that says `last year` cannot be read without it, and the sentence does not carry it."),

        new("when, happens", 11, AnalyzeRole.PackInsertion,
            "the resolved date. `next Friday` is not a date in the sentence, and working out which Friday needs a calendar. It is not a filter: when a thing happens and when a fact was last mentioned are different questions, and bounding one by the other drops good facts."),

        new("where", 15, AnalyzeRole.NodeTerm,
            "the graph labels a city the way it labels a person, so a place is a node term like any other."),

        new("contradiction", 25, AnalyzeRole.PackInsertion,
            "the sentence disagrees with itself about a date, which takes a calendar to notice and the words alone do not say.")
    ];

    private static readonly Dictionary<string, AnalyzeMapEntry> ByQuestion =
        Entries.ToDictionary(entry => entry.Question, StringComparer.OrdinalIgnoreCase);

    public static AnalyzeMapEntry? For(string? question)
        => question != null && ByQuestion.TryGetValue(question, out var entry) ? entry : null;

    public static IReadOnlyList<string> QuestionsWith(AnalyzeRole role)
        => [.. Entries.Where(entry => entry.Role == role).Select(entry => entry.Question)];

    public static IReadOnlyList<AnalyzeMapEntry> WithPurpose(string purpose)
        => [.. Entries.Where(entry => entry.Purpose == purpose).OrderBy(entry => entry.Ordinal)];
}
