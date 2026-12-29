using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Functions;

// Every prompt eve sends to a model, by the tier or team it works for, each the very one that is sent; what is read in as it runs stands in brackets.
// decision-a-prompt-says-what-it-does-in-one-line
public static class ModelPrompts
{
    private static string ReadAsItRuns(string path) => $"[{path}, read as it runs]";

    public static IReadOnlyList<(string Group, IReadOnlyList<ModelPrompt> Prompts)> All { get; } =
    [
        ("Bronze", [TurnSummary.Instruction, KeptJokes.Instruction]),
        ("Silver", [ChunkRechunking.Instruction, .. SilverMaking.Prompts]),
        (NodeTiers.SilverNodeTier, NodeMaking.SilverPrompts),
        ("Gold", [ChunkDistilling.Instruction]),
        ("Gold Node", [NodeMaking.GoldInstruction]),
        ("Team", [QueueAsks.Instruction, RunWaitingJobs.Instruction(ReadAsItRuns(ManagerJobs.Security.GroundingPath)),
            .. ManagerJobs.All.Select(job => ManagerLooks.Instruction(job, ReadAsItRuns(job.GroundingPath), ReadAsItRuns(job.InstructionsPath))),
            ApproveFromWords.Instruction(ReadAsItRuns(ApproveFromWords.Job.GroundingPath))]),
        ("Evaluations", [GenerateModelCall.Instruction, ResponseJudge.Instruction, RunNote.Instruction]),
    ];

    public static int Length(ModelPrompt prompt) => prompt.Words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    public static IReadOnlyList<string> Names { get; } = All.SelectMany(group => group.Prompts).Select(prompt => prompt.Name).ToArray();

    // get_prompts' answer: every prompt, or the one named, with its words in force, the size it runs on now and what a call costs there. One whose words are kept in the table can be changed, and says its version.
    public static JsonObject Answer(string name, Func<ModelJob, (string Size, string? Model)> runsOn, IReadOnlyList<PromptTable.Version> versions, Func<ModelPrompt, JsonObject?>? costOf = null)
    {
        var asked = All.SelectMany(group => group.Prompts.Select(prompt => (group.Group, Prompt: PromptTable.InForce(prompt, versions))))
            .Where(each => name.Length == 0 || string.Equals(each.Prompt.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        var answer = new JsonObject
        {
            ["prompts"] = new JsonArray(asked.Select(each => (JsonNode?)new JsonObject
            {
                ["group"] = each.Group, ["name"] = each.Prompt.Name, ["does"] = each.Prompt.Does, ["also"] = new JsonArray(each.Prompt.Also.Select(line => (JsonNode?)line).ToArray()),
                ["size"] = runsOn(each.Prompt.Job).Size, ["length"] = Length(each.Prompt), ["words"] = each.Prompt.Words,
                ["cost"] = costOf?.Invoke(each.Prompt), ["beforeSaving"] = each.Prompt.BeforeSaving,
                ["changeable"] = PromptTable.Named(each.Prompt.Name) is not null,
                ["tried"] = PromptTrial.Prompts.Any(kept => kept.Prompt.Name == each.Prompt.Name),
                ["saved"] = versions.FirstOrDefault(version => version.PromptId == PromptTable.IdOf(each.Prompt)) is { } version && PromptTable.Named(each.Prompt.Name) is not null ? PromptTable.Json(version) : null,
            }).ToArray()),
        };
        if (asked.Count == 0)
            answer["message"] = $"No prompt is named {name}; they are {string.Join(", ", Names)}.";
        return answer;
    }
}
