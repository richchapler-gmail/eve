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

    // Whom a saved instruction is for: "me", the person signed in, by their user id; "all", everyone; left out, what it was for before, else everyone.
    public static string For(JsonObject body, string userId, string? before)
        => (body["for"] as JsonValue)?.TryGetValue(out string? given) == true && given is { Length: > 0 }
            ? (string.Equals(given.Trim(), "me", StringComparison.OrdinalIgnoreCase) && userId.Length > 0 ? userId : InstructionTable.Everyone)
            : before is { Length: > 0 } ? before : InstructionTable.Everyone;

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
        string HistoryName = "", DateTimeOffset? SavedAt = null, string Source = "");

    public static IReadOnlyList<string> SettingQueries { get; } =
    [
        RecallSimilarity.LiveQuery, RecallPackedTurns.LiveQuery, RecallPrecedingTurns.LiveQuery,
        RecallEveWeight.LiveQuery, RecallRankSetting.RarityBar.LiveQuery, RecallRankSetting.PackDeviations.LiveQuery,
        RecallRankSetting.BronzePadding.LiveQuery, RecallRankSetting.SilverPaddingBefore.LiveQuery, RecallRankSetting.SilverPaddingAfter.LiveQuery,
    ];

    public static IReadOnlyList<Setting> Settings(IReadOnlyList<IReadOnlyList<KustoRow>> live)
    {
        var similarity = RecallSimilarity.Read(live[0]);
        var packed = RecallPackedTurns.Read(live[1]);
        var before = RecallPrecedingTurns.Read(live[2]);
        var weight = RecallEveWeight.Read(live[3]);
        var rarity = RecallRankSetting.RarityBar.Read(live[4]);
        var deviations = RecallRankSetting.PackDeviations.Read(live[5]);
        var bronze = RecallRankSetting.BronzePadding.Read(live[6]);
        var silverBefore = RecallRankSetting.SilverPaddingBefore.Read(live[7]);
        var silverAfter = RecallRankSetting.SilverPaddingAfter.Read(live[8]);
        return
        [
            new("similarityThreshold", "Similarity threshold", similarity?.Threshold ?? RecallSimilarity.Default, 0, 1, 0.01,
                "High packs only close matches. Low packs loose ones too.", true, "similarity threshold", similarity?.Timestamp, similarity?.Source ?? ""),
            new("mostPacked", "Most packed", packed?.Cap ?? RecallPackedTurns.Default, 1, 20, 1,
                "The best memories for each Prompt Chunk, a sentence or so of what you typed. High packs more. Low keeps the prompt short.", false, "most packed", packed?.Timestamp, packed?.Source ?? ""),
            new("turnsBefore", "Turns before each", before?.Count ?? RecallPrecedingTurns.Default, 0, 5, 1,
                "High packs more of what led to each transcript. Zero packs each alone.", false, "turns before each", before?.Timestamp, before?.Source ?? ""),
            new("assistantWeight", "The assistant's words weigh", weight?.Weight ?? RecallEveWeight.Default, 0, 1, 0.01,
                "High counts her words like yours. Low counts only yours.", true, "the assistant's weight", weight?.Timestamp, weight?.Source ?? ""),
            new("rarityBar", "Rarity Bar", rarity?.Value ?? RecallRankSetting.RarityBar.Default, 0, 1, 0.01,
                "How close a word must be to count as found when its rarity is weighed. High makes rare words count more.", true, "rarity bar", rarity?.Timestamp, rarity?.Source ?? ""),
            new("packDeviations", "Pack Deviations", deviations?.Value ?? RecallRankSetting.PackDeviations.Default, 0, 3, 0.25,
                "Packs only a Word Sum this many standard deviations over the mean. Zero packs by the cap alone.", false, "pack deviations", deviations?.Timestamp, deviations?.Source ?? ""),
            Padding("bronzePadding", "Bronze Padding", RecallRankSetting.BronzePadding, bronze,
                "Transcripts before each new one the live chunker reads, so it, them and yes say what they mean. Zero reads none."),
            Padding("silverPaddingBefore", "Silver Padding Before", RecallRankSetting.SilverPaddingBefore, silverBefore,
                "Transcripts before each one Re-Chunk reads to make its memories stand alone."),
            Padding("silverPaddingAfter", "Silver Padding After", RecallRankSetting.SilverPaddingAfter, silverAfter,
                "Transcripts after each one Re-Chunk reads, since by then the rest of the conversation is there."),
        ];
    }

    private static Setting Padding(string key, string name, RecallRankSetting setting, RecallRankSetting.Version? live, string meaning)
        => new(key, name, live?.Value ?? setting.Default, setting.Least, setting.Most, 1, meaning, false, setting.Noun, live?.Timestamp, live?.Source ?? "");

    // A model a summary job runs on, shown beside the packing settings to read, not to change: deploy-manifest.json's summaryFamilies is where
    // it is chosen, so the choice lives in the repository and Deploy All writes it. eve-documentation/DECISIONS.md#decision-every-summary-job-runs-on-haiku
    public sealed record SummaryModel(string Job, string Model, string Caller, string Meaning);

    public const string SummaryModelsChosenIn = "Chosen in deploy-manifest.json's summaryFamilies; Deploy All writes it to the function app.";

    // Each job's model as the function app runs it: its setting, or TurnSummary's when the setting is unset.
    public static IReadOnlyList<SummaryModel> SummaryModels(string? summarizeModel, string? restateModel)
    =>
    [
        new("Restate", string.IsNullOrWhiteSpace(restateModel) ? TurnSummary.RestateModel : restateModel.Trim(), TurnSummary.RestateCaller,
            "Each turn said again in one line, Asked and Answered, the line recall reads first."),
        new("Summarize", string.IsNullOrWhiteSpace(summarizeModel) ? TurnSummary.SummarizeModel : summarizeModel.Trim(), TurnSummary.Caller,
            "Each side's words broken into facts, opinions, preferences, plans and questions, the chunks recall matches."),
    ];

    public static JsonObject EnrichSettings(IReadOnlyList<Setting> settings, IReadOnlyList<SummaryModel>? models = null)
        => new()
        {
            ["models"] = new JsonArray((models ?? []).Select(model => (JsonNode?)new JsonObject
            {
                ["job"] = model.Job, ["model"] = model.Model, ["caller"] = model.Caller, ["meaning"] = model.Meaning,
            }).ToArray()),
            ["modelsChosenIn"] = SummaryModelsChosenIn,
            ["settings"] = new JsonArray(settings.Select(setting => (JsonNode?)new JsonObject
            {
                ["key"] = setting.Key, ["name"] = setting.Name, ["value"] = setting.Value, ["least"] = setting.Least,
                ["most"] = setting.Most, ["step"] = setting.Step, ["meaning"] = setting.Meaning, ["percent"] = setting.Percent,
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
                "turnsBefore" => RecallPrecedingTurns.Problem(typed, SavedOnWeb, out int count) ?? Add(RecallPrecedingTurns.AppendCommand(count, SavedOnWeb, now)),
                "assistantWeight" => RecallEveWeight.Problem(typed, SavedOnWeb, out double weight) ?? Add(RecallEveWeight.AppendCommand(weight, SavedOnWeb, now)),
                "rarityBar" => RecallRankSetting.RarityBar.Problem(typed, SavedOnWeb, out double rarity) ?? Add(RecallRankSetting.RarityBar.AppendCommand(rarity, SavedOnWeb, now)),
                "packDeviations" => RecallRankSetting.PackDeviations.Problem(typed, SavedOnWeb, out double deviations)
                    ?? Add(RecallRankSetting.PackDeviations.AppendCommand(deviations, SavedOnWeb, now)),
                "bronzePadding" => Rank(RecallRankSetting.BronzePadding, typed),
                "silverPaddingBefore" => Rank(RecallRankSetting.SilverPaddingBefore, typed),
                "silverPaddingAfter" => Rank(RecallRankSetting.SilverPaddingAfter, typed),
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
