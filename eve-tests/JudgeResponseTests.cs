using System.Text.Json.Nodes;
using eve.Functions;
using eve.Data;
using Xunit;

namespace eve.Tests;

// judge_response on its own: one call through fnGenerate with the judge's own instruction, and its reply read into scores the one way every caller reads it.
public sealed class JudgeResponseTests
{
    private static readonly JudgeRequest Request = new("q1", "temporal-reasoning", false, "How many days ago did I adopt Rex?", "10 days", "Ten days ago.");

    private static string GoodReply()
        => new JsonObject
        {
            ["verdict"] = "yes",
            ["strict"] = "yes",
            ["accuracy"] = new JsonObject { ["score"] = 3, ["reason"] = "right" },
            ["depth"] = new JsonObject { ["score"] = 2, ["reason"] = "enough" },
            ["groundedness"] = new JsonObject { ["score"] = 3, ["reason"] = "from the history" },
            ["concision"] = new JsonObject { ["score"] = 3, ["reason"] = "short" }
        }.ToJsonString();

    private static JudgeResponse Judge(JsonObject output, List<GenerateArguments>? asked = null)
        => new((arguments, _) => { asked?.Add(arguments); return Task.FromResult(output); }, _ => Task.FromResult(CostRateTable.Empty));

    // The judge makes one model call, under its own caller and instruction and on the model the trial names, so its cost is charged to the judge.
    [Fact]
    public async Task ItAsksProcessOnceAsTheJudgeOnTheModelItIsGiven()
    {
        var asked = new List<GenerateArguments>();
        await Judge(new JsonObject { ["ok"] = true, ["response"] = GoodReply(), ["model"] = "claude-sonnet-5-5" }, asked)
            .ScoreAsync(Request, "claude-sonnet-5-5", "turn-1", CancellationToken.None);

        var call = Assert.Single(asked);
        Assert.Equal((ResponseJudge.Caller, "claude-sonnet-5-5", ResponseJudge.Instruction, "turn-1"), (call.Caller, call.Model, call.Instruction, call.TurnId));
    }

    // A well-formed reply from the judge becomes scores with no problem attached, so a good judgment is never thrown away.
    [Fact]
    public async Task AReplyItCanReadComesBackScored()
    {
        var score = await Judge(new JsonObject { ["ok"] = true, ["response"] = GoodReply(), ["model"] = "claude-sonnet-5-5" })
            .ScoreAsync(Request, "claude-sonnet-5-5", "turn-1", CancellationToken.None);

        Assert.NotNull(score.Scores);
        Assert.Equal((11, string.Empty), (ResponseJudge.Composite(score.Scores!), score.Problem));
    }

    // A judgment that cannot be made comes back unscored with why, so a run is never lost to its grader.
    [Theory]
    [InlineData("", ResponseJudge.NoJudgeModel)] // no judge model on the trial
    [InlineData("claude-sonnet-5-5", "the judge refused")] // fnGenerate answered not ok
    public async Task AJudgmentThatCannotBeMadeComesBackUnscoredWithWhy(string model, string expected)
    {
        var score = await Judge(new JsonObject { ["ok"] = false, ["failure"] = new JsonObject { ["message"] = "the judge refused" } })
            .ScoreAsync(Request, model, "turn-1", CancellationToken.None);

        Assert.Null(score.Scores);
        Assert.Contains(expected, score.Problem);
    }

    // A new evaluation's judge is never the family that answers, so no model grades its own answers; a different one is kept as it is.
    [Theory]
    [InlineData("Sonnet", "Sonnet", "Opus")] // the seat's judge is the answerer, so the first other family judges
    [InlineData("Opus", "Sonnet", "Opus")] // already different, kept
    public void ANewEvaluationsJudgeIsNeverTheAnsweringFamily(string judge, string answering, string expected)
        => Assert.Equal(expected, ResponseJudge.IndependentFamily(judge, answering, ["Sonnet", "Opus", "Haiku"]));
}
