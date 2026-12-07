using System;
using System.Collections.Generic;
using System.Linq;

namespace eve.Data;

// A speaker's words boiled down to the facts a later question might ask about, so recall matches nouns, names, places and dates without the
// filler around them. embed_turn asks for one per speaker as a turn lands. eve-documentation/DECISIONS.md#decision-recall-is-moving-to-four-lanes-built-when-first-used
public static class TurnSummary
{
    // Sonnet.
    public const string Model = "claude-sonnet-5-5";

    // The Costs row's Caller, so what summaries spend is read apart from what the answers spent.
    public const string Caller = "summarize";

    // Chunks are made with no cap: a long side is summarized a piece at a time, each piece short enough that its chunks fit this output.
    public const int MaxTokens = 4096;

    // The longest piece asked about at once; a side longer than this is split at a line or a space, never cut.
    public const int PieceLength = 6_000;

    // What the model answers when the words hold no fact; read as no summary.
    public const string NoFacts = "NONE";

    // The first line says who spoke, so each fact names whom it is about, and what a person thinks or wants is a fact about them; the day is kept
    // beside each fact, not in it. eve-documentation/DECISIONS.md#decision-recall-packs-chunks-and-falls-back-to-turns
    public const string Instruction =
        "The first line says who is speaking. Break the rest of the text into its salient chunks, one per line, each a short plain sentence: the nouns, " +
        "proper nouns, places, dates and numbers a later question might ask about, in the speaker's own words for names. Name the person each chunk " +
        "is about, the speaker by their name and never as \"the speaker\" or \"the user\", and anyone else by the name the text gives them. " +
        "Begin each line with its kind and a colon: fact for something that is so, opinion for something someone thinks, preference for something " +
        "someone likes or wants, plan for something someone means to do; such as \"opinion: Alex thinks the answers would be easier to see in bold\". " +
        "Leave out greetings, filler and anything general. Write nothing else. If the text holds nothing worth keeping, answer " + NoFacts + ".";

    // The words to summarize, after a line naming who said them.
    public static string Prompt(string text, string speaker = "")
    {
        string said = (text ?? string.Empty).Trim();
        return speaker.Trim().Length == 0 ? said : $"Speaking: {speaker.Trim()}\n{said}";
    }

    // Every piece of a side to summarize, each a prompt of its own naming who spoke, together the whole text.
    public static IReadOnlyList<string> Prompts(string text, string speaker = "")
        => Pieces(text).Select(piece => Prompt(piece, speaker)).ToArray();

    // The text in pieces of at most PieceLength, each ending at the last line break, or failing that the last space, inside the length.
    public static IReadOnlyList<string> Pieces(string text)
    {
        string rest = (text ?? string.Empty).Trim();
        var pieces = new List<string>();
        while (rest.Length > PieceLength)
        {
            int cut = rest.LastIndexOf('\n', PieceLength);
            if (cut <= 0)
                cut = rest.LastIndexOf(' ', PieceLength);
            if (cut <= 0)
                cut = PieceLength;
            pieces.Add(rest[..cut].Trim());
            rest = rest[cut..].Trim();
        }
        if (rest.Length > 0)
            pieces.Add(rest);
        return pieces;
    }

    // The model's reply as the summary kept: its facts one to a line, a heading line such as "Salient facts:" left out, and empty when it found no fact.
    public static string Clean(string? reply)
    {
        string said = (reply ?? string.Empty).Trim();
        return string.Equals(said, NoFacts, StringComparison.OrdinalIgnoreCase) || string.Equals(said, NoFacts + ".", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : string.Join("\n", Chunks.Of(said));
    }
}

// The four texts a turn is matched by, as the screen names them, and the Author each is found under in TranscriptEntities: what a turn is, a Prompt
// and its Response, not how a benchmark casts its speakers.
public static class TranscriptLanes
{
    // A summary's facts, one to a line as the model writes them, on one line set apart by pipes, wherever a summary is shown.
    public static string OneLine(string summary)
        => string.Join(" | ", Chunks.Of(summary));

    public const string Prompt = "Prompt";
    public const string Response = "Response";
    public const string PromptSummary = "Prompt Summary";
    public const string ResponseSummary = "Response Summary";

    // The Author values TranscriptEntities keeps; User and Eve are the raw words as they always were.
    public const string UserAuthor = "User";
    public const string EveAuthor = "Eve";
    public const string UserSummaryAuthor = "UserSummary";
    public const string EveSummaryAuthor = "EveSummary";

    // An Author as the screen names its lane.
    public static string Of(string? author) => author switch
    {
        UserAuthor => Prompt,
        EveAuthor => Response,
        UserSummaryAuthor => PromptSummary,
        EveSummaryAuthor => ResponseSummary,
        _ => string.Empty,
    };

    // The KQL that names a row's lane from its Author, the same mapping as Of.
    public static string LaneKql(string authorColumn)
        => $"case({authorColumn} == \"{UserAuthor}\", \"{Prompt}\", {authorColumn} == \"{UserSummaryAuthor}\", \"{PromptSummary}\", "
            + $"{authorColumn} == \"{EveAuthor}\", \"{Response}\", {authorColumn} == \"{EveSummaryAuthor}\", \"{ResponseSummary}\", \"\")";
}
