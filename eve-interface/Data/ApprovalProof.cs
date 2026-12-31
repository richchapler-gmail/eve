using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// What a line recording the owner's yes must hold for anybody to check it later: his words, the question they answered, and the turn that holds both.
// It counts without them, and he is never asked again for a missing one. decision-an-approval-says-what-it-is-missing-and-still-counts
public static class ApprovalProof
{
    public const string Words = "his words in quotation marks";
    public const string Question = "Question: the words he was asked, in quotation marks, or none when he asked for it himself";
    public const string Turn = "Turn: the id or the time of the turn that holds both";

    private const string Quoted = "[\"“][^\"”]*\\w[^\"”]*[\"”]";
    private static readonly Regex QuestionLabel = new($@"\bQuestion:\s*(none\b|{Quoted})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex WordsLabel = new($@"\bHis words:\s*{Quoted}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // A time holds a digit and so does every id, which tells either from a sentence that happens to open with the label.
    private static readonly Regex TurnLabel = new(@"\bTurn:\s*[\w-]*\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // The pieces a comment's approval lacks, none when it holds no approval. The turn is often recorded only after his yes is written down, so a
    // later note may add any of the three.
    public static IReadOnlyList<string> Missing(string? comment)
    {
        // His own press, and a yes taken from his words, already keep the question, his answer and the moment, so nothing is owed.
        if (!QueueTable.CarriesApproval(comment) || comment!.StartsWith(QueueTable.PressedYesPrefix, StringComparison.OrdinalIgnoreCase) || comment.StartsWith(QueueTable.FromWordsPrefix, StringComparison.OrdinalIgnoreCase))
            return [];
        // His own words stand in the line itself, before the question's, or a question alone would pass for both.
        string line = comment.Split('\n', 2)[0];
        int question = line.IndexOf("Question:", StringComparison.OrdinalIgnoreCase);
        bool words = Regex.IsMatch(question < 0 ? line : line[..question], Quoted) || WordsLabel.IsMatch(comment);
        return new[] { (Words, words), (Question, QuestionLabel.IsMatch(comment)), (Turn, TurnLabel.IsMatch(comment)) }
            .Where(piece => !piece.Item2).Select(piece => piece.Item1).ToList();
    }

    // What the one who saved it is told, or null when nothing is missing.
    public static string? Reminder(string? comment)
        => Missing(comment) is { Count: > 0 } missing
            ? $"Saved, and it counts as approved. Missing, so nobody can check it later: {string.Join("; ", missing)}. Add what you know with addComment, and never ask him again for it."
            : null;
}
