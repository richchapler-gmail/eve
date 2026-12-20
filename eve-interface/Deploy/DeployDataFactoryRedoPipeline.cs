using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Azure.Core;
using maas.Data;
using maas.Providers;

namespace maas.Deploy;

// The redo pipeline in Data Factory, run by the nightly pipeline: redo_outdated_turns called as the factory's identity, which summarizes again the
// newest turns an older rule summarized. eve-documentation/DECISIONS.md#decision-an-old-turn-is-redone-not-edited
public sealed class DeployDataFactoryRedoPipeline : DeployDataFactoryFunctionCallPipeline
{
    public const string StepId = "data-factory-redo-pipeline";

    public const string PipelineDescription =
        "Summarizes again the turns an older summary rule summarized: calls redo_outdated_turns in the function app as the factory's identity, "
        + "which takes the newest of them, at most a night's budget, and sends their new chunks, which recall reads in place of the old.";

    public DeployDataFactoryRedoPipeline(Func<string, TokenCredential> credentialFactory)
        : base(credentialFactory)
    {
    }

    public override string Id => StepId;

    protected override string Job => "redo";

    protected override string Purpose => "summarizing again the turns an older rule summarized";

    protected override bool RunByNightly => true;

    protected override bool Paused => RedoTurns.Paused;

    public override string? DeployResultKey => "dataFactoryRedoPipelineName";

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_redo";

    public static string RedoUrl(string functionAppHost)
        => FunctionAppRoutes.FunctionUri(functionAppHost, RedoTurns.FunctionName);

    public static DataFactoryRedoSettings Settings(DeployContext context, string functionAppHost, string clientId)
        => new(
            References(context),
            PipelineDescription,
            RedoUrl(functionAppHost),
            ApplicationApiExposure.IdentifierUri(clientId),
            DeployDataFactoryPipelines.HttpRequestTimeout,
            RedoTurns.MostPerRun);

    protected override (string Content, string Calls) Build(DeployContext context, string functionAppHost, string clientId)
    {
        var settings = Settings(context, functionAppHost, clientId);
        return (DataFactoryPipelinePublication.BuildRedoContent(settings), settings.RedoUrl);
    }
}
