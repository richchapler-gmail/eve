using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// shared-purge-transcripts, -graph, -logs and -costs: each receives userId, exceptUserId, userIdStartsWith or everyone, empties one kind of record (PurgeRecordedData's groups) for whom it names, and returns what it sent and any failures.
// Small functions any flow calls, the desktop's Purge page first: decision-purge-is-a-shared-function-per-kind-of-record
public sealed class SharedPurgeEntryPoints
{
    public const string PurgeTranscriptsFunctionName = maas.Providers.FunctionAppRoutes.SharedItem + "-" + maas.Providers.FunctionAppRoutes.PurgeTranscriptsFunction;
    public const string PurgeGraphFunctionName = maas.Providers.FunctionAppRoutes.SharedItem + "-" + maas.Providers.FunctionAppRoutes.PurgeGraphFunction;
    public const string PurgeLogsFunctionName = maas.Providers.FunctionAppRoutes.SharedItem + "-" + maas.Providers.FunctionAppRoutes.PurgeLogsFunction;
    public const string PurgeCostsFunctionName = maas.Providers.FunctionAppRoutes.SharedItem + "-" + maas.Providers.FunctionAppRoutes.PurgeCostsFunction;

    private readonly PurgeMemory _transcripts;
    private readonly PurgeMemory _graph;
    private readonly PurgeMemory _logs;
    private readonly PurgeMemory _costs;
    private readonly PurgeMemory _rejected;
    private readonly PurgeMemory _scheduled;
    private readonly PromptsKept? _promptsKept;

    // The body's fields naming whose rows go: userId for one user's, exceptUserId for everyone's but one user's, userIdStartsWith for every user
    // whose id begins with it, such as every trial user, and everyone true for everyone's; a body naming no one is refused, never read as everyone.
    public const string UserIdField = "userId";
    public const string EveryoneField = NameAskingUser.EveryoneField;
    public const string ExceptUserIdField = "exceptUserId";
    public const string UserIdStartsWithField = "userIdStartsWith";

    public SharedPurgeEntryPoints(Func<string, CancellationToken, Task>? send, Func<string, CancellationToken, Task<IReadOnlyList<string>>>? readIds = null, PromptsKept? promptsKept = null)
    {
        _promptsKept = promptsKept;
        _transcripts = new PurgeMemory(send, [maas.Purge.PurgeRecordedData.Transcripts], readIds);
        _graph = new PurgeMemory(send, [maas.Purge.PurgeRecordedData.Graph], readIds);
        _logs = new PurgeMemory(send, [maas.Purge.PurgeRecordedData.Logs], readIds);
        _costs = new PurgeMemory(send, [maas.Purge.PurgeRecordedData.Costs], readIds);
        _rejected = new PurgeMemory(send, [maas.Purge.PurgeRecordedData.Rejected], readIds);
        _scheduled = new PurgeMemory(send, [maas.Purge.PurgeRecordedData.Scheduled], readIds);
    }

    // Each command sent to Data Explorer as the function app's identity, a throttled one sent again.
    public static SharedPurgeEntryPoints Kusto(NonRetryingKustoClient kusto, PromptsKept? promptsKept = null)
    {
        ArgumentNullException.ThrowIfNull(kusto);
        return new SharedPurgeEntryPoints(DataExplorerCalls.TableCommand(kusto), DataExplorerCalls.IdQuery(kusto), promptsKept);
    }

    // Whose rows the caller asked to purge; a field that is not a non-empty string is not there, and exceptUserId wins over userId as the narrower loss.
    public static maas.Purge.PurgeWhose WhoseOf(JsonObject body)
    {
        if (TextOf(body, ExceptUserIdField) is { } except)
            return maas.Purge.PurgeWhose.AllBut(except);
        if (TextOf(body, UserIdStartsWithField) is { } prefix)
            return maas.Purge.PurgeWhose.UsersStartingWith(prefix);
        if (body?[EveryoneField] is JsonValue everyone && everyone.TryGetValue<bool>(out bool all) && all)
            return maas.Purge.PurgeWhose.Everyone;
        return TextOf(body, UserIdField) is { } only
            ? maas.Purge.PurgeWhose.Only(only)
            : throw new System.ArgumentException($"A purge names whose rows go: {UserIdField}, {ExceptUserIdField}, {UserIdStartsWithField} or {EveryoneField} true. It named none, so nothing was purged.");
    }

    private static string? TextOf(JsonObject? body, string field)
        => body?[field] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    // purge_data: the kind named in the body, transcripts, graph, logs, costs, rejected or scheduled, emptied for whom the body names; a kind it does not know is refused.
    public Task<JsonObject> PurgeDataAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? kind = TextOf(body, "kind");
        var group = maas.Purge.PurgeRecordedData.GroupNamed(kind)
            ?? throw new System.ArgumentException($"kind names what to empty: {string.Join(", ", maas.Purge.PurgeRecordedData.Groups.Select(each => each.Label.ToLowerInvariant()))}. \"{kind}\" is none of them, so nothing was purged.");
        return group == maas.Purge.PurgeRecordedData.Transcripts ? PurgeTranscriptsAsync(body, cancellationToken)
            : group == maas.Purge.PurgeRecordedData.Graph ? PurgeGraphAsync(body, cancellationToken)
            : group == maas.Purge.PurgeRecordedData.Logs ? PurgeLogsAsync(body, cancellationToken)
            : group == maas.Purge.PurgeRecordedData.Rejected ? PurgeRejectedAsync(body, cancellationToken)
            : group == maas.Purge.PurgeRecordedData.Scheduled ? PurgeScheduledAsync(cancellationToken)
            : PurgeCostsAsync(body, cancellationToken);
    }

    public async Task<JsonObject> PurgeTranscriptsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var whose = WhoseOf(body);
        var outcome = await _transcripts.PurgeAsync(whose, cancellationToken).ConfigureAwait(false);
        try
        {
            // The list of prompts kept before their answers is in storage, where no command to Data Explorer reaches it.
            if (_promptsKept is not null)
                await _promptsKept.EraseAsync(whose.Names, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            outcome = outcome with { Failures = [.. outcome.Failures, $"the prompts kept before their answers could not be let go, and go by themselves within a day: {ExceptionText.Of(exception)}"] };
        }
        return Shape(outcome, maas.Purge.PurgeRecordedData.Transcripts);
    }

    public async Task<JsonObject> PurgeGraphAsync(JsonObject body, CancellationToken cancellationToken)
        => Shape(await _graph.PurgeAsync(WhoseOf(body), cancellationToken).ConfigureAwait(false), maas.Purge.PurgeRecordedData.Graph);

    public async Task<JsonObject> PurgeLogsAsync(JsonObject body, CancellationToken cancellationToken)
        => Shape(await _logs.PurgeAsync(WhoseOf(body), cancellationToken).ConfigureAwait(false), maas.Purge.PurgeRecordedData.Logs);

    public async Task<JsonObject> PurgeRejectedAsync(JsonObject body, CancellationToken cancellationToken)
        => Shape(await _rejected.PurgeAsync(WhoseOf(body), cancellationToken).ConfigureAwait(false), maas.Purge.PurgeRecordedData.Rejected);

    // The scheduled runs' reports are everyone's to lose, as the rule that keeps them out of memory is, so whose is not read.
    public async Task<JsonObject> PurgeScheduledAsync(CancellationToken cancellationToken)
        => Shape(await _scheduled.PurgeAsync(maas.Purge.PurgeWhose.Everyone, cancellationToken).ConfigureAwait(false), maas.Purge.PurgeRecordedData.Scheduled);

    public async Task<JsonObject> PurgeCostsAsync(JsonObject body, CancellationToken cancellationToken)
        => Shape(await _costs.PurgeAsync(WhoseOf(body), cancellationToken).ConfigureAwait(false), maas.Purge.PurgeRecordedData.Costs);

    // What the caller reads back: each command with what it empties, each failure as a sentence, whether only the view was behind, and what the
    // backup still holds of the kind erased.
    public static JsonObject Shape(PurgeOutcome outcome, maas.Purge.PurgeGroup? erased = null)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var answer = new JsonObject
        {
            ["sent"] = new JsonArray(outcome.Sent.Select(item => (JsonNode)new JsonObject { ["description"] = item.Description, ["command"] = item.Command }).ToArray()),
            ["failures"] = new JsonArray(outcome.Failures.Select(failure => (JsonNode)JsonValue.Create(failure)!).ToArray()),
            ["waitingOnTheView"] = outcome.WaitingOnTheView
        };
        if (erased is not null && maas.Purge.PurgeRecordedData.KeptInBackup(erased) is { } kept)
            answer["keptInBackup"] = kept;
        return answer;
    }
}
