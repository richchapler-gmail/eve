using System;
using System.Collections.Generic;
using System.Linq;
using maas.Data;


namespace maas.Purge;

// What a trial user is on the Governance page: every trial plays as users of its own, all recorded as "eve", so each is named here by the evaluation,
// run, memory, pass and question it played, read from the trial's own rows.
public sealed record TrialUserOrigin(string TrialId, string Evaluation, int Run, string MemoryType, int Pass);

public static class TrialUserNames
{
    // A trial id is the prefix and twelve hex digits; a benchmark question's user adds a hyphen and the question id.
    public const int TrialIdLength = 15;

    // Each trial's evaluation by name, its run by number within the evaluation, oldest first, its memory and its pass.
    public const string OriginsQuery =
        $"let names = {EveTables.Evaluations} | summarize arg_max(Version, Name) by EvaluationId = Id | project EvaluationId, Name;" +
        $" let runs = {EveTables.Runs} | summarize StartedAt = min(StartedAt) by RunId, EvaluationId | order by EvaluationId asc, StartedAt asc" +
        " | extend Run = row_number(1, prev(EvaluationId) != EvaluationId) | project RunId, Run;" +
        $" {EveTables.Trials} | extend RowRunId = tostring(Detail.runId)" +
        " | summarize EvaluationId = take_any(EvaluationId), MemoryType = take_any(MemoryType), Pass = max(RunNumber), RunId = take_anyif(RowRunId, isnotempty(RowRunId)) by TrialId" +
        " | join kind=leftouter names on EvaluationId | join kind=leftouter runs on RunId" +
        " | project TrialId, Evaluation = iff(isempty(Name), EvaluationId, Name), Run = coalesce(Run, 0), MemoryType, Pass";

    public static IReadOnlyDictionary<string, TrialUserOrigin> ReadOrigins(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new TrialUserOrigin(row.Text("TrialId") ?? string.Empty, row.Text("Evaluation") ?? string.Empty, row.Int("Run"),
                row.Text("MemoryType") ?? string.Empty, row.Int("Pass")))
            .Where(origin => origin.TrialId.Length > 0)
            .GroupBy(origin => origin.TrialId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

    // The turns of the trial users whose trial is one of the given, as the single column Id; here rather than in PurgeRecordedData,
    // which the function app shares and this file it does not.
    public static string TrialsTurnsQuery(IReadOnlyCollection<string> trialIds)
        => $"{EveTables.Transcripts} | where substring({TranscriptUser.Id}, 0, {TrialIdLength}) in ({string.Join(", ", trialIds.Select(KustoText.Quote))}) | summarize by Id = TranscriptId";

    // The trial a trial user was made by, the first part of its id.
    public static string TrialIdOf(string userId) => userId.Length >= TrialIdLength ? userId[..TrialIdLength] : userId;

    public static bool IsTrialUser(string userId) => userId.StartsWith(TrialRequests.TrialIdPrefix, StringComparison.Ordinal);

    // "MegaSmokeTest · Run 5 · Persistent · Pass 2 · q-123 (13 turns)"; a trial whose rows are gone keeps its id, so it is still choosable.
    public static string Label(PurgeUser user, IReadOnlyDictionary<string, TrialUserOrigin> origins)
        => $"{Name(user.UserId, origins)} ({user.Turns} turn{(user.Turns == 1 ? "" : "s")})";

    // A trial user by its evaluation, run, memory, pass and question, as Acting As names it; its id when its trial's rows are gone.
    public static string Name(string userId, IReadOnlyDictionary<string, TrialUserOrigin> origins)
    {
        string trialId = userId.Length >= TrialIdLength ? userId[..TrialIdLength] : userId;
        string question = userId.Length > TrialIdLength + 1 ? userId[(TrialIdLength + 1)..] : string.Empty;
        if (!origins.TryGetValue(trialId, out var origin))
            return userId;

        var parts = new List<string> { origin.Evaluation.Length > 0 ? origin.Evaluation : trialId };
        if (origin.Run > 0)
            parts.Add($"Run {origin.Run}");
        if (origin.MemoryType.Length > 0)
            parts.Add(TrialLines.MemoryShortName(origin.MemoryType));
        if (origin.Pass > 0)
            parts.Add($"Pass {origin.Pass}");
        if (question.Length > 0)
            parts.Add(question);
        return string.Join(" · ", parts);
    }

    // Trial users gathered by the run that made them, one choice a run rather than one a question, so a list of hundreds reads as a few runs.
    // A trial whose rows are gone is a group of its own, named by its id.
    public static IReadOnlyList<(string Label, IReadOnlyList<string> UserIds)> RunGroups(IEnumerable<PurgeUser> trialUsers, IReadOnlyDictionary<string, TrialUserOrigin> origins)
        => (trialUsers ?? [])
            .GroupBy(user =>
            {
                string trialId = user.UserId.Length >= TrialIdLength ? user.UserId[..TrialIdLength] : user.UserId;
                return origins.TryGetValue(trialId, out var origin) && origin.Evaluation.Length > 0
                    ? origin.Run > 0 ? $"{origin.Evaluation} · Run {origin.Run}" : origin.Evaluation
                    : trialId;
            }, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => ($"{group.Key} ({group.Count()} user{(group.Count() == 1 ? "" : "s")}, {group.Sum(user => user.Turns)} turns)",
                (IReadOnlyList<string>)group.Select(user => user.UserId).ToArray()))
            .ToArray();

    // The one choice that empties every trial user at once, with how many there are.
    public static string AllTrialUsersLabel(IReadOnlyCollection<PurgeUser> trialUsers)
        => "Every trial user: " + UsersAndTurns(trialUsers);

    public static string UnkeptTrialUsersLabel(IReadOnlyCollection<PurgeUser> trialUsers)
        => "Trial users of deleted evaluations: " + UsersAndTurns(trialUsers);

    private static string UsersAndTurns(IReadOnlyCollection<PurgeUser> users)
        => $"{users.Count} user{(users.Count == 1 ? "" : "s")}, {users.Sum(user => user.Turns)} turns";
}
