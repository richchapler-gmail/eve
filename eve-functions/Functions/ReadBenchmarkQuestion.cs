using System;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// read_benchmark_question: receives the benchmark and a question id; returns the question with its expected answer, date and sessions, or why it could not.
// eve-documentation/DECISIONS.md#decision-run-evaluation-orchestrates-pieces-that-know-no-trial-tables
public sealed class ReadBenchmarkQuestion
{
    private readonly Func<string, string, CancellationToken, Task<BenchmarkQuestion?>>? _read;

    public ReadBenchmarkQuestion(Func<string, string, CancellationToken, Task<BenchmarkQuestion?>>? read)
    {
        _read = read;
    }

    public async Task<BenchmarkQuestionRead> ReadAsync(EvaluationBenchmark? benchmark, string questionId, CancellationToken cancellationToken)
    {
        if (benchmark is null)
            return new BenchmarkQuestionRead(null, $"the step names question {questionId} but the evaluation names no benchmark");

        if (_read is null)
            return new BenchmarkQuestionRead(null, "the function app was built without a way to read benchmark questions");

        var question = await _read(benchmark.Flavor, questionId, cancellationToken).ConfigureAwait(false);
        return question is null
            ? new BenchmarkQuestionRead(null, $"question {questionId} is not in {EveTables.Questions} for {benchmark.Name} {benchmark.Flavor}; import the set on its page under Data")
            : new BenchmarkQuestionRead(question, string.Empty);
    }
}
