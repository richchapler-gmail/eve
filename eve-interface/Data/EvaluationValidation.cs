using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// What stops an evaluation being saved, as sentences the editor shows; an empty list means it can be saved.
public static class EvaluationValidation
{
    // Families, when given, are the catalog's; an evaluation naming a family the catalog has dropped is refused rather than run on a guess.
    public static IReadOnlyList<string> Problems(Evaluation evaluation, IReadOnlyCollection<string>? families = null)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        var tidy = EvaluationJson.Tidy(evaluation);
        var problems = new List<string>();

        if (tidy.Id.Length == 0)
            problems.Add("The evaluation needs an id.");

        if (tidy.Name.Length == 0)
            problems.Add("The evaluation needs a name.");

        if (tidy.Model.Length == 0)
            problems.Add("The evaluation needs a model.");
        else if (families is not null && !families.Contains(tidy.Model, StringComparer.OrdinalIgnoreCase))
            problems.Add($"\"{tidy.Model}\" is not a model family in the catalog.");
        if (tidy.JudgeModel is { Length: > 0 } judge && families is not null && !families.Contains(judge, StringComparer.OrdinalIgnoreCase))
            problems.Add($"The judge \"{judge}\" is not a model family in the catalog.");

        if (tidy.Runs < 1)
            problems.Add("Passes must be 1 or more.");

        if (tidy.CostCapUsd is decimal costCap && costCap <= 0m)
            problems.Add("The cost cap must be more than $0, or left blank for none.");

        if (tidy.TimeCapMinutes is <= 0)
            problems.Add("The time cap must be more than 0 minutes, or left blank for none.");

        // Every evaluation asks a benchmark's questions; one saved with written steps before benchmarks has none to play.
        if (tidy.Benchmark is not { } benchmark)
            problems.Add("The evaluation names no benchmark, so there is nothing to play.");
        else if (benchmark.QuestionIds.Count == 0)
            problems.Add("The evaluation names a benchmark but no questions from it.");

        return problems;
    }
}
