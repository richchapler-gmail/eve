using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace maas.Data;

// One question for the chunking model: the instruction, and the words it is asked about.
public sealed record ChunkQuestion(string Instruction, string Prompt);

// Which words a turn's questions are asked in: those every live turn is chunked with, or those being tried beside them.
public enum ChunkWording { Live, Proposed }

// The questions one turn is asked, its two sides and its restatement, built here alone, so embed_turn and compare_chunking_models ask the same ones.
public static class ChunkQuestions
{
    public const string Eve = "Eve";

    // A turn as it is asked about: who said it, what they typed and attached, the answer, and the exchanges just before it.
    public sealed record Turn(string Person, string Said, string Response, IReadOnlyList<ChunkRechunking.PriorTurn> Before);

    // What the person said, a piece at a time; none when it says nothing worth a model call.
    public static IReadOnlyList<ChunkQuestion> OfPerson(Turn turn, ChunkWording wording = ChunkWording.Live)
        => string.IsNullOrWhiteSpace(turn.Said) || TurnSummary.HoldsNothing(turn.Said) ? []
            : wording == ChunkWording.Live
                ? TurnSummary.Prompts(turn.Said, turn.Person)
                    .Select(piece => new ChunkQuestion(TurnSummary.Instruction, ChunkPadding.Padded(piece, ChunkPadding.Block(turn.Before), saidByPerson: true))).ToArray()
                : TurnSummary.Pieces(turn.Said)
                    .Select(piece => new ChunkQuestion(Instruction, ChunkPadding.Padded(Spoken(piece, Name(turn), Eve), Before(turn, answering: false), saidByPerson: true))).ToArray();

    // What eve answered. Asked in the proposed words, she reads what she was answering, or "Nope" has nothing to say no to.
    public static IReadOnlyList<ChunkQuestion> OfAnswer(Turn turn, ChunkWording wording = ChunkWording.Live)
        => string.IsNullOrWhiteSpace(turn.Response) ? []
            : wording == ChunkWording.Live
                ? TurnSummary.Prompts(turn.Response, TurnSummary.AnswerSpeaker)
                    .Select(piece => new ChunkQuestion(TurnSummary.Instruction, ChunkPadding.Padded(piece, ChunkPadding.Block(turn.Before)))).ToArray()
                : TurnSummary.Pieces(turn.Response)
                    .Select(piece => new ChunkQuestion(Instruction, ChunkPadding.Padded(Spoken(piece, Eve, Name(turn)), Before(turn, answering: true)))).ToArray();

    // The whole turn in one line; none when neither side said anything.
    public static ChunkQuestion? Restatement(Turn turn, ChunkWording wording = ChunkWording.Live)
        => string.IsNullOrWhiteSpace(turn.Said) && string.IsNullOrWhiteSpace(turn.Response) ? null
            : wording == ChunkWording.Live
                ? new ChunkQuestion(TurnSummary.RestateInstruction, ChunkPadding.Padded(TurnSummary.RestatePrompt(turn.Said, turn.Response, turn.Person), ChunkPadding.Block(turn.Before)))
                : new ChunkQuestion(RestateInstruction, ChunkPadding.Padded($"{Name(turn)} said:\n{turn.Said.Trim()}\n\n{Eve} answered:\n{turn.Response.Trim()}", Before(turn, answering: false)));

    private static string Name(Turn turn) => turn.Person.Trim() is { Length: > 0 } name ? name : "The person";

    private static string Spoken(string words, string speaker, string listener) => $"Speaking: {speaker}\nSpeaking to: {listener}\n{words}";

    // What was said before, each line under its speaker's own name, since a label such as "person" was copied into what was kept.
    private static string Before(Turn turn, bool answering)
    {
        var lines = new StringBuilder();
        void Line(string speaker, string words)
        {
            if (words.Trim().Length > 0)
                lines.Append("  ").Append(speaker).Append(": ").Append(ChunkRechunking.Cut(words)).Append('\n');
        }
        foreach (var said in turn.Before.OrderBy(said => said.Said))
        {
            Line(Name(turn), said.Prompt);
            Line(Eve, said.Response);
        }
        if (answering)
            Line(Name(turn), turn.Said);
        return lines.Length == 0 ? string.Empty : $"{ChunkPadding.Heading}\n{lines}\n";
    }

    // Who is speaking, to whom, and what the attachment mark is: what the live words leave the model to guess.
    private const string WhoIsWho =
        "I, me and my are the one speaking; you and your are the one spoken to; we and us are both of them, unless the words say otherwise. Write each by " +
        "name, never as \"the speaker\", \"the answer\", \"the user\" or \"the person\". Anyone else goes by the name the text, or what was said before it, " +
        "gives them. Where neither names them, say it as loosely as it was said, such as \"somebody\", and never guess a name. " +
        "What follows " + TranscriptPlaceholders.AttachmentMark + " is a picture or a file sent with the words, and \"this\" or \"that\" said beside it usually means it. ";

    // The live instruction with the guesses taken out; tried beside it by compare_chunking_models, and asked of no live turn.
    public const string Instruction =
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
        "\"Alex was asked to press Run\", never \"" + Eve + " will press Run\". When " + Eve + " is speaking, write what she says is so as the claim " +
        "itself, without \"" + Eve + " says\": \"The treebank is about 250,000 words of web text\"; what she did, thinks, wants or means to do begins with her name. " +
        TurnSummary.NamesEveryThing + "Leave out greetings, filler and anything general. Write nothing else. If the text holds nothing worth keeping, answer " + TurnSummary.NoFacts + ".";

    public const string RestateInstruction =
        "The text is one turn of a conversation: what one person said, then what " + Eve + " answered. " + WhoIsWho +
        "Restate the whole turn in one plain line of this " +
        "shape: \"Asked: <what was asked or said, in the fewest words, beginning with who said it>. Answered: <what the answer held, its names, numbers, places and " +
        "dates>.\" Say what the answer held without \"" + Eve + " says\". Say the same thing the same way each time, so the same question asked again " +
        "reads alike. " + TurnSummary.NamesEveryThing + "No formatting, no lists, no filler and nothing about how the answer was made. Write nothing else. If the turn holds nothing " +
        "worth keeping, answer " + TurnSummary.NoFacts + ".";
}
