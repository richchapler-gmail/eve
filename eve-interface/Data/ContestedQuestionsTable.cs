using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// A question's latest contest row, the one that stands.
public sealed record ContestStanding(string Source, string QuestionId, bool Contested, string By, string Because, string Reference, DateTimeOffset At);

// The ContestedQuestions table, beside the benchmark's own tables so reloading LongMemEval or another source never overwrites a contest.
// eve-documentation/DECISIONS.md#decision-contested-questions-are-a-table-of-their-own-that-every-draw-reads
public static class ContestedQuestionsTable
{
    // The ids whose latest row for this source, or for every source when none is named, is contested; every benchmark's ids are distinct, so
    // one list serves every draw. Fuzzy with an empty row set, so a draw made before Deploy has created the table reads as nothing contested.
    public static string ContestedIdsQuery(string? source = null)
        => $"union isfuzzy=true {EveTables.ContestedQuestions}, (datatable(Source: string, QuestionId: string, Contested: bool, ContestedAt: datetime)[]) " +
           (source is null ? string.Empty : $"| where Source == {KustoText.Quote(source)} ") +
           "| summarize arg_max(ContestedAt, Contested) by Source, QuestionId | where Contested | project QuestionId";

    // The benchmark a question id belongs to, by the shape LoCoMo's rewrite gives its ids, so a contest is filed under its own source.
    public static string SourceOf(string questionId)
    {
        string id = questionId ?? string.Empty;
        return id.StartsWith("conv-", StringComparison.Ordinal) ? LoCoMoConversion.Benchmark
            : id.StartsWith("perltqa_", StringComparison.Ordinal) ? PerLTQAConversion.Benchmark
            : id.StartsWith("beam_", StringComparison.Ordinal) ? BEAMConversion.Benchmark
            : System.Text.RegularExpressions.Regex.IsMatch(id, @"_r\d{3}_q\d{3}$") ? MemoryAgentBenchConversion.Benchmark
            : LongMemEvalEvaluation.BenchmarkName;
    }

    public static string ReferenceOf(string source) => source switch
    {
        LoCoMoConversion.Benchmark => LoCoMoReference,
        MemoryAgentBenchConversion.Benchmark => MemoryAgentBenchReference,
        PerLTQAConversion.Benchmark => PerLTQAReference,
        BEAMConversion.Benchmark => BEAMReference,
        _ => LongMemEvalReference
    };

    public const string BEAMReference =
        "Tavakoli, M., Salemi, A., Ye, C., Abdalla, M., Zamani, H., & Mitchell, J. R. (2026). Beyond a million tokens: Benchmarking and enhancing long-term memory in LLMs. " +
        "In International Conference on Learning Representations (ICLR 2026). https://arxiv.org/abs/2510.27246";

    public const string PerLTQAReference =
        "Du, Y., Wang, H., Zhao, Z., Liang, B., Wang, B., Zhong, W., Wang, Z., & Wong, K.-F. (2024). PerLTQA: A personal long-term memory dataset for memory classification, retrieval, and fusion in question answering. " +
        "In Proceedings of the 10th SIGHAN Workshop on Chinese Language Processing (SIGHAN-10) (pp. 152-164). Association for Computational Linguistics. https://arxiv.org/abs/2402.16288";

    public const string MemoryAgentBenchReference =
        "Hu, Y., Wang, Y., & McAuley, J. (2025). Evaluating memory in LLM agents via incremental multi-turn interactions [Preprint]. arXiv. https://arxiv.org/abs/2507.05257";

    public const string LoCoMoReference =
        "Maharana, A., Lee, D.-H., Tulyakov, S., Bansal, M., Barbieri, F., & Fang, Y. (2024). Evaluating very long-term conversational memory of LLM agents. " +
        "In Proceedings of the 62nd Annual Meeting of the Association for Computational Linguistics (ACL 2024). https://arxiv.org/abs/2402.17753";

    // Every question's latest row, contested or withdrawn, with who, why and when; Questions shows it beside each question.
    public static string StandingsQuery
        => $"union isfuzzy=true {EveTables.ContestedQuestions}, (datatable(Source: string, QuestionId: string, Contested: bool, ContestedBy: string, ContestedBecause: string, Reference: string, ContestedAt: datetime)[]) " +
           "| summarize arg_max(ContestedAt, *) by Source, QuestionId";

    public static IReadOnlyDictionary<string, ContestStanding> ReadStandings(IReadOnlyList<KustoRow> rows)
    {
        var standings = new Dictionary<string, ContestStanding>(StringComparer.Ordinal);
        foreach (var row in rows ?? [])
        {
            string id = row.Text("QuestionId") ?? string.Empty;
            if (id.Length == 0)
                continue;
            var standing = new ContestStanding(row.Text("Source") ?? string.Empty, id, row.Flag("Contested"), row.Text("ContestedBy") ?? string.Empty,
                row.Text("ContestedBecause") ?? string.Empty, row.Text("Reference") ?? string.Empty, row.Time("ContestedAt") ?? DateTimeOffset.MinValue);
            if (!standings.TryGetValue(id, out var held) || standing.At > held.At)
                standings[id] = standing;
        }
        return standings;
    }

    // What a contest says on screen: contested or withdrawn, by whom and on what day, then why; a question never contested says so.
    public static string StandingLine(ContestStanding? standing)
        => standing is null ? "Not contested."
            : $"{(standing.Contested ? "Contested" : "Contest withdrawn")} by {(standing.By.Length > 0 ? standing.By : "an unnamed hand")} on " +
              $"{standing.At.UtcDateTime:yyyy-MM-dd}: {standing.Because}";

    // A contest is written only with its reason; the line says what is missing, or null when it can be written.
    public static string? MissingReason(bool contested, string? because)
        => (because ?? string.Empty).Trim().Length > 0 ? null
            : contested ? "Say why the expected answer is wrong, then Contest." : "Say why the contest is withdrawn, then Withdraw.";

    public static IReadOnlySet<string> ReadIds(IReadOnlyList<KustoRow> rows)
        => (rows ?? []).Select(row => row.Text("QuestionId") ?? string.Empty).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);

    // A question named on purpose is asked even when contested; every other benchmark evaluation leaves its contested questions out. One
    // saved with Include contested asks them too.
    public static bool Skips(Evaluation evaluation)
        => evaluation?.Benchmark is { } benchmark && benchmark.Size != LongMemEvalSize.NamedQuestion && benchmark.IncludeContested != true;

    public static IReadOnlyList<string> ContestedIn(Evaluation evaluation, IReadOnlySet<string> contested)
        => Skips(evaluation) ? evaluation.Benchmark!.QuestionIds.Where(contested.Contains).ToArray() : [];

    // The evaluation as a run plays it: its benchmark's ids without the contested ones, everything else as saved.
    public static Evaluation WithoutContested(Evaluation evaluation, IReadOnlySet<string> contested)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        ArgumentNullException.ThrowIfNull(contested);
        if (ContestedIn(evaluation, contested).Count == 0)
            return evaluation;
        var benchmark = evaluation.Benchmark!;
        return evaluation with { Benchmark = benchmark with { QuestionIds = benchmark.QuestionIds.Where(id => !contested.Contains(id)).ToArray() } };
    }

    // The work every LongMemEval contest cites, as the seeded contest does.
    public const string LongMemEvalReference =
        "Wu, D., Wang, H., Yu, W., Zhang, Y., Chang, K.-W., & Yu, D. (2025). LongMemEval: Benchmarking chat assistants on long-term interactive memory. " +
        "In Proceedings of the Thirteenth International Conference on Learning Representations (ICLR 2025). https://arxiv.org/abs/2410.10813";

    // One contest row, appended; a later row withdrawing it is the same with Contested false, since a question's standing is its latest row.
    public static string AppendCommand(string source, string questionId, bool contested, string by, string because, string reference, DateTimeOffset at)
        => AppendCommand([new ContestStanding(source, questionId, contested, by, because, reference, at)]);

    // Many rows in one command, so a whole audit is filed at once.
    public static string AppendCommand(IEnumerable<ContestStanding> rows)
        => $".set-or-append {EveTables.ContestedQuestions} <|\n" +
           "datatable(Source: string, QuestionId: string, Contested: bool, ContestedBy: string, ContestedBecause: string, Reference: string, ContestedAt: datetime)\n[\n" +
           string.Join(",\n", rows.Select(row =>
               $"\t{KustoText.Quote(row.Source)}, {KustoText.Quote(row.QuestionId)}, {(row.Contested ? "true" : "false")}, {KustoText.Quote(row.By)}, " +
               $"{KustoText.Quote(row.Because.Trim())}, {KustoText.Quote(row.Reference)}, datetime({row.At.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffffffZ})")) +
           "\n]";
}
