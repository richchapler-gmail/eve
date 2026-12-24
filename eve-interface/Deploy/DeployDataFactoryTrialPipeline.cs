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

// The trial job in Data Factory: started from the Evaluations tab with a trial id, it calls evaluate-start-trial until ready, then evaluate-run-step once per step until the trial is done.
// It carries no trigger: a trial is started by a person. decision-a-test-run-is-a-data-factory-job-advancing-one-step-at-a-time
public sealed class DeployDataFactoryTrialPipeline : IDeployStep
{
    public const string StepId = "data-factory-trial-pipeline";

    public const string PipelineDescription =
        "Plays one trial: an Until loop calls evaluate-start-trial until the trial has waited its turn and is ready, then a second calls evaluate-run-step, which performs the trial's next step and says how long to wait, "
        + "and waits that long and calls again until the function says the trial is done. A start that fails or a loop that stops short marks the trial failed in Trials.";

    // A trial id no Trials row names, so the proving run's one call answers done without playing anything.
    public const string ProvingRunId = "proving-no-such-run";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployDataFactoryTrialPipeline(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public DeployTarget Target => DeployTarget.Permanent;

    public string? PriorStateRead => "the pipeline as the factory holds it, and whether a past run of it succeeded";

    public string? DeployResultKey => "dataFactoryTrialPipelineName";

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_trial";

    public string? ExpectedName(DeployContext context) => PipelineName(context);

    public static string RunStepUrl(string functionAppHost)
        => FunctionAppRoutes.InvokeUri(functionAppHost, FunctionAppRoutes.EvaluateItem, FunctionAppRoutes.RunStepFunction);

    public static string StartUrl(string functionAppHost)
        => FunctionAppRoutes.InvokeUri(functionAppHost, FunctionAppRoutes.EvaluateItem, FunctionAppRoutes.StartTrialFunction);

    public static DataFactoryTrialSettings Settings(DeployContext context, string functionAppHost, string clientId)
        => new(
            // No Lookup reads through the dataset, so the manifest declares no source type for this row and none is sent.
            new DataFactoryReferences(
                DeployAzureDataFactory.LinkedServiceName(context),
                DeployAzureDataFactory.DatasetName(context),
                string.Empty,
                DeployDataFactoryPipelines.QueryTimeout,
                DeployDataFactoryPipelines.CommandTimeout,
                DeployDataFactoryPipelines.ActivityTimeout),
            PipelineDescription,
            RunStepUrl(functionAppHost),
            ApplicationApiExposure.IdentifierUri(clientId),
            DeployDataFactoryPipelines.HttpRequestTimeout,
            TrialTable.RecordFailedByPipelineCommand(
                $"@{{variables('{DataFactoryPipelinePublication.TrialIdVariable}')}}",
                "@{pipeline().RunId}"),
            StartUrl(functionAppHost));

    // ---- what the destination holds -----------------------------------------------------------------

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

            return DeployDataFactoryPipelines.Compare(StepId, PipelineName(context), published, null, context);
        });

    // ---- creating and proving -----------------------------------------------------------------------

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        string pipelineName = PipelineName(context);

        try
        {
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);

            string factoryId = DeployDataFactoryPipelines.FactoryId(context);
            await DeployDataFactoryPipelines.RequireFactoryAsync(http, credential, context, cancellationToken);

            string host = await DeployDataFactoryPipelines.ResolveFunctionAppHostAsync(http, context, log, cancellationToken);

            string clientId = (context.ApplicationClientId ?? await DeployAzureApplicationRegistration.ResolveApplicationIdAsync(credential, context.ApplicationRegistrationName, cancellationToken))
                ?? throw new InvalidOperationException(
                    $"No application registration named {context.ApplicationRegistrationName} was found, so the trial's functions have no token audience Easy Auth would accept. Deploy the Azure Application Registration step.");

            var settings = Settings(context, host, clientId);
            string content = DataFactoryPipelinePublication.BuildTrialContent(settings);

            log.Detail($"trial pipeline built: {LogDetail.Plural(content.Length, "char")}, running steps through {settings.RunStepUrl} as the factory's identity for {settings.AuthenticationResource}");

            string? existing = await DeployDataFactoryPipelines.ReadAsync(http, DeployDataFactoryPipelines.PipelineUri(factoryId, pipelineName), cancellationToken);
            bool definitionChanged = !DataFactoryPipelinePublication.Covers(existing, content);

            log.Detail(existing is null
                ? "the factory holds no pipeline by this name, so this creates it"
                : definitionChanged ? "the deployed definition differs from this one, so it is being rewritten" : "the deployed definition already holds everything this one says");

            var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(DeployAzureDataFactory.PipelineTemplate),
                DeployAzureDataFactory.PipelineParameters(context, pipelineName, JsonNode.Parse(content)!["properties"]!.DeepClone()));
            await ArmTemplateDeployment.DeployAsync(http, context, $"{context.DataFactoryName}-pipeline-trial", body, TimeSpan.FromMinutes(15), log, cancellationToken);

            await ProveAsync(http, factoryId, pipelineName, definitionChanged, log, cancellationToken);

            var verified = await DeployDataFactoryPipelines.VerifyAsync(http, StepId, factoryId, pipelineName, null, content, context, log, cancellationToken);

            log.Success($"Trial pipeline ready: {pipelineName}");

            return DeployStepResult.Ok(
                pipelineName,
                new Dictionary<string, string>
                {
                    ["Name"] = pipelineName,
                    ["Factory"] = context.DataFactoryName,
                    ["Activities"] = string.Join(", ", DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name)),
                    ["Starts through"] = settings.StartUrl,
                    ["Runs steps through"] = settings.RunStepUrl,
                    ["Trigger"] = "none: a trial is started from the Evaluations tab",
                    ["Verified"] = string.Join("; ", verified)
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Error($"The trial pipeline {pipelineName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex) when (!FailureChain.IsConnectionFailure(ex))
        {
            log.Error($"The trial pipeline {pipelineName} failed: {FailureChain.Describe(ex)}");
            return DeployStepResult.Failed(FailureChain.Describe(ex));
        }
    }

    // One pipeline run for a trial id nothing names: its one advance call answers done, so the factory's token, the route and the loop are proven and nothing is played.
    private static async Task ProveAsync(HttpClient http, string factoryId, string pipelineName, bool definitionChanged, IDeployStepLog log, CancellationToken cancellationToken)
    {
        if (!definitionChanged && await DeployDataFactoryPipelines.AnyRunSucceededAsync(http, factoryId, pipelineName, log, cancellationToken))
        {
            log.Detail("proven from history: the definition is unchanged and a previous run of it succeeded; not starting another run");
            return;
        }

        log.Detail($"proving the pipeline: running it once for {ProvingRunId}, which no Trials row names, so evaluate-start-trial and evaluate-run-step answer done and nothing is played");

        var (runId, status, message) = await DeployDataFactoryPipelines.RunAndWaitAsync(
            http, factoryId, pipelineName, new JsonObject { [TrialPipelineParameters.TrialId] = ProvingRunId }, cancellationToken);

        if (status is null)
        {
            log.Detail($"run {runId} was still going after {DeployDataFactoryPipelines.ProofWindow.TotalMinutes:0} minute(s), so it is unproven by this run; read it in the factory's monitor");
            return;
        }

        if (status == "Failed")
            throw new InvalidOperationException($"The trial pipeline ran and FAILED, so it is not proven. Run {runId}: {message}");

        log.Detail(status == "Succeeded"
            ? $"proven: run {runId} succeeded, so the factory reached evaluate-start-trial and evaluate-run-step with a token it accepted"
            : $"run {runId} ended {status}, so the pipeline is unproven by this run; continuing");
    }
}
