using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;


namespace maas.Deploy;

// The fold pipeline in Data Factory and its hourly trigger: the Bronze chunks written since the last fold folded into Silver, a few new ones a run.
// eve-documentation/DECISIONS.md#decision-silver-chunks-fold-hourly-a-few-at-a-time-in-the-data-factory
public sealed class DeployDataFactoryFoldPipeline : IDeployStep
{
    public const string StepId = "data-factory-fold-pipeline";

    public static readonly string PipelineDescription =
        $"Folds chunks hourly: the Bronze chunks written since the last fold join the Silver chunk they match, and the rest fold into at most {ChunkFolding.NewPerRun} new Silver chunks a run, "
        + "by replacing SilverChunks with what fold_chunks returns. One run at a time; the Chunks page's Fold chunks starts a run of this same pipeline.";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployDataFactoryFoldPipeline(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public DeployTarget Target => DeployTarget.Permanent;

    public string? PriorStateRead => "the fold trigger's state and start time, the pipeline as the factory holds it, and whether a past run of it succeeded";

    public string? DeployResultKey => "dataFactoryFoldPipelineName";

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_fold";

    public static string TriggerName(DeployContext context) => $"{context.PermanentPrefix}trigger_fold";

    public string? ExpectedName(DeployContext context) => PipelineName(context);

    public static DataFactoryFoldSettings Settings(DeployContext context)
        => new(
            new DataFactoryReferences(
                DeployAzureDataFactory.LinkedServiceName(context),
                DeployAzureDataFactory.DatasetName(context),
                string.Empty,
                DeployDataFactoryPipelines.QueryTimeout,
                DeployDataFactoryPipelines.CommandTimeout,
                DeployDataFactoryPipelines.ActivityTimeout),
            PipelineDescription,
            ChunkFolding.Command);

    public const string TriggerDescription = "The hourly fold of Bronze chunks into Silver. Created started, because folding hourly is a standing decision; a person may stop it and a deploy starts it again.";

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

            var compared = DeployDataFactoryPipelines.Compare(StepId, PipelineName(context), published, trigger, context);
            return ChunkFolding.Paused ? compared : DataFactoryTriggerRules.WithTriggerState(compared, TriggerName(context), trigger, context.RunsSchedules);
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

            string content = DataFactoryPipelinePublication.BuildFoldContent(Settings(context));
            log.Detail($"fold pipeline built: {LogDetail.Plural(content.Length, "char")}, one command, at most {ChunkFolding.NewPerRun} new Silver chunks a run");

            string? existing = await DeployDataFactoryPipelines.ReadAsync(http, DeployDataFactoryPipelines.PipelineUri(factoryId, pipelineName), cancellationToken);
            bool definitionChanged = !DataFactoryPipelinePublication.Covers(existing, content);

            var trigger = await DeployDataFactoryPipelines.WriteWithTriggerAsync(
                http, factoryId, pipelineName, triggerName, TriggerDescription, content, before => TriggerParameters(before, DateTimeOffset.UtcNow),
                $"{context.DataFactoryName}-pipeline-fold", "folding chunks hourly", context, log, cancellationToken,
                startTrigger: !ChunkFolding.Paused);

            if (ChunkFolding.Paused)
                log.Detail("the fold is paused until it is redesigned, so no run proves it and its hourly trigger stays stopped");
            else
                await ProveAsync(http, factoryId, pipelineName, definitionChanged, log, cancellationToken);

            var verified = await DeployDataFactoryPipelines.VerifyAsync(http, StepId, factoryId, pipelineName, triggerName, content, context, log, cancellationToken);

            log.Success($"Fold pipeline ready: {pipelineName}");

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
        catch (OperationCanceledException)
        {
            log.Error($"The fold pipeline {pipelineName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex)
        {
            log.Error($"The fold pipeline {pipelineName} failed: {ex.Message}");
            return DeployStepResult.Failed(ex.Message);
        }
    }

    // One real fold, which is what the next hourly run would do anyway; skipped when this definition has run green before.
    private static async Task ProveAsync(HttpClient http, string factoryId, string pipelineName, bool definitionChanged, IDeployStepLog log, CancellationToken cancellationToken)
    {
        if (!definitionChanged && await DeployDataFactoryPipelines.AnyRunSucceededAsync(http, factoryId, pipelineName, log, cancellationToken))
        {
            log.Detail("proven from history: the definition is unchanged and a previous run of it succeeded; not starting another run");
            return;
        }

        log.Detail($"proving the pipeline: running it once, which folds the Bronze chunks written since the last fold into {EveTables.SilverChunks}");

        var (runId, status, message) = await DeployDataFactoryPipelines.RunAndWaitAsync(http, factoryId, pipelineName, new JsonObject(), cancellationToken);

        switch (status)
        {
            case null:
                log.Detail($"run {runId} was still going after {DeployDataFactoryPipelines.ProofWindow.TotalMinutes:0} minute(s), so it is unproven by this run; read it in the factory's monitor");
                return;
            case "Succeeded":
                log.Detail($"proven: run {runId} succeeded and folded what was new");
                return;
            case "Cancelled":
                log.Detail($"run {runId} was cancelled, so the pipeline is unproven by this run; continuing");
                return;
            default:
                throw new InvalidOperationException($"The fold pipeline ran and FAILED, so it is not proven. Run {runId}: {message}");
        }
    }
}
