using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;


namespace maas.Deploy;

// The factory calls the pipeline rows share: read a pipeline or a trigger back, stop and start a trigger, and run a pipeline once.
// Each row still owns its definition, its trigger rule and its verification; only the wire calls live here.
internal static class DeployDataFactoryPipelines
{
    public const string ApiVersion = "2018-06-01";

    // A run still going after this fails nothing: most have got past the first call being proven, and the costs run may be waiting out a refused one.
    public static readonly TimeSpan ProofWindow = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan ProofPollInterval = TimeSpan.FromSeconds(10);

    public static readonly TimeSpan TriggerSettleWindow = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan TriggerPollInterval = TimeSpan.FromSeconds(5);

    // Runs are kept 45 days; a month back is enough to find the newest run of this definition.
    private static readonly TimeSpan RunHistoryWindow = TimeSpan.FromDays(30);

    // The literals every activity carries: a ceiling on a hang, not an expected duration; the Web call's response limit is ten minutes at most.
    public const string ActivityTimeout = "0.00:10:00";
    public const string HttpRequestTimeout = "00:05:00";
    public const string QueryTimeout = "00:10:00";
    public const string CommandTimeout = "00:10:00";

    public static string FactoryId(DeployContext context) => DeployManifest.ArmIdFor(DeployAzureDataFactory.StepId, context);

    // The factory a pipeline row deploys into, and the cluster its linked service is written with; either missing stops the row with the step to run.
    public static async Task<(string QueryUri, string DatabaseName)> RequireFactoryAsync(
        HttpClient http,
        global::Azure.Core.TokenCredential credential,
        DeployContext context,
        CancellationToken cancellationToken)
    {
        _ = await ReadAsync(http, $"{DeployArm.BaseUri}{FactoryId(context)}?api-version={ApiVersion}", cancellationToken)
            ?? throw new InvalidOperationException($"The Data Factory {context.DataFactoryName} does not exist. Run the Azure Data Factory step first.");

        return await DataExplorerDatabase.LocateAsync(credential, context, cancellationToken)
            ?? throw new InvalidOperationException(
                $"The Azure Data Explorer cluster {DeployAzureDataExplorer.ClusterName(context)} does not exist, so the pipelines have no database to read. Run the Azure Data Explorer step first.");
    }

    // The host the site reports, because a Flex Consumption app's default host is not always its name plus azurewebsites.net.
    public static async Task<string> ResolveFunctionAppHostAsync(
        HttpClient http,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        string uri = $"{DeployArm.BaseUri}/subscriptions/{context.SubscriptionId}/resourceGroups/{context.PermanentResourceGroupName}"
                     + $"/providers/Microsoft.Web/sites/{context.CallHandlerName}?api-version={FunctionAppAuthentication.ApiVersion}";

        string site = await ReadAsync(http, uri, cancellationToken)
            ?? throw new InvalidOperationException(
                $"The function app {context.CallHandlerName} does not exist, so its functions have no address. Run the Call Handler step first.");

        using var document = JsonDocument.Parse(site);
        string? host = PermanentResourceCheck.ReadPath(document.RootElement, "properties.defaultHostName");

        if (!string.IsNullOrWhiteSpace(host))
            return host;

        string composed = maas.Providers.FunctionAppRoutes.HostFor(context.CallHandlerName);
        log.Detail($"{context.CallHandlerName} reported no default host name, so its functions are addressed at the composed {composed}");
        return composed;
    }

    // The probe's verdict on a pipeline and, for the parent, its trigger, against the row's manifest entry.
    public static DeployStepPresence Compare(string stepId, string pipelineName, string published, DataFactoryTrigger? trigger, DeployContext context)
    {
        var observed = DataFactoryPipelinePublication.Observe(published, trigger);
        var settings = DeployManifest.SettingsFor(stepId, context);

        string[] unobservable = settings
            .Select(setting => setting.Path)
            .Where(path => !observed.ContainsKey(path))
            .ToArray();

        if (unobservable.Length > 0)
            return DeployStepPresence.Unknown(
                $"the manifest declares {string.Join(", ", unobservable)} for {stepId}, which this step has no way to read back.");

        var verdict = PermanentResourceCheck.Evaluate(observed, settings);

        string[] evidence = new[]
            {
                $"GET pipelines/{pipelineName} -> {DataFactoryPipelinePublication.ActivitiesIn(published).Count} {(DataFactoryPipelinePublication.ActivitiesIn(published).Count == 1 ? "activity" : "activities")}",
                trigger is null ? "no trigger read for this pipeline" : $"GET triggers -> {trigger.Describe()}",
                $"loaded {LogDetail.Plural(settings.Count, "manifest setting")} for {stepId}"
            }
            .Concat(PermanentResourceCheck.Explain(observed, settings))
            .ToArray();

        return (verdict.Outcome == PermanentResourceOutcome.PresentAndCorrect
            ? DeployStepPresence.Exists(pipelineName)
            : DeployStepPresence.Differs($"{pipelineName} - {verdict.Describe()}")).Showing(evidence);
    }

    // Read back after the write and compared with the manifest; a definition the factory holds differently from the one sent is logged, because it reruns the proof every deploy.
    public static async Task<IReadOnlyList<string>> VerifyAsync(
        HttpClient http,
        string stepId,
        string factoryId,
        string pipelineName,
        string? triggerName,
        string built,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        string? published = await ReadAsync(http, PipelineUri(factoryId, pipelineName), cancellationToken);
        var trigger = triggerName is null ? null : await ReadTriggerAsync(http, factoryId, triggerName, cancellationToken);

        var observed = DataFactoryPipelinePublication.Observe(published, trigger);
        var settings = DeployManifest.SettingsFor(stepId, context);
        var verdict = PermanentResourceCheck.Evaluate(observed, settings);
        var explained = PermanentResourceCheck.Explain(observed, settings);

        if (verdict.Outcome != PermanentResourceOutcome.PresentAndCorrect)
            throw new InvalidOperationException(
                $"The pipeline was written but the factory does not verify: {verdict.Describe()}. " + string.Join("; ", explained));

        if (!DataFactoryPipelinePublication.Covers(published, built))
            log.Detail("the factory holds this definition in a shape that does not contain everything sent, so the next deploy will prove it again");

        foreach (string line in explained)
            log.Detail(line);

        return explained;
    }

    // A pipeline and its schedule written by the factory's template. The factory will not update a started trigger, so a running one is stopped
    // for the write; it is started after it unless the step has paused its schedule, and a failed write starts the old one again.
    public static async Task<DataFactoryTrigger?> WriteWithTriggerAsync(
        HttpClient http,
        string factoryId,
        string pipelineName,
        string triggerName,
        string triggerDescription,
        string content,
        Func<DataFactoryTrigger?, Dictionary<string, JsonNode?>> triggerParameters,
        string deploymentName,
        string standingDecision,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken,
        bool startTrigger = true)
    {
        var before = await ReadTriggerAsync(http, factoryId, triggerName, cancellationToken);
        bool paused = !startTrigger;
        startTrigger = startTrigger && context.RunsSchedules;

        log.Detail(!startTrigger
            ? $"{triggerName} is left STOPPED: {(paused ? $"{standingDecision} is paused" : "a test instance runs no schedule")}"
            : before is null
            ? $"there is no {triggerName} yet, so one is created and STARTED: {standingDecision} is a standing decision"
            : $"{triggerName} reads {before.RuntimeState ?? "state unknown"} and is STARTED after the write: {standingDecision} is a standing decision");

        var pipeline = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(DeployAzureDataFactory.PipelineTemplate),
            DeployAzureDataFactory.PipelineParameters(context, pipelineName, JsonNode.Parse(content)!["properties"]!.DeepClone()));
        var recurrence = triggerParameters(before);

        // A trigger stopped across its own minute misses that run; one that already holds this schedule is left running and only the pipeline is written.
        // incident-a-deploy-that-stops-a-trigger-across-its-minute-loses-that-run
        if (startTrigger && DataFactoryTriggerRules.HoldsSchedule(before, recurrence, pipelineName, triggerDescription, DateTimeOffset.UtcNow))
        {
            log.Detail($"{triggerName} already holds this schedule, so it keeps running and only {pipelineName} is written");
            await ArmTemplateDeployment.DeployAsync(http, context, deploymentName, pipeline, TimeSpan.FromMinutes(15), log, cancellationToken);
            return before;
        }

        DateTimeOffset? stoppedAt = null;
        if (DataFactoryTriggerRules.StopBeforeWrite(before))
        {
            log.Step($"Stopping {triggerName} for the update");
            stoppedAt = DateTimeOffset.UtcNow;
            await SetTriggerAsync(http, factoryId, triggerName, start: false, log, cancellationToken);
        }

        try
        {
            await ArmTemplateDeployment.DeployAsync(http, context, deploymentName, pipeline, TimeSpan.FromMinutes(15), log, cancellationToken);

            var trigger = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(DeployAzureDataFactory.TriggerTemplate),
                DeployAzureDataFactory.TriggerParameters(context, triggerName, pipelineName, triggerDescription, recurrence));
            await ArmTemplateDeployment.DeployAsync(http, context, $"{deploymentName}-trigger", trigger, TimeSpan.FromMinutes(15), log, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && before?.IsStarted == true)
        {
            log.Error($"the template did not deploy ({ex.Message.Split('\n')[0].Trim()}); starting {triggerName} again on the definition it already had");
            await SetTriggerAsync(http, factoryId, triggerName, start: true, log, cancellationToken);
            throw;
        }

        if (!startTrigger)
            return await ReadTriggerAsync(http, factoryId, triggerName, cancellationToken);
        log.Step($"Starting {triggerName}");
        var started = await SetTriggerAsync(http, factoryId, triggerName, start: true, log, cancellationToken);

        if (stoppedAt is { } stopped)
            foreach (var missed in DataFactoryTriggerRules.MissedRuns(before, stopped, DateTimeOffset.UtcNow))
                log.Error($"{triggerName} was stopped for the update across its {missed.UtcDateTime:yyyy-MM-dd H:mm} UTC run, so {pipelineName} did not run then; run it once by hand to catch up");

        return started;
    }

    public static string PipelineUri(string factoryId, string pipelineName)
        => $"{DeployArm.BaseUri}{factoryId}/pipelines/{pipelineName}?api-version={ApiVersion}";

    public static string TriggerUri(string factoryId, string triggerName)
        => $"{DeployArm.BaseUri}{factoryId}/triggers/{triggerName}?api-version={ApiVersion}";

    // The body, or null when the factory says there is no such item; any other refusal throws, because a refused read is not an absent item.
    public static async Task<string?> ReadAsync(HttpClient http, string uri, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(uri, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GET {uri} was refused: {(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}");

        return body;
    }

    public static async Task<DataFactoryTrigger?> ReadTriggerAsync(HttpClient http, string factoryId, string triggerName, CancellationToken cancellationToken)
        => DataFactoryTrigger.Parse(await ReadAsync(http, TriggerUri(factoryId, triggerName), cancellationToken));

    // A job the nightly pipeline runs: its pipeline written alone, and the schedule it once had of its own stopped and deleted, so the job runs
    // once a night from one trigger and never twice. decision-one-nightly-trigger-runs-every-nightly-job
    public static async Task WriteNightlyJobAsync(
        HttpClient http,
        string factoryId,
        string pipelineName,
        string retiredTriggerName,
        string content,
        string deploymentName,
        DeployContext context,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        await WritePipelineAsync(http, pipelineName, content, deploymentName, context, log, cancellationToken);
        await RetireTriggerAsync(http, factoryId, retiredTriggerName, log, cancellationToken);
    }

    // A pipeline alone, for a job something other than a trigger starts.
    public static async Task WritePipelineAsync(
        HttpClient http, string pipelineName, string content, string deploymentName, DeployContext context, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var pipeline = ArmTemplateDeployment.Body(ArmTemplateDeployment.ReadEmbedded(DeployAzureDataFactory.PipelineTemplate),
            DeployAzureDataFactory.PipelineParameters(context, pipelineName, JsonNode.Parse(content)!["properties"]!.DeepClone()));
        await ArmTemplateDeployment.DeployAsync(http, context, deploymentName, pipeline, TimeSpan.FromMinutes(15), log, cancellationToken);
    }

    // A trigger another pipeline's schedule replaced: stopped if it runs, since the factory deletes only a stopped trigger, then deleted; none is nothing to do.
    public static async Task RetireTriggerAsync(HttpClient http, string factoryId, string triggerName, IDeployStepLog log, CancellationToken cancellationToken)
    {
        var trigger = await ReadTriggerAsync(http, factoryId, triggerName, cancellationToken);
        if (trigger is null)
        {
            log.Detail($"{triggerName} is gone, so the pipeline that starts this job is its only schedule");
            return;
        }

        await DeleteTriggerAsync(http, factoryId, trigger, triggerName, log, cancellationToken);
        log.Detail($"{triggerName} deleted: another pipeline's schedule starts this job now");
    }

    private static async Task DeleteTriggerAsync(HttpClient http, string factoryId, DataFactoryTrigger trigger, string triggerName, IDeployStepLog log, CancellationToken cancellationToken)
    {
        if (trigger.IsStarted)
            await SetTriggerAsync(http, factoryId, triggerName, start: false, log, cancellationToken);
        await DeleteAsync(http, TriggerUri(factoryId, triggerName), $"trigger {triggerName}", cancellationToken);
    }

    private static async Task DeleteAsync(HttpClient http, string uri, string what, CancellationToken cancellationToken)
    {
        using var response = await http.DeleteAsync(uri, cancellationToken);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
            throw new InvalidOperationException(
                $"The {what} could not be deleted: {(int)response.StatusCode} {response.ReasonPhrase}: "
                + DeployArm.Trim(await response.Content.ReadAsStringAsync(cancellationToken)));
    }

    // What the factory still holds of a job another one took over from, its trigger first, since the factory keeps a pipeline a trigger names.
    public static async Task<IReadOnlyList<string>> ReadReplacedJobAsync(HttpClient http, string factoryId, string pipelineName, string triggerName, CancellationToken cancellationToken)
    {
        var left = new List<string>();
        if (await ReadTriggerAsync(http, factoryId, triggerName, cancellationToken) is not null)
            left.Add(triggerName);
        if (await ReadAsync(http, PipelineUri(factoryId, pipelineName), cancellationToken) is not null)
            left.Add(pipelineName);
        return left;
    }

    // A job another one took over from, whole: its trigger, then its pipeline; what is already gone is nothing to do.
    public static async Task RetireReplacedJobAsync(HttpClient http, string factoryId, string pipelineName, string triggerName, IDeployStepLog log, CancellationToken cancellationToken)
    {
        if (await ReadTriggerAsync(http, factoryId, triggerName, cancellationToken) is { } trigger)
        {
            await DeleteTriggerAsync(http, factoryId, trigger, triggerName, log, cancellationToken);
            log.Detail($"{triggerName} deleted: its job is done by another");
        }
        if (await ReadAsync(http, PipelineUri(factoryId, pipelineName), cancellationToken) is not null)
        {
            await DeleteAsync(http, PipelineUri(factoryId, pipelineName), $"pipeline {pipelineName}", cancellationToken);
            log.Detail($"{pipelineName} deleted: its job is done by another");
        }
    }

    // A job's probe: anything left of the one it replaced is a difference Deploy removes.
    public static DeployStepPresence WithoutReplacedJob(DeployStepPresence comparison, IReadOnlyList<string> left)
        => left.Count == 0 || comparison.State != DeployStepPresenceState.Exists
            ? comparison
            : DeployStepPresence.Differs($"{comparison.Detail} - {string.Join(" and ", left)} still there, and Deploy deletes what this job replaced") with { Evidence = comparison.Evidence };

    // A job's probe: its old trigger still there is a difference Deploy removes, since it would run the job a second time each night.
    public static DeployStepPresence WithoutRetiredTrigger(DeployStepPresence comparison, string triggerName, DataFactoryTrigger? trigger)
        => trigger is null || comparison.State != DeployStepPresenceState.Exists
            ? comparison
            : DeployStepPresence.Differs($"{comparison.Detail} - {triggerName} is still there, and Deploy retires it to the nightly pipeline") with { Evidence = comparison.Evidence };

    // Start and stop are actions, not properties: runtimeState is read-only on the trigger, so the state is asked for and then read back until it holds.
    public static async Task<DataFactoryTrigger?> SetTriggerAsync(
        HttpClient http,
        string factoryId,
        string triggerName,
        bool start,
        IDeployStepLog log,
        CancellationToken cancellationToken,
        TimeSpan? pollInterval = null,
        TimeSpan? window = null)
    {
        string action = start ? "start" : "stop";
        string wanted = start ? DataFactoryTrigger.Started : DataFactoryTrigger.Stopped;
        string uri = $"{DeployArm.BaseUri}{factoryId}/triggers/{triggerName}/{action}?api-version={ApiVersion}";

        using (var response = await http.PostAsync(uri, new StringContent(string.Empty, Encoding.UTF8, "application/json"), cancellationToken))
        {
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    $"The trigger {triggerName} could not be {(start ? "started" : "stopped")}: {(int)response.StatusCode} {response.ReasonPhrase}: "
                    + DeployArm.Trim(await response.Content.ReadAsStringAsync(cancellationToken)));
        }

        var deadline = DateTimeOffset.UtcNow + (window ?? TriggerSettleWindow);
        DataFactoryTrigger? reading;

        while (true)
        {
            reading = await ReadTriggerAsync(http, factoryId, triggerName, cancellationToken);

            if (string.Equals(reading?.RuntimeState, wanted, StringComparison.OrdinalIgnoreCase))
            {
                log.Detail($"trigger {triggerName} is {wanted}");
                return reading;
            }

            if (DateTimeOffset.UtcNow >= deadline)
                break;

            await Task.Delay(pollInterval ?? TriggerPollInterval, cancellationToken);
        }

        throw new InvalidOperationException(
            $"The trigger {triggerName} was asked to {action} and still reads {reading?.RuntimeState ?? "nothing"}.");
    }

    // The run dimension each run carries back, the mark of the definition it ran.
    public const string DefinitionDimension = "Definition";

    // The definition with its own mark in it, so a run in the history says which definition it proved.
    // decision-a-pipeline-is-proven-by-its-newest-ended-run-of-this-definition
    public static string WithDefinitionMark(string content)
    {
        var root = JsonNode.Parse(content)!.AsObject();
        var properties = root["properties"]!.AsObject();
        properties.Remove("runDimensions");
        string mark = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(properties.ToJsonString())))[..16].ToLowerInvariant();
        properties["runDimensions"] = new JsonObject { [DefinitionDimension] = mark };
        return root.ToJsonString();
    }

    public static string? DefinitionMark(string content)
        => JsonNode.Parse(content)?["properties"]?["runDimensions"]?[DefinitionDimension]?.GetValue<string>();

    // How the newest run of this definition to succeed or fail ended; null when none has, or when the history cannot be read, and then the pipeline is run.
    public static DataFactoryEndedRun? NewestEndedRun(string body, string? definitionMark)
    {
        try
        {
            using var document = JsonDocument.Parse(body);

            if (!document.RootElement.TryGetProperty("value", out var runs) || runs.ValueKind != JsonValueKind.Array)
                return null;

            return runs.EnumerateArray()
                .Where(run => run.ValueKind == JsonValueKind.Object && definitionMark is not null && MarkOf(run) == definitionMark
                    && Text(run, "status") is "Succeeded" or "Failed")
                .OrderByDescending(run => DateTimeOffset.TryParse(Text(run, "runStart"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var started) ? started : DateTimeOffset.MinValue)
                .Select(run => new DataFactoryEndedRun(Text(run, "runId") ?? string.Empty, Text(run, "status")!, Text(run, "message") ?? string.Empty))
                .FirstOrDefault();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Azure's reference names the field runDimensions and its example answers runDimension, so either is read.
    private static string? MarkOf(JsonElement run)
        => (run.TryGetProperty("runDimensions", out var dimensions) || run.TryGetProperty("runDimension", out dimensions)) && dimensions.ValueKind == JsonValueKind.Object
            ? Text(dimensions, DefinitionDimension)
            : null;

    // The query the history is asked with, newest first, since an answer is one page of runs; both bounds are required by the API.
    public static JsonObject RunHistoryQuery(string pipelineName, DateTimeOffset now)
        => new()
        {
            ["lastUpdatedAfter"] = (now - RunHistoryWindow).UtcDateTime.ToString("o", CultureInfo.InvariantCulture),
            ["lastUpdatedBefore"] = now.UtcDateTime.ToString("o", CultureInfo.InvariantCulture),
            ["filters"] = new JsonArray(
                new JsonObject { ["operand"] = "PipelineName", ["operator"] = "Equals", ["values"] = new JsonArray(pipelineName) },
                new JsonObject { ["operand"] = "Status", ["operator"] = "In", ["values"] = new JsonArray("Succeeded", "Failed") }),
            ["orderBy"] = new JsonArray(new JsonObject { ["orderBy"] = "RunStart", ["order"] = "DESC" })
        };

    // Starts one run with the given parameters and waits for it to end; Status is null when it was still going at the end of the window.
    public static async Task<(string RunId, string? Status, string Message)> RunAndWaitAsync(
        HttpClient http,
        string factoryId,
        string pipelineName,
        JsonObject parameters,
        CancellationToken cancellationToken,
        TimeSpan? pollInterval = null,
        TimeSpan? window = null)
    {
        string createRun = $"{DeployArm.BaseUri}{factoryId}/pipelines/{pipelineName}/createRun?api-version={ApiVersion}";
        string runId;

        using (var started = await http.PostAsync(createRun, new StringContent(parameters.ToJsonString(), Encoding.UTF8, "application/json"), cancellationToken))
        {
            string body = await started.Content.ReadAsStringAsync(cancellationToken);

            if (!started.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    $"The pipeline could not be run, so it is unproven: {(int)started.StatusCode} {started.ReasonPhrase}. {DeployArm.Trim(body)}");

            runId = RunIdIn(body)
                ?? throw new InvalidOperationException($"The run was accepted and returned no runId, so its outcome cannot be read and the pipeline is unproven: {DeployArm.Trim(body)}");
        }

        string runUri = $"{DeployArm.BaseUri}{factoryId}/pipelineruns/{runId}?api-version={ApiVersion}";
        var deadline = DateTimeOffset.UtcNow + (window ?? ProofWindow);

        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(pollInterval ?? ProofPollInterval, cancellationToken);

            using var response = await http.GetAsync(runUri, cancellationToken);

            if (!response.IsSuccessStatusCode)
                continue;

            var (status, message) = RunStatusIn(await response.Content.ReadAsStringAsync(cancellationToken));

            if (status is "Succeeded" or "Failed" or "Cancelled")
                return (runId, status, message);
        }

        return (runId, null, string.Empty);
    }

    // What each activity of one run ended as, which says which branch of a pipeline did its work when the run as a whole failed.
    public static async Task<IReadOnlyList<DataFactoryActivityRun>> ReadActivityRunsAsync(
        HttpClient http,
        string factoryId,
        string runId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        string uri = $"{DeployArm.BaseUri}{factoryId}/pipelineruns/{runId}/queryActivityruns?api-version={ApiVersion}";
        var query = new JsonObject
        {
            ["lastUpdatedAfter"] = now.AddDays(-1).UtcDateTime.ToString("o", CultureInfo.InvariantCulture),
            ["lastUpdatedBefore"] = now.AddDays(1).UtcDateTime.ToString("o", CultureInfo.InvariantCulture)
        };

        using var response = await http.PostAsync(uri, new StringContent(query.ToJsonString(), Encoding.UTF8, "application/json"), cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"The activity runs of run {runId} could not be read, so which branch did its work is unknown: {(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}");

        return ActivityRunsIn(body);
    }

    // Each activity run's name, status, error message and output; an unreadable body reads as no activity runs, which proves no branch.
    public static IReadOnlyList<DataFactoryActivityRun> ActivityRunsIn(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);

            if (!document.RootElement.TryGetProperty("value", out var runs) || runs.ValueKind != JsonValueKind.Array)
                return Array.Empty<DataFactoryActivityRun>();

            return runs.EnumerateArray()
                .Where(run => run.ValueKind == JsonValueKind.Object)
                .Select(run => new DataFactoryActivityRun(
                    Text(run, "activityName") ?? string.Empty,
                    Text(run, "status") ?? string.Empty,
                    run.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object ? Text(error, "message") : null,
                    run.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Object ? output.GetRawText() : null))
                .ToArray();
        }
        catch (JsonException)
        {
            return Array.Empty<DataFactoryActivityRun>();
        }
    }

    private static string? Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // Whether the newest run of this definition to end succeeded, so no other is started; a run an earlier deploy left going is read here once it ended.
    internal static async Task<bool> ProvenByHistoryAsync(
        HttpClient http,
        string factoryId,
        string pipelineName,
        string content,
        IDeployStepLog log,
        CancellationToken cancellationToken)
    {
        try
        {
            string uri = $"{DeployArm.BaseUri}{factoryId}/queryPipelineRuns?api-version={ApiVersion}";
            string query = RunHistoryQuery(pipelineName, DateTimeOffset.UtcNow).ToJsonString();

            using var response = await http.PostAsync(uri, new StringContent(query, Encoding.UTF8, "application/json"), cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                log.Detail($"the pipeline's run history could not be read ({(int)response.StatusCode} {response.ReasonPhrase}), so it is proven by running it");
                return false;
            }

            var newest = NewestEndedRun(await response.Content.ReadAsStringAsync(cancellationToken), DefinitionMark(content));
            log.Detail(newest switch
            {
                null => "no run of this definition has ended yet, so it is proven by running it",
                { Status: "Succeeded" } => $"proven from history: run {newest.RunId}, the newest of this definition to end, succeeded; not starting another run",
                _ => $"run {newest.RunId}, the newest of this definition to end, FAILED, so it is run again: {newest.Message}"
            });
            return newest?.Status == "Succeeded";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Detail($"the pipeline's run history could not be read ({ex.Message}), so it is proven by running it");
            return false;
        }
    }

    // A proving run that outlasts the window fails nothing, since Azure can be slow, but Logs say so and at what, and the next deploy reads how it ended.
    internal static async Task WarnStillGoingAsync(HttpClient http, string factoryId, IDeployStepLog log, string pipelineName, string runId, CancellationToken cancellationToken)
    {
        string at;
        try
        {
            at = StillGoingAt(await ReadActivityRunsAsync(http, factoryId, runId, DateTimeOffset.UtcNow, cancellationToken));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            at = $", at what could not be read ({ex.Message})";
        }

        log.Warning($"run {runId} of {pipelineName} was still going after {ProofWindow.TotalMinutes:0} minutes{at}, so it is unproven until the next deploy reads how it ended");
    }

    // The activities a run has begun and not got through, each with what its last failed try answered: one waiting to be tried again reads only as that failure.
    public static string StillGoingAt(IReadOnlyList<DataFactoryActivityRun> activities)
    {
        var unfinished = activities.GroupBy(activity => activity.Name)
            .Where(tries => !tries.Any(activity => activity.Status is "Succeeded" or "Skipped"))
            .Select(tries => tries.LastOrDefault(activity => activity.Status == "Failed") is { } failed
                ? $"{tries.Key}, whose last try answered: {DeployArm.Trim(failed.Error ?? "no message")}"
                : tries.Key)
            .ToArray();
        return unfinished.Length == 0 ? string.Empty : $" at {string.Join(" | ", unfinished)}";
    }

    private static string? RunIdIn(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);

            return document.RootElement.TryGetProperty("runId", out var runId) && runId.ValueKind == JsonValueKind.String
                ? runId.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static (string? Status, string Message) RunStatusIn(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            string? status = root.TryGetProperty("status", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            string message = root.TryGetProperty("message", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() ?? string.Empty : string.Empty;

            return (status, message.Length == 0 ? DeployArm.Trim(body) : message);
        }
        catch (JsonException)
        {
            return (null, DeployArm.Trim(body));
        }
    }
}

// One past run of a pipeline that ended, as its history holds it.
public sealed record DataFactoryEndedRun(string RunId, string Status, string Message);

// The trigger's state rules, apart from the I/O so they can be driven without a factory.
public static class DataFactoryTriggerRules
{
    // UTC with the Z suffix, which the factory requires when the time zone is UTC.
    public const string TimeFormat = "yyyy-MM-ddTHH:mm:ssZ";

    // The factory will not update a started trigger, so one that is running is stopped before the template writes it.
    public static bool StopBeforeWrite(DataFactoryTrigger? existing) => existing?.IsStarted == true;

    // A pipeline that matches its manifest is not confirmed while its schedule is stopped, because Deploy starts the trigger.
    // decision-a-probe-reports-what-it-saw-and-never-guesses
    public static DeployStepPresence WithTriggerState(DeployStepPresence comparison, string triggerName, DataFactoryTrigger? trigger, bool runsSchedules = true)
    {
        if (!runsSchedules || comparison.State != DeployStepPresenceState.Exists || trigger is null || trigger.IsStarted)
            return comparison;

        string state = trigger.RuntimeState ?? "in no state the factory reported";
        return DeployStepPresence.Differs($"{comparison.Detail} - trigger {triggerName} is {state}, and Deploy starts it") with { Evidence = comparison.Evidence };
    }

    // The trigger the factory holds already runs the schedule a write would send, so stopping it for the write would change nothing but lose any run due meanwhile.
    // Its end is ten years out from whenever it was written, so an end still more than a year away counts as the same.
    public static bool HoldsSchedule(DataFactoryTrigger? existing, IReadOnlyDictionary<string, JsonNode?> recurrence, string pipelineName, string description, DateTimeOffset now)
    {
        if (existing is null || !existing.IsStarted)
            return false;

        static string? Value(IReadOnlyDictionary<string, JsonNode?> values, string key)
            => values.TryGetValue(key, out var node) && node is JsonValue value ? value.ToString() : null;

        return string.Equals(existing.Type, "ScheduleTrigger", StringComparison.Ordinal)
            && string.Equals(existing.PipelineName, pipelineName, StringComparison.Ordinal)
            && string.Equals(existing.Description, description, StringComparison.Ordinal)
            && string.Equals(existing.Frequency, Value(recurrence, "frequency"), StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.Interval?.ToString(CultureInfo.InvariantCulture), Value(recurrence, "interval"), StringComparison.Ordinal)
            && string.Equals(existing.TimeZone, Value(recurrence, "timeZone"), StringComparison.OrdinalIgnoreCase)
            && Instant(existing.StartTime) is { } start && start == Instant(Value(recurrence, "startTime"))
            && Instant(existing.EndTime) is { } end && end > now.AddYears(1);
    }

    // The runs a trigger's recurrence had due while it was stopped, from the stop up to the start; a recurrence it cannot read has none.
    public static IReadOnlyList<DateTimeOffset> MissedRuns(DataFactoryTrigger? trigger, DateTimeOffset stoppedAt, DateTimeOffset startedAt)
    {
        if (trigger is null || Instant(trigger.StartTime) is not { } start || trigger.Interval is not > 0 || startedAt <= stoppedAt)
            return [];

        int interval = trigger.Interval.Value;
        Func<DateTimeOffset, int, DateTimeOffset>? step = trigger.Frequency?.ToLowerInvariant() switch
        {
            "minute" => (time, count) => time.AddMinutes((double)count * interval),
            "hour" => (time, count) => time.AddHours((double)count * interval),
            "day" => (time, count) => time.AddDays((double)count * interval),
            "week" => (time, count) => time.AddDays(7.0 * count * interval),
            "month" => (time, count) => time.AddMonths(count * interval),
            _ => null
        };
        if (step is null)
            return [];

        // Months differ in length, so the walk starts at the first run alone; every other period skips straight to the stop.
        var period = step(start, 1) - start;
        int first = trigger.Frequency!.Equals("month", StringComparison.OrdinalIgnoreCase) || stoppedAt <= start
            ? 0
            : (int)Math.Min(int.MaxValue - 1, Math.Floor((stoppedAt - start) / period));

        var missed = new List<DateTimeOffset>();
        for (int count = first; count < int.MaxValue; count++)
        {
            var due = step(start, count);
            if (due >= startedAt)
                break;
            if (due >= stoppedAt)
                missed.Add(due);
        }
        return missed;
    }

    private static DateTimeOffset? Instant(string? text)
        => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;

    // Azure's data for a day settles within about a day, so the daily capture runs at this hour UTC rather than at whatever minute a deploy happened.
    public const int CostsCaptureHourUtc = 6;

    // An existing start is kept; a new one is the next capture hour still ahead, so the first run is never in the past.
    public static string DailyStartTime(DataFactoryTrigger? existing, DateTimeOffset now, int hourUtc = CostsCaptureHourUtc, int minute = 0)
    {
        if (existing?.StartTime is { Length: > 0 } kept
            && DateTimeOffset.TryParse(kept, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return parsed.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);

        var today = now.UtcDateTime.Date.AddHours(hourUtc).AddMinutes(minute);
        return (today > now.UtcDateTime ? today : today.AddDays(1)).ToString(TimeFormat, CultureInfo.InvariantCulture);
    }

    // An existing start is kept; a new one is the next whole hour, so the first run is never in the past and the runs land on the hour.
    public static string HourlyStartTime(DataFactoryTrigger? existing, DateTimeOffset now)
    {
        if (existing?.StartTime is { Length: > 0 } kept
            && DateTimeOffset.TryParse(kept, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
            return parsed.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);

        var hour = now.UtcDateTime.Date.AddHours(now.UtcDateTime.Hour);
        return hour.AddHours(1).ToString(TimeFormat, CultureInfo.InvariantCulture);
    }

    // Ten years out, so expiry is a decision somebody makes and not a silent stop.
    public static string EndTime(DateTimeOffset now)
        => now.AddYears(10).UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture);
}
