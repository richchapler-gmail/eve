using System;
using Azure.Core;
using maas.Data;

namespace maas.Deploy;

// The medallion pipeline, started by the five-minute clock each quarter hour unless paused: refine_chunks, an MCP tool, rechunks each person's Bronze to Silver and distills their
// subjects with new Silver to Gold, so memory is refined without anyone asking. decision-the-medallion-runs-on-a-schedule-until-it-catches-up
public sealed class DeployDataFactoryMedallionPipeline : DeployDataFactoryFunctionCallPipeline
{
    public const string StepId = "data-factory-medallion-pipeline";

    public const string PipelineDescription =
        "Refines memory: calls refine_chunks as an MCP tool, through the gateway as the factory's identity, which rechunks each person's Bronze to Silver in the order it was said, "
        + "then distills to Gold the subjects whose Silver is newer than their Gold, then the subjects with no Gold yet, busiest first, within a budget the call outlives.";

    public DeployDataFactoryMedallionPipeline(Func<string, TokenCredential> credentialFactory)
        : base(credentialFactory)
    {
    }

    public override string Id => StepId;

    protected override string Job => "medallion";

    protected override string Purpose => "rechunking and distilling memory";

    protected override bool RunByClock => true;

    protected override bool Paused => NightlyRuns.MedallionPaused is not null;

    public override string? DeployResultKey => "dataFactoryMedallionPipelineName";

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_medallion";

    public static DataFactoryMedallionSettings Settings(DeployContext context, string functionAppHost, string clientId)
        => new(
            References(context),
            PipelineDescription,
            JobServer.Endpoint(context),
            ChunkRefining.FunctionName,
            ApplicationApiExposure.IdentifierUri(clientId),
            DeployDataFactoryPipelines.HttpRequestTimeout);

    protected override (string Content, string Calls) Build(DeployContext context, string functionAppHost, string clientId)
    {
        var settings = Settings(context, functionAppHost, clientId);
        return (DataFactoryPipelinePublication.BuildMedallionContent(settings), settings.McpUrl);
    }
}
