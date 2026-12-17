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

        // Every evaluation asks a benchmark's questions or the runner's own written ones; one saved with written steps before benchmarks has none to play.
        if (tidy.Benchmark is { } benchmark)
        {
            if (benchmark.QuestionIds.Count == 0)
                problems.Add("The evaluation names a benchmark but no questions from it.");
            if (tidy.Personal is not null)
                problems.Add("The evaluation asks a benchmark's questions and personal ones; it may ask one or the other.");
        }
        else if (tidy.Personal is not { } personal)
            problems.Add("The evaluation names no benchmark and no personal questions, so there is nothing to play.");
        else if (personal.Questions.Count == 0)
            problems.Add("The evaluation has personal questions but none written.");
        else if (personal.Questions.Any(question => string.IsNullOrWhiteSpace(question.Id) || string.IsNullOrWhiteSpace(question.Question) || string.IsNullOrWhiteSpace(question.Answer)))
            problems.Add("Every personal question needs an id, the question and the answer it should get.");
        else if (personal.Questions.Select(question => question.Id.Trim()).Distinct(StringComparer.Ordinal).Count() < personal.Questions.Count)
            problems.Add("Two personal questions share an id.");

        return problems;
    }
}
