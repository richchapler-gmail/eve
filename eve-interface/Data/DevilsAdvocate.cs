using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace maas.Data;

// The devil's advocate's verdict on one question: whether its expected answer is stated in the history it is asked against, only inferred from
// it, or not there at all, why, and the turns it rests on.
public sealed record DevilsAdvocateVerdict(string Label, string Verdict, string Because, string Turns);

// The devil's advocate: one call, on the question Worst Response picked and its haystack alone; information for the owner, never a contest by
// itself. eve-documentation/DECISIONS.md#decision-the-devils-advocate-judges-the-worst-responses-question
public static class DevilsAdvocate
{
    public const string Caller = "devils-advocate";
    public const int MaxTokens = 500;

    // The verdict in a few words a reader takes at a glance: sound when the history states the expected answer, so a question with nothing wrong
    // says so rather than reading as one more finding.
    public static string Summary(string verdict) => verdict switch
    {
        Stated => "sound: the history states the expected answer",
        Inferred => "doubtful: the expected answer is only inferred from the history",
        Unsupported => "unsound: the history does not support the expected answer",
        _ => "unclear: no verdict could be read"
    };

    public const string Stated = "stated";
    public const string Inferred = "inferred";
    public const string Unsupported = "unsupported";

    public const string Instruction =
        "You check a memory benchmark's question, not anyone's answer to it. You are given the question, the answer the benchmark expects, and every " +
        "session of the chat history the question is asked against, each turn numbered. Decide whether the history supports the expected answer: " +
        "stated, when a turn says it in so many words; inferred, when it follows only by reading past what was said, such as a plan taken as done or a " +
        "count added across turns; unsupported, when nothing in the history leads to it. Read as a careful skeptic: a decision, a plan or a question " +
        "about doing something is not the thing done. Reply in these lines and nothing else. " +
        "\"Verdict: \" then stated, inferred or unsupported. " +
        "\"Because: \" then one plain sentence on why. " +
        "\"Turns: \" then each turn the expected answer rests on as session and turn, such as S2 T1, with at most twelve of its words in quotes, " +
        "separated by semicolons, or none.";

    // The question, its expected answer and every session's turns, numbered, so the reply can name the turns it rests on.
    public static string BuildPrompt(string question, string expected, IReadOnlyList<IReadOnlyList<string>> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var text = new StringBuilder();
        text.Append("Question: ").AppendLine(question);
        text.Append("Expected answer: ").AppendLine(expected);
        for (int session = 0; session < sessions.Count; session++)
        {
            text.AppendLine().Append("Session ").Append((session + 1).ToString(CultureInfo.InvariantCulture)).AppendLine(":");
            for (int turn = 0; turn < sessions[session].Count; turn++)
                text.Append("T").Append((turn + 1).ToString(CultureInfo.InvariantCulture)).Append(' ').AppendLine(sessions[session][turn]);
        }
        return text.ToString();
    }

    // The three lines read back; a reply in any other shape is kept whole as its reason, with no verdict to act on.
    public static DevilsAdvocateVerdict Parse(string label, string? reply)
    {
        string text = (reply ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal).Trim();
        string Line(string name) => Regex.Match(text, $@"^\s*\**{name}\**\s*:\s*(?<line>.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase) is { Success: true } found
            ? found.Groups["line"].Value.Trim().Replace("**", string.Empty, StringComparison.Ordinal)
            : string.Empty;
        string verdict = Line("Verdict").ToLowerInvariant().Trim('.', ' ');
        verdict = new[] { Stated, Inferred, Unsupported }.FirstOrDefault(word => verdict.StartsWith(word, StringComparison.Ordinal)) ?? string.Empty;
        string because = Line("Because");
        string turns = Line("Turns");
        return verdict.Length == 0
            ? new DevilsAdvocateVerdict(label, string.Empty, text, string.Empty)
            : new DevilsAdvocateVerdict(label, verdict, because, string.Equals(turns, "none", StringComparison.OrdinalIgnoreCase) ? string.Empty : turns);
    }
}
