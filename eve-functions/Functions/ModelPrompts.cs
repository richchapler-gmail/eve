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
    private const string Person = "[the person's name]";

    private static string ReadAsItRuns(string path) => $"[{path}, read as it runs]";

    public static IReadOnlyList<(string Group, IReadOnlyList<ModelPrompt> Prompts)> All { get; } =
    [
        ("Bronze", [TurnSummary.Instruction, KeptJokes.Instruction]),
        ("Silver", [ChunkRechunking.Instruction, SilverMaking.Find(Person), SilverMaking.Write(Person), SilverMaking.WhoWhatWhen(Person), SilverMaking.IsItReallySo(Person), SilverMaking.Rewrite(Person),
            SilverMaking.WhatIsMissing(Person), SilverMaking.WhatIsThin(Person), SilverMaking.Fuller(Person), SilverMaking.Once(Person)]),
        ("Gold", [ChunkDistilling.Instruction]),
        ("Nodes", [NodeJudging.Instruction, NodeMaking.SilverInstruction, NodeMaking.GoldInstruction]),
        ("Team", [QueueAsks.Instruction, RunWaitingJobs.Instruction(ReadAsItRuns(ManagerJobs.Security.GroundingPath)),
            .. ManagerJobs.All.Select(job => ManagerLooks.Instruction(job, ReadAsItRuns(job.GroundingPath), ReadAsItRuns(job.InstructionsPath))),
            ApproveFromWords.Instruction(ReadAsItRuns(ApproveFromWords.Job.GroundingPath))]),
        ("Evaluations", [GenerateModelCall.Instruction, ResponseJudge.Instruction, RunNote.Instruction]),
    ];

    public static int Length(ModelPrompt prompt) => prompt.Words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    // get_prompts' answer: every prompt, or the one named, with the size it runs on now.
    public static JsonObject Answer(string name, Func<ModelJob, string> sizeOf)
    {
        var asked = All.SelectMany(group => group.Prompts.Select(prompt => (group.Group, Prompt: prompt)))
            .Where(each => name.Length == 0 || string.Equals(each.Prompt.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        var answer = new JsonObject
        {
            ["prompts"] = new JsonArray(asked.Select(each => (JsonNode?)new JsonObject
            {
                ["group"] = each.Group, ["name"] = each.Prompt.Name, ["does"] = each.Prompt.Does, ["also"] = new JsonArray(each.Prompt.Also.Select(line => (JsonNode?)line).ToArray()),
                ["size"] = sizeOf(each.Prompt.Job), ["length"] = Length(each.Prompt), ["words"] = each.Prompt.Words,
            }).ToArray()),
        };
        if (asked.Count == 0)
            answer["message"] = $"No prompt is named {name}; they are {string.Join(", ", All.SelectMany(group => group.Prompts).Select(prompt => prompt.Name))}.";
        return answer;
    }
}
