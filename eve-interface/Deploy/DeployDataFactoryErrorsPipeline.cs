using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Azure.Core;
using maas.Data;
using maas.Providers;

namespace maas.Deploy;

// The errors pipeline and its trigger every fifteen minutes: triage_errors as the factory's identity puts each cause of Logs' errors on the queue,
// a function app that does not answer is restarted, and a scheduled run that failed is rerun once; main's failed GitHub runs are rerun by GitHub itself.
public sealed class DeployDataFactoryErrorsPipeline : DeployDataFactoryFunctionCallPipeline
{
    public const string StepId = "data-factory-errors-pipeline";

    public const string PipelineDescription =
        "Puts every error on the queue: calls triage_errors in the function app as the factory's identity, which reads Logs' ERROR rows of the last two hours, "
        + "groups them by cause and writes each cause on one queue item at the top of Priority, counting repeats on it and reopening it when a done one comes back. "
        + "When the function app does not answer, restarts it as the factory's identity and calls again, so the restart is on the queue too. "
        + "Beside that, reruns once, from its start, each scheduled run of the factory that failed in the last quarter hour, and puts a rerun that failed too on the queue.";

    public const string ErrorsTriggerDescription = "Every fifteen minutes, so an error is on the queue within a quarter hour. Created started; a person may stop it and a deploy starts it again.";

    public DeployDataFactoryErrorsPipeline(Func<string, TokenCredential> credentialFactory)
        : base(credentialFactory)
    {
    }

    public override string Id => StepId;

    protected override string Job => "errors";

    protected override string Purpose => "putting every error on the queue every fifteen minutes";

    protected override string TriggerDescription => ErrorsTriggerDescription;

    public override string? DeployResultKey => "dataFactoryErrorsPipelineName";

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_errors";

    public static string TriageUrl(string functionAppHost)
        => FunctionAppRoutes.FunctionUri(functionAppHost, ErrorTriage.FunctionName);

    public static DataFactoryErrorsSettings Settings(DeployContext context, string functionAppHost, string clientId)
        => new(
            References(context),
            PipelineDescription,
            TriageUrl(functionAppHost),
            ApplicationApiExposure.IdentifierUri(clientId),
            DeployDataFactoryPipelines.HttpRequestTimeout,
            DeployManifest.ArmIdFor(FunctionAppResourceId, context),
            DeployDataFactoryCostsPipeline.ManagementResource,
            DeployManifest.ArmIdFor(DeployAzureDataFactory.StepId, context));

    // The function app the pipeline restarts when triage_errors does not answer, as the manifest declares it.
    public const string FunctionAppResourceId = "azure-call-handler";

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
        return (DataFactoryPipelinePublication.BuildErrorsContent(settings), settings.TriageUrl);
    }

    protected override Dictionary<string, JsonNode?> Recurrence(DataFactoryTrigger? existing, DateTimeOffset now) => TriggerParameters(existing, now);
}
