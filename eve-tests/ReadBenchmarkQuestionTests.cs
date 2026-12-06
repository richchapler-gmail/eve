using eve.Functions;
using eve.Data;
using Xunit;

namespace eve.Tests;

// read_benchmark_question on its own: the question it finds, or a reason that says what to do about it.
public sealed class ReadBenchmarkQuestionTests
{
    private static readonly EvaluationBenchmark Oracle = new() { Name = "LongMemEval", Flavor = "oracle", Revision = "r", QuestionIds = ["q1"] };

    private static readonly BenchmarkQuestion Found = new(
        new LongMemEvalQuestion("oracle", "q1", "temporal-reasoning", false, "How many days ago did I adopt Rex?", "10 days", "2023/05/30 (Tue) 10:00",
            ["s1"], ["2023/05/20 (Sat) 09:00"], ["q1-k1"], ["s1"], 2),
        new Dictionary<string, IReadOnlyList<LongMemEvalTurn>>());

    // A trial's question is read from its own benchmark's flavor, so an oracle trial never plays a question from another set.
    [Fact]
    public async Task ItReturnsTheQuestionItReadsFromTheBenchmarksFlavor()
    {
        string? askedFlavor = null;
        var (read, failure) = await new ReadBenchmarkQuestion((flavor, id, _) => { askedFlavor = flavor; return Task.FromResult<BenchmarkQuestion?>(id == "q1" ? Found : null); })
            .ReadAsync(Oracle, "q1", CancellationToken.None);

        Assert.Equal(("oracle", Found, string.Empty), (askedFlavor, read, failure));
    }

    // A question that cannot be read says why, so a trial stops with a reason rather than an empty step.
    [Theory]
    [InlineData(false, true, "the step names question q1 but the evaluation names no benchmark")] // a steps evaluation naming a benchmark question
    [InlineData(true, false, "the function app was built without a way to read benchmark questions")] // no reader in this build
    [InlineData(true, true, "question q1 is not in Questions for LongMemEval oracle; import the set on its page under Data")] // the set is not imported
    public async Task AQuestionItCannotReadComesBackWithWhy(bool hasBenchmark, bool hasReader, string expected)
    {
        var piece = new ReadBenchmarkQuestion(hasReader ? (_, _, _) => Task.FromResult<BenchmarkQuestion?>(null) : null);
        var (read, failure) = await piece.ReadAsync(hasBenchmark ? Oracle : null, "q1", CancellationToken.None);

        Assert.Null(read);
        Assert.Equal(expected, failure);
    }
}
