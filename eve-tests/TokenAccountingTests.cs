using maas.Data;

namespace maas.Tests;

// Guards runtime token accounting: model calls are charged to their own ledger and totals retain the usage breakdown.
public sealed class TokenAccountingTests
{

    // ---- the ledger --------------------------------------------------------------------------

    // Every call a turn makes is counted in its total, so the turn's cost is never one call short.
    [Fact]
    public void TheLedgerTotalsEveryCallItWasCharged()
    {
        var ledger = new TokenLedger();
        ledger.Record("interpretation", new TokenUsage(300, 40));
        ledger.Record("query plan", new TokenUsage(250, 30));
        ledger.Record("mention extraction", new TokenUsage(280, 35));
        ledger.Record("answer", new TokenUsage(1400, 120));

        Assert.Equal(4, ledger.CallCount);
        Assert.Equal(2230, ledger.Total.InputTokens);
        Assert.Equal(225, ledger.Total.OutputTokens);
        Assert.Equal(2455, ledger.Total.TotalTokens);
    }

    // ---- thinking tokens ---------------------------------------------------------------------

    // Two calls that reasoned must not lose their thinking when they are added together, or an arm's
    // total would depend on whether it was summed or read one call at a time.
    [Fact]
    public void AddingUsagesKeepsThinkingSeparate()
    {
        var total = new TokenUsage(100, 20, 30) + new TokenUsage(5, 6, 7);

        Assert.Equal(105, total.InputTokens);
        Assert.Equal(26, total.OutputTokens);
        Assert.Equal(37, total.ThinkingTokens);
        Assert.Equal(168, total.TotalTokens);
    }

    // ---- cached input ----------------------------------------------------------------------------

    // CACHED INPUT IS A PART OF INPUT, NOT AN ADDITION TO IT. Thinking comes OUT of output; cached
    // input goes INTO input. Counting either again in the total would bill a 9,834-token call twice.
    [Fact]
    public void CachedInputIsInsideInputRatherThanExtraToIt()
    {
        Assert.Equal(9839, new TokenUsage(9834, 5, 0, 9832).TotalTokens);
        Assert.Equal(9839, new TokenUsage(9834, 5, 0, 0, 9832).TotalTokens);
        Assert.Equal(1858, new TokenUsage(1840, 18, 0, 1200, 600).TotalTokens);
        Assert.False(new TokenUsage(9834, 5, 0, 0, 9832).IsEmpty);
    }

    // Cache reads and writes stay apart when usages add, since they are priced differently.
    [Fact]
    public void AddingUsagesKeepsCachedInputSeparate()
    {
        var total = new TokenUsage(100, 20, 0, 80, 10) + new TokenUsage(1840, 18, 0, 1200, 600);

        Assert.Equal(1940, total.InputTokens);
        Assert.Equal(1280, total.CacheReadInputTokens);
        Assert.Equal(610, total.CacheWriteInputTokens);
        Assert.Equal(38, total.OutputTokens);
        Assert.Equal(1978, total.TotalTokens);
    }

}
