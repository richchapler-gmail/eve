using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace maas.Data;

// One row per API call, and dependency-free so the test project can link it. The grain can be coarsened on read and never refined.
// Tokens are stored and cost is derived on read: decision-costs-store-tokens-and-money-is-derived-on-read.
public sealed record CostEntry(
    DateTimeOffset Timestamp,
    string Caller,
    string Channel,
    string Model,
    int InputTokens,
    int CacheWriteTokens,
    int CacheReadTokens,
    int OutputTokens,
    bool Measured = true,
    string CallId = "",
    string TurnId = "")
{
    // Every turn the call was made for; empty for one that was for none, and for a row written before the column was.
    public IReadOnlyList<string> TurnIds { get; init; } = [];

    // What was billed as fresh input: the cache numbers are a breakdown of InputTokens, so this is what is left after removing them.
    // Clamped at zero so an impossible split cannot produce a negative charge; HasImpossibleSplit reports it.
    public int UncachedInputTokens => Math.Max(0, InputTokens - CacheWriteTokens - CacheReadTokens);

    public bool HasImpossibleSplit => CacheWriteTokens + CacheReadTokens > InputTokens;

    public int TotalTokens => InputTokens + OutputTokens;

    public static CostEntry FromUsage(
        DateTimeOffset timestamp,
        string caller,
        string channel,
        string model,
        TokenUsage usage,
        string callId = "",
        string turnId = "")
        => new(
            timestamp,
            caller,
            channel,
            model,
            usage.InputTokens,
            usage.CacheWriteInputTokens,
            usage.CacheReadInputTokens,
            usage.OutputTokens,
            Measured: !usage.IsEmpty,
            callId,
            turnId);
}

// A call and what it cost, with the rate that priced it. Cost is null when no rate covers the call, which is not the same as free.
public sealed record PricedCost(CostEntry Entry, decimal? Cost, CostRate? Rate)
{
    public bool IsPriced => Cost.HasValue;

    public string DisplayCost => Cost.HasValue
        ? CostMoney.Format(Cost.Value)
        : "unpriced";
}

// The Caller value: which call in the pipeline this was. A corpus value, persisted and grouped by on read, so it changes only by explicit decision.
// The strings match the labels TokenLedger.Record uses in-process.
public static class CostCallers
{
    // Written by the Enrich function in the function app, so nothing in this process sends it; it is declared here so the Cost tab can name it.
    public const string Enrich = "enrich";

    // An older caller name: read, never written, and kept declared because existing Costs rows say it.
    public const string Generation = "generation";

    // What Learn paid for, one row per learned turn; past rows only, read so their spend stays on Costs.
    public const string Learn = "learn";

    // An older caller name: read, never written, and kept declared because a Costs row is evidence.
    public const string Extraction = "extraction";

    // The answer itself, the call that produces what the person reads; written by fnGenerate so the row
    // exists whether or not the turn survived long enough to show it.
    public const string Submit = "submit";

    // The two comparison arms, kept apart from the answering rows because they are not part of what the person's turn cost.
    // They are sent by this process, because the arms are the desktop's own.
    public const string Raw = "raw";

    // What a run's lowest answers have in common, asked from the Evaluations page through fnGenerate on the run's Judge model.
    public const string Challenge = ChallengeAssessment.Caller;
    public const string Transcript = "transcript";
}

// The Costs Model column's vocabulary: a dated snapshot alias reads as the undated model it is a snapshot
// of, so one model is one row however the call happened to name it. Applied on read only, like CostChannelVocabulary.
public static class CostModelVocabulary
{
    // The API resolves an undated alias to a dated snapshot, so the same model arrives under both spellings.
    private static readonly Regex DatedSnapshot = new(@"-\d{8}$", RegexOptions.Compiled);

    public static string Current(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return stored ?? string.Empty;

        string id = stored.Trim();
        return DatedSnapshot.Replace(id, string.Empty);
    }
}

// The Channel value: which process made the call. Also a corpus value.
// The names are the diagram's, so the column does not have to be translated by the reader.
public static class CostChannels
{
    // THE DESKTOP. The WinUI app, paying for its own turns.
    public const string Windows = "windows";

    // The calls Eve took by phone before the app was her only channel, kept so their cost rows still say where they came from.
    public const string Telephone = "telephone";

    // Learn's past spend, billed apart from a turn; nothing writes it while Learn is buried.
    public const string Learn = "learn";

    // Stored value from the retired Sleep pass; readers map it to Learn without rewriting Costs history.
    public const string LearnSuperseded = "sleep";

    // Nobody was on a channel: harnesses and anything else unattended. A named value rather than an empty string, so a deliberate no-person row is distinguishable from an unfinished one.
    // Harness spend stays outside the desktop's number, and the trial is still separable by TurnId.
    public const string System = "system";

    // A turn a trial played, from the Evaluations tab's job in Azure; Costs keeps it, so automated spend is its own line.
    public const string Automated = "automated";

    // Stored rows from the retired Fabric functions say this, so it stays declared; nothing writes it.
    public const string RetiredUserDataFunction = "fabric-udf";

    // The spellings the ledger already holds: read, never written, and mapped rather than rewritten so the record of what was written survives.
    public const string DesktopSuperseded = "desktop";
    public const string RelaySuperseded = "relay";

    // The oldest spelling of all, from before the channel column meant a process.
    public const string AppSuperseded = "app";

    // There is deliberately no Desktop or Relay alias, so a writer cannot keep writing the old spelling while the code reads as renamed.
}

// The Costs Channel column's vocabulary: stored value to what readers call it today, on read only.
// Separate from LogVocabulary, because Logs and Costs are two corpora with independent histories.
public static class CostChannelVocabulary
{
    private static readonly Dictionary<string, string> Superseded = new(StringComparer.OrdinalIgnoreCase)
    {
        [CostChannels.DesktopSuperseded] = CostChannels.Windows,
        [CostChannels.AppSuperseded] = CostChannels.Windows,
        [CostChannels.RelaySuperseded] = CostChannels.Telephone,
        [CostChannels.LearnSuperseded] = CostChannels.Learn
    };

    public static string Current(string? stored)
        => string.IsNullOrEmpty(stored) ? stored ?? string.Empty
            : Superseded.TryGetValue(stored, out string? now) ? now : stored;

    // Every stored value that reads as `current`, newest spelling first, so a filter on the new name does not drop older rows.
    public static IReadOnlyList<string> StoredValuesFor(string current)
    {
        var values = new List<string> { current };

        foreach (var entry in Superseded)
        {
            if (string.Equals(entry.Value, current, StringComparison.OrdinalIgnoreCase))
                values.Add(entry.Key);
        }

        return values;
    }
}
