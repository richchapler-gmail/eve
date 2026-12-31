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

// The wake pipeline in Data Factory and its trigger every five minutes: run_waiting_jobs called as the factory's identity, which starts Data Explorer
// when it has stopped itself, then runs what waits; on the quarter hour it starts the errors pipeline and, unless paused, the medallion pipeline, which have no clock of their own.
// decision-data-factory-keeps-data-explorer-awake, decision-one-clock-for-each-interval-and-every-job-looks-first
public sealed class DeployDataFactoryWakePipeline : DeployDataFactoryFunctionCallPipeline
{
    public const string StepId = "data-factory-wake-pipeline";

    public const string PipelineDescription =
        "Keeps Data Explorer awake and runs what waits: calls run_waiting_jobs in the function app as the factory's identity, which starts the cluster when it is stopped, "
        + "then names whoever holds work up and does a slice of any reading a manager was asked for on the queue, with no model when nothing waits. "
        + "On the quarter hour it also starts the errors pipeline and, unless the owner paused it, the medallion pipeline, waiting for neither. "
        + "When the owner has just pressed Approve on a change, it starts GitHub's put approved live workflow, which reads the press for itself. "
        + "A Dev cluster stops itself when idle and Azure withdraws its host name, so every tool fails until something starts it.";

    public const string WakeTriggerDescription = "Every five minutes, so what waits on the queue is taken up, and a cluster that stopped itself is starting again, within five minutes. Created started; a person may stop it and a deploy starts it again.";

    public DeployDataFactoryWakePipeline(Func<string, TokenCredential> credentialFactory)
        : base(credentialFactory)
    {
    }

    public override string Id => StepId;

    protected override string Job => "wake";

    protected override string Purpose => "keeping Data Explorer awake and running what waits every five minutes";

    protected override string TriggerDescription => WakeTriggerDescription;

    public override string? DeployResultKey => "dataFactoryWakePipelineName";

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_wake";

    public static string TriggerName(DeployContext context) => $"{context.PermanentPrefix}trigger_wake";

    public const string RunWaitingJobsName = "run_waiting_jobs";

    public static string RunUrl(string functionAppHost) => FunctionAppRoutes.FunctionUri(functionAppHost, RunWaitingJobsName);

    // The workflow that reads the owner's presses and puts what he approved in line. decision-a-press-puts-its-pull-request-in-line
    public const string PutApprovedLiveWorkflow = "put-approved-live.yml";

    public static DataFactoryWakeSettings Settings(DeployContext context, string functionAppHost, string clientId)
        => Settings(context, functionAppHost, clientId, Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") ?? string.Empty);

    public static DataFactoryWakeSettings Settings(DeployContext context, string functionAppHost, string clientId, string repository)
        => new(
            References(context),
            PipelineDescription,
            RunUrl(functionAppHost),
            ApplicationApiExposure.IdentifierUri(clientId),
            DeployDataFactoryPipelines.HttpRequestTimeout,
            DeployDataFactoryErrorsPipeline.PipelineName(context),
            DeployDataFactoryMedallionPipeline.PipelineName(context),
            NightlyRuns.MedallionPaused is not null,
            // Named by GitHub's deploy and never in a tracked file; without it the clock still wakes, and a reading says it was given none.
            repository,
            repository.Length > 0 && !context.SharesParents,
            DeployDataFactoryDeployPipeline.DispatchUrl(repository, PutApprovedLiveWorkflow),
            DeployDataFactoryDeployPipeline.TokenSecretUrl(context),
            DeployDataFactoryCostsPipeline.KeyVaultResource,
            DeployDataFactoryDeployPipeline.Branch);

    // The recurrence the manifest declares; an existing trigger keeps its start so a redeploy does not move it.
    public static Dictionary<string, JsonNode?> TriggerParameters(DataFactoryTrigger? existing, DateTimeOffset now) => new()
    {
        ["frequency"] = DeployManifest.DeclaredValue(StepId, "trigger.frequency"),
        ["interval"] = int.Parse(DeployManifest.DeclaredValue(StepId, "trigger.interval"), System.Globalization.CultureInfo.InvariantCulture),
        ["timeZone"] = DeployManifest.DeclaredValue(StepId, "trigger.timeZone"),
        ["startTime"] = DataFactoryTriggerRules.HourlyStartTime(existing, now),
        ["endTime"] = DataFactoryTriggerRules.EndTime(now)
    };

    protected override (string Content, string Calls) Build(DeployContext context, string functionAppHost, string clientId)
    {
        var settings = Settings(context, functionAppHost, clientId);
        return (DataFactoryPipelinePublication.BuildWakeContent(settings), settings.RunUrl);
    }

    protected override Dictionary<string, JsonNode?> Recurrence(DataFactoryTrigger? existing, DateTimeOffset now) => TriggerParameters(existing, now);
}
