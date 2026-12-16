using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Azure.Core;
using maas.Data;
using maas.Providers;

namespace maas.Deploy;

// The redo pipeline in Data Factory and its nightly trigger: redo_outdated_turns called as the factory's identity, which summarizes again the
// newest turns an older rule summarized. eve-documentation/DECISIONS.md#decision-an-old-turn-is-redone-not-edited
public sealed class DeployDataFactoryRedoPipeline : DeployDataFactoryFunctionCallPipeline
{
    public const string StepId = "data-factory-redo-pipeline";

    // 07:47 UTC, the small hours in the owner's day and before the nightly deploy at 09:17, so a deploy never lands mid-batch.
    public const int RedoHourUtc = 7;
    public const int RedoMinute = 47;

    public const string PipelineDescription =
        "Summarizes again the turns an older summary rule summarized: calls redo_outdated_turns in the function app as the factory's identity, "
        + "which takes the newest of them, at most a night's budget, and sends their new chunks, which recall reads in place of the old.";

    public const string RedoTriggerDescription = "Daily at 07:47 UTC, before the nightly deploy. Created started; a person may stop it and a deploy starts it again.";

    public DeployDataFactoryRedoPipeline(Func<string, TokenCredential> credentialFactory)
        : base(credentialFactory)
    {
    }

    public override string Id => StepId;

    protected override string Job => "redo";

    protected override string Purpose => "summarizing again, nightly, the turns an older rule summarized";

    protected override string TriggerDescription => RedoTriggerDescription;

    public override string? DeployResultKey => "dataFactoryRedoPipelineName";

    public static string RedoUrl(string functionAppHost)
        => FunctionAppRoutes.InvokeUri(functionAppHost, FunctionAppRoutes.FunctionsItem, RedoTurns.FunctionName);

    public static DataFactoryRedoSettings Settings(DeployContext context, string functionAppHost, string clientId)
        => new(
            References(context),
            PipelineDescription,
            RedoUrl(functionAppHost),
            ApplicationApiExposure.IdentifierUri(clientId),
            DeployDataFactoryPipelines.HttpRequestTimeout,
            RedoTurns.MostPerRun);

    // The recurrence the manifest declares, at the redo hour; an existing trigger keeps its start so a redeploy does not move it.
    public static Dictionary<string, JsonNode?> TriggerParameters(DataFactoryTrigger? existing, DateTimeOffset now) => new()
    {
        ["frequency"] = DeployManifest.DeclaredValue(StepId, "trigger.frequency"),
        ["interval"] = int.Parse(DeployManifest.DeclaredValue(StepId, "trigger.interval"), System.Globalization.CultureInfo.InvariantCulture),
        ["timeZone"] = DeployManifest.DeclaredValue(StepId, "trigger.timeZone"),
        ["startTime"] = DataFactoryTriggerRules.DailyStartTime(existing, now, RedoHourUtc, RedoMinute),
        ["endTime"] = DataFactoryTriggerRules.EndTime(now)
    };

    protected override (string Content, string Calls) Build(DeployContext context, string functionAppHost, string clientId)
    {
        var settings = Settings(context, functionAppHost, clientId);
        return (DataFactoryPipelinePublication.BuildRedoContent(settings), settings.RedoUrl);
    }

    protected override Dictionary<string, JsonNode?> Recurrence(DataFactoryTrigger? existing, DateTimeOffset now) => TriggerParameters(existing, now);
}
