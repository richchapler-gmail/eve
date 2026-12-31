using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;
using maas.Providers;
using maas.Diagnostics;


namespace maas.Deploy;

// A Data Factory job that is one call to a function in the function app as the factory's identity; the wake runs on its own schedule trigger
// the redo is run by the nightly pipeline and the ask by each deploy, and they differ only in the function called, its body and what runs it.
public abstract class DeployDataFactoryFunctionCallPipeline : IDeployStep
{
    private readonly Func<string, TokenCredential> _credentialFactory;

    protected DeployDataFactoryFunctionCallPipeline(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public abstract string Id { get; }

    // The job's one word, which names its pipeline and trigger: pipeline_wake, trigger_wake.
    protected abstract string Job { get; }

    // What the trigger does, as its log line says it.
    protected abstract string Purpose { get; }

    // True for a job the nightly pipeline runs, which has no trigger of its own and retires the one it had.
    protected virtual bool RunByNightly => false;

    // True for a job the five-minute clock starts, which has no trigger of its own and retires the one it had.
    protected virtual bool RunByClock => false;

    private bool RetiresItsTrigger => RunByNightly || RunByClock;

    // What starts a job that has no trigger of its own, as the row says it; null for a job on its own schedule.
    protected virtual string? StartedBy => RunByNightly ? "the nightly pipeline runs it" : RunByClock ? Paused ? "the five-minute clock starts it, once it is no longer paused" : "the five-minute clock starts it" : null;

    // True while the job is paused: its pipeline is still written, but no run proves it, since a run is the work the pause stops.
    protected virtual bool Paused => false;

    // The word of an older job this one took over from, whose pipeline and trigger the row deletes; null for none.
    protected virtual string? ReplacedJob => null;

    protected virtual string TriggerDescription => string.Empty;

    // The pipeline's definition and the address it calls, for the function app on this host with this token audience.
    protected abstract (string Content, string Calls) Build(DeployContext context, string functionAppHost, string clientId);

    protected virtual Dictionary<string, JsonNode?> Recurrence(DataFactoryTrigger? existing, DateTimeOffset now) => new();

    public DeployTarget Target => DeployTarget.Permanent;

    public string? PriorStateRead => RetiresItsTrigger
        ? "the pipeline as the factory holds it, whether its retired trigger is still there, and whether a past run of it succeeded"
        : StartedBy is not null
        ? "the pipeline as the factory holds it, and whether a past run of it succeeded"
        : $"the {Job} trigger's state and start time, the pipeline as the factory holds it, and whether a past run of it succeeded";

    public abstract string? DeployResultKey { get; }

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    // The factory's shared references; a function call reads no dataset, so the table is empty.
    protected static DataFactoryReferences References(DeployContext context)
        => new(
            DeployAzureDataFactory.LinkedServiceName(context),
            DeployAzureDataFactory.DatasetName(context),
            string.Empty,
            DeployDataFactoryPipelines.QueryTimeout,
            DeployDataFactoryPipelines.CommandTimeout,
            DeployDataFactoryPipelines.ActivityTimeout);

    public string? ExpectedName(DeployContext context) => PipelineNameOf(context);

    private string PipelineNameOf(DeployContext context) => PipelineNameOf(context, Job);

    private string TriggerNameOf(DeployContext context) => TriggerNameOf(context, Job);

    private static string PipelineNameOf(DeployContext context, string job) => $"{context.PermanentPrefix}pipeline_{job}";

    private static string TriggerNameOf(DeployContext context, string job) => $"{context.PermanentPrefix}trigger_{job}";

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);

            string factoryId = DeployDataFactoryPipelines.FactoryId(context);
            string? published = await DeployDataFactoryPipelines.ReadAsync(http, DeployDataFactoryPipelines.PipelineUri(factoryId, PipelineNameOf(context)), cancellationToken);

            if (published is null)
                return DeployStepPresence.Missing(PipelineNameOf(context))
                    .Showing($"GET {context.DataFactoryName}/pipelines/{PipelineNameOf(context)} -> 404");

            if (StartedBy is not null && !RetiresItsTrigger)
                return DeployDataFactoryPipelines.Compare(Id, PipelineNameOf(context), published, null, context);

            var trigger = await DeployDataFactoryPipelines.ReadTriggerAsync(http, factoryId, TriggerNameOf(context), cancellationToken);
            var presence = RetiresItsTrigger
                ? DeployDataFactoryPipelines.WithoutRetiredTrigger(
                    DeployDataFactoryPipelines.Compare(Id, PipelineNameOf(context), published, null, context), TriggerNameOf(context), trigger)
                : DataFactoryTriggerRules.WithTriggerState(
                    DeployDataFactoryPipelines.Compare(Id, PipelineNameOf(context), published, trigger, context), TriggerNameOf(context), trigger, context.RunsSchedules);
            return ReplacedJob is { } replaced
                ? DeployDataFactoryPipelines.WithoutReplacedJob(presence, await DeployDataFactoryPipelines.ReadReplacedJobAsync(
                    http, factoryId, PipelineNameOf(context, replaced), TriggerNameOf(context, replaced), cancellationToken))
                : presence;
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        string pipelineName = PipelineNameOf(context);
        string triggerName = TriggerNameOf(context);

        try
        {
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);

            string factoryId = DeployDataFactoryPipelines.FactoryId(context);
            await DeployDataFactoryPipelines.RequireFactoryAsync(http, credential, context, cancellationToken);

            string host = await DeployDataFactoryPipelines.ResolveFunctionAppHostAsync(http, context, log, cancellationToken);
            string clientId = (context.ApplicationClientId ?? await DeployAzureApplicationRegistration.ResolveApplicationIdAsync(credential, context.ApplicationRegistrationName, cancellationToken))
                ?? throw new InvalidOperationException(
                    $"No application registration named {context.ApplicationRegistrationName} was found, so the {Job} call has no token audience Easy Auth would accept. Deploy the Azure Application Registration step.");

            var (built, calls) = Build(context, host, clientId);
            string content = DeployDataFactoryPipelines.WithDefinitionMark(built);
            log.Detail($"{Job} pipeline built: {LogDetail.Plural(content.Length, "char")}, calling {calls} as the factory's identity");

            string? existing = await DeployDataFactoryPipelines.ReadAsync(http, DeployDataFactoryPipelines.PipelineUri(factoryId, pipelineName), cancellationToken);
            bool definitionChanged = !DataFactoryPipelinePublication.Covers(existing, content);

            DataFactoryTrigger? trigger = null;
            if (RetiresItsTrigger)
                await DeployDataFactoryPipelines.WriteNightlyJobAsync(
                    http, factoryId, pipelineName, triggerName, content, $"{context.DataFactoryName}-pipeline-{Job}", context, log, cancellationToken);
            else if (StartedBy is not null)
                await DeployDataFactoryPipelines.WritePipelineAsync(http, pipelineName, content, $"{context.DataFactoryName}-pipeline-{Job}", context, log, cancellationToken);
            else
                trigger = await DeployDataFactoryPipelines.WriteWithTriggerAsync(
                    http, factoryId, pipelineName, triggerName, TriggerDescription, content, before => Recurrence(before, DateTimeOffset.UtcNow),
                    $"{context.DataFactoryName}-pipeline-{Job}", Purpose, context, log, cancellationToken);

            if (Paused)
                log.Detail($"the {Job} is paused, so no run proves it and nothing starts it");
            else
                await ProveAsync(http, factoryId, pipelineName, content, definitionChanged, log, cancellationToken);

            var verified = await DeployDataFactoryPipelines.VerifyAsync(http, Id, factoryId, pipelineName, StartedBy is null ? triggerName : null, content, context, log, cancellationToken);

            if (ReplacedJob is { } replaced)
                await DeployDataFactoryPipelines.RetireReplacedJobAsync(http, factoryId, PipelineNameOf(context, replaced), TriggerNameOf(context, replaced), log, cancellationToken);

            log.Success($"{char.ToUpperInvariant(Job[0])}{Job[1..]} pipeline ready: {pipelineName}");

            return DeployStepResult.Ok(
                pipelineName,
                new Dictionary<string, string>
                {
                    ["Name"] = pipelineName,
                    ["Factory"] = context.DataFactoryName,
                    ["Activities"] = string.Join(", ", DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name)),
                    ["Calls"] = calls,
                    ["Trigger"] = StartedBy is { } starter ? $"none of its own: {starter}" : $"{triggerName}: {trigger?.Describe() ?? "unread"}",
                    ["Verified"] = string.Join("; ", verified)
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"The {Job} pipeline {pipelineName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"The {Job} pipeline {pipelineName} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    // One real call, which is what the next run would do anyway; skipped when the newest run of this definition to end succeeded.
    private async Task ProveAsync(HttpClient http, string factoryId, string pipelineName, string content, bool definitionChanged, IDeployStepLog log, CancellationToken cancellationToken)
    {
        if (!definitionChanged && await DeployDataFactoryPipelines.ProvenByHistoryAsync(http, factoryId, pipelineName, content, log, cancellationToken))
            return;

        log.Detail($"proving the pipeline: running the {Job} once");
        var (runId, status, message) = await DeployDataFactoryPipelines.RunAndWaitAsync(http, factoryId, pipelineName, new JsonObject(), cancellationToken);

        switch (status)
        {
            case null:
                await DeployDataFactoryPipelines.WarnStillGoingAsync(http, factoryId, log, pipelineName, runId, cancellationToken);
                return;
            case "Succeeded":
                log.Detail($"proven: run {runId} succeeded");
                return;
            case "Cancelled":
                log.Detail($"run {runId} was cancelled, so the pipeline is unproven by this run; continuing");
                return;
            default:
                throw new InvalidOperationException($"The {Job} pipeline ran and FAILED, so it is not proven. Run {runId}: {message}");
        }
    }
}
