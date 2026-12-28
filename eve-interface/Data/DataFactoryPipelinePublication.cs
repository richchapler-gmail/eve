using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// The costs and trial pipelines as Azure Data Factory definitions, built apart from the deploy step so tests can drive them without a factory.
// Observe is handed what the factory returned, never what was sent, so the check and the thing checked stay independent.
public static class DataFactoryPipelinePublication
{
    public const string LookupActivityType = "Lookup";
    public const string WebActivityType = "WebActivity";
    public const string FailActivityType = "Fail";
    public const string ConditionActivityType = "IfCondition";
    public const string SetVariableActivityType = "SetVariable";
    public const string UntilActivityType = "Until";
    public const string WaitActivityType = "Wait";
    public const string CommandActivityType = "AzureDataExplorerCommand";
    public const string ExecutePipelineActivityType = "ExecutePipeline";
    public const string DataExplorerSourceType = "AzureDataExplorerSource";

    // The nightly pipeline's activities, each running one job's own pipeline: the capture and the redo side by side, then the validation after both.
    public const string CaptureCostsActivity = "Capture costs";
    public const string SummarizeOutdatedTurnsActivity = "Summarize outdated turns";
    public const string ValidateEveActivity = "Validate eve";

    // The costs capture runs only while its own queue item is Open, and each run is written back to that item as a new row.
    public const string ReadCostsCaptureItemActivity = "Read the costs capture on the queue";
    public const string CheckCostsCaptureOpenActivity = "Check the costs capture is open on the queue";
    public const string RecordCostsCaptureActivity = "Record the costs capture on the queue";
    public const string ReadRedoItemActivity = "Read the redo on the queue";
    public const string CheckRedoOpenActivity = "Check the redo is open on the queue";
    public const string RecordRedoActivity = "Record the redo on the queue";
    public const string ReadValidationItemActivity = "Read the validation on the queue";
    public const string CheckValidationOpenActivity = "Check the validation is open on the queue";
    public const string RecordValidationActivity = "Record the validation on the queue";

    // Each job's failure fails its check, and the night too: the validation runs after the other checks whatever they did, so they are not last steps, and only last steps decide a run.
    // platform-a-pipeline-whose-failure-path-succeeds-reports-succeeded
    public const string FailCostsCaptureActivity = "Fail on the costs capture";
    public const string FailRedoActivity = "Fail on the redo";
    public const string FailValidationActivity = "Fail on the validation";
    public const string FailNightOnCostsCaptureActivity = "Fail the night on the costs capture";
    public const string FailNightOnRedoActivity = "Fail the night on the redo";
    public const string NightlyJobFailedError = "NightlyJobFailed";

    public const string LinkedServiceReferenceType = "LinkedServiceReference";

    // The Web activity signs in as the factory's own identity, so no secret sits in the definition.
    public const string ManagedIdentityAuthenticationType = "MSI";

    // The costs pipeline's activities: two branches with no edge between them, so a failure in one never stops the other.
    public const string QueryAzureCostsActivity = "Query Azure costs";
    public const string CheckAzureCostsActivity = "Check Azure costs fit one page";
    public const string AppendAzureCostsActivity = "Append Azure costs";
    public const string FailAzureCostsActivity = "Fail on more Azure cost pages";
    public const string ReadAdminKeyActivity = "Read Anthropic admin key";
    public const string QueryAnthropicCostsActivity = "Query Anthropic costs";
    public const string CheckAnthropicCostsActivity = "Check Anthropic costs fit one page";
    public const string AppendAnthropicCostsActivity = "Append Anthropic costs";
    public const string FailAnthropicCostsActivity = "Fail on more Anthropic cost pages";
    public const string CheckAdminKeyReadActivity = "Check whether the admin key read failed";
    public const string SkipAnthropicCostsActivity = "Skip Anthropic costs without an admin key";
    public const string FailAnthropicQueryActivity = "Fail on the Anthropic cost query";

    // The trial pipeline's activities: an Until that calls evaluate-start-trial until the trial is ready, then one that advances it a step per pass, each waiting as long as the function says.
    public const string StartWithTrialActivity = "Start with the requested trial";
    public const string StartUntilReadyActivity = "Start until ready";
    public const string StartTrialActivity = "Start the trial";
    public const string NoteReadyActivity = "Note whether the trial is ready";
    public const string WaitTurnActivity = "Wait for its turn";
    public const string RecordUnstartedFailedActivity = "Record the unstarted trial as failed";
    public const string FailUnstartedActivity = "Fail the unstarted trial";
    public const string RunUntilDoneActivity = "Run until done";
    public const string RunStepActivity = "Run the next step";
    public const string NoteDoneActivity = "Note whether the trial is done";
    public const string NoteNextTrialActivity = "Note the trial to run next";
    public const string WaitNextStepActivity = "Wait before the next step";
    public const string NoteStepFailedActivity = "Note the step failed";
    public const string StopAfterFailedStepActivity = "Stop after the failed step";
    public const string CheckStoppedShortActivity = "Check whether the trial stopped short";
    public const string RecordTrialFailedActivity = "Record the trial as failed";
    public const string FailTrialActivity = "Fail the trial";

    public const string TrialIdVariable = "trialId";
    public const string DoneVariable = "done";
    public const string ReadyVariable = "ready";
    public const string StepFailureVariable = "stepFailure";

    // Microsoft Learn's Until activity page gives the loop's timeout a maximum of 90 days; a run that outlasts it is resumed.
    public const string TrialLoopTimeout = "90.00:00:00";

    public const string TrialFailedError = "TrialStoppedShort";
    public const string TrialUnstartedError = "TrialNotStarted";

    // The one variable the costs pipeline sets, so a skipped Anthropic branch says in the monitor why it was skipped.
    public const string AnthropicCostsSkippedVariable = "anthropicCostsSkippedReason";

    // Error codes the costs pipeline fails with, so a run's failure says which branch stopped and why.
    public const string AzureCostsMorePagesError = "AzureCostsMorePages";
    public const string TestAzureCostsMorePagesError = "TestAzureCostsMorePages";
    public const string AnthropicCostsQueryFailedError = "AnthropicCostsQueryFailed";
    public const string AnthropicCostsMorePagesError = "AnthropicCostsMorePages";

    // Two capture runs at once would ask Cost Management twice inside its per-tenant throttle, so a manual backfill queues behind the daily run.
    public const int CostsConcurrency = 1;

    public const string SucceededCondition = "Succeeded";
    public const string FailedCondition = "Failed";
    public const string SkippedCondition = "Skipped";

    // "Whatever happened, carry on": a refused reporting write must not stop the work it reports on.
    public const string CompletedCondition = "Completed";

    // A log write is the same row every time, so retrying a throttled one is safe: platform-kusto-throttles-the-log-write.
    public const int LogWriteRetryCount = 3;
    public const int LogWriteRetryIntervalSeconds = 30;

    // A cost read writes nothing, so repeating it is safe; Cost Management answers 429 when a shared tenant has spent its query quota, and the quota
    // refills in minutes, so the read waits five minutes between tries. platform-cost-management-throttles-with-429
    public const int CostReadRetryCount = 4;
    public const int CostReadRetryIntervalSeconds = 300;

    // One, since a test copy whose grant is missing is refused every time and each try more would hold the run five minutes.
    public const int TestCopyCostReadRetryCount = 1;

    // True only when the key read itself failed; the check runs only once the Anthropic branch stopped, so false means it stopped after the key was read.
    public static string AdminKeyReadFailedExpression
        => $"@equals(activity('{ReadAdminKeyActivity}').Status, '{FailedCondition}')";

    // Captures a trailing window of Azure and Anthropic cost into Kusto, each branch on its own: decision-costs-are-captured-by-the-factory-and-only-read-by-the-desktop.
    // A branch that would append only part of its window fails by name instead, because a partial capture would read as the whole of that day.
    public static string BuildCostsContent(DataFactoryCostsSettings costs)
    {
        ArgumentNullException.ThrowIfNull(costs);

        foreach (var (address, what) in new[] { (costs.CostQueryUrl, "Cost Management query"), (costs.AdminKeySecretUrl, "Anthropic admin key") }.Concat(costs.TestCopies.Select(copy => (copy.CostQueryUrl, $"{copy.Copy}'s Cost Management query"))))
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out _))
                throw new InvalidOperationException($"The costs pipeline cannot be built: the {what} address '{address}' is not an absolute URL.");
        }

        return Write(writer =>
        {
            writer.WriteStartObject("properties");
            writer.WriteString("description", costs.Description);
            writer.WriteStartArray("activities");

            WriteWebCall(writer, QueryAzureCostsActivity, null, "POST", costs.CostQueryUrl, [("Content-Type", "application/json")],
                body => WriteAzureCostQuery(body), costs.ManagementResource, secureInput: false, secureOutput: false, costs, CostReadRetryCount);
            WriteIfCondition(writer, CheckAzureCostsActivity, QueryAzureCostsActivity, CostCaptureCommands.AzureCostsFitOnePageExpression(QueryAzureCostsActivity),
                inner => WriteCommand(inner, AppendAzureCostsActivity, costs.AppendAzureCostsCommand, costs.References, null, SucceededCondition),
                inner => WriteFail(inner, FailAzureCostsActivity, null, SucceededCondition,
                    $"Azure Cost Management returned more than one page for this window (nextLink @{{activity('{QueryAzureCostsActivity}').output.properties?.nextLink}}), "
                    + "so nothing was appended rather than part of the window. Run the pipeline again with a smaller windowDays, or capture the window in slices with windowEndDaysAgo.",
                    AzureCostsMorePagesError));

            WriteWebCall(writer, ReadAdminKeyActivity, null, "GET", costs.AdminKeySecretUrl, [],
                null, costs.KeyVaultResource, secureInput: false, secureOutput: true, costs);
            WriteWebCall(writer, QueryAnthropicCostsActivity, ReadAdminKeyActivity, "GET", costs.AnthropicCostReportUrl,
                [("x-api-key", $"@{{activity('{ReadAdminKeyActivity}').output.value}}"), ("anthropic-version", costs.AnthropicVersion)],
                null, null, secureInput: true, secureOutput: false, costs, CostReadRetryCount);
            WriteIfCondition(writer, CheckAnthropicCostsActivity, QueryAnthropicCostsActivity, CostCaptureCommands.AnthropicCostsFitOnePageExpression(QueryAnthropicCostsActivity),
                inner => WriteCommand(inner, AppendAnthropicCostsActivity, costs.AppendAnthropicCostsCommand, costs.References, null, SucceededCondition),
                inner => WriteFail(inner, FailAnthropicCostsActivity, null, SucceededCondition,
                    $"Anthropic's cost report has more than one page for this window (has_more is true), so nothing was appended rather than part of the window. "
                    + $"One page holds {CostCaptureCommands.AnthropicBucketsPerPage} days; run the pipeline again with windowDays at most {CostCaptureCommands.AnthropicBucketsPerPage}, or in slices with windowEndDaysAgo.",
                    AnthropicCostsMorePagesError));

            // The admin key is optional, so an unread key ends the branch in a no-op and the run succeeds: decision-the-admin-key-is-read-by-the-pipeline-at-run-time.
            // Only leaves decide a run and a skipped leaf is judged by its parent, so this hangs on the last activity's Skipped edge rather than on the key read's Failed edge.
            WriteIfCondition(writer, CheckAdminKeyReadActivity, CheckAnthropicCostsActivity, AdminKeyReadFailedExpression,
                inner => WriteSetVariable(inner, SkipAnthropicCostsActivity, AnthropicCostsSkippedVariable,
                    $"Anthropic costs were not captured this run because the admin key could not be read from Key Vault: the Anthropic Admin Key row is unset (no secret {costs.AdminKeySecretName} in the vault), "
                    + $"or the factory does not hold Key Vault Secrets User (Role Assignment Data Factory Key Vault). Key Vault said: @{{activity('{ReadAdminKeyActivity}').error.message}}"),
                inner => WriteFail(inner, FailAnthropicQueryActivity, null, SucceededCondition,
                    $"Anthropic's cost report refused the request made with the admin key, so Anthropic costs were not captured. Anthropic said: @{{activity('{QueryAnthropicCostsActivity}').error.message}}",
                    AnthropicCostsQueryFailedError),
                SkippedCondition);

            // After the instance's own read, whatever it came to, so the copies never spend the query quota it needs.
            foreach (var copy in costs.TestCopies)
            {
                WriteWebCall(writer, copy.ReadActivity, QueryAzureCostsActivity, "POST", copy.CostQueryUrl, [("Content-Type", "application/json")],
                    body => WriteAzureCostQuery(body), costs.ManagementResource, secureInput: false, secureOutput: false, costs, TestCopyCostReadRetryCount, CompletedCondition);
                WriteIfCondition(writer, copy.CheckActivity, copy.ReadActivity, CostCaptureCommands.AzureCostsFitOnePageExpression(copy.ReadActivity),
                    inner => WriteCommand(inner, copy.AppendActivity, copy.AppendCommand, costs.References, null, SucceededCondition),
                    inner => WriteFail(inner, copy.FailActivity, null, SucceededCondition,
                        $"Azure Cost Management returned more than one page for {copy.Copy}'s group, so nothing of it was appended rather than part of the window. "
                        + "Run the pipeline again with a smaller windowDays.",
                        TestAzureCostsMorePagesError));
                WriteCommand(writer, copy.SkipActivity, copy.TellSkippedCommand, costs.References, copy.CheckActivity, SkippedCondition);
            }

            writer.WriteEndArray();
            writer.WriteNumber("concurrency", CostsConcurrency);

            writer.WriteStartObject("parameters");
            WriteIntParameter(writer, CostCaptureCommands.WindowDaysParameter, costs.DefaultWindowDays);
            WriteIntParameter(writer, CostCaptureCommands.WindowEndDaysAgoParameter, 0);
            writer.WriteEndObject();

            writer.WriteStartObject("variables");
            writer.WriteStartObject(AnthropicCostsSkippedVariable);
            writer.WriteString("type", "String");
            writer.WriteEndObject();
            writer.WriteEndObject();

            writer.WriteEndObject();
        });
    }

    public const string WakeActivity = "Wake Data Explorer and run what waits";
    public const string ReadGitHubTokenActivity = "Read the GitHub token";
    public const string StartDeployActivity = "Start deploy eve";
    public const string RedoActivity = "Redo the outdated turns";
    public const string RefineActivity = "Rechunk and distill the memory";
    public const string AskActivity = "Ask eve a question";
    public const string TriageErrorsActivity = "Put each error on the queue";
    public const string RestartFunctionAppActivity = "Restart the function app";
    public const string TriageAfterRestartActivity = "Put each error on the queue after the restart";
    public const string FunctionAppRestartApiVersion = "2024-04-01";
    public const string ReadFailedRunsActivity = "Read the failed runs of the factory";
    public const string KeepFirstScheduledRunsActivity = "Keep each first scheduled run";
    public const string RerunEachActivity = "Rerun each from its start";
    public const string RerunFailedRunActivity = "Rerun one failed run";
    public const string KeepFailedRerunsActivity = "Keep each rerun that failed too";
    public const string TellEachFailedRerunActivity = "Tell each rerun that failed too";
    public const string PutFailedRerunActivity = "Put one failed rerun on the queue";
    public const string FilterActivityType = "Filter";
    public const string ForEachActivityType = "ForEach";
    public const string DataFactoryApiVersion = "2018-06-01";

    // Two calls: the token from Key Vault as the factory's identity, its output kept secure, then GitHub's workflow_dispatch with it, its
    // input kept secure; GitHub answers 204 and runs the workflow itself. decision-scheduled-work-is-staged-in-the-database-and-the-model-runs-once
    public static string BuildDeployContent(DataFactoryDeploySettings deploy)
    {
        ArgumentNullException.ThrowIfNull(deploy);
        if (!Uri.TryCreate(deploy.DispatchUrl, UriKind.Absolute, out _) || !Uri.TryCreate(deploy.TokenSecretUrl, UriKind.Absolute, out _))
            throw new InvalidOperationException("The deploy pipeline cannot be built: the vault's secret or GitHub's dispatch address is not an absolute URL.");

        return Write(writer =>
        {
            writer.WriteStartObject("properties");
            writer.WriteString("description", deploy.Description);
            writer.WriteStartArray("activities");

            WriteGitHubStart(writer, StartDeployActivity, deploy.TokenSecretUrl, deploy.KeyVaultResource, deploy.DispatchUrl, deploy.Branch, deploy.HttpRequestTimeout, deploy.References.ActivityTimeout);
            writer.WriteEndArray();
            writer.WriteNumber("concurrency", 1);
            writer.WriteEndObject();
        });
    }

    // One of GitHub's workflows started with the token the vault holds, read as the factory's identity and kept out of the run's record.
    private static void WriteGitHubStart(Utf8JsonWriter writer, string name, string tokenSecretUrl, string keyVaultResource, string dispatchUrl, string branch, string httpRequestTimeout, string timeout)
    {
        writer.WriteStartObject();
        writer.WriteString("name", ReadGitHubTokenActivity);
        writer.WriteString("type", WebActivityType);
        WriteDependsOn(writer, null, SucceededCondition);
        WritePolicy(writer, timeout, 0, secureInput: false, secureOutput: true);
        writer.WriteStartObject("typeProperties");
        writer.WriteString("method", "GET");
        writer.WriteString("url", tokenSecretUrl);
        writer.WriteString("httpRequestTimeout", httpRequestTimeout);
        writer.WriteStartObject("authentication");
        writer.WriteString("type", ManagedIdentityAuthenticationType);
        writer.WriteString("resource", keyVaultResource);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();

        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", WebActivityType);
        WriteDependsOn(writer, ReadGitHubTokenActivity, SucceededCondition);
        WritePolicy(writer, timeout, 0, secureInput: true, secureOutput: false);
        writer.WriteStartObject("typeProperties");
        writer.WriteString("method", "POST");
        writer.WriteString("url", dispatchUrl);
        writer.WriteString("httpRequestTimeout", httpRequestTimeout);
        writer.WriteStartObject("headers");
        writer.WriteString("Authorization", $"@{{concat('Bearer ', activity('{ReadGitHubTokenActivity}').output.value)}}");
        writer.WriteString("Accept", "application/vnd.github+json");
        writer.WriteString("X-GitHub-Api-Version", "2022-11-28");
        writer.WriteString("User-Agent", "eve-data-factory");
        writer.WriteString("Content-Type", "application/json");
        writer.WriteEndObject();
        writer.WriteStartObject("body");
        writer.WriteString("ref", branch);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    // The one nightly schedule's pipeline: each job's own pipeline run to completion behind its own queue item, the costs and the redo side by
    // side since neither reads what the other writes, then the validation once both have finished, whatever they did, so a deploy never lands
    // mid-batch; the redo is left out while it is paused. decision-one-nightly-trigger-runs-every-nightly-job
    public static string BuildNightlyContent(DataFactoryNightlySettings nightly)
    {
        ArgumentNullException.ThrowIfNull(nightly);
        return Write(writer =>
        {
            writer.WriteStartObject("properties");
            writer.WriteString("description", nightly.Description);
            writer.WriteStartArray("activities");
            WriteQueueGatedJob(writer, CaptureCostsActivity, nightly.CostsPipeline, ReadCostsCaptureItemActivity, CheckCostsCaptureOpenActivity, RecordCostsCaptureActivity, FailCostsCaptureActivity, FailNightOnCostsCaptureActivity, [], nightly.References);
            if (!nightly.RedoPaused)
                WriteQueueGatedJob(writer, SummarizeOutdatedTurnsActivity, nightly.RedoPipeline, ReadRedoItemActivity, CheckRedoOpenActivity, RecordRedoActivity, FailRedoActivity, FailNightOnRedoActivity, [], nightly.References);
            WriteQueueGatedJob(writer, ValidateEveActivity, nightly.DeployPipeline, ReadValidationItemActivity, CheckValidationOpenActivity, RecordValidationActivity, FailValidationActivity, null,
                nightly.RedoPaused ? [CheckCostsCaptureOpenActivity] : [CheckCostsCaptureOpenActivity, CheckRedoOpenActivity], nightly.References);
            writer.WriteEndArray();
            writer.WriteNumber("concurrency", 1);
            writer.WriteEndObject();
        });
    }

    // One job behind its scheduled-jobs item: the item read, the job's pipeline run only while it is Open, then the run saved back onto the item,
    // failed or not, then a failed job failing its check. decision-a-data-factory-job-runs-while-its-queue-item-is-open
    private static void WriteQueueGatedJob(Utf8JsonWriter writer, string job, string pipeline, string read, string check, string record, string fail, string? failNight, string[] after,
        DataFactoryReferences references)
    {
        WriteLookup(writer, read, ScheduledJobItems.StatusQuery(job), references);
        WriteIfCondition(writer, check, [read, .. after], OpenExpression(read),
            inner =>
            {
                WriteExecutePipeline(inner, job, pipeline, []);
                WriteCommand(inner, record, ScheduledJobItems.RecordRunCommand(job, $"@{{activity('{job}').Status}}", "@{pipeline().RunId}"),
                    references, job, CompletedCondition);
                WriteFail(inner, fail, [(record, CompletedCondition), (job, FailedCondition)],
                    $"The nightly job {job} failed: @{{activity('{job}').error.message}}", NightlyJobFailedError);
            },
            _ => { },
            CompletedCondition);
        if (failNight is not null)
            WriteFail(writer, failNight, check, FailedCondition, $"@{{activity('{check}').error.message}}", NightlyJobFailedError);
    }

    // True unless the item names a status other than Open; no item, or a read that failed, runs the job as before, so a queue that cannot be
    // read never stops the night. decision-a-data-factory-job-runs-while-its-queue-item-is-open
    public static string OpenExpression(string readActivity)
        => $"@equals(coalesce(activity('{readActivity}').output?.firstRow?.Status, '{ScheduledJobItems.OpenStatus}'), '{ScheduledJobItems.OpenStatus}')";

    // A Lookup through the factory's one Data Explorer dataset, the first row only, since each query here answers one row or none.
    private static void WriteLookup(Utf8JsonWriter writer, string name, string query, DataFactoryReferences references)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", LookupActivityType);
        WriteDependsOn(writer, null, SucceededCondition);
        WritePolicy(writer, references.ActivityTimeout, 0);

        writer.WriteStartObject("typeProperties");
        writer.WriteStartObject("source");
        writer.WriteString("type", references.SourceType);
        writer.WriteString("query", query);
        writer.WriteString("queryTimeout", references.QueryTimeout);
        writer.WriteEndObject();
        writer.WriteStartObject("dataset");
        writer.WriteString("referenceName", references.DatasetName);
        writer.WriteString("type", "DatasetReference");
        writer.WriteEndObject();
        writer.WriteBoolean("firstRowOnly", true);
        writer.WriteEndObject();

        writer.WriteEndObject();
    }

    // The factory takes no timeout or retry on an ExecutePipeline activity; each job's own pipeline holds its own.
    private static void WriteExecutePipeline(Utf8JsonWriter writer, string name, string pipeline, string[] after, bool wait = true)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", ExecutePipelineActivityType);
        writer.WriteStartArray("dependsOn");
        foreach (string activity in after)
        {
            writer.WriteStartObject();
            writer.WriteString("activity", activity);
            writer.WriteStartArray("dependencyConditions");
            writer.WriteStringValue(CompletedCondition);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteStartObject("policy");
        writer.WriteBoolean("secureInput", false);
        writer.WriteEndObject();
        writer.WriteStartObject("typeProperties");
        writer.WriteStartObject("pipeline");
        writer.WriteString("referenceName", pipeline);
        writer.WriteString("type", "PipelineReference");
        writer.WriteEndObject();
        writer.WriteBoolean("waitOnCompletion", wait);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    // The one clock every five minutes. One call to run_waiting_jobs as the factory's identity, which starts the cluster when it is stopped and runs what waits;
    // beside it, on the quarter hour, the errors pipeline and, unless paused, the medallion's are started and not waited for, so a function app that does not answer still has the
    // errors job start and restart it, and one long job holds up no other. decision-one-clock-for-each-interval-and-every-job-looks-first
    public static string BuildWakeContent(DataFactoryWakeSettings wake)
    {
        ArgumentNullException.ThrowIfNull(wake);
        if (!Uri.TryCreate(wake.RunUrl, UriKind.Absolute, out _))
            throw new InvalidOperationException("The wake pipeline cannot be built: the function's address is not an absolute URL, so no call could reach it.");
        if (string.IsNullOrWhiteSpace(wake.AuthenticationResource))
            throw new InvalidOperationException("The wake pipeline cannot be built: no token audience was resolved for the function app, so App Service authentication would refuse the call.");

        return Write(writer =>
        {
            writer.WriteStartObject("properties");
            writer.WriteString("description", wake.Description);
            writer.WriteStartArray("activities");
            WriteManagedIdentityPost(writer, WakeActivity, null, SucceededCondition, wake.RunUrl, wake.AuthenticationResource, wake.HttpRequestTimeout,
                wake.References.ActivityTimeout, 0, new JsonObject { ["pipelineRunId"] = "@{pipeline().RunId}", ["repository"] = wake.Repository });
            WriteIfCondition(writer, QuarterHourActivity, [], QuarterHourCondition,
                inner =>
                {
                    WriteExecutePipeline(inner, StartErrorsActivity, wake.ErrorsPipeline, [], wait: false);
                    if (!wake.MedallionPaused)
                        WriteExecutePipeline(inner, StartMedallionActivity, wake.MedallionPipeline, [], wait: false);
                },
                _ => { });
            // Drawn on every instance, since one declaration covers them all, and never true where nothing may be put live.
            WriteIfCondition(writer, JustApprovedActivity, WakeActivity, wake.PutsApprovedLive ? JustApprovedCondition : NeverCondition,
                inner => WriteGitHubStart(inner, PutApprovedLiveActivity, wake.TokenSecretUrl, wake.KeyVaultResource, wake.DispatchUrl, wake.Branch, wake.HttpRequestTimeout, wake.References.ActivityTimeout),
                _ => { });
            writer.WriteEndArray();
            writer.WriteNumber("concurrency", 1);
            writer.WriteEndObject();
        });
    }

    public const string JustApprovedActivity = "Was a change just approved";
    public const string PutApprovedLiveActivity = "Put what is approved live";

    public const string NeverCondition = "@bool('false')";

    // What run_waiting_jobs counted, and none when it did not get that far; the workflow reads the presses again for itself.
    public const string ApprovedField = "approved";
    public static string JustApprovedCondition => $"@greater(int(coalesce(activity('{WakeActivity}').output?.output?.{ApprovedField}, 0)), 0)";

    public const string QuarterHourActivity = "Is a quarter hour due";
    public const string StartErrorsActivity = "Start the errors job";
    public const string StartMedallionActivity = "Start the medallion job";

    // Data Factory's clock can fire a second early, and its minute then reads as the one before, so the minute is read this much further on.
    public const int EarlyTickMinutes = 1;
    public const int QuarterHourMinutes = 15;
    public const int TickMinutes = 5;

    // The first tick of each quarter hour, on the schedule alone: a deploy's proving run and a rerun start no other job.
    public static string QuarterHourCondition
        => $"@and(equals(pipeline().TriggerType, 'ScheduleTrigger'), less(mod(int(formatDateTime(addMinutes(pipeline().TriggerTime, {EarlyTickMinutes}), 'mm')), {QuarterHourMinutes}), {TickMinutes}))";

    // The sum QuarterHourCondition has Data Factory do, from the same minutes, so a test can do it.
    public static bool StartsQuarterHour(DateTimeOffset tick) => tick.AddMinutes(EarlyTickMinutes).Minute % QuarterHourMinutes < TickMinutes;

    // Two may start, so the second can look, find the first still at work and stop, where one alone would have it wait its turn and run late.
    public const int LookingConcurrency = 2;

    // One call to redo_outdated_turns as the factory's identity, with the most turns a night may redo.
    // decision-an-old-turn-is-redone-not-edited
    public static string BuildRedoContent(DataFactoryRedoSettings redo)
    {
        ArgumentNullException.ThrowIfNull(redo);
        return BuildFunctionCallContent("redo", redo.Description, RedoActivity, redo.RedoUrl, redo.AuthenticationResource, redo.HttpRequestTimeout,
            redo.References.ActivityTimeout, new JsonObject { ["most"] = redo.Most, ["pipelineRunId"] = "@{pipeline().RunId}" });
    }

    // One MCP tool call to refine_chunks, which rechunks and distills every person's memory within its budget.
    // decision-the-medallion-runs-on-a-schedule-until-it-catches-up, decision-the-factory-schedules-and-anything-with-a-model-goes-through-mcp
    public static string BuildMedallionContent(DataFactoryMedallionSettings medallion)
    {
        ArgumentNullException.ThrowIfNull(medallion);
        if (!Uri.TryCreate(medallion.McpUrl, UriKind.Absolute, out _))
            throw new InvalidOperationException("The medallion pipeline cannot be built: Eve Jobs' address is not an absolute URL, so no call could reach it.");
        if (string.IsNullOrWhiteSpace(medallion.AuthenticationResource))
            throw new InvalidOperationException("The medallion pipeline cannot be built: no token audience was resolved, so the gateway would refuse the call.");

        return Write(writer =>
        {
            writer.WriteStartObject("properties");
            writer.WriteString("description", medallion.Description);
            writer.WriteStartArray("activities");
            WriteMcpToolCall(writer, RefineActivity, medallion.McpUrl, medallion.Tool, new JsonObject { ["pipelineRunId"] = "@{pipeline().RunId}" },
                medallion.AuthenticationResource, medallion.HttpRequestTimeout, medallion.References.ActivityTimeout);
            writer.WriteEndArray();
            writer.WriteNumber("concurrency", LookingConcurrency);
            writer.WriteEndObject();
        });
    }

    public const string OpenMcpActivity = "Open MCP";
    public const string CheckMcpActivity = "Did the tool answer";
    public const string FailMcpActivity = "Say what the tool answered";
    public const string RefusedMcpActivity = "Say why the call was refused";
    public const string McpToolFailed = "McpToolFailed";
    private const int McpToolRetries = 2;
    private const int McpToolRetrySeconds = 30;

    // One MCP tool call: the session opened, the tool called in it, and a failure made of an error, which MCP answers with a 200 the factory would read as done.
    private static void WriteMcpToolCall(Utf8JsonWriter writer, string name, string endpoint, string tool, JsonObject arguments, string resource, string httpRequestTimeout, string activityTimeout)
    {
        var accept = new Dictionary<string, string> { ["Accept"] = "application/json, text/event-stream" };
        WriteManagedIdentityPost(writer, OpenMcpActivity, null, SucceededCondition, endpoint, resource, httpRequestTimeout, activityTimeout, 0, new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize",
            ["params"] = new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "eve-data-factory", ["version"] = "0" } },
        }, headers: accept);
        // No session is named: the gateway answers a call without one. A refused call is made again, since a passing failure clears and a job looks first whether
        // it is already at work; a 404 is most likely a wrong tool name, platform-an-api-management-mcp-tool-is-named-by-its-display-name.
        WriteManagedIdentityPost(writer, name, OpenMcpActivity, SucceededCondition, endpoint, resource, httpRequestTimeout, activityTimeout, McpToolRetries, new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments },
        }, McpToolRetrySeconds, accept);
        WriteFail(writer, RefusedMcpActivity, name, FailedCondition,
            $"@{{if(contains(toLower(string(activity('{OpenMcpActivity}').output)), 'mcp-session-id'), 'Session given', 'No session given')}}, @{{activity('{name}').error?.message}}", McpToolFailed);
        WriteIfCondition(writer, CheckMcpActivity, name, McpAnsweredCondition(name), _ => { },
            inner => WriteFail(inner, FailMcpActivity, [], $"@{{substring(string(activity('{name}').output), 0, min(length(string(activity('{name}').output)), 2000))}}", McpToolFailed));
    }

    // Read with its escapes taken out, since the factory keeps an event's JSON as text inside its own.
    public static string McpAnsweredCondition(string activity)
    {
        string said = $"replace(string(activity('{activity}').output), '\\', '')";
        return $"@and(contains({said}, '\"result\":'), not(contains({said}, '\"isError\":true')))";
    }

    // One question to enrich_prompt as the factory's identity, asked by each deploy once its rows are done.
    // decision-the-factory-asks-the-live-eve-after-each-deploy
    public static string BuildAskContent(DataFactoryAskSettings ask)
    {
        ArgumentNullException.ThrowIfNull(ask);
        return BuildFunctionCallContent("ask", ask.Description, AskActivity, ask.EnrichUrl, ask.AuthenticationResource, ask.HttpRequestTimeout,
            ask.References.ActivityTimeout, new JsonObject { ["userId"] = ask.UserId, ["prompt"] = ask.Prompt });
    }

    // triage_errors as the factory's identity; when the function app does not answer, the factory restarts it through ARM and calls again,
    // telling triage_errors why, so the restart lands on the queue as a cause of its own rather than passing unseen.
    public static string BuildErrorsContent(DataFactoryErrorsSettings errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (string.IsNullOrWhiteSpace(errors.TriageUrl) || !Uri.TryCreate(errors.TriageUrl, UriKind.Absolute, out _))
            throw new InvalidOperationException("The errors pipeline cannot be built: triage_errors' address is not an absolute URL, so no call could reach it.");
        if (string.IsNullOrWhiteSpace(errors.AuthenticationResource))
            throw new InvalidOperationException("The errors pipeline cannot be built: no token audience was resolved for the function app, so App Service authentication would refuse the call.");
        if (string.IsNullOrWhiteSpace(errors.FunctionAppArmId) || !errors.FunctionAppArmId.StartsWith("/subscriptions/", StringComparison.Ordinal))
            throw new InvalidOperationException("The errors pipeline cannot be built: the function app's ARM id was not resolved, so a restart could not name it.");

        if (string.IsNullOrWhiteSpace(errors.FactoryArmId) || !errors.FactoryArmId.StartsWith("/subscriptions/", StringComparison.Ordinal))
            throw new InvalidOperationException("The errors pipeline cannot be built: the factory's ARM id was not resolved, so its failed runs could not be read or rerun.");

        string management = errors.ManagementResource.TrimEnd('/');
        string restartUrl = $"{management}{errors.FunctionAppArmId}/restart?synchronous=true&api-version={FunctionAppRestartApiVersion}";
        string queryRunsUrl = $"{management}{errors.FactoryArmId}/queryPipelineRuns?api-version={DataFactoryApiVersion}";
        string rerunUrl = $"{management}{errors.FactoryArmId}/pipelines/@{{item().pipelineName}}/createRun?api-version={DataFactoryApiVersion}"
            + "&referencePipelineRunId=@{item().runId}&isRecovery=true";

        return Write(writer =>
        {
            writer.WriteStartObject("properties");
            writer.WriteString("description", errors.Description);
            writer.WriteStartArray("activities");

            WriteManagedIdentityPost(writer, TriageErrorsActivity, null, SucceededCondition, errors.TriageUrl, errors.AuthenticationResource, errors.HttpRequestTimeout,
                errors.References.ActivityTimeout, 0, new JsonObject { ["pipelineRunId"] = "@{pipeline().RunId}" });
            WriteManagedIdentityPost(writer, RestartFunctionAppActivity, TriageErrorsActivity, FailedCondition, restartUrl, errors.ManagementResource, errors.HttpRequestTimeout,
                errors.References.ActivityTimeout, 0, new JsonObject());
            // A restarted app starts cold, so the second call tries again a minute apart before the run is called failed.
            WriteManagedIdentityPost(writer, TriageAfterRestartActivity, RestartFunctionAppActivity, SucceededCondition, errors.TriageUrl, errors.AuthenticationResource, errors.HttpRequestTimeout,
                errors.References.ActivityTimeout, ErrorsRetryAfterRestart, new JsonObject
                {
                    ["pipelineRunId"] = "@{pipeline().RunId}",
                    [ErrorTriage.RestartedAfterField] = $"@{{activity('{TriageErrorsActivity}').error.message}}",
                }, ErrorsRetryIntervalSeconds);

            // Beside the triage: each schedule's first run that failed this quarter hour is rerun once, whole, since a secret read before the failure is not kept for it.
            // decision-the-errors-pipeline-reruns-a-scheduled-run-once
            WriteManagedIdentityPost(writer, ReadFailedRunsActivity, null, SucceededCondition, queryRunsUrl, errors.ManagementResource, errors.HttpRequestTimeout,
                errors.References.ActivityTimeout, 0, new JsonObject
                {
                    ["lastUpdatedAfter"] = $"@{{addMinutes(pipeline().TriggerTime, -{ErrorsWindowMinutes})}}",
                    ["lastUpdatedBefore"] = "@{pipeline().TriggerTime}",
                    ["filters"] = new JsonArray(new JsonObject { ["operand"] = "Status", ["operator"] = "Equals", ["values"] = new JsonArray("Failed") }),
                });

            WriteFilter(writer, KeepFirstScheduledRunsActivity, FirstScheduledRunCondition);

            writer.WriteStartObject();
            writer.WriteString("name", RerunEachActivity);
            writer.WriteString("type", ForEachActivityType);
            WriteDependsOn(writer, KeepFirstScheduledRunsActivity, SucceededCondition);
            writer.WriteStartObject("typeProperties");
            writer.WriteBoolean("isSequential", true);
            WriteExpression(writer, "items", $"@activity('{KeepFirstScheduledRunsActivity}').output.Value");
            writer.WriteStartArray("activities");
            WriteManagedIdentityPost(writer, RerunFailedRunActivity, null, SucceededCondition, rerunUrl, errors.ManagementResource, errors.HttpRequestTimeout,
                errors.References.ActivityTimeout, 0, new JsonObject());
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();

            // A rerun that failed too is told to triage_errors, which reads Logs alone and would never see it.
            WriteFilter(writer, KeepFailedRerunsActivity, FailedRerunCondition);
            writer.WriteStartObject();
            writer.WriteString("name", TellEachFailedRerunActivity);
            writer.WriteString("type", ForEachActivityType);
            WriteDependsOn(writer, KeepFailedRerunsActivity, SucceededCondition);
            writer.WriteStartObject("typeProperties");
            writer.WriteBoolean("isSequential", true);
            WriteExpression(writer, "items", $"@activity('{KeepFailedRerunsActivity}').output.Value");
            writer.WriteStartArray("activities");
            WriteManagedIdentityPost(writer, PutFailedRerunActivity, null, SucceededCondition, errors.TriageUrl, errors.AuthenticationResource, errors.HttpRequestTimeout,
                errors.References.ActivityTimeout, 0, new JsonObject
                {
                    ["pipelineRunId"] = "@{pipeline().RunId}",
                    [ErrorTriage.FailedRerunField] = "@{item().pipelineName}",
                    [ErrorTriage.FailedRerunReasonField] = "@{item().message}",
                });
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();

            writer.WriteEndArray();
            writer.WriteNumber("concurrency", LookingConcurrency);            writer.WriteEndObject();
        });
    }

    private static void WriteFilter(Utf8JsonWriter writer, string name, string condition)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", FilterActivityType);
        WriteDependsOn(writer, ReadFailedRunsActivity, SucceededCondition);
        writer.WriteStartObject("typeProperties");
        WriteExpression(writer, "items", $"@activity('{ReadFailedRunsActivity}').output.value");
        WriteExpression(writer, "condition", condition);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    // The trigger's interval, so each failed run falls in one quarter hour's window and is read once.
    public const int ErrorsWindowMinutes = 15;

    // The original run a schedule started, by its trigger or through the five-minute clock, that no rerun has followed yet, and not this pipeline's own.
    public const string FirstScheduledRunCondition =
        "@and(and(equals(item().runId, item().runGroupId), item().isLatest), and(or(equals(item().invokedBy.invokedByType, 'ScheduleTrigger'), endsWith(coalesce(item().invokedBy?.pipelineName, ''), 'pipeline_wake')), not(equals(item().pipelineName, pipeline().Pipeline))))";

    // A rerun, never a child of one, since its parent fails with it and is told once.
    public const string FailedRerunCondition =
        "@and(not(equals(item().runId, item().runGroupId)), and(empty(coalesce(item().invokedBy?.pipelineRunId, '')), not(equals(item().pipelineName, pipeline().Pipeline))))";

    private static void WriteExpression(Utf8JsonWriter writer, string property, string expression)
    {
        writer.WriteStartObject(property);
        writer.WriteString("value", expression);
        writer.WriteString("type", "Expression");
        writer.WriteEndObject();
    }

    public const int ErrorsRetryAfterRestart = 2;
    public const int ErrorsRetryIntervalSeconds = 60;

    private static void WriteManagedIdentityPost(
        Utf8JsonWriter writer, string name, string? dependsOn, string condition, string url, string resource, string httpRequestTimeout, string activityTimeout, int retry, JsonObject body,
        int retryIntervalSeconds = LogWriteRetryIntervalSeconds, IReadOnlyDictionary<string, string>? headers = null)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", WebActivityType);
        WriteDependsOn(writer, dependsOn, condition);
        WritePolicy(writer, activityTimeout, retry, retryIntervalSeconds: retryIntervalSeconds);
        writer.WriteStartObject("typeProperties");
        writer.WriteString("method", "POST");
        writer.WriteString("url", url);
        writer.WriteString("httpRequestTimeout", httpRequestTimeout);
        writer.WriteStartObject("headers");
        writer.WriteString("Content-Type", "application/json");
        foreach (var (header, value) in headers ?? new Dictionary<string, string>())
            writer.WriteString(header, value);
        writer.WriteEndObject();
        writer.WritePropertyName("body");
        body.WriteTo(writer);
        writer.WriteStartObject("authentication");
        writer.WriteString("type", ManagedIdentityAuthenticationType);
        writer.WriteString("resource", resource);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    // A job that is one POST to a function in the function app as the factory's identity, which Easy Auth accepts by the caller role.
    private static string BuildFunctionCallContent(
        string job, string description, string activityName, string url, string authenticationResource, string httpRequestTimeout, string activityTimeout, JsonObject body, int concurrency = 1)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _))
            throw new InvalidOperationException($"The {job} pipeline cannot be built: the function's address is not an absolute URL, so no call could reach it.");
        if (string.IsNullOrWhiteSpace(authenticationResource))
            throw new InvalidOperationException($"The {job} pipeline cannot be built: no token audience was resolved for the function app, so App Service authentication would refuse the call.");

        return Write(writer =>
        {
            writer.WriteStartObject("properties");
            writer.WriteString("description", description);
            writer.WriteStartArray("activities");

            writer.WriteStartObject();
            writer.WriteString("name", activityName);
            writer.WriteString("type", WebActivityType);
            WriteDependsOn(writer, null, SucceededCondition);
            WritePolicy(writer, activityTimeout, 0);
            writer.WriteStartObject("typeProperties");
            writer.WriteString("method", "POST");
            writer.WriteString("url", url);
            writer.WriteString("httpRequestTimeout", httpRequestTimeout);
            writer.WriteStartObject("headers");
            writer.WriteString("Content-Type", "application/json");
            writer.WriteEndObject();
            writer.WritePropertyName("body");
            body.WriteTo(writer);
            writer.WriteStartObject("authentication");
            writer.WriteString("type", ManagedIdentityAuthenticationType);
            writer.WriteString("resource", authenticationResource);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();

            writer.WriteEndArray();
            writer.WriteNumber("concurrency", concurrency);
            writer.WriteEndObject();
        });
    }

    // A trial as a job: evaluate-start-trial until it is ready, then evaluate-run-step does one step per call and says how long to wait before the next; the loop ends when it says done.
    // decision-a-test-run-is-a-data-factory-job-advancing-one-step-at-a-time
    public static string BuildTrialContent(DataFactoryTrialSettings trial)
    {
        ArgumentNullException.ThrowIfNull(trial);

        if (string.IsNullOrWhiteSpace(trial.RunStepUrl) || !Uri.TryCreate(trial.RunStepUrl, UriKind.Absolute, out _))
            throw new InvalidOperationException(
                "The trial pipeline cannot be built: evaluate-run-step's address is not an absolute URL, so every step would fail on an unresolvable address.");

        if (string.IsNullOrWhiteSpace(trial.StartUrl) || !Uri.TryCreate(trial.StartUrl, UriKind.Absolute, out _))
            throw new InvalidOperationException(
                "The trial pipeline cannot be built: evaluate-start-trial's address is not an absolute URL, so no trial could start.");

        if (string.IsNullOrWhiteSpace(trial.AuthenticationResource))
            throw new InvalidOperationException(
                "The trial pipeline cannot be built: no token audience was resolved for the trial's functions, so App Service authentication would refuse every step.");

        string advanced = $"activity('{RunStepActivity}').output.output";
        string started = $"activity('{StartTrialActivity}').output.output";

        return Write(writer =>
        {
            writer.WriteStartObject("properties");
            writer.WriteString("description", trial.Description);
            writer.WriteStartArray("activities");

            WriteSetVariable(writer, StartWithTrialActivity, TrialIdVariable, $"@pipeline().parameters.{TrialPipelineParameters.TrialId}");

            // A failed start call fails this loop, so the advance loop never runs and the activities after the advance loop record why.
            writer.WriteStartObject();
            writer.WriteString("name", StartUntilReadyActivity);
            writer.WriteString("type", UntilActivityType);
            WriteDependsOn(writer, StartWithTrialActivity, SucceededCondition);
            writer.WriteStartObject("typeProperties");
            writer.WriteStartObject("expression");
            writer.WriteString("value", $"@variables('{ReadyVariable}')");
            writer.WriteString("type", "Expression");
            writer.WriteEndObject();
            writer.WriteString("timeout", TrialLoopTimeout);
            writer.WriteStartArray("activities");
            WriteTrialCall(writer, StartTrialActivity, trial.StartUrl, trial);
            WriteSetVariableExpression(writer, NoteReadyActivity, StartTrialActivity, SucceededCondition, ReadyVariable, $"@or(bool({started}.ready), bool({started}.done))");
            WriteWait(writer, WaitTurnActivity, NoteReadyActivity, $"@max(1, mul(int({started}.waitMinutes), 60))");
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();

            writer.WriteStartObject();
            writer.WriteString("name", RunUntilDoneActivity);
            writer.WriteString("type", UntilActivityType);
            WriteDependsOn(writer, StartUntilReadyActivity, SucceededCondition);
            writer.WriteStartObject("typeProperties");
            writer.WriteStartObject("expression");
            writer.WriteString("value", $"@variables('{DoneVariable}')");
            writer.WriteString("type", "Expression");
            writer.WriteEndObject();
            writer.WriteString("timeout", TrialLoopTimeout);
            writer.WriteStartArray("activities");

            WriteTrialCall(writer, RunStepActivity, trial.RunStepUrl, trial);
            WriteSetVariableExpression(writer, NoteDoneActivity, RunStepActivity, SucceededCondition, DoneVariable, $"@bool({advanced}.done)");
            WriteSetVariableExpression(writer, NoteNextTrialActivity, NoteDoneActivity, SucceededCondition, TrialIdVariable, $"@string({advanced}.{TrialPipelineParameters.TrialId})");
            WriteWait(writer, WaitNextStepActivity, NoteNextTrialActivity, $"@max(1, mul(int({advanced}.waitMinutes), 60))");
            WriteSetVariableExpression(writer, NoteStepFailedActivity, RunStepActivity, FailedCondition, StepFailureVariable, $"@string(activity('{RunStepActivity}').error.message)");
            WriteSetVariableExpression(writer, StopAfterFailedStepActivity, NoteStepFailedActivity, SucceededCondition, DoneVariable, "@true");

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();

            // Completed, so a loop that timed out is judged here too: the trial is marked failed in Trials and the pipeline fails by name.
            WriteIfCondition(writer, CheckStoppedShortActivity, RunUntilDoneActivity,
                $"@or(not(empty(variables('{StepFailureVariable}'))), not(variables('{DoneVariable}')))",
                inner =>
                {
                    WriteCommand(inner, RecordTrialFailedActivity, trial.RecordTrialFailedCommand, trial.References, null, SucceededCondition);
                    WriteFail(inner, FailTrialActivity, RecordTrialFailedActivity, CompletedCondition,
                        $"Trial @{{variables('{TrialIdVariable}')}} stopped before it was done: @{{if(empty(variables('{StepFailureVariable}')), 'the loop ended without evaluate-run-step saying done', variables('{StepFailureVariable}'))}}. Resume it from the Evaluations tab.",
                        TrialFailedError);
                },
                _ => { },
                CompletedCondition);

            // Written last so the activity types read in the order the declaration gives; they run on the start loop's failure, whatever their place.
            WriteCommand(writer, RecordUnstartedFailedActivity, trial.RecordTrialFailedCommand, trial.References, StartUntilReadyActivity, FailedCondition);
            WriteFail(writer, FailUnstartedActivity, RecordUnstartedFailedActivity, CompletedCondition,
                $"Trial @{{variables('{TrialIdVariable}')}} could not be started: evaluate-start-trial failed; the factory's monitor shows its error. Resume it from the Evaluations tab.",
                TrialUnstartedError);

            writer.WriteEndArray();

            writer.WriteStartObject("parameters");
            WriteStringParameter(writer, TrialPipelineParameters.TrialId, string.Empty);
            WriteStringParameter(writer, TrialPipelineParameters.EvaluationId, string.Empty);
            WriteIntParameter(writer, TrialPipelineParameters.EvaluationVersion, 0);
            writer.WriteEndObject();

            writer.WriteStartObject("variables");
            WriteVariable(writer, TrialIdVariable, "String", null);
            WriteVariable(writer, DoneVariable, "Boolean", false);
            WriteVariable(writer, ReadyVariable, "Boolean", false);
            WriteVariable(writer, StepFailureVariable, "String", null);
            writer.WriteEndObject();

            writer.WriteEndObject();
        });
    }

    // Retry is zero: a retried call could play a turn twice, and a call that never answered leaves its step started, which the next advance runs again as a new attempt.
    private static void WriteTrialCall(Utf8JsonWriter writer, string name, string url, DataFactoryTrialSettings trial)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", WebActivityType);
        WriteDependsOn(writer, null, SucceededCondition);
        WritePolicy(writer, trial.References.ActivityTimeout, 0);

        writer.WriteStartObject("typeProperties");
        writer.WriteString("method", "POST");
        writer.WriteString("url", url);
        writer.WriteString("httpRequestTimeout", trial.HttpRequestTimeout);

        writer.WriteStartObject("headers");
        writer.WriteString("Content-Type", "application/json");
        writer.WriteEndObject();

        writer.WriteStartObject("body");
        writer.WriteString(TrialPipelineParameters.TrialId, $"@{{variables('{TrialIdVariable}')}}");
        writer.WriteString(TrialPipelineParameters.EvaluationId, $"@{{pipeline().parameters.{TrialPipelineParameters.EvaluationId}}}");
        writer.WriteString(TrialPipelineParameters.EvaluationVersion, $"@{{pipeline().parameters.{TrialPipelineParameters.EvaluationVersion}}}");
        writer.WriteString("pipelineRunId", "@{pipeline().RunId}");
        writer.WriteEndObject();

        writer.WriteStartObject("authentication");
        writer.WriteString("type", ManagedIdentityAuthenticationType);
        writer.WriteString("resource", trial.AuthenticationResource);
        writer.WriteEndObject();

        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteSetVariableExpression(Utf8JsonWriter writer, string name, string dependsOn, string condition, string variableName, string expression)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", SetVariableActivityType);
        WriteDependsOn(writer, dependsOn, condition);

        writer.WriteStartObject("typeProperties");
        writer.WriteString("variableName", variableName);
        writer.WriteStartObject("value");
        writer.WriteString("value", expression);
        writer.WriteString("type", "Expression");
        writer.WriteEndObject();
        writer.WriteEndObject();

        writer.WriteEndObject();
    }

    private static void WriteWait(Utf8JsonWriter writer, string name, string dependsOn, string secondsExpression)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", WaitActivityType);
        WriteDependsOn(writer, dependsOn, SucceededCondition);

        writer.WriteStartObject("typeProperties");
        writer.WriteStartObject("waitTimeInSeconds");
        writer.WriteString("value", secondsExpression);
        writer.WriteString("type", "Expression");
        writer.WriteEndObject();
        writer.WriteEndObject();

        writer.WriteEndObject();
    }

    private static void WriteVariable(Utf8JsonWriter writer, string name, string type, bool? defaultValue)
    {
        writer.WriteStartObject(name);
        writer.WriteString("type", type);
        if (defaultValue is bool value)
            writer.WriteBoolean("defaultValue", value);
        writer.WriteEndObject();
    }

    // Daily pre-tax cost for the window, by resource and meter; the response's columns say where each value is.
    private static void WriteAzureCostQuery(Utf8JsonWriter writer)
    {
        writer.WriteStartObject("body");
        writer.WriteString("type", "ActualCost");
        writer.WriteString("timeframe", "Custom");

        writer.WriteStartObject("timePeriod");
        writer.WriteString("from", $"@{{{CostCaptureCommands.WindowStartExpression}}}");
        writer.WriteString("to", $"@{{{CostCaptureCommands.AzureWindowLastSecondExpression}}}");
        writer.WriteEndObject();

        writer.WriteStartObject("dataset");
        writer.WriteString("granularity", "Daily");

        writer.WriteStartObject("aggregation");
        writer.WriteStartObject("cost");
        writer.WriteString("name", "PreTaxCost");
        writer.WriteString("function", "Sum");
        writer.WriteEndObject();
        writer.WriteEndObject();

        writer.WriteStartArray("grouping");
        foreach (string dimension in new[] { "ResourceId", "MeterSubCategory" })
        {
            writer.WriteStartObject();
            writer.WriteString("type", "Dimension");
            writer.WriteString("name", dimension);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();

        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    // Only a cost read is tried again; any other refused call is read again in full by tomorrow's run, whose window covers today's.
    private static void WriteWebCall(
        Utf8JsonWriter writer,
        string name,
        string? dependsOn,
        string method,
        string url,
        IReadOnlyList<(string Name, string Value)> headers,
        Action<Utf8JsonWriter>? body,
        string? managedIdentityResource,
        bool secureInput,
        bool secureOutput,
        DataFactoryCostsSettings costs,
        int retry = 0,
        string condition = SucceededCondition)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", WebActivityType);
        WriteDependsOn(writer, dependsOn, condition);
        WritePolicy(writer, costs.References.ActivityTimeout, retry, secureInput, secureOutput, CostReadRetryIntervalSeconds);

        writer.WriteStartObject("typeProperties");
        writer.WriteString("method", method);
        writer.WriteString("url", url);
        writer.WriteString("httpRequestTimeout", costs.HttpRequestTimeout);

        writer.WriteStartObject("headers");
        foreach (var (header, value) in headers)
            writer.WriteString(header, value);
        writer.WriteEndObject();

        body?.Invoke(writer);

        if (managedIdentityResource is not null)
        {
            writer.WriteStartObject("authentication");
            writer.WriteString("type", ManagedIdentityAuthenticationType);
            writer.WriteString("resource", managedIdentityResource);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteIfCondition(
        Utf8JsonWriter writer,
        string name,
        string dependsOn,
        string expression,
        Action<Utf8JsonWriter> ifTrue,
        Action<Utf8JsonWriter> ifFalse,
        string condition = SucceededCondition)
        => WriteIfCondition(writer, name, [dependsOn], expression, ifTrue, ifFalse, condition);

    private static void WriteIfCondition(
        Utf8JsonWriter writer,
        string name,
        string[] dependsOn,
        string expression,
        Action<Utf8JsonWriter> ifTrue,
        Action<Utf8JsonWriter> ifFalse,
        string condition = SucceededCondition)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", ConditionActivityType);
        writer.WriteStartArray("dependsOn");
        foreach (string activity in dependsOn)
        {
            writer.WriteStartObject();
            writer.WriteString("activity", activity);
            writer.WriteStartArray("dependencyConditions");
            writer.WriteStringValue(condition);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();

        writer.WriteStartObject("typeProperties");

        writer.WriteStartObject("expression");
        writer.WriteString("value", expression);
        writer.WriteString("type", "Expression");
        writer.WriteEndObject();

        writer.WriteStartArray("ifTrueActivities");
        ifTrue(writer);
        writer.WriteEndArray();

        writer.WriteStartArray("ifFalseActivities");
        ifFalse(writer);
        writer.WriteEndArray();

        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteFail(Utf8JsonWriter writer, string name, string? dependsOn, string condition, string message, string errorCode)
        => WriteFail(writer, name, dependsOn is null ? [] : [(dependsOn, condition)], message, errorCode);

    private static void WriteFail(Utf8JsonWriter writer, string name, (string Activity, string Condition)[] dependsOn, string message, string errorCode)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", FailActivityType);
        WriteDependsOn(writer, dependsOn);

        writer.WriteStartObject("typeProperties");
        writer.WriteString("message", message);
        writer.WriteString("errorCode", errorCode);
        writer.WriteEndObject();

        writer.WriteEndObject();
    }

    private static void WriteSetVariable(Utf8JsonWriter writer, string name, string variableName, string value, string? dependsOn = null, string condition = SucceededCondition)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", SetVariableActivityType);
        WriteDependsOn(writer, dependsOn, condition);

        writer.WriteStartObject("typeProperties");
        writer.WriteString("variableName", variableName);
        writer.WriteString("value", value);
        writer.WriteEndObject();

        writer.WriteEndObject();
    }

    private static void WriteIntParameter(Utf8JsonWriter writer, string name, int defaultValue)
    {
        writer.WriteStartObject(name);
        writer.WriteString("type", "Int");
        writer.WriteNumber("defaultValue", defaultValue);
        writer.WriteEndObject();
    }

    private static string Write(Action<Utf8JsonWriter> body)
    {
        var buffer = new System.IO.MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteStringParameter(Utf8JsonWriter writer, string name, string defaultValue)
    {
        writer.WriteStartObject(name);
        writer.WriteString("type", "String");
        writer.WriteString("defaultValue", defaultValue);
        writer.WriteEndObject();
    }

    private static void WriteCommand(
        Utf8JsonWriter writer,
        string name,
        string command,
        DataFactoryReferences references,
        string? dependsOn,
        string condition)
    {
        writer.WriteStartObject();
        writer.WriteString("name", name);
        writer.WriteString("type", CommandActivityType);
        WriteDependsOn(writer, dependsOn, condition);
        WritePolicy(writer, references.ActivityTimeout, RetryFor(command));

        writer.WriteStartObject("linkedServiceName");
        writer.WriteString("referenceName", references.LinkedServiceName);
        writer.WriteString("type", LinkedServiceReferenceType);
        writer.WriteEndObject();

        writer.WriteStartObject("typeProperties");
        writer.WriteString("command", command);
        writer.WriteString("commandTimeout", references.CommandTimeout);
        writer.WriteEndObject();

        writer.WriteEndObject();
    }

    private static void WriteDependsOn(Utf8JsonWriter writer, string? activity, string condition)
        => WriteDependsOn(writer, string.IsNullOrEmpty(activity) ? [] : [(activity, condition)]);

    private static void WriteDependsOn(Utf8JsonWriter writer, (string Activity, string Condition)[] dependsOn)
    {
        writer.WriteStartArray("dependsOn");

        foreach (var (activity, condition) in dependsOn)
        {
            writer.WriteStartObject();
            writer.WriteString("activity", activity);
            writer.WriteStartArray("dependencyConditions");
            writer.WriteStringValue(condition);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    // Retry is zero for a call that can answer differently for the same row, because both answers would reach the table; a log write is the same row every time.
    // Secure input and output keep a value out of the factory's run history; the next activity still reads it.
    private static void WritePolicy(Utf8JsonWriter writer, string timeout, int retry, bool secureInput = false, bool secureOutput = false, int retryIntervalSeconds = LogWriteRetryIntervalSeconds)
    {
        writer.WriteStartObject("policy");
        writer.WriteString("timeout", timeout);
        writer.WriteNumber("retry", retry);
        writer.WriteNumber("retryIntervalInSeconds", retryIntervalSeconds);
        writer.WriteBoolean("secureOutput", secureOutput);
        writer.WriteBoolean("secureInput", secureInput);
        writer.WriteEndObject();
    }

    // A write to Logs or the queue is throttled by the cluster's one ingestion slot when another write holds it, and is whole or nothing, so it tries again
    // a little later; written twice, a queue item's run row says the same thing twice.
    // A cost append is the answer already read, and a throttled one loaded nothing; two run side by side where Data Explorer takes one at a time.
    // platform-a-throttled-data-explorer-command-is-stopped-not-queued
    private static readonly string[] RetriedTables = [EveTables.Logs, EveTables.QueueItems, EveTables.AzureCosts, EveTables.AnthropicCosts];

    private static int RetryFor(string command)
        => RetriedTables.Any(table => command.Contains(table, StringComparison.Ordinal)) ? LogWriteRetryCount : 0;

    // ---- reading a definition back ------------------------------------------------------------------

    // The definition's activities, nested ones included depth-first; empty for no activities or unreadable content, which callers tell apart by whether content was there.
    public static IReadOnlyList<DataFactoryActivity> ActivitiesIn(string? content)
    {
        using var document = Activities(content);

        if (document is null)
            return Array.Empty<DataFactoryActivity>();

        var flattened = new List<DataFactoryActivity>();
        Flatten(document.RootElement.GetProperty("properties").GetProperty("activities"), flattened);
        return flattened;
    }

    // The published definition and the trigger read side by side, because only the trigger says whether anything will run the pipeline.
    public static IReadOnlyDictionary<string, string?> Observe(string? published, DataFactoryTrigger? trigger)
    {
        var activities = ActivitiesIn(published);
        bool any = activities.Count > 0;

        var commands = activities.Where(activity => activity.Type == CommandActivityType).ToArray();
        var calls = activities.Where(activity => activity.Type == WebActivityType).ToArray();

        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            // In run order with nesting flattened, because a count cannot say whether the right activity is there.
            ["activity.names"] = any
                ? string.Join(", ", activities.Select(activity => string.IsNullOrWhiteSpace(activity.Name) ? "(unnamed)" : activity.Name))
                : null,

            ["activity.type"] = any
                ? string.Join(", ", activities.Select(activity => string.IsNullOrWhiteSpace(activity.Type) ? "(untyped)" : activity.Type).Distinct(StringComparer.Ordinal))
                : null,

            // The one linked service every Kusto command names, or "missing" when any names none: a blank reference fails at the first command.
            ["activity.linkedService"] = Referenced(commands),

            // How the pipeline's web calls sign in; null when it makes none.
            ["activity.authentication"] = calls.Length == 0
                ? null
                : string.Join(", ", calls.Select(call => call.Authentication ?? "none").Distinct(StringComparer.Ordinal)),

            ["trigger.type"] = trigger?.Type,
            ["trigger.frequency"] = trigger?.Frequency,
            ["trigger.interval"] = trigger?.Interval?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["trigger.timeZone"] = trigger?.TimeZone,
            ["trigger.pipeline"] = trigger?.PipelineName
        };
    }

    private static string? Referenced(IReadOnlyList<DataFactoryActivity> activities)
    {
        if (activities.Count == 0)
            return null;

        if (activities.Any(activity => string.IsNullOrWhiteSpace(activity.Reference)))
            return "missing";

        return string.Join(", ", activities.Select(activity => activity.Reference!).Distinct(StringComparer.Ordinal));
    }

    // True when everything the built definition says is also in the deployed one; the factory adds defaults of its own, so equality would never hold.
    public static bool Covers(string? deployed, string? built)
    {
        if (deployed is null || built is null)
            return false;

        try
        {
            using var actual = JsonDocument.Parse(deployed);
            using var expected = JsonDocument.Parse(built);

            return actual.RootElement.TryGetProperty("properties", out var actualProperties)
                && expected.RootElement.TryGetProperty("properties", out var expectedProperties)
                && Contains(actualProperties, expectedProperties);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool Contains(JsonElement actual, JsonElement expected)
    {
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                return actual.ValueKind == JsonValueKind.Object
                    && expected.EnumerateObject().All(property =>
                        actual.TryGetProperty(property.Name, out var found) && Contains(found, property.Value));

            // Same length and order: activity order is run order, and a removed activity must read as a change.
            case JsonValueKind.Array:
                return actual.ValueKind == JsonValueKind.Array
                    && actual.GetArrayLength() == expected.GetArrayLength()
                    && actual.EnumerateArray().Zip(expected.EnumerateArray()).All(pair => Contains(pair.First, pair.Second));

            case JsonValueKind.String:
                return actual.ValueKind == JsonValueKind.String && string.Equals(actual.GetString(), expected.GetString(), StringComparison.Ordinal);

            case JsonValueKind.Number:
                return actual.ValueKind == JsonValueKind.Number && actual.GetDecimal() == expected.GetDecimal();

            default:
                return actual.ValueKind == expected.ValueKind;
        }
    }

    private static JsonDocument? Activities(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;

        try
        {
            var document = JsonDocument.Parse(content);

            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("properties", out var properties)
                && properties.ValueKind == JsonValueKind.Object
                && properties.TryGetProperty("activities", out var activities)
                && activities.ValueKind == JsonValueKind.Array)
                return document;

            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Flatten(JsonElement activities, List<DataFactoryActivity> into)
    {
        foreach (var activity in activities.EnumerateArray())
        {
            string? type = Text(activity, "type");
            JsonElement typeProperties = activity.TryGetProperty("typeProperties", out var found) && found.ValueKind == JsonValueKind.Object
                ? found
                : default;

            into.Add(new DataFactoryActivity(
                Text(activity, "name"),
                type,
                Reference(activity, typeProperties, type),
                type == WebActivityType ? Nested(typeProperties, "authentication", "type") : null,
                type == LookupActivityType ? Nested(typeProperties, "source", "type") : null));

            if (typeProperties.ValueKind != JsonValueKind.Object)
                continue;

            foreach (string branch in new[] { "ifTrueActivities", "ifFalseActivities", "activities" })
            {
                if (typeProperties.TryGetProperty(branch, out var children) && children.ValueKind == JsonValueKind.Array)
                    Flatten(children, into);
            }
        }
    }

    // A command names its linked service on the activity and a Lookup its dataset inside typeProperties.
    private static string? Reference(JsonElement activity, JsonElement typeProperties, string? type)
        => type switch
        {
            CommandActivityType => Nested(activity, "linkedServiceName", "referenceName"),
            LookupActivityType => Nested(typeProperties, "dataset", "referenceName"),
            ExecutePipelineActivityType => Nested(typeProperties, "pipeline", "referenceName"),
            _ => null
        };

    private static string? Nested(JsonElement parent, string objectName, string propertyName)
        => parent.ValueKind == JsonValueKind.Object
           && parent.TryGetProperty(objectName, out var child)
           && child.ValueKind == JsonValueKind.Object
            ? Text(child, propertyName)
            : null;

    private static string? Text(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

// What the pipelines address in the factory, and the timeouts every activity of theirs carries.
public sealed record DataFactoryReferences(
    string LinkedServiceName,
    string DatasetName,
    string SourceType,
    string QueryTimeout,
    string CommandTimeout,
    string ActivityTimeout);

// Everything the costs pipeline needs: where each branch reads, as which identity, and the two appends.
public sealed record DataFactoryCostsSettings(
    DataFactoryReferences References,
    string Description,
    string CostQueryUrl,
    string ManagementResource,
    string AdminKeySecretName,
    string AdminKeySecretUrl,
    string KeyVaultResource,
    string AnthropicCostReportUrl,
    string AnthropicVersion,
    string HttpRequestTimeout,
    string AppendAzureCostsCommand,
    string AppendAnthropicCostsCommand,
    int DefaultWindowDays,
    IReadOnlyList<DataFactoryTestCopyCosts> TestCopies);

// One test copy's group, read after the instance's own and tried once more. A read refused both times, as until its grant is made, is told to Logs
// and skipped rather than failing the run.
public sealed record DataFactoryTestCopyCosts(string? Name, string CostQueryUrl)
{
    private string Short => Name ?? "test copy";

    // The first copy goes unnamed, as its activities did before there was another, so its pipeline is not written again for nothing.
    public string Copy => Name ?? "the test copy";

    public string ReadActivity => $"Read Azure costs of {Copy}";
    public string CheckActivity => $"Check {Short} costs fit one page";
    public string AppendActivity => $"Append {Short} costs";
    public string FailActivity => $"Fail on more {Short} cost pages";
    public string SkipActivity => $"Skip {Short} costs it cannot read";
    public string TellSkippedCommand => CostCaptureCommands.TellSkippedCosts(EveTables.Logs, SkipActivity, ReadActivity,
        $"The Azure costs of {Copy} were not read, so the Cost page leaves them out this run. If it says so each night, the factory lacks Cost Management Reader on its group, which the person row {GrantRow} grants.");
    public string AppendCommand => CostCaptureCommands.AppendAzureCosts(EveTables.AzureCosts, ReadActivity);
    public string GrantRow => $"{(Name is null ? "Test" : char.ToUpperInvariant(Name[0]) + Name[1..])} Deploy Role Assignment Data Factory Resource Group";

    // In run order, a check's two outcomes after it, as the manifest declares them.
    public IReadOnlyList<string> Activities => [ReadActivity, CheckActivity, AppendActivity, FailActivity, SkipActivity];
}

// Everything the trial pipeline needs: where evaluate-run-step answers, the audience its token is for, and the command that marks a trial failed when the loop stops short.
public sealed record DataFactoryTrialSettings(
    DataFactoryReferences References,
    string Description,
    string RunStepUrl,
    string AuthenticationResource,
    string HttpRequestTimeout,
    string RecordTrialFailedCommand,
    string StartUrl);

// The wake job: the one call that starts Data Explorer when it has stopped itself and runs what waits, told which repository a manager reads.
public sealed record DataFactoryWakeSettings(
    DataFactoryReferences References,
    string Description,
    string RunUrl,
    string AuthenticationResource,
    string HttpRequestTimeout,
    string ErrorsPipeline,
    string MedallionPipeline,
    bool MedallionPaused,
    string Repository = "",
    // False on a test copy, whose queue is a copy too, and where the deploy was given no repository.
    bool PutsApprovedLive = false,
    string DispatchUrl = "",
    string TokenSecretUrl = "",
    string KeyVaultResource = "",
    string Branch = "");

// The errors job: the call that puts each cause of Logs' errors on one queue item, every fifteen minutes, the function app it restarts when that call fails,
// and the factory whose failed scheduled runs it reruns once.
public sealed record DataFactoryErrorsSettings(
    DataFactoryReferences References,
    string Description,
    string TriageUrl,
    string AuthenticationResource,
    string HttpRequestTimeout,
    string FunctionAppArmId,
    string ManagementResource,
    string FactoryArmId);

// The nightly redo job: the call that summarizes again the turns an older rule summarized, at most Most a night.
public sealed record DataFactoryRedoSettings(
    DataFactoryReferences References,
    string Description,
    string RedoUrl,
    string AuthenticationResource,
    string HttpRequestTimeout,
    int Most);

// The medallion job: the call that rechunks and distills every person's memory.
public sealed record DataFactoryMedallionSettings(
    DataFactoryReferences References,
    string Description,
    string McpUrl,
    string Tool,
    string AuthenticationResource,
    string HttpRequestTimeout);

// The ask: one question to enrich_prompt after each deploy, as a made-up person with no memory of their own.
public sealed record DataFactoryAskSettings(
    DataFactoryReferences References,
    string Description,
    string EnrichUrl,
    string AuthenticationResource,
    string HttpRequestTimeout,
    string UserId,
    string Prompt);

// The one nightly schedule's pipeline: the names of the job pipelines it runs, and whether the redo is left out while paused.
public sealed record DataFactoryNightlySettings(
    DataFactoryReferences References,
    string Description,
    string CostsPipeline,
    string RedoPipeline,
    string DeployPipeline,
    bool RedoPaused = false);

// The nightly deploy job: the GitHub token read from the vault as the factory, then deploy eve's workflow started on main with it.
public sealed record DataFactoryDeploySettings(
    DataFactoryReferences References,
    string Description,
    string TokenSecretUrl,
    string KeyVaultResource,
    string DispatchUrl,
    string Branch,
    string HttpRequestTimeout);

// One activity as a definition declares it. Reference is the linked service, dataset or pipeline it names, by activity type.
public sealed record DataFactoryActivity(string? Name, string? Type, string? Reference, string? Authentication, string? SourceType);

// One activity of one run as the factory reports it, with its error message when it failed and what it answered, as JSON, when it did.
public sealed record DataFactoryActivityRun(string Name, string Status, string? Error, string? Output = null);

// A schedule trigger as the factory reports it; Interval is null when the recurrence carries none, which compares as unset rather than zero.
public sealed record DataFactoryTrigger(
    string? RuntimeState,
    string? Type,
    string? Frequency,
    int? Interval,
    string? TimeZone,
    string? StartTime,
    string? PipelineName,
    string? Description = null,
    string? EndTime = null)
{
    public const string Started = "Started";
    public const string Stopped = "Stopped";

    public bool IsStarted => string.Equals(RuntimeState, Started, StringComparison.OrdinalIgnoreCase);

    // Null when the body is not a trigger this can read, so an unreadable answer is never mistaken for a stopped trigger.
    public static DataFactoryTrigger? Parse(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        try
        {
            using var document = JsonDocument.Parse(body);

            if (!document.RootElement.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
                return null;

            JsonElement recurrence = properties.TryGetProperty("typeProperties", out var typeProperties)
                && typeProperties.ValueKind == JsonValueKind.Object
                && typeProperties.TryGetProperty("recurrence", out var found)
                && found.ValueKind == JsonValueKind.Object
                    ? found
                    : default;

            string? pipeline = null;

            if (properties.TryGetProperty("pipelines", out var pipelines) && pipelines.ValueKind == JsonValueKind.Array)
            {
                pipeline = string.Join(", ", pipelines.EnumerateArray()
                    .Select(entry => entry.TryGetProperty("pipelineReference", out var reference) && reference.ValueKind == JsonValueKind.Object
                        ? Text(reference, "referenceName")
                        : null)
                    .Where(name => !string.IsNullOrWhiteSpace(name)));

                if (pipeline.Length == 0)
                    pipeline = null;
            }

            return new DataFactoryTrigger(
                Text(properties, "runtimeState"),
                Text(properties, "type"),
                Text(recurrence, "frequency"),
                recurrence.ValueKind == JsonValueKind.Object && recurrence.TryGetProperty("interval", out var interval) && interval.ValueKind == JsonValueKind.Number
                    ? interval.GetInt32()
                    : null,
                Text(recurrence, "timeZone"),
                Text(recurrence, "startTime"),
                pipeline,
                Text(properties, "description"),
                Text(recurrence, "endTime"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string Describe()
        => $"{RuntimeState ?? "state unknown"}/{Type}/{Frequency} every {Interval?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}/{TimeZone}";

    private static string? Text(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
