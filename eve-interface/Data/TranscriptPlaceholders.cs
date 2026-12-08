namespace eve.Data;

// What a transcript section reads while it has no value, in plain words, so an empty box says what is happening instead of showing nothing.
public static class TranscriptPlaceholders
{
    public const string Summarizing = "summarizing";
    public const string NoSummary = "no summary made";

    // A side of the turn's summary: its words, else whether it is being made, was made with nothing in it, or has not run yet.
    public static string Summary(string half, bool summarized, bool summarizing) =>
        half.Length > 0 ? half : summarizing ? Summarizing : summarized ? NoSummary : TranscriptVectors.Pending;

    // An empty Packed Prompt says which way it is empty: the packer ran with nothing to add, or no packed prompt reached the record.
    public static string PackedPromptMissing(bool packerRan) => packerRan
        ? "empty: the packer ran and added nothing"
        : "none saved: enrich_prompt did not run for this turn or did not finish";

    // Why each memory was packed lives on enrich_prompt's output alone until the turn keeps its recall record.
    public static string WhyPacked(bool hasPackedPrompt) => hasPackedPrompt
        ? "scores not kept with the turn yet"
        : "nothing packed, so nothing scored";
}
