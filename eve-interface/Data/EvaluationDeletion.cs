using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// Deleting an evaluation takes its runs with it: the runs, trials, steps, judgments and reports of every evaluation whose latest version is deleted.
// Swept for every deleted evaluation, not only the one deleted now, so evaluations deleted before this keep nothing behind either.
// eve-documentation/DECISIONS.md#decision-deleting-an-evaluation-deletes-its-runs
public static class EvaluationDeletion
{
    // A soft delete's predicate may read only the table it deletes from, so the ids are read first and named in each command.
    public const int IdsPerCommand = 500;

    public static string DeletedIdsQuery
        => $"{EveTables.Evaluations} | summarize arg_max(Version, *) by Id | where isnotnull(Evaluation.deletedAt) | project Id";

    // Every trial of an evaluation still kept; a trial user whose trial is not among them belongs to nothing kept, and goes.
    public static string KeptTrialIdsQuery
        => $"let kept = {EveTables.Evaluations} | summarize arg_max(Version, *) by Id | where isnull(Evaluation.deletedAt) | project Id; " +
           $"{EveTables.Trials} | where EvaluationId in (kept) | distinct TrialId";

    // The trials whose users are to be purged: every trial a trial user names that no kept evaluation holds.
    public static IReadOnlyList<string> UnkeptTrialIds(IEnumerable<string> trialUserTrialIds, IEnumerable<string> keptTrialIds)
    {
        var kept = keptTrialIds.ToHashSet(StringComparer.Ordinal);
        return trialUserTrialIds.Where(id => id.Length > 0 && !kept.Contains(id)).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray();
    }

    public static string TrialIdsQuery(IReadOnlyCollection<string> evaluationIds)
        => $"{EveTables.Trials} | where EvaluationId in ({Quoted(evaluationIds)}) | distinct TrialId";

    // Steps and judgments first, by trial, then trials, runs and reports, by evaluation, so a delete stopped part way still finds the trials next time.
    public static IReadOnlyList<(string Description, string Command)> Commands(IReadOnlyCollection<string> evaluationIds, IReadOnlyCollection<string> trialIds)
    {
        var commands = new List<(string, string)>();
        foreach (string table in new[] { EveTables.TrialSteps, EveTables.Judgments })
            foreach (var chunk in (trialIds ?? []).Chunk(IdsPerCommand))
                commands.Add(($"deleting {chunk.Length} trial(s)' rows from {table}", $".delete table {table} records <| {table} | where TrialId in ({Quoted(chunk)})"));
        foreach (string table in new[] { EveTables.Trials, EveTables.Runs, EveTables.Reports })
            foreach (var chunk in (evaluationIds ?? []).Chunk(IdsPerCommand))
                commands.Add(($"deleting {chunk.Length} evaluation(s)' rows from {table}", $".delete table {table} records <| {table} | where EvaluationId in ({Quoted(chunk)})"));
        return commands;
    }

    // One run alone: its trials' steps, judgments and rows by trial, then its run row and reports by run, in the same order as an evaluation's.
    public static IReadOnlyList<(string Description, string Command)> RunCommands(string runId, IReadOnlyCollection<string> trialIds)
    {
        if (string.IsNullOrWhiteSpace(runId))
            throw new ArgumentException("No run is named, so nothing would be deleted.", nameof(runId));
        var commands = new List<(string, string)>();
        foreach (string table in new[] { EveTables.TrialSteps, EveTables.Judgments, EveTables.Trials })
            foreach (var chunk in (trialIds ?? []).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).Chunk(IdsPerCommand))
                commands.Add(($"deleting {chunk.Length} trial(s)' rows from {table}", $".delete table {table} records <| {table} | where TrialId in ({Quoted(chunk)})"));
        foreach (string table in new[] { EveTables.Runs, EveTables.Reports })
            commands.Add(($"deleting the run's rows from {table}", $".delete table {table} records <| {table} | where RunId == {KustoText.Quote(runId)}"));
        return commands;
    }

    private static string Quoted(IEnumerable<string> ids) => string.Join(", ", ids.Select(KustoText.Quote));
}
