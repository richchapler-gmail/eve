using System;
using System.Threading;
using System.Threading.Tasks;


namespace maas.Deploy;

// A step as the Deploy tab shows it: the work is the inner step's, and the title, resource type, description and edges are the manifest's.
// eve-documentation/DECISIONS.md#decision-the-deploy-manifest-declares-every-row
public sealed class ManifestDeployStep : IDeployStep
{
    private readonly IDeployStep _inner;
    private readonly DeployManifestStep _declared;

    public ManifestDeployStep(IDeployStep inner, DeployManifestStep declared)
    {
        if (!string.Equals(inner.Id, declared.Id, StringComparison.Ordinal))
            throw new InvalidOperationException($"deploy-manifest.json declares '{declared.Id}' and the code built for it answers '{inner.Id}'; the row would report under one id and record under another.");

        _inner = inner;
        _declared = declared;
    }

    public string Id => _declared.Id;

    public string Title => _declared.Title;

    public string Description => _declared.Description;

    public string ResourceType => _declared.ResourceType;

    public string? AlsoRequires => DeployManifestStep.Join(_declared.AlsoRequires);

    public string? RequiredBy => DeployManifestStep.Join(_declared.RequiredBy);

    public DeployStepKind Kind => _inner.Kind;

    public string? ManualInstruction => _inner.ManualInstruction;

    public DeployTarget Target => _inner.Target;

    public string? PriorStateRead => _inner.PriorStateRead;

    public string? DeployResultKey => _inner.DeployResultKey;

    public string? ExpectedName(DeployContext context) => _inner.ExpectedName(context);

    public string? PendingByDefault => _inner.PendingByDefault;

    public TimeSpan ProbeTimeout => _inner.ProbeTimeout;

    public string? Publishes(DeployContext context) => _inner.Publishes(context);

    public Type WorkType => _inner.WorkType;

    public Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
        => _inner.RunAsync(context, log, cancellationToken);

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => _inner.CheckAsync(context, cancellationToken);
}
