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
}

public sealed record TokenLedgerEntry(string CallLabel, TokenUsage Usage);
