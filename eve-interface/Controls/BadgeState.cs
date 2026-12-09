namespace maas.Controls;

// Every state anything in this app badges, in one enum because the badge is one control and needs one mapping.
public enum BadgeState
{
    // Deploy steps: a step hands off to a confirmation and Azure decides, so there are four resting states and two in flight.
    // The word is the carrier and the glyph seconds it; the hue is for scanning and carries nothing on its own.

    // The start position. Nothing established about this resource yet, and confirmation begins
    // immediately, so in practice this is the moment before the first answer arrives.
    Unconfirmed,

    // Transient by definition: it must clear on every path out of the probe, including cancellation and exception.
    Confirming,

    // Deploying now; the other in-flight state.
    Running,

    // In this Deploy All and not started yet.
    Pending,

    // Cannot proceed until a person sets a value on Configure; the row's comment names which one.
    ConfigurationPending,

    // The live read succeeded and all declared checks matched, or existence was the whole check.
    Confirmed,

    // We tried and reached no verdict: refused, timed out or transport failure. That is a statement about our knowledge, not about the resource.
    // See eve-documentation/DECISIONS.md#decision-a-probe-reports-what-it-saw-and-never-guesses.
    FailedToConfirm,

    NotProven,

    // Found live and different from what this repository declares, with a deploy that would reconcile it.
    // Amber, beside FailedToConfirm, because both mean attention rather than alarm.
    Divergent,

    // We reached a verdict and it is bad: not deployed, not matching, built by a failed step, or held from another deployment.
    Error,

    // Who does the work, not what state it is in. It rides beside the row's real state, because a manual step is confirmed by the same probe as any other.
    Manual,

    // A row that runs fewer commands at once than Concurrent Deploys allows, whatever the slider says; how it runs, not a state.
    FewerAtOnce,

    // Run's turn before a packed turn: part of the turn it leads into rather than a verdict, so it wears no question mark.
    TurnBefore,

    // A step of Enrich in a prompt bubble's row: waiting for Enrich to be called, running while it is, done when it answered, failed when it did not.
    EnrichWaiting,
    EnrichRunning,
    EnrichDone,
    EnrichFailed,

    // When a transcript turn was said; its text is the time.
    Entered
}
