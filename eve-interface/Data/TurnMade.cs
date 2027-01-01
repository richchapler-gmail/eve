using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What one turn became, for the page that draws it as the Recall Rule Set does: the Silver and Gold memories made from its Bronze, each with the
// Bronze it came from, and the Silver and Gold nodes its words stand in, so a line can be drawn from each thing to what it led to.
public static class TurnMade
{
    // The field of get_transcript_turn that asks for it; left out, a turn is read as before and nothing more is asked.
    public const string Asked = "made";

    // The Silver and Gold memories that name this turn's Bronze, each once with those of its keys that are this turn's.
    public static string MemoriesQuery(string userId, string turnId)
        => string.Join("\n",
            "union",
            $"  ({ChunkRechunking.CurrentRows} | where UserId == {KustoText.Quote(userId)} and isnotempty(Chunk) | project Tier = '{ChunkTiers.Silver}', Chunk, Kind, Keys = BronzeKeys),",
            $"  ({ChunkDistilling.CurrentQuery} | where UserId == {KustoText.Quote(userId)} | project Tier = '{ChunkTiers.Gold}', Chunk, Kind, Keys = ChunkKeys)",
            "| mv-expand Key = Keys to typeof(string)",
            $"| where Key startswith {KustoText.Quote(turnId + "|")}",
            "| summarize Keys = make_set(Key) by Tier, Chunk, Kind",
            "| order by Tier desc, Chunk asc");

    // A Bronze memory's key without its turn, the side that said it and its place there, since every one drawn is of the same turn.
    public static string Key(string author, int place) => $"{author}|{place.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    public static JsonObject Of(IReadOnlyList<KustoRow> memories, IReadOnlyList<NodeTiers.SilverNode> silver, IReadOnlyList<NodeTiers.GoldNode> gold, IReadOnlyList<PromptSteps.Step>? steps, string turnId, IReadOnlyList<KustoRow>? turnedDown = null, NodeTypeBadges? types = null)
        => new()
        {
            ["memories"] = Each(memories, row => new JsonObject
            {
                ["tier"] = row.Text("Tier"), ["chunk"] = row.Text("Chunk"), ["kind"] = ChunkKinds.Shown(row.Text("Kind")),
                ["from"] = Each(row.Strings("Keys").Where(key => key.StartsWith(turnId + "|", StringComparison.Ordinal)), key => JsonValue.Create(key[(turnId.Length + 1)..]))
            }),
            ["nodes"] = Each(
                silver.Select(node => new JsonObject { ["tier"] = ChunkTiers.Silver, ["id"] = node.SilverNodeId, ["node"] = node.Words, ["type"] = (types ?? NodeTypeBadges.None).Named(node.Type), ["from"] = Each(node.Forms, form => JsonValue.Create(form)) })
                    .Concat(gold.Select(node => new JsonObject { ["tier"] = ChunkTiers.Gold, ["id"] = node.GoldNodeId, ["node"] = node.Words, ["type"] = (types ?? NodeTypeBadges.None).Named(node.Type), ["from"] = Each(node.SilverNodeIds, id => JsonValue.Create(id)) })),
                node => node),
            ["turnedDown"] = Each(turnedDown ?? [], row => new JsonObject { ["key"] = (row.Text("Key") ?? string.Empty)[(turnId.Length + 1)..], ["chunk"] = row.Text("Chunk"), ["why"] = TurnedDownLines.Why(row.Text("Reason") ?? string.Empty) }),
            ["steps"] = Each(steps ?? [], step => PromptSteps.Json(step, turnId)),
            ["stepsUnread"] = steps is null,
            ["stepsMessage"] = steps is null ? "What each prompt did could not be read." : steps.Count > 0 ? string.Empty
                : memories.Count + silver.Count > 0 ? "What each prompt did was not kept when this turn was made." : "No prompt's work on this turn is kept, and nothing was made from it.",
        };

    // In place of it when it could not be read, with why, so an empty box never stands for a failed read.
    public static JsonObject Unread(Exception exception) => new() { ["memories"] = new JsonArray(), ["nodes"] = new JsonArray(), ["steps"] = new JsonArray(), ["unread"] = exception.Message };

    private static JsonArray Each<T>(IEnumerable<T> items, Func<T, JsonNode?> made) => new(items.Select(made).ToArray());
}
