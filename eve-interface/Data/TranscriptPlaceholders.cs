using System.Linq;
namespace maas.Data;

// What a transcript section reads while it has no value, in plain words, so an empty box says what is happening instead of showing nothing.
public static class TranscriptPlaceholders
{
    public const string Summarizing = "summarizing";
    public const string NoSummary = "no summary made";

    // What was typed, then what was attached marked as such, so a picture-only turn is never a blank prompt.
    public const string AttachmentMark = "{attachment}";
    public static string Prompt(string typed, string pasted)
    {
        string said = typed.Trim(), attached = pasted.Trim();
        return attached.Length == 0 ? said : said.Length == 0 ? $"{AttachmentMark} {attached}" : $"{said}\n{AttachmentMark} {attached}";
    }

    // A side of the turn's summary: its words, else whether it is being made, was made with nothing in it, or has not run yet.
    public static string Summary(string half, bool summarized, bool summarizing) =>
        half.Length > 0 ? half : summarizing ? Summarizing : summarized ? NoSummary : TranscriptVectors.Pending;

    // A summary half's facts, one a line or set apart by " | ", each a pill.
    public static System.Collections.Generic.IReadOnlyList<string> SummaryFacts(string half)
        => (half ?? string.Empty).Split(['\n', '|'], System.StringSplitOptions.TrimEntries | System.StringSplitOptions.RemoveEmptyEntries)
            .Select(fact => fact.TrimStart('-', '*', '•', ' ')).Where(fact => fact.Length > 0).ToList();

    // An empty Packed Prompt says which way it is empty: the packer ran with nothing to add, or the turn was answered without one.
    public static string PackedPromptMissing(bool packerRan) => packerRan
        ? "empty: the packer ran and added nothing"
        : NotEnriched;

    // A turn with no Packed Prompt was answered without memory: the chat never called enrich_prompt, or its call failed, which Logs says under enrich.
    public const string NotEnriched = "Not Enriched: answered without memory, since enrich_prompt was not called for this turn or failed";

    // A turn whose report has no Not Sent half was packed before the scores were kept with it, or was never packed.
    public static string WhyPacked(bool hasPackedPrompt) => hasPackedPrompt
        ? "not kept: this turn was packed before its scores were kept"
        : "nothing packed, so nothing scored";

    // Why is one line atop the Scores: how memories were picked, since each memory's score is the Scores' own and the times are the chart's. When
    // nothing was packed it says why in words, from the nouns the recall looked for.
    public static string WhyBrief(string notSent)
    {
        string text = (notSent ?? string.Empty).Replace("\r\n", "\n");
        string[] sections = text.Split(PackedPromptReport.SectionRule);
        string why = sections[0].Trim('\n', ' ').Split("\n\n")[0].Trim();
        if (why != NothingPacked)
            return why;
        string? nouns = sections.Skip(1).SelectMany(section => section.Split('\n'))
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith(NounsLine, System.StringComparison.Ordinal))?[NounsLine.Length..].Trim();
        var named = (nouns ?? string.Empty).Split('|', System.StringSplitOptions.TrimEntries | System.StringSplitOptions.RemoveEmptyEntries);
        return named.Length == 0
            ? "Nothing was packed: the prompt named nothing to look for, and no memory of yours came close enough to it in meaning."
            : $"Nothing was packed: no memory of yours shares {Either(named)}, and none came close enough to the prompt in meaning.";
    }

    private const string NothingPacked = "Nothing was packed.";
    private const string NounsLine = "• nouns:";

    private static string Either(string[] words) => words.Length switch
    {
        1 => words[0],
        2 => $"{words[0]} or {words[1]}",
        _ => string.Join(", ", words[..^1]) + $" or {words[^1]}"
    };
}
