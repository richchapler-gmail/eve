using System;
using Azure.Core;
using maas.Data;
using maas.Providers;

namespace maas.Deploy;

// The ask pipeline in Data Factory, started by each deploy once its rows are done: enrich_prompt called as the factory's identity, which may call
// prod where the deploy identity may not. decision-the-factory-asks-the-live-eve-after-each-deploy
public sealed class DeployDataFactoryAskPipeline : DeployDataFactoryFunctionCallPipeline
{
    public const string StepId = "data-factory-ask-pipeline";

    // Opens as a scheduled run's prompt does, so enrich_prompt packs it and keeps nothing of it but its Logs row.
    public const string Prompt = ScheduledRun.Prefix + ": Ask After Deploy) does eve answer";

    public const string PipelineDescription =
        "Asks eve one question after each deploy: calls enrich_prompt in the function app as the factory's identity, as a made-up person, so a deploy "
        + "that left eve running and unable to answer is seen at once rather than by the next person to ask.";

    public DeployDataFactoryAskPipeline(Func<string, TokenCredential> credentialFactory)
        : base(credentialFactory)
    {
    }

    public override string Id => StepId;

    protected override string Job => "ask";

    protected override string Purpose => "asking eve a question after each deploy";

    protected override string? StartedBy => "each deploy runs it once its rows are done";

    public override string? DeployResultKey => "dataFactoryAskPipelineName";

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_ask";

    public static DataFactoryAskSettings Settings(DeployContext context, string functionAppHost, string clientId)
        => new(
            References(context),
            PipelineDescription,
            FunctionAppRoutes.FunctionUri(functionAppHost, "enrich_prompt"),
            ApplicationApiExposure.IdentifierUri(clientId),
            DeployDataFactoryPipelines.HttpRequestTimeout,
            TestInstanceUse.UserId,
            Prompt);

    protected override (string Content, string Calls) Build(DeployContext context, string functionAppHost, string clientId)
    {
        var settings = Settings(context, functionAppHost, clientId);
        return (DataFactoryPipelinePublication.BuildAskContent(settings), settings.EnrichUrl);
    }
}
