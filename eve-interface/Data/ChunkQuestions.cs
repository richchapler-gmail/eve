using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace maas.Data;

// One question for the chunking model: the instruction, and the words it is asked about.
public sealed record ChunkQuestion(string Instruction, string Prompt);

// The questions one turn is asked, its two sides and its restatement, built here alone, so embed_turn and compare_chunking_models ask the same ones.
// decision-the-chunker-is-told-who-speaks-to-whom
public static class ChunkQuestions
{
    public const string Eve = "Eve";
    // Enough of her own last answer to name what "she" or "it" was; shown 600, she kept its lines again as if said now, and shown none she lost the names.
    public const int MostOwnWordsBefore = 200;

    // A turn as it is asked about: who said it, what they typed and attached, the answer, and the exchanges just before it.
    public sealed record Turn(string Person, string Said, string Response, IReadOnlyList<ChunkRechunking.PriorTurn> Before)
    {
        // The chunk prompt's words in force, read once a turn, so both its sides are asked by the same ones.
        public string Instruction { get; init; } = TurnSummary.Instruction;

        // How much of her own earlier answers eve's side is shown. The person's side always sees them whole, since his yes is to what she said.
        public int OwnWordsBefore { get; init; } = MostOwnWordsBefore;
    }

    // What the person said, a piece at a time; none when it says nothing worth a model call.
    public static IReadOnlyList<ChunkQuestion> OfPerson(Turn turn)
        => string.IsNullOrWhiteSpace(turn.Said) || TurnSummary.HoldsNothing(turn.Said) ? []
            : TurnSummary.Pieces(turn.Said)
                .Select(piece => new ChunkQuestion(turn.Instruction, ChunkPadding.Padded(Spoken(piece, Name(turn), Eve), Before(turn, answering: false), saidByPerson: true))).ToArray();

    // What eve answered, asked with what she was answering before it, or "Nope" has nothing to say no to.
    public static IReadOnlyList<ChunkQuestion> OfAnswer(Turn turn)
        => string.IsNullOrWhiteSpace(turn.Response) ? []
            : TurnSummary.Pieces(turn.Response)
                .Select(piece => new ChunkQuestion(turn.Instruction, ChunkPadding.Padded(Spoken(piece, Eve, Name(turn)), Before(turn, answering: true)))).ToArray();

    // The whole turn in one line; none when neither side said anything.
    public static ChunkQuestion? Restatement(Turn turn)
        => string.IsNullOrWhiteSpace(turn.Said) && string.IsNullOrWhiteSpace(turn.Response) ? null
            : new ChunkQuestion(TurnSummary.RestateInstruction, ChunkPadding.Padded(TurnSummary.RestatePrompt(turn.Said, turn.Response, turn.Person), Before(turn, answering: false)));

    private static string Name(Turn turn) => turn.Person.Trim() is { Length: > 0 } name ? name : "The person";

    private static string Spoken(string words, string speaker, string listener) => $"Speaking: {speaker}\nSpeaking to: {listener}\n{words}";

    // What was said before, each line under its speaker's own name, since a label such as "person" was copied into what was kept.
    private static string Before(Turn turn, bool answering)
    {
        var lines = new StringBuilder();
        void Line(string speaker, string words, int most = ChunkRechunking.MostCharactersPerTurn)
        {
            if (most > 0 && words.Trim().Length > 0)
                lines.Append("  ").Append(speaker).Append(": ").Append(ChunkRechunking.Cut(words, most)).Append('\n');
        }
        foreach (var said in turn.Before.OrderBy(said => said.Said))
        {
            Line(Name(turn), said.Prompt);
            Line(Eve, said.Response, answering ? turn.OwnWordsBefore : ChunkRechunking.MostCharactersPerTurn);
        }
        if (answering)
            Line(Name(turn), turn.Said);
        return lines.Length == 0 ? string.Empty : $"{ChunkPadding.Heading}\n{lines}\n";
    }
}
