using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Data;

// Whether the person said yes, in a chat, to the very words a prompt is to be given: eve's answer just before showed them and his own next words say yes. A plain
// test and no model's word; anything it can't tell waits for his press. decision-a-wording-settled-in-a-chat-is-saved-without-a-press
public static class ApprovedWording
{
    public const string QuoteField = "personSaid";

    // What opens the reason kept with a version their yes saved.
    public const string Lead = "You said: \"";

    // A yes given longer ago than this was to something else by now.
    public static readonly TimeSpan Oldest = TimeSpan.FromHours(1);
    // The answer before it may be a while older.
    private static readonly TimeSpan OldestShown = TimeSpan.FromHours(6);
    private const int MostTurns = 40;

    public sealed record Said(DateTimeOffset At, string Prompt, string Response);

    // The person's latest turns, and the prompts packed for them lately, since the turn that holds a yes is recorded only once it is answered.
    public static string Query(string person)
        => $"union ({EveTables.PackedPrompts} | where UserId == {KustoText.Quote(person)} and Created > ago({(int)Oldest.TotalMinutes}m) | top {MostTurns} by Created desc | project At = Created, Prompt, Response = '')"
            + $",\n({EveTables.Transcripts} | where Timestamp > ago({(int)OldestShown.TotalMinutes}m) and Role == '{TranscriptRoles.Exchange}' and {TranscriptUser.Is(KustoText.Quote(person))} and isnotempty(Prompt)"
            + $" | summarize arg_min(Timestamp, Prompt, Response) by ExchangeId | top {MostTurns} by Timestamp desc | project At = Timestamp, Prompt, Response)";

    public static IReadOnlyList<Said> Read(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => row.Time("At") is not null).Select(row => new Said(row.Time("At")!.Value, row.Text("Prompt") ?? "", row.Text("Response") ?? "")).ToList();

    // New words for a prompt that is there, and nothing else: that is all he was asked, q-05a3cb18ef.
    public static bool Covers(JsonObject body)
        => body[PromptTable.WordsField] is not null
            && new[] { PromptTable.NewNameField, PromptTable.VersionField, PromptTable.TierField, PromptTable.PositionField, PromptTable.ReadsField, PromptTable.SizeField, PromptTable.InUseField }.All(field => body[field] is null);

    public const string NotCovered = "A yes in a chat covers new words for a prompt eve has saved, and nothing else about it.";
    public const string NotFound = "The words quoted as the person's are not in anything they said in the last hour.";
    public const string NotAYes = "The words quoted as the person's do not plainly say yes.";
    public const string NotShown = "The answer just before the person's yes did not show these words. Show the new words, or each sentence that goes and each that comes, exactly, and let them say yes.";

    // Nothing when he said yes to these words, or why not.
    public static string Why(IReadOnlyList<Said> turns, string quote, string before, string after, DateTimeOffset now)
    {
        // A wording he typed is left out of what he said about it, since a prompt's own "never" is not his no.
        string wording = Plain(after).ToLowerInvariant();
        string About(string text) => wording.Length == 0 ? "" : Plain(text).ToLowerInvariant().Replace(wording, "", StringComparison.Ordinal).Trim();
        string said = About(quote);
        var holding = said.Any(char.IsLetter) ? turns.Where(turn => now - turn.At <= Oldest && Holds(About(turn.Prompt), said)).ToList() : [];
        if (holding.Count == 0)
            return NotFound;
        var yes = holding.Where(turn => IsYes(About(turn.Prompt), said)).ToList();
        return yes.Count == 0 ? NotAYes : yes.Any(turn => Shown(Before(turns, turn) + "\n" + turn.Prompt, before, after)) ? "" : NotShown;
    }

    // The answer that came just before a turn. The turn's own is left out, since it may already be recorded beside the prompt packed for it.
    private static string Before(IReadOnlyList<Said> turns, Said turn)
        => turns.Where(each => each.Response.Length > 0 && each.At < turn.At && Plain(each.Prompt) != Plain(turn.Prompt)).MaxBy(each => each.At)?.Response ?? "";

    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private static readonly Regex YesWords = new(@"\b(yes|yeah|yep|yup|sure|ok|okay|approved?|save|go ahead|go for it|do it|perfect|(looks|sounds) (good|great)|love it|use (it|that|this|those))\b", Options);
    // Anywhere in what he said, since a yes picked out of "yes, but wait" is not one. A yes missed costs one press.
    private static readonly Regex NoWords = new(@"\b(no|nope|not|never|cannot|wait|stop|hold (on|off|up)|unless|\w+n't|(do|ca|wo|is|does|did|should|would|are|was)nt)\b", Options);

    private static bool IsYes(string prompt, string said)
        => YesWords.IsMatch(said) && !NoWords.IsMatch(prompt) && Regex.Split(prompt, @"(?<=[.!?])\s").Any(sentence => !sentence.EndsWith('?') && Holds(sentence, said));

    // The new words whole, or, where the rest stands as it was and in its order, every sentence that goes and every one that comes.
    private static bool Shown(string seen, string before, string after)
    {
        string shown = Plain(seen);
        if (Holds(shown, Plain(after)))
            return true;
        var (gone, came) = PromptTable.Changes(before, after);
        return gone.Count + came.Count > 0 && PromptTable.Sentences(before).Except(gone, StringComparer.Ordinal).Any()
            && PromptTable.Sentences(before).Where(each => !gone.Contains(each)).SequenceEqual(PromptTable.Sentences(after).Where(each => !came.Contains(each)))
            && gone.Concat(came).All(sentence => Plain(sentence) is { Length: > 0 } plain && Holds(shown, plain));
    }

    // Held whole, and not as part of a longer word.
    private static bool Holds(string text, string part)
    {
        for (int at = text.IndexOf(part, StringComparison.Ordinal); part.Length > 0 && at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal))
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1]) || !char.IsLetterOrDigit(part[0]))
                && (at + part.Length == text.Length || !char.IsLetterOrDigit(text[at + part.Length]) || !char.IsLetterOrDigit(part[^1])))
                return true;
        return false;
    }

    // As it is read on a screen: spacing, the kind of quotation mark and a chat's own marks for bold, headings, quotes and code aside.
    private static string Plain(string text)
        => Regex.Replace(Regex.Replace(text.Replace('“', '"').Replace('”', '"').Replace('‘', '\'').Replace('’', '\''), "[*_`#>]", ""), @"\s+", " ").Trim();
}
