using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;


namespace maas.Deploy;

// The nightly deploy in Data Factory: GitHub's deploy eve workflow started on main with the token the vault holds, so every scheduled job is the
// factory's. eve-documentation/DECISIONS.md#decision-scheduled-work-is-staged-in-the-database-and-the-model-runs-once
public sealed class DeployDataFactoryDeployPipeline : IDeployStep
{
    public const string StepId = "data-factory-deploy-pipeline";

    public const string PipelineDescription =
        "The nightly deploy: reads the GitHub token from the vault as the factory's identity, then starts GitHub's deploy eve workflow on main with it, which deploys everything and writes what it did to Logs.";

    public const string TriggerDescription = "Daily at 09:17 UTC, the hour GitHub's own schedule ran it before the factory took it. Created started; a person may stop it and a deploy starts it again.";

    // The workflow and branch the nightly deploy starts, and the hour it ran on GitHub's own schedule before it moved here.
    public const string WorkflowFile = "deploy-eve.yml";
    public const string Branch = "main";
    public const int DeployHourUtc = 9;
    public const int DeployMinute = 17;

    // The secret's name, the instance's prefix and its part, as the Anthropic keys are named.
    public static string TokenSecretNameFor(string prefix) => $"{prefix}-github-actions-token";

    // The repository the deploy runs in, which GitHub names for every run; never written into a tracked file.
    public static string RepositoryOf(Func<string, string?> environment)
        => environment("GITHUB_REPOSITORY") is { Length: > 0 } repository
            ? repository
            : throw new InvalidOperationException("GITHUB_REPOSITORY is not set, so the deploy pipeline has no repository to start deploy eve in; this row runs in GitHub's deploy.");

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployDataFactoryDeployPipeline(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public DeployTarget Target => DeployTarget.Permanent;

    public string? PriorStateRead => "the deploy trigger's state and start time and the pipeline as the factory holds it";

    public string? DeployResultKey => "dataFactoryDeployPipelineName";

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_deploy";

    public static string TriggerName(DeployContext context) => $"{context.PermanentPrefix}trigger_deploy";

    public string? ExpectedName(DeployContext context) => PipelineName(context);

    public static DataFactoryDeploySettings Settings(DeployContext context, string repository)
        => new(
            new DataFactoryReferences(
                DeployAzureDataFactory.LinkedServiceName(context),
                DeployAzureDataFactory.DatasetName(context),
                string.Empty,
                DeployDataFactoryPipelines.QueryTimeout,
                DeployDataFactoryPipelines.CommandTimeout,
                DeployDataFactoryPipelines.ActivityTimeout),
            PipelineDescription,
            $"{context.KeyVaultUri}secrets/{TokenSecretNameFor(context.PermanentPrefix)}?api-version={DeployDataFactoryCostsPipeline.KeyVaultApiVersion}",
            DeployDataFactoryCostsPipeline.KeyVaultResource,
            $"https://api.github.com/repos/{repository}/actions/workflows/{WorkflowFile}/dispatches",
            Branch,
            DeployDataFactoryPipelines.HttpRequestTimeout);

    // The recurrence the manifest declares, at the deploy hour; an existing trigger keeps its start so a redeploy does not move it.
    public static Dictionary<string, JsonNode?> TriggerParameters(DataFactoryTrigger? existing, DateTimeOffset now) => new()
    {
        ["frequency"] = DeployManifest.DeclaredValue(StepId, "trigger.frequency"),
        ["interval"] = int.Parse(DeployManifest.DeclaredValue(StepId, "trigger.interval"), System.Globalization.CultureInfo.InvariantCulture),
        ["timeZone"] = DeployManifest.DeclaredValue(StepId, "trigger.timeZone"),
        ["startTime"] = DataFactoryTriggerRules.DailyStartTime(existing, now, DeployHourUtc, DeployMinute),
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

            var settings = Settings(context, RepositoryOf(Environment.GetEnvironmentVariable));
            string content = DataFactoryPipelinePublication.BuildDeployContent(settings);
            log.Detail($"deploy pipeline built: {LogDetail.Plural(content.Length, "char")}, starting {WorkflowFile} on {Branch} with the token in {TokenSecretNameFor(context.PermanentPrefix)}");

            var trigger = await DeployDataFactoryPipelines.WriteWithTriggerAsync(
                http, factoryId, pipelineName, triggerName, TriggerDescription, content, before => TriggerParameters(before, DateTimeOffset.UtcNow),
                $"{context.DataFactoryName}-pipeline-deploy", "deploying eve nightly", context, log, cancellationToken);

            // Not proved by a run: a run starts a deploy, which would run this row again.

            var verified = await DeployDataFactoryPipelines.VerifyAsync(http, StepId, factoryId, pipelineName, triggerName, content, context, log, cancellationToken);

            log.Success($"Deploy pipeline ready: {pipelineName}");

            return DeployStepResult.Ok(
                pipelineName,
                new Dictionary<string, string>
                {
                    ["Name"] = pipelineName,
                    ["Factory"] = context.DataFactoryName,
                    ["Activities"] = string.Join(", ", DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name)),
                    ["Starts"] = $"{WorkflowFile} on {Branch}",
                    ["Trigger"] = $"{triggerName}: {trigger?.Describe() ?? "unread"}",
                    ["Verified"] = string.Join("; ", verified)
                });
        }
        catch (OperationCanceledException)
        {
            log.Error($"The deploy pipeline {pipelineName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex)
        {
            log.Error($"The deploy pipeline {pipelineName} failed: {ex.Message}");
            return DeployStepResult.Failed(ex.Message);
        }
    }

}
