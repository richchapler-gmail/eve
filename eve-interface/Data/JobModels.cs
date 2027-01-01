using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One of eve's own jobs that calls a model, by the id its choice is kept under in Heuristics.
public sealed record ModelJob(string Id, string Name, string Meaning);

// Which size of model each of eve's own jobs runs on, chosen beside a prompt of that job on Settings, Prompts and kept as a Heuristics row a choice, its Text the size;
// what the catalog holds for that size is what runs, so a new model needs no choice made again. decision-a-job-asks-for-a-size-of-model
public static class JobModels
{
    public const string GetFunctionName = "get_models";
    public const string SetFunctionName = "set_model";
    public const string JobField = "job";
    public const string SizeField = "size";

    public static ModelJob Chunk { get; } = new("modelRealTimeChunk", "Real-Time Chunk", "Turns each thing said into memories, moments after you say it.");
    public static ModelJob Rechunk { get; } = new("modelRechunk", "Re-Chunk", "Reads those memories again beside the conversation around them, so each makes sense alone.");
    public static ModelJob Distill { get; } = new("modelDistillChunks", "Distill Chunks", "Boils what is known about one subject down to a few lasting facts.");
    public static ModelJob QueueAsks { get; } = new("modelEnterQueueAsks", "Queue Manager", "Finds what you asked for in a conversation and puts it on your list.");
    public static ModelJob SecurityManager { get; } = new("modelSecurityManager", "Security Manager", "Reads a finished change for ways in before it goes live.");

    // What a prompt runs on that is no choice of the page's: Silver, its nodes and Gold run Small, and each evaluation names what answers.
    public static ModelJob WholeSilver { get; } = new("wholeSilver", "Whole Silver", "Makes whole Silver memories of what was said, every quarter hour.");
    public static ModelJob WholeGold { get; } = new("wholeGold", "Whole Gold", "Joins the memories that say the same thing into one, for a few named by hand.");
    public static ModelJob BronzeNodes { get; } = new("bronzeNodes", "Bronze Nodes", "Names the things in what was said and how they join, once it is answered.");
    public static ModelJob SilverNodes { get; } = new("silverNodes", "Silver Nodes", "Takes out the words that name no thing and puts together the forms of one, for a few turns at a time.");
    public static ModelJob Judge { get; } = new("modelJudge", "Judge", "Grades each evaluation's answers. " + JudgeSays);

    // Said beside the judge wherever its size is chosen.
    public const string JudgeSays = "Scores from a different judge can't be compared with the old ones, and an evaluation that names its own judge keeps it.";
    public static ModelJob EvaluationAnswer { get; } = new("answer", "Answer", "Answers an evaluation's questions on the model the evaluation names.");

    // The work of a prompt whose own row names its size, whatever its tier runs on.
    public static ModelJob AtSize(string size) => new(SizedPrefix + size, size, $"Runs on {size}, as its own row says.");
    private const string SizedPrefix = "size:";
    private static string? OwnSize(ModelJob job) => job.Id.StartsWith(SizedPrefix, StringComparison.Ordinal) ? job.Id[SizedPrefix.Length..] : HeldSmall(job) ? ModelSizes.Small : null;

    // The model behind a size no choice on the page changes, or null for a job that has one.
    public static string? HeldModel(ModelJob job, ModelCatalog catalog) => OwnSize(job) is { } size ? catalog.OfSize(size)?.Model : null;

    public static IReadOnlyList<ModelJob> All { get; } = [Chunk, Rechunk, Distill, QueueAsks, SecurityManager, Judge];

    // A choice as it was last saved.
    public sealed record Choice(string Size, DateTimeOffset? SavedAt, string Source);

    public static string LiveQuery { get; } =
        $"{EveTables.Heuristics} | where Id in ({string.Join(", ", All.Select(job => KustoText.Quote(job.Id)))}) "
        + "| summarize arg_max(Timestamp, Text, Source, Retired) by Id | where Retired == false | project Id, Text, Timestamp, Source";

    // Each job's saved choice, one kept as a family before sizes read as its size; what is behind no size is left out, so the job runs its deployed model.
    public static IReadOnlyDictionary<string, Choice> Read(IReadOnlyList<KustoRow> rows, ModelCatalog catalog)
        => rows.Where(row => row.Text("Id") is { Length: > 0 } && catalog.SizeOf(row.Text("Text")) is not null)
            .GroupBy(row => row.Text("Id")!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => new Choice(catalog.SizeOf(group.First().Text("Text"))!, group.First().Time("Timestamp"), group.First().Text("Source") ?? string.Empty), StringComparer.Ordinal);

    private static bool HeldSmall(ModelJob job) => job == WholeSilver || job == WholeGold || job == BronzeNodes || job == SilverNodes;

    // The exact model a job runs: Small for one held there, the one behind its chosen size, or the one Deploy All set while none is chosen. A judge runs the model its size's family holds judges to, so a newer one never slips in under old scores.
    public static string ModelFor(ModelJob job, IReadOnlyDictionary<string, Choice> choices, ModelCatalog catalog, Func<ModelJob, string> deployed)
        => HeldSmall(job) ? catalog.OfSize(ModelSizes.Small)?.Model ?? deployed(job)
            : job == Judge ? catalog.JudgeModelFor(choices.TryGetValue(job.Id, out var judge) ? catalog.OfSize(judge.Size)?.Family ?? ResponseJudge.DefaultFamily : ResponseJudge.DefaultFamily)
            : choices.TryGetValue(job.Id, out var choice) && catalog.OfSize(choice.Size) is { } sized ? sized.Model : deployed(job);

    // How often one model may fail a piece of work before a bigger one takes it, where a job has one to step up to.
    public const int FailuresOnAStep = 2;

    // The size a job is at: the one chosen, or the one behind which its deployed model stands; empty for a model behind none.
    private static string SizeNow(ModelJob job, IReadOnlyDictionary<string, Choice> choices, ModelCatalog catalog, Func<ModelJob, string> deployed)
        => (choices.TryGetValue(job.Id, out var choice) ? choice.Size : catalog.SizeOf(ModelFor(job, choices, catalog, deployed))) ?? string.Empty;

    // The size a prompt of a job goes to, in words where it is no one size.
    private static string SizeOf(ModelJob job, IReadOnlyDictionary<string, Choice> choices, ModelCatalog catalog, Func<ModelJob, string> deployed)
        => OwnSize(job) is { } own ? own
            : job == EvaluationAnswer ? "Named by Each Evaluation"
            : SizeNow(job, choices, catalog, deployed);

    // The size a prompt of a job goes to and the model behind it, which is null where each evaluation names its own.
    public static (string Size, string? Model) RunsOn(ModelJob job, IReadOnlyDictionary<string, Choice> choices, ModelCatalog catalog, Func<ModelJob, string> deployed)
        => (SizeOf(job, choices, catalog, deployed), OwnSize(job) is not null ? HeldModel(job, catalog)
            : job == EvaluationAnswer ? null
            : ModelFor(job, choices, catalog, deployed));

    // get_models' answer: each job with its size and the model it runs, and each size with its model and price.
    public static JsonObject Answer(IReadOnlyDictionary<string, Choice> choices, ModelCatalog catalog, Func<ModelJob, string> deployed)
        => new()
        {
            ["jobs"] = new JsonArray(All.Select(job =>
            {
                string model = ModelFor(job, choices, catalog, deployed);
                choices.TryGetValue(job.Id, out var choice);
                return (JsonNode?)new JsonObject
                {
                    ["job"] = job.Id, ["name"] = job.Name, ["meaning"] = job.Meaning, ["size"] = SizeNow(job, choices, catalog, deployed), ["model"] = model,
                    ["savedAt"] = choice?.SavedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), ["source"] = choice?.Source ?? string.Empty,
                };
            }).ToArray()),
            ["sizes"] = new JsonArray(ModelSizes.All.Where(size => catalog.OfSize(size) is not null).Select(size =>
            {
                var newest = catalog.OfSize(size)!;
                return (JsonNode?)new JsonObject
                {
                    ["size"] = size, ["model"] = newest.Model, ["name"] = newest.DisplayName,
                    ["inputPerMillion"] = newest.ListPrices.InputPerMillion, ["outputPerMillion"] = newest.ListPrices.OutputPerMillion,
                };
            }).ToArray()),
        };

    // set_model's row: the job named must be one of these and the size one of the three, so nothing runs unpriced.
    public static (string? Command, string? Refusal) Change(JsonObject body, IReadOnlyDictionary<string, Choice> choices, ModelCatalog catalog, Func<ModelJob, string> deployed, DateTimeOffset now)
    {
        string? Given(string name) => body[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
        if (All.FirstOrDefault(each => string.Equals(each.Id, Given(JobField), StringComparison.OrdinalIgnoreCase) || string.Equals(each.Name, Given(JobField), StringComparison.OrdinalIgnoreCase)) is not { } job)
            return (null, $"No such job: {JobField} is one of {string.Join(", ", All.Select(each => each.Name))}.");
        if (ModelSizes.All.FirstOrDefault(each => string.Equals(each, Given(SizeField), StringComparison.OrdinalIgnoreCase)) is not { } size)
            return (null, $"No such size: {SizeField} is one of {string.Join(", ", ModelSizes.All)}.");
        if (SizeNow(job, choices, catalog, deployed) == size)
            return (null, $"Nothing was saved: {job.Name} already runs on {size}.");
        return (RecallSetting.AppendCommand(job.Id, size, "null", ConfigureAnswer.SavedOnWeb, now, HeuristicStages.Chunk), null);
    }
}
