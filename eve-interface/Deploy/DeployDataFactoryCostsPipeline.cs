using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;


namespace maas.Deploy;

// The costs pipeline in Data Factory and its daily trigger: Azure's cost from Cost Management and Anthropic's from its cost report, each appended to its own table.
// The desktop only reads what this writes: eve-documentation/DECISIONS.md#decision-costs-are-captured-by-the-factory-and-only-read-by-the-desktop.
public sealed class DeployDataFactoryCostsPipeline : IDeployStep
{
    public const string StepId = "data-factory-costs-pipeline";

    public const string PipelineDescription =
        "Captures cost daily: Azure's from Cost Management for the MaaS resource group into AzureCosts, and Anthropic's from its cost report into AnthropicCosts, "
        + "each re-reading a trailing window of whole days. The two branches are independent, so one failing never stops the other, "
        + "and an admin key that cannot be read skips Anthropic's branch without failing the run.";

    // The version the query was verified against on the owner's
    // subscription.
    public const string CostManagementApiVersion = "2025-03-01";

    public const string KeyVaultApiVersion = "7.4";

    public const string ManagementResource = "https://management.azure.com/";

    public const string KeyVaultResource = "https://vault.azure.net";

    public const string AnthropicCostReportAddress = "https://api.anthropic.com/v1/organizations/cost_report";

    private readonly Func<string, TokenCredential> _credentialFactory;

    public DeployDataFactoryCostsPipeline(Func<string, TokenCredential> credentialFactory)
    {
        _credentialFactory = credentialFactory;
    }

    public string Id => StepId;

    public DeployTarget Target => DeployTarget.Permanent;

    public string? PriorStateRead => "the costs trigger's state and start time, the pipeline as the factory holds it, whether a past run of it succeeded, and whether the Anthropic admin key is in the vault";

    public string? DeployResultKey => "dataFactoryCostsPipelineName";

    public TimeSpan ProbeTimeout => TimeSpan.FromSeconds(60);

    public static string PipelineName(DeployContext context) => $"{context.PermanentPrefix}pipeline_costs";

    public static string TriggerName(DeployContext context) => $"{context.PermanentPrefix}trigger_costs";

    public string? ExpectedName(DeployContext context) => PipelineName(context);

    public static string CostQueryUrl(DeployContext context)
        => $"{DeployArm.BaseUri}/subscriptions/{context.SubscriptionId}/resourceGroups/{context.PermanentResourceGroupName}"
           + $"/providers/Microsoft.CostManagement/query?api-version={CostManagementApiVersion}";

    public static string AdminKeySecretUrl(DeployContext context)
        => $"{context.KeyVaultUri}secrets/{DeployAnthropicAdminKey.SecretNameFor(context.PermanentPrefix)}?api-version={KeyVaultApiVersion}";

    public static DataFactoryCostsSettings Settings(DeployContext context)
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
            CostQueryUrl(context),
            ManagementResource,
            DeployAnthropicAdminKey.SecretNameFor(context.PermanentPrefix),
            AdminKeySecretUrl(context),
            KeyVaultResource,
            CostCaptureCommands.AnthropicCostReportUrl(AnthropicCostReportAddress),
            CostCaptureCommands.AnthropicVersion,
            DeployDataFactoryPipelines.HttpRequestTimeout,
            CostCaptureCommands.AppendAzureCosts(EveTables.AzureCosts, DataFactoryPipelinePublication.QueryAzureCostsActivity),
            CostCaptureCommands.AppendAnthropicCosts(EveTables.AnthropicCosts, DataFactoryPipelinePublication.QueryAnthropicCostsActivity),
            CostCaptureCommands.DefaultWindowDays);

    // The recurrence the manifest declares, at the capture hour; an existing trigger keeps its start so a redeploy does not move it.
    public static Dictionary<string, JsonNode?> TriggerParameters(DataFactoryTrigger? existing, DateTimeOffset now) => new()
    {
        ["costsTriggerFrequency"] = DeployManifest.DeclaredValue(StepId, "trigger.frequency"),
        ["costsTriggerInterval"] = int.Parse(DeployManifest.DeclaredValue(StepId, "trigger.interval"), System.Globalization.CultureInfo.InvariantCulture),
        ["costsTriggerTimeZone"] = DeployManifest.DeclaredValue(StepId, "trigger.timeZone"),
        ["costsTriggerStartTime"] = DataFactoryTriggerRules.DailyStartTime(existing, now),
        ["costsTriggerEndTime"] = DataFactoryTriggerRules.EndTime(now)
    };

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

            var trigger = await DeployDataFactoryPipelines.ReadTriggerAsync(http, factoryId, TriggerName(context), cancellationToken);

            return DataFactoryTriggerRules.WithTriggerState(
                DeployDataFactoryPipelines.Compare(StepId, PipelineName(context), published, trigger, context),
                TriggerName(context),
                trigger);
        });

    // ---- creating, scheduling and proving -----------------------------------------------------------

    public async Task<DeployStepResult> RunAsync(DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        context.Validate();

        string pipelineName = PipelineName(context);
        string triggerName = TriggerName(context);

        try
        {
            var credential = _credentialFactory(context.TenantId);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromMinutes(2), cancellationToken);

            string factoryId = DeployDataFactoryPipelines.FactoryId(context);
            var (queryUri, databaseName) = await DeployDataFactoryPipelines.RequireFactoryAsync(http, credential, context, cancellationToken);

            string content = DataFactoryPipelinePublication.BuildCostsContent(Settings(context));
            log.Detail($"costs pipeline built: {LogDetail.Plural(content.Length, "char")}, Azure from {CostQueryUrl(context)} and Anthropic from {AnthropicCostReportAddress}, a {CostCaptureCommands.DefaultWindowDays}-day window by default");

            string? existing = await DeployDataFactoryPipelines.ReadAsync(http, DeployDataFactoryPipelines.PipelineUri(factoryId, pipelineName), cancellationToken);
            bool definitionChanged = !DataFactoryPipelinePublication.Covers(existing, content);

            var trigger = await WriteWithTriggerAsync(http, factoryId, triggerName, content, queryUri, databaseName, context, log, cancellationToken);

            bool? adminKeySet = await DeployAnthropicAdminKey.IsSetAsync(http, context, cancellationToken);
            await ProveAsync(http, factoryId, pipelineName, definitionChanged, adminKeySet == false, log, cancellationToken);

            var verified = await DeployDataFactoryPipelines.VerifyAsync(http, StepId, factoryId, pipelineName, triggerName, content, context, log, cancellationToken);

            log.Success($"Costs pipeline ready: {pipelineName}");

            return DeployStepResult.Ok(
                pipelineName,
                new Dictionary<string, string>
                {
                    ["Name"] = pipelineName,
                    ["Factory"] = context.DataFactoryName,
                    ["Activities"] = string.Join(", ", DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name)),
                    ["Trigger"] = $"{triggerName}: {trigger?.Describe() ?? "unread"}",
                    ["Anthropic branch"] = adminKeySet switch
                    {
                        true => "the admin key is in the vault",
                        false => "the Anthropic Admin Key row is unset, so this branch is skipped and the run succeeds on Azure's cost alone until it is set",
                        null => "whether the admin key is in the vault could not be read"
                    },
                    ["Verified"] = string.Join("; ", verified)
                });
        }
        catch (OperationCanceledException)
        {
            log.Error($"The costs pipeline {pipelineName} was cancelled.");
            return DeployStepResult.Failed("Cancelled");
        }
        catch (Exception ex)
        {
            log.Error($"The costs pipeline {pipelineName} failed: {ex.Message}");
            return DeployStepResult.Failed(ex.Message);
        }
    }

    // The factory will not update a started trigger, so a running one is stopped for the write; every one is started after it, because capturing cost daily is the owner's standing
    // decision.
    private static async Task<DataFactoryTrigger?> WriteWithTriggerAsync(
        HttpClient http,
        string factoryId,
        string triggerName,
        string content,
        string queryUri,
        string databaseName,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        var before = await DeployDataFactoryPipelines.ReadTriggerAsync(http, factoryId, triggerName, cancellationToken);

        log.Detail(before is null
            ? "there is no costs trigger yet, so one is created and STARTED: capturing cost daily is a standing decision"
            : $"the costs trigger reads {before.RuntimeState ?? "state unknown"} and is STARTED after the write: capturing cost daily is a standing decision");

        if (DataFactoryTriggerRules.StopBeforeWrite(before))
        {
            log.Step($"Stopping {triggerName} for the update");
            await DeployDataFactoryPipelines.SetTriggerAsync(http, factoryId, triggerName, start: false, log, cancellationToken);
        }

        var parameters = DeployAzureDataFactory.TemplateParameters(context, queryUri, databaseName);
        parameters["costsPipeline"] = JsonNode.Parse(content)!["properties"]!.DeepClone();

        foreach (var (name, value) in TriggerParameters(before, DateTimeOffset.UtcNow))
            parameters[name] = value;

        try
        {
            var body = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(DeployAzureDataFactory.TemplateResource), parameters);
            await ArmTemplateDeployment.DeployAsync(http, context, $"{context.DataFactoryName}-pipeline-costs", body, TimeSpan.FromMinutes(15), log, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && before?.IsStarted == true)
        {
            log.Error($"the template did not deploy ({ex.Message.Split('\n')[0].Trim()}); starting {triggerName} again on the definition it already had");
            await DeployDataFactoryPipelines.SetTriggerAsync(http, factoryId, triggerName, start: true, log, cancellationToken);
            throw;
        }

        log.Step($"Starting {triggerName}");
        return await DeployDataFactoryPipelines.SetTriggerAsync(http, factoryId, triggerName, start: true, log, cancellationToken);
    }

    // One real capture with the pipeline's defaults: one Cost Management query for the last week, one admin key read and one cost report request, appending what they return.
    // A failed run is judged by its activities, so the failure names the branch that stopped; while the admin key is unset only the Azure branch can be proven.
    private static async Task ProveAsync(
        HttpClient http,
        string factoryId,
        string pipelineName,
        bool definitionChanged,
        bool adminKeyUnset,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        if (!definitionChanged && await DeployDataFactoryPipelines.AnyRunSucceededAsync(http, factoryId, pipelineName, log, cancellationToken))
        {
            log.Detail("proven from history: the definition is unchanged and a previous run of it succeeded; not starting another run");
            return;
        }

        log.Detail($"proving the pipeline: running it once with its defaults, which asks Cost Management for the last {CostCaptureCommands.DefaultWindowDays} days once and appends them to {EveTables.AzureCosts}"
                   + (adminKeyUnset ? ", and expects the Anthropic branch to be skipped because the Anthropic Admin Key row is unset" : $", and asks Anthropic for the same window into {EveTables.AnthropicCosts}"));

        var (runId, status, message) = await DeployDataFactoryPipelines.RunAndWaitAsync(http, factoryId, pipelineName, new JsonObject(), cancellationToken);

        if (status is null)
        {
            log.Detail($"run {runId} was still going after {DeployDataFactoryPipelines.ProofWindow.TotalMinutes:0} minute(s), so it is unproven by this run; read it in the factory's monitor");
            return;
        }

        IReadOnlyList<DataFactoryActivityRun> activities = status == "Succeeded"
            ? Array.Empty<DataFactoryActivityRun>()
            : await DeployDataFactoryPipelines.ReadActivityRunsAsync(http, factoryId, runId, DateTimeOffset.UtcNow, cancellationToken);

        var verdict = CostCaptureProof.Judge(runId, status, message, activities, adminKeyUnset);

        if (verdict.Failure is { } failure)
            throw new InvalidOperationException(failure);

        foreach (string line in verdict.Lines)
            log.Detail(line);
    }
}

// What one proving run of the costs pipeline established, apart from the I/O so tests can drive it.
public sealed record CostCaptureVerdict(string? Failure, IReadOnlyList<string> Lines);

public static class CostCaptureProof
{
    public static CostCaptureVerdict Judge(string runId, string status, string message, IReadOnlyList<DataFactoryActivityRun> activities, bool adminKeyUnset)
    {
        if (status == "Succeeded" && adminKeyUnset)
            return new(null,
            [
                $"proven for Azure: run {runId} succeeded and appended Azure costs",
                "the Anthropic branch was skipped because the Anthropic Admin Key row is unset; set it to capture Anthropic's cost too"
            ]);

        if (status == "Succeeded")
            return new(null, [$"proven: run {runId} succeeded, so both branches captured their window"]);

        if (status == "Cancelled")
            return new(null, [$"run {runId} was cancelled, so the pipeline is unproven by this run; continuing"]);

        var failed = activities.Where(activity => activity.Status == "Failed").ToArray();
        string failures = failed.Length == 0
            ? message
            : string.Join(" | ", failed.Select(activity => $"{activity.Name}: {activity.Error ?? "no message"}"));

        if (!Succeeded(activities, DataFactoryPipelinePublication.AppendAzureCostsActivity))
            return new($"The costs pipeline ran and did not append Azure costs, so it is not proven. Run {runId}: {failures}", []);

        // The unset key's read is the one failure the definition absorbs, so a run that still reports Failed over it alone means the skip did not hold.
        if (adminKeyUnset && failed.Length > 0 && failed.All(activity => activity.Name == DataFactoryPipelinePublication.ReadAdminKeyActivity))
            return new($"The costs pipeline appended Azure costs and still reported Failed over the unset admin key alone; the Anthropic branch should have been skipped. Run {runId}: {failures}", []);

        return new($"The costs pipeline ran and FAILED, so it is not proven. Run {runId}: {failures}", []);
    }

    private static bool Succeeded(IReadOnlyList<DataFactoryActivityRun> activities, string name)
        => activities.Any(activity => activity.Name == name && activity.Status == "Succeeded");
}
