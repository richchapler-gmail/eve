using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// The steps a trial plays, four or five per question built from a benchmark evaluation's question ids.
// Built rather than saved, so the evaluation stays the benchmark's ids and a trial still decides every step from its snapshot alone:
// eve-documentation/DECISIONS.md#decision-longmemeval-is-played-as-its-studies-play-it
public static class PlayedSteps
{
    public static IReadOnlyList<EvaluationStep> Of(Evaluation? evaluation)
    {
        if (evaluation is null)
            return [];

        return evaluation.Benchmark is { } benchmark ? ForBenchmark(benchmark)
            : evaluation.Personal is { } personal ? ForPersonal(personal)
            : [];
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

    // Per question: ask it of the runner's own memory, then judge the answer; there is no history to load, since the memory is already there.
    public static IReadOnlyList<EvaluationStep> ForPersonal(PersonalQuestions personal)
    {
        ArgumentNullException.ThrowIfNull(personal);
        return (personal.Questions ?? [])
            .Where(question => !string.IsNullOrWhiteSpace(question.Id))
            .SelectMany(question => new[]
            {
                new EvaluationStep { Kind = EvaluationStepKind.Question, QuestionId = question.Id },
                new EvaluationStep { Kind = EvaluationStepKind.Judge, QuestionId = question.Id }
            })
            .ToArray();
    }

    public static int QuestionCount(Evaluation? evaluation)
        => (evaluation?.Benchmark?.QuestionIds ?? []).Count(id => !string.IsNullOrWhiteSpace(id))
            + (evaluation?.Personal?.Questions ?? []).Count(question => !string.IsNullOrWhiteSpace(question.Id));
}
