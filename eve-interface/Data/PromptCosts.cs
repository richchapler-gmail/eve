using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What one call of each prompt costs on the model it runs on now, from the calls it made this week, and what the last day's calls came to.
// decision-a-prompts-cost-is-read-from-its-own-calls
public static class PromptCosts
{
    public const int Days = 7;

    // A caller's calls on one model, their tokens added up: apart for those since the prompt's words were last changed, and for those of the last day.
    public sealed record Calls(string Caller, string Model, bool SinceSaved, bool InDay, long Count, decimal Input, decimal CacheWrite, decimal CacheRead, decimal Output);

    // The prompts whose calls are recorded under one name, which Costs can't tell apart.
    private static IReadOnlyList<ModelPrompt> Sharing(IReadOnlyList<ModelPrompt> prompts, string caller) => prompts.Where(prompt => prompt.Caller == caller).ToList();

    public static string Query(IReadOnlyList<ModelPrompt> prompts, IReadOnlyList<PromptTable.Version> versions)
    {
        var callers = prompts.Select(prompt => prompt.Caller).Where(caller => caller.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        // The first version is the words the code sent before, so nothing changed when it was saved.
        var changed = callers.Where(caller => Sharing(prompts, caller).Count == 1)
            .Select(caller => (Caller: caller, Saved: versions.FirstOrDefault(version => version.PromptId == PromptTable.IdOf(Sharing(prompts, caller)[0]) && version.Number > 1)?.SavedAt))
            .Where(each => each.Saved is not null).Select(each => $"Caller == {KustoText.Quote(each.Caller)}, Timestamp >= {KustoText.Time(each.Saved)}").ToList();
        return string.Join("\n",
            EveTables.Costs,
            $"| where Timestamp > ago({Days}d) and Caller in ({string.Join(", ", callers.Select(KustoText.Quote))}) and Measured",
            "| extend InDay = Timestamp > ago(1d), SinceSaved = " + (changed.Count == 0 ? "true" : $"case({string.Join(", ", changed)}, true)"),
            "| summarize Calls = count(), Input = sum(InputTokens), CacheWrite = sum(CacheWriteTokens), CacheRead = sum(CacheReadTokens), Output = sum(OutputTokens) by Caller, Model, SinceSaved, InDay");
    }

    public static IReadOnlyList<Calls> Read(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new Calls(row.Text("Caller") ?? string.Empty, row.Text("Model") ?? string.Empty, row.Bool("SinceSaved") ?? false, row.Bool("InDay") ?? false, row.Int("Calls"),
            row.Money("Input"), row.Money("CacheWrite"), row.Money("CacheRead"), row.Money("Output"))).ToList();

    private static decimal Price(CostRate rate, IEnumerable<Calls> calls)
        => calls.Sum(each => Math.Max(0m, each.Input - each.CacheWrite - each.CacheRead) * rate.InputPerMillion + each.CacheWrite * rate.CacheWritePerMillion
            + each.CacheRead * rate.CacheReadPerMillion + each.Output * rate.OutputPerMillion) / 1_000_000m;

    // One caller's calls since a moment, their tokens added up by model.
    public static string SpentQuery(string caller, DateTimeOffset since)
        => string.Join("\n",
            EveTables.Costs,
            $"| where Timestamp >= {KustoText.Time(since)} and Caller == {KustoText.Quote(caller)}",
            "| summarize Input = sum(InputTokens), CacheWrite = sum(CacheWriteTokens), CacheRead = sum(CacheReadTokens), Output = sum(OutputTokens) by Model");

    // What those calls came to, nothing when there were none, or null where one ran on a model with no price.
    public static decimal? Spent(IReadOnlyList<KustoRow> rows, CostRateTable rates, DateTimeOffset now)
    {
        var priced = Read(rows).Select(each => (Calls: each, Rate: rates.Resolve(each.Model, now))).ToList();
        return priced.Any(each => each.Rate is null) ? null : priced.Sum(each => Price(each.Rate!, [each.Calls]));
    }

    // About how many characters of English a token holds, for a prompt no call has measured.
    private const decimal CharactersPerToken = 4m;

    // One prompt's cost as get_prompts gives it, in figures and in one line, or null where no one model or no price stands behind it. It is an estimate while no
    // call has been made since the words were changed, or none this week, when only the words themselves can be priced.
    public static JsonObject? Of(ModelPrompt prompt, IReadOnlyList<ModelPrompt> prompts, string? model, IReadOnlyList<Calls> calls, CostRateTable rates, DateTimeOffset now)
    {
        if (rates.Resolve(model, now) is not { } rate)
            return null;
        var own = calls.Where(each => prompt.Caller.Length > 0 && each.Caller == prompt.Caller).ToList();
        var since = own.Where(each => each.SinceSaved).ToList();
        var measured = since.Count > 0 ? since : own;
        var day = own.Where(each => each.InDay).ToList();
        var priced = day.Select(each => (each, Rate: rates.Resolve(each.Model, now))).ToList();
        var together = prompt.Caller.Length == 0 ? [prompt] : Sharing(prompts, prompt.Caller);
        int sharing = Math.Max(1, together.Count);
        // One sum is said once, by the first of those it is for, and the rest say whose it is counted with.
        string with = sharing > 1 && together[0].Key != prompt.Key ? together[0].Name : string.Empty;
        decimal perCall = measured.Count > 0 ? Price(rate, measured) / measured.Sum(each => each.Count) : prompt.Words.Length / CharactersPerToken * rate.InputPerMillion / 1_000_000m;
        long callsInDay = day.Sum(each => each.Count);
        // A call on a model with no price must never read as free.
        decimal? dayCost = priced.Any(each => each.Rate is null) ? null : priced.Sum(each => Price(each.Rate!, [each.each]));
        string says = (since.Count > 0 ? "" : "About ") + CostMoney.Format(perCall) + (own.Count == 0 ? " a call for its words alone, an estimate" : " a call")
            + (sharing > 1 && own.Count > 0 ? $", the average of the {sharing} prompts counted together" : "")
            + (since.Count == 0 && own.Count > 0 ? ", an estimate from before its words were changed" : "")
            + (callsInDay == 0 ? ", not called in the last day" : string.Create(CultureInfo.InvariantCulture, $", {callsInDay:N0} {(callsInDay == 1 ? "call" : "calls")} in the last day for {(dayCost is { } spent ? CostMoney.Format(spent) : "an unknown price")}"));
        return new JsonObject
        {
            ["perCall"] = Math.Round(perCall, 8), ["estimated"] = since.Count == 0, ["promptsCounted"] = sharing, ["callsInDay"] = callsInDay,
            ["dayCost"] = dayCost is { } total ? Math.Round(total, 6) : null, ["says"] = says,
            // The same in two short lines, for the page.
            ["call"] = with.Length > 0 ? $"With {with}" : (since.Count > 0 ? "" : "About ") + CostMoney.Format(perCall) + " a call" + (sharing > 1 && own.Count > 0 ? " on average" : ""),
            ["day"] = with.Length > 0 ? string.Empty : callsInDay == 0 ? "None in the last day"
                : string.Create(CultureInfo.InvariantCulture, $"{callsInDay:N0} in the last day, {(dayCost is { } spentInDay ? CostMoney.Format(spentInDay) : "an unknown price")}{(sharing > 1 ? $", all {sharing} together" : string.Empty)}"),
        };
    }
}
