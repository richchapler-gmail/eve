using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// Private, run by an MCP tool: chunk_prompt, a long rambling prompt cut into its Prompt Chunks with no model call, each recalled for on its own.
// decision-each-prompt-chunk-is-recalled-for
public static class ChunkPrompt
{
    // A piece of fewer words says too little to be recalled for, so it goes with its neighbour.
    public const int LeastWords = 4;

    // A sentence longer than this, as speech runs on, is cut where a comma or a joining word falls nearest its middle.
    public const int MostWords = 40;

    // Each chunk costs a vector in the chunk pile's query and its own memories in the Packed Prompt, so a pasted page stops here.
    public const int MostChunks = 8;

    // The end of a sentence, a run of dots as one trails off, a semicolon or a line break.
    private static readonly Regex Ends = new(@"(?<=[.!?…;][""'”’)\]]*)\s+|(?<=\.{2,}|…)(?=[^\s.…])|[\r\n]+", RegexOptions.CultureInvariant);

    private static readonly Regex Joins = new(@",\s+|\s+(?=(?:and|but|so|then|also)\b)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // How a question opens: "how we met" and "when I get home" say something rather than ask it, so a subject right after the first word opens none.
    private const string Subject = @"(?:I|we|you|they|the|my|our|your|eve|there)\b";
    private const string Helper = @"(?:do|does|did|is|are|was|were|can|could|should|will|would|have|has|had)(?:n['’]t)?\b";
    private const string Asks = $@"(?:(?:what|which|how|who|whose|why|where)\b(?!\s+{Subject})|when\s+{Helper}|{Helper}\s+{Subject})";

    // After a comma alone, who, which, where and when mostly tell more of what was just named, "Rex, who is the older one", so they need a helper and a subject.
    private const string AsksAfterComma = $@"(?:(?:what|how|why)\b(?!\s+{Subject})|(?:who|which|where|when)\b[^,]*?\s{Helper}\s+(?:I|we|you|they)\b|{Helper}\s+{Subject})";

    private static readonly Regex Question = new($@"^(?:(?:and|but|so|then|also|okay|ok|hey|well|eve)\b,?\s+)*{Asks}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex NextQuestion = new($@"(?:,\s*|\s+)(?=(?:and|but|so|then|also)\s+{Asks})|,\s+(?={AsksAfterComma})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // A question that says one of these means something named before it, so on its own it would recall nothing.
    private static readonly Regex Leans = new(@"\b(?:he|him|his|she|her|it|its|they|them|their|that|those|these)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex Abbreviation = new(@"\b(?:Dr|Mr|Mrs|Ms|St|vs|e\.g|i\.e)\.$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex Word = new(@"[\p{L}\p{N}]+(?:['’][\p{L}\p{N}]+)*", RegexOptions.CultureInvariant);

    private static int Words(string text) => Word.Matches(text).Count;

    // The prompt's chunks in the order said, every word kept; a prompt that says one thing is one chunk.
    public static IReadOnlyList<string> Split(string? prompt)
    {
        var pieces = new List<string>();
        string held = string.Empty;
        foreach (string part in Ends.Split(prompt ?? string.Empty).Select(PackedMemories.OneLine).Where(part => part.Length > 0))
        {
            held = held.Length == 0 ? part : held + " " + part;
            if (Words(held) < LeastWords || Abbreviation.IsMatch(held))
                continue;
            pieces.AddRange(Questions(held).SelectMany(Shorter));
            held = string.Empty;
        }
        if (held.Length > 0)
        {
            if (pieces.Count == 0)
                pieces.Add(held);
            else
                pieces[^1] += " " + held;
        }
        while (pieces.Count > MostChunks)
        {
            int at = Enumerable.Range(0, pieces.Count - 1).MinBy(index => Words(pieces[index]) + Words(pieces[index + 1]));
            pieces[at] += " " + pieces[at + 1];
            pieces.RemoveAt(at + 1);
        }
        return pieces;
    }

    // Questions run together in one sentence, each on its own; one that asks one thing, an either or included, is left whole.
    private static List<string> Questions(string sentence)
    {
        var pieces = new List<string>();
        int start = 0;
        var cuts = Question.IsMatch(sentence) ? NextQuestion.Matches(sentence).ToList() : [];
        for (int at = 0; at < cuts.Count; at++)
        {
            int cut = cuts[at].Index + cuts[at].Length;
            string before = sentence[start..cut].Trim(), after = sentence[cut..(at + 1 < cuts.Count ? cuts[at + 1].Index : sentence.Length)];
            if (Words(before) < LeastWords || Words(after) < LeastWords || Leans.IsMatch(after))
                continue;
            pieces.Add(before);
            start = cut;
        }
        pieces.Add(sentence[start..].Trim());
        return pieces;
    }

    private static IEnumerable<string> Shorter(string sentence)
    {
        if (Words(sentence) <= MostWords)
            return [sentence];
        var cut = Joins.Matches(sentence)
            .Where(join => Words(sentence[..join.Index]) >= LeastWords && Words(sentence[(join.Index + join.Length)..]) >= LeastWords)
            .MinBy(join => Math.Abs(join.Index - sentence.Length / 2));
        return cut is null ? [sentence] : Shorter(sentence[..(cut.Index + cut.Length)].Trim()).Concat(Shorter(sentence[(cut.Index + cut.Length)..].Trim()));
    }

    // A question, or a request put as one: "what have I bought", "can you list them", "remind me of the other two".
    private static readonly Regex Requests = new(@"^(?:(?:and|but|so|then|also|okay|ok|hey|well|please|eve)\b,?\s+)*(?:list|name|count|remind|tell|show|give)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // The words that make its answer a count, a sum, an order or a list, each standing on several memories where another question's stands on one.
    private const string Number = @"(?:two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|1?\d)";
    private static readonly Regex Several = new(
        @"\bhow\s+(?:many|often)\b|\bhow\s+much\b.*\b(?:total|altogether|combined|in\s+all)\b"
        + @"|\b(?:what|which|in|the)\s+order\s+(?:of|did|do|does|were|was|are|is|have|has|I|we|they|from)\b"
        + @"|\b(?:which|what)\s+ones\b|\blist\s+(?:of\s+)?(?:all|every|each|the|my|our|your|them|out)\b|\b(?:list|name|count)\s+them\b"
        + $@"|\b(?:the|my|our|your|those|which|what)\s+(?:other\s+|last\s+|first\s+)?{Number}\s+(?!(?:am|pm|o['’]clock|year|month|week|day|hour|minute)s?\b)\p{{L}}+"
        + @"|\b(?:what|which|who)\b.*\ball\s+(?:of\s+)?(?:the|my|our|your)\b|\ball\s+(?:of\s+)?(?:the|my|our|your)\b.*\?",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    // Whether a chunk asks for a count, a sum, an order or a list. decision-a-question-for-several-things-gets-more-memories
    public static bool AsksForSeveral(string chunk)
        => (chunk.Contains('?', StringComparison.Ordinal) || Question.IsMatch(chunk) || Requests.IsMatch(chunk)) && Several.IsMatch(chunk);

    // Whether a chunk says a word, standing on its own, so each of the prompt's nouns and places counts only toward the chunk it was said in.
    public static bool Says(string chunk, string word)
        => word.Length > 0 && Regex.IsMatch(chunk, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(word)}(?![\p{{L}}\p{{N}}])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
}
