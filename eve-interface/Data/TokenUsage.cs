using System;

namespace maas.Data;

// Token counts for one model call, never money: eve-documentation/DECISIONS.md#decision-costs-store-tokens-and-money-is-derived-on-read.
// Input and output are split, with cache and thinking as breakdowns inside them: eve-documentation/DECISIONS.md#decision-token-counts-split-input-and-output-with-cache-inside-input.
public sealed record TokenUsage(
    int InputTokens,
    int OutputTokens,
    int ThinkingTokens = 0,
    int CacheReadInputTokens = 0,
    int CacheWriteInputTokens = 0)
{
    public static TokenUsage None { get; } = new(0, 0, 0, 0, 0);

    // Neither cache field appears here: both are already inside InputTokens.
    public int TotalTokens => InputTokens + OutputTokens + ThinkingTokens;

    // True when the response carried no usage block, so the counts are a floor rather than a measurement.
    public bool IsEmpty => InputTokens == 0 && OutputTokens == 0 && ThinkingTokens == 0;

    public static TokenUsage operator +(TokenUsage left, TokenUsage right)
        => new(
            left.InputTokens + right.InputTokens,
            left.OutputTokens + right.OutputTokens,
            left.ThinkingTokens + right.ThinkingTokens,
            left.CacheReadInputTokens + right.CacheReadInputTokens,
            left.CacheWriteInputTokens + right.CacheWriteInputTokens);
}
