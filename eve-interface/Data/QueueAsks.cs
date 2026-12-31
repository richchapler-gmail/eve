using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Data;

// The queue manager's one turn: a small model reads what the person said beside the open items' titles and names each ask, correction or decision in
// it, quoted in their own words, so it is entered on the item it belongs to or as a new one. decision-the-queue-manager-quotes-the-owner-never-paraphrases
public static class QueueAsks
{
    public const string FunctionName = "enter_queue_asks";
    public const string Caller = "enter-queue-asks";
    public const int MaxTokens = 2000;

    public static ModelPrompt Instruction { get; } = new("Queue Manager", "Finds what you asked for in one thing you said.", JobModels.QueueAsks,
        "You are eve's queue manager. You are given the queue's open items, each as its id, subject and title, and then one turn the person said "
        + "to eve. Find every ask, correction or decision in the turn about what eve should do, build, change or stop: leave out questions answered "
        + "on the spot, greetings, thanks and remarks. For each, quote the person's own words exactly as they appear in the turn, never paraphrased, "
        + "and give the id of the open item it belongs to, or an empty id when none fits; for a new one, also a title and a subject of "
        + "lowercase words joined by hyphens. A title is one of these categories, a colon and at most four words, such as Interface: Plain Small "
        + $"Icons: {string.Join(", ", maas.Deploy.SubjectIcons.Words)}. Reply with JSON alone: "
        + "{\"asks\":[{\"itemId\":\"q-...\",\"words\":\"...\",\"title\":\"...\",\"subject\":\"...\"}]}, and {\"asks\":[]} when the turn holds none.")
    {
        Caller = Caller,
        Also = ["Picks the item on the list each one belongs to.", "Titles the new ones."],
    };

    public sealed record Turn(string ExchangeId, string Prompt, DateTime Said);

    public sealed record Ask(string ItemId, string Words, string Title, string Subject);

    // What one turn made: each change for set_queue_item's Change, and each ask refused with why, so nothing the model said is lost unseen.
    public sealed record Entry(string? ItemId, JsonObject Change);

    public sealed record Outcome(IReadOnlyList<Entry> Entries, IReadOnlyList<(Ask Ask, string Reason)> Refused);

    public const string NotHisWords = "quotes words the turn does not hold";
    public const string NoTitle = "is new and has no title";

    // The person's newest exchange, or the newest whose prompt holds search; a scheduled run's report is a Logs row, never a turn.
    public static string TurnQuery(string userId, string? search)
    {
        string holds = string.IsNullOrWhiteSpace(search) ? string.Empty : $" and Prompt contains {KustoText.Quote(search.Trim())}";
        return string.Join("\n",
            $"{EveTables.Transcripts} | where Role == '{TranscriptRoles.Exchange}' and {TranscriptUser.Is(KustoText.Quote(userId))}",
            $"| where isnotempty(Prompt){holds}",
            "| summarize arg_min(Timestamp, Prompt) by ExchangeId",
            "| top 1 by Timestamp desc",
            "| project ExchangeId, Timestamp, Prompt");
    }

    public static string Prompt(Turn turn, IReadOnlyList<QueueItem> open)
    {
        var text = new StringBuilder("Open items:\n");
        foreach (var item in open)
            text.Append(CultureInfo.InvariantCulture, $"{item.ItemId} [{item.Subject}] {item.Title}\n");
        text.Append(CultureInfo.InvariantCulture, $"\nThe turn, said {Day(turn.Said)}:\n{turn.Prompt.Trim()}\n");
        return text.ToString();
    }

    public static IReadOnlyList<Ask> Parse(string response)
    {
        int start = response.IndexOf('{');
        int end = response.LastIndexOf('}');
        if (start < 0 || end <= start)
            return [];
        JsonNode? root;
        try { root = JsonNode.Parse(response[start..(end + 1)]); }
        catch (System.Text.Json.JsonException) { return []; }
        if (root?["asks"] is not JsonArray asks)
            return [];
        return asks.OfType<JsonObject>()
            .Select(ask => new Ask(Text(ask["itemId"]), Text(ask["words"]), Text(ask["title"]), Text(ask["subject"])))
            .Where(ask => ask.Words.Length > 0)
            .ToList();
    }

    // Each ask as a change: onto the open item it names, its words added beneath that item's latest comment so nothing said before is dropped;
    // otherwise a new item in the person's words. An ask whose words the turn does not hold is refused, as the queue keeps his words, not a model's.
    public static Outcome Entries(Turn turn, IReadOnlyList<Ask> asks, IReadOnlyDictionary<string, QueueItem> open)
    {
        var entries = new List<Entry>();
        var refused = new List<(Ask, string)>();
        string said = Flat(turn.Prompt);
        string day = Day(turn.Said);
        foreach (var ask in asks)
        {
            if (!said.Contains(Flat(ask.Words), StringComparison.OrdinalIgnoreCase))
            {
                refused.Add((ask, NotHisWords));
                continue;
            }

            string quoted = $"\"{ask.Words}\" ({day}), entered by the queue manager from exchange {turn.ExchangeId}.";
            if (open.TryGetValue(ask.ItemId, out var item))
            {
                string comment = item.Comment.Length == 0 ? quoted : item.Comment + "\n\n" + quoted;
                entries.Add(new Entry(item.ItemId, new JsonObject { ["comment"] = comment }));
                continue;
            }

            if (ask.Title.Length == 0)
            {
                refused.Add((ask, NoTitle));
                continue;
            }

            entries.Add(new Entry(null, new JsonObject
            {
                ["title"] = ask.Title,
                ["subject"] = ask.Subject.Length > 0 ? ask.Subject : "to-discuss",
                ["description"] = $"\"{ask.Words}\" ({day}).",
                ["comment"] = $"Entered by the queue manager from exchange {turn.ExchangeId}; placed last until it is prioritized."
            }));
        }

        return new Outcome(entries, refused);
    }

    private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text.Trim() : string.Empty;

    private static string Flat(string text) => Regex.Replace(text.Replace('\u2019', '\'').Replace('\u201C', '"').Replace('\u201D', '"'), @"\s+", " ").Trim();

    private static string Day(DateTime said) => said.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
