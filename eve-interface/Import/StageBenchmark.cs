using System;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Deploy;

namespace maas.Import;

// stage_benchmark: receives one imported set; writes each of its questions not yet staged into StagedBenchmarkTurns, which Deploy All declares,
// a pass at a time, all in Data Explorer; returns how many questions are ready of how many. eve-documentation/DECISIONS.md#decision-a-benchmark-is-staged-once-and-copied-on-demand
public static class StageBenchmark
{
    public sealed record Outcome(long Ready, long Total, string Summary);

    public static async Task<Outcome> RunAsync(DataExplorerClient kusto, LongMemEvalFlavor flavor, IDeployStepLog log, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kusto);
        ArgumentNullException.ThrowIfNull(flavor);
        ArgumentNullException.ThrowIfNull(log);

        long total = ImportLongMemEval.Count(await kusto.QueryAsync(StagedBenchmarkTurns.QuestionCountQuery(flavor.Id), cancellationToken));
        if (total <= 0)
            throw new InvalidOperationException($"{flavor.Name} has no questions in {EveTables.Questions}; import it first.");

        long ready = ImportLongMemEval.Count(await kusto.QueryAsync(StagedBenchmarkTurns.ReadyQuery(flavor.Id), cancellationToken));
        var stagedAt = DateTimeOffset.UtcNow;
        for (int pass = 0; pass < StagedBenchmarkTurns.Passes && ready < total; pass++)
        {
            await IngestInBulk.RunAsync(kusto, $"staging {flavor.Name}, pass {pass + 1} of {StagedBenchmarkTurns.Passes}",
                StagedBenchmarkTurns.StageCommand(flavor.Id, pass, stagedAt), log, cancellationToken);
            ready = ImportLongMemEval.Count(await kusto.QueryAsync(StagedBenchmarkTurns.ReadyQuery(flavor.Id), cancellationToken));
            log.Step($"{flavor.Name}: {StagedBenchmarkTurns.ReadyLine(ready, total)}");
        }

        string summary = $"{flavor.Name}: {StagedBenchmarkTurns.ReadyLine(ready, total)}.";
        log.Success(summary);
        return new Outcome(ready, total, summary);
    }
}
