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

// Validate eve in Data Factory: GitHub's deploy eve workflow started on main with the token the vault holds, run by the nightly pipeline so a
// drift from main is put back. decision-scheduled-work-is-staged-in-the-database-and-the-model-runs-once
public sealed class DeployDataFactoryDeployPipeline : IDeployStep
{
    public const string StepId = "data-factory-deploy-pipeline";

    public const string PipelineDescription =
        "Validate eve, run by the nightly pipeline: reads the GitHub token from the vault as the factory's identity, then starts GitHub's deploy eve workflow on main with it, which puts back anything that drifted from main and writes what it did to Logs.";

    // The workflow and branch the nightly validation starts.
    public const string WorkflowFile = "deploy-eve.yml";
    public const string Branch = "main";

    // The secret's name, the instance's prefix and its part, as the Anthropic keys are named.
    public static string TokenSecretNameFor(string prefix) => $"{prefix}-github-actions-token";

    // The repository the deploy runs in, which GitHub names for every run; never written into a tracked file.
    public static string RepositoryOf(Func<string, string?> environment)
        => environment("GITHUB_REPOSITORY") is { Length: > 0 } repository
            ? repository
            : throw new InvalidOperationException("GITHUB_REPOSITORY is not set, so the deploy pipeline has no repository to start deploy eve in; this row runs in GitHub's deploy.");

    public static string DispatchUrl(string repository, string workflowFile) => $"https://api.github.com/repos/{repository}/actions/workflows/{workflowFile}/dispatches";

    public static string TokenSecretUrl(DeployContext context)
        => $"{context.KeyVaultUri}secrets/{TokenSecretNameFor(context.PermanentPrefix)}?api-version={DeployDataFactoryCostsPipeline.KeyVaultApiVersion}";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployDataFactoryDeployPipeline(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public DeployTarget Target => DeployTarget.Permanent;

    public string? PriorStateRead => "the pipeline as the factory holds it and whether its retired trigger is still there";

    public string? DeployResultKey => "dataFactoryDeployPipelineName";

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_deploy";

    // Its own schedule before the nightly pipeline took it, deleted by the deploy where it is still found.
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
            TokenSecretUrl(context),
            DeployDataFactoryCostsPipeline.KeyVaultResource,
            DispatchUrl(repository, WorkflowFile),
            Branch,
            DeployDataFactoryPipelines.HttpRequestTimeout);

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
            return DeployDataFactoryPipelines.WithoutRetiredTrigger(
                DeployDataFactoryPipelines.Compare(StepId, PipelineName(context), published, null, context), TriggerName(context), trigger);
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

            await DeployDataFactoryPipelines.WriteNightlyJobAsync(
                http, factoryId, pipelineName, triggerName, content, $"{context.DataFactoryName}-pipeline-deploy", context, log, cancellationToken);

            // Not proved by a run: a run starts a deploy, which would run this row again.

            var verified = await DeployDataFactoryPipelines.VerifyAsync(http, StepId, factoryId, pipelineName, null, content, context, log, cancellationToken);

            log.Success($"Deploy pipeline ready: {pipelineName}");

            return DeployStepResult.Ok(
                pipelineName,
                new Dictionary<string, string>
                {
                    ["Name"] = pipelineName,
                    ["Factory"] = context.DataFactoryName,
                    ["Activities"] = string.Join(", ", DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name)),
                    ["Starts"] = $"{WorkflowFile} on {Branch}",
                    ["Trigger"] = "none of its own: the nightly pipeline runs it",
                    ["Verified"] = string.Join("; ", verified)
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"The deploy pipeline {pipelineName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"The deploy pipeline {pipelineName} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

}
