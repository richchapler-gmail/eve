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

    // Those whose words are still in the code, after which a tier's own come from the Prompts table.
    private static readonly IReadOnlyList<(string Group, IReadOnlyList<ModelPrompt> Prompts)> InTheCode =
    [
        ("Bronze", []),
        (PromptTable.TinNode.Group, []),
        (PromptTable.BronzeNode.Group, []),
        ("Silver", [ChunkRechunking.Instruction]),
        (PromptTable.SilverNode.Group, []),
        ("Gold", [ChunkDistilling.Instruction]),
        (PromptTable.GoldNode.Group, []),
        ("Team", [QueueAsks.Instruction, RunWaitingJobs.Instruction(ReadAsItRuns(ManagerJobs.Security.GroundingPath)),
            .. ManagerJobs.All.Select(job => ManagerLooks.Instruction(job, ReadAsItRuns(job.GroundingPath), ReadAsItRuns(job.InstructionsPath))),
            ApproveFromWords.Instruction(ReadAsItRuns(ApproveFromWords.Job.GroundingPath))]),
        ("Evaluations", [GenerateModelCall.Instruction, ResponseJudge.Instruction, RunNote.Instruction]),
    ];

    // Every prompt under its group, the table's own first in their order.
    public static IReadOnlyList<(string Group, ModelPrompt Prompt, PromptTable.Kept? Kept)> Listed(IReadOnlyList<PromptTable.Version> versions)
    {
        var standing = PromptTable.Standing(versions);
        return InTheCode.SelectMany(group => standing.Where(kept => kept.Tier.Group == group.Group).Select(kept => (group.Group, kept.Prompt, (PromptTable.Kept?)kept))
            .Concat(group.Prompts.Select(prompt => (group.Group, prompt, (PromptTable.Kept?)null)))).ToList();
    }

    public static int Length(ModelPrompt prompt) => prompt.Words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    // get_prompts' answer: every prompt, or the one named, with its words in force, the size it runs on now and what a call costs there. One whose words are kept in the table can be changed, says its version,
    // and, given the versions the person has looked at, by prompt id, whether it is new or changed since.
    public static JsonObject Answer(string name, Func<ModelJob, (string Size, string? Model)> runsOn, IReadOnlyList<PromptTable.Version> versions, Func<ModelPrompt, JsonObject?>? costOf = null, IReadOnlyDictionary<string, int>? lookedAt = null,
        KnownNodeTypes? types = null)
    {
        PromptTable.Version? NewestOf(PromptTable.Kept? kept) => kept is null ? null : versions.FirstOrDefault(version => version.PromptId == PromptTable.IdOf(kept.Prompt));
        // With the types a node can be told beneath those that name them, as they are sent.
        var listed = Listed(versions).Select(each => each with { Prompt = (types ?? KnownNodeTypes.BuiltWith).Told(each.Prompt) }).ToList();
        // One renamed is still found by the name it was first given.
        var asked = name.Length == 0 ? listed : listed.Where(each => string.Equals(each.Prompt.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (asked.Count == 0 && PromptTable.Named(name, versions) is { } renamed)
            asked = listed.Where(each => each.Prompt.Key == renamed.Prompt.Key).ToList();
        var answer = new JsonObject
        {
            ["prompts"] = new JsonArray(asked.Select(each => (JsonNode?)new JsonObject
            {
                ["group"] = each.Group, ["name"] = each.Prompt.Name, ["key"] = each.Prompt.Key, ["does"] = each.Prompt.Does, ["also"] = new JsonArray(each.Prompt.Also.Select(line => (JsonNode?)line).ToArray()),
                ["size"] = runsOn(each.Prompt.Job).Size, ["model"] = runsOn(each.Prompt.Job).Model,
                // The job whose size is chosen for it, null where its size is its own or held.
                ["job"] = JobModels.All.Contains(each.Prompt.Job) ? each.Prompt.Job.Id : null, ["paused"] = each.Prompt.Paused, ["sizeSays"] = each.Prompt.Name == ResponseJudge.Instruction.Name ? JobModels.JudgeSays : string.Empty,
                ["length"] = Length(each.Prompt), ["words"] = each.Prompt.Words, ["adds"] = each.Prompt.Adds,
                ["cost"] = costOf?.Invoke(each.Prompt), ["beforeSaving"] = each.Prompt.BeforeSaving,
                ["changeable"] = each.Kept is not null, ["tried"] = each.Kept is { InUse: true, Tier.Tried: true }, ["inUse"] = each.Kept?.InUse,
                ["tier"] = each.Kept?.Tier.Name, ["tierDoes"] = each.Kept?.Tier.Does, ["position"] = each.Kept?.Position, ["reads"] = each.Kept is null ? null : each.Prompt.Reads, ["ownSize"] = each.Kept?.Size,
                // Whether it can be moved, turned off or joined by another, and whether it may name a size of its own, as set_prompt would answer.
                ["movable"] = each.Kept?.Tier.Iterated == true, ["switched"] = each.Kept?.Tier.Switched == true, ["sized"] = each.Kept?.Tier.Sized == true,
                ["saved"] = NewestOf(each.Kept) is { } version ? PromptTable.Json(version) : null,
                ["review"] = lookedAt is not null && NewestOf(each.Kept) is { } newest ? PromptTable.Review(each.Kept!, newest, PromptsLookedAt.Of(lookedAt, newest.PromptId)) : string.Empty,
            }).ToArray()),
        };
        if (asked.Count == 0)
            answer["message"] = $"No prompt is named {name}; they are {string.Join(", ", listed.Select(each => each.Prompt.Name))}.";
        return answer;
    }
}
