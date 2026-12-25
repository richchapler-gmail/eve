using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace maas.Data;

// Bronze Padding: the person's transcripts said just before a new one, read from Transcripts with no model call and set ahead of the words the
// live chunker reads, so "it" or a bare "yes" can say what it means. decision-a-memory-is-made-with-what-was-said-around-it
public static class ChunkPadding
{
    // The one before is looked for within a day of the new one; older talk is another conversation, and the bound keeps the read small.
    public const string LookBack = "1d";

    // The line that marks the padding as context alone, so the chunker makes no chunk from it.
    public const string Heading = "Said before this, there only to tell what words like it, them, that or yes point to; make nothing from it:";

    // The line the new words begin after. Without it a short message had the turn before filed as the person's own words.
    public const string SaidNow = "Said now, the only words to make chunks from";

    // Added on the person's side alone: "Get rid of them." was kept as nothing without it, and an answer of only "Moved." had the turn before filed as its
    // own with it. Measured on the test copy, told the same turns before and after.
    public const string OrdersAreKept =
        ". A short order or answer among them is worth keeping: name what it points to from what was said before, " +
        "so \"Paint it green.\" after talk of a boat is \"preference: Alex wants the boat painted green\"";

    // The person's exchanges before this transcript, newest first, as many as Bronze Padding says, read inside the query so no second call is made;
    // the same conversation's alone when the turn names one. Turns sent with this one may not have landed, so they are handed in and joined by their time.
    public static string BronzeQuery(string userId, string conversationId, string transcriptId, DateTimeOffset said, IReadOnlyList<ChunkRechunking.PriorTurn>? sentWith = null)
    {
        var setting = RecallRankSetting.BronzePadding;
        string at = KustoText.Time(said);
        string conversation = conversationId.Trim().Length > 0 ? $" and ConversationId == {KustoText.Quote(conversationId.Trim())}" : string.Empty;
        return string.Join("\n",
            $"let Count = toint(coalesce({RecallSetting.LiveThresholdKql(setting.HeuristicId)}, real({setting.Default.ToString(CultureInfo.InvariantCulture)})));",
            $"{EveTables.Transcripts}",
            $"| where Timestamp < {at} and Timestamp > {at} - {LookBack}",
            $"| where Role == '{TranscriptRoles.Exchange}' and {TranscriptUser.Is(KustoText.Quote(userId))} and TranscriptId != {KustoText.Quote(transcriptId)}{conversation}",
            "| summarize arg_min(Timestamp, Prompt, Response) by ExchangeId" + (sentWith is { Count: > 0 } ? "\n" + SentWith(sentWith) : string.Empty),
            $"| top {setting.Most.ToString(CultureInfo.InvariantCulture)} by Timestamp desc",
            "| extend Place = row_number()",
            "| where Place <= Count",
            "| project Timestamp, Prompt, Response");
    }

    private static string SentWith(IReadOnlyList<ChunkRechunking.PriorTurn> turns)
        => "| union (datatable(Timestamp: datetime, Prompt: string, Response: string) ["
            + string.Join(", ", turns.Select(turn => $"{KustoText.Time(turn.Said)}, {KustoText.Quote(turn.Prompt)}, {KustoText.Quote(turn.Response)}"))
            + "])\n| summarize take_any(Prompt, Response) by Timestamp";

    // The padding block, oldest first, each turn both sides cut short as Re-Chunk cuts them; empty when there is nothing before.
    public static string Block(IEnumerable<ChunkRechunking.PriorTurn> turns)
    {
        var said = turns.Where(turn => turn.Prompt.Trim().Length > 0 || turn.Response.Trim().Length > 0).OrderBy(turn => turn.Said).ToList();
        if (said.Count == 0)
            return string.Empty;
        var text = new StringBuilder(Heading).Append('\n');
        foreach (var turn in said)
            text.Append(CultureInfo.InvariantCulture, $"  person: {ChunkRechunking.Cut(turn.Prompt)} | eve: {ChunkRechunking.Cut(turn.Response)}\n");
        return text.Append('\n').ToString();
    }

    // The words a chunker is asked about with the padding ahead of them, ahead of the Speaking line too, since the chunk instruction reads the text after it.
    public static string Padded(string prompt, string block, bool saidByPerson = false)
        => block.Length == 0 ? prompt : $"{block}{SaidNow}{(saidByPerson ? OrdersAreKept : string.Empty)}:\n{prompt}";
}
