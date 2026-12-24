using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;
using maas.Diagnostics;

namespace maas.Deploy;

// The one nightly schedule in Data Factory: a pipeline that runs each nightly job's own pipeline, and the one daily trigger that runs it.
// decision-one-nightly-trigger-runs-every-nightly-job
public sealed class DeployDataFactoryNightlyPipeline : IDeployStep
{
    public const string StepId = "data-factory-nightly-pipeline";

    // 07:47 UTC, the small hours in the owner's day, off the hour so it does not queue behind every other schedule that starts on one.
    public const int NightlyHourUtc = 7;
    public const int NightlyMinute = 47;

    public const string PipelineDescription =
        "The one nightly schedule: captures the costs and summarizes the outdated turns side by side, then validates eve once both have finished, "
        + "each by running that job's own pipeline while the job's queue item is Open; each run is written back to its queue item.";

    public const string TriggerDescription = "Daily at 07:47 UTC, the one schedule every nightly job runs from. Created started; a person may stop it and a deploy starts it again.";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployDataFactoryNightlyPipeline(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public DeployTarget Target => DeployTarget.Permanent;

    public string? PriorStateRead => "the nightly trigger's state and start time and the pipeline as the factory holds it";

    public string? DeployResultKey => "dataFactoryNightlyPipelineName";

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_nightly";

    public static string TriggerName(DeployContext context) => $"{context.PermanentPrefix}trigger_nightly";

    public string? ExpectedName(DeployContext context) => PipelineName(context);

    public static DataFactoryNightlySettings Settings(DeployContext context)
        => new(
            new DataFactoryReferences(
                DeployAzureDataFactory.LinkedServiceName(context),
                DeployAzureDataFactory.DatasetName(context),
                DataFactoryPipelinePublication.DataExplorerSourceType,
                DeployDataFactoryPipelines.QueryTimeout,
                DeployDataFactoryPipelines.CommandTimeout,
                DeployDataFactoryPipelines.ActivityTimeout),
            PipelineDescription,
            DeployDataFactoryCostsPipeline.PipelineName(context),
            DeployDataFactoryRedoPipeline.PipelineName(context),
            DeployDataFactoryDeployPipeline.PipelineName(context),
            RedoTurns.Paused);

    // The recurrence the manifest declares, at the nightly hour; an existing trigger keeps its start so a redeploy does not move it.
    public static Dictionary<string, JsonNode?> TriggerParameters(DataFactoryTrigger? existing, DateTimeOffset now) => new()
    {
        ["frequency"] = DeployManifest.DeclaredValue(StepId, "trigger.frequency"),
        ["interval"] = int.Parse(DeployManifest.DeclaredValue(StepId, "trigger.interval"), System.Globalization.CultureInfo.InvariantCulture),
        ["timeZone"] = DeployManifest.DeclaredValue(StepId, "trigger.timeZone"),
        ["startTime"] = DataFactoryTriggerRules.DailyStartTime(existing, now, NightlyHourUtc, NightlyMinute),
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
                DeployDataFactoryPipelines.Compare(StepId, PipelineName(context), published, trigger, context), TriggerName(context), trigger, context.RunsSchedules);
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

            var settings = Settings(context);
            string content = DataFactoryPipelinePublication.BuildNightlyContent(settings);
            log.Detail(settings.RedoPaused
                ? $"nightly pipeline built: {settings.CostsPipeline}, then {settings.DeployPipeline}, each while its queue item is Open; {settings.RedoPipeline} is paused, so the night leaves it out"
                : $"nightly pipeline built: {settings.CostsPipeline} and {settings.RedoPipeline} side by side, then {settings.DeployPipeline}, each while its queue item is Open");

            var trigger = await DeployDataFactoryPipelines.WriteWithTriggerAsync(
                http, factoryId, pipelineName, triggerName, TriggerDescription, content, before => TriggerParameters(before, DateTimeOffset.UtcNow),
                $"{context.DataFactoryName}-pipeline-nightly", "running every nightly job", context, log, cancellationToken);

            // Not proved by a run: a run validates eve, which starts a deploy; each job's own pipeline is proved by its own row.

            var verified = await DeployDataFactoryPipelines.VerifyAsync(http, StepId, factoryId, pipelineName, triggerName, content, context, log, cancellationToken);

            log.Success($"Nightly pipeline ready: {pipelineName}");

            return DeployStepResult.Ok(
                pipelineName,
                new Dictionary<string, string>
                {
                    ["Name"] = pipelineName,
                    ["Factory"] = context.DataFactoryName,
                    ["Activities"] = string.Join(", ", DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name)),
                    ["Trigger"] = $"{triggerName}: {trigger?.Describe() ?? "unread"}",
                    ["Verified"] = string.Join("; ", verified)
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"The nightly pipeline {pipelineName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"The nightly pipeline {pipelineName} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }
}
