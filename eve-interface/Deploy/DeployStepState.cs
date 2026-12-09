using System;


namespace maas.Deploy;

// The states a deploy row rests or moves in, kept free of any UI type so code that does not
// draw can reason about it. See eve-documentation/DECISIONS.md#decision-a-probe-reports-what-it-saw-and-never-guesses.
public enum DeployStepState
{
    Unconfirmed = 0,

    Running = 1,

    // Existence is enough when no settings are declared; otherwise all declared settings matched.
    Confirmed = 2,

    // Preserve persisted numeric state values; legacy value 3 is migrated to Confirmed on load.
    FailedToConfirm = 4,

    NotProven = 5,

    Divergent = 6,

    Error = 7,

    // Ticked for this Deploy All and not started yet: waiting on a row it depends on, or for a free place in the run.
    Pending = 8,

    // Cannot proceed until a person sets a value on Configure. Not a verdict on the resource, and not done: the row stays ticked for the next run.
    ConfigurationPending = 9
}

public static class DeployStepStatePolicy
{
    public static DeployStepState FromPresence(DeployStepPresenceState state) => state switch
    {
        DeployStepPresenceState.Exists => DeployStepState.Confirmed,
        DeployStepPresenceState.Missing or DeployStepPresenceState.Denied => DeployStepState.Error,
        DeployStepPresenceState.NotProven => DeployStepState.NotProven,
        DeployStepPresenceState.ConfigurationPending => DeployStepState.ConfigurationPending,
        DeployStepPresenceState.Differs => DeployStepState.Divergent,
        DeployStepPresenceState.Unknown => DeployStepState.Unconfirmed,
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, null)
    };

    // A row queued or running in this run shows the run, so seeding from the state file when the tab opens does not put its last result back.
    public static bool IsHeldByRun(DeployStepState state)
        => state is DeployStepState.Pending or DeployStepState.Running;
}
