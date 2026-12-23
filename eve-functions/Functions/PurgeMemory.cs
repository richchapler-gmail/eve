using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// What a purge sent and what it could not do; waiting on the view means only NodeFirstAndLastSeen was behind, so trying again later can succeed.
public sealed record PurgeCommandSent(string Description, string Command);

public sealed record PurgeOutcome(IReadOnlyList<PurgeCommandSent> Sent, IReadOnlyList<string> Failures)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool WaitingOnTheView => Failures.Count > 0 && Failures.All(maas.Purge.PurgeRecordedData.IsWaitingOnTheView);
}

// Runs PurgeRecordedData's commands for the groups it is given and returns what it sent and any failures: the one purge runner, behind the shared-purge functions and a trial's purge step.
// Waiting for the last turn to land first is the orchestrator's, through check_recorded. eve-documentation/DECISIONS.md#decision-run-evaluation-orchestrates-pieces-that-know-no-trial-tables
public sealed class PurgeMemory
{
    // What turns recorded and the graph, never Logs or Costs.
    public static readonly IReadOnlyList<maas.Purge.PurgeGroup> Groups = [maas.Purge.PurgeRecordedData.Transcripts, maas.Purge.PurgeRecordedData.Graph];

    private readonly Func<string, CancellationToken, Task>? _send;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<string>>>? _readIds;
    private readonly IReadOnlyList<maas.Purge.PurgeGroup> _groups;

    // groups defaults to Transcripts and Graph, as a trial's purge step needs; each shared-purge function passes its own.
    // readIds answers a query's Id column, which only a one-user purge needs.
    public PurgeMemory(
        Func<string, CancellationToken, Task>? send,
        IReadOnlyList<maas.Purge.PurgeGroup>? groups = null,
        Func<string, CancellationToken, Task<IReadOnlyList<string>>>? readIds = null)
    {
        _send = send;
        _groups = groups ?? Groups;
        _readIds = readIds;
    }

    // Whose rows are always named; everyone is PurgeWhose.Everyone, said on purpose.
    public async Task<PurgeOutcome> PurgeAsync(maas.Purge.PurgeWhose whose, CancellationToken cancellationToken)
    {
        var sent = new List<PurgeCommandSent>();
        if (_send is null)
            return new PurgeOutcome(sent, ["the function app was built without a purge, so this step cannot empty anything"]);

        async Task Execute(string description, string command, CancellationToken token)
        {
            sent.Add(new PurgeCommandSent(description, command));
            await _send(command, token).ConfigureAwait(false);
        }

        ArgumentNullException.ThrowIfNull(whose);
        // The rule is everyone's, and the gateway names the asking person on every call, so whose is not asked: purge_data is an admin's alone.
        if (_groups.Contains(maas.Purge.PurgeRecordedData.Rejected))
        {
            if (_readIds is null)
                return new PurgeOutcome(sent, ["the function app was built without a way to read rows, so what the capture rule rejects cannot be found"]);
            return new PurgeOutcome(sent, await maas.Purge.PurgeRecordedData.RunRejectedAsync(Execute, _readIds, cancellationToken).ConfigureAwait(false));
        }

        if (_groups.Contains(maas.Purge.PurgeRecordedData.Scheduled))
        {
            if (_readIds is null)
                return new PurgeOutcome(sent, ["the function app was built without a way to read rows, so the scheduled runs' transcripts cannot be found"]);
            return new PurgeOutcome(sent, await maas.Purge.PurgeRecordedData.RunScheduledAsync(Execute, _readIds, cancellationToken).ConfigureAwait(false));
        }

        if (whose.IsEveryone)
            return new PurgeOutcome(sent, await maas.Purge.PurgeRecordedData.RunAsync(Execute, _groups, cancellationToken).ConfigureAwait(false));

        if (_readIds is null)
            return new PurgeOutcome(sent, ["the function app was built without a way to read transcripts, so one user's rows cannot be found"]);

        return new PurgeOutcome(sent, await maas.Purge.PurgeRecordedData.RunForUserAsync(Execute, _readIds, _groups, whose, cancellationToken).ConfigureAwait(false));
    }
}
