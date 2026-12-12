using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What the web interface's Configure page reads and writes: the instructions in force, and Enrich's six packing settings, each saved as a new
// version row as the desktop saves it, so the page and the desktop read one history.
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
            }).ToArray()),
        };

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

    // The six settings Enrich packs by, each its live value or its default when none was ever saved, with its bounds and what it does.
    public sealed record Setting(string Key, string Name, double Value, double Least, double Most, double Step, string Meaning);

    public static IReadOnlyList<string> SettingQueries { get; } =
    [
        RecallSimilarity.LiveQuery, RecallPackedTurns.LiveQuery, RecallPrecedingTurns.LiveQuery,
        RecallEveWeight.LiveQuery, RecallRankSetting.RarityBar.LiveQuery, RecallRankSetting.PackDeviations.LiveQuery,
    ];

    public static IReadOnlyList<Setting> Settings(IReadOnlyList<IReadOnlyList<KustoRow>> live)
        =>
        [
            new("similarityThreshold", "Similarity threshold", RecallSimilarity.Read(live[0])?.Threshold ?? RecallSimilarity.Default, 0, 1, 0.01,
                "High packs only close matches. Low packs loose ones too."),
            new("mostPacked", "Most packed", RecallPackedTurns.Read(live[1])?.Cap ?? RecallPackedTurns.Default, 0, 20, 1,
                "The best transcripts and chunks on the recall list, together. High packs more. Low keeps the prompt short."),
            new("turnsBefore", "Turns before each", RecallPrecedingTurns.Read(live[2])?.Count ?? RecallPrecedingTurns.Default, 0, 5, 1,
                "High packs more of what led to each transcript. Zero packs each alone."),
            new("assistantWeight", "The assistant's words weigh", RecallEveWeight.Read(live[3])?.Weight ?? RecallEveWeight.Default, 0, 1, 0.05,
                "High counts her words like yours. Low counts only yours."),
            new("rarityBar", "Rarity Bar", RecallRankSetting.RarityBar.Read(live[4])?.Value ?? RecallRankSetting.RarityBar.Default, 0, 1, 0.01,
                "How close a word must be to count as found when its rarity is weighed. High makes rare words count more."),
            new("packDeviations", "Pack Deviations", RecallRankSetting.PackDeviations.Read(live[5])?.Value ?? RecallRankSetting.PackDeviations.Default, 0, 3, 0.1,
                "Packs only a Word Sum this many standard deviations over the mean. Zero packs by the cap alone."),
        ];

    public static JsonObject EnrichSettings(IReadOnlyList<Setting> settings)
        => new()
        {
            ["settings"] = new JsonArray(settings.Select(setting => (JsonNode?)new JsonObject
            {
                ["key"] = setting.Key, ["name"] = setting.Name, ["value"] = setting.Value, ["least"] = setting.Least,
                ["most"] = setting.Most, ["step"] = setting.Step, ["meaning"] = setting.Meaning,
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
                "turnsBefore" => RecallPrecedingTurns.Problem(typed, SavedOnWeb, out int count) ?? Add(RecallPrecedingTurns.AppendCommand(count, SavedOnWeb, now)),
                "assistantWeight" => RecallEveWeight.Problem(typed, SavedOnWeb, out double weight) ?? Add(RecallEveWeight.AppendCommand(weight, SavedOnWeb, now)),
                "rarityBar" => RecallRankSetting.RarityBar.Problem(typed, SavedOnWeb, out double rarity) ?? Add(RecallRankSetting.RarityBar.AppendCommand(rarity, SavedOnWeb, now)),
                "packDeviations" => RecallRankSetting.PackDeviations.Problem(typed, SavedOnWeb, out double deviations)
                    ?? Add(RecallRankSetting.PackDeviations.AppendCommand(deviations, SavedOnWeb, now)),
                _ => null,
            };
            if (problem is not null)
                return ([], setting.Name + ": " + problem);
        }
        return (commands.Count == 0 ? [] : commands, commands.Count == 0 ? "Nothing was saved: every setting given is already live." : null);

        string? Add(string command) { commands.Add(command); return null; }
    }
}
