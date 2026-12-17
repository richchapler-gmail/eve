using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// A speaker's words boiled down to the facts a later question might ask about, so recall matches nouns, names, places and dates without the
// filler around them. embed_turn asks for one per speaker as a turn lands. eve-documentation/DECISIONS.md#decision-recall-is-moving-to-four-lanes-built-when-first-used
public static class TurnSummary
{
    // The models each job runs on when the function app has no setting naming one; deploy-manifest.json's summaryFamilies is what Deploy All
    // writes. eve-documentation/DECISIONS.md#decision-restatements-run-on-haiku-and-chunks-on-sonnet
    public const string SummarizeModel = "claude-sonnet-5-5";
    public const string RestateModel = "claude-haiku-5-5";

    // Each job's Costs row Caller, so what chunking and restating spend, and on which model, read apart from each other and from the answers.
    public const string Caller = "summarize";
    public const string RestateCaller = "restate";

    public static bool IsRestate(string? instruction) => string.Equals(instruction, RestateInstruction, StringComparison.Ordinal);

    public static string CallerFor(string? instruction) => IsRestate(instruction) ? RestateCaller : Caller;

    // Chunks are made with no cap: a long side is summarized a piece at a time, each piece short enough that its chunks fit this output.
    public const int MaxTokens = 4096;

    // The longest piece asked about at once; a side longer than this is split at a line or a space, never cut.
    public const int PieceLength = 6_000;

    // What the model answers when the words hold no fact; read as no summary.
    public const string NoFacts = "NONE";

    // The first line says who spoke, so each fact names whom it is about; the day is kept beside the chunk, never in its words. eve-documentation/DECISIONS.md#decision-a-chunk-holds-no-date
    // A line read alone, as recall reads it, has nothing before it for "it" or "agreed" to point back to, so every thing is named outright.
    public const string NamesEveryThing =
        "Never stand a pronoun such as it, this, that, they or them in for a thing; name the thing every time, so each line reads alone: " +
        "\"Alex thinks the Purge page should be named Governance\", never \"Alex thinks it should be Governance\". " +
        "A reply word such as agreed, yes, okay or no says what it answers: \"agreed the page should be named Governance\", never \"Agreed\" alone. ";

    public const string Instruction =
        "A line \"Speaking:\" says who is speaking. Break the rest of the text into its salient chunks, one per line, each a short plain sentence: the nouns, " +
        "proper nouns, places, dates and numbers a later question might ask about, in the speaker's own words for names. Name the person each chunk " +
        "is about, the speaker by their name and never as \"the speaker\" or \"the user\", and anyone else by the name the text gives them. " +
        "Each line is one thing: one who, one verb and one what, so a sentence joined by and, but, so or because is two lines. A fact from a named " +
        "speaker begins with their name and says: \"fact: Alex says there is a squirrel in the backyard\" and \"fact: Alex says the squirrel teases " +
        "Blu\", never \"fact: A squirrel is in the backyard and teases Blu\". " +
        "Begin each line with its kind and a colon: fact for something that is so, opinion for something someone thinks, preference for something " +
        "someone likes or wants, plan for something someone means to do, question for something someone asked; such as \"opinion: Alex thinks the " +
        "answers would be easier to see in bold\" or \"question: Alex asked whether instructions should come before the prompt\". " +
        "Write no date or time into a chunk unless the text itself names one: \"Alex was working through a checklist\", never " +
        "\"On 2026-12-07 Alex was working through a checklist\". Something one speaker asks or tells another to do is the other's to do: " +
        "\"Alex was asked to press Run\", never \"eve will press Run\". When the speaker is \"" + AnswerSpeaker + "\", write each chunk as the claim " +
        "itself, without saying who made it: \"The treebank is about 250,000 words of web text\". " +
        NamesEveryThing + "Leave out greetings, filler and anything general. Write nothing else. If the text holds nothing worth keeping, answer " + NoFacts + ".";

    // The whole turn, both sides, restated in one line of the same shape every time, so the same question asked again is said the same way.
    // eve-documentation/DECISIONS.md#decision-every-turn-is-restated-as-one-summary
    public const string RestateInstruction =
        "The text is one turn of a conversation: what a person asked or said, then the answer. Restate the whole turn in one plain line of this " +
        "shape: \"Asked: <what the person asked or said, in the fewest words>. Answered: <what the answer held, its names, numbers, places and " +
        "dates>.\" Name the person by the name given, and say what the answer held without saying who gave it. Say the same thing the same way each time, so the same question asked again " +
        "reads alike. " + NamesEveryThing + "No formatting, no lists, no filler and nothing about how the answer was made. Write nothing else. If the turn holds nothing " +
        "worth keeping, answer " + NoFacts + ".";

    // The turn to restate: who asked and what, then eve's answer.
    public static string RestatePrompt(string prompt, string response, string person = "")
        => $"{(person.Trim().Length > 0 ? person.Trim() : "The person")} said:\n{(prompt ?? string.Empty).Trim()}\n\nThe answer:\n{(response ?? string.Empty).Trim()}";

    // The model's restatement as the summary chunk: one line from its "Asked:" on, so second thoughts written before it are never kept as memory.
    public static string Restatement(string? reply)
    {
        string said = string.Join(' ', (reply ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim('"').Trim();
        int asked = said.IndexOf("Asked:", StringComparison.Ordinal);
        if (asked > 0)
            said = said[asked..];
        return said.Length == 0 || string.Equals(said.TrimEnd('.'), NoFacts, StringComparison.OrdinalIgnoreCase) ? string.Empty : said;
    }

    // A summary's two halves, what was asked and what was answered, each without its label, so each shows under its own side; a summary not in
    // that shape is all Asked.
    public static (string Asked, string Answered) Halves(string? summary)
    {
        string said = (summary ?? string.Empty).Trim();
        int answered = said.IndexOf("Answered:", StringComparison.Ordinal);
        string asked = (answered < 0 ? said : said[..answered]).Trim();
        if (asked.StartsWith("Asked:", StringComparison.Ordinal))
            asked = asked["Asked:".Length..].Trim();
        return (asked, answered < 0 ? string.Empty : said[(answered + "Answered:".Length)..].Trim());
    }

    // The answer's side is said as the answer, not as eve: a model wrote it, and its chunks are claims, not someone's words.
    public const string AnswerSpeaker = "the answer";

    // The name a person's own turns last recorded, for a turn through MCP, which carries only who they are, not what they are called.
    public static string PersonNameQuery(string userId)
        => string.Join("\n",
            $"{EveTables.Transcripts}",
            $"| where {TranscriptUser.Is(KustoText.Quote(userId))} and isnotempty(tostring(Payload.UserDisplayName))",
            "| top 1 by Timestamp desc",
            "| project Name = tostring(Payload.UserDisplayName)");

    // The words to summarize, after a line naming who said them and one saying the day, so a chunk is dated where it says when.
    public static string Prompt(string text, string speaker = "", string day = "")
    {
        string said = (text ?? string.Empty).Trim();
        string head = (speaker.Trim().Length > 0 ? $"Speaking: {speaker.Trim()}\n" : string.Empty) + (day.Trim().Length > 0 ? $"On: {day.Trim()}\n" : string.Empty);
        return head + said;
    }

    // Every piece of a side to summarize, each a prompt of its own naming who spoke and when, together the whole text.
    public static IReadOnlyList<string> Prompts(string text, string speaker = "", string day = "")
        => Pieces(text).Select(piece => Prompt(piece, speaker, day)).ToArray();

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

    // Words that say nothing alone, an acknowledgement or a go-ahead; a side made only of them is not summarized, so no model is paid to find
    // no fact. eve-documentation/DECISIONS.md#decision-a-turn-worth-nothing-is-skipped-without-a-model-call
    private static readonly HashSet<string> WorthNothing = new(StringComparer.OrdinalIgnoreCase)
    {
        "ok", "okay", "k", "kk", "thanks", "thank", "you", "thx", "ty", "yes", "yeah", "yep", "yup", "no", "nope", "sure", "cool", "great", "nice",
        "good", "fine", "got", "it", "gotcha", "alright", "right", "go", "mbg", "hmm", "mhm", "lol", "agreed", "perfect", "awesome"
    };

    public static bool HoldsNothing(string? text)
    {
        var words = System.Text.RegularExpressions.Regex.Matches(text ?? string.Empty, @"[\p{L}\p{N}']+").Select(match => match.Value).ToArray();
        return words.Length is > 0 and <= 4 && words.All(WorthNothing.Contains);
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
    // The turn's restatement, both sides in one line, filed at Position 0 beside the person's chunks.
    public const string TurnSummaryAuthor = "TurnSummary";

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
