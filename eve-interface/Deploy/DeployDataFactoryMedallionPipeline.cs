using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Azure.Core;
using maas.Data;
using maas.Providers;

namespace maas.Deploy;

// The medallion pipeline and its quarter-hourly trigger: refine_chunks as the factory's identity rechunks each person's Bronze to Silver and distills their
// subjects with new Silver to Gold, so memory is refined without anyone asking. decision-the-medallion-runs-on-a-schedule-until-it-catches-up
public sealed class DeployDataFactoryMedallionPipeline : DeployDataFactoryFunctionCallPipeline
{
    public const string StepId = "data-factory-medallion-pipeline";

    public const string PipelineDescription =
        "Refines memory: calls refine_chunks in the function app as the factory's identity, which rechunks each person's Bronze to Silver in the order it was said, "
        + "then distills to Gold the subjects whose Silver is newer than their Gold, then the subjects with no Gold yet, busiest first, within a budget the call outlives.";

    public const string MedallionTriggerDescription = "Every quarter hour, so the Bronze backlog is worked down faster than new Bronze arrives. Created started; a person may stop it and a deploy starts it again.";

    public DeployDataFactoryMedallionPipeline(Func<string, TokenCredential> credentialFactory)
        : base(credentialFactory)
    {
    }

    public override string Id => StepId;

    protected override string Job => "medallion";

    protected override string Purpose => "rechunking and distilling memory every quarter hour";

    protected override string TriggerDescription => MedallionTriggerDescription;

    public override string? DeployResultKey => "dataFactoryMedallionPipelineName";

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_medallion";

    public static string RefineUrl(string functionAppHost)
        => FunctionAppRoutes.FunctionUri(functionAppHost, ChunkRefining.FunctionName);

    public static DataFactoryMedallionSettings Settings(DeployContext context, string functionAppHost, string clientId)
        => new(
            References(context),
            PipelineDescription,
            RefineUrl(functionAppHost),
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

    protected override (string Content, string Calls) Build(DeployContext context, string functionAppHost, string clientId)
    {
        var settings = Settings(context, functionAppHost, clientId);
        return (DataFactoryPipelinePublication.BuildMedallionContent(settings), settings.RefineUrl);
    }

    protected override Dictionary<string, JsonNode?> Recurrence(DataFactoryTrigger? existing, DateTimeOffset now) => TriggerParameters(existing, now);
}
