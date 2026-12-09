using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace maas.Data;

// Accumulates the token cost of every model call made on one approach's behalf; dependency-free so the test project can link it.
// Passed explicitly rather than held in ambient state, because arms run concurrently and an ambient accumulator would mix them invisibly.
public sealed class TokenLedger
{
    private readonly object _gate = new();
    private readonly List<TokenLedgerEntry> _entries = [];

    // Labelled so a surprising total can be traced to the call that caused it.
    public void Record(string callLabel, TokenUsage usage)
    {
        lock (_gate)
            _entries.Add(new TokenLedgerEntry(callLabel, usage));
    }

    public TokenUsage Total
    {
        get
        {
            lock (_gate)
                return _entries.Aggregate(TokenUsage.None, (running, entry) => running + entry.Usage);
        }
    }

    public int CallCount
    {
        get
        {
            lock (_gate)
                return _entries.Count;
        }
    }

    // Calls that returned no usage block. A zero means never measured, which is not the same as free, and it decides whether a total can be trusted.
    public int UnmeasuredCallCount
    {
        get
        {
            lock (_gate)
                return _entries.Count(entry => entry.Usage.IsEmpty);
        }
    }

    public IReadOnlyList<TokenLedgerEntry> Entries
    {
        get
        {
            lock (_gate)
                return _entries.ToArray();
        }
    }

    // One line per call, for the section detail. This is where "the graph arm costs four calls"
    // stops being an assertion and becomes visible.
    public string ToBreakdown()
    {
        var entries = Entries;

        if (entries.Count == 0)
            return "(no model calls)";

        // Thinking, cache reads and cache writes are named only when non-zero, so lines stay identical for providers that do not report them.
        // See eve-documentation/DECISIONS.md#decision-token-counts-split-input-and-output-with-cache-inside-input.
        return string.Join(Environment.NewLine, entries.Select(Describe));

        static string Describe(TokenLedgerEntry entry)
        {
            if (entry.Usage.IsEmpty)
                return $"{entry.CallLabel}: usage not reported";

            var line = new StringBuilder($"{entry.CallLabel}: {entry.Usage.InputTokens} in");

            if (entry.Usage.CacheWriteInputTokens > 0)
                line.Append($", {entry.Usage.CacheWriteInputTokens} written");

            if (entry.Usage.CacheReadInputTokens > 0)
                line.Append($", {entry.Usage.CacheReadInputTokens} read");

            line.Append($", {entry.Usage.OutputTokens} out");

            if (entry.Usage.ThinkingTokens > 0)
                line.Append($", {entry.Usage.ThinkingTokens} thinking");

            return line.ToString();
        }
    }
}

public sealed record TokenLedgerEntry(string CallLabel, TokenUsage Usage);
