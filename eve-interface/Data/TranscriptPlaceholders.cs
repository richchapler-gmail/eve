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

    // An empty Packed Prompt says which way it is empty: the packer ran with nothing to add, or no packed prompt reached the record.
    public static string PackedPromptMissing(bool packerRan) => packerRan
        ? "empty: the packer ran and added nothing"
        : "none saved: enrich_prompt did not run for this turn or did not finish";

    // A turn whose report has no Not Sent half was packed before the scores were kept with it, or was never packed.
    public static string WhyPacked(bool hasPackedPrompt) => hasPackedPrompt
        ? "not kept: this turn was packed before its scores were kept"
        : "nothing packed, so nothing scored";

    // Why holds only why: the times are the chart's beside it, and the nouns, turns and vector are the Entities row's and the Scores'. When nothing
    // was packed it says why in words, from the nouns the recall looked for.
    public static string WhyOnly(string notSent)
    {
        string text = (notSent ?? string.Empty).Replace("\r\n", "\n");
        string[] sections = text.Split(PackedPromptReport.SectionRule);
        string why = sections[0].Trim('\n', ' ');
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
