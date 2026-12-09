using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// get_citation: the exact exchange behind a memory, asked for on demand and never packed. A chat names the memory by its words as the Packed Prompt
// gave them, or the Transcript page by its turn; only the asking person's own turns are read. eve-documentation/DECISIONS.md#decision-recall-packs-chunks-not-transcripts
public static class Citations
{
    public const string FunctionName = "get_citation";
    public const int MostExchanges = 3;

    // Words this short would match too many chunks to cite one, so they must match whole.
    private const int ShortestStart = 20;

    public static string Query(string userId, string? words, string? transcriptId)
    {
        string user = KustoText.Quote(userId);
        string said = KustoText.Quote(PackedMemories.OneLine(words));
        string turn = KustoText.Quote((transcriptId ?? string.Empty).Trim());
        return string.Join("\n",
            $"let user = {user};",
            $"let said = {said};",
            $"let turn = {turn};",
            $"let shortest = {ShortestStart.ToString(CultureInfo.InvariantCulture)};",
            "let found = Chunks",
            "| where UserId == user and isnotempty(said)",
            "| extend Words = trim(@'\\s+', replace_regex(Chunk, @'\\s+', ' '))",
            "| where Words == said or (strlen(said) >= shortest and Words startswith said)",
            "| distinct TranscriptId;",
            "Transcripts",
            "| where Role == 'Exchange'",
            "| where UserId == user or (isempty(UserId) and tostring(Payload.UserId) == user)",
            "| where TranscriptId == turn or TranscriptId in (found)",
            "| summarize arg_max(Timestamp, Prompt, Response) by TranscriptId",
            $"| top {MostExchanges.ToString(CultureInfo.InvariantCulture)} by Timestamp desc",
            "| project TranscriptId, Timestamp, Prompt, Response");
    }

    private static string Value(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text ?? string.Empty : node?.ToString() ?? string.Empty;

    // Each exchange as it was said, its stamp and turn first, newest first; none found says so plainly.
    public static string Text(IReadOnlyList<JsonObject> rows)
    {
        if (rows.Count == 0)
            return "No exchange of yours holds those words.";
        return string.Join("\n\n", rows.Select(row =>
        {
            string when = DateTimeOffset.TryParse(Value(row["Timestamp"]), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                ? at.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC" : Value(row["Timestamp"]);
            return $"Turn {Value(row["TranscriptId"])}, {when}\nyou: {Value(row["Prompt"]).Trim()}\neve: {Value(row["Response"]).Trim()}";
        }));
    }
}
