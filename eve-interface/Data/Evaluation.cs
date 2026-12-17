using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace maas.Data;

// One evaluation as the Evaluations tab saves it: the whole evaluation is one versioned Evaluations row.
// The JSON is published in the dissertation, so property order is pinned here and absent optionals are omitted.
public sealed record Evaluation
{
    [JsonPropertyOrder(0)] public string Id { get; init; } = string.Empty;
    [JsonPropertyOrder(1)] public int Version { get; init; }
    [JsonPropertyOrder(2)] public string Name { get; init; } = string.Empty;
    [JsonPropertyOrder(3)] public string? Description { get; init; }
    [JsonPropertyOrder(4)] public EvaluationCategory Category { get; init; }
    [JsonPropertyOrder(5)] public string Model { get; init; } = string.Empty;
    // Absent from versions saved since build 1.2026.1021.1901: Run plays every trial. Older versions keep theirs and Run ignores it.
    // eve-documentation/DECISIONS.md#decision-an-evaluation-records-its-trials
    [JsonPropertyOrder(6)] public MemoryParameter? MemoryType { get; init; }
    // How many passes one run plays, each pass every trial once; the run's score per memory averages them. Stored as Runs so saved versions still read.
    [JsonPropertyOrder(7)] public int Runs { get; init; } = 1;

    // One pass until recall settles; three averaged smooth out single odd results once it does.
    public const int DefaultPasses = 1;

    // What a new evaluation plays: Persistent alone, Ephemeral being a baseline played on purpose. An evaluation saved with no trials named
    // still plays every trial, as it always has.
    public static IReadOnlyList<MemoryParameter> DefaultTrials { get; } = [MemoryParameter.Persistent];
    [JsonPropertyOrder(8)] public decimal? CostCapUsd { get; init; }
    [JsonPropertyOrder(9)] public int? TimeCapMinutes { get; init; }
    [JsonPropertyOrder(10)] public string? Source { get; init; }
    [JsonPropertyOrder(11)] public DateTimeOffset SavedAt { get; init; }
    [JsonPropertyOrder(12)] public string SavedBy { get; init; } = string.Empty;
    // "Threaded" or absent, which is Unthreaded; every trial plays the evaluation the same way: eve-documentation/DECISIONS.md#decision-a-test-case-says-whether-its-turns-are-threaded
    [JsonPropertyOrder(14)] public string? Thread { get; init; }
    // Present when the questions come from a published benchmark rather than from the steps: eve-documentation/DECISIONS.md#decision-evaluations-are-data-made-in-the-app
    [JsonPropertyOrder(15)] public EvaluationBenchmark? Benchmark { get; init; }
    // The trials the evaluation is played with, in TrialRequests.MemoryParameters' order; absent from versions saved before it was asked, which play every trial.
    // eve-documentation/DECISIONS.md#decision-an-evaluation-records-its-trials
    [JsonPropertyOrder(16)] public IReadOnlyList<MemoryParameter>? Trials { get; init; }
    // Set on the version that deletes it: the evaluation leaves the Trials page, and its runs and scores stay for Scores.
    [JsonPropertyOrder(17)] public DateTimeOffset? DeletedAt { get; init; }
    // The model family that judges this evaluation's answers, apart from the one that answers, so a cheaper or another family can judge; absent is
    // the Judge seat on Configure, Models.
    [JsonPropertyOrder(18)] public string? JudgeModel { get; init; }
    // The run's own recall settings, absent for Configure's live ones, so a run says what it recalled with and two runs can differ only in these.
    [JsonPropertyOrder(19)] public double? RecallSimilarity { get; init; }
    [JsonPropertyOrder(20)] public int? RecallPackedTurns { get; init; }
    [JsonPropertyOrder(21)] public double? RecallEveWeight { get; init; }
    [JsonPropertyOrder(22)] public int? RecallTurnsBefore { get; init; }
    // Present when the questions are written by hand and asked of the runner's own memory: eve-documentation/DECISIONS.md#decision-a-personal-evaluation-asks-your-own-memory
    [JsonPropertyOrder(23)] public PersonalQuestions? Personal { get; init; }
    [JsonIgnore] public RecallOverrides Recall => new(RecallSimilarity, RecallPackedTurns, RecallEveWeight, RecallTurnsBefore);

    [JsonIgnore] public IReadOnlyList<MemoryParameter> PlayedTrials => EvaluationTrials.Ordered(Trials);

    // A short id that never changes once saved; the name is what a person reads.
    public static string NewId() => "tc-" + Guid.NewGuid().ToString("N")[..8];
}

// The benchmark questions an evaluation asks, by the benchmark's own ids, with the set and revision they were chosen from.
public sealed record EvaluationBenchmark
{
    [JsonPropertyOrder(0)] public string Name { get; init; } = string.Empty;
    [JsonPropertyOrder(1)] public string Flavor { get; init; } = string.Empty;
    [JsonPropertyOrder(2)] public string Revision { get; init; } = string.Empty;
    [JsonPropertyOrder(3)] public IReadOnlyList<string> QuestionIds { get; init; } = [];
    // How the questions were drawn, so editing the evaluation shows it; absent from evaluations drawn before sizes, whose questions edit keeps.
    [JsonPropertyOrder(4)] public LongMemEvalSize? Size { get; init; }
    [JsonPropertyOrder(5)] public int? QuestionSet { get; init; }
    [JsonPropertyOrder(6)] public string? QuestionSetVersion { get; init; }
    // Seconds a trial waits after its history is recorded and before it asks, the same for every question; absent or 0 is no wait. Saved with the
    // evaluation, so each run's snapshot names it. eve-documentation/DECISIONS.md#decision-a-benchmark-question-pauses-before-it-is-asked
    [JsonPropertyOrder(7)] public int? PauseSeconds { get; init; }
    // Whether its contested questions are drawn and played too; absent is no, so every evaluation saved before it leaves them out as it did.
    [JsonPropertyOrder(8)] public bool? IncludeContested { get; init; }
}

// Questions written by hand, each with the answer it should get, asked as the person who runs the evaluation, of that person's own memory.
public sealed record PersonalQuestions
{
    [JsonPropertyOrder(0)] public IReadOnlyList<PersonalQuestion> Questions { get; init; } = [];
}

public sealed record PersonalQuestion
{
    [JsonPropertyOrder(0)] public string Id { get; init; } = string.Empty;
    [JsonPropertyOrder(1)] public string Question { get; init; } = string.Empty;
    [JsonPropertyOrder(2)] public string Answer { get; init; } = string.Empty;
}

public static class EvaluationTrials
{
    // The named trials in the order a run plays them, or every trial when none are named.
    public static IReadOnlyList<MemoryParameter> Ordered(IReadOnlyCollection<MemoryParameter>? trials)
    {
        var named = TrialRequests.MemoryParameters.Where(memory => trials?.Contains(memory) == true).ToArray();
        return named.Length == 0 ? TrialRequests.MemoryParameters : named;
    }
}

// One step a trial plays, built by PlayedSteps from a benchmark evaluation's question ids and never saved.
public sealed record EvaluationStep
{
    [JsonPropertyOrder(0)] public EvaluationStepKind Kind { get; init; }

    // The benchmark question the step plays.
    [JsonPropertyOrder(1)] public string? QuestionId { get; init; }

    // Seconds a Wait holds, the evaluation's pause before a question is asked.
    [JsonPropertyOrder(2)] public int? Seconds { get; init; }

    [JsonIgnore] public TimeSpan WaitFor => TimeSpan.FromSeconds(Math.Max(0, Seconds ?? 0));
}

// The memory failures an evaluation is written to provoke, plus control: a question the graph cannot answer.
public enum EvaluationCategory
{
    LongConversation,
    SeparateConversation,
    PassageOfTime,
    Corrected,
    Contradictory,
    Outdated,
    Control,

    // Questions taken from a published benchmark, whose own types say which memory ability each tests.
    Benchmark,

    // Questions written by hand and asked of the runner's own memory.
    Personal
}

// The memory parameters an evaluation is run under, as stored: none (Ephemeral) and Eve's own, persistent, with transcript recall part of Persistent.
// A trial stored as vendor names no trial, since there is no vendor trial: eve-documentation/DECISIONS.md#decision-there-is-no-vendor-arm-until-vendor-memory-can-be-shown
public enum MemoryParameter
{
    None,
    Transcript,
    Persistent
}

// A stored step of a kind no longer played, such as a hand-written evaluation's Prompt, reads as no kind (EvaluationStepKinds.Parse).
public enum EvaluationStepKind
{
    Question,
    Wait,
    WaitUntilRecorded,

    // Writes a benchmark question's history into memory as the benchmark gives it, with no model call: eve-documentation/DECISIONS.md#decision-longmemeval-is-played-as-its-studies-play-it
    LoadHistory,

    // Grades the question step before it against its expected answer, one model call, after the answer is in: eve-documentation/DECISIONS.md#decision-the-response-judge-grades-each-benchmark-answer-once
    Judge
}

// The words the Evaluations tab and the review show for each choice, in the owner's phrasing rather than the
// JSON's.
public static class EvaluationWords
{
    public static string Category(EvaluationCategory category) => category switch
    {
        EvaluationCategory.LongConversation => "long conversation",
        EvaluationCategory.SeparateConversation => "separate conversation",
        EvaluationCategory.PassageOfTime => "passage of time",
        EvaluationCategory.Corrected => "corrected",
        EvaluationCategory.Contradictory => "contradictory",
        EvaluationCategory.Outdated => "outdated",
        EvaluationCategory.Control => "control",
        EvaluationCategory.Benchmark => "benchmark",
        _ => category.ToString()
    };

    public static string MemoryType(MemoryParameter memoryType) => memoryType switch
    {
        MemoryParameter.None => "none",
        MemoryParameter.Transcript => "transcript",
        MemoryParameter.Persistent => "persistent",
        _ => memoryType.ToString()
    };

    // The dissertation's names for the trials, for every place a person reads them; Ephemeral says nothing carries past the session, as Azure uses the word; the stored words above stay as they are, so old trials still read.
    public const string EphemeralName = "Ephemeral Memory Architecture";
    public const string PersistentName = "Persistent Memory Architecture";

    public const string EphemeralShortName = "Ephemeral";
    public const string PersistentShortName = "Persistent";

    // Transcript recall is part of PMA, not a fourth trial, so a trial stored as transcript is named as PMA's.
    public static string MemoryName(MemoryParameter memoryType) => memoryType switch
    {
        MemoryParameter.None => EphemeralName,
        MemoryParameter.Transcript => PersistentName + ", transcript recall",
        _ => PersistentName
    };

    public static string MemoryShortName(MemoryParameter memoryType) => memoryType switch
    {
        MemoryParameter.None => EphemeralShortName,
        MemoryParameter.Transcript => PersistentShortName + " (transcript recall)",
        _ => PersistentShortName
    };

    // A stored word back to the trial it names, or null for a word no trial has.
    public static MemoryParameter? MemoryTypeFromWord(string? word)
        => Enum.GetValues<MemoryParameter>().Cast<MemoryParameter?>().FirstOrDefault(memoryType => MemoryType(memoryType!.Value) == word);

    public static string StepKind(EvaluationStepKind kind) => kind switch
    {
        EvaluationStepKind.Question => "Question",
        EvaluationStepKind.Wait => "Wait",
        EvaluationStepKind.WaitUntilRecorded => "Wait until recorded",
        EvaluationStepKind.LoadHistory => "Load history",
        EvaluationStepKind.Judge => "Judge",
        _ => kind.ToString()
    };
}
