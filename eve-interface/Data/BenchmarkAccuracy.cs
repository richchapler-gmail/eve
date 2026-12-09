using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// Accuracy as LongMemEval's studies report it: the answers the benchmark's own yes or no passed, over the answers it judged; gains are
// percentage points over a baseline, the form the studies use, rather than the rarer relative improvement.
public static class BenchmarkAccuracy
{
    public static (int Correct, int Judged) Count(IEnumerable<RunAnswer> answers) => Count(answers, answer => answer.BenchmarkPassed);

    // The answers a verdict passed over the answers it judged: the benchmark's own, or the standardized one.
    public static (int Correct, int Judged) Count(IEnumerable<RunAnswer> answers, Func<RunAnswer, bool?> verdict)
    {
        var judged = answers.Where(answer => verdict(answer) is not null).ToArray();
        return (judged.Count(answer => verdict(answer) == true), judged.Length);
    }

    // Each pass is one replicate of the same questions, so accuracy is taken per pass over its questions and then averaged over the passes; counting
    // every pass's answers together would read one question asked three times as three questions.
    public static PassAccuracy OverPasses(IEnumerable<IEnumerable<RunAnswer>> passes) => OverPasses(passes, answer => answer.BenchmarkPassed);

    // Partial Credit as accuracy is read: each pass's mean credit over the answers that have one, then the mean over the passes.
    public static PassAccuracy PartialOverPasses(IEnumerable<IEnumerable<RunAnswer>> passes)
    {
        var counted = (passes ?? []).Select(pass => (pass ?? []).Where(answer => answer.Partial is not null).Select(answer => answer.Partial!.Credit).ToArray()).Where(credits => credits.Length > 0).ToArray();
        if (counted.Length == 0)
            return new PassAccuracy(null, 0, 0);
        var percents = counted.Select(credits => 100m * credits.Average()).ToArray();
        return new PassAccuracy(Math.Round(percents.Average(), 1, MidpointRounding.AwayFromZero), counted.Max(credits => credits.Length), counted.Length)
        {
            StandardDeviation = StandardDeviation.Rounded(StandardDeviation.OfSample(percents.Select(percent => (double)percent)))
        };
    }

    public static PassAccuracy OverPasses(IEnumerable<IEnumerable<RunAnswer>> passes, Func<RunAnswer, bool?> verdict)
    {
        var counted = (passes ?? []).Select(pass => Count(pass ?? [], verdict)).Where(count => count.Judged > 0).ToArray();
        if (counted.Length == 0)
            return new PassAccuracy(null, 0, 0);

        var percents = counted.Select(count => 100m * count.Correct / count.Judged).ToArray();
        decimal mean = percents.Average();
        return new PassAccuracy(Math.Round(mean, 1, MidpointRounding.AwayFromZero), counted.Max(count => count.Judged), counted.Length)
        {
            StandardDeviation = StandardDeviation.Rounded(StandardDeviation.OfSample(percents.Select(percent => (double)percent)))
        };
    }

    // "100% (1 question, mean of 3 passes)", or "67% (3 questions)" for one pass, or pending before anything is judged.
    public static string Text(PassAccuracy accuracy)
    {
        if (accuracy.Percent is not { } percent)
            return ResponseJudge.Unscored;

        string questions = accuracy.Questions == 1 ? "1 question" : $"{accuracy.Questions} questions";
        string passes = accuracy.Passes > 1 ? $", mean of {accuracy.Passes} passes" : string.Empty;
        return string.Create(CultureInfo.InvariantCulture, $"{percent:0.#}% ({questions}{passes})");
    }

    // The Analysis box's one line: the last memory's points over the first, or the gap in their scores when accuracy ties; the question count is
    // always said, so one question never reads as many. Null until anything is judged.
    public static string? Finding(IReadOnlyList<(string Name, PassAccuracy Accuracy)> byMemory, IReadOnlyList<double?>? scores = null)
    {
        var judged = (byMemory ?? []).Where(memory => memory.Accuracy.Percent is not null).ToArray();
        if (judged.Length == 0)
            return null;

        int questions = judged.Max(memory => memory.Accuracy.Questions);
        string on = questions == 1 ? "on 1 question" : $"on {questions} questions";
        if (byMemory!.Count >= 2 && byMemory[0].Accuracy.Percent is { } first && byMemory[^1].Accuracy.Percent is { } last)
        {
            if (first == last && scores is { Count: >= 2 } && scores[0] is { } firstScore && scores[^1] is { } lastScore && Math.Abs(lastScore - firstScore) >= 0.05)
                return string.Create(CultureInfo.InvariantCulture,
                    $"{byMemory[^1].Name} scored {Math.Abs(lastScore - firstScore):0.0} {(lastScore > firstScore ? "above" : "below")} {byMemory[0].Name}, both {last:0.#}% accurate, {on}");
            return $"{byMemory[^1].Name} {PointsOver(byMemory[^1].Accuracy, byMemory[0].Accuracy, byMemory[0].Name)}, {on}";
        }

        var only = judged[^1];
        return string.Create(CultureInfo.InvariantCulture, $"{only.Name} {only.Accuracy.Percent:0.#}%, {on}");
    }

    // The gain in points between two memories' pass means; empty when either side is not judged yet.
    public static string PointsOver(PassAccuracy accuracy, PassAccuracy baseline, string baselineName)
        => accuracy.Percent is { } percent && baseline.Percent is { } basePercent
            ? string.Create(CultureInfo.InvariantCulture, $"{(percent - basePercent >= 0 ? "+" : "-")}{Math.Abs(percent - basePercent):0.#} points over {baselineName}")
            : string.Empty;
}

// A memory's accuracy over a run: the mean of its passes' accuracy, how many questions each pass asked, and how many passes were judged.
// StandardDeviation is the passes' spread in points, null under two passes.
public sealed record PassAccuracy(decimal? Percent, int Questions, int Passes)
{
    public decimal? StandardDeviation { get; init; }
}

// The spread every claim of "at least two standard deviations" is measured against, Eve's taken over her passes and a study's from its own
// accuracy and n, since a study reports one run and no spread.
public static class StandardDeviation
{
    // Over n - 1, as the passes are a sample of the runs Eve could give; null under two values, since one value has no spread.
    public static double? OfSample(IEnumerable<double> values)
    {
        var all = (values ?? []).ToArray();
        if (all.Length < 2)
            return null;
        double mean = all.Average();
        return Math.Sqrt(all.Sum(value => (value - mean) * (value - mean)) / (all.Length - 1));
    }

    // A published accuracy's run-to-run spread in points, the binomial one of its accuracy over its n questions; null where n is not published.
    public static double? OfPublishedAccuracy(decimal accuracy, int? questions)
    {
        if (questions is not > 0)
            return null;
        double share = (double)accuracy / 100;
        return 100 * Math.Sqrt(share * (1 - share) / questions.Value);
    }

    // The spread of the gap between two results, each side's spread combined; a side with none known counts as none, and null when neither is known.
    public static double? OfGap(decimal? first, decimal? second)
        => first is null && second is null ? null : Math.Sqrt(Square(first ?? 0m) + Square(second ?? 0m));

    // To one place, as accuracy is shown.
    public static decimal? Rounded(double? deviation)
        => deviation is { } value ? Math.Round((decimal)value, 1, MidpointRounding.AwayFromZero) : null;

    // "± 1.2", or empty where there is no spread to show.
    public static string Text(decimal? deviation)
        => deviation is { } value ? string.Create(CultureInfo.InvariantCulture, $"± {value:0.0}") : string.Empty;

    private static double Square(decimal value) => (double)(value * value);
}

// One published LongMemEval result, kept so Eve's runs are read beside the studies, each named for its setting so Oracle is never set beside S unmarked.
// Benchmark says which benchmark the result was measured on, so a run is ranked only among results on the benchmark its questions came from.
public sealed record PublishedResult(string System, string Model, string Setting, decimal Accuracy, int? Questions, string Source, string Url, string Benchmark = LongMemEvalEvaluation.BenchmarkName);

// The reference set: published LongMemEval accuracy, as each source states it, gathered 2026-11-09. Oracle answers from the evidence sessions only; S
// reads the whole history of about 115k tokens, with a memory system or as full context.
public static class PublishedResults
{
    public const string Oracle = "oracle";
    public const string S = "s";

    public static readonly IReadOnlyList<PublishedResult> All =
    [
        new("Long-context reading", "GPT-4o", Oracle, 87.0m, 500, "Wu et al., LongMemEval, ICLR 2025", "https://arxiv.org/abs/2410.10813"),
        new("Long-context reading with chain-of-note", "GPT-4o", Oracle, 92.4m, 500, "Wu et al., LongMemEval, ICLR 2025", "https://arxiv.org/abs/2410.10813"),
        new("Oracle", "GPT-4o", Oracle, 82.4m, null, "Mastra, Observational Memory", "https://mastra.ai/research/observational-memory"),
        new("Full context", "GPT-4o", S, 60.6m, 500, "Wu et al., LongMemEval, ICLR 2025", "https://arxiv.org/abs/2410.10813"),
        new("Full context", "GPT-OSS-20B", S, 39.0m, null, "Hindsight, 2025", "https://arxiv.org/abs/2512.12818"),
        new("Zep", "GPT-4o", S, 71.2m, null, "Zep, 2025", "https://arxiv.org/abs/2501.13956"),
        new("Hindsight", "GPT-OSS-20B", S, 83.6m, null, "Hindsight, 2025", "https://arxiv.org/abs/2512.12818"),
        new("Mastra Observational Memory", "GPT-4o", S, 84.23m, null, "Mastra, Observational Memory", "https://mastra.ai/research/observational-memory"),
        // LoCoMo, the Mem0 paper's LLM-as-a-Judge scores over the four answered categories, gpt-4o-mini answering and judging (Chhikara et al., ECAI
        // 2025, Table 2), gathered 2026-11-15.
        new("Full context", "GPT-4o-mini", LoCoMoSetting, 72.90m, LoCoMoQuestions, "Chhikara et al., Mem0, ECAI 2025", Mem0Paper, LoCoMoName),
        new("Mem0 with graph memory", "GPT-4o-mini", LoCoMoSetting, 68.44m, LoCoMoQuestions, "Chhikara et al., Mem0, ECAI 2025", Mem0Paper, LoCoMoName),
        new("Mem0", "GPT-4o-mini", LoCoMoSetting, 66.88m, LoCoMoQuestions, "Chhikara et al., Mem0, ECAI 2025", Mem0Paper, LoCoMoName),
        new("Zep", "GPT-4o-mini", LoCoMoSetting, 65.99m, LoCoMoQuestions, "Chhikara et al., Mem0, ECAI 2025", Mem0Paper, LoCoMoName),
        new("LangMem", "GPT-4o-mini", LoCoMoSetting, 58.10m, LoCoMoQuestions, "Chhikara et al., Mem0, ECAI 2025", Mem0Paper, LoCoMoName),
        new("OpenAI memory", "GPT-4o-mini", LoCoMoSetting, 52.90m, LoCoMoQuestions, "Chhikara et al., Mem0, ECAI 2025", Mem0Paper, LoCoMoName),
        new("A-Mem", "GPT-4o-mini", LoCoMoSetting, 48.38m, LoCoMoQuestions, "Chhikara et al., Mem0, ECAI 2025", Mem0Paper, LoCoMoName)
    ];

    public const string LoCoMoName = "LoCoMo";
    // The Mem0 paper scores LoCoMo's four answered categories, 1,540 of its 1,986 questions, the adversarial fifth left out.
    public const int LoCoMoQuestions = 1540;
    public const string LoCoMoSetting = "locomo";
    private const string Mem0Paper = "https://arxiv.org/abs/2504.19413";

    // The benchmark an evaluation's set belongs to, by the set's id, so its comparison is made among that benchmark's results alone.
    public static string BenchmarkOf(string? flavorId)
        => LongMemEvalPublication.Flavors.FirstOrDefault(flavor => flavor.Id == (flavorId ?? string.Empty).Trim().ToLowerInvariant())?.Benchmark
           ?? LongMemEvalEvaluation.BenchmarkName;
}

// One row of the ranking: a published result or one of Eve's memories, with the strength of the model behind it.
// StandardDeviation is the row's spread in points: Eve's over her passes, a study's from its accuracy and n; null where it cannot be known.
public sealed record RankedResult(string Name, string Model, int? ModelIndex, string Setting, int? Questions, decimal Accuracy, bool IsEve)
{
    public decimal? StandardDeviation { get; init; }
    // A row drawn faded and empty while its answers are not yet judged.
    public bool IsGhost { get; init; }
}

// One headed group of the accuracy chart's rows.
public sealed record ChartGroup(string Name, IReadOnlyList<RankedResult> Rows);

// One study beside Eve's best memory on the Ranking page: the gap in points, the two-standard-deviation bar, what that says, and the questions
// a gap this size would need; Bar and QuestionsNeeded are null where they cannot be known.
public sealed record RankingVerdict(RankedResult Study, decimal Gap, decimal? Bar, string Verdict, int? QuestionsNeeded);

// Eve's memories ranked among the published results by accuracy, each row naming its model and that model's index, so a stronger model
// posting a weaker score is seen beside it.
public static class AccuracyRanking
{
    // The Artificial Analysis Intelligence Index of each model, as its pages showed on 2026-11-09; not yet all from one version of the index.
    public static readonly IReadOnlyDictionary<string, int> ModelIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["Claude Sonnet 5.5"] = 56,
        ["GPT-OSS-20B"] = 15,
        ["GPT-4o"] = 8
    };

    public const string ModelIndexNote = "Model: the Artificial Analysis Intelligence Index, higher is stronger; Claude Sonnet 5.5 from v4.3.2, GPT-4o (an estimate) and GPT-OSS-20B from earlier pages, so not yet one version.";

    // Eve's judged memories and every published result, highest accuracy first; on a tie Eve's row is first.
    // Only the results measured on the benchmark the set belongs to; a benchmark with none held ranks Eve alone, and Standing says so.
    public static IReadOnlyList<RankedResult> Rank(IEnumerable<(string Name, PassAccuracy Accuracy)> eve, string eveModelId, string setting)
    {
        string benchmark = PublishedResults.BenchmarkOf(setting);
        string model = ModelName(eveModelId);
        string flavor = (setting ?? string.Empty).Trim().ToLowerInvariant();
        var mine = (eve ?? [])
            .Where(memory => memory.Accuracy.Percent is not null)
            .Select(memory => new RankedResult(memory.Name, model, Index(model), flavor, memory.Accuracy.Questions, memory.Accuracy.Percent!.Value, true)
            {
                StandardDeviation = EveAgainstStudies(memory.Accuracy)
            });
        var published = PublishedResults.All
            .Where(result => result.Benchmark == benchmark)
            .Select(result => new RankedResult(StudyName(result), result.Model, Index(result.Model), result.Setting, result.Questions, result.Accuracy, false)
            {
                StandardDeviation = StandardDeviation.Rounded(StandardDeviation.OfPublishedAccuracy(result.Accuracy, result.Questions))
            });

        return mine.Concat(published)
            .OrderByDescending(row => row.Accuracy)
            .ThenByDescending(row => row.IsEve)
            .ToArray();
    }

    public const string Aggregated = "Comparable Scores";
    // eve's own rows carry no heading: they are what a run is read for, and their names already say which memory and which score.
    public const string Own = "";

    // The bars as Evaluation draws them, in two groups: each of eve's memories first, unheaded, as its Benchmark Score and its Partial Credit, a
    // ghost row, faded and empty, for either not yet judged, then the studies' totals under Aggregated.
    public static IReadOnlyList<ChartGroup> Grouped(IReadOnlyList<RankedResult> ranked, IReadOnlyList<string> memories, IEnumerable<(string Name, PassAccuracy Accuracy)> partialCredit)
    {
        var rows = ranked ?? [];
        var credits = (partialCredit ?? []).Where(memory => memory.Accuracy.Percent is not null).ToDictionary(memory => memory.Name, memory => memory.Accuracy);
        var eve = rows.FirstOrDefault(row => row.IsEve);
        var groups = new List<ChartGroup>();
        var studies = rows.Where(row => !row.IsEve).ToArray();
        var mine = new List<RankedResult>();
        foreach (string memory in memories ?? [])
        {
            var binary = rows.FirstOrDefault(row => row.IsEve && row.Name == memory);
            var ghost = new RankedResult(memory, eve?.Model ?? string.Empty, eve?.ModelIndex, eve?.Setting ?? string.Empty, null, 0m, true) { IsGhost = true };
            mine.Add(binary is null ? ghost with { Name = $"{memory} · Benchmark Score" } : binary with { Name = $"{binary.Name} · Benchmark Score" });
            mine.Add(credits.TryGetValue(memory, out var accuracy)
                ? (binary ?? ghost) with { Name = $"{memory} · Partial Credit", Accuracy = accuracy.Percent!.Value, Questions = accuracy.Questions, StandardDeviation = EveAgainstStudies(accuracy), IsGhost = false }
                : ghost with { Name = $"{memory} · Partial Credit" });
        }
        if (mine.Count > 0)
            groups.Add(new ChartGroup(Own, mine));
        // The studies after Eve's own, since they never change and her scores are what a run is read for.
        if (studies.Length > 0)
            groups.Add(new ChartGroup(Aggregated, studies));
        return groups;
    }

    // "Persistent ranked 8th of 10; the best, Long-context reading with chain-of-note · Wu et al., 92.4%": a rank, not a pick of runs, since
    // each of Eve's rows is already the mean of its passes.
    public static string Standing(IReadOnlyList<RankedResult> ranked)
    {
        var rows = (ranked ?? []).ToList();
        int eveAt = rows.FindIndex(row => row.IsEve);
        if (eveAt < 0)
            return "MaaS not ranked";
        var best = rows.FirstOrDefault(row => !row.IsEve);
        if (rows.All(row => row.IsEve))
            return "no published results held for this benchmark yet";
        string place = string.Create(CultureInfo.InvariantCulture, $"{rows[eveAt].Name} ranked {Ordinal(eveAt + 1)} of {rows.Count}");
        return best is null ? place : place + string.Create(CultureInfo.InvariantCulture, $"; the best, {best.Name}, {best.Accuracy:0.#}%") + Margin(rows[eveAt], best);
    }

    // Against a study that asked every question, Eve's uncertainty is mostly which questions her set drew, so her spread is that sampling, the
    // binomial one a study's is taken by, and her passes' spread combined; against her own other memories on the same questions, the passes' alone.
    public static decimal? EveAgainstStudies(PassAccuracy accuracy)
    {
        ArgumentNullException.ThrowIfNull(accuracy);
        if (accuracy.Percent is not { } percent)
            return null;
        // The binomial spread holds only with at least five right and five wrong answers expected; under that there is no spread to claim against.
        decimal right = percent / 100 * accuracy.Questions;
        if (right < 5 || accuracy.Questions - right < 5)
            return null;
        decimal? sampling = StandardDeviation.Rounded(StandardDeviation.OfPublishedAccuracy(percent, accuracy.Questions));
        return StandardDeviation.Rounded(StandardDeviation.OfGap(sampling, accuracy.StandardDeviation));
    }

    // Each study beside Eve's best memory, highest first: the gap, the bar it must clear, what that says, and how many questions would let this gap
    // clear it.
    public static IReadOnlyList<RankingVerdict> Verdicts(IReadOnlyList<RankedResult> ranked)
    {
        var eve = (ranked ?? []).FirstOrDefault(row => row.IsEve);
        if (eve is null)
            return [];
        return ranked!.Where(row => !row.IsEve).Select(study =>
        {
            decimal gap = eve.Accuracy - study.Accuracy;
            decimal? bar = eve.StandardDeviation is null || StandardDeviation.OfGap(eve.StandardDeviation, study.StandardDeviation) is not { } spread
                ? null
                : Math.Round((decimal)(2 * spread), 1, MidpointRounding.AwayFromZero);
            string verdict = bar is not { } clear ? "too few questions to say"
                : Math.Abs(gap) > clear ? (gap >= 0 ? "above, beyond two standard deviations" : "below, beyond two standard deviations")
                : "within two standard deviations, no difference shown";
            return new RankingVerdict(study, gap, bar, verdict, QuestionsNeeded(eve.Accuracy, study.Accuracy, study.StandardDeviation));
        }).ToArray();
    }

    // The fewest questions for a gap this size to clear two combined standard deviations, at the larger binomial spread of the two accuracies and
    // with Eve's passes left aside, and never fewer than five right and five wrong; null when the gap is zero or the study's own spread fills the bar.
    public static int? QuestionsNeeded(decimal eveAccuracy, decimal studyAccuracy, decimal? studyDeviation)
    {
        double half = Math.Abs((double)(eveAccuracy - studyAccuracy)) / 2;
        double study = (double)(studyDeviation ?? 0m);
        double room = half * half - study * study;
        if (room <= 0)
            return null;
        double Share(decimal accuracy) => (double)Math.Clamp(accuracy, 0m, 100m) / 100;
        double variance = Math.Max(Share(eveAccuracy) * (1 - Share(eveAccuracy)), Share(studyAccuracy) * (1 - Share(studyAccuracy)));
        int needed = (int)Math.Ceiling(variance * 10_000 / room);
        double rarer = Math.Min(Share(eveAccuracy), 1 - Share(eveAccuracy));
        return rarer > 0 ? Math.Max(needed, (int)Math.Ceiling(5 / rarer)) : null;
    }

    // "; 32 points below it, beyond two standard deviations (10.3 points)": whether Eve's gap to the best study clears the two standard deviations
    // the thesis claims, by the two rows' spreads combined; empty when Eve's is not known, so no verdict is made up from too few questions.
    public static string Margin(RankedResult eve, RankedResult study)
    {
        ArgumentNullException.ThrowIfNull(eve);
        ArgumentNullException.ThrowIfNull(study);
        if (eve.IsEve && eve.StandardDeviation is null)
            return string.Empty;
        if (StandardDeviation.OfGap(eve.StandardDeviation, study.StandardDeviation) is not { } spread)
            return string.Empty;
        decimal gap = eve.Accuracy - study.Accuracy;
        decimal bar = Math.Round((decimal)(2 * spread), 1, MidpointRounding.AwayFromZero);
        string side = gap >= 0 ? "above" : "below";
        string verdict = Math.Abs(gap) > bar ? "beyond" : "within";
        return string.Create(CultureInfo.InvariantCulture, $"; {Math.Abs(gap):0.#} points {side} it, {verdict} two standard deviations ({bar:0.#} points)");
    }

    // 1st, 2nd, 3rd, 4th, and 11th to 13th with th.
    public static string Ordinal(int number)
    {
        string suffix = (number % 100) is 11 or 12 or 13 ? "th" : (number % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
        return number.ToString(CultureInfo.InvariantCulture) + suffix;
    }

    // "claude-sonnet-5-5" reads "Claude Sonnet 5.5"; any other id is shown as it is.
    public static string ModelName(string? modelId)
    {
        var parts = (modelId ?? string.Empty).Trim().Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || !parts[0].Equals("claude", StringComparison.OrdinalIgnoreCase))
            return (modelId ?? string.Empty).Trim();
        return $"Claude {char.ToUpperInvariant(parts[1][0])}{parts[1][1..]} {string.Join(".", parts[2..])}";
    }

    // "Long-context reading · Wu et al.", so two results named alike are told apart by who reported them; "Zep" alone where the system is its source.
    public static string StudyName(PublishedResult result)
    {
        string source = result.Source.Split(',')[0].Trim();
        return result.System.StartsWith(source, StringComparison.OrdinalIgnoreCase) ? result.System : $"{result.System} · {source}";
    }

    // The line under a row's name: "GPT-4o · index 8 · Oracle · n = 500", each part left out when unknown.
    public static string Detail(RankedResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var parts = new List<string> { result.Model };
        if (result.ModelIndex is { } index)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"index {index}"));
        parts.Add(SettingWord(result.Setting));
        if (result.Questions is { } n)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"n = {n:N0}"));
        if (result.StandardDeviation is { } deviation)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"SD {deviation:0.0}"));
        return string.Join(" · ", parts.Where(part => part.Length > 0));
    }

    public static string SettingWord(string setting)
        => setting == PublishedResults.Oracle ? "Oracle" : setting == PublishedResults.S ? "S" : setting == PublishedResults.LoCoMoSetting ? "LoCoMo" : setting;

    private static int? Index(string model)
        => ModelIndex.TryGetValue(model, out int index) ? index : null;
}

// One judged answer of one pass of one memory, as the working shows it: the benchmark's yes or no, each criterion's points, their sum and the score out of ten.
public sealed record WorkingRow(string Memory, int Pass, string Verdict, IReadOnlyList<int?> Criteria, int? Sum, string Score)
{
    // "Q001", so a row is read against the same question in the other passes; empty where the answer's question is not known.
    public string Question { get; init; } = string.Empty;
}

// A memory's mean over its passes, the row under its passes in the working: how many answers the benchmark passed, each criterion's mean, the mean
// points and the score they make.
public sealed record WorkingMean(string Memory, string Verdict, IReadOnlyList<string> Criteria, string Points, string Score);

// The arithmetic behind every number on a run, shown rather than asserted: each answer's points and how they become its score, and how each memory's
// score and accuracy are taken over the passes.
public static class RunWorking
{
    // One row per answer, by memory then pass, each criterion in ResponseJudge.Criteria's order; an unjudged answer has empty points and a pending score.
    public static IReadOnlyList<WorkingRow> Rows(IEnumerable<(string Memory, int Pass, IReadOnlyList<RunAnswer> Answers)> passes, Func<RunAnswer, string>? questionOf = null)
        => (passes ?? [])
            .SelectMany(pass => (pass.Answers ?? []).Select(answer => new WorkingRow(
                pass.Memory,
                pass.Pass,
                answer.BenchmarkPassed is { } passed ? (passed ? "yes" : "no") : ResponseJudge.Unscored,
                ResponseJudge.Criteria.Select(name => answer.Criteria.FirstOrDefault(score => score.Criterion == name)?.Score).ToArray(),
                answer.Composite,
                answer.Composite is { } composite ? ResponseJudge.ScoreText(composite) : ResponseJudge.Unscored) { Question = questionOf?.Invoke(answer) ?? string.Empty }))
            .ToArray();

    // Each answer's question label, "Q001", found by the answer itself, since an answer row does not carry its question's number.
    public static Func<RunAnswer, string> QuestionLabels(IEnumerable<RunQuestion> questions)
    {
        var labels = new Dictionary<RunAnswer, string>(ReferenceEqualityComparer.Instance);
        foreach (var question in questions ?? [])
            foreach (var answer in question.Answers)
                labels[answer] = BuildReport.QuestionLabel(question.Number);
        return answer => labels.TryGetValue(answer, out string? label) ? label : string.Empty;
    }

    // A group's means on one line: "Score 4.6 · 15 of 144 yes · Points 5.57 / 12 · Accuracy 0.33 · Depth 0.31 · Groundedness 2.91 · Concision 2.02".
    public static string MeanLine(WorkingMean mean)
    {
        ArgumentNullException.ThrowIfNull(mean);
        var parts = new List<string> { $"Score {mean.Score}", mean.Verdict, $"Points {mean.Points}" };
        parts.AddRange(ResponseJudge.Criteria.Select((criterion, index) => $"{ResponseJudge.ShownName(criterion)} {mean.Criteria[index]}"));
        return string.Join(" · ", parts);
    }

    // One memory's rows taken together; a criterion or points no answer was judged on reads pending.
    public static WorkingMean Mean(string memory, IReadOnlyList<WorkingRow> rows)
    {
        var judged = (rows ?? []).Where(row => row.Sum is not null).ToArray();
        string Of(IEnumerable<int> values) => values.ToArray() is { Length: > 0 } some ? some.Average().ToString("0.##", CultureInfo.InvariantCulture) : ResponseJudge.Unscored;
        int verdicts = (rows ?? []).Count(row => row.Verdict is "yes" or "no");
        return new WorkingMean(
            memory,
            verdicts == 0 ? ResponseJudge.Unscored : $"{(rows ?? []).Count(row => row.Verdict == "yes").ToString(CultureInfo.InvariantCulture)} of {verdicts.ToString(CultureInfo.InvariantCulture)} yes",
            Enumerable.Range(0, ResponseJudge.Criteria.Count).Select(index => Of(judged.Select(row => row.Criteria[index]).Where(score => score is not null).Select(score => score!.Value))).ToArray(),
            judged.Length == 0 ? ResponseJudge.Unscored : $"{Of(judged.Select(row => row.Sum!.Value))} / {ResponseJudge.HighestCompositeScore.ToString(CultureInfo.InvariantCulture)}",
            judged.Length == 0 ? ResponseJudge.Unscored : ResponseJudge.ScoreText(judged.Average(row => (double)row.Sum!.Value)));
    }

    // "Persistent score: (8 + 5 + 5) / 3 answers = 6 of 12, × 10 / 12 = 5.0", the mean of every judged answer across the passes, as the run's score is taken.
    public static string ScoreLine(string memory, IEnumerable<RunAnswer> answers)
    {
        var points = (answers ?? []).Where(answer => answer.Composite is not null).Select(answer => answer.Composite!.Value).ToArray();
        if (points.Length == 0)
            return $"{memory} score: {ResponseJudge.Unscored}";

        double mean = points.Average();
        return string.Create(CultureInfo.InvariantCulture,
            $"{memory} score: ({string.Join(" + ", points)}) / {points.Length} {(points.Length == 1 ? "answer" : "answers")} = {mean:0.##} of {ResponseJudge.HighestCompositeScore}, × 10 / {ResponseJudge.HighestCompositeScore} = {ResponseJudge.ScoreText(mean)}");
    }

    // "Persistent accuracy: pass 1 1 of 1 = 100%, pass 2 0 of 1 = 0%, pass 3 0 of 1 = 0%; (100 + 0 + 0) / 3 passes = 33.3%", as OverPasses takes it.
    public static string AccuracyLine(string memory, IEnumerable<IEnumerable<RunAnswer>> passes)
    {
        var all = (passes ?? []).Select(pass => (pass ?? []).ToArray()).ToArray();
        var counted = all.Select((pass, index) => (Pass: index + 1, Count: BenchmarkAccuracy.Count(pass))).Where(item => item.Count.Judged > 0).ToArray();
        if (counted.Length == 0)
            return $"{memory} accuracy: {ResponseJudge.Unscored}";

        var percents = counted.Select(item => 100m * item.Count.Correct / item.Count.Judged).ToArray();
        string each = string.Join(", ", counted.Select((item, index) => string.Create(CultureInfo.InvariantCulture, $"pass {item.Pass} {item.Count.Correct} of {item.Count.Judged} = {percents[index]:0.#}%")));
        var accuracy = BenchmarkAccuracy.OverPasses(all);
        return string.Create(CultureInfo.InvariantCulture,
            $"{memory} accuracy: {each}; ({string.Join(" + ", percents.Select(percent => percent.ToString("0.#", CultureInfo.InvariantCulture)))}) / {counted.Length} {(counted.Length == 1 ? "pass" : "passes")} = {accuracy.Percent:0.#}%");
    }
}

// How much a memory's passes vary on the same questions: how often the answers differ, how far the scores spread, and how often the benchmark's
// verdict splits.
public static class RunVariability
{
    // Each pass's answers in question order, so the nth answer of every pass is the same question asked again.
    public static string Line(string memory, IReadOnlyList<IReadOnlyList<RunAnswer>> passes)
    {
        var all = (passes ?? []).Where(pass => pass.Count > 0).ToArray();
        if (all.Length < 2)
            return $"{memory}: one pass, nothing to compare";

        int questions = all.Min(pass => pass.Count);
        int differed = 0, split = 0;
        var spreads = new List<double>();
        var deviations = new List<double>();
        int distinctTotal = 0;
        for (int question = 0; question < questions; question++)
        {
            var asked = all.Select(pass => pass[question]).ToArray();
            int distinct = asked.Select(answer => Normalized(answer.Response)).Distinct(StringComparer.Ordinal).Count();
            distinctTotal += distinct;
            var scores = asked.Where(answer => answer.Composite is not null).Select(answer => ResponseJudge.OutOfTen(answer.Composite!.Value)).ToArray();
            double spread = scores.Length > 1 ? scores.Max() - scores.Min() : 0;
            if (distinct > 1 || spread > 0)
                differed++;
            if (scores.Length > 1)
            {
                spreads.Add(spread);
                double mean = scores.Average();
                deviations.Add(Math.Sqrt(scores.Average(score => (score - mean) * (score - mean))));
            }
            var verdicts = asked.Where(answer => answer.BenchmarkPassed is not null).Select(answer => answer.BenchmarkPassed!.Value).Distinct().Count();
            if (verdicts > 1)
                split++;
        }

        string of = questions == 1 ? "1 question" : $"{questions} questions";
        string distinctText = questions == 1
            ? $", {distinctTotal} different {(distinctTotal == 1 ? "answer" : "answers")} in {all.Length} passes"
            : string.Empty;
        string spreadText = spreads.Count == 0
            ? "scores pending"
            : string.Create(CultureInfo.InvariantCulture, $"score spread {spreads.Average():0.0}, standard deviation {deviations.Average():0.0}");
        return $"{memory}: answers differed on {differed} of {of}{distinctText}; {spreadText}; the benchmark's verdict split on {split} of {of}";
    }

    // Two answers are the same answer when they read the same, whatever their spacing and case.
    private static string Normalized(string? response)
        => string.Join(' ', (response ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
}

// One question's result for one memory over its passes: its mean score, what each pass scored, the lowest-scoring answer, what the judge
// said of it; every question shows it, and a memory's lowest five are the challenge's evidence.
public sealed record QuestionResult(
    string Memory,
    string Label,
    string QuestionId,
    string QuestionType,
    string Prompt,
    string ExpectedAnswer,
    double Score,
    int Passed,
    int Judged,
    string Response,
    string Judgment,
    int LowestPass,
    double LowestScore,
    IReadOnlyList<double> PassScores,
    IReadOnlyList<int> PassNumbers,
    int Number,
    string Given);

// Each memory's lowest scores, so a run says which questions to look at first; the chain of evidence says why.
public static class WorstOffenders
{
    // Five, as the judge's look for what they share is asked of five.
    public const int Count = 5;

    // Per memory that remembers, in the order the passes name them, its count lowest mean scores; ties go to fewer passed, then the earlier question.
    // Ephemeral is left out, since it has no memory to fail with. A question left out, such as a contested one, is never among them.
    public static IReadOnlyList<QuestionResult> Of(IEnumerable<RunQuestion> questions, IEnumerable<(string Memory, int Pass, IReadOnlyList<RunAnswer> Answers)> passes, int count = Count, IReadOnlyCollection<string>? leaveOut = null)
        => Results((questions ?? []).Where(question => leaveOut is null || !leaveOut.Contains(question.QuestionId)), (passes ?? []).Where(pass => pass.Memory != EvaluationWords.EphemeralShortName))
            .GroupBy(result => result.Memory)
            .SelectMany(memory => memory
                .OrderBy(result => result.Score)
                .ThenBy(result => result.Passed)
                .ThenBy(result => result.Label, StringComparer.Ordinal)
                .Take(Math.Max(0, count)))
            .ToArray();

    // Every judged question's result for every memory, memories in the order the passes name them and questions in their order; a question
    // asked by more than one run is one question, taken by its id.
    public static IReadOnlyList<QuestionResult> Results(IEnumerable<RunQuestion> questions, IEnumerable<(string Memory, int Pass, IReadOnlyList<RunAnswer> Answers)> passes)
    {
        var all = (questions ?? []).ToArray();
        // Each memory's trials and the pass each one played, so the lowest answer can say which pass it was.
        var byMemory = (passes ?? [])
            .GroupBy(pass => pass.Memory)
            .Select(memory => (Memory: memory.Key, Trials: memory
                .SelectMany(pass => pass.Answers.Select(answer => (answer.TrialId, pass.Pass)))
                .GroupBy(trial => trial.TrialId, StringComparer.Ordinal)
                .ToDictionary(trial => trial.Key, trial => trial.First().Pass, StringComparer.Ordinal)))
            .ToArray();
        var asked = all.GroupBy(question => question.QuestionId.Length > 0 ? question.QuestionId : BuildReport.QuestionLabel(question.Number), StringComparer.Ordinal).ToArray();

        var results = new List<QuestionResult>();
        foreach (var (memory, trials) in byMemory)
        {
            results.AddRange(asked
                .Select(question =>
                {
                    var first = question.OrderBy(candidate => candidate.Number).First();
                    var answers = question.SelectMany(candidate => candidate.Answers).Where(answer => trials.ContainsKey(answer.TrialId) && answer.Composite is not null)
                        .OrderBy(answer => trials[answer.TrialId]).ToArray();
                    if (answers.Length == 0)
                        return null;
                    var lowest = answers.OrderBy(answer => answer.Composite!.Value).ThenBy(answer => trials[answer.TrialId]).First();
                    double OutOfTen(RunAnswer answer) => Math.Round(ResponseJudge.OutOfTen(answer.Composite!.Value), 1, MidpointRounding.AwayFromZero);
                    return new QuestionResult(
                        memory,
                        BuildReport.QuestionLabel(first.Number),
                        first.QuestionId,
                        first.QuestionType,
                        first.Prompt,
                        first.ExpectedAnswer,
                        Math.Round(ResponseJudge.OutOfTen(answers.Average(answer => (double)answer.Composite!.Value)), 1, MidpointRounding.AwayFromZero),
                        answers.Count(answer => answer.BenchmarkPassed == true),
                        answers.Length,
                        lowest.Response,
                        lowest.JudgmentDetail.Length > 0 ? lowest.JudgmentDetail : lowest.Judgment,
                        trials[lowest.TrialId],
                        OutOfTen(lowest),
                        answers.Select(OutOfTen).ToArray(),
                        answers.Select(answer => trials[answer.TrialId]).ToArray(),
                        first.Number,
                        lowest.PackedPrompt);
                })
                .OfType<QuestionResult>()
                .OrderBy(result => result.Label, StringComparer.Ordinal));
        }
        return results;
    }

    // "pass 1 3.3 · pass 2 2.5 · pass 3 4.2 · SD 0.9", in pass order, the passes' spread last where there are two or more.
    public static string PassScoresLine(QuestionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var parts = result.PassNumbers.Zip(result.PassScores, (pass, score) => string.Create(CultureInfo.InvariantCulture, $"pass {pass} {score:0.0}")).ToList();
        if (ScoreDeviation(result) is { } deviation)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"SD {deviation:0.0}"));
        return string.Join(" · ", parts);
    }

    // How far a question's pass scores spread, out of ten; null under two passes.
    public static decimal? ScoreDeviation(QuestionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return StandardDeviation.Rounded(StandardDeviation.OfSample(result.PassScores));
    }
}
