using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// A speaker's words boiled down to the facts a later question might ask about, so recall matches nouns, names, places and dates without the
// filler around them. embed_turn asks for one per speaker as a turn lands. decision-recall-is-moving-to-four-lanes-built-when-first-used
public static class TurnSummary
{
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

    // The first line says who spoke, so each fact names whom it is about; the day is kept beside the chunk, never in its words. decision-a-chunk-holds-no-date
    // A line read alone, as recall reads it, has nothing before it for "it" or "agreed" to point back to, so every thing is named outright.
    public const string NamesEveryThing =
        "Never stand a pronoun such as it, this, that, they or them in for a thing; name the thing every time, so each line reads alone: " +
        "\"Alex thinks the Purge page should be named Governance\", never \"Alex thinks it should be Governance\". " +
        "A reply word such as agreed, yes, okay or no says what it answers: \"agreed the page should be named Governance\", never \"Agreed\" alone. ";

    // Who is speaking, to whom, and what the attachment mark is: said outright, or the model guesses and a line names nobody.
    private const string WhoIsWho =
        "I, me and my are the one speaking; you and your are the one spoken to; we and us are both of them, unless the words say otherwise. Write each by " +
        "name, never as \"the speaker\", \"the answer\", \"the user\" or \"the person\". Anyone else goes by the name the text, or what was said before it, " +
        "gives them. Where neither names them, say it as loosely as it was said, such as \"somebody\", and never guess a name. " +
        "What follows " + TranscriptPlaceholders.AttachmentMark + " is a picture or a file sent with the words, and \"this\" or \"that\" said beside it usually means it. ";

    // The chunk prompt: best effort, a joke kept as one since it was said, judged by whether recall finds the turn. decision-a-chunk-leads-back-to-what-was-said
    public static ModelPrompt Instruction { get; } = new("Real-Time Chunk", "Breaks one side of a turn into short memories.", JobModels.Chunk,
        "The line \"Speaking:\" says who is speaking, and \"Speaking to:\" who they are talking to. " + WhoIsWho +
        "Break the rest of the text into its salient chunks, one per line, each a short plain sentence that says what the speaker meant: the nouns, " +
        "proper nouns, places, dates and numbers a later question might ask about, in the speaker's own words for names. " +
        "Each line is one thing: one who, one verb and one what, so a sentence joined by and, but, so or because is two lines. A fact begins with the " +
        "speaker's name and says: \"fact: Alex says there is a squirrel in the backyard\" and \"fact: Alex says the squirrel teases " +
        "Blu\", never \"fact: A squirrel is in the backyard and teases Blu\". " +
        "Begin each line with its kind and a colon: fact for something that is so, opinion for something someone thinks, preference for something " +
        "someone likes or wants, plan for something someone means to do, question for something someone asked, joke for something said only to be funny; such as \"opinion: Alex thinks the " +
        "answers would be easier to see in bold\" or \"question: Alex asked whether instructions should come before the prompt\". " +
        "A joke is teasing, sarcasm, a made-up picture or an exaggeration nobody means as true, and is marked so later nobody takes it for a fact: \"joke: Alex says " +
        "the cat has fired the mailman\". A true thing told in a funny way is two lines, the true thing with its own kind and the joke with its. When a line " +
        "may be meant, it is not a joke. " +
        "Write no date or time into a chunk unless the text itself names one: \"Alex was working through a checklist\", never " +
        "\"On 2026-12-07 Alex was working through a checklist\". Something one speaker asks or tells another to do is the other's to do: " +
        "\"Alex was asked to press Run\", never \"" + ChunkQuestions.Eve + " will press Run\". When " + ChunkQuestions.Eve + " is speaking, write what she says is so as the claim " +
        "itself, without \"" + ChunkQuestions.Eve + " says\": \"The treebank is about 250,000 words of web text\"; what she did, thinks, wants or means to do begins with her name. " +
        NamesEveryThing + "Leave out greetings, filler and anything general. Write nothing else. If the text holds nothing worth keeping, answer " + NoFacts + ".")
    {
        Also = ["Says what kind each one is, such as an opinion, a plan or a joke."],
        NeedsWords = [.. ChunkKinds.All.Where(kind => kind != ChunkKinds.Summary && !ChunkKinds.NotMeant.Contains(kind)), NoFacts],
        BeforeSaving = "The next evaluation reads its whole history again with the new words, about $2 for PerLTQA, and its score can't be compared with the ones before.",
        Caller = Caller,
    };

    // The whole turn, both sides, restated in one line of the same shape every time, so the same question asked again is said the same way.
    // decision-every-turn-is-restated-as-one-summary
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
        // A reply that took itself back holds two restatements in one; the last is the one it settled on.
        int asked = Chunks.IsSelfTalk(said) ? said.LastIndexOf("Asked:", StringComparison.Ordinal) : said.IndexOf("Asked:", StringComparison.Ordinal);
        if (asked > 0)
            said = said[asked..];
        return said.Length == 0 || string.Equals(said.TrimEnd('.'), NoFacts, StringComparison.OrdinalIgnoreCase) ? string.Empty : said;
    }

    // The name a person's own turns last recorded, for a turn through MCP, which carries only who they are, not what they are called.
    public static string PersonNameQuery(string userId)
        => string.Join("\n",
            $"{EveTables.Transcripts}",
            $"| where {TranscriptUser.Is(KustoText.Quote(userId))} and isnotempty(tostring(Payload.UserDisplayName))",
            "| top 1 by Timestamp desc",
            "| project Name = tostring(Payload.UserDisplayName)");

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
    // no fact. decision-a-turn-worth-nothing-is-skipped-without-a-model-call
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
