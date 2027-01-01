using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// Each day's model spend by the job that paid for it, so the Dashboard can show which jobs are big.
// A job is the Costs row's Caller, read as verb then noun, the name of the work it did.
public static class CostJobs
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        [CostCallers.Submit] = "Generate Response",
        [CostCallers.Generation] = "Generate Response",
        [CostCallers.Enrich] = "Enrich Prompt",
        // The caller keeps its stored name; cutting a transcript into chunks is the work it pays for now that no summary is written.
        [TurnSummary.Caller] = "Chunk Transcript",
        [TurnSummary.RestateCaller] = "Restate Transcript",
        [CostCallers.Transcript] = "Transcribe Turn",
        [ResponseJudge.Caller] = "Judge Response",
        [DevilsAdvocate.Caller] = "Devil's Advocate",
        [ChallengeAssessment.Caller] = "Assess Run",
        [RunNote.Caller] = "Note Run",
        [CostCallers.Raw] = "Compare Raw",
        [CostCallers.Learn] = "Learn Turn",
        [CostCallers.Extraction] = "Extract Memory",
        [ChunkDistilling.Caller] = "Distill Chunks",
        [ChunkRechunking.Caller] = "Re-Chunk",
        [ChunkingComparison.Caller] = "Compare Chunking",
        [BronzeNodeMaking.Caller] = "Name Things",
        [TinNaming.Caller] = "Name Prompt Things",
        [NodeMaking.Caller] = "Make Nodes",
        [SilverMaking.Caller] = "Make Silver",
        [GoldMaking.Caller] = "Make Gold",
        [PromptTrial.Caller] = "Try Prompts",
        [QueueAsks.Caller] = "Queue Manager",
        // The managers whose jobs run on the factory's clock, by the name ManagerJob.Caller gives each; the word Manager is left off, since a chart's legend names them all.
        ["security-manager"] = "Security",
        ["cost-manager"] = "Cost",
        ["error-manager"] = "Error",
        ["devops-manager"] = "DevOps",
        ["documentation-manager"] = "Documentation",
        ["interface-manager"] = "Interface",
        ["testing-manager"] = "Testing",
        ["housekeeping-manager"] = "Housekeeping",
        ["eve"] = "Next Item",
    };

    // A caller with no name here is shown as it is stored, so a new job is never hidden, only unnamed.
    public static string Name(string? caller)
        => string.IsNullOrWhiteSpace(caller) ? "Unknown" : Names.TryGetValue(caller.Trim(), out string? name) ? name : caller.Trim();

    // One row per job over the dates given, oldest first, its amount for each date and zero where it spent nothing; the biggest job first.
    public static IReadOnlyList<(string Job, IReadOnlyList<decimal> Amounts)> ByDay(IEnumerable<PricedCost> calls, IReadOnlyList<DateOnly> dates)
    {
        var index = dates.Select((date, position) => (date, position)).ToDictionary(pair => pair.date, pair => pair.position);
        var jobs = new Dictionary<string, decimal[]>(StringComparer.Ordinal);

        foreach (var call in calls)
        {
            if (call.Cost is not decimal cost || !index.TryGetValue(CostAnalysis.DayOf(call.Entry.Timestamp), out int position))
                continue;

            string job = Name(call.Entry.Caller);
            if (!jobs.TryGetValue(job, out var amounts))
                jobs[job] = amounts = new decimal[dates.Count];
            amounts[position] += cost;
        }

        return jobs
            .OrderByDescending(job => job.Value.Sum())
            .ThenBy(job => job.Key, StringComparer.Ordinal)
            .Select(job => (job.Key, (IReadOnlyList<decimal>)job.Value))
            .ToList();
    }
}
