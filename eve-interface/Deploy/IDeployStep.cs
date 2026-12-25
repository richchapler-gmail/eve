using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;


namespace maas.Deploy;

// Which resource group a step deploys into; PriorStateRead carries what a step reads separately.
public enum DeployTarget
{
    Permanent
}

// Who does the work, not what the work is or whether it worked.
// A manual step still probes and compares like any other, because the mark never says whether it can be verified.
public enum DeployStepKind
{
    Automated,
    Manual
}

// One individually deployable piece of the Eve deployment. Steps are idempotent so a step can be
// re-run against an existing timestamp without recreating what is already there.
public interface IDeployStep
{
    string Id { get; }

    // The row's title and description, which deploy-manifest.json declares; ManifestDeployStep supplies them, and a row built from data overrides them.
    string Title => Id;

    string Description => string.Empty;

    // Whether a person performs this step's work. Automated unless a step says otherwise, so a step
    // asking to be exempt from counting as a failure has to say so out loud.
    DeployStepKind Kind => DeployStepKind.Automated;

    // What a person needs in order to do it correctly, limited to what is fixed at creation or globally constrained.
    // Anything the step reconciles itself does not belong here.
    string? ManualInstruction => null;

    // There is one group; the target stays declared so the question is askable if a second one appears.
    DeployTarget Target => DeployTarget.Permanent;

    // The platform's own name for the thing, then the role it plays here in parentheses.
    // deploy-manifest.json declares it for every row; only a row built from data answers it in code.
    string ResourceType => "";

    // Exactly what this step publishes, as text, so its lineage is that text rather than the whole source it is written in; null follows the source.
    // decision-a-deploy-step-runs-only-when-its-lineage-changed
    string? Publishes(DeployContext context) => null;

    // The class that does the work, whose own source file is part of its lineage; a wrapper answers its inner step's.
    Type WorkType => GetType();

    // What state predating this run the step reads, named, or null when it reads none.
    // Name the resource, not the category.
    string? PriorStateRead => null;

    // Requirements this row has, or confers, that the tree does not draw.
    // The tree shows order, and edges that cross tracks are requirements it cannot hold.
    string? AlsoRequires => null;

    // The reverse, for a resource whose dependents live in another branch entirely.
    string? RequiredBy => null;

    // The key in the deploy result JSON that names this resource, where one exists.
    // Only used to say what the last deployment recorded when Azure could not be reached, always labelled as unconfirmed.
    string? DeployResultKey => null;

    // The name this step creates or looks for, so a run's log reads as the manifest of how things are supposed to be before anything is confirmed.
    // Null where there is no honest name, such as a role assignment or a code publish.
    string? ExpectedName(DeployContext context) => null;

    // What a pending row of this step is waiting for when nothing this session has said, such as a result restored at startup.
    string? PendingByDefault => null;

    Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken);

    // How long this step gets to answer before the row is told there was no answer.
    // A step that needs more than the default says so, and why, in its own file.
    TimeSpan ProbeTimeout => TimeSpan.FromSeconds(30);

    // Answers "does this resource exist right now". This is a read-only probe and must stay cheap enough to run ten at once.
    Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken);
}

// See decision-a-probe-reports-what-it-saw-and-never-guesses.
public enum DeployStepPresenceState
{
    // Read live and matched declared intent, or no settings were declared so existence is the whole check.
    Exists,

    Differs,
    Missing,

    // Asked, and refused. An access problem stated as one, rather than counted among the states
    // that mean "nothing has been decided yet".
    Denied,

    // Saved configuration matches; runtime evidence has not arrived. This is not a failed deploy.
    NotProven,

    // The step cannot proceed until a person sets a value on Configure; the detail names the setting.
    ConfigurationPending,

    Unknown
}

public sealed record DeployStepPresence(DeployStepPresenceState State, string Detail)
{
    // What the probe actually did, produced by the comparison itself rather than logged beside it.
    // A line written next to the work can describe work that then does not happen.
    public IReadOnlyList<string> Evidence { get; init; } = Array.Empty<string>();

    public DeployStepPresence Showing(params string[] evidence) => this with { Evidence = evidence };

    // What a NOT PROVEN check is still waiting for, in the badge's words, so the row says what is pending rather than only that something is.
    public string? Pending { get; init; }

    public DeployStepPresence Awaiting(string pending) => this with { Pending = pending };

    // A successful read confirms the resource when there are no declared settings to compare.
    public static DeployStepPresence Exists(string detail) => new(DeployStepPresenceState.Exists, detail);

    public static DeployStepPresence Differs(string detail) => new(DeployStepPresenceState.Differs, detail);

    public static DeployStepPresence Missing(string detail = "not found") => new(DeployStepPresenceState.Missing, detail);

    public static DeployStepPresence Denied(string reason) => new(DeployStepPresenceState.Denied, reason);

    public static DeployStepPresence Unknown(string reason) => new(DeployStepPresenceState.Unknown, reason);

    public static DeployStepPresence NotProven(string reason) => new(DeployStepPresenceState.NotProven, reason);


    // decision-a-row-waiting-on-configure-reads-configuration-pending
    public static DeployStepPresence AwaitingConfiguration(string reason) => new(DeployStepPresenceState.ConfigurationPending, reason);

    // A refusal, in any of the shapes Azure states one, kept in one place because the shapes vary by service.
    public static bool ReadsAsDenial(string? detail)
        => detail is not null
        && (detail.Contains("denied", StringComparison.OrdinalIgnoreCase)
         || detail.Contains("does not have authorization", StringComparison.OrdinalIgnoreCase)
         || detail.Contains("AuthorizationFailed", StringComparison.OrdinalIgnoreCase)
         || detail.Contains("Insufficient privileges", StringComparison.OrdinalIgnoreCase)
         || detail.Contains("Forbidden", StringComparison.OrdinalIgnoreCase)
         || detail.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase));
}

// Where a step writes its progress. The app routes this to the Deploy step list.
public interface IDeployStepLog
{
    void Step(string message);

    void Detail(string message);

    void Success(string message);

    void Error(string message);

    // Something needs a look and nothing failed; Logs keep it where a deploy writes there, and any other reader shows it as a detail.
    void Warning(string message) => Detail(message);
}

public sealed record DeployStepResult(bool Succeeded, string Summary, IReadOnlyDictionary<string, string> Outputs)
{
    // The step deliberately did not act: not a success, and not a failure that makes the deployment incomplete.
    // Succeeded stays true because it only answers whether the run may continue; callers branch on WasSkipped first.
    public bool WasSkipped { get; private init; }

    public static DeployStepResult Ok(string summary, IReadOnlyDictionary<string, string>? outputs = null)
        => new(true, summary, outputs ?? new Dictionary<string, string>());

    // A failure may still have learned something, and facts it observed must survive in the outputs.
    // Verdicts go in the summary and the Succeeded flag, which stays false.
    public static DeployStepResult Failed(string summary, IReadOnlyDictionary<string, string>? outputs = null)
        => new(false, summary, outputs ?? new Dictionary<string, string>());

    // Carries no outputs, deliberately: a step that did not act produced nothing, and the deploy
    // result file names only what a deployment actually created.
    public static DeployStepResult Skipped(string reason)
        => new(true, reason, new Dictionary<string, string>()) { WasSkipped = true };

    // Skipped because what Azure holds already matches what the step would load, so there was nothing to do; summaries say "Already matched", not "Skipped".
    public bool AlreadyMatched { get; private init; }

    public static DeployStepResult SkippedAsAlreadyMatched(string summary)
        => new(true, summary, new Dictionary<string, string>()) { WasSkipped = true, AlreadyMatched = true };
}

// The skip clauses of a Deploy All summary: steps that found Azure already matching are named apart from steps skipped for a reason the person should read.
public static class DeploySkipSummary
{
    public static string Clauses(IEnumerable<(string Title, bool AlreadyMatched)> skipped)
    {
        var steps = (skipped ?? []).ToArray();
        string matched = string.Join(", ", steps.Where(step => step.AlreadyMatched).Select(step => step.Title));
        string other = string.Join(", ", steps.Where(step => !step.AlreadyMatched).Select(step => step.Title));
        return (matched.Length > 0 ? $" Already matched: {matched}." : string.Empty)
            + (other.Length > 0 ? $" Skipped: {other}." : string.Empty);
    }
}
