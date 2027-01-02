using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What the web interface's Configure page reads and writes: the instructions in force, Enrich's six packing settings and the chunkers' Bronze
// Padding and Silver Padding, each saved as a new version row as the desktop saves it, so the page and the desktop read one history.
public static class ConfigureAnswer
{
    public const string GetInstructionsFunctionName = InstructionTable.InForceFunction;
    public const string SetInstructionFunctionName = "set_instruction";
    public const string GetEnrichSettingsFunctionName = "get_enrich_settings";
    public const string SetEnrichSettingsFunctionName = "set_enrich_settings";

    // The reason a version row carries when the web interface saved it.
    public const string SavedOnWeb = "saved on the web interface's Configure page";

    public static JsonObject Instructions(IReadOnlyList<Instruction> instructions)
        => new()
        {
            ["instructions"] = new JsonArray(instructions.Select(instruction => (JsonNode?)new JsonObject
            {
                ["id"] = instruction.Id, ["text"] = instruction.Text, ["version"] = instruction.Version,
                ["savedBy"] = instruction.SavedBy, ["savedAt"] = instruction.SavedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                ["for"] = instruction.For,
            }).ToArray()),
        };

    // Whom a saved instruction is for: "me", the person signed in, by their user id; "all", everyone; Developers, Testers, one of eve's own or a person by id;
    // left out, what it was for before, else everyone. Null when the name given is nobody's, so a rule for one is never saved as everyone's.
    public static string? For(JsonObject body, string userId, string? before)
    {
        if ((body["for"] as JsonValue)?.TryGetValue(out string? given) != true || string.IsNullOrWhiteSpace(given))
            return before is { Length: > 0 } ? before : InstructionTable.Everyone;
        return given.Trim().ToLowerInvariant() switch
        {
            "me" => userId.Length > 0 ? userId : InstructionTable.Everyone,
            InstructionTable.Everyone => InstructionTable.Everyone,
            _ => InstructionTable.Named(given),
        };
    }

    public const string ForNobody = "Not saved: for is all, me, Developers, Testers, one of eve's own by name, such as Cost Manager, or a person's user id.";

    // set_instruction's row: a new instruction when no id is given, its words changed, or retired; refused with no words to save.
    public static (string? Id, string? Text, bool Retired, string? Refusal) Instruction(JsonObject body, DateTimeOffset now)
    {
        string? Text(string name) => body[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
        bool retired = body["retired"] is JsonValue flag && flag.TryGetValue(out bool given) && given;
        string? id = Text("id");
        string? text = Text("text");
        if (text is null && !retired)
            return (null, null, false, "No words were given: text is the instruction, said as you would say it to her.");
        if (id is null && retired)
            return (null, null, false, "No instruction was named: id is the one to delete.");
        return (id ?? InstructionTable.NewId(text!, now), text, retired, null);
    }

    // The settings Enrich packs by and the chunkers pad by, each its live value or its default when none was ever saved, with its bounds, its step, whether it reads
    // as a percent, what it does, and when and by whom it was last saved, as the desktop's Packing page drew them.
    public sealed record Setting(string Key, string Name, double Value, double Least, double Most, double Step, string Meaning, bool Percent = false,
        string HistoryName = "", DateTimeOffset? SavedAt = null, string Source = "", string Control = Slider);

    // What the page sets each by, told here and never guessed from its numbers: a switch for what is only on or off, a slider for the rest.
    public const string Slider = "slider";
    public const string Switch = "switch";

    public static IReadOnlyList<string> SettingQueries { get; } =
    [
        RecallSimilarity.LiveQuery, RecallPackedTurns.LiveQuery,
        RecallRankSetting.BronzePadding.LiveQuery, RecallRankSetting.SilverPaddingBefore.LiveQuery, RecallRankSetting.SilverPaddingAfter.LiveQuery,
        RecallRankSetting.SilverFollowsBronze.LiveQuery, RecallRankSetting.ThroughNodes.LiveQuery, RecallRankSetting.NodeScore.LiveQuery,
        RecallRankSetting.GoldOnSchedule.LiveQuery, RecallRankSetting.GoldNodesOnSchedule.LiveQuery,
        RecallRankSetting.DroppedLeftOut.LiveQuery, RecallRankSetting.RefusedLeftOut.LiveQuery,
        RecallRankSetting.PromptKept.LiveQuery, RecallRankSetting.BronzeNodeReadsEve.LiveQuery, RecallRankSetting.BronzeNodesFromPrompt.LiveQuery,
        RecallRankSetting.NodeBackfillTurns.LiveQuery,
    ];

    public static IReadOnlyList<Setting> Settings(IReadOnlyList<IReadOnlyList<KustoRow>> live)
    {
        var similarity = RecallSimilarity.Read(live[0]);
        var packed = RecallPackedTurns.Read(live[1]);
        var bronze = RecallRankSetting.BronzePadding.Read(live[2]);
        var silverBefore = RecallRankSetting.SilverPaddingBefore.Read(live[3]);
        var silverAfter = RecallRankSetting.SilverPaddingAfter.Read(live[4]);
        return
        [
            new("similarityThreshold", "Similarity threshold", similarity?.Threshold ?? RecallSimilarity.Default, 0, 1, 0.01,
                "High packs only close matches. Low packs loose ones too.", true, "similarity threshold", similarity?.Timestamp, similarity?.Source ?? ""),
            new("mostPacked", "Most packed", packed?.Cap ?? RecallPackedTurns.Default, 1, 20, 1,
                "The best memories for each Prompt Chunk, a sentence or so of what you typed. High packs more. Low keeps the prompt short.", false, "most packed", packed?.Timestamp, packed?.Source ?? ""),
            Padding("bronzePadding", "Bronze Padding", RecallRankSetting.BronzePadding, bronze,
                "Transcripts before each new one the live chunker reads, so it, them and yes say what they mean. Zero reads none."),
            Padding("silverPaddingBefore", "Silver Padding Before", RecallRankSetting.SilverPaddingBefore, silverBefore,
                "Transcripts before each one Silver is made from, so its memories say who or what is meant."),
            Padding("silverPaddingAfter", "Silver Padding After", RecallRankSetting.SilverPaddingAfter, silverAfter,
                "Transcripts after each one, read only by Re-Chunk when it is asked for by name."),
            Padding("silverFollowsBronze", "Silver Follows Bronze", RecallRankSetting.SilverFollowsBronze, RecallRankSetting.SilverFollowsBronze.Read(live[5]),
                "On, each thing said is made into Silver, its memories and its nodes on the graph, as soon as its Bronze is kept, a few small calls each time. Off, no Silver is made.") with { Control = Switch },
            Padding(ThroughNodesKey, "Recall Through Nodes", RecallRankSetting.ThroughNodes, RecallRankSetting.ThroughNodes.Read(live[6]),
                "On, the nouns and places you say are matched to nodes and only the memories tied to those are read, as the Memory Rule Set draws it. Off, every memory is.") with { Control = Switch },
            Padding("nodeScore", "Node Score", RecallRankSetting.NodeScore, RecallRankSetting.NodeScore.Read(live[7]),
                "How close a node must be to a word you say. High keeps strangers out. Low lets in misspellings. Used while Recall Through Nodes is on.") with { Step = 0.01, Percent = true },
            Padding(GoldKey, "Gold On A Schedule", RecallRankSetting.GoldOnSchedule, RecallRankSetting.GoldOnSchedule.Read(live[8]),
                "On, each new Silver memory is looked back from within minutes, and what the Gold Chunk prompts in use make of it is kept, a few small calls each. It begins with what is new from then on. Off, Gold is made only by hand.") with { Control = Switch },
            Padding(GoldNodesKey, "Gold Nodes On A Schedule", RecallRankSetting.GoldNodesOnSchedule, RecallRankSetting.GoldNodesOnSchedule.Read(live[9]),
                "On, each new Silver node is put with every other name for its thing within minutes, and the graph draws that one node in place of them. It begins with what is new from then on. Off, Gold nodes are made only by hand.") with { Control = Switch },
            Padding(DroppedKey, "Leave Out What Silver Dropped", RecallRankSetting.DroppedLeftOut, RecallRankSetting.DroppedLeftOut.Read(live[10]),
                "On, a Bronze line behind a memory Silver dropped, such as a joke, isn't brought back or drawn on the graph. Nothing is deleted. Off, it is.") with { Control = Switch },
            Padding(RefusedKey, "Leave Out What Silver Refused", RecallRankSetting.RefusedLeftOut, RecallRankSetting.RefusedLeftOut.Read(live[11]),
                "On, a Bronze line behind a memory Silver still refused after writing it again isn't brought back or drawn on the graph. Nothing is deleted. Off, it is.") with { Control = Switch },
            Padding(PromptKeptKey, "Prompt Kept At Once", RecallRankSetting.PromptKept, RecallRankSetting.PromptKept.Read(live[12]),
                "On, what you say starts becoming a memory as you say it, and is kept even if no answer comes. Off, it waits for the answer.") with { Control = Switch },
            Padding(BronzeNodeReadsEveKey, "Bronze Node Reads Eve", RecallRankSetting.BronzeNodeReadsEve, RecallRankSetting.BronzeNodeReadsEve.Read(live[13]),
                "On, the Bronze Node prompt names the things in what eve answers too, at about twice the cost. Off, only in what you say. Used while Bronze Node is on, under Prompts.") with { Control = Switch },
            Padding(BronzeNodesFromPromptKey, "Bronze Nodes From The Prompt", RecallRankSetting.BronzeNodesFromPrompt, RecallRankSetting.BronzeNodesFromPrompt.Read(live[14]),
                "On, recall, the graph and Silver go by the things the Bronze Node prompt named, in every turn it has read, and by the dictionary's words in the rest. Off, by the dictionary's alone. Nothing is deleted either way.") with { Control = Switch },
            Padding(NodeBackfillKey, "Older Turns A Day", RecallRankSetting.NodeBackfillTurns, RecallRankSetting.NodeBackfillTurns.Read(live[15]),
                "How many turns from before the Bronze Node prompt are read into nodes each day, one word and its family at a time, a few small calls each. Zero reads none.") with { Step = 100 },
        ];
    }

    public const string ThroughNodesKey = "recallThroughNodes";
    public const string GoldKey = "goldOnSchedule";
    public const string GoldNodesKey = "goldNodesOnSchedule";
    public const string DroppedKey = "leaveOutDropped";
    public const string RefusedKey = "leaveOutRefused";
    public const string PromptKeptKey = "promptKeptAtOnce";
    public const string BronzeNodeReadsEveKey = "bronzeNodeReadsEve";
    public const string BronzeNodesFromPromptKey = "bronzeNodesFromPrompt";
    public const string NodeBackfillKey = "nodeBackfillTurns";

    // Turned on by a press on the page alone, as each spends by itself from then on.
    public static IReadOnlyList<string> OnlyFromThePage { get; } = [GoldKey, GoldNodesKey, NodeBackfillKey];

    private static Setting Padding(string key, string name, RecallRankSetting setting, RecallRankSetting.Version? live, string meaning)
        => new(key, name, live?.Value ?? setting.Default, setting.Least, setting.Most, 1, meaning, false, setting.Noun, live?.Timestamp, live?.Source ?? "");

    // The settings, and beneath them every rule recall goes by, each with the settings' live numbers in its sentence.
    public static JsonObject EnrichSettings(IReadOnlyList<Setting> settings, IReadOnlyList<Decision> decisions)
        => new()
        {
            ["rules"] = RecallRules.Answer(settings.First(setting => setting.Key == "similarityThreshold").Value, (int)settings.First(setting => setting.Key == "mostPacked").Value, decisions,
                settings.FirstOrDefault(setting => setting.Key == ThroughNodesKey)?.Value >= 1 ? NodeRecall.PageRules : null),
            ["settings"] = new JsonArray(settings.Select(setting => (JsonNode?)new JsonObject
            {
                ["key"] = setting.Key, ["name"] = setting.Name, ["value"] = setting.Value, ["least"] = setting.Least,
                ["most"] = setting.Most, ["step"] = setting.Step, ["meaning"] = setting.Meaning, ["percent"] = setting.Percent, ["control"] = setting.Control,
                ["historyName"] = setting.HistoryName, ["source"] = setting.Source,
                ["savedAt"] = setting.SavedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            }).ToArray()),
        };

    // set_enrich_settings' commands: one version row for each setting given that differs from the live one, each checked as the desktop checks
    // it, and the first refusal stops them all so nothing is half saved.
    public static (IReadOnlyList<string> Commands, string? Refusal) Change(JsonObject body, IReadOnlyList<Setting> live, IReadOnlyList<IReadOnlyList<KustoRow>> rows, DateTimeOffset now)
    {
        var commands = new List<string>();
        foreach (var setting in live)
        {
            if (body[setting.Key] is not JsonValue given || !given.TryGetValue(out double value) || Math.Abs(value - setting.Value) < 0.0001)
                continue;
            string typed = value.ToString(CultureInfo.InvariantCulture);
            string? problem = setting.Key switch
            {
                "similarityThreshold" => RecallSimilarity.Problem(typed, SavedOnWeb, RecallSimilarity.Read(rows[0]), out double threshold)
                    ?? Add(RecallSimilarity.AppendCommand(threshold, SavedOnWeb, now)),
                "mostPacked" => RecallPackedTurns.Problem(typed, SavedOnWeb, out int cap) ?? Add(RecallPackedTurns.AppendCommand(cap, SavedOnWeb, now)),
                "bronzePadding" => Rank(RecallRankSetting.BronzePadding, typed),
                "silverPaddingBefore" => Rank(RecallRankSetting.SilverPaddingBefore, typed),
                "silverPaddingAfter" => Rank(RecallRankSetting.SilverPaddingAfter, typed),
                "silverFollowsBronze" => Rank(RecallRankSetting.SilverFollowsBronze, typed),
                ThroughNodesKey => Rank(RecallRankSetting.ThroughNodes, typed),
                "nodeScore" => Rank(RecallRankSetting.NodeScore, typed),
                GoldKey => Rank(RecallRankSetting.GoldOnSchedule, typed),
                GoldNodesKey => Rank(RecallRankSetting.GoldNodesOnSchedule, typed),
                DroppedKey => Rank(RecallRankSetting.DroppedLeftOut, typed),
                RefusedKey => Rank(RecallRankSetting.RefusedLeftOut, typed),
                PromptKeptKey => Rank(RecallRankSetting.PromptKept, typed),
                BronzeNodeReadsEveKey => Rank(RecallRankSetting.BronzeNodeReadsEve, typed),
                BronzeNodesFromPromptKey => Rank(RecallRankSetting.BronzeNodesFromPrompt, typed),
                NodeBackfillKey => Rank(RecallRankSetting.NodeBackfillTurns, typed),
                _ => null,
            };
            if (problem is not null)
                return ([], setting.Name + ": " + problem);
        }
        return (commands.Count == 0 ? [] : commands, commands.Count == 0 ? "Nothing was saved: every setting given is already live." : null);

        string? Add(string command) { commands.Add(command); return null; }
        string? Rank(RecallRankSetting setting, string typed) => setting.Problem(typed, SavedOnWeb, out double count) ?? Add(setting.AppendCommand(count, SavedOnWeb, now));
    }
}
