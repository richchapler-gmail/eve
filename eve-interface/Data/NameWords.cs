using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// Names, a kind of noun: parse_names finds them in Data Explorer, and list_names shows the asking person's for review, each blocked by
// set_excluded_words if wrong. eve-documentation/DECISIONS.md#decision-a-name-is-a-capitalized-word-no-lexicon-knows
public static class NameWords
{
    public const string ParserFunction = "parse_names";
    public const string ListFunctionName = "list_names";

    // Every name the person's own turns say, how many turns say it and when last, most said first.
    public static string ListQuery(string userId)
        => string.Join("\n",
            $"let Exchanges = {EveTables.Transcripts} | where Role == '{TranscriptRoles.Exchange}' and {TranscriptUser.Id} == {KustoText.Quote(userId)};",
            $"let Texts = union (Exchanges | project TranscriptId, Author = \"{TranscriptLanes.UserAuthor}\", Text = Prompt), (Exchanges | project TranscriptId, Author = \"{TranscriptLanes.EveAuthor}\", Text = Response);",
            $"{ParserFunction}(Texts)",
            "| join kind=inner (Exchanges | summarize Said = max(Timestamp) by TranscriptId) on TranscriptId",
            "| summarize Turns = dcount(TranscriptId), Last = max(Said), ByPerson = dcountif(TranscriptId, Author == \"" + TranscriptLanes.UserAuthor + "\") by Name",
            "| order by Turns desc, Name asc",
            "| take 500");

    public static JsonObject Answer(IReadOnlyList<KustoRow> rows)
        => new()
        {
            ["names"] = new JsonArray((rows ?? []).Select(row => (JsonNode?)new JsonObject
            {
                ["name"] = row.Text("Name") ?? string.Empty,
                ["turns"] = row.Int("Turns"),
                ["byPerson"] = row.Int("ByPerson"),
                ["last"] = row.Text("Last") ?? string.Empty
            }).ToArray())
        };
}
