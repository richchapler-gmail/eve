using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One of eve's own jobs that calls a model, by the id its choice is kept under in Heuristics.
public sealed record ModelJob(string Id, string Name, string Meaning);

// Which kind of model each of eve's own jobs runs on, chosen on Settings' Models tab and kept as a Heuristics row a choice, its Text the family;
// the family's newest model is what runs, so a new one needs no choice made again. decision-each-jobs-model-is-chosen-in-settings
public static class JobModels
{
    public const string GetFunctionName = "get_models";
    public const string SetFunctionName = "set_model";
    public const string JobField = "job";
    public const string FamilyField = "family";

    public static ModelJob Chunk { get; } = new("modelRealTimeChunk", "Real-Time Chunk", "Turns each thing said into memories, moments after you say it.");
    public static ModelJob Rechunk { get; } = new("modelRechunk", "Re-Chunk", "Reads those memories again beside the conversation around them, so each makes sense alone.");
    public static ModelJob Distill { get; } = new("modelDistillChunks", "Distill Chunks", "Boils what is known about one subject down to a few lasting facts.");
    public static ModelJob QueueAsks { get; } = new("modelEnterQueueAsks", "Queue Manager", "Finds what you asked for in a conversation and puts it on your list.");
    public static ModelJob SecurityManager { get; } = new("modelSecurityManager", "Security Manager", "Reads a finished change for ways in before it goes live.");
    public static ModelJob ManagerReviews { get; } = new("modelManagerReviews", "Managers", "Runs the managers' regular looks that eve does herself, the Cost Manager's first.");
    public static ModelJob NextItem { get; } = new("modelNextItem", "Next Item", "Takes the next thing on my list, decides whether it is worth doing, and gets it ready to start.");

    public static IReadOnlyList<ModelJob> All { get; } = [Chunk, Rechunk, Distill, QueueAsks, SecurityManager, ManagerReviews, NextItem];

    // A choice as it was last saved.
    public sealed record Choice(string Family, DateTimeOffset? SavedAt, string Source);

    public static string LiveQuery { get; } =
        $"{EveTables.Heuristics} | where Id in ({string.Join(", ", All.Select(job => KustoText.Quote(job.Id)))}) "
        + "| summarize arg_max(Timestamp, Text, Source, Retired) by Id | where Retired == false | project Id, Text, Timestamp, Source";

    // Each job's saved choice; a family the catalog no longer holds is left out, so the job runs its deployed model rather than none.
    public static IReadOnlyDictionary<string, Choice> Read(IReadOnlyList<KustoRow> rows, ModelCatalog catalog)
        => rows.Where(row => row.Text("Id") is { Length: > 0 } && catalog.FamilyOf(row.Text("Text")) is not null)
            .GroupBy(row => row.Text("Id")!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => new Choice(catalog.FamilyOf(group.First().Text("Text"))!, group.First().Time("Timestamp"), group.First().Text("Source") ?? string.Empty), StringComparer.Ordinal);

    // The exact model a job runs: its chosen family's newest, or the one Deploy All set while none is chosen.
    public static string ModelFor(ModelJob job, IReadOnlyDictionary<string, Choice> choices, ModelCatalog catalog, Func<ModelJob, string> deployed)
        => choices.TryGetValue(job.Id, out var choice) ? catalog.Newest(choice.Family).Model : deployed(job);

    // The kinds from the cheapest up, and how often one may fail a piece of work before the next takes it, for a manager's job and a developer's alike.
    // decision-jobs-start-on-sonnet-and-earn-anything-dearer
    public static IReadOnlyList<string> Steps { get; } = ["Haiku", "Sonnet", "Opus"];
    public const int FailuresOnAStep = 2;

    // The kind so many steps above this one, or null past the top and for a kind that is none of them.
    public static string? Above(string? family, int steps)
        => Steps.TakeWhile(step => !string.Equals(step, family, StringComparison.OrdinalIgnoreCase)).Count() is var at && at < Steps.Count && at + steps < Steps.Count ? Steps[at + steps] : null;

    // The newest model one step above this one, or null at the top and for a model of no known kind.
    public static string? StepUp(string model, ModelCatalog catalog)
        => catalog.FamilyOf(Above(catalog.FamilyOf(model), 1)) is { } family ? catalog.Newest(family).Model : null;

    // get_models' answer: each job with the model it runs, the newest of each kind to choose from, and the judge, which is held.
    public static JsonObject Answer(IReadOnlyDictionary<string, Choice> choices, ModelCatalog catalog, Func<ModelJob, string> deployed)
    {
        string judge = catalog.JudgeModelFor(ResponseJudge.DefaultFamily);
        return new JsonObject
        {
            ["jobs"] = new JsonArray(All.Select(job =>
            {
                string model = ModelFor(job, choices, catalog, deployed);
                choices.TryGetValue(job.Id, out var choice);
                return (JsonNode?)new JsonObject
                {
                    ["job"] = job.Id, ["name"] = job.Name, ["meaning"] = job.Meaning, ["model"] = model, ["family"] = catalog.FamilyOf(model),
                    ["savedAt"] = choice?.SavedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), ["source"] = choice?.Source ?? string.Empty,
                };
            }).ToArray()),
            ["choices"] = new JsonArray(catalog.Families.Select(family =>
            {
                var newest = catalog.Newest(family);
                return (JsonNode?)new JsonObject
                {
                    ["family"] = family, ["model"] = newest.Model, ["name"] = newest.DisplayName,
                    ["inputPerMillion"] = newest.ListPrices.InputPerMillion, ["outputPerMillion"] = newest.ListPrices.OutputPerMillion,
                };
            }).ToArray()),
            ["held"] = new JsonArray(new JsonObject
            {
                ["name"] = "Judge", ["model"] = judge, ["displayName"] = catalog.Models.FirstOrDefault(model => model.Model == judge)?.DisplayName ?? judge,
                ["meaning"] = "Grades each evaluation answer. Held where it is, since a different judge's scores cannot be compared with the old ones.",
            }),
        };
    }

    // set_model's row: the job named must be one of these and the family one the catalog holds, so nothing runs unpriced.
    public static (string? Command, string? Refusal) Change(JsonObject body, IReadOnlyDictionary<string, Choice> choices, ModelCatalog catalog, Func<ModelJob, string> deployed, DateTimeOffset now)
    {
        string? Given(string name) => body[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
        if (All.FirstOrDefault(each => string.Equals(each.Id, Given(JobField), StringComparison.OrdinalIgnoreCase) || string.Equals(each.Name, Given(JobField), StringComparison.OrdinalIgnoreCase)) is not { } job)
            return (null, $"No such job: {JobField} is one of {string.Join(", ", All.Select(each => each.Name))}.");
        if (catalog.Families.FirstOrDefault(each => string.Equals(each, Given(FamilyField), StringComparison.OrdinalIgnoreCase)) is not { } family)
            return (null, $"No such model: {FamilyField} is one of {string.Join(", ", catalog.Families)}.");
        if (string.Equals(catalog.FamilyOf(ModelFor(job, choices, catalog, deployed)), family, StringComparison.OrdinalIgnoreCase))
            return (null, $"Nothing was saved: {job.Name} already runs on {family}.");
        return (RecallSetting.AppendCommand(job.Id, family, "null", ConfigureAnswer.SavedOnWeb, now, HeuristicStages.Chunk), null);
    }
}
