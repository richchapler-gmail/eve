using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Azure.Core;
using maas.Data;
using maas.Providers;

namespace maas.Deploy;

// The watch pipeline, the one five-minute clock eve's watchers share: find_bottlenecks as the factory's identity names whoever holds work up on the queue.
// decision-a-holdup-is-named-by-who-holds-it
public sealed class DeployDataFactoryWatchPipeline : DeployDataFactoryFunctionCallPipeline
{
    public const string StepId = "data-factory-watch-pipeline";

    public const string PipelineDescription =
        "Watches for what is held up: calls find_bottlenecks in the function app as the factory's identity, which reads the queue and the open pull requests, with no model, "
        + "and puts each one who holds work up on one queue item with what waits on them, eve and the owner included, closing it once nothing waits. "
        + "Beside it calls read_waiting_change, which gives one finished change to the manager it waits on, one model call with that manager's rulebook, and writes what it found on the queue item.";

    public const string WatchTriggerDescription = "Every five minutes, so nothing waits long on somebody who has not looked. Created started; a person may stop it and a deploy starts it again.";

    public DeployDataFactoryWatchPipeline(Func<string, TokenCredential> credentialFactory)
        : base(credentialFactory)
    {
    }

    public override string Id => StepId;

    protected override string Job => "watch";

    protected override string Purpose => "naming whoever holds work up every five minutes";

    protected override string TriggerDescription => WatchTriggerDescription;

    public override string? DeployResultKey => "dataFactoryWatchPipelineName";

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_watch";

    public static string FindUrl(string functionAppHost)
        => FunctionAppRoutes.FunctionUri(functionAppHost, Bottlenecks.FunctionName);

    public static DataFactoryWatchSettings Settings(DeployContext context, string functionAppHost, string clientId)
        => new(
            References(context),
            PipelineDescription,
            FindUrl(functionAppHost),
            FunctionAppRoutes.FunctionUri(functionAppHost, WaitingReadings.FunctionName),
            ApplicationApiExposure.IdentifierUri(clientId),
            DeployDataFactoryPipelines.HttpRequestTimeout,
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY") ?? string.Empty);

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
        return (DataFactoryPipelinePublication.BuildWatchContent(settings), $"{settings.FindUrl} and {settings.ReadUrl}");
    }

    protected override Dictionary<string, JsonNode?> Recurrence(DataFactoryTrigger? existing, DateTimeOffset now) => TriggerParameters(existing, now);
}
