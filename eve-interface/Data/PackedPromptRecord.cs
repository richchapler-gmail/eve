namespace maas.Data;

// One PackedPrompts row as enrich_prompt sends it to the records hub, so what a chat was handed is kept for the record even though send_event never
// carries it; Transcripts shows it beside the turn whose prompt it packed. TranscriptId is the turn the prompt was kept as before it was answered, and its nouns
// and places are found from this row; empty where it was not.
public sealed record PackedPromptRecord(string UserId, string Prompt, string PackedPrompt, System.DateTimeOffset Created, string TranscriptId = "");
