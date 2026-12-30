using System;
using Azure.Core;
using maas.Data;

namespace maas.Deploy;

// The medallion pipeline, started by the five-minute clock each quarter hour unless paused: refine_chunks, an MCP tool, makes each person's new talk into Silver and, unless Gold is paused, distills their
// subjects with new Silver to Gold, so memory is refined without anyone asking. decision-the-medallion-runs-on-a-schedule-until-it-catches-up
public sealed class DeployDataFactoryMedallionPipeline : DeployDataFactoryFunctionCallPipeline
{
    public const string StepId = "data-factory-medallion-pipeline";

    public const string PipelineDescription =
        "Refines memory: calls refine_chunks as an MCP tool, through the gateway as the factory's identity, which makes Silver of what each person has said since its last run, "
        + "then, unless Gold is paused, distills to Gold the subjects whose Silver is newer than their Gold, then the subjects with no Gold yet, busiest first, within a budget the call outlives.";

    public DeployDataFactoryMedallionPipeline(Func<string, TokenCredential> credentialFactory)
        : base(credentialFactory)
    {
    }

    public override string Id => StepId;

    protected override string Job => "medallion";

    protected override string Purpose => "making Silver and Gold";

    protected override bool RunByClock => true;

    // The hourly fold of December 9, which the owner agreed to delete; it goes with its code once a deploy has run it clean.
    protected override string? ReplacedJob => "fold";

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
