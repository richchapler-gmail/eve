using System;
using System.Collections.Generic;
using System.Linq;

namespace eve.Data;

// The steps a trial plays: an evaluation's own steps, or, for a benchmark evaluation, four per question built from the question ids.
// Built rather than saved, so the evaluation stays the benchmark's ids and a trial still decides every step from its snapshot alone:
// eve-documentation/DECISIONS.md#decision-longmemeval-is-played-as-its-studies-play-it
public static class PlayedSteps
{
    public static IReadOnlyList<EvaluationStep> Of(Evaluation? evaluation)
    {
        if (evaluation is null)
            return [];

        return evaluation.Benchmark is { } benchmark ? ForBenchmark(benchmark) : evaluation.Steps ?? [];
    }

    // Per question: load its history into memory, wait until the last loaded turn reaches Transcripts, pause for the evaluation's pause where it
    // has one, ask it, then judge the answer.
    public static IReadOnlyList<EvaluationStep> ForBenchmark(EvaluationBenchmark benchmark)
    {
        ArgumentNullException.ThrowIfNull(benchmark);
        int pause = Math.Max(0, benchmark.PauseSeconds ?? 0);
        return (benchmark.QuestionIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .SelectMany(id => new[]
            {
                new EvaluationStep { Kind = EvaluationStepKind.LoadHistory, QuestionId = id },
                new EvaluationStep { Kind = EvaluationStepKind.WaitUntilRecorded, QuestionId = id },
                pause > 0 ? new EvaluationStep { Kind = EvaluationStepKind.Wait, QuestionId = id, Seconds = pause } : null,
                new EvaluationStep { Kind = EvaluationStepKind.Question, QuestionId = id },
                new EvaluationStep { Kind = EvaluationStepKind.Judge, QuestionId = id }
            })
            .OfType<EvaluationStep>()
            .ToArray();
    }

    public static int QuestionCount(Evaluation? evaluation)
        => evaluation?.Benchmark is { } benchmark
            ? (benchmark.QuestionIds ?? []).Count(id => !string.IsNullOrWhiteSpace(id))
            : (evaluation?.Steps ?? []).Count(step => step.Kind == EvaluationStepKind.Question);
}
