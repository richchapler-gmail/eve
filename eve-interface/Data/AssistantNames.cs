using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// The name each person's assistant goes by, saved from the header's pencil, read by enrich_prompt into the instructions as "You are {name}.";
// append-only, the newest save wins, and a person who never chose one is eve. eve-documentation/DECISIONS.md#decision-the-assistant-answers-to-the-name-its-person-chose
public static class AssistantNames
{
    public const string Default = "eve";
    public const int MostCharacters = 24;

    // MCP tools: the name the asking person's assistant goes by, read and chosen, each person's own and nobody else's.
    public const string GetFunctionName = "get_assistant_name";
    public const string SetFunctionName = "set_assistant_name";
    public const string SavedOnWeb = "the web interface";

    // The name to save, blank being eve again, or why it cannot be saved.
    public static (string Name, string? Refusal) Checked(string? raw)
    {
        string name = (raw ?? string.Empty).Trim();
        return name.Length > MostCharacters
            ? (name, $"A name is at most {MostCharacters} characters; {name.Length} was not saved.")
            : (name, null);
    }

    public static string LatestQuery(string userId)
        => $"{EveTables.AssistantNames} | where UserId == {KustoText.Quote(userId ?? string.Empty)} | top 1 by SavedAt desc | project Name";

    // Column order is the table's, because .set-or-append matches positionally; a blank name is saved as blank, so the person is eve again.
    public static string AppendCommand(string userId, string name, string savedBy, DateTimeOffset savedAt)
        => $@".set-or-append {EveTables.AssistantNames} <|
datatable(UserId: string, Name: string, SavedAt: datetime, SavedBy: string)
[
    {KustoText.Quote(userId ?? string.Empty)}, {KustoText.Quote((name ?? string.Empty).Trim())}, datetime({savedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture)}), {KustoText.Quote(savedBy ?? string.Empty)}
]";

    // The name in force from what LatestQuery returned, eve when nothing was chosen or the read failed.
    public static string Chosen(IEnumerable<string>? names)
        => (names ?? []).Select(name => name.Trim()).FirstOrDefault(name => name.Length > 0) ?? Default;

    // The instruction that names the assistant, packed first so the chat answers to it.
    public static string Instruction(string name) => $"You are {Chosen([name])}.";
}
