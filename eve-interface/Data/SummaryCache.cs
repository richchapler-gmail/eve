using System;
using System.Security.Cryptography;
using System.Text;

namespace maas.Data;

// A model's summary or restatement of a benchmark's history turn, kept by a checksum of what it was asked, so a history every trial copies is
// summarized once ever rather than once a run. Only the automated channel's turns are kept, invented people's words, never a person's own.
// eve-documentation/DECISIONS.md#decision-a-benchmark-turn-is-summarized-once-ever
public static class SummaryCache
{
    // One row per question asked: the checksum, the model's whole reply as it came, and when.
    public sealed record SummaryRecord(string Key, string Reply, DateTime Created);

    // The model, the instruction and the words asked about, so a new model or a changed instruction asks again rather than reusing an old reply.
    public static string Key(string model, string instruction, string prompt)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{model}\n{instruction}\n{prompt}"))).ToLowerInvariant();

    // Kept only for a turn no person said, so the cache never holds anyone's own words and no purge of a person needs to reach it.
    public static bool Keeps(string? channel) => string.Equals(channel, CostChannels.Automated, StringComparison.Ordinal);

    public static string LookupQuery(string key)
        => $"{EveTables.SummaryCache} | where Key == '{key}' | summarize arg_max(Created, Reply) by Key | project Reply";
}
