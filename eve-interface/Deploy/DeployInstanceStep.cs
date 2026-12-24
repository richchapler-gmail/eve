using System;
using System.Threading;
using System.Threading.Tasks;


namespace maas.Deploy;

// A step's work run against another instance's context, under its own row id, so the desktop can do for the instance GitHub deploys what
// only a person can do, with the same code that does it for its own. decision-github-deploys-a-second-instance-beside-the-desktops
public sealed class DeployInstanceStep : IDeployStep
{
    private readonly IDeployStep _inner;
    private readonly Func<DeployContext, DeployContext> _retarget;

    public DeployInstanceStep(string id, IDeployStep inner, Func<DeployContext, DeployContext> retarget)
    {
        Id = id;
        _inner = inner;
        _retarget = retarget;
    }

    public static DeployInstanceStep ForGitHubDeploy(string id, IDeployStep inner)
        => new(id, inner, context => context.ForGitHubDeploy());

    // The test instance's row runs the GitHub deploy's work with the test instance in its place, or the further copy the row is named for.
    public static DeployInstanceStep ForTestDeploy(string id, IDeployStep inner, bool asInstance, string? copy = null)
        => new(id, inner, context =>
        {
            var target = copy is null ? context.AsTestDeploy()
                : context.AsTestCopy(copy) ?? throw new InvalidOperationException($"{copy} is not in {DeclaredSettings.FileName}'s testCopies");
            return asInstance ? target.ForGitHubDeploy() : target;
        });

    public string Id { get; }

    public DeployStepKind Kind => _inner.Kind;

    public string? ManualInstruction => _inner.ManualInstruction;

    public DeployTarget Target => _inner.Target;

    public string? PriorStateRead => _inner.PriorStateRead;

    // No result key: the desktop's result file records its own instance, and a value from this one would be read as its own.
    public string? DeployResultKey => null;

    public string? ExpectedName(DeployContext context) => _inner.ExpectedName(_retarget(context));

    public string? PendingByDefault => _inner.PendingByDefault;

    public TimeSpan ProbeTimeout => _inner.ProbeTimeout;

    public string? Publishes(DeployContext context) => _inner.Publishes(_retarget(context));

    public Type WorkType => _inner.WorkType;

    public Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
        => _inner.RunAsync(_retarget(context), log, cancellationToken);

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => _inner.CheckAsync(_retarget(context), cancellationToken);
}
