using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// How much less a packed prompt carries than the whole history a threaded conversation would send, the share vendors pay every turn; read
// after the score, never ahead of it: eve-documentation/DECISIONS.md#decision-token-reduction-is-read-after-the-score
public static class TokenReduction
{
    // One estimate for both sides, words times 1.33, so the packed prompt and the history are counted alike; a label, not a bill.
    public const double TokensPerWord = 1.33;

    public static int Words(string? text)
        => string.IsNullOrWhiteSpace(text) ? 0 : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    public static int Estimate(int words) => (int)(words * TokensPerWord);

    public static int Estimate(string? text) => Estimate(Words(text));

    // Each question user's whole history in words, every turn but the question's own, by the same whitespace rule Words counts with.
    public static string HistoryQuery(IReadOnlyCollection<string> userIds, IReadOnlyCollection<string> askedTurnIds)
        => $"{EveTables.Transcripts}\n" +
           "| where Role == \"Exchange\"\n" +
           $"| extend Who = {TranscriptUser.Id}\n" +
           $"| where Who in ({string.Join(", ", userIds.Select(KustoText.Quote))})\n" +
           (askedTurnIds.Count == 0 ? string.Empty : $"| where TranscriptId !in ({string.Join(", ", askedTurnIds.Select(KustoText.Quote))})\n") +
           "| summarize arg_max(Timestamp, Prompt, Response) by TranscriptId, Who\n" +
           "| summarize Words = sum(countof(strcat(Prompt, \" \", Response), @\"\\S+\", \"regex\")) by Who";

    public static IReadOnlyDictionary<string, int> ReadHistory(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => (row.Text("Who") ?? string.Empty).Length > 0)
            .ToDictionary(row => row.Text("Who")!, row => Estimate(row.Int("Words")), StringComparer.Ordinal);

    // One question's line under its packed prompt: "312 of 9,840 tokens packed, 3% of full context"; Run says "of the vendor thread", as its
    // cost chart names that bar.
    public static string QuestionLine(int packed, int history, string against = "full context")
        => history <= 0 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"{packed:N0} of {history:N0} tokens packed, {Percent((double)packed / history)} of {against}");

    // The tokens packing did not send, priced at the answering model's input rate alone, with the sum shown: "saved 3,345 input tokens ×
    // $3.00 per million = $0.0100". The turn's own cost carries its output too, so it is not scaled. Empty with no rate, or when packing
    // sent as much as full context would have.
    public static string SavedLine(long packed, long history, decimal? inputPerMillion)
    {
        long saved = history - packed;
        if (saved <= 0 || inputPerMillion is not decimal rate || rate <= 0)
            return string.Empty;
        decimal dollars = saved * rate / 1_000_000m;
        return string.Create(CultureInfo.InvariantCulture, $"saved {saved:N0} input tokens × {rate.ToString("$0.00", CultureInfo.InvariantCulture)} per million = {TurnCostLine.Money(dollars)}");
    }

    // A run's savings over every question with a history, as one sum: what the run's Token reduction line ends with.
    public static string RunSavedLine(IReadOnlyList<(bool? Accurate, int Packed, int History)> questions, decimal? inputPerMillion)
    {
        var compared = questions.Where(question => question.History > 0).ToArray();
        return SavedLine(compared.Sum(question => (long)Math.Min(question.Packed, question.History)), compared.Sum(question => (long)question.History), inputPerMillion);
    }

    // The run's cost chart: what Eve packed against what full context would have sent, over every question with a history, each priced at the
    // answering model's input rate when there is one. The vendor's bar is named for the answering model, as eve's is named for her, and Vendor
    // Threaded when it is not known. Empty when no question had a history to compare with.
    public static IReadOnlyList<CostBar> RunCostBars(IReadOnlyList<(bool? Accurate, int Packed, int History)> questions, decimal? inputPerMillion, string vendor = "")
    {
        var compared = (questions ?? []).Where(question => question.History > 0).ToArray();
        if (compared.Length == 0)
            return [];
        long packed = compared.Sum(question => (long)Math.Min(question.Packed, question.History));
        long full = compared.Sum(question => (long)question.History);
        decimal? Price(long tokens) => inputPerMillion is decimal rate && rate > 0 ? tokens * rate / 1_000_000m : null;
        // What it is measured against stands first.
        string named = string.IsNullOrWhiteSpace(vendor) ? VendorThreaded : vendor.Trim();
        return [new CostBar(named, full, Price(full)), new CostBar("MaaS", packed, Price(packed)) { ShareOfVendor = (double)packed / full }];
    }

    // The cost chart's name for the whole thread sent with every question, the dissertation's vendor-managed memory.
    public const string VendorThreaded = "Vendor Threaded";

    // "Token reduction 97%: 821 tokens packed against 24,178 in the vendor thread", the chart's hover, where the reduction is read whole.
    public static string ReductionLine(IReadOnlyList<(bool? Accurate, int Packed, int History)> questions)
    {
        var compared = (questions ?? []).Where(question => question.History > 0).ToArray();
        if (compared.Length == 0)
            return string.Empty;
        long packed = compared.Sum(question => (long)question.Packed), history = compared.Sum(question => (long)question.History);
        return string.Create(CultureInfo.InvariantCulture, $"Token reduction {Percent(1 - (double)packed / history)}: {packed:N0} tokens packed against {history:N0} in the vendor thread");
    }

    private static string Percent(double share) => Math.Round(share * 100).ToString("0", CultureInfo.InvariantCulture) + "%";
}

// One bar of a run's cost chart: what it names, the input tokens it sent and what they cost, null with no rate.
public sealed record CostBar(string Label, long Tokens, decimal? Dollars)
{
    // Eve's tokens as a share of the vendor thread's, null for the vendor thread itself.
    public double? ShareOfVendor { get; init; }

    // "1,046 tokens (4.3%)" under Eve's bar; under the vendor's, its tokens and that they are the whole thread.
    public string TokensText => ShareOfVendor is double share
        ? string.Create(CultureInfo.InvariantCulture, $"{Tokens:N0} tokens ({share * 100:0.0}%)")
        : string.Create(CultureInfo.InvariantCulture, $"{Tokens:N0} tokens, threaded");
}
