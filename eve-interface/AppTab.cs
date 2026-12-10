namespace maas;

// The tab identity as one enum, so invalid states are unrepresentable and adding a tab is one member and one visual row.
// Declaration order is not the strip order - Deploy and Configure are drawn first - and only the last three members are pinned, by CostLedgerTests.
public enum AppTab
{
    Transcripts,
    Graph,
    History,
    Run,
    Evaluations,
    Conversation,
    LongMemEval,
    Words,
    Exclusions,
    Locations,
    Questions,
    QuestionSets,
    EnrichSettings,
    Instructions,
    ConfigureChannels,
    PurgeData,
    Cache,
    Chunks,
    Deploy,
    Cost,
    Logs,
    ConfigureModels,
    Dashboard
}

public static class AppTabDisplay
{
    // The groups are verbs, what the owner does, and their pages mostly nouns, what he does it with; a guideline, so Deploy and Configure keep
    // their verbs. The evaluation chosen at its top and what is done with it: History, Run, Conversation and Evaluation.
    public const string EvaluationsGroup = "Evaluations";

    // The app itself, an administrator's alone: Configure with Deploy among its tabs, then Log, where Update is watched, and Cost.
    public const string SystemGroup = "System";

    // After System: what a prompt is enriched with, Metadata, then what a turn left behind, Transcript and Graph, what Eve has stored, Cache, the benchmarks, their questions and the question sets dealt from them, and emptying it all, Purge.
    public const string DataGroup = "Data";

    public const string ConfigureSubgroup = "Configure";
    public const string MetadataSubgroup = "Metadata";
    // What a turn leaves behind, the record and the graph built from it, apart from Metadata's reference data.
    public const string OperationalSubgroup = "Operational";

    // The level beneath its group a tab sits in, or null for a tab directly under its group; a level is one side bar entry and its pages are tabs across the canvas.
    public static string? NavSubgroupOf(AppTab tab) => tab switch
    {
        AppTab.Deploy or AppTab.ConfigureModels or AppTab.ConfigureChannels or AppTab.EnrichSettings or AppTab.Instructions => ConfigureSubgroup,
        AppTab.Words or AppTab.Exclusions or AppTab.Locations => MetadataSubgroup,
        AppTab.Transcripts or AppTab.Graph or AppTab.Chunks or AppTab.Cache => OperationalSubgroup,
        _ => null
    };

    // The side bar in the order the work happens: System, holding Log and Cost too, then Data, and Test, holding the benchmarks.
    public static string? NavGroupOf(AppTab tab) => tab switch
    {
        AppTab.History or AppTab.Run or AppTab.Conversation or AppTab.Evaluations or AppTab.LongMemEval or AppTab.Questions or AppTab.QuestionSets => EvaluationsGroup,
        AppTab.Dashboard or AppTab.Transcripts or AppTab.Graph or AppTab.Chunks or AppTab.Cache or AppTab.PurgeData or AppTab.Words or AppTab.Exclusions or AppTab.Locations => DataGroup,
        AppTab.Deploy or AppTab.Cost or AppTab.Logs or AppTab.ConfigureModels or AppTab.ConfigureChannels or AppTab.EnrichSettings or AppTab.Instructions => SystemGroup,
        _ => null
    };
}
