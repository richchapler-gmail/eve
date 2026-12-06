using eve.Functions;
using Xunit;

namespace eve.Tests;

// check_recorded on its own: it answers for the turn it is asked about, and names the last trial turn only when it can read one.
public sealed class CheckRecordedTests
{
    // Wait until recorded asks about the turn it names and no other, so a trial never moves on because a different turn landed.
    [Theory]
    [InlineData("turn-in", true)] // Transcripts holds the turn
    [InlineData("turn-not-yet", false)] // the Event Hub has not delivered it yet
    public async Task ItAnswersForTheTurnItIsAsked(string turnId, bool expected)
    {
        var check = new CheckRecorded((id, _) => Task.FromResult(id == "turn-in"));

        Assert.Equal(expected, await check.CheckAsync(turnId, CancellationToken.None));
    }

    // With no way to read the last trial turn it names none, rather than inventing one.
    [Fact]
    public async Task WithoutAWayToReadItNamesNoLastTrialTurn()
        => Assert.Null(await new CheckRecorded((_, _) => Task.FromResult(true)).LastTrialTurnAsync(CancellationToken.None));

    // The last trial turn is the one it read, so the next step waits on the right turn.
    [Fact]
    public async Task ItNamesTheLastTrialTurnItReads()
        => Assert.Equal("turn-9", await new CheckRecorded((_, _) => Task.FromResult(true), _ => Task.FromResult<string?>("turn-9")).LastTrialTurnAsync(CancellationToken.None));
}
