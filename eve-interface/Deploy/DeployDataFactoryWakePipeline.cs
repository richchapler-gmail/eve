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


namespace maas.Deploy;

// The wake pipeline in Data Factory and its trigger every fifteen minutes: prepare_conversation called as the factory's identity, which starts
// Data Explorer when it has stopped itself. eve-documentation/DECISIONS.md#decision-data-factory-keeps-data-explorer-awake
public sealed class DeployDataFactoryWakePipeline : IDeployStep
{
    public const string StepId = "data-factory-wake-pipeline";

    public const string PipelineDescription =
        "Keeps Data Explorer awake: calls prepare_conversation in the function app as the factory's identity, which starts the cluster when it is stopped and answers at once when it runs. "
        + "A Dev cluster stops itself when idle and Azure withdraws its host name, so every tool fails until something starts it.";

    public const string TriggerDescription = "Every fifteen minutes, so a cluster that stopped itself is starting again within a quarter hour. Created started; a person may stop it and a deploy starts it again.";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployDataFactoryWakePipeline(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public DeployTarget Target => DeployTarget.Permanent;

    public string? PriorStateRead => "the wake trigger's state and start time, the pipeline as the factory holds it, and whether a past run of it succeeded";

    public string? DeployResultKey => "dataFactoryWakePipelineName";

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_wake";

    public static string TriggerName(DeployContext context) => $"{context.PermanentPrefix}trigger_wake";

    public string? ExpectedName(DeployContext context) => PipelineName(context);

    public static string PrepareUrl(string functionAppHost)
        => FunctionAppRoutes.InvokeUri(functionAppHost, FunctionAppRoutes.PrepareItem, "prepare_conversation");

    public static DataFactoryWakeSettings Settings(DeployContext context, string functionAppHost, string clientId)
        => new(
            new DataFactoryReferences(
                DeployAzureDataFactory.LinkedServiceName(context),
                DeployAzureDataFactory.DatasetName(context),
                string.Empty,
                DeployDataFactoryPipelines.QueryTimeout,
                DeployDataFactoryPipelines.CommandTimeout,
                DeployDataFactoryPipelines.ActivityTimeout),
            PipelineDescription,
            PrepareUrl(functionAppHost),
            ApplicationApiExposure.IdentifierUri(clientId),
            DeployDataFactoryPipelines.HttpRequestTimeout);

    // The recurrence the manifest declares; an existing trigger keeps its start so a redeploy does not move it.
    public static Dictionary<string, JsonNode?> TriggerParameters(DataFactoryTrigger? existing, DateTimeOffset now) => new()
    {
        ["frequency"] = DeployManifest.DeclaredValue(StepId, "trigger.frequency"),
        ["interval"] = int.Parse(DeployManifest.DeclaredValue(StepId, "trigger.interval"), System.Globalization.CultureInfo.InvariantCulture),
        ["timeZone"] = DeployManifest.DeclaredValue(StepId, "trigger.timeZone"),
        ["startTime"] = DataFactoryTriggerRules.HourlyStartTime(existing, now),
        ["endTime"] = DataFactoryTriggerRules.EndTime(now)
    };

    public Task<DeployStepPresence> CheckAsync(DeployContext context, CancellationToken cancellationToken)
        => DeployProbe.GuardAsync(async () =>
        {
            context.Validate();

            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(30), cancellationToken);

            string factoryId = DeployDataFactoryPipelines.FactoryId(context);
            string? published = await DeployDataFactoryPipelines.ReadAsync(http, DeployDataFactoryPipelines.PipelineUri(factoryId, PipelineName(context)), cancellationToken);

            if (published is null)
                return DeployStepPresence.Missing(PipelineName(context))
                    .Showing($"GET {context.DataFactoryName}/pipelines/{PipelineName(context)} -> 404");

            var trigger = await DeployDataFactoryPipelines.ReadTriggerAsync(http, factoryId, TriggerName(context), cancellationToken);
            return DataFactoryTriggerRules.WithTriggerState(
                DeployDataFactoryPipelines.Compare(StepId, PipelineName(context), published, trigger, context), TriggerName(context), trigger);
        });

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        string pipelineName = PipelineName(context);
        string triggerName = TriggerName(context);

        try
        {
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);

            string factoryId = DeployDataFactoryPipelines.FactoryId(context);
            await DeployDataFactoryPipelines.RequireFactoryAsync(http, credential, context, cancellationToken);

            string host = await DeployDataFactoryPipelines.ResolveFunctionAppHostAsync(http, context, log, cancellationToken);
            string clientId = (context.ApplicationClientId ?? await DeployAzureApplicationRegistration.ResolveApplicationIdAsync(credential, context.ApplicationRegistrationName, cancellationToken))
                ?? throw new InvalidOperationException(
                    $"No application registration named {context.ApplicationRegistrationName} was found, so prepare_conversation has no token audience Easy Auth would accept. Deploy the Azure Application Registration step.");

            var settings = Settings(context, host, clientId);
            string content = DataFactoryPipelinePublication.BuildWakeContent(settings);
            log.Detail($"wake pipeline built: {LogDetail.Plural(content.Length, "char")}, calling {settings.PrepareUrl} as the factory's identity for {settings.AuthenticationResource}");

            string? existing = await DeployDataFactoryPipelines.ReadAsync(http, DeployDataFactoryPipelines.PipelineUri(factoryId, pipelineName), cancellationToken);
            bool definitionChanged = !DataFactoryPipelinePublication.Covers(existing, content);

            var trigger = await DeployDataFactoryPipelines.WriteWithTriggerAsync(
                http, factoryId, pipelineName, triggerName, TriggerDescription, content, before => TriggerParameters(before, DateTimeOffset.UtcNow),
                $"{context.DataFactoryName}-pipeline-wake", "keeping Data Explorer awake every fifteen minutes", context, log, cancellationToken);

            await ProveAsync(http, factoryId, pipelineName, definitionChanged, log, cancellationToken);

            var verified = await DeployDataFactoryPipelines.VerifyAsync(http, StepId, factoryId, pipelineName, triggerName, content, context, log, cancellationToken);

            log.Success($"Wake pipeline ready: {pipelineName}");

            return DeployStepResult.Ok(
                pipelineName,
                new Dictionary<string, string>
                {
                    ["Name"] = pipelineName,
                    ["Factory"] = context.DataFactoryName,
                    ["Activities"] = string.Join(", ", DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name)),
                    ["Calls"] = settings.PrepareUrl,
                    ["Trigger"] = $"{triggerName}: {trigger?.Describe() ?? "unread"}",
                    ["Verified"] = string.Join("; ", verified)
                });
        }
        catch (OperationCanceledException)
        {
            log.Error($"The wake pipeline {pipelineName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex)
        {
            log.Error($"The wake pipeline {pipelineName} failed: {ex.Message}");
            return DeployStepResult.Failed(ex.Message);
        }
    }

    // One real call, which is what the next run would do anyway and starts the cluster if it is stopped; skipped when this definition has run green before.
    private static async Task ProveAsync(HttpClient http, string factoryId, string pipelineName, bool definitionChanged, IDeployStepLog log, CancellationToken cancellationToken)
    {
        if (!definitionChanged && await DeployDataFactoryPipelines.AnyRunSucceededAsync(http, factoryId, pipelineName, log, cancellationToken))
        {
            log.Detail("proven from history: the definition is unchanged and a previous run of it succeeded; not starting another run");
            return;
        }

        log.Detail("proving the pipeline: running it once, which starts Data Explorer if it is stopped");
        var (runId, status, message) = await DeployDataFactoryPipelines.RunAndWaitAsync(http, factoryId, pipelineName, new JsonObject(), cancellationToken);

        switch (status)
        {
            case null:
                log.Detail($"run {runId} was still going after {DeployDataFactoryPipelines.ProofWindow.TotalMinutes:0} minute(s), so it is unproven by this run; read it in the factory's monitor");
                return;
            case "Succeeded":
                log.Detail($"proven: run {runId} succeeded");
                return;
            case "Cancelled":
                log.Detail($"run {runId} was cancelled, so the pipeline is unproven by this run; continuing");
                return;
            default:
                throw new InvalidOperationException($"The wake pipeline ran and FAILED, so it is not proven. Run {runId}: {message}");
        }
    }
}
