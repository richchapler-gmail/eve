using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;

namespace eve.Data;

// An evaluation made from LongMemEval questions drawn at random, from one set and optionally one type: it names them by the benchmark's ids and carries no steps,
// because the questions and their histories are the benchmark's. eve-documentation/DECISIONS.md#decision-evaluations-are-data-made-in-the-app
public static class LongMemEvalEvaluation
{
    // What New draws unless told otherwise: one question, so a first look costs one answer and one judgment.
    public const int DefaultQuestionCount = 1;

    // A new benchmark evaluation's pause before each question.
    public const int DefaultPauseSeconds = 5;

    public const string BenchmarkName = "LongMemEval";

    // Null when the set gave no questions, which is a set not yet loaded.
    public static Evaluation? From(LongMemEvalFlavor flavor, IReadOnlyList<LongMemEvalQuestion> drawn, string revision, string id, string model, string savedBy, DateTimeOffset savedAt, string? questionType = null)
    {
        ArgumentNullException.ThrowIfNull(flavor);
        ArgumentNullException.ThrowIfNull(drawn);
        if (drawn.Count == 0)
            return null;

        var ids = drawn.Select(question => question.QuestionId).Where(questionId => questionId.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var types = drawn.Select(LongMemEvalWords.TypeLabel).Distinct(StringComparer.Ordinal).ToArray();
        return new Evaluation
        {
            Id = id,
            Version = 1,
            Name = $"{flavor.Title}: {ids.Length} random {(string.IsNullOrEmpty(questionType) ? string.Empty : questionType + " ")}question{(ids.Length == 1 ? string.Empty : "s")}",
            Description = $"Drawn at random from {flavor.Title}: {string.Join(", ", types)}.",
            Category = EvaluationCategory.Benchmark,
            Model = model,
            Runs = Evaluation.DefaultPasses,
            Trials = Evaluation.DefaultTrials,
            Source = flavor.Title,
            SavedAt = savedAt,
            SavedBy = savedBy,
            Steps = [],
            Benchmark = new EvaluationBenchmark { Name = flavor.Benchmark, Flavor = flavor.Id, Revision = revision, QuestionIds = ids }
        };
    }
}

// The three sizes an evaluation drawn from LongMemEval comes in, named for what each is for: a quick check while watching, an overnight comparison on one frozen set, and the whole benchmark over a weekend.
public enum LongMemEvalSize
{
    SmokeTest,
    ABTest,
    Full,
    // Last, so the names already stored keep their meaning; five random questions, a check of a change that takes minutes rather than hours.
    MegaSmokeTest,
    // One question named by its id, asked even when contested.
    NamedQuestion
}

public static class LongMemEvalSizes
{
    public static IReadOnlyList<LongMemEvalSize> All { get; } = [LongMemEvalSize.SmokeTest, LongMemEvalSize.NamedQuestion, LongMemEvalSize.MegaSmokeTest, LongMemEvalSize.ABTest, LongMemEvalSize.Full];

    // What a draw says when fewer questions are ready than it asked for, since it asks what is ready rather than waiting for the rest.
    public static string FewerReady(int ready, int asked)
        => $"{ready.ToString(CultureInfo.InvariantCulture)} of {asked.ToString(CultureInfo.InvariantCulture)} questions were ready, so it asks those {ready.ToString(CultureInfo.InvariantCulture)}.";

    // Five, so a change to the challenge's chain can be tried in one evening.
    public const int MegaSmokeTestQuestions = 5;

    public static string Name(LongMemEvalSize size) => size switch
    {
        LongMemEvalSize.SmokeTest => "Smoke Test",
        LongMemEvalSize.MegaSmokeTest => "Mega Smoke Test",
        LongMemEvalSize.NamedQuestion => "Named Question",
        LongMemEvalSize.ABTest => "A/B Test",
        _ => "Full"
    };

    public static string Label(LongMemEvalSize size) => size switch
    {
        LongMemEvalSize.SmokeTest => "Smoke Test (1 question)",
        LongMemEvalSize.MegaSmokeTest => "Mega Smoke Test (5 random questions)",
        LongMemEvalSize.NamedQuestion => "Named Question (1 question, by its id)",
        LongMemEvalSize.ABTest => "A/B Test (1 question set, the same mix of types in each)",
        _ => "Full (all 500)"
    };

    // "MemoryAgentBench Conflict Resolution Smoke Test 2026-12-06 0200": the source by its whole title, the size in words and the hour it was drawn,
    // Central, in plain words a file name can carry. An A/B Test adds its set, "Set 3 v1"; a named question its id.
    public static string NameOf(LongMemEvalFlavor flavor, LongMemEvalSize size, int? set, DateTimeOffset drawnAt, string version = LongMemEvalQuestionSets.Version, string? questionId = null)
    {
        ArgumentNullException.ThrowIfNull(flavor);
        string questionSet = size == LongMemEvalSize.ABTest && set is { } number ? $" Set {number} {version}" : string.Empty;
        string named = size == LongMemEvalSize.NamedQuestion && !string.IsNullOrWhiteSpace(questionId) ? " " + questionId.Trim() : string.Empty;
        return $"{flavor.Title} {SizeWords(size)}{questionSet}{named} {DisplayClock.InZone(drawnAt).ToString("yyyy-MM-dd HH'00'", CultureInfo.InvariantCulture)}";
    }

    private static string SizeWords(LongMemEvalSize size) => size switch
    {
        LongMemEvalSize.SmokeTest => "Smoke Test",
        LongMemEvalSize.MegaSmokeTest => "Mega Smoke Test",
        LongMemEvalSize.NamedQuestion => "Named Question",
        LongMemEvalSize.ABTest => "AB Test",
        _ => "Full"
    };

    // The drawn evaluation named for its size, its benchmark recording the size and question set, so editing it shows how it was drawn.
    public static Evaluation Named(Evaluation evaluation, LongMemEvalFlavor flavor, LongMemEvalSize size, int? set, DateTimeOffset drawnAt, string version = LongMemEvalQuestionSets.Version)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        ArgumentNullException.ThrowIfNull(flavor);
        string source = $"{LongMemEvalEvaluation.BenchmarkName} {flavor.Name}";
        int? questionSet = size == LongMemEvalSize.ABTest ? set : null;
        return evaluation with
        {
            Name = NameOf(flavor, size, questionSet, drawnAt, version, evaluation.Benchmark?.QuestionIds.FirstOrDefault()),
            Description = size switch
            {
                LongMemEvalSize.ABTest => $"Question set {questionSet} of {LongMemEvalQuestionSets.Count} ({version}) from {source}: the same count of every type as each other set, abstention its own, the same questions every time it is drawn.",
                LongMemEvalSize.Full => $"Every question in {source}.",
                LongMemEvalSize.NamedQuestion => $"Question {evaluation.Benchmark?.QuestionIds.FirstOrDefault()} from {source}, named by its id and asked even when contested.",
                _ => evaluation.Description
            },
            Benchmark = evaluation.Benchmark is { } benchmark
                ? benchmark with { Size = size, QuestionSet = questionSet, QuestionSetVersion = questionSet is null ? null : version }
                : null
        };
    }
}

