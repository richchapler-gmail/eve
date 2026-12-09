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
}
