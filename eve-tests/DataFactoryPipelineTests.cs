using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Threading;
using System;
using Azure.Core;
using Xunit;
using maas.Data;
using maas.Deploy;
using maas.Functions;

namespace maas.Tests;

// A page's order ends in columns that tell any two rows apart, so rows of one turn keep their places between pages.
public sealed class ChunkPageOrderTests
{
    [Theory]
    [InlineData("")]
    [InlineData(ChunkTiers.MostSaid)]
    public void EveryPageOrderEndsInColumnsThatTellRowsApart(string sort)
    {
        string query = ChunkTiers.PageQuery(0, 50, "", ChunkTiers.Everyone, sort);

        Assert.Contains("LastTurn desc, Tier asc, tostring(SourceTurnIds[0]) asc, Who asc, Kind asc, Chunk asc", query, StringComparison.Ordinal);
    }

    // Numbering a table whole takes the cluster's memory, so only the rows up to the page's end are numbered.
    [Fact]
    public void RowsAreCutToThePageEndBeforeTheyAreNumbered()
    {
        string query = ChunkTiers.PageQuery(50, 50, "");

        Assert.Contains("| take 101\n| serialize Row", query, StringComparison.Ordinal);
        Assert.EndsWith("| where Row > 50", query, StringComparison.Ordinal);
    }
}

// A command names its linked service on the activity, so the read-back reads a blank one as missing.
public sealed class ConnectionCheckDriftTests
{
    // A blank linked service on a command is the failure the setting exists to catch.
    [Fact]
    public void ABlankCommandLinkedServiceReadsMissing()
    {
        var settings = DeployDataFactoryCostsPipeline.Settings(DeployContexts.Create());
        string costs = DataFactoryPipelinePublication.BuildCostsContent(
            settings with { References = settings.References with { LinkedServiceName = string.Empty } });

        Assert.Equal("missing", DataFactoryPipelinePublication.Observe(costs, null)["activity.linkedService"]);
    }
}

// The pipelines' activities are named in words, and a trigger is started and stopped as asked.
public sealed class ParallelHumanNamesAndTheScheduleTests
{
    // ---- 1. a Data Factory trigger is started and stopped as asked -----------------------------------

    // Starting is an action, and runtimeState is read-only, so the step asks for the state and then reads the trigger until it holds.
    [Fact]
    public async Task StartingATriggerPostsTheActionAndWaitsForTheStateToRead()
    {
        int reads = 0;
        var handler = new RecordingHandler((request, _) => request.Method == HttpMethod.Post
            ? RecordingHandler.Json(HttpStatusCode.OK, "{}")
            : RecordingHandler.Json(HttpStatusCode.OK, ++reads < 2
                ? "{\"properties\":{\"type\":\"ScheduleTrigger\",\"runtimeState\":\"Stopped\"}}"
                : "{\"properties\":{\"type\":\"ScheduleTrigger\",\"runtimeState\":\"Started\"}}"));
        using var http = new HttpClient(handler);

        var trigger = await DeployDataFactoryPipelines.SetTriggerAsync(
            http, "/factory", "evetrigger_costs", start: true, new CapturingLog(), CancellationToken.None, TimeSpan.Zero, TimeSpan.FromSeconds(5));

        Assert.True(trigger!.IsStarted);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("https://management.azure.com/factory/triggers/evetrigger_costs/start?api-version=2018-06-01", handler.Requests[0].Uri);
        Assert.All(handler.Requests.Skip(1), request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    // A job the nightly pipeline now runs has its old trigger stopped, since the factory deletes only a stopped one, then deleted, so the job
    // never runs twice a night; a trigger already gone is nothing to do.
    [Fact]
    public async Task ARetiredTriggerIsStoppedThenDeletedAndAGoneOneIsLeft()
    {
        int reads = 0;
        var handler = new RecordingHandler((request, _) => request.Method == HttpMethod.Get
            ? RecordingHandler.Json(HttpStatusCode.OK, ++reads < 2
                ? "{\"properties\":{\"type\":\"ScheduleTrigger\",\"runtimeState\":\"Started\"}}"
                : "{\"properties\":{\"type\":\"ScheduleTrigger\",\"runtimeState\":\"Stopped\"}}")
            : RecordingHandler.Json(HttpStatusCode.OK, "{}"));
        using var http = new HttpClient(handler);

        await DeployDataFactoryPipelines.RetireTriggerAsync(http, "/factory", "evetrigger_redo", new CapturingLog(), CancellationToken.None);

        Assert.Equal([HttpMethod.Get, HttpMethod.Post, HttpMethod.Get, HttpMethod.Delete], handler.Requests.Select(request => request.Method));
        Assert.Equal("https://management.azure.com/factory/triggers/evetrigger_redo?api-version=2018-06-01", handler.Requests[3].Uri);

        var gone = new RecordingHandler((_, _) => RecordingHandler.Json(HttpStatusCode.NotFound, "{}"));
        using var goneHttp = new HttpClient(gone);
        await DeployDataFactoryPipelines.RetireTriggerAsync(goneHttp, "/factory", "evetrigger_redo", new CapturingLog(), CancellationToken.None);
        Assert.Single(gone.Requests);
    }

    // What a replaced job left goes trigger first, since the factory keeps a pipeline a trigger names, and the probe asks for the deploy while any of it stands.
    [Theory]
    [InlineData(true, true, "DELETE triggers/evetrigger_fold;DELETE pipelines/evepipeline_fold", "both left, as on the live eve")]
    [InlineData(false, true, "DELETE pipelines/evepipeline_fold", "a deploy stopped between the two")]
    [InlineData(false, false, "", "neither, as on a test copy and every deploy after")]
    public async Task AReplacedJobGoesWholeAndItsTriggerFirst(bool trigger, bool pipeline, string expected, string equivalenceClass)
    {
        var standing = new HashSet<string>();
        if (trigger) standing.Add("triggers/evetrigger_fold");
        if (pipeline) standing.Add("pipelines/evepipeline_fold");
        static string Item(string uri) => uri.Split("/factory/")[1].Split('?')[0];
        var handler = new RecordingHandler((request, _) =>
        {
            string item = Item(request.RequestUri!.ToString());
            bool stood = request.Method == HttpMethod.Delete ? standing.Remove(item) : standing.Contains(item);
            return stood
                ? RecordingHandler.Json(HttpStatusCode.OK, "{\"properties\":{\"type\":\"ScheduleTrigger\",\"runtimeState\":\"Stopped\"}}")
                : RecordingHandler.Json(HttpStatusCode.NotFound, "{}");
        });
        using var http = new HttpClient(handler);
        var exists = DeployStepPresence.Exists("evepipeline_medallion");
        async Task<DeployStepPresence> ProbeAsync() => DeployDataFactoryPipelines.WithoutReplacedJob(exists,
            await DeployDataFactoryPipelines.ReadReplacedJobAsync(http, "/factory", "evepipeline_fold", "evetrigger_fold", CancellationToken.None));

        Assert.True((await ProbeAsync()).State == (expected.Length > 0 ? DeployStepPresenceState.Differs : DeployStepPresenceState.Exists), equivalenceClass);
        await DeployDataFactoryPipelines.RetireReplacedJobAsync(http, "/factory", "evepipeline_fold", "evetrigger_fold", new CapturingLog(), CancellationToken.None);

        Assert.Equal(expected, string.Join(";", handler.Requests.Where(request => request.Method != HttpMethod.Get).Select(request => $"{request.Method} {Item(request.Uri)}")));
        Assert.Equal(DeployStepPresenceState.Exists, (await ProbeAsync()).State);
    }

    // A refused delete fails the step in the factory's own words, rather than a deploy saying the old job is gone while it stands.
    [Fact]
    public async Task ARefusedDeleteOfAPipelineFailsTheStep()
    {
        var handler = new RecordingHandler((request, _) => request.Method == HttpMethod.Delete
            ? RecordingHandler.Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"The document cannot be deleted since it is referenced by evetrigger_other.\"}}")
            : RecordingHandler.Json(request.RequestUri!.ToString().Contains("/triggers/", StringComparison.Ordinal) ? HttpStatusCode.NotFound : HttpStatusCode.OK, "{}"));
        using var http = new HttpClient(handler);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => DeployDataFactoryPipelines.RetireReplacedJobAsync(
            http, "/factory", "evepipeline_fold", "evetrigger_fold", new CapturingLog(), CancellationToken.None));

        Assert.Contains("evepipeline_fold could not be deleted: 400", refused.Message, StringComparison.Ordinal);
        Assert.Contains("evetrigger_other", refused.Message, StringComparison.Ordinal);
    }

    // A trigger that never reaches the asked state fails the step rather than reporting a clock that is not running.
    [Fact]
    public async Task ATriggerThatNeverStopsFailsTheStep()
    {
        var handler = new RecordingHandler((request, _) => request.Method == HttpMethod.Post
            ? RecordingHandler.Json(HttpStatusCode.OK, "{}")
            : RecordingHandler.Json(HttpStatusCode.OK, "{\"properties\":{\"type\":\"ScheduleTrigger\",\"runtimeState\":\"Started\"}}"));
        using var http = new HttpClient(handler);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => DeployDataFactoryPipelines.SetTriggerAsync(
            http, "/factory", "evetrigger_costs", start: false, new CapturingLog(), CancellationToken.None, TimeSpan.Zero, TimeSpan.Zero));

        Assert.Contains("still reads Started", refused.Message, StringComparison.Ordinal);
    }

    // ---- 2. every activity carries a human name ----------------------------------------------------

    // Activity names are what the factory's monitoring view shows, so each is words.
    // The trial pipeline's, whose names are plain prose; the costs pipeline's name Azure and Anthropic, so they are held to their run order instead.
    [Fact]
    public void EveryActivityIsNamedInWords()
    {
        string content = DataFactoryPipelinePublication.BuildTrialContent(
            DeployDataFactoryTrialPipeline.Settings(DeployContexts.Create(), "evefunc.azurewebsites.net", "client-id"));

        var names = DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name).ToArray();

        Assert.NotEmpty(names);

        foreach (string? name in names)
        {
            Assert.NotNull(name);
            Assert.Contains(' ', name);

            // A plain name starts with a capital and then reads as prose, so an interior capital (CamelCase) fails.
            Assert.True(
                char.IsUpper(name[0]),
                $"the activity '{name}' does not start with a capital");

            Assert.DoesNotContain(name[1..], char.IsUpper);
        }
    }

    // A renamed activity whose expression was missed deploys and fails at run time, so every `activity('...')`
    // and dependsOn edge must name an activity its definition contains.
    [Fact]
    public void EveryActivityExpressionNamesAnActivityThatExists()
    {
        foreach (string content in new[]
        {
            CostsContent(),
            DataFactoryPipelinePublication.BuildTrialContent(
                DeployDataFactoryTrialPipeline.Settings(DeployContexts.Create(), "evefunc.azurewebsites.net", "client-id")),
        })
        {
            var present = DataFactoryPipelinePublication.ActivitiesIn(content)
                .Select(activity => activity.Name)
                .ToHashSet(StringComparer.Ordinal);

            // System.Text.Json escapes the apostrophe, so the raw definition text has no `activity('X')`
            // to match on; the names are read from the decoded string values instead.
            using var parsed = System.Text.Json.JsonDocument.Parse(content);

            var referenced = Strings(parsed.RootElement)
                .SelectMany(text => System.Text.RegularExpressions.Regex
                    .Matches(text, @"activity\('([^']+)'\)")
                    .Select(match => match.Groups[1].Value))
                .Distinct()
                .ToArray();

            Assert.NotEmpty(referenced);

            foreach (string name in referenced)
            {
                Assert.True(
                    present.Contains(name),
                    $"an expression names activity '{name}', which this pipeline does not contain");
            }

            // And every dependsOn edge names one too, which is the other half of the same mistake.
            using var document = System.Text.Json.JsonDocument.Parse(content);

            foreach (var activity in Descend(document.RootElement.GetProperty("properties").GetProperty("activities")))
            {
                foreach (var edge in activity.GetProperty("dependsOn").EnumerateArray())
                {
                    string on = edge.GetProperty("activity").GetString()!;

                    Assert.True(
                        present.Contains(on),
                        $"a dependsOn edge names activity '{on}', which this pipeline does not contain");
                }
            }
        }
    }

    // ---- 3. the costs pipeline and its daily trigger --------------------------------------------------

    private static string CostsContent()
        => DataFactoryPipelinePublication.BuildCostsContent(DeployDataFactoryCostsPipeline.Settings(DeployContexts.Create()));

    // The two cost queries write nothing, so they try again five minutes apart when Cost Management answers 429; every other activity keeps its own rule.
    [Fact]
    public void OnlyTheCostQueriesRetryAfterThrottling()
    {
        using var document = JsonDocument.Parse(CostsContent());
        var retried = new List<string>();
        void Walk(JsonElement activities)
        {
            foreach (var activity in activities.EnumerateArray())
            {
                if (activity.GetProperty("type").GetString() == "WebActivity" && activity.GetProperty("policy").GetProperty("retry").GetInt32() > 0)
                {
                    retried.Add(activity.GetProperty("name").GetString()!);
                    Assert.Equal(DataFactoryPipelinePublication.CostReadRetryIntervalSeconds, activity.GetProperty("policy").GetProperty("retryIntervalInSeconds").GetInt32());
                }
                // An append is the answer already read, so it is sent again when Data Explorer, which takes one at a time, turns it away.
                if (activity.GetProperty("name").GetString()!.StartsWith("Append ", StringComparison.Ordinal))
                    Assert.Equal(DataFactoryPipelinePublication.LogWriteRetryCount, activity.GetProperty("policy").GetProperty("retry").GetInt32());
                if (activity.TryGetProperty("typeProperties", out var properties))
                    foreach (string branch in new[] { "ifTrueActivities", "ifFalseActivities" })
                        if (properties.TryGetProperty(branch, out var inner))
                            Walk(inner);
            }
        }
        Walk(document.RootElement.GetProperty("properties").GetProperty("activities"));

        Assert.Equal([DataFactoryPipelinePublication.QueryAnthropicCostsActivity, DataFactoryPipelinePublication.QueryAzureCostsActivity], retried.Order(StringComparer.Ordinal));
    }

    // The instance that runs schedules reads the test copy's group beside its own, and a refused read is skipped by a leaf that succeeds, so the
    // run before the grant is made still captures prod; the test copy itself, which shares parents, reads nothing more.
    [Theory]
    [InlineData(null, false)]          // no test copy declared: one Azure read
    [InlineData("evetestrg", true)]    // a test copy beside prod: its group read too, and each further copy's
    [InlineData("everg", false)]       // the test group named as prod's own: not read twice
    public void TheCostsPipelineReadsEachTestCopysGroupBesideItsOwn(string? testGroup, bool reads)
    {
        var context = DeployContexts.Create() with { DeclaredResourceGroupName = "everg", GitHubDeployPrefix = "eve", TestDeployDeclaredResourceGroupName = testGroup, TestCopies = reads ? ["test02"] : [] };
        string content = DataFactoryPipelinePublication.BuildCostsContent(DeployDataFactoryCostsPipeline.Settings(context));
        var names = DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name).ToArray();

        Assert.Equal(reads, names.Contains("Read Azure costs of the test copy"));
        Assert.Equal(reads, names.Contains("Read Azure costs of test02"));
        Assert.Equal(reads, content.Contains("/resourceGroups/evetestrg/providers/Microsoft.CostManagement/query", StringComparison.Ordinal));
        Assert.Equal(reads, content.Contains("/resourceGroups/evetest02rg/providers/Microsoft.CostManagement/query", StringComparison.Ordinal));

        // The manifest's declaration follows the same context, or prod's deploy reports the pipeline it just wrote as not verifying.
        var verdict = PermanentResourceCheck.Evaluate(
            DataFactoryPipelinePublication.Observe(content, null),
            DeployManifest.SettingsFor(DeployDataFactoryCostsPipeline.StepId, context));
        Assert.Equal(PermanentResourceOutcome.PresentAndCorrect, verdict.Outcome);

        if (!reads)
            return;

        using var document = JsonDocument.Parse(content);
        foreach (string copy in new[] { "test copy", "test02" })
        {
            var skip = document.RootElement.GetProperty("properties").GetProperty("activities").EnumerateArray()
                .Single(activity => activity.GetProperty("name").GetString() == $"Skip {copy} costs it cannot read");
            var edge = skip.GetProperty("dependsOn")[0];
            Assert.Equal($"Check {copy} costs fit one page", edge.GetProperty("activity").GetString());
            Assert.Equal(DataFactoryPipelinePublication.SkippedCondition, edge.GetProperty("dependencyConditions")[0].GetString());

            // What was refused is a row in Logs, its values in the table's own column order because .append matches by position.
            string told = skip.GetProperty("typeProperties").GetProperty("command").GetString()!;
            Assert.StartsWith(".append Logs <|", told, StringComparison.Ordinal);
            Assert.Contains("Level = 'WARN'", told, StringComparison.Ordinal);
            Assert.Equal(
                GraphSchemaScript.DeclaredTableColumns(EveTables.Logs).Select(column => column.Split(':')[0]),
                System.Text.RegularExpressions.Regex.Matches(told, @"^    (\w+) = ", System.Text.RegularExpressions.RegexOptions.Multiline).Select(match => match.Groups[1].Value));
        }

        // Each copy is read after the instance's own read, whatever that came to, and tried once more, so a throttled minute is not a missing day.
        foreach (string copy in new[] { "the test copy", "test02" })
        {
            var read = document.RootElement.GetProperty("properties").GetProperty("activities").EnumerateArray()
                .Single(activity => activity.GetProperty("name").GetString() == $"Read Azure costs of {copy}");
            var edge = read.GetProperty("dependsOn")[0];
            Assert.Equal((DataFactoryPipelinePublication.QueryAzureCostsActivity, DataFactoryPipelinePublication.CompletedCondition),
                (edge.GetProperty("activity").GetString(), edge.GetProperty("dependencyConditions")[0].GetString()));
            Assert.Equal((1, DataFactoryPipelinePublication.CostReadRetryIntervalSeconds),
                (read.GetProperty("policy").GetProperty("retry").GetInt32(), read.GetProperty("policy").GetProperty("retryIntervalInSeconds").GetInt32()));
        }

        var testCopy = context.AsTestDeploy().ForGitHubDeploy();
        Assert.Empty(DeployDataFactoryCostsPipeline.TestCopies(testCopy));
    }

    // The costs trigger is started after every write, so it is stopped for the write only when the factory would refuse to update it running.
    [Theory]
    [InlineData(null, false)] // no trigger yet: nothing to stop
    [InlineData("Stopped", false)] // stopped: written as it is, then started
    [InlineData("Started", true)] // running: stopped for the write and started again
    public void TheCostsTriggerIsStoppedForTheWriteOnlyWhenRunning(string? before, bool stops)
    {
        var existing = before is null ? null : new DataFactoryTrigger(before, "ScheduleTrigger", "Day", 1, "UTC", "2026-10-19T06:00:00Z", "evepipeline_costs");

        Assert.Equal(stops, DataFactoryTriggerRules.StopBeforeWrite(existing));
    }

    // A running trigger that already holds the schedule is left running, since stopping it across its minute loses that run; any difference still stops it.
    [Theory]
    [InlineData("Started", "2026-12-10T07:47:00Z", "2036-12-22T08:00:00Z", "The one schedule", true)] // the same schedule: left running
    [InlineData("Stopped", "2026-12-10T07:47:00Z", "2036-12-22T08:00:00Z", "The one schedule", false)] // stopped: written and started
    [InlineData("Started", "2026-12-11T07:47:00Z", "2036-12-22T08:00:00Z", "The one schedule", false)] // a moved start: rewritten
    [InlineData("Started", "2026-12-10T07:47:00Z", "2027-03-01T00:00:00Z", "The one schedule", false)] // an end within the year: renewed
    [InlineData("Started", "2026-12-10T07:47:00Z", "2036-12-22T08:00:00Z", "An older description", false)] // a changed description: rewritten
    public void ARunningTriggerThatHoldsTheScheduleIsLeftRunning(string state, string start, string end, string description, bool holds)
    {
        var existing = new DataFactoryTrigger(state, "ScheduleTrigger", "Day", 1, "UTC", start, "evepipeline_nightly", description, end);
        var recurrence = new System.Collections.Generic.Dictionary<string, JsonNode?>
        {
            ["frequency"] = "Day",
            ["interval"] = 1,
            ["timeZone"] = "UTC",
            ["startTime"] = "2026-12-10T07:47:00Z",
            ["endTime"] = "2036-12-22T18:00:00Z"
        };

        Assert.Equal(holds, DataFactoryTriggerRules.HoldsSchedule(existing, recurrence, "evepipeline_nightly", "The one schedule", DateTimeOffset.Parse("2026-12-22T18:00:00Z")));
        Assert.False(DataFactoryTriggerRules.HoldsSchedule(null, recurrence, "evepipeline_nightly", "The one schedule", DateTimeOffset.Parse("2026-12-22T18:00:00Z")));
    }

    // A run due while the trigger was stopped is named, so a missed nightly is an error and not silence.
    [Theory]
    [InlineData("Day", 1, "2026-12-22T07:46:56Z", "2026-12-22T07:47:22Z", "2026-12-22T07:47:00Z")] // the night it was missed: stopped across 07:47
    [InlineData("Day", 1, "2026-12-22T07:57:49Z", "2026-12-22T07:58:17Z", "")] // stopped between runs: nothing missed
    [InlineData("Minute", 15, "2026-12-22T17:59:50Z", "2026-12-22T18:00:10Z", "2026-12-22T18:00:00Z")] // a quarter-hourly trigger across the hour
    [InlineData("Fortnight", 1, "2026-12-22T07:46:56Z", "2026-12-22T07:47:22Z", "")] // a recurrence it cannot read: none named
    public void ARunDueWhileTheTriggerWasStoppedIsNamed(string frequency, int interval, string stopped, string started, string expected)
    {
        var trigger = new DataFactoryTrigger("Started", "ScheduleTrigger", frequency, interval, "UTC", "2026-12-10T07:47:00Z", "evepipeline_nightly");
        if (frequency == "Minute")
            trigger = trigger with { StartTime = "2026-12-10T00:00:00Z" };

        var missed = DataFactoryTriggerRules.MissedRuns(trigger, DateTimeOffset.Parse(stopped), DateTimeOffset.Parse(started));

        Assert.Equal(expected, string.Join(",", missed.Select(time => time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture))));
    }

    // The probe reads the description and end the template wrote, which the schedule comparison needs.
    [Fact]
    public void ATriggerReadsItsDescriptionAndEnd()
    {
        var trigger = DataFactoryTrigger.Parse("""{"properties":{"type":"ScheduleTrigger","description":"The one schedule","runtimeState":"Started","typeProperties":{"recurrence":{"frequency":"Day","interval":1,"startTime":"2026-12-10T07:47:00Z","endTime":"2036-12-22T08:00:00Z","timeZone":"UTC"}}}}""");

        Assert.Equal(("The one schedule", "2036-12-22T08:00:00Z"), (trigger!.Description, trigger.EndTime));
    }

    // A pipeline that matches its manifest reads CONFIRMED only while its schedule runs, because Deploy starts the costs trigger.
    [Theory]
    [InlineData("Started", DeployStepPresenceState.Exists)] // the costs schedule is running: confirmed
    [InlineData("Stopped", DeployStepPresenceState.Differs)] // the costs schedule is stopped: Deploy starts it, so the row differs
    [InlineData(null, DeployStepPresenceState.Differs)] // a state the factory did not report is not a running schedule
    public void AStoppedScheduleIsNotConfirmed(string? runtimeState, DeployStepPresenceState expected)
    {
        var trigger = new DataFactoryTrigger(runtimeState, "ScheduleTrigger", "Day", 1, "UTC", "2026-10-19T06:00:00Z", "evepipeline_costs");
        var comparison = DeployStepPresence.Exists("evepipeline_costs").Showing("GET pipelines/evepipeline_costs -> 12 activities");

        var judged = DataFactoryTriggerRules.WithTriggerState(comparison, "evetrigger_costs", trigger);

        Assert.Equal(expected, judged.State);
        Assert.Equal(comparison.Evidence, judged.Evidence);

        if (expected != DeployStepPresenceState.Exists)
            Assert.Contains("evetrigger_costs", judged.Detail, StringComparison.Ordinal);
    }

    // A pipeline that already differs keeps its own verdict, because the stopped schedule is not the first thing wrong with it.
    [Fact]
    public void AStoppedScheduleDoesNotHideADifferentDefinition()
    {
        var trigger = new DataFactoryTrigger("Stopped", "ScheduleTrigger", "Day", 1, "UTC", null, "evepipeline_costs");
        var comparison = DeployStepPresence.Differs("evepipeline_costs - activity.names differs");

        Assert.Same(comparison, DataFactoryTriggerRules.WithTriggerState(comparison, "evetrigger_costs", trigger));
    }

    // One lost connection is asked again and the answer is whole; one lost twice is that pipeline's own error, with the inner cause, and the rest are read.
    [Theory]
    [InlineData(1, null)] // lost once
    [InlineData(2, "caused by reset by peer")] // lost twice
    public async Task ANightlyAnswerOutlivesALostConnection(int losses, string? reason)
    {
        int left = losses;
        var handler = new ScriptedHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/queryPipelineRuns", StringComparison.Ordinal) && left > 0)
            {
                left--;
                throw new HttpRequestException("An error occurred while sending the request.", new System.IO.IOException("reset by peer"));
            }
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"value":[]}""") });
        });

        var answer = await maas.Functions.EvaluationTools.ReadNightlyAsync(new HttpClient(handler), new ScopeEchoCredential(),
            "/subscriptions/s/resourceGroups/everg/providers/Microsoft.Kusto/clusters/evedec", DateTimeOffset.UnixEpoch, CancellationToken.None);

        var schedules = answer!["schedules"]!.AsArray();
        Assert.Equal(NightlyRuns.Scheduled.Count, schedules.Count);
        Assert.All(schedules.Skip(1), schedule => Assert.Null(schedule!["error"]));
        Assert.EndsWith(reason ?? "", (string?)schedules[0]!["error"] ?? "", StringComparison.Ordinal);
        Assert.All(schedules, schedule => Assert.Equal(NightlyRuns.Paused((string)schedule!["pipeline"]!), (string?)schedule["paused"]));
        Assert.Equal(reason is null, schedules[0]!["error"] is null);
    }

    // get_nightly reads the newest run, its steps in the order they ran, and the trigger's next time from its recurrence.
    [Fact]
    public void TheNightlyPageReadsTheLatestRunItsStepsAndTheNextTime()
    {
        var runs = JsonNode.Parse("""{"value":[{"runId":"a","status":"Succeeded","runStart":"2026-12-17T07:47:00Z","durationInMs":61000},{"runId":"b","status":"Failed","runStart":"2026-12-18T07:47:00Z","durationInMs":125000,"message":"Validate eve failed\nmore"}]}""");
        var latest = NightlyRuns.Run(NightlyRuns.LatestRun(runs)!);
        Assert.Equal(("b", "Failed", 125L, "Validate eve failed"), ((string?)latest["runId"], (string?)latest["status"], (long?)latest["seconds"], (string?)latest["message"]));
        Assert.Null(NightlyRuns.LatestRun(JsonNode.Parse("""{"value":[]}""")));

        var steps = NightlyRuns.Steps(JsonNode.Parse("""{"value":[{"activityName":"Validate eve","status":"Failed","activityRunStart":"2026-12-18T07:50:00Z","durationInMs":3000,"error":{"message":"deploy failed"}},{"activityName":"Capture costs","status":"Succeeded","activityRunStart":"2026-12-18T07:47:05Z","durationInMs":90000}]}"""));
        Assert.Equal(["Capture costs", "Validate eve"], steps.Select(step => (string)step!["name"]!).ToArray());
        Assert.Equal("deploy failed", (string?)steps[1]!["error"]);

        var daily = JsonNode.Parse("""{"properties":{"runtimeState":"Started","typeProperties":{"recurrence":{"frequency":"Day","interval":1,"startTime":"2026-12-10T07:47:00Z"}}}}""");
        Assert.Equal(DateTimeOffset.Parse("2026-12-19T07:47:00Z"), NightlyRuns.NextRun(daily, DateTimeOffset.Parse("2026-12-18T09:00:00Z")));
        Assert.Equal("Started", NightlyRuns.TriggerState(daily));
        Assert.Null(NightlyRuns.NextRun(JsonNode.Parse("{}"), DateTimeOffset.UtcNow));
    }

    // A test instance runs no schedule, so its stopped trigger is what Deploy wants and the row is confirmed.
    [Fact]
    public void ATestInstancesStoppedScheduleIsConfirmed()
    {
        var trigger = new DataFactoryTrigger("Stopped", "ScheduleTrigger", "Day", 1, "UTC", null, "evetestpipeline_nightly");
        var comparison = DeployStepPresence.Exists("evetestpipeline_nightly");
        var test = DeployContexts.Create() with { PermanentPrefix = "evetest", SharedParentsPrefix = "eve" };

        Assert.False(test.RunsSchedules);
        Assert.Same(comparison, DataFactoryTriggerRules.WithTriggerState(comparison, "evetesttrigger_nightly", trigger, test.RunsSchedules));
    }

    // The capture runs at the capture hour, never at a start already past, and an existing start is not moved.
    [Theory]
    [InlineData(null, "2026-10-18T03:00:00Z", "2026-10-18T06:00:00Z")] // before today's capture hour: today
    [InlineData(null, "2026-10-18T09:00:00Z", "2026-10-19T06:00:00Z")] // after it: tomorrow
    [InlineData("2026-09-01T06:00:00Z", "2026-10-18T09:00:00Z", "2026-09-01T06:00:00Z")] // an existing start is kept
    [InlineData("not a time", "2026-10-18T09:00:00Z", "2026-10-19T06:00:00Z")] // an unreadable start is replaced
    public void TheCostsTriggerStartsAtTheNextCaptureHour(string? existingStart, string now, string expected)
    {
        var existing = existingStart is null ? null : new DataFactoryTrigger("Stopped", "ScheduleTrigger", "Day", 1, "UTC", existingStart, null);

        Assert.Equal(expected, DataFactoryTriggerRules.DailyStartTime(existing, DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));
    }

    // The template is sent the manifest's recurrence, so the trigger the factory holds is the one the probe compares against.
    [Fact]
    public void TheNightlyTriggerIsSentTheDeclaredDailyRecurrence()
    {
        var now = DateTimeOffset.Parse("2026-10-18T09:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var parameters = DeployDataFactoryNightlyPipeline.TriggerParameters(null, now);

        Assert.Equal("Day", parameters["frequency"]!.GetValue<string>());
        Assert.Equal(1, parameters["interval"]!.GetValue<int>());
        Assert.Equal("UTC", parameters["timeZone"]!.GetValue<string>());
        Assert.Equal("2026-10-19T07:47:00Z", parameters["startTime"]!.GetValue<string>());
        Assert.Equal("2036-10-18T09:00:00Z", parameters["endTime"]!.GetValue<string>());
    }

    // Each Data Factory deployment sends exactly the parameters its Bicep file declares, the factory's three, a pipeline's and a trigger's, since
    // ARM refuses an undeclared parameter and fails on a missing one.
    [Fact]
    public void EveryDataFactoryDeploymentSuppliesItsTemplatesParameters()
    {
        var context = DeployContexts.Create();
        var deployments = DeployAzureDataFactory.Deployments(context, "https://cluster", "database")
            .Select(deployment => (deployment.Template, Keys: deployment.Parameters.Keys.ToArray()))
            .Append((DeployAzureDataFactory.PipelineTemplate, DeployAzureDataFactory.PipelineParameters(context, "pipeline", new System.Text.Json.Nodes.JsonObject()).Keys.ToArray()))
            .Append((DeployAzureDataFactory.TriggerTemplate, DeployAzureDataFactory.TriggerParameters(context, "trigger", "pipeline", "description",
                DeployDataFactoryNightlyPipeline.TriggerParameters(null, DateTimeOffset.UtcNow)).Keys.ToArray()));

        foreach (var (template, keys) in deployments)
        {
            using var document = JsonDocument.Parse(ArmTemplateDeployment.ReadEmbedded(template));
            var declared = document.RootElement.GetProperty("parameters").EnumerateObject().Select(parameter => parameter.Name).ToHashSet();
            Assert.True(declared.SetEquals(keys), template);
        }
    }

    // Every pipeline eve deploys, as prod builds it and as the test copy does, matches what the manifest declares for that instance, so an activity
    // only prod builds fails here and not on prod: incident-a-branch-only-instance-cannot-prove-what-only-prod-builds
    public static TheoryData<string, string> PipelinesByInstance()
    {
        var rows = new TheoryData<string, string>();

        foreach (var definition in DataFactoryPipelineDefinitions.All(DeployContexts.Prod()))
        {
            rows.Add(definition.StepId, "prod"); // the instance that runs schedules and reads the test copy's costs
            rows.Add(definition.StepId, "test copy"); // the instance that shares prod's parents and runs no schedule
        }

        return rows;
    }

    // The manifest's check is what calls a pipeline drifted, so each pipeline as the code builds it must pass its own check.
    [Theory]
    [MemberData(nameof(PipelinesByInstance))]
    public void EveryPipelineMatchesItsDeclarationOnProdAndOnTheTestCopy(string stepId, string instance)
    {
        var context = instance == "prod" ? DeployContexts.Prod() : DeployContexts.TestCopy();
        var definition = DataFactoryPipelineDefinitions.All(context).Single(definition => definition.StepId == stepId);
        var verdict = PermanentResourceCheck.Evaluate(
            DataFactoryPipelinePublication.Observe(definition.Content, definition.Trigger),
            DeployManifest.SettingsFor(stepId, context));

        Assert.True(verdict.Outcome == PermanentResourceOutcome.PresentAndCorrect, verdict.Describe());
    }

    // The two branches start with no dependency and never name each other, so one failing cannot stop the other.
    [Fact]
    public void TheAzureAndAnthropicBranchesShareNoEdge()
    {
        using var document = JsonDocument.Parse(CostsContent());
        var top = document.RootElement.GetProperty("properties").GetProperty("activities").EnumerateArray().ToArray();
        var azure = new[] { DataFactoryPipelinePublication.QueryAzureCostsActivity, DataFactoryPipelinePublication.CheckAzureCostsActivity };

        foreach (var activity in top)
        {
            string name = activity.GetProperty("name").GetString()!;
            var edges = activity.GetProperty("dependsOn").EnumerateArray().Select(edge => edge.GetProperty("activity").GetString()!).ToArray();

            if (name is DataFactoryPipelinePublication.QueryAzureCostsActivity or DataFactoryPipelinePublication.ReadAdminKeyActivity)
                Assert.Empty(edges);
            else
                Assert.All(edges, edge => Assert.Equal(azure.Contains(name), azure.Contains(edge)));
        }
    }

    // An admin key that cannot be read ends the Anthropic branch in a no-op, so the run succeeds; a failure after the key was read still fails the run by name.
    [Theory]
    [InlineData(DataFactoryPipelinePublication.SkipAnthropicCostsActivity, "SetVariable", null)] // the key read failed: a no-op the run counts as succeeded
    [InlineData(DataFactoryPipelinePublication.FailAnthropicQueryActivity, "Fail", "AnthropicCostsQueryFailed")] // the key was read and the cost report refused it: the run fails
    [InlineData(DataFactoryPipelinePublication.FailAnthropicCostsActivity, "Fail", "AnthropicCostsMorePages")] // the report ran past one page: the run fails
    public void AnUnreadAdminKeyIsSkippedAndALaterAnthropicFailureFailsTheRun(string activityName, string type, string? errorCode)
    {
        using var document = JsonDocument.Parse(CostsContent());
        var activity = CostsActivity(document, activityName);
        var typeProperties = activity.GetProperty("typeProperties");

        Assert.Equal(type, activity.GetProperty("type").GetString());
        Assert.Equal(errorCode, typeProperties.TryGetProperty("errorCode", out var code) ? code.GetString() : null);
    }

    // Only leaves decide a run and a skipped leaf is judged by its parent, so the check hangs on the last Anthropic activity's Skipped edge, never on the key read's Failed edge.
    [Fact]
    public void TheAnthropicBranchEndsOnASkippedEdgeThatAsksWhetherTheKeyReadFailed()
    {
        using var document = JsonDocument.Parse(CostsContent());
        var properties = document.RootElement.GetProperty("properties");
        var top = properties.GetProperty("activities").EnumerateArray().ToArray();
        var check = CostsActivity(document, DataFactoryPipelinePublication.CheckAdminKeyReadActivity);
        var edge = Assert.Single(check.GetProperty("dependsOn").EnumerateArray().ToArray());
        var typeProperties = check.GetProperty("typeProperties");

        Assert.Equal(
            (DataFactoryPipelinePublication.CheckAnthropicCostsActivity, "Skipped"),
            (edge.GetProperty("activity").GetString(), Assert.Single(edge.GetProperty("dependencyConditions").EnumerateArray().ToArray()).GetString()));
        Assert.Equal("@equals(activity('Read Anthropic admin key').Status, 'Failed')", typeProperties.GetProperty("expression").GetProperty("value").GetString());
        Assert.Equal(DataFactoryPipelinePublication.SkipAnthropicCostsActivity, Assert.Single(typeProperties.GetProperty("ifTrueActivities").EnumerateArray().ToArray()).GetProperty("name").GetString());
        Assert.Equal(DataFactoryPipelinePublication.FailAnthropicQueryActivity, Assert.Single(typeProperties.GetProperty("ifFalseActivities").EnumerateArray().ToArray()).GetProperty("name").GetString());
        Assert.DoesNotContain(top, activity => activity.GetProperty("dependsOn").EnumerateArray().Any(dependency =>
            dependency.GetProperty("activity").GetString() == DataFactoryPipelinePublication.ReadAdminKeyActivity
            && dependency.GetProperty("dependencyConditions").EnumerateArray().Any(condition => condition.GetString() == "Failed")));

        string variable = CostsActivity(document, DataFactoryPipelinePublication.SkipAnthropicCostsActivity).GetProperty("typeProperties").GetProperty("variableName").GetString()!;
        Assert.Equal("String", properties.GetProperty("variables").GetProperty(variable).GetProperty("type").GetString());
    }

    // The key is read with its output kept out of run history and handed on with the input kept out too; the Azure query carries no secret and hides nothing.
    [Theory]
    [InlineData(DataFactoryPipelinePublication.QueryAzureCostsActivity, false, false)] // signs in as the factory, so nothing secret moves
    [InlineData(DataFactoryPipelinePublication.ReadAdminKeyActivity, false, true)] // its output is the admin key
    [InlineData(DataFactoryPipelinePublication.QueryAnthropicCostsActivity, true, false)] // its input carries the admin key in a header
    public void OnlyTheAdminKeyIsKeptOutOfRunHistory(string activityName, bool secureInput, bool secureOutput)
    {
        using var document = JsonDocument.Parse(CostsContent());
        var activity = document.RootElement.GetProperty("properties").GetProperty("activities").EnumerateArray()
            .Single(candidate => candidate.GetProperty("name").GetString() == activityName);
        var policy = activity.GetProperty("policy");

        Assert.Equal((secureInput, secureOutput), (policy.GetProperty("secureInput").GetBoolean(), policy.GetProperty("secureOutput").GetBoolean()));
    }

    // Azure is asked for daily pre-tax cost of the resource group by resource and meter, as the factory's identity, over the window's whole days.
    [Fact]
    public void TheAzureQueryAsksForDailyPreTaxCostByResourceAndMeter()
    {
        using var document = JsonDocument.Parse(CostsContent());
        var properties = document.RootElement.GetProperty("properties").GetProperty("activities")[0].GetProperty("typeProperties");
        var query = properties.GetProperty("body");

        Assert.Equal(
            "https://management.azure.com/subscriptions/00000000-0000-0000-0000-0000000000ff/resourceGroups/" + DeployContexts.Create().PermanentResourceGroupName
            + "/providers/Microsoft.CostManagement/query?api-version=2025-03-01",
            properties.GetProperty("url").GetString());
        Assert.Equal("https://management.azure.com/", properties.GetProperty("authentication").GetProperty("resource").GetString());
        Assert.Equal(("ActualCost", "Custom", "Daily", "PreTaxCost"), (
            query.GetProperty("type").GetString(),
            query.GetProperty("timeframe").GetString(),
            query.GetProperty("dataset").GetProperty("granularity").GetString(),
            query.GetProperty("dataset").GetProperty("aggregation").GetProperty("cost").GetProperty("name").GetString()));
        Assert.Equal(["ResourceId", "MeterSubCategory"], query.GetProperty("dataset").GetProperty("grouping").EnumerateArray().Select(group => group.GetProperty("name").GetString()!).ToArray());
        Assert.Contains(CostCaptureCommands.WindowStartExpression, query.GetProperty("timePeriod").GetProperty("from").GetString(), StringComparison.Ordinal);
        Assert.Contains(CostCaptureCommands.AzureWindowLastSecondExpression, query.GetProperty("timePeriod").GetProperty("to").GetString(), StringComparison.Ordinal);
    }

    // A week by default and nothing moved back, both declared as numbers, and every parameter an expression names is one the pipeline declares.
    [Fact]
    public void TheCostsPipelineDeclaresItsWindowWithAWeekByDefault()
    {
        string content = CostsContent();
        using var document = JsonDocument.Parse(content);
        var parameters = document.RootElement.GetProperty("properties").GetProperty("parameters");

        Assert.Equal(("Int", 7), (parameters.GetProperty(CostCaptureCommands.WindowDaysParameter).GetProperty("type").GetString(), parameters.GetProperty(CostCaptureCommands.WindowDaysParameter).GetProperty("defaultValue").GetInt32()));
        Assert.Equal(("Int", 0), (parameters.GetProperty(CostCaptureCommands.WindowEndDaysAgoParameter).GetProperty("type").GetString(), parameters.GetProperty(CostCaptureCommands.WindowEndDaysAgoParameter).GetProperty("defaultValue").GetInt32()));

        var named = Strings(document.RootElement)
            .SelectMany(text => System.Text.RegularExpressions.Regex.Matches(text, @"pipeline\(\)\.parameters\.([A-Za-z_][A-Za-z0-9_]*)").Select(match => match.Groups[1].Value))
            .Distinct()
            .ToArray();

        Assert.NotEmpty(named);
        Assert.All(named, name => Assert.True(parameters.TryGetProperty(name, out _), name));
    }

    // Anthropic is asked for every bucket a page can hold, by description, with the key the vault returned and the API version it documents.
    [Fact]
    public void TheCostReportIsAskedForAFullPageByDescription()
    {
        using var document = JsonDocument.Parse(CostsContent());
        var call = document.RootElement.GetProperty("properties").GetProperty("activities").EnumerateArray()
            .Single(activity => activity.GetProperty("name").GetString() == DataFactoryPipelinePublication.QueryAnthropicCostsActivity)
            .GetProperty("typeProperties");
        string url = call.GetProperty("url").GetString()!;

        Assert.StartsWith("https://api.anthropic.com/v1/organizations/cost_report?starting_at=@{", url, StringComparison.Ordinal);
        Assert.Contains("&limit=31&", url, StringComparison.Ordinal);
        Assert.EndsWith("&group_by%5B%5D=description", url, StringComparison.Ordinal);
        Assert.Equal("@{activity('Read Anthropic admin key').output.value}", call.GetProperty("headers").GetProperty("x-api-key").GetString());
        Assert.Equal("2023-06-01", call.GetProperty("headers").GetProperty("anthropic-version").GetString());
        Assert.False(call.TryGetProperty("authentication", out _));
    }

    // Haiku's reply is read for the facts two or more statements support: a fact of one and a number past the list are left out, a statement
    // split into two facts stands behind both, and words around the JSON do not lose it.
    [Fact]
    public void ADistilledChunkKeepsOnlyWhatTwoOrMoreRealStatementsSupport()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var statements = new List<ChunkDistilling.Statement>
        {
            new("t1", "user", 0, "fact", "Rex is a beagle.", day),
            new("t2", "user", 0, "fact", "Rex is a four year old beagle born in March.", day.AddDays(3)),
            new("t3", "user", 1, "fact", "Rex was born in March.", day.AddDays(5)),
        };
        string reply = "Here: {\"facts\":[{\"fact\":\"Rex is a beagle.\",\"kind\":\"fact\",\"statements\":[1,2]},"
            + "{\"fact\":\"Rex was born in March.\",\"kind\":\"fact\",\"statements\":[2,3]},{\"fact\":\"Rex is stubborn.\",\"kind\":\"opinion\",\"statements\":[3,9]}]} done";

        var rows = ChunkDistilling.Rows("u1", " Rex ", statements, ChunkDistilling.Parse(reply), day.AddDays(6), "a-model");

        Assert.Equal(["Rex is a beagle.", "Rex was born in March."], rows.Select(row => row.Chunk));
        Assert.Equal(("rex", 2L, day, day.AddDays(3)), (rows[0].Subject, rows[0].Count, rows[0].FirstSaid, rows[0].LastSaid));
        Assert.Equal(["t2|user|0", "t3|user|1"], rows[1].ChunkKeys);
        Assert.Empty(ChunkDistilling.Parse("no json here"));
        Assert.StartsWith("Subject: Rex\n1. [person, fact] Rex is a beagle.\n", ChunkDistilling.Prompt("Rex", statements));
        Assert.Contains("GoldChunks", ChunkTiers.CountQuery());
    }

    // The first Gold filed eve's own advice under the owner: each statement is marked with its speaker, a fact the model joins across speakers is
    // dropped, eve's advice stays a fact of eve's, and the Chunks page reads Gold's Who from the authors of the chunks behind it.
    [Fact]
    public void ADistilledChunkNeverJoinsEvesWordsToThePersons()
    {
        var day = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);
        var statements = new List<ChunkDistilling.Statement>
        {
            new("t1", TranscriptLanes.UserSummaryAuthor, 0, "fact", "Rex pulls on the leash.", day),
            new("t1", TranscriptLanes.EveSummaryAuthor, 0, "plan", "The owner should use short training sessions.", day),
            new("t2", TranscriptLanes.EveSummaryAuthor, 0, "plan", "Short, upbeat training sessions work best for Rex.", day.AddDays(1)),
            new("t2", TranscriptLanes.UserSummaryAuthor, 0, "fact", "Rex pulls hard on walks.", day.AddDays(1)),
        };
        string reply = "{\"facts\":[{\"fact\":\"Rex pulls on the leash.\",\"kind\":\"fact\",\"statements\":[1,4]},"
            + "{\"fact\":\"Short training sessions suit Rex.\",\"kind\":\"plan\",\"statements\":[2,3]},"
            + "{\"fact\":\"Rex needs short training sessions.\",\"kind\":\"plan\",\"statements\":[1,2]}]}";

        var rows = ChunkDistilling.Rows("u1", "Rex", statements, ChunkDistilling.Parse(reply), day.AddDays(2), "a-model");

        Assert.Equal(["Rex pulls on the leash.", "Short training sessions suit Rex."], rows.Select(row => row.Chunk));
        Assert.Equal(["eve", "both", "person"], new[] { TranscriptLanes.EveSummaryAuthor, TranscriptLanes.TurnSummaryAuthor, TranscriptLanes.UserSummaryAuthor }.Select(ChunkDistilling.Speaker));
        Assert.Contains("2. [eve, plan] The owner should use short training sessions.", ChunkDistilling.Prompt("Rex", statements));
    }

    // The medallion's proof: Gold is made from Silver only, so a Gold row carries the Bronze keys of the Silver it cites, one Silver fact said in two
    // Bronze chunks is enough, one said once is not, and the Silver behind a Gold row is the Silver it cites, never a neighbour sharing a Bronze chunk; a subject is rechunked newest first.
    [Fact]
    public void AGoldChunkIsDistilledFromSilverAndKeepsTheBronzeBehindIt()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var statements = new List<ChunkDistilling.Statement>
        {
            ChunkDistilling.Statement.FromSilver("s1", "fact", "Rex is a beagle.", day, ["t1|UserSummary|0", "t2|UserSummary|3"], ["t1", "t2"]),
            ChunkDistilling.Statement.FromSilver("s2", "fact", "Rex was born in March.", day.AddDays(2), ["t3|UserSummary|1"], ["t3"]),
            ChunkDistilling.Statement.FromSilver("s3", "fact", "Rex is friendly.", day, ["t2|UserSummary|3"], ["t2"]), // shares a Bronze chunk with s1, cited by nothing
        };
        string reply = "{\"facts\":[{\"fact\":\"Rex is a beagle.\",\"kind\":\"fact\",\"statements\":[1]},{\"fact\":\"Rex was born in March.\",\"kind\":\"fact\",\"statements\":[2]}]}";

        var golds = ChunkDistilling.Distill("u1", "Rex", statements, ChunkDistilling.Parse(reply), day.AddDays(3), "a-model");
        var rows = golds.Select(gold => gold.Row).ToList();

        Assert.Equal(["Rex is a beagle."], rows.Select(row => row.Chunk));
        Assert.Equal(2L, rows[0].Count);
        Assert.Equal(["t1", "t2"], rows[0].TranscriptIds);
        Assert.Equal(["t1|UserSummary|0", "t2|UserSummary|3"], rows[0].ChunkKeys);
        Assert.Equal(["s1"], golds[0].Silver.Select(statement => statement.SilverId));
        Assert.Equal(["s1"], rows[0].SilverIds);
        Assert.Equal("person", ChunkDistilling.Speaker(statements[0].Author));
        Assert.Contains("Subject =~ \"Rex\" or Chunk has \"Rex\"", ChunkDistilling.SilverQuery("u1", " Rex "));
        Assert.Contains($"order by Naming desc, Created desc | take {ChunkRechunking.MostTurnsPerCall}", ChunkRechunking.BronzeQuery("u1", "Rex"));
        Assert.Contains($"| top {ChunkRechunking.MostChunksPerCall} by Created desc", ChunkRechunking.BronzeQuery("u1", "Rex"));
        Assert.DoesNotContain(ChunkRechunking.ReadThroughId, ChunkRechunking.BronzeQuery("u1", "Rex"));
        Assert.Contains("set_intersect(BronzeKeys, dynamic([\"t1|UserSummary|0\"]))", ChunkTiers.SourceSilverQuery([], ["t1|UserSummary|0"], "u1"));
    }

    // A Gold row that names its Silver is read by those ids and never by its Bronze keys, which a neighbour it did not cite may share; ids are quoted
    // and only the asker's are read.
    [Fact]
    public void GoldIsReadBackThroughTheSilverItNames()
    {
        string query = ChunkTiers.SourceSilverQuery(["s1", "s\"2"], ["t1|UserSummary|0"], "u1")!;

        Assert.Contains($"UserId == \"u1\" and SilverId in (\"s1\", {KustoText.Quote("s\"2")})", query);
        Assert.DoesNotContain("BronzeKeys", query);
        Assert.Null(ChunkTiers.SourceSilverQuery([], [], "u1"));
    }

    // A joke stays in Bronze: Re-Chunk reads none, by turn or by subject, and what it leaves is not counted as waiting, or a backlog would never empty.
    [Fact]
    public void AJokeIsNeverReadForSilverNorCountedAsLeft()
        => Assert.All([ChunkRechunking.BronzeQuery("u1"), ChunkRechunking.BronzeQuery("u1", "Rex"), SilverMaking.UnreadQuery("u1"), SilverMaking.UnreadCountQuery("u1"), SilverMaking.BronzeQuery("u1", ["t1"])],
            query => Assert.Contains("Kind !in (\"figurative\", \"joke\")", query));

    // The medallion's order: a distilled subject is picked again once Silver is rechunked after its newest Gold, by when it was rechunked rather
    // than when it was said, ahead of subjects never distilled, which go busiest first; a call with no subject takes the first of the same order.
    [Fact]
    public void TheMedallionDistillsSubjectsWithNewSilverFirstThenTheBusiestNeverDistilled()
    {
        string picks = ChunkDistilling.PicksQuery("u1", ChunkRefining.MostSubjectsPerRun);
        Assert.Contains("Fresh = sumif(array_length(TranscriptIds), isnull(Distilled) or Rechunked > Distilled)", picks);
        Assert.Contains("| where Fresh > 0", picks);
        Assert.Contains("| order by NeverDistilled asc, Fresh desc, Facts desc", picks);
        Assert.Contains($"| take {ChunkRefining.MostSubjectsPerRun}", picks);
        Assert.Equal(ChunkDistilling.PicksQuery("u1", 1), ChunkDistilling.PickQuery("u1"));
        Assert.Empty(KustoReservedWords.ReservedNamesBound(picks));
    }

    // A refine run starts no call past its budget, Silver's before Gold's, so the call ends before App Service's 230 seconds.
    [Fact]
    public void ARefineRunStartsNoCallPastItsBudget()
    {
        Assert.True(ChunkRefining.MayStart(TimeSpan.FromSeconds(89), ChunkRefining.SilverBudget));
        Assert.False(ChunkRefining.MayStart(ChunkRefining.SilverBudget, ChunkRefining.SilverBudget));
        Assert.True(ChunkRefining.SilverBudget < ChunkRefining.RunBudget);
        Assert.True(ChunkRefining.RunBudget + TimeSpan.FromSeconds(60) < TimeSpan.FromSeconds(230));
        Assert.True(SilverMaking.Longest < TimeSpan.FromSeconds(230));
        Assert.Equal("Refined: 40 turns read, 12 Silver written, Gold paused, 80 turns left", ChunkRefining.Summary(40, 12, 0, 0, 80));
    }

    // Re-Chunk makes a Bronze chunk stand alone from the turns before it: the prompt shows those turns, the fact names its subject by its plain
    // name, chunks that say the same fact make one row listing every chunk, and a chunk no fact cites passes without becoming Silver.
    [Fact]
    public void ASilverChunkStandsAloneAndListsEveryBronzeBehindIt()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var before = new List<ChunkRechunking.PriorTurn> { new("Rex went out in the yard this morning.", "Sounds fun for Rex.", day.AddDays(-1)) };
        var chunks = new List<ChunkRechunking.Bronze>
        {
            new("t1", TranscriptLanes.UserSummaryAuthor, 0, "fact", "She loves the snow.", day, before),
            new("t1", TranscriptLanes.UserSummaryAuthor, 1, "fact", "Okay.", day, before),
            new("t3", TranscriptLanes.UserSummaryAuthor, 0, "fact", "Rex loves snow.", day.AddDays(4), []),
        };
        string reply = "Here: {\"facts\":[{\"subject\":\"Rex\",\"fact\":\"Rex loves snow.\",\"kind\":\"fact\",\"lasting\":true,\"chunks\":[1]},"
            + "{\"subject\":\"the Rex\",\"fact\":\"rex loves  snow\",\"kind\":\"fact\",\"lasting\":true,\"chunks\":[3]}]} done";

        var outcome = ChunkRechunking.Gate("u1", chunks, ChunkRechunking.Parse(reply), day.AddDays(5), "a-model");

        var row = Assert.Single(outcome.Rows);
        Assert.Equal(("rex", "Rex loves snow.", 2L, day, true), (row.Subject, row.Chunk, row.Count, row.ValidFrom, row.Lasting));
        Assert.Equal(["t1|UserSummary|0", "t3|UserSummary|0"], row.BronzeKeys);
        Assert.Equal((null as DateTime?, true), (row.ValidTo, row.IsCurrent));
        Assert.Equal(["t1|UserSummary|1"], outcome.Passed);
        Assert.Empty(outcome.Quarantine);
        string prompt = ChunkRechunking.Prompt(chunks);
        Assert.Equal("Turn of 2026-12-01\n   Turn before, 2026-11-30: person: Rex went out in the yard this morning. | eve: Sounds fun for Rex.\n"
            + "1. [person, fact, said 2026-12-01] She loves the snow.\n2. [person, fact, said 2026-12-01] Okay.\nTurn of 2026-12-05\n3. [person, fact, said 2026-12-05] Rex loves snow.\n", prompt);
    }

    // A fact that fails a gate between Bronze and Silver is kept in the quarantine with its reason rather than lost, one row per reason.
    [Fact]
    public void ASilverChunkThatFailsAGateIsQuarantinedWithItsReason()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var chunks = new List<ChunkRechunking.Bronze>
        {
            new("t1", TranscriptLanes.UserSummaryAuthor, 0, "fact", "Rex is a beagle born in March.", day, []),
            new("t1", TranscriptLanes.EveSummaryAuthor, 0, "plan", "Rex should get long walks.", day, []),
        };
        var refinements = new List<ChunkRechunking.Refinement>
        {
            new("", "Rex is a beagle.", "fact", true, [1]),                                   // no subject
            new("Rex", "Rex is a beagle.", "fact", true, [9]),                                // a chunk number past the list
            new("Rex", "Rex needs long walks.", "plan", true, [1, 2]),                       // the person's words joined to eve's
            new("Rex", "She is a beagle.", "fact", true, [1]),                                // the subject left as a pronoun
            new("Rex", "Rex is a beagle. Rex was born in March.", "fact", true, [1]),         // two facts in one row
            new("Rex", "Rex was born on a certain date.", "fact", true, [1]),                 // the detail lost to a placeholder
            new("the old toys", "The old toys.", "fact", true, [1]),                          // its subject and nothing said of it
            new("Rex", "Rex is an example of a Gold fact.", "fact", true, [1]),               // talk of eve's build with the dog as its example
        };

        var outcome = ChunkRechunking.Gate("u1", chunks, refinements, day, "a-model");

        Assert.Empty(outcome.Rows);
        Assert.Equal([ChunkRechunking.NoSubject, ChunkRechunking.NoBronze, ChunkRechunking.MixedSpeakers, ChunkRechunking.SubjectUnnamed, ChunkRechunking.MoreThanOneFact,
            ChunkRechunking.Placeholder, ChunkRechunking.NothingSaid, ChunkRechunking.AboutEve], outcome.Quarantine.Select(row => row.Reason));
    }

    // More than half of a person's new Silver facts were quarantined for joining speakers, because Haiku cites the turn's own summary beside the chunk it
    // retells: the summary is no second speaker, and stands behind a fact only when neither side's own chunk does.
    [Theory]
    [InlineData(new[] { 1, 3 }, new[] { "t1|UserSummary|0" })]   // the person's chunk and the turn's summary
    [InlineData(new[] { 2, 3 }, new[] { "t1|EveSummary|0" })]    // eve's chunk and the turn's summary
    [InlineData(new[] { 3 }, new[] { "t1|TurnSummary|0" })]      // the turn's summary alone
    [InlineData(new[] { 1, 2, 3 }, new string[0])]                // the person's words joined to eve's, still refused
    public void ATurnsSummaryIsNotASecondSpeaker(int[] cited, string[] behind)
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var chunks = new List<ChunkRechunking.Bronze>
        {
            new("t1", TranscriptLanes.UserSummaryAuthor, 0, "fact", "Rex loves snow.", day, []),
            new("t1", TranscriptLanes.EveSummaryAuthor, 0, "fact", "Rex loves snow.", day, []),
            new("t1", TranscriptLanes.TurnSummaryAuthor, 0, "summary", "They talked about Rex and snow.", day, []),
        };

        var outcome = ChunkRechunking.Gate("u1", chunks, [new("Rex", "Rex loves snow.", "fact", true, cited)], day, "a-model");

        Assert.Equal(behind, outcome.Rows.SelectMany(row => row.BronzeKeys));
        Assert.Equal(behind.Length == 0 ? [ChunkRechunking.MixedSpeakers] : Array.Empty<string>(), outcome.Quarantine.Select(row => row.Reason));
    }

    // Three in four of a person's new Silver facts were quarantined because the subject's words stood in another order or number: a fact names its
    // subject when it holds each of the subject's words, and a pronoun in its place still fails.
    [Theory]
    [InlineData("Each lexicon tool takes only the lexicon's name.", "lexicon tools", true)]      // plural subject, singular in the fact
    [InlineData("The author of the midterm gave every deck.", "midterm's author", true)]         // the same words in another order, a possessive
    [InlineData("The Costs page shows tokens by day.", "Costs page", true)]                      // word for word
    [InlineData("start_evaluation returns a run id.", "start_evaluation", true)]                 // a tool's name, underscore kept
    [InlineData("They take only a name.", "lexicon tools", false)]                               // a pronoun in the subject's place
    [InlineData("15 of 16 questions were right.", "midterm questions", false)]                   // part of the subject left out
    [InlineData("A catalog was sent.", "cat", true)]                                             // inside another word, allowed as before
    public void AFactNamesItsSubjectInAnyOrderOrNumber(string fact, string subject, bool names)
        => Assert.Equal(names, ChunkRechunking.NamesSubject(fact, subject));

    // Facts refused by an older gate are behind the read-through mark and are never made again, so each is judged again from the quarantine: today's
    // gates let it through with the Bronze behind it, or refuse it still.
    [Theory]
    [InlineData("lexicon tools", "Each lexicon tool takes only the lexicon's name.", "UserSummary", "")]       // refused for a plural, let through now
    [InlineData("rex", "Rex loves snow.", "UserSummary,TurnSummary", "")]                                      // refused for the turn's summary, let through now
    [InlineData("rex", "Rex loves snow.", "UserSummary,EveSummary", ChunkRechunking.MixedSpeakers)]            // two speakers, refused still
    [InlineData("rex", "She loves snow.", "UserSummary", ChunkRechunking.SubjectUnnamed)]                       // a pronoun, refused still
    public void ARefusedFactIsJudgedAgainByTodaysGates(string subject, string fact, string authors, string reason)
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var refused = authors.Split(',').Select(author => new ChunkRegating.Refused(subject, fact, new ChunkRechunking.Bronze("t1", author, 0, "plan", "", day, []))).ToList();

        var outcome = ChunkRegating.Judge("u1", refused, day.AddDays(9), "a-model");

        Assert.Equal(reason.Length > 0 ? [reason] : Array.Empty<string>(), outcome.Quarantine.Select(row => row.Reason));
        Assert.Equal(reason.Length > 0 ? [] : new[] { (fact, "plan", day, "t1|UserSummary|0") }, outcome.Rows.Select(row => (row.Chunk, row.Kind, row.ValidFrom, row.BronzeKeys.Single())));
        Assert.Empty(KustoReservedWords.ReservedNamesBound(ChunkRegating.RefusedQuery("u1")));
    }

    // A run's Re-Chunk budget goes to the first person with a backlog, longest unread first, and none of it to a trial's made-up people, whose Silver nothing reads.
    [Fact]
    public void ARefineRunReadsRealPeopleAloneLongestUnreadFirst()
    {
        string people = ChunkRefining.PeopleQuery;
        Assert.Contains($"and UserId !startswith '{TrialRequests.TrialIdPrefix}'", people);
        Assert.Contains("| order by LastRead asc nulls first", people);
        Assert.Empty(KustoReservedWords.ReservedNamesBound(people));
    }

    // Silver and Gold had no vector, so neither could be found by meaning; every run gives the newest that lack one theirs, and one that fails waits for the next
    // run without failing this one, whose memories are written.
    [Theory]
    [InlineData(2, "", 2, 5)]             // both given one, five of seven still waiting
    [InlineData(1, "", 1, 6)]             // one refused, so it waits too
    [InlineData(0, "", 0, 7)]             // the allowance is spent
    [InlineData(2, "hub is full", 0, 7)]  // the send failed, so none counts as given
    public async Task ARefineRunGivesMemoriesTheirVectors(int embedded, string sendFails, int given, int waiting)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var tools = new maas.Functions.OperationalTools(
            (csl, _) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(csl == MemoryVectors.MissingQuery
                ? Rows("{\"Entity\":\"Rex loves snow.\",\"Waiting\":7}", "{\"Entity\":\"the ship sails at noon\",\"Waiting\":7}") : Rows())),
            now: () => new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero),
            sendRecords: (bodies, _) =>
            {
                if (sendFails.Length > 0)
                    throw new InvalidOperationException(sendFails);
                sent.AddRange(bodies.Select(body => System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject()));
                return Task.CompletedTask;
            },
            embed: (texts, _) => Task.FromResult<IReadOnlyList<maas.Functions.TextEmbedding>>(texts.Select((_, index) =>
                index < embedded ? new maas.Functions.TextEmbedding([0.1234567, 1], "") : new maas.Functions.TextEmbedding(null, "slow down")).ToArray()));

        var answer = await tools.RefineChunksAsync(new System.Text.Json.Nodes.JsonObject(), CancellationToken.None);

        Assert.Equal((given, waiting), (answer!["vectorsGiven"]!.GetValue<int>(), answer["vectorsWaiting"]!.GetValue<int>()));
        Assert.Equal(new[] { "Rex loves snow.", "the ship sails at noon" }.Take(given), sent.Select(row => row["Entity"]!.GetValue<string>()));
        Assert.All(sent, row => Assert.Equal((SendEvent.EntityVectorKind, 0.12346), (row[SendEvent.RecordKindField]!.GetValue<string>(), row["Embedding"]![0]!.GetValue<double>())));
        Assert.Empty(KustoReservedWords.ReservedNamesBound(MemoryVectors.MissingQuery));
    }

    // One read is asked in calls of whole turns side by side, so the mark can stand after any of them; a longer turn is a call of its own.
    [Theory]
    [InlineData("10,10,10,10,10", "40,10")]         // full at forty chunks
    [InlineData("1,1,1,1,1,1,1", "6,1")]            // full at six turns
    [InlineData("5,90,5", "5,90,5")]                // a turn longer than a call stands alone
    [InlineData("", "")]                            // nothing to read
    public void AReadIsAskedInCallsOfWholeTurns(string turns, string calls)
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var read = turns.Split(',', StringSplitOptions.RemoveEmptyEntries).SelectMany((held, turn) => Enumerable.Range(0, int.Parse(held))
            .Select(position => new ChunkRechunking.Bronze($"t{turn}", TranscriptLanes.UserSummaryAuthor, position, "fact", "Rex loves snow.", day.AddMinutes(turn), []))).ToList();

        Assert.Equal(calls, string.Join(",", ChunkRechunking.Batches(read).Select(call => call.Count)));
        Assert.Contains($"| where Through <= {ChunkRechunking.MostChunksPerCall * 3} or Through == Held | take {ChunkRechunking.MostTurnsPerCall * 3} |", ChunkRechunking.BronzeQuery("u1", batches: 3));
    }

    // Silver ran three days behind and only a person reading the rows by chance saw it: each run says how far behind it is.
    [Theory]
    [InlineData(20, 20)]   // the oldest turn waiting landed twenty minutes ago
    [InlineData(null, 0)]  // none waits
    public void ARunSaysHowFarBehindMemoryIs(int? oldest, int behind)
    {
        var now = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(TimeSpan.FromMinutes(behind), ChunkRefining.Behind(now, oldest is { } minutes ? now.AddMinutes(-minutes) : null));
        Assert.Equal("refine_chunks: Silver 73 h 5 min behind with 170 turns left, for u1", ChunkRefining.BehindLine("u1", new TimeSpan(73, 5, 0), 170));
    }

    // Re-Chunk runs on the restate model Deploy All wrote, not a constant, so a Silver row and the read-through mark name the model that made them.
    [Fact]
    public void ARechunkedRowNamesTheModelItWasMadeBy()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var chunks = new List<ChunkRechunking.Bronze> { new("t1", TranscriptLanes.UserSummaryAuthor, 0, "fact", "Rex loves snow.", day, []) };
        var refinements = new List<ChunkRechunking.Refinement> { new("Rex", "Rex loves snow.", "fact", true, [1]) };

        var row = Assert.Single(ChunkRechunking.Gate("u1", chunks, refinements, day, "claude-sonnet-5-5").Rows);

        Assert.Equal(("claude-sonnet-5-5", "claude-sonnet-5-5"), (row.Model, ChunkRechunking.ReadThrough("u1", chunks, day, "claude-sonnet-5-5").Model));
    }

    // "Blu was born on a certain date" reached Gold: a fact whose detail a placeholder stands in for is matched as whole words, never inside another word.
    [Theory]
    [InlineData("Rex was born on a certain date.", "a certain")]      // the Gold row that was found
    [InlineData("Someone gave Rex a collar.", "someone")]             // a person left unnamed, at the start and in capitals
    [InlineData("Rex hid something.", "something")]                   // a thing left unnamed, before the stop
    [InlineData("Rex was born on March 3.", "")]                      // the detail said
    [InlineData("Rex is a certainty at the vet.", "")]                // a placeholder's letters inside another word
    public void APlaceholderIsFoundAsWholeWords(string fact, string placeholder)
        => Assert.Equal(placeholder, ChunkRechunking.PlaceholderIn(fact));

    // Talk of building eve that used a dog as its example became Silver and Gold about the dog: a fact naming a term of eve's build is about eve.
    [Theory]
    [InlineData("Re-Chunk turns she's a beagle into Rex is a beagle.", "Rex", "Re-Chunk")]   // the Silver row that was found
    [InlineData("Rex's birthday reaches Gold.", "rex", "Gold")]                              // a tier at the stop
    [InlineData("Rex wears a gold collar.", "Rex", "")]                                       // gold as a colour, in lower case
    [InlineData("Re-Chunk names the subject of every fact.", "eve", "")]                     // a fact about eve herself
    [InlineData("Silver is Rex's sister.", "Silver", "")]                                     // a term that is the subject's own name
    public void ATermOfEvesBuildIsFoundWithItsCapitals(string fact, string subject, string term)
        => Assert.Equal(term, ChunkRechunking.BuildTermIn(fact, subject));

    // Gold never reads or writes talk of eve's build about the subject, so Silver made before Re-Chunk's gate cannot carry it into Gold.
    [Fact]
    public void TalkOfEvesBuildIsLeftOutOfGold()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var statements = new List<ChunkDistilling.Statement>
        {
            new("t1", "user", 0, "fact", "Rex is a beagle.", day),
            new("t2", "user", 0, "fact", "Rex's birthday reaches Gold.", day.AddDays(1)),
            new("t3", "user", 0, "fact", "Rex is a beagle born in spring.", day.AddDays(2)),
        };
        var distillates = ChunkDistilling.Parse("{\"facts\":[{\"fact\":\"Rex's birthday reaches Gold.\",\"statements\":[1,3]},{\"fact\":\"Rex is a beagle.\",\"statements\":[1,3]}]}");

        Assert.Equal(["Rex is a beagle.", "Rex is a beagle born in spring."], ChunkDistilling.AboutTheSubject(statements, "Rex").Select(statement => statement.Chunk));
        Assert.Equal(["Rex is a beagle."], ChunkDistilling.Rows("u1", "Rex", statements, distillates, day, "a-model").Select(row => row.Chunk));
        Assert.Equal(new[] { ("Rex's birthday reaches Gold.", ChunkRechunking.AboutEve + ": Gold") }, ChunkDistilling.LeftOut(distillates, "Rex"));
    }

    // eve's line about filing advice under the asker's name reached a dog's Gold from two chunks of one turn about eve's build: a fact said in one turn
    // is left out and listed with its reason, while two chunks of two turns still make Gold.
    [Fact]
    public void AFactSaidInOneTurnIsLeftOutOfGold()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var statements = new List<ChunkDistilling.Statement>
        {
            ChunkDistilling.Statement.FromSilver("s1", "opinion", "Filing advice about Rex under the asker's name is a defect.", day, ["t1|EveSummary|23"], ["t1"]),
            ChunkDistilling.Statement.FromSilver("s2", "opinion", "Advice about Rex filed under the asker is a defect.", day, ["t1|EveSummary|24"], ["t1"]),
            ChunkDistilling.Statement.FromSilver("s3", "fact", "Rex is a beagle.", day, ["t1|EveSummary|2"], ["t1"]),
            ChunkDistilling.Statement.FromSilver("s4", "fact", "Rex is a beagle pup.", day.AddDays(1), ["t2|EveSummary|1"], ["t2"]),
        };
        var distillates = ChunkDistilling.Parse("{\"facts\":[{\"fact\":\"Filing advice about Rex under the asker's name is a defect.\",\"statements\":[1,2]},"
            + "{\"fact\":\"Rex is a beagle.\",\"statements\":[3,4]}]}");

        Assert.Equal(["Rex is a beagle."], ChunkDistilling.Rows("u1", "Rex", statements, distillates, day, "a-model").Select(row => row.Chunk));
        Assert.Equal(new[] { ("Filing advice about Rex under the asker's name is a defect.", ChunkDistilling.OneTurn) }, ChunkDistilling.LeftOut(distillates, "Rex", statements));
        Assert.Empty(ChunkDistilling.LeftOut(distillates, "Rex"));
    }

    // A distilled fact standing on a placeholder never reaches Gold, and distill_chunks lists it with its reason instead.
    [Fact]
    public void ADistilledFactStandingOnAPlaceholderIsLeftOutOfGold()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var statements = new List<ChunkDistilling.Statement>
        {
            new("t1", "user", 0, "fact", "Rex was born on a certain date.", day),
            new("t2", "user", 0, "fact", "Rex is a beagle born in spring.", day.AddDays(1)),
        };
        var distillates = ChunkDistilling.Parse("{\"facts\":[{\"fact\":\"Rex was born on a certain date.\",\"statements\":[1,2]},{\"fact\":\"Rex is a beagle.\",\"statements\":[1,2]}]}");

        Assert.Equal(["Rex is a beagle."], ChunkDistilling.Rows("u1", "Rex", statements, distillates, day, "a-model").Select(row => row.Chunk));
        Assert.Equal(new[] { ("Rex was born on a certain date.", ChunkRechunking.Placeholder + ": a certain") }, ChunkDistilling.LeftOut(distillates));
    }

    // A later turn that says a fact Silver holds reopens it as a new version with every Bronze chunk behind both and the earliest ValidFrom; one
    // whose chunks are already behind the current version writes nothing.
    [Fact]
    public void ALateTurnReopensItsSilverFactAsANewVersion()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        string id = ChunkRechunking.SilverIdOf("u1", "rex", "Rex loves snow.");
        Assert.Equal(id, ChunkRechunking.SilverIdOf("u1", ChunkRechunking.Subject("The Rex."), "rex  loves snow"));
        var held = new ChunkRechunking.SilverRow("u1", id, "rex", "Rex loves snow.", "fact", true, 1, ["t1|UserSummary|0"], ["t1"], day.AddDays(2), null, true, "a-model", day.AddDays(3));
        var late = held with { BronzeKeys = ["t0|UserSummary|2"], TranscriptIds = ["t0"], ValidFrom = day, Rechunked = day.AddDays(4) };

        var written = ChunkRechunking.Revise([held], [late, held with { Rechunked = day.AddDays(4) }]);

        var version = Assert.Single(written);
        Assert.Equal((2L, day, day.AddDays(4)), (version.Count, version.ValidFrom, version.Rechunked));
        Assert.Equal(["t0|UserSummary|2", "t1|UserSummary|0"], version.BronzeKeys);
        // A mend made before mends had vectors is written once more to be given one, and no more after that.
        Assert.Single(ChunkRechunking.Revise([held], [held with { Mended = true }]));
        Assert.Empty(ChunkRechunking.Revise([held with { Mended = true }], [held with { Mended = true }]));
    }

    // "The document is still two pages" said on ten days made ten Silver facts, one behind each. A fact the reply says repeats a known one becomes a new version of
    // it, unless code finds another figure, name, denial or speaker, or the number names nothing known: a second row costs less than a wrong join.
    [Theory]
    [InlineData("The sheet is still two pages.", 1, "UserSummary", true)]               // other words, the same thing
    [InlineData("The sheet is still 2 pages.", 1, "UserSummary", true)]                 // a figure written out and not
    [InlineData("The sheet is still three pages.", 1, "UserSummary", false)]            // another figure
    [InlineData("The sheet is not two pages.", 1, "UserSummary", false)]                // denied
    [InlineData("The MuseNet sheet is still two pages.", 1, "UserSummary", false)]      // another named thing
    [InlineData("The sheet is still two pages.", 1, "EveSummary", false)]               // another speaker
    [InlineData("The sheet is still two pages.", 7, "UserSummary", false)]              // a number past the list
    [InlineData("The sheet is still two pages.", 0, "UserSummary", false)]              // no repeat claimed
    public void AFactSaidAgainJoinsTheSilverThatSaysIt(string fact, int number, string author, bool joins)
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        const string words = "The document is still two pages.";
        var held = new ChunkRechunking.SilverRow("u1", ChunkRechunking.SilverIdOf("u1", "document", words), "document", words, "fact", false, 1, ["t0|UserSummary|1"], ["t0"], day.AddDays(-3), null, true, "", day.AddDays(-3));
        var chunks = new List<ChunkRechunking.Bronze> { new("t1", author, 1, "fact", fact, day, []) };
        string reply = $$"""{"facts":[{"subject":"sheet","fact":"{{fact}}","kind":"fact","lasting":false,"chunks":[1],"known":{{number}}}]}""";

        var made = ChunkRechunking.Gate("u1", chunks, ChunkRechunking.Parse(reply), day, "a-model", known: [held]).Rows;
        var written = Assert.Single(ChunkRechunking.Revise(made.Any(row => row.SilverId == held.SilverId) ? [held] : [], made));

        Assert.Equal(joins ? (words, 2, day.AddDays(-3)) : (fact, 1, day), (written.Chunk, written.TranscriptIds.Count, written.ValidFrom));
        Assert.Contains("Already known\n   Known 1. [person, about document] The document is still two pages.\nTurn of", ChunkRechunking.Prompt(chunks, [held]));
        Assert.StartsWith("Turn of", ChunkRechunking.Prompt(chunks, []));
    }

    // On the test copy Haiku called an offer of three colours a repeat of an offer of three others, and nothing in code stood against it.
    [Theory]
    [InlineData("eve offered red, black or gold as a color for the boat.", "eve offered blue, green or white as a color for the boat.", false, "other things listed")]
    [InlineData("eve offered blue, green or white as a color.", "The colors eve offered are green, white and blue.", true, "the same things in another order")]
    [InlineData("The gate needs a hinge and a latch.", "The gate needs a hinge and a bolt.", false, "one thing of two is another")]
    [InlineData("The boat is called Marigold.", "The person's boat is named Marigold.", true, "nothing listed")]
    public void ASentenceThatListsOtherThingsIsAnotherFact(string one, string other, bool same, string equivalenceClass)
        => Assert.True(KnownSilver.SaysTheSame(one, other) == same && KnownSilver.SaysTheSame(other, one) == same, equivalenceClass);

    // A chunk that took "them" for the wrong thing was rewritten into Silver as it stood, since nothing showed Haiku the words it was made from. A misread
    // chunk is quarantined under its own words and key, stands behind what was meant alone, and never behind a fact that repeats it.
    [Theory]
    [InlineData("""{"chunk":1,"subject":"old toys","fact":"Alex wants the old toys thrown out."}""", "Alex wants the old toys thrown out.;Alex asked how the cats are.", 1)] // what was meant is known
    [InlineData("""{"chunk":1,"subject":"","fact":""}""", "Alex wants the cats thrown out.;Alex asked how the cats are.", 0)] // called wrong with nothing meant, as true questions were
    [InlineData("""{"chunk":1,"subject":"cats","fact":"alex wants the cats  thrown out"}""", "Alex wants the cats thrown out.;Alex asked how the cats are.", 0)] // mended to its own words
    [InlineData("""{"chunk":9,"subject":"cats","fact":"Alex likes cats."}""", "Alex wants the cats thrown out.;Alex asked how the cats are.", 0)] // a number past the list
    [InlineData("", "Alex wants the cats thrown out.;Alex asked how the cats are.", 0)]                                 // nothing wrong
    public void AMisreadChunkIsMendedInSilverAndQuarantined(string wrong, string silver, int misread)
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var chunks = new List<ChunkRechunking.Bronze>
        {
            new("t1", TranscriptLanes.UserSummaryAuthor, 0, "preference", "Alex wants the cats thrown out.", day, []),
            new("t1", TranscriptLanes.UserSummaryAuthor, 1, "question", "Alex asked how the cats are.", day, []),
        };
        string reply = "{\"wrong\":[" + wrong + "],\"facts\":[{\"subject\":\"Alex\",\"fact\":\"Alex wants the cats thrown out.\",\"kind\":\"fact\",\"lasting\":true,\"chunks\":[1]},"
            + "{\"subject\":\"Alex\",\"fact\":\"Alex asked how the cats are.\",\"kind\":\"fact\",\"lasting\":false,\"chunks\":[1,2]}]}";

        var outcome = ChunkRechunking.Gate("u1", chunks, ChunkRechunking.Parse(reply), day, "a-model", misreadings: ChunkRechunking.ParseWrong(reply));

        Assert.Equal(silver.Split(';'), outcome.Rows.Select(row => row.Chunk));
        Assert.Equal(misread == 0 ? 2 : 1, outcome.Rows[^1].Count);
        Assert.Empty(outcome.Passed);
        var kept = outcome.Quarantine.Where(row => row.Reason == ChunkRechunking.Misread).ToList();
        Assert.Equal(misread, kept.Count);
        Assert.All(kept, row => Assert.Equal(("Alex wants the cats thrown out.", "t1|UserSummary|0"), (row.Chunk, Assert.Single(row.BronzeKeys))));
        Assert.Equal(misread, outcome.Quarantine.Count);
        // What was meant alone is a mend, which is given a vector, since recall never reaches it through the chunk it mends.
        Assert.Equal(outcome.Rows.Select(row => row.Chunk == "Alex wants the old toys thrown out."), outcome.Rows.Select(row => row.Mended));
    }

    // Silver made from a misread chunk before it was found wrong is ended, not deleted, and a fact the same call made again is left standing.
    [Fact]
    public void SilverStandingOnMisreadChunksIsEndedUnlessMadeAgain()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var wrong = new ChunkRechunking.SilverRow("u1", "s1", "alex", "Alex wants the cats thrown out.", "fact", true, 1, ["t1|UserSummary|0"], ["t1"], day, null, true, "a-model", day);
        var again = wrong with { SilverId = "s2", Chunk = "Alex wants the old toys thrown out." };

        var ended = Assert.Single(ChunkRechunking.Ended([wrong, again], [again with { Rechunked = day.AddDays(1) }], day.AddDays(1)));

        Assert.Equal(("s1", false, day.AddDays(1), day.AddDays(1), day), (ended.SilverId, ended.IsCurrent, ended.ValidTo, ended.Rechunked, ended.ValidFrom));
        Assert.EndsWith("| where coalesce(IsCurrent, true)", ChunkRechunking.CurrentRows);
        // The two chunks behind one wrong fact are often read in different calls, so those found before count beside this call's; only Silver standing on a
        // chunk this call read is asked for, or each new misread chunk ended every mend made before it.
        string standing = ChunkRechunking.StandingOnQuery("u1", ["t1|UserSummary|0", "t1|UserSummary|1"], ["t1|UserSummary|0", "t1|UserSummary|0"]);
        Assert.Contains("let Read = dynamic([\"t1|UserSummary|0\", \"t1|UserSummary|1\"]);", standing);
        Assert.Contains("let Answered = set_union(coalesce(Before, dynamic([])), dynamic([\"t1|UserSummary|0\"]));", standing);
        Assert.Contains("| where array_length(set_intersect(BronzeKeys, Read)) > 0 and array_length(set_difference(BronzeKeys, Answered)) == 0", standing);
        Assert.Empty(KustoReservedWords.ReservedNamesBound(standing));
        Assert.Contains($"Reason !in (\"{ChunkRechunking.Misread}\", \"{ChunkRechunking.BorneOut}\")", ChunkRegating.RefusedQuery("u1"));
    }

    // A subject's call reads chunks a second time: the mend is written with its vector, an earlier wording of what it made again is ended, and a chunk
    // once called misread that is not this time is written as borne out, so recall reads it again.
    [Theory]
    [InlineData(true, "[0.1,0.2]", "", "toys")]                       // the mend is embedded
    [InlineData(false, null, "Foundry answered 429", "toys")]         // it is not, so it is written without a vector and the answer says why
    [InlineData(true, "[0.1,0.2]", "", "")]                           // read again in turn order, under a new read-through mark, which is written too
    public async Task AChunkReadAgainIsGoneByItsNewestReading(bool embeds, string? vector, string refusal, string subject)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        const string turn = "\"TranscriptId\":\"t1\",\"Author\":\"UserSummary\",\"Kind\":\"fact\",\"Created\":\"2026-12-01T00:00:00Z\"";
        Task<IReadOnlyList<KustoRow>> Query(string csl, CancellationToken token) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(
            csl.StartsWith("let Latest", StringComparison.Ordinal) || csl.StartsWith("let Since", StringComparison.Ordinal) ? Rows($"{{{turn},\"Position\":0,\"Chunk\":\"Alex wants the cats thrown out.\"}}", $"{{{turn},\"Position\":1,\"Chunk\":\"Alex likes toys.\"}}")
            : csl.StartsWith("let Read", StringComparison.Ordinal) ? Rows("{\"SilverId\":\"old\",\"Subject\":\"alex\",\"Chunk\":\"Alex is fond of toys.\",\"BronzeKeys\":[\"t1|UserSummary|1\"],\"TranscriptIds\":[\"t1\"]}")
            : csl.StartsWith($"union ({EveTables.SilverQuarantine}", StringComparison.Ordinal) ? Rows("{\"Key\":\"t1|UserSummary|1\"}", "{\"Key\":\"t9|UserSummary|1\"}")
            : Rows()));
        const string reply = """{"wrong":[{"chunk":1,"subject":"Alex","fact":"Alex wants the old toys thrown out.","kind":"preference"}],"facts":[{"subject":"Alex","fact":"Alex likes toys.","kind":"fact","lasting":true,"chunks":[2]}]}""";
        var tools = new maas.Functions.OperationalTools(Query, now: () => new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero),
            sendRecords: (records, _) => { sent.AddRange(records.Select(record => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(record)!)); return Task.CompletedTask; },
            rechunk: (_, _, _, _) => Task.FromResult((reply, string.Empty)),
            embed: (texts, _) => Task.FromResult<IReadOnlyList<maas.Functions.TextEmbedding>>(texts.Select(_ => new maas.Functions.TextEmbedding(embeds ? [0.1000001, 0.2] : null, refusal)).ToList()));

        var answer = await tools.RechunkChunksAsync(new System.Text.Json.Nodes.JsonObject { [maas.Functions.NameAskingUser.UserIdField] = "u1", [ChunkDistilling.SubjectField] = subject }, CancellationToken.None);

        System.Text.Json.Nodes.JsonObject Sent(string chunk) => Assert.Single(sent, record => record["Chunk"]!.GetValue<string>() == chunk);
        Assert.Equal(vector, Sent("Alex wants the old toys thrown out.")["Embedding"]?.ToJsonString());
        Assert.Equal(ChunkRechunking.Misread, Sent("Alex wants the cats thrown out.")["Reason"]!.GetValue<string>());
        Assert.False(Sent("Alex is fond of toys.")["IsCurrent"]!.GetValue<bool>());
        Assert.Equal([ChunkRechunking.BorneOut], sent.Where(record => record["BronzeKeys"]?.ToJsonString() == "[\"t1|UserSummary|1\"]" && record["Reason"] is not null).Select(record => record["Reason"]!.GetValue<string>()));
        Assert.Equal(subject.Length > 0 ? 5 : 6, sent.Count);
        Assert.EndsWith("1 of them misread chunks, 1 chunks once called misread borne out, 1 earlier Silver ended" + (embeds ? string.Empty : $"; mends written without a vector: {refusal}"), answer!["message"]!.GetValue<string>());
    }

    // A Silver or Gold node is routed by its kind and typed by its table's columns, so a field named otherwise than its column would land empty and say nothing.
    [Theory]
    [InlineData(false)] // a Silver node
    [InlineData(true)] // a Gold node
    public void ANodeAboveBronzeLandsWithItsWholeLineage(bool gold)
    {
        var day = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);
        string[] bronze = [NodeTiers.BronzeNodeId("t1", "User", "rex"), NodeTiers.BronzeNodeId("t2", "User", "rexy")];
        object node = gold
            ? new NodeTiers.GoldNode("u1", "g1", "Rex", ["Rex", "Rexy"], "dog", ["s1"], bronze, ["t1|UserSummary|0"], ["t1", "t2"], true, "a-model", day)
            : new NodeTiers.SilverNode("u1", "s1", "Rex", ["rex", "rexy"], "name", bronze, ["t1|UserSummary|0"], ["t1", "t2"], true, "a-model", day);
        var (table, kind) = gold ? (EveTables.GoldNodes, SendEvent.GoldNodeKind) : (EveTables.SilverNodes, SendEvent.SilverNodeKind);

        var sent = System.Text.Json.Nodes.JsonNode.Parse(SendEvent.Encode(node, kind))!.AsObject();

        var definition = Assert.Single(DataExplorerTables.Tables(), each => each.Name == table);
        Assert.Equal(definition.Columns.Select(column => column.Split(':')[0].Trim()).Append(SendEvent.RecordKindField), sent.Select(field => field.Key));
        Assert.Contains(definition.Commands, command => command.Command.Contains($"'{kind}'", StringComparison.Ordinal) || command.Command.Contains($"\"{kind}\"", StringComparison.Ordinal));
        Assert.Equal(["t1|User|rex", "t2|User|rexy"], sent["BronzeNodeIds"]!.AsArray().Select(id => id!.GetValue<string>()));
    }

    // Silver's first job on nodes: a word is judged where it was said, so fall the action is marked and fall the season stands. A reply that is not whole marks nothing,
    // or a cut one would call every word after it a thing; one entry that can't be read costs its own word alone, which waits to be read again.
    [Theory]
    [InlineData("""{"wrong":[{"number":1,"why":"action"}]}""", "", "fall:False:action,fall:True:,europe:True:not said in these letters", "an action is marked, a season stands, and a word not said as written is never asked about")]
    [InlineData("""{"wrong":[]}""", "", "fall:True:,fall:True:,europe:True:not said in these letters", "nothing is wrong")]
    [InlineData("""{"wrong":[{"number":1,"why":"act""", "", "europe:True:not said in these letters", "a reply cut short")]
    [InlineData("""{"wrong":[{"number":7,"why":"action"}]}""", "", "fall:True:,fall:True:,europe:True:not said in these letters", "a number that was never asked")]
    [InlineData("""{"wrong":[{"number":1,"why":"because he said so"}]}""", "", "fall:True:,europe:True:not said in these letters", "a reason that is none of the four")]
    [InlineData("", "overloaded", "europe:True:not said in these letters", "the model did not answer")]
    public async Task AWordOnTheGraphIsJudgedWhereItWasSaid(string reply, string failure, string expected, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        string prompt = "", asked = "";
        var tools = new maas.Functions.OperationalTools(
            (csl, _) => { asked = csl; return Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(Rows(
                "{\"NodeId\":\"fall\",\"TranscriptId\":\"t1\",\"Prompt\":\"I'm done. Let the chips fall where they may! Ok\"}",
                "{\"NodeId\":\"fall\",\"TranscriptId\":\"t2\",\"Prompt\":\"Rex was born last Fall.\"}",
                "{\"NodeId\":\"europe\",\"TranscriptId\":\"t3\",\"Prompt\":\"European trains\"}"))); },
            now: () => new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero),
            sendRecords: (records, _) => { sent.AddRange(records.Select(record => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(record)!)); return Task.CompletedTask; },
            judgeNodes: (_, _, words, _) => { prompt = words; return Task.FromResult((reply, failure, 10L, 2L)); });

        var answer = await tools.JudgeNodesAsync(new System.Text.Json.Nodes.JsonObject { [maas.Functions.NameAskingUser.UserIdField] = "u1", [NodeJudging.WordField] = " Fall " }, CancellationToken.None);

        Assert.Equal("<words>\n1. [fall] Let the chips fall where they may!\n2. [fall] Rex was born last Fall.\n</words>\n", prompt);
        Assert.Contains("NodeId == \"fall\"", asked, StringComparison.Ordinal);
        Assert.Equal(expected.Split(',').Order(), sent.Select(row => $"{row["NodeId"]}:{(row["IsThing"]!.GetValue<bool>() ? "True" : "False")}:{row["Reason"]}").Order());
        Assert.All(sent, row => Assert.Equal((SendEvent.NodeVerdictKind, "u1"), (row[SendEvent.RecordKindField]!.GetValue<string>(), row["UserId"]!.GetValue<string>())));
        Assert.True(answer!["message"]!.GetValue<string>().StartsWith(expected.Split("fall").Length - 1 is > 0 and int judged ? $"{judged} words judged" : "Judging failed", StringComparison.Ordinal), $"{equivalenceClass}: {answer}");
    }

    // Asked only to count, it says how many words wait and asks no model, so a pass is priced before it runs.
    [Fact]
    public async Task CountingTheWordsToJudgeAsksNoModelAndWritesNothing()
    {
        var tools = new maas.Functions.OperationalTools(
            (_, _) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(Rows("{\"Mentions\":90,\"EitherWay\":40,\"ToRead\":12,\"Words\":5,\"Read\":3,\"Wrong\":1}"))),
            sendRecords: (_, _) => throw new InvalidOperationException("nothing is written"), judgeNodes: (_, _, _, _) => throw new InvalidOperationException("no model is asked"));

        var answer = await tools.JudgeNodesAsync(new System.Text.Json.Nodes.JsonObject { [maas.Functions.NameAskingUser.UserIdField] = "u1", [NodeJudging.CountOnlyField] = true }, CancellationToken.None);

        Assert.Equal((90, 12, 5, 1), (answer!["waiting"]!.GetValue<int>(), answer["toRead"]!.GetValue<int>(), answer["wordsToRead"]!.GetValue<int>(), answer["wrong"]!.GetValue<int>()));
        Assert.Empty(KustoReservedWords.ReservedNamesBound(NodeJudging.CountQuery("u1")));
        Assert.Empty(KustoReservedWords.ReservedNamesBound(NodeJudging.NextQuery("u1", "fall", 100)));
    }

    // Made-up turns of one person as Data Explorer would give them back: Rex named in two turns, a dog that is Rex in one and Bella in the other, and a fall that is no thing.
    private static Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> NodeRows(string silver = "", string gold = "", List<string>? asked = null, string close = "")
        => (csl, _) =>
        {
            asked?.Add(csl);
            string rows = csl.Contains("Row = 'own'", StringComparison.Ordinal) ? Rows(
                    "{\"Row\":\"before\",\"TranscriptId\":\"t1\",\"Timestamp\":\"2026-12-01T00:00:00Z\",\"Prompt\":\"Guess who <b>chewed</b> it.\",\"Response\":\"Who?\"}",
                    "{\"Row\":\"own\",\"TranscriptId\":\"t1\",\"Timestamp\":\"2026-12-01T00:01:00Z\",\"Prompt\":\"Rex is a good dog. Let the chips fall.\",\"Response\":\"\"}",
                    "{\"Row\":\"own\",\"TranscriptId\":\"t2\",\"Timestamp\":\"2026-12-02T00:00:00Z\",\"Prompt\":\"Rex barked. Bella is the other dog.\",\"Response\":\"\"}")
                : csl.StartsWith("Nodes", StringComparison.Ordinal) && csl.Contains("Wrong", StringComparison.Ordinal) ? Rows(
                    "{\"NodeId\":\"dog\",\"TranscriptId\":\"t1\",\"Wrong\":\"\"}", "{\"NodeId\":\"fall\",\"TranscriptId\":\"t1\",\"Wrong\":\"\"}", "{\"NodeId\":\"rex\",\"TranscriptId\":\"t1\",\"Wrong\":\"\"}",
                    "{\"NodeId\":\"dog\",\"TranscriptId\":\"t2\",\"Wrong\":\"\"}", "{\"NodeId\":\"other\",\"TranscriptId\":\"t2\",\"Wrong\":\"filler\"}", "{\"NodeId\":\"rex\",\"TranscriptId\":\"t2\",\"Wrong\":\"\"}")
                : csl.StartsWith("Nodes", StringComparison.Ordinal) ? Rows("{\"TranscriptId\":\"t1\"}", "{\"TranscriptId\":\"t2\"}")
                : csl.StartsWith("Chunks", StringComparison.Ordinal) ? Rows("{\"TranscriptId\":\"t1\",\"Position\":0,\"Chunk\":\"Rex is a good dog\"}", "{\"TranscriptId\":\"t2\",\"Position\":1,\"Chunk\":\"Rex barked\"}")
                : csl.StartsWith("SilverNodes", StringComparison.Ordinal) ? (silver.Length == 0 ? Rows() : Rows(silver.Split('\n')))
                : csl.StartsWith("Words", StringComparison.Ordinal) ? Rows("{\"Word\":\"tab\"}", "{\"Word\":\"tabs\"}", "{\"Word\":\"kid\"}", "{\"Word\":\"vigil\"}", "{\"Word\":\"test\"}", "{\"Word\":\"tester\"}", "{\"Word\":\"testers\"}", "{\"Word\":\"testing\"}", "{\"Word\":\"deal\"}", "{\"Word\":\"dealer\"}", "{\"Word\":\"own\"}", "{\"Word\":\"owner\"}", "{\"Word\":\"ownership\"}")
                : csl.StartsWith("let Vectors", StringComparison.Ordinal) ? (close.Length == 0 ? Rows() : Rows(close.Split('|').Select(pair => pair.Split('+')).Select(pair => $"{{\"One\":\"{pair[0]}\",\"Other\":\"{pair[1]}\"}}").ToArray()))
                : csl.StartsWith("GoldNodes", StringComparison.Ordinal) || csl.StartsWith("let Golds", StringComparison.Ordinal) && !csl.Contains(" Score", StringComparison.Ordinal) ? (gold.Length == 0 ? Rows() : Rows(gold.Split('\n')))
                : csl.StartsWith("Transcripts", StringComparison.Ordinal) ? Rows(
                    "{\"TranscriptId\":\"t2\",\"Timestamp\":\"2026-12-02T00:00:00Z\",\"Prompt\":\"Rex barked. Bella is the other dog.\"}", "{\"TranscriptId\":\"t1\",\"Timestamp\":\"2026-12-01T00:01:00Z\",\"Prompt\":\"Rex is a good dog. Let the chips fall.\"}")
                : Rows();
            return Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(rows));
        };

    private static maas.Functions.NodeTools NodeMaker(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<ModelPrompt, string, string> reply, List<System.Text.Json.Nodes.JsonObject> sent, bool fits = true, maas.Functions.ClockTries? tries = null,
        System.Collections.Concurrent.ConcurrentBag<string>? forTurns = null, KnownNodeTypes? types = null, bool byPrompt = false, bool edgesOn = false, maas.Functions.ClockTries? edgeTries = null)
    {
        var judge = new PromptTable.Version(PromptTable.IdOf(EdgeMaking.JudgeEdges), 2, DateTimeOffset.UnixEpoch, "u1", "", EdgeMaking.JudgeEdges.Words) { Tier = NodeTiers.SilverEdgeTier };
        var join = new PromptTable.Version(PromptTable.IdOf(GoldEdgeMaking.JoinEdges), 2, DateTimeOffset.UnixEpoch, "u1", "", GoldEdgeMaking.JoinEdges.Words) { Tier = NodeTiers.GoldEdgeTier };
        void Keep(IReadOnlyList<byte[]> records) => sent.AddRange(records.Select(record => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(record)!));
        return new maas.Functions.NodeTools(query, (_, instruction, prompt, turnIds, _) => { forTurns?.Add(string.Join(",", turnIds)); return Task.FromResult((reply(instruction, prompt), string.Empty, 10L, 2L)); }, (_, _) => Task.FromResult("a-model"),
            (texts, _) => Task.FromResult<IReadOnlyList<maas.Functions.TextEmbedding>>(texts.Select(_ => new maas.Functions.TextEmbedding([0.5], string.Empty)).ToList()),
            (records, _) => { Keep(records); return Task.CompletedTask; }, (records, _) => { if (fits) Keep(records); return Task.FromResult(fits); }, () => new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero), prompts: _ => Task.FromResult<IReadOnlyList<PromptTable.Version>>(edgesOn ? [judge, join] : []), tries: tries, types: _ => Task.FromResult(types ?? KnownNodeTypes.BuiltWith), byPrompt: _ => Task.FromResult(byPrompt)) { EdgeTries = edgeTries };
    }

    private static System.Text.Json.Nodes.JsonObject NodesAsked(string field, string[] ids, bool write = false)
        => new() { [maas.Functions.NameAskingUser.UserIdField] = "u1", [field] = new System.Text.Json.Nodes.JsonArray(ids.Select(id => (System.Text.Json.Nodes.JsonNode)id!).ToArray()), [NodeMaking.WriteField] = write };

    // The fall is judged no thing, so Group Words is given the four words left, counted from one again.
    private static string SilverOfRexAndTwoDogs(ModelPrompt instruction) => instruction.Name == NodeJudging.Instruction.Name ? """{"wrong":[{"number":2,"why":"action"}]}"""
        : """{"nodes":[{"words":"rex","type":"animal","numbers":[2,4]},{"words":"dog","type":"animal","numbers":[1]},{"words":"dog","type":"animal","numbers":[3]}]}""";

    // Making Silver nodes returns what it would write and writes nothing until told to, or a try would change the memory it was meant to be tried on.
    [Theory]
    [InlineData(false, true, 0)] // a try
    [InlineData(true, true, 14)] // told to write: three nodes, five verdicts, both prompts' steps for each turn and the vectors of the two names
    [InlineData(true, false, 0)] // told to write, and too large for one piece
    public async Task SilverNodesAreWrittenOnlyWhenToldTo(bool write, bool fits, int records)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var prompts = new Dictionary<string, string>();

        var answer = await NodeMaker(NodeRows(), (instruction, asked) => { prompts[instruction.Name] = asked; return SilverOfRexAndTwoDogs(instruction); }, sent, fits).MakeSilverNodesAsync(NodesAsked(NodeMaking.TurnsField, ["t1", "t2"], write), CancellationToken.None);

        // What was said before is fenced and can't close its tag, and a word already judged no thing is not asked about.
        Assert.All(prompts.Values, prompt => Assert.Contains("Person: Guess who \u2039b\u203Achewed", prompt, StringComparison.Ordinal));
        Assert.Contains("1. [dog] Rex is a good dog.\n2. [fall] Let the chips fall.\n3. [rex] Rex is a good dog.\n", prompts["Judge Words"], StringComparison.Ordinal);
        Assert.Contains("1. [dog] Rex is a good dog.\n2. [rex] Rex is a good dog.\n", prompts["Group Words"], StringComparison.Ordinal);
        Assert.DoesNotContain("[other]", prompts["Judge Words"], StringComparison.Ordinal);
        Assert.Equal(records > 0, answer!["written"]!.GetValue<bool>());
        Assert.Equal(["rex:t1|User|rex,t2|User|rex:t1|UserSummary|0,t2|UserSummary|1", "dog:t1|User|dog:t1|UserSummary|0", "dog:t2|User|dog:"],
            answer["nodes"]!.AsArray().Select(node => $"{node!["words"]}:{string.Join(",", node["bronzeNodeIds"]!.AsArray())}:{string.Join(",", node["chunkIds"]!.AsArray())}"));
        Assert.Equal("fall:action", string.Join(",", answer["wrong"]!.AsArray().Select(word => $"{word!["word"]}:{word["why"]}")));
        Assert.Equal(records, sent.Count);
        Assert.Equal(answer["nodes"]!.AsArray().Select(node => node!["id"]!.GetValue<string>()).Distinct().Count(), answer["nodes"]!.AsArray().Count);
    }

    private static NodeTypeTable.NodeType TypeOf(string id, string name, bool kindOfThing = false, bool retired = false, string means = "", string tier = NodeTiers.SilverNodeTier) => new(id, name, means, kindOfThing, [tier]) { Retired = retired };

    // A type the person added or renamed is told to Group Words and known in its reply; the row keeps the type's id, so renaming it again leaves no node behind, and the person is shown its name.
    [Fact]
    public async Task ATypeThePersonAddedIsOneANodeCanBe()
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        string told = string.Empty;
        var types = new KnownNodeTypes([TypeOf("animal", "pet"), TypeOf("recipe", "recipe", means: "a way to cook something")]);

        var answer = await NodeMaker(NodeRows(), (instruction, _) => { told = instruction.Sent; return SilverOfRexAndTwoDogs(instruction).Replace("\"animal\"", "\"Pet\"", StringComparison.Ordinal); }, sent, types: types)
            .MakeSilverNodesAsync(NodesAsked(NodeMaking.TurnsField, ["t1", "t2"], write: true), CancellationToken.None);

        Assert.EndsWith(": pet, recipe, other.\n- recipe: a way to cook something", told, StringComparison.Ordinal);
        Assert.All(answer!["nodes"]!.AsArray(), node => Assert.Equal("pet", node!["type"]!.GetValue<string>()));
        Assert.Equal(["animal"], sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.SilverNodeKind).Select(row => row["Type"]!.GetValue<string>()).Distinct());
    }

    // Whether a common word of a type is one thing each time is the type's own row to say, a retired one's too, since nodes keep it.
    [Theory]
    [InlineData(true, false, false, "a kind of thing")]
    [InlineData(true, true, false, "a kind of thing no longer offered")]
    [InlineData(false, false, true, "one of many of its kind, which Join Names is asked about")]
    public async Task ATypesOwnRowSaysWhetherItsWordsAreJoined(bool kindOfThing, bool retired, bool modelAsked, string equivalenceClass)
    {
        bool asked = false;

        await NodeMaker(NodeRows(silver: SilverOf("s9", "tab", "recipe"), gold: GoldOf("g1", "tab", "recipe", "s1")), (_, _) => { asked = true; return """{"nodes":[],"unsure":[]}"""; }, [], types: new KnownNodeTypes([TypeOf("recipe", "dish", kindOfThing, retired)]))
            .MakeGoldNodesAsync(NodesAsked(NodeMaking.NodesField, ["s9"]), CancellationToken.None);

        Assert.True(modelAsked == asked, equivalenceClass);
    }

    // A busy database gives the types read last, or a type a person added would be lost from what is made meanwhile; an empty table gives those eve was built with.
    [Fact]
    public async Task TheTypesLastReadStandWhereTheRowsCannotBeRead()
    {
        var now = new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);
        var (warned, reads) = (new List<string>(), 0);
        Func<IReadOnlyList<KustoRow>> rows = () => [];
        var reader = new maas.Functions.NodeTypeReader((_, _) => { reads++; return Task.FromResult(rows()); }, () => now, warned.Add);
        async Task<string> Recipe() => (await reader.ReadAsync(CancellationToken.None)).IdOf("recipe", NodeTiers.SilverNodeTier) + (await reader.ReadAsync(CancellationToken.None)).IdOf("person", NodeTiers.SilverNodeTier);

        Assert.Equal("otherperson", await Recipe());
        rows = () => KustoTable.Read(Rows("""{"TypeId":"recipe","Name":"recipe","Means":"","SameWordSameThing":false,"OfferedTo":["Silver Node"],"Position":1,"Retired":false}"""));
        now += TimeSpan.FromMinutes(1);
        Assert.Equal("recipeother", await Recipe());
        rows = () => throw new InvalidOperationException("busy");
        now += TimeSpan.FromMinutes(1);
        Assert.Equal("recipeother", await Recipe());

        Assert.Equal(3, reads);
        Assert.Contains("the last ones read", Assert.Single(warned), StringComparison.Ordinal);

        // Rows that were never read are never called the last ones read, however often it fails.
        warned.Clear();
        reader = new((_, _) => throw new InvalidOperationException("busy"), () => now, warned.Add);
        await Recipe();
        now += TimeSpan.FromMinutes(1);
        await Recipe();
        Assert.Equal(2, warned.Count(line => line.Contains("those eve was built with", StringComparison.Ordinal)));
    }

    // One number a reply gets wrong costs that word alone, which stands as a node of its own, and is said; only a reply that is not whole makes nothing.
    [Theory]
    [InlineData("""{"nodes":[{"words":"rex","type":"animal","numbers":[1,2]}]}""", "rex:1+2|dog:3", 0, "a number left out stands alone")]
    [InlineData("""{"nodes":[{"words":"Fido","type":"wizard","numbers":[1,2]}]}""", "rex:1+2|dog:3", 0, "a name never said and a type there isn't are not kept")]
    [InlineData("""{"nodes":[{"words":"rex","type":"animal","numbers":[1,2]},{"words":"dog","type":"animal","numbers":[2,3]}]}""", "rex:1|dog:3|rex:2", 1, "a number in two nodes is in neither")]
    [InlineData("""{"nodes":[{"words":"rex","type":"animal","numbers":[1,2,9]}]}""", "rex:1+2|dog:3", 1, "a number never given")]
    [InlineData("""{"nodes":[{"words":"rex","type":"animal"},{"words":"dog","type":"animal","numbers":[3]}]}""", "dog:3|rex:1|rex:2", 1, "a node with no numbers")]
    [InlineData("""{"nodes":[{"words":"rex","ty""", null, 0, "a reply cut short")]
    public void OneBadNumberCostsItsOwnWordAlone(string reply, string? expected, int problems, string equivalenceClass)
    {
        var mentions = new[] { ("t1", "rex"), ("t2", "rex"), ("t2", "dog") }.Select(each => new NodeMaking.Mention(each.Item1, each.Item2, "", [])).ToList();

        var read = NodeMaking.ReadGroups(reply, mentions.Select(mention => mention.Word).ToList(), KnownNodeTypes.BuiltWith);

        string? made = read is null ? null : string.Join("|", NodeMaking.MakeSilver("u1", read.Groups, mentions, "a-model", DateTime.UnixEpoch)
            .Select(node => $"{node.Words}:{string.Join("+", node.BronzeNodeIds.Select(id => mentions.FindIndex(mention => mention.BronzeNodeId == id) + 1))}"));
        Assert.True(expected == made && problems == (read?.Problems.Count ?? 0), $"{equivalenceClass}: {made}, {string.Join("; ", read?.Problems ?? [])}");
    }

    // Group Words answers with numbers, and one that is another word's joins two things nobody would: such a node comes apart, and only the one it was named for keeps its type.
    [Theory]
    [InlineData("boat,picnic", """{"nodes":[{"words":"boat","type":"object","numbers":[1,2]}]}""", "boat object|picnic other", 1, "two words that are nothing alike")]
    [InlineData("boat,picnic,boats", """{"nodes":[{"words":"boat","type":"object","numbers":[1,2,3]}]}""", "picnic other|boat+boats object", 1, "a word and its plural stay one beside a wrong number")]
    [InlineData("child,children", """{"nodes":[{"words":"child","type":"person","numbers":[1,2]}]}""", "child+children person", 0, "a plural no s makes")]
    [InlineData("glass,glasses", """{"nodes":[{"words":"glass","type":"object","numbers":[1,2]}]}""", "glass object|glasses other", 1, "a plural that is a thing of its own")]
    public void AWrongNumberJoinsNoTwoWords(string words, string reply, string expected, int problems, string equivalenceClass)
    {
        var mentions = words.Split(',').Select(word => new NodeMaking.Mention("t1", word, "", [])).ToList();

        var read = NodeMaking.ReadGroups(reply, mentions.Select(mention => mention.Word).ToList(), KnownNodeTypes.BuiltWith)!;

        string made = string.Join("|", NodeMaking.MakeSilver("u1", read.Groups, mentions, "a-model", DateTime.UnixEpoch).Select(node => $"{string.Join("+", node.Forms.Order(StringComparer.Ordinal))} {node.Type}"));
        Assert.True((expected, problems) == (made, read.Problems.Count), $"{equivalenceClass}: {made}, {string.Join("; ", read.Problems)}");
    }

    // A kept node made of two words comes apart by its own mentions with no model asked, its first word the next version of it, and its Gold node keeps the part it is named for
    // with everything its other Silver brought. One that is a word and its plural stays whole, and a try writes nothing.
    [Theory]
    [InlineData("rex", "dog", "rex", false, "", "rex s1 rex animal|dog new dog other", "rex: rex: s1: t1|User|rex", 0, "a try")]
    [InlineData("rex", "dog", "rex", true, "", "rex s1 rex animal|dog new dog other", "rex: rex: s1: t1|User|rex", 3, "two words, its Gold named for the first")]
    [InlineData("rex", "dog", "dog", true, "", "rex s1 rex animal|dog new dog other", "dog: dog: new: t2|User|dog", 3, "its Gold named for the second")]
    [InlineData("rex", "dog", "rex", true, "dog", "rex s1 rex animal|dog new dog other", "rex: rex,dog: s1,s2: t1|User|rex,t9|User|dog", 3, "another Silver in the Gold says the word that left, so its name and its own mention stay")]
    [InlineData("dog", "dogs", "dog", true, "", "", "", 0, "a word and its plural are one thing")]
    public async Task AKeptNodeOfTwoWordsComesApart(string first, string second, string named, bool write, string other, string silver, string gold, int nodeRows, string equivalenceClass)
    {
        string held = $$$"""{"UserId":"u1","SilverNodeId":"s1","Words":"{{{first}}}","Forms":["{{{first}}}","{{{second}}}"],"Type":"animal","BronzeNodeIds":["t1|User|{{{first}}}","t2|User|{{{second}}}"],"ChunkIds":["t1|UserSummary|0"],"TranscriptIds":["t1","t2"],"Model":"a-model","Made":"2026-12-03T00:00:00Z"}""";
        string s1 = NodeMaking.MakeSilver("u1", [new NodeMaking.Group("", "", [0], -1)], [new NodeMaking.Mention("t1", first, "", [])], "", default)[0].SilverNodeId;
        string beside = other.Length == 0 ? "" : $$"""{"UserId":"u1","SilverNodeId":"s2","Words":"{{other}}","Forms":["{{other}}"],"Type":"animal","BronzeNodeIds":["t9|User|{{other}}"],"ChunkIds":[],"TranscriptIds":["t9"],"Model":"a-model","Made":"2026-12-03T00:00:00Z"}""";
        string[] own = other.Length == 0 ? [] : ["t9|User|" + other];
        string stands = new System.Text.Json.Nodes.JsonObject
        {
            ["UserId"] = "u1", ["GoldNodeId"] = "g1", ["Words"] = named, ["Names"] = Strings(first, second), ["Type"] = "animal", ["SilverNodeIds"] = other.Length == 0 ? Strings(s1) : Strings(s1, "s2"),
            ["BronzeNodeIds"] = Strings([$"t1|User|{first}", $"t2|User|{second}", .. own]), ["ChunkIds"] = Strings(), ["TranscriptIds"] = Strings("t1", "t2"), ["Model"] = "a-model", ["Made"] = "2026-12-03T00:00:00Z",
        }.ToJsonString();
        static System.Text.Json.Nodes.JsonArray Strings(params string[] values) => new(values.Select(value => (System.Text.Json.Nodes.JsonNode)value!).ToArray());
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var rows = NodeRows(gold: stands);
        string node = held.Replace("\"s1\"", $"\"{s1}\"", StringComparison.Ordinal);
        // The named node alone when it is asked for, and all of its Gold's Silver when that is.
        var tools = NodeMaker((csl, token) => csl.StartsWith("SilverNodes", StringComparison.Ordinal)
            ? Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(csl.Contains("\"s2\"", StringComparison.Ordinal) ? Rows(node, beside) : Rows(node))) : rows(csl, token), (_, _) => throw new InvalidOperationException("no model is asked"), sent);

        var answer = await tools.MakeSilverNodesAsync(NodesAsked(NodeMaking.NodesField, [s1], write), CancellationToken.None);

        string Id(string id) => id == s1 ? "s1" : id == "s2" ? id : "new";
        string Told(System.Text.Json.Nodes.JsonNode row, string field) => string.Join(",", row[field]!.AsArray().Select(value => value!.GetValue<string>()));
        string made = string.Join("|", answer!["nodes"]!.AsArray().Select(row => $"{row!["words"]} {Id(row["id"]!.GetValue<string>())} {Told(row, "forms")} {row["type"]}"));
        string changed = string.Join("|", answer["gold"]!.AsArray().Select(row => $"{row!["words"]}: {Told(row, "names")}: {string.Join(",", row["silverNodeIds"]!.AsArray().Select(id => Id(id!.GetValue<string>())))}: {Told(row, "bronzeNodeIds")}"));
        int written = sent.Count(row => row[SendEvent.RecordKindField]!.GetValue<string>() is SendEvent.SilverNodeKind or SendEvent.GoldNodeKind);
        Assert.True((silver, gold, nodeRows, silver.Length == 0 ? 1 : 0) == (made, changed, written, answer["whole"]!.AsArray().Count), $"{equivalenceClass}: {made}; {changed}; {written} written; {answer["message"]}");
        Assert.Equal(nodeRows > 0, answer["written"]!.GetValue<bool>());
    }

    // A Gold node that took in other words keeps its own with no model asked, and no Silver is changed; one that is a word and its plural stays whole, and a try writes nothing.
    [Theory]
    [InlineData("rake", "spade,rakes", false, "rake: rake,rakes: s0,s2: s0,s2", "spade", 0, "a try")]
    [InlineData("rake", "spade,rakes", true, "rake: rake,rakes: s0,s2: s0,s2", "spade", 1, "another word leaves and the plural stays")]
    [InlineData("rake", "rakes", true, "", "", 0, "a word and its plural are one thing")]
    public async Task AGoldNodeOfSeveralWordsKeepsItsOwn(string named, string others, bool write, string gold, string left, int written, string equivalenceClass)
    {
        string[] words = [named, .. others.Split(',')];
        var stands = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(GoldOf("g1", named, "object", [.. words.Select((_, at) => $"s{at}")]))!;
        stands["Names"] = new System.Text.Json.Nodes.JsonArray(words.Select(word => (System.Text.Json.Nodes.JsonNode)word!).ToArray());
        var rows = NodeRows(silver: string.Join("\n", words.Select((word, at) => SilverOf($"s{at}", word, "object"))), gold: stands.ToJsonString());
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        // No Silver has a Gold node's id.
        var tools = NodeMaker((csl, token) => csl.StartsWith("SilverNodes", StringComparison.Ordinal) && csl.Contains("\"g1\"", StringComparison.Ordinal) ? Task.FromResult<IReadOnlyList<KustoRow>>([]) : rows(csl, token),
            (_, _) => throw new InvalidOperationException("no model is asked"), sent);

        var answer = await tools.MakeSilverNodesAsync(NodesAsked(NodeMaking.NodesField, ["g1"], write), CancellationToken.None);

        static string Listed(System.Text.Json.Nodes.JsonNode row, string field) => string.Join(",", row[field]!.AsArray());
        string kept = string.Join("|", answer!["gold"]!.AsArray().Select(row => $"{row!["words"]}: {Listed(row, "names")}: {Listed(row, "silverNodeIds")}: {Listed(row, "transcriptIds")}"));
        Assert.True((gold, left) == (kept, string.Join(",", answer["nodes"]!.AsArray().Select(row => row!["words"]))), $"{equivalenceClass}: {kept}; {answer["message"]}");
        Assert.Equal((written, gold.Length == 0 ? 1 : 0), (sent.Count(row => row[SendEvent.RecordKindField]!.GetValue<string>() is SendEvent.GoldNodeKind or SendEvent.SilverNodeKind), answer["whole"]!.AsArray().Count));
    }

    // A Gold node has its first Silver's id. When that Silver is what leaves, the next making gives it the same id, and one of the two would write over the other.
    [Theory]
    [InlineData(false, "a Gold node named for its second Silver")]
    [InlineData(true, "a Gold node of one Silver, named for that one's second word")]
    public async Task WhatLeavesAGoldNodeAndWhatStaysHaveTheirOwnIds(bool oneSilver, string equivalenceClass)
    {
        var said = new[] { "rake", "spade" }.Select((word, at) => new NodeMaking.Mention($"t{at + 1}", word, "", [])).ToList();
        NodeMaking.Group Of(params int[] places) => new("", "object", places, -1);
        var silver = NodeMaking.MakeSilver("u1", oneSilver ? [Of(0, 1)] : [Of(0), Of(1)], said, "a-model", DateTime.UnixEpoch).ToList();
        var was = NodeMaking.MakeGold("u1", [new("", "", [.. Enumerable.Range(0, silver.Count)], -1)], silver, [], "a-model", DateTime.UnixEpoch)[0] with { Words = "spade" };
        static string Row(object node, string kind) => System.Text.Encoding.UTF8.GetString(SendEvent.Encode(node, kind));
        string gold = Row(was, SendEvent.GoldNodeKind), rows = string.Join("\n", silver.Select(node => Row(node, SendEvent.SilverNodeKind)));
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        List<System.Text.Json.Nodes.JsonObject> Kept(string kind) => sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == kind).ToList();
        // No model joins the two again, and no Silver has a Gold node's id.
        maas.Functions.NodeTools Tools() => NodeMaker((csl, token) => !oneSilver && csl.StartsWith("SilverNodes", StringComparison.Ordinal) && csl.Contains($"\"{was.GoldNodeId}\"", StringComparison.Ordinal)
            ? Task.FromResult<IReadOnlyList<KustoRow>>([]) : NodeRows(rows, gold)(csl, token), (_, _) => """{"nodes":[],"unsure":[]}""", sent);

        var answer = await Tools().MakeSilverNodesAsync(NodesAsked(NodeMaking.NodesField, [oneSilver ? silver[0].SilverNodeId : was.GoldNodeId], write: true), CancellationToken.None);
        var apart = Kept(SendEvent.GoldNodeKind);
        var left = Kept(SendEvent.SilverNodeKind).Select(row => row.ToJsonString()).Concat(rows.Split('\n')).First(row => row.Contains("\"Words\":\"rake\"", StringComparison.Ordinal));
        string leftId = System.Text.Json.Nodes.JsonNode.Parse(left)!["SilverNodeId"]!.GetValue<string>();
        (rows, gold) = (left, apart.Single(row => row["IsCurrent"]!.GetValue<bool>()).ToJsonString());
        await Tools().MakeGoldNodesAsync(NodesAsked(NodeMaking.NodesField, [leftId], write: true), CancellationToken.None);

        // Each id's last row, as the graph reads them.
        var standing = Kept(SendEvent.GoldNodeKind).GroupBy(row => row["GoldNodeId"]!.GetValue<string>()).Select(same => same.Last()).Where(row => row["IsCurrent"]!.GetValue<bool>()).ToList();
        string told = string.Join("|", standing.Select(row => $"{row["Words"]}: {string.Join(",", row["Names"]!.AsArray())}: {string.Join(",", row["TranscriptIds"]!.AsArray())}").Order(StringComparer.Ordinal));
        Assert.True(told == "rake: rake: t1|spade: spade: t2", $"{equivalenceClass}: {told}");
        Assert.Equal((was.GoldNodeId, was.GoldNodeId), (answer!["gone"]!.AsArray().Single()!.GetValue<string>(), standing.Single(row => row["Words"]!.GetValue<string>() == "rake")["GoldNodeId"]!.GetValue<string>()));
    }

    // A node that isn't the person's, or nodes and turns at once, is refused by name and nothing is written.
    [Theory]
    [InlineData("s9", false, "No current Silver or Gold node of yours has the id s9")] // one that isn't there
    [InlineData("s1", true, "Name either turns or from 1 to 10 Silver or Gold nodes")] // both at once
    public async Task ANodeIsTakenApartOnlyWhenItIsNamedAlone(string id, bool withTurns, string message)
    {
        var body = NodesAsked(NodeMaking.NodesField, [id], write: true);
        if (withTurns)
            body[NodeMaking.TurnsField] = new System.Text.Json.Nodes.JsonArray("t1");
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        var answer = await NodeMaker(NodeRows(silver: KnownRex), (_, _) => throw new InvalidOperationException("no model is asked"), sent).MakeSilverNodesAsync(body, CancellationToken.None);

        Assert.StartsWith(message, answer!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(sent);
    }

    // A making says which prompt it could not read, or which word: a verdict with no reason eve knows keeps its word and leaves it to be judged again.
    [Theory]
    [InlineData("no JSON", null, 0, "Nothing was made: Judge Words gave an answer that could not be read", "", "a judgment that is not JSON")]
    [InlineData("""{"wrong":[]}""", "no JSON", 0, "Nothing was made: Group Words gave an answer that could not be read", "", "groups that are not JSON")]
    [InlineData("""{"wrong":[{"number":2,"why":"verb"}]}""", """{"nodes":[]}""", 4, "5 Silver nodes, 0 words no thing", "\"fall\"", "a reason eve doesn't know")]
    [InlineData("""{"wrong":[{"number":1,"why":"part"},{"number":2,"why":"action"},{"number":3,"why":"part"},{"number":4,"why":"part"},{"number":5,"why":"part"}]}""", null, 5, "0 Silver nodes, 5 words no thing", "", "every word no thing, so nothing is grouped")]
    public async Task AMakingSaysWhatItCouldNotRead(string judged, string? grouped, int verdicts, string message, string unread, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        var answer = await NodeMaker(NodeRows(), (instruction, _) => instruction.Name == NodeJudging.Instruction.Name ? judged : grouped ?? throw new InvalidOperationException("nothing is left to group"), sent)
            .MakeSilverNodesAsync(NodesAsked(NodeMaking.TurnsField, ["t1", "t2"], write: true), CancellationToken.None);

        Assert.True(answer!["message"]!.GetValue<string>().StartsWith(message, StringComparison.Ordinal), $"{equivalenceClass}: {answer["message"]}");
        Assert.Contains(unread, string.Join(" ", (answer["unread"]?.AsArray() ?? []).Select(problem => problem!.GetValue<string>())), StringComparison.Ordinal);
        Assert.Equal(verdicts, sent.Count(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.NodeVerdictKind));
    }

    // Words saved on the Prompts page are what both of Silver Node's prompts are asked by.
    [Fact]
    public async Task SilverNodesAreMadeByTheSavedWords()
    {
        var asked = new List<string>();
        IReadOnlyList<PromptTable.Version> saved = NodeMaking.SilverPrompts.Select(prompt => new PromptTable.Version(PromptTable.IdOf(prompt), 2, default, "u1", "", $"Saved {prompt.Name}")).ToList();
        var tools = new maas.Functions.NodeTools(NodeRows(), (_, instruction, _, _, _) => { asked.Add(instruction.Words); return Task.FromResult((asked.Count == 1 ? """{"wrong":[]}""" : """{"nodes":[]}""", string.Empty, 10L, 2L)); },
            (_, _) => Task.FromResult("a-model"), new maas.Functions.EmbedTexts((_, _) => throw new InvalidOperationException("nothing is kept")), (_, _) => Task.CompletedTask, (_, _) => Task.FromResult(true), prompts: _ => Task.FromResult(saved));

        await tools.MakeSilverNodesAsync(NodesAsked(NodeMaking.TurnsField, ["t1"]), CancellationToken.None);

        Assert.Equal(["Saved Judge Words", "Saved Group Words"], asked);
    }

    private const string KnownRex = """{"UserId":"u1","SilverNodeId":"s1","Words":"rex","Forms":["rex"],"Type":"animal","BronzeNodeIds":["t1|User|rex"],"ChunkIds":[],"TranscriptIds":["t1"],"Model":"a-model","Made":"2026-12-03T00:00:00Z"}""";
    private const string KnownDog = """{"UserId":"u1","SilverNodeId":"s2","Words":"dog","Forms":["dog"],"Type":"animal","BronzeNodeIds":["t2|User|dog"],"ChunkIds":[],"TranscriptIds":["t2"],"Model":"a-model","Made":"2026-12-03T00:00:00Z"}""";

    // A mention already in a node is not judged again, or it would stand in two; the same thing said since gets a node of its own, which Gold joins to the first.
    [Fact]
    public async Task AMentionStandsInOneSilverNode()
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var prompts = new List<string>();

        var answer = await NodeMaker(NodeRows(silver: KnownRex), (_, asked) => { prompts.Add(asked); return prompts.Count == 1 ? """{"wrong":[]}""" : """{"nodes":[{"words":"rex","type":"animal","numbers":[4]}]}"""; }, sent)
            .MakeSilverNodesAsync(NodesAsked(NodeMaking.TurnsField, ["t1", "t2"], write: true), CancellationToken.None);

        Assert.Contains("4. [rex] Rex barked.", prompts[0], StringComparison.Ordinal);
        Assert.DoesNotContain("[rex] Rex is a good dog.", prompts[0], StringComparison.Ordinal);
        Assert.DoesNotContain(sent, row => row["SilverNodeId"]?.GetValue<string>() == "s1");
        Assert.Equal("t2|User|rex", string.Join(",", Assert.Single(WhatWasMade(sent), row => row["Words"]?.GetValue<string>() == "rex")["BronzeNodeIds"]!.AsArray()));
        Assert.Equal(4, answer!["nodes"]!.AsArray().Count);
    }

    // Gold joins the names of one thing and hands back what it was unsure of apart; Silver already in a Gold node stays there and is not asked about.
    [Theory]
    [InlineData("", """{"nodes":[{"numbers":[{"number":1,"word":"rex"},{"number":2,"word":"dog"}]}],"unsure":[]}""", "rex:s1,s2", 0, "two names said to be one thing")]
    [InlineData("", """{"nodes":[],"unsure":[{"numbers":[{"number":1,"word":"rex"},{"number":2,"word":"dog"}],"why":"maybe the same dog"}]}""", "rex:s1|dog:s2", 1, "only likely, so apart and shown")]
    [InlineData("""{"UserId":"u1","GoldNodeId":"g1","Words":"rex","Names":["rex"],"Type":"animal","SilverNodeIds":["s1"],"BronzeNodeIds":[],"ChunkIds":[],"TranscriptIds":["t1"],"Model":"a-model","Made":"2026-12-03T00:00:00Z"}""",
        """{"nodes":[{"numbers":[{"number":2,"word":"dog"}],"known":{"number":1,"word":"rex"}}],"unsure":[]}""", "rex:s1,s2", 0, "a new name for a thing already in Gold")]
    public async Task GoldJoinsTheNamesOfOneThing(string known, string reply, string expected, int unsure, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        var answer = await NodeMaker(NodeRows(silver: KnownRex + "\n" + KnownDog, gold: known), (_, _) => reply, sent).MakeGoldNodesAsync(NodesAsked(NodeMaking.NodesField, ["s1", "s2"], write: true), CancellationToken.None);

        var rows = sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.GoldNodeKind).ToList();
        string made = string.Join("|", rows.Select(row => $"{row["Words"]}:{string.Join(",", row["SilverNodeIds"]!.AsArray())}"));
        Assert.True(expected == made, $"{equivalenceClass}: {made}");
        Assert.Equal(unsure, answer!["unsure"]!.AsArray().Count);
        Assert.Equal(["t1|User|rex", "t2|User|dog"], rows.SelectMany(row => row["BronzeNodeIds"]!.AsArray().Select(id => id!.GetValue<string>())).Order().TakeLast(2));
    }

    // Join Names gives each number with a name that stands on its line, so one that is another line's is seen and joins nothing. The two things known before are 1 and 2, and the three new ones go on from there.
    [Theory]
    [InlineData("""{"nodes":[{"numbers":[{"number":3,"word":"Rex"},{"number":4,"word":"puppy"}]}]}""", "rex+dog|boat", 0, "names of their own lines, whatever the case and whichever of them")]
    [InlineData("""{"nodes":[{"numbers":[{"number":3,"word":"rex"},{"number":5,"word":"dog"}]}]}""", "rex|dog|boat", 1, "the number of another line, so nothing joins")]
    [InlineData("""{"nodes":[{"numbers":[{"number":3,"word":"rex"},{"number":4,"word":"dog"},{"number":5,"word":"bella"}]}]}""", "rex+dog|boat", 1, "one wrong among three, so the two right stay")]
    [InlineData("""{"nodes":[{"numbers":[{"number":5,"word":"boat"}],"known":{"number":1,"word":"canoe"}}]}""", "boat=1|rex|dog", 0, "a thing known before")]
    [InlineData("""{"nodes":[{"numbers":[{"number":5,"word":"boat"}],"known":{"number":2,"word":"canoe"}}]}""", "boat|rex|dog", 1, "the number of another known thing")]
    [InlineData("""{"nodes":[{"numbers":[{"number":1,"word":"sloop"},{"number":5,"word":"boat"}]}]}""", "boat=1|rex|dog", 0, "a known thing's number and name among the new ones, which is where a small model puts it")]
    [InlineData("""{"nodes":[{"numbers":[{"number":1,"word":"sloop"},{"number":2,"word":"shed"},{"number":5,"word":"boat"}]}]}""", "boat|rex|dog", 1, "two known things with it that share no name, so neither")]
    [InlineData("""{"nodes":[{"numbers":[{"number":1,"word":"sloop"},{"number":3,"word":"sloops"},{"number":6,"word":"boat"}]}]}""", "boat=1|rex|dog", 0, "two known nodes of one name with it, so the first", "sloops")]
    [InlineData("""{"nodes":[{"numbers":[{"number":2,"word":"shed"},{"number":5,"word":"boat"}],"known":{"number":1,"word":"sloop"}}]}""", "boat=1|rex|dog", 0, "one among them and another given as the known one, which stands")]
    [InlineData("""{"nodes":[{"numbers":[{"number":5,"word":"boat"}],"known":{"number":1,"word":"sloop"}},{"numbers":[{"number":1,"word":"sloop"},{"number":3,"word":"rex"}]}]}""", "boat+rex=1|dog", 0, "two groups that are each the same known thing")]
    [InlineData("""{"nodes":[{"numbers":[{"number":1,"word":"sloop"},{"number":2,"word":"shed"}]}]}""", "rex|dog|boat", 0, "known things alone, which are not its to join")]
    [InlineData("""{"nodes":[{"numbers":[{"number":5,"word":"boat"}],"known":{"number":3,"word":"rex"}}]}""", "boat|rex|dog", 1, "a new thing's number and name given as the known one")]
    [InlineData("""{"nodes":[],"unsure":[{"numbers":[{"number":3,"word":"rex"},{"number":5,"word":"dog"}],"why":"maybe"}]}""", "rex|dog|boat", 1, "a pair that isn't the one it names, so nobody is asked")]
    [InlineData("""{"nodes":[{"numbers":[3,4]}]}""", null, 0, "numbers with no names, which nothing shows to be right")]
    [InlineData("""{"nodes":[{"numbers":[{"number":3,"word":"rex"},{"number":9,"word":"dog"}]}]}""", null, 0, "a number never given")]
    [InlineData("""{"nodes":[{"numbers":[{"number":3,"word":"rex"}]},{"numbers":[{"number":3,"word":"rex"},{"number":4,"word":"dog"}]}]}""", null, 0, "a number in two groups")]
    public void ANumberJoinsOnlyWithItsOwnName(string reply, string? expected, int problems, string equivalenceClass, string? alsoKnown = null)
    {
        static NodeTiers.SilverNode Silver(string id, params string[] forms) => new("u1", id, forms[0], forms, "object", [], [], [], true, "a-model", DateTime.UnixEpoch);
        static NodeTiers.GoldNode Gold(string id, params string[] names) => new("u1", id, names[0], names, "object", [], [], [], [], true, "a-model", DateTime.UnixEpoch);
        IReadOnlyList<NodeTiers.SilverNode> nodes = [Silver("s1", "rex"), Silver("s2", "dog", "puppy"), Silver("s3", "boat")];

        var read = NodeMaking.ReadGold(reply, nodes, [Gold("g1", "sloop", "canoe"), Gold("g2", "shed"), .. alsoKnown is null ? [] : new[] { Gold("g3", alsoKnown) }]);

        string? made = read is null ? null : string.Join("|", read.Groups.Select(group => string.Join("+", group.Places.Select(at => nodes[at].Words)) + (group.Known >= 0 ? $"={group.Known + 1}" : string.Empty)));
        Assert.True((expected, problems) == (made, read?.Problems.Count ?? 0), $"{equivalenceClass}: {made}, {string.Join("; ", read?.Problems ?? [])}");
        Assert.Empty(read?.Unsure ?? []);
    }

    // The known things and the new ones are numbered in one run, so no number stands for two of them.
    [Fact]
    public void NoNumberStandsForTwoThings()
    {
        static (string, IReadOnlyList<string>, string, string) Thing(string name) => (name, [name], "object", $"The {name}.");

        string asked = NodeMaking.GoldPrompt([Thing("boat"), Thing("coat")], [Thing("sloop"), Thing("shed")]);

        Assert.Equal(["1. [sloop]", "2. [shed]", "3. [boat]", "4. [coat]"], asked.Split('\n').Where(line => line.Length > 0 && char.IsAsciiDigit(line[0])).Select(line => line[..(line.IndexOf(']') + 1)]));
    }

    private static string SilverOf(string id, string word, string type) => $$"""{"UserId":"u1","SilverNodeId":"{{id}}","Words":"{{word}}","Forms":["{{word}}"],"Type":"{{type}}","BronzeNodeIds":["{{id}}|User|{{word}}"],"ChunkIds":[],"TranscriptIds":["{{id}}"],"Model":"a-model","Made":"2026-12-03T00:00:00Z"}""";

    private static string GoldOf(string id, string word, string type, params string[] silver) => $$"""{"UserId":"u1","GoldNodeId":"{{id}}","Words":"{{word}}","Names":["{{word}}"],"Type":"{{type}}","SilverNodeIds":["{{string.Join("\",\"", silver)}}"],"BronzeNodeIds":[],"ChunkIds":[],"TranscriptIds":["{{string.Join("\",\"", silver)}}"],"Model":"a-model","Made":"2026-12-03T00:00:00Z"}""";

    private static string Told(IEnumerable<System.Text.Json.Nodes.JsonObject> sent) => string.Join("|", sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.GoldNodeKind)
        .Select(row => $"{row["GoldNodeId"]} {row["Words"]}:{string.Join(",", row["SilverNodeIds"]!.AsArray())}{(row["IsCurrent"]!.GetValue<bool>() ? string.Empty : " gone")}"));

    // A common word is one thing however often it is said and in whichever form, with no model asked; which of two kids was meant is Join Names' to say, and a name keeps its own form.
    [Theory]
    [InlineData("tabs", "object", "tab", "idea", "", "g1 tab:s1,s9", false, "a plural of a word known before, called another type")]
    [InlineData("tab", "other", "tab", "object", "", "g1 tab:s1,s9", false, "a type eve could not tell, and a node that says what it is")]
    [InlineData("tab", "object", "tab", "object", "tab", "g1 tab:s1,s2,s9|g2 tab:s2 gone", false, "two nodes of the word already, which become one")]
    [InlineData("kid", "person", "kid", "person", "", "new kid:s9", true, "a word for a person, who may be another")]
    [InlineData("tab", "other", "tab", "other", "", "new tab:s9", true, "no node that says what it is")]
    [InlineData("zorb", "object", "zorbs", "object", "", "new zorb:s9", true, "a name, in no lexicon")]
    public async Task ACommonWordIsOneNode(string word, string type, string knownWord, string knownType, string alsoKnown, string expected, bool modelAsked, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        bool asked = false;
        string gold = GoldOf("g1", knownWord, knownType, "s1") + (alsoKnown.Length > 0 ? "\n" + GoldOf("g2", alsoKnown, knownType, "s2") : string.Empty);

        await NodeMaker(NodeRows(silver: SilverOf("s9", word, type), gold: gold), (_, _) => { asked = true; return """{"nodes":[],"unsure":[]}"""; }, sent).MakeGoldNodesAsync(NodesAsked(NodeMaking.NodesField, ["s9"], write: true), CancellationToken.None);

        string made = Told(sent);
        Assert.True((expected, modelAsked) == (expected.StartsWith("new", StringComparison.Ordinal) ? "new" + made[made.IndexOf(' ')..] : made, asked), $"{equivalenceClass}: {made}, asked {asked}");
    }

    // A form of a word is that word's one thing where the lexicon says they are a family and their vectors are close, with no model asked and under the shorter of the two.
    [Theory]
    [InlineData("tester", "other", "test event", "tester+test", "g1 test:s1,s9", false, "a form of a word known before, called another type")]
    [InlineData("tester", "other", "test event tester", "tester+test", "g1 test:s1,s9", false, "a form said again, which the node has among its names since the first time")]
    [InlineData("tester", "person", "test event", "tester+test", "new tester:s9", true, "somebody called by a form of the word, who may have it for a name")]
    [InlineData("reading", "place", "read event", "reading+read", "new reading:s9", true, "somewhere called by a form of the word, as a town is")]
    [InlineData("tester", "other", "test event|rex animal tester", "tester+test", "new tester:s9", true, "a form something else goes by too")]
    [InlineData("own", "other", "owner other ownership", "own+owner", "new own:s9", true, "a word that would bring in a form of its form, which is two steps")]
    [InlineData("testers", "other", "test event", "tester+test", "g1 test:s1,s9", false, "a plural of a form")]
    [InlineData("test", "event", "testing idea", "test+testing", "g1 test:s1,s9", false, "the word itself, said after a form of it")]
    [InlineData("dealer", "other", "deal event", "", "new dealer:s9", true, "a family whose meanings are not close")]
    [InlineData("tester", "other", "test person", "tester+test", "new tester:s9", true, "somebody who goes by the word")]
    [InlineData("reader", "other", "read place", "reader+read", "new reader:s9", true, "somewhere that goes by the word")]
    [InlineData("tester", "other", "test event|test event", "tester+test", "new tester:s9", true, "a word that is two things already")]
    [InlineData("tester", "other", "tester person|test event", "tester+test", "new tester:s9", true, "a form that has a node of its own, which Join Names is asked about")]
    public async Task AFormOfAWordIsThatWordsOneNode(string word, string type, string known, string close, string expected, bool modelAsked, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        bool asked = false;
        string gold = string.Join("\n", known.Split('|').Select((each, at) => each.Split(' ') is var of ? GoldOf($"g{at + 1}", of[0], of[1], $"s{at + 1}").Replace("\"Names\":[", $"\"Names\":[{string.Concat(of.Skip(2).Select(also => $"\"{also}\","))}", StringComparison.Ordinal) : string.Empty));

        await NodeMaker(NodeRows(silver: SilverOf("s9", word, type), gold: gold, close: close), (_, _) => { asked = true; return """{"nodes":[],"unsure":[]}"""; }, sent).MakeGoldNodesAsync(NodesAsked(NodeMaking.NodesField, ["s9"], write: true), CancellationToken.None);

        string made = Told(sent);
        Assert.True((expected, modelAsked) == (expected.StartsWith("new", StringComparison.Ordinal) ? "new" + made[made.IndexOf(' ')..] : made, asked), $"{equivalenceClass}: {made}, asked {asked}");
    }

    // The same by hand over what is kept, with every form in the one said most; what is not close, or is two things of one word, stays as it stood.
    [Theory]
    [InlineData("test event s1,s2,s3|testing idea s4,s5|tester other s6", "testing+test|tester+test", "g1 test:s1,s2,s3,s4,s5,s6|g3 tester:s6 gone|g2 testing:s4,s5 gone", "three of one family")]
    [InlineData("test event s1|testing idea s4,s5", "testing+test", "g2 test:s1,s4,s5|g1 test:s1 gone", "a form said more than the word, which goes by the word")]
    [InlineData("deal event s1|dealer other s2", "", "", "a family that isn't close")]
    [InlineData("own other s1,s2,s3|owner other s4,s5|ownership idea s6", "own+owner|owner+ownership", "g2 owner:s4,s5,s6|g3 ownership:s6 gone", "two steps, of which only one is taken")]
    [InlineData("test event s1|test event s2|tester other s3", "tester+test", "", "a word that is two things")]
    public async Task TheFormsOfAWordArePutTogetherByHand(string known, string close, string expected, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        string gold = string.Join("\n", known.Split('|').Select((each, at) => each.Split(' ') is var of ? GoldOf($"g{at + 1}", of[0], of[1], of[2].Split(',')) : string.Empty));
        var body = NodesAsked(NodeMaking.NodesField, [], write: true);
        body[NodeMaking.SplitField] = true;

        await NodeMaker(NodeRows(gold: gold, close: close), (_, _) => """{"nodes":[],"unsure":[]}""", sent).MakeGoldNodesAsync(body, CancellationToken.None);

        string made = string.Join("|", Told(sent).Split('|').Select(row => row.IndexOf(':') is var at and > 0 ? row[..(at + 1)] + string.Join(",", row[(at + 1)..].Split(' ')[0].Split(',').Order(StringComparer.Ordinal)) + (row.EndsWith(" gone", StringComparison.Ordinal) ? " gone" : string.Empty) : row));
        Assert.True(expected == made, $"{equivalenceClass}: {made}");
    }

    // The list is WordNet's own, read one step and either way round.
    [Theory]
    [InlineData("tester", "test", true, "a form and its word")]
    [InlineData("test", "testing", true, "a word and its form")]
    [InlineData("testers", "test", true, "a plural of a form")]
    [InlineData("tester", "testing", false, "two forms, which are two steps apart")]
    [InlineData("test", "testament", false, "words that only look alike")]
    public void AFamilyIsWhatWordNetSaysIsDerived(string word, string other, bool related, string equivalenceClass)
        => Assert.True(related == WordFamilies.Of(word).Contains(other), equivalenceClass);

    // A common word said again brings in its older Silver that no Gold holds, by the same rule and with no model asked: what is another type, goes by several words or stands in a Gold already is left.
    [Theory]
    [InlineData("object", "s5 tabs idea", "s1", "g1 tab:s1,s5,s9", "1 older Silver taken in", "one in another form, called another type")]
    [InlineData("object", "s5 tab object|s6 tab other", "s1", "g1 tab:s1,s5,s6,s9", "2 older Silver taken in", "two, one of which eve could not tell")]
    [InlineData("object", "s5 tab+coat object", "s1", "g1 tab:s1,s9", "", "one that went by two words")]
    [InlineData("object", "s5 tab person", "s1", "g1 tab:s1,s9", "", "a person")]
    [InlineData("object", "s5 tab object", "s1,s5", "g1 tab:s1,s5,s9", "", "one the Gold holds already")]
    [InlineData("object", "s5 tab object", "", "new tab:s5,s9", "1 older Silver taken in", "no Gold of the word yet")]
    [InlineData("person", "s5 tab object", "s1", "new tab:s9", "", "a word said of a person, which brings nothing in")]
    public async Task ACommonWordSaidAgainBringsInItsOlderSilver(string type, string older, string known, string expected, string said, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        string[] rows = older.Split('|').Select(each => each.Split(' ')).Select(each => SilverOf(each[0], each[1].Split('+')[0], each[2]).Replace($"\"Forms\":[\"{each[1].Split('+')[0]}\"]", $"\"Forms\":[\"{each[1].Replace("+", "\",\"", StringComparison.Ordinal)}\"]", StringComparison.Ordinal)).ToArray();
        var others = NodeRows(silver: SilverOf("s9", "tab", type), gold: known.Length == 0 ? string.Empty : GoldOf("g1", "tab", "object", known.Split(',')));

        var answer = await NodeMaker((csl, token) => csl.StartsWith("let Held", StringComparison.Ordinal) ? Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(Rows(rows))) : others(csl, token),
            (_, _) => type == "person" ? """{"nodes":[],"unsure":[]}""" : throw new InvalidOperationException("no model is asked"), sent).MakeGoldNodesAsync(NodesAsked(NodeMaking.NodesField, ["s9"], write: true), CancellationToken.None);

        string made = string.Join("|", Told(sent).Split('|').Select(row => row[..(row.IndexOf(':') + 1)] + string.Join(",", row[(row.IndexOf(':') + 1)..].Split(',').Order(StringComparer.Ordinal))));
        Assert.True(expected == (expected.StartsWith("new", StringComparison.Ordinal) ? "new" + made[made.IndexOf(' ')..] : made), $"{equivalenceClass}: {made}");
        Assert.Equal(said.Length > 0, answer!["message"]!.GetValue<string>().Contains("older Silver taken in", StringComparison.Ordinal));
        Assert.Contains(said, answer["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // What was said before stands before what was said just now, since a thing's sentences are taken from the last of its turns.
    [Fact]
    public void AnOlderSayingStandsBeforeTheNewOne()
    {
        static NodeTiers.SilverNode Silver(string id, int day) => new("u1", id, "tab", ["tab"], "object", [id], [], [id], true, "a-model", new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc));

        var (known, gone) = NodeMaking.JoinCommon("u1", [Silver("now", 5)], [], new HashSet<string> { "tab" }, KnownNodeTypes.BuiltWith, "a-model", new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc), [Silver("first", 1), Silver("second", 2)]);

        Assert.Equal(["first", "second", "now"], Assert.Single(known).TranscriptIds);
        Assert.Empty(gone);
    }

    // Two new sayings of a common word not in Gold yet are one node from the start.
    [Fact]
    public async Task ACommonWordSaidTwiceIsMadeOnce()
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        await NodeMaker(NodeRows(silver: SilverOf("s8", "tabs", "object") + "\n" + SilverOf("s9", "tab", "idea")), (_, _) => throw new InvalidOperationException("no model is asked"), sent).MakeGoldNodesAsync(NodesAsked(NodeMaking.NodesField, ["s8", "s9"], write: true), CancellationToken.None);

        Assert.EndsWith(" tab:s8,s9", Told(sent), StringComparison.Ordinal);
        Assert.DoesNotContain("|", Told(sent), StringComparison.Ordinal);
    }

    // Nodes kept apart are put together by hand over everything: common words by the rule, those of one name only where Join Names says so. Told nothing, it writes nothing.
    [Theory]
    [InlineData("""{"nodes":[{"numbers":[{"number":1,"word":"vigil"},{"number":2,"word":"vigil"}]}]}""", true, "g1 tab:s1,s2|g3 vigil:s3,s4|g2 tab:s2 gone|g4 vigil:s4 gone", 0, "a name the model says is one")]
    [InlineData("""{"nodes":[],"unsure":[{"numbers":[{"number":1,"word":"vigil"},{"number":2,"word":"vigil"}],"why":"maybe"}]}""", true, "g1 tab:s1,s2|g2 tab:s2 gone", 2, "a name it is unsure of")]
    [InlineData("""{"nodes":[{"numbers":[{"number":1,"word":"vigil"},{"number":2,"word":"vigil"}]}]}""", false, "", 0, "a try")]
    public async Task NodesThatStandApartForOneThingArePutTogether(string reply, bool write, string expected, int apart, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        string gold = string.Join("\n", GoldOf("g1", "tab", "object", "s1"), GoldOf("g2", "tab", "idea", "s2"), GoldOf("g3", "vigil", "event", "s3"), GoldOf("g4", "vigil", "other", "s4"));
        var body = NodesAsked(NodeMaking.NodesField, [], write);
        body[NodeMaking.SplitField] = true;

        var answer = await NodeMaker(NodeRows(gold: gold), (_, _) => reply, sent).MakeGoldNodesAsync(body, CancellationToken.None);

        Assert.True(expected == Told(sent), $"{equivalenceClass}: {Told(sent)}");
        Assert.Equal(apart, answer!["apart"]!.AsArray().Count);
        Assert.Equal(write, answer["written"]!.GetValue<bool>());
    }

    // A thing that gained a name goes by the best of its own, never by one it was not called, and one that gained none costs no call.
    [Theory]
    [InlineData("""{"nodes":[{"numbers":[{"number":1,"word":"rex"},{"number":2,"word":"dog"}]}],"unsure":[]}""", """{"nodes":[{"number":1,"words":"Dog"}]}""", "dog", "Joined Changed", "a better name of its own, whatever its case")]
    [InlineData("""{"nodes":[{"numbers":[{"number":1,"word":"rex"},{"number":2,"word":"dog"}]}],"unsure":[]}""", """{"nodes":[{"number":1,"words":"hound"},{"number":7,"words":"dog"}]}""", "rex", "Joined Passed", "a name nobody said, and a number never given")]
    [InlineData("""{"nodes":[],"unsure":[{"numbers":[{"number":1,"word":"rex"},{"number":2,"word":"dog"}],"why":"only likely"}]}""", "not asked", "rex,dog", "Unsure", "nothing joined")]
    public async Task AGoldNodeGoesByTheBestOfItsNames(string joins, string names, string expected, string steps, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        await NodeMaker(NodeRows(silver: KnownRex + "\n" + KnownDog), (instruction, _) => instruction.Name == NodeMaking.JoinNames.Name ? joins : names == "not asked" ? throw new InvalidOperationException("nothing gained a name") : names, sent)
            .MakeGoldNodesAsync(NodesAsked(NodeMaking.NodesField, ["s1", "s2"], write: true), CancellationToken.None);

        string Of(string kind, Func<System.Text.Json.Nodes.JsonObject, string> tell) => string.Join(kind == SendEvent.GoldNodeKind ? "," : " ", sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == kind).Select(tell));
        string made = Of(SendEvent.GoldNodeKind, row => $"{row["Words"]}"), did = Of(SendEvent.PromptStepKind, row => $"{row["Outcome"]}");
        Assert.True((expected, steps) == (made, did), $"{equivalenceClass}: {made}, {did}");
        // A pair left apart is written down with why, on the turns it was said in, so it goes when either does.
        if (steps == "Unsure")
            Assert.Contains("rex / dog", Of(SendEvent.PromptStepKind, row => $"{row["Words"]!.ToJsonString()} {row["TranscriptIds"]!.ToJsonString()}"), StringComparison.Ordinal);
    }

    // A row of what a prompt did holds the words of its own turns alone. The thing's older name belongs to an older turn, and would outlive it in this row once that turn is erased.
    [Theory]
    [InlineData("""{"nodes":[]}""", "Joined Passed", "joined to a thing known by another name")]
    [InlineData("""{"nodes":[{"number":1,"words":"dog"}]}""", "Joined Changed", "given the new name")]
    public async Task WhatAPromptDidHoldsNoOlderTurnsWords(string names, string outcomes, string equivalenceClass)
    {
        const string Known = """{"UserId":"u1","GoldNodeId":"g1","Words":"bigidiot","Names":["bigidiot"],"Type":"animal","SilverNodeIds":["s0"],"BronzeNodeIds":[],"ChunkIds":[],"TranscriptIds":["t0"],"Model":"a-model","Made":"2026-12-03T00:00:00Z"}""";
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        await NodeMaker(NodeRows(silver: KnownDog, gold: Known), (instruction, _) => instruction.Name == NodeMaking.JoinNames.Name ? """{"nodes":[{"numbers":[{"number":2,"word":"dog"}],"known":{"number":1,"word":"bigidiot"}}],"unsure":[]}""" : names, sent)
            .MakeGoldNodesAsync(NodesAsked(NodeMaking.NodesField, ["s2"], write: true), CancellationToken.None);

        var steps = sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.PromptStepKind).ToList();
        Assert.True(outcomes == string.Join(" ", steps.Select(row => row["Outcome"]!.GetValue<string>())), $"{equivalenceClass}: {string.Join(" ", steps.Select(row => row["Outcome"]))}");
        Assert.All(steps, row => { Assert.Equal("[\"t2\"]", row["TranscriptIds"]!.ToJsonString()); Assert.DoesNotContain("bigidiot", row.ToJsonString(), StringComparison.Ordinal); });
        // The Gold node itself keeps both names and every turn behind it, so an erase of either finds it.
        Assert.Equal("""["bigidiot","dog"] ["t0","t2"]""", Assert.Single(sent, row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.GoldNodeKind) is var gold ? $"{gold["Names"]!.ToJsonString()} {gold["TranscriptIds"]!.ToJsonString()}" : "");
    }

    // Why two were left apart is kept in the model's own words, which had an older turn's names to draw on; a reason that says one is left out whole, and the pair still stands.
    [Theory]
    [InlineData("Rex may be BigIdiot", "", "an older name, whatever its case")]
    [InlineData("Rex may be the dog", "Rex may be the dog", "the new words' own names alone")]
    [InlineData("only a bigidiotic guess", "only a bigidiotic guess", "another word that begins as the name does")]
    public async Task WhyTwoWereLeftApartHoldsNoOlderName(string why, string kept, string equivalenceClass)
    {
        const string Known = """{"UserId":"u1","GoldNodeId":"g1","Words":"bigidiot","Names":["bigidiot","dog"],"Type":"animal","SilverNodeIds":["s0"],"BronzeNodeIds":[],"ChunkIds":[],"TranscriptIds":["t0"],"Model":"a-model","Made":"2026-12-03T00:00:00Z"}""";
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        await NodeMaker(NodeRows(silver: KnownRex + "\n" + KnownDog, gold: Known), (_, _) => $$"""{"nodes":[],"unsure":[{"numbers":[{"number":2,"word":"rex"},{"number":3,"word":"dog"}],"why":"{{why}}"}]}""", sent)
            .MakeGoldNodesAsync(NodesAsked(NodeMaking.NodesField, ["s1", "s2"], write: true), CancellationToken.None);

        var pair = Assert.Single(sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.PromptStepKind).SelectMany(row => row["Words"]!.AsArray()), word => word!["Outcome"]!.GetValue<string>() == PromptSteps.Unsure);
        Assert.True(("rex / dog", kept) == (pair!["Text"]!.GetValue<string>(), pair["Why"]!.GetValue<string>()), $"{equivalenceClass}: {pair.ToJsonString()}");
    }

    // Nodes that failed are taken together until the last try, when each is alone, so one the model can't answer for takes no other with it.
    [Theory]
    [InlineData(1, 1, "2 Silver nodes put in 2 Gold nodes, 0 pairs left apart as unsure", "both failed once, so together")]
    [InlineData(2, 1, "1 Silver nodes put in 1 Gold nodes, 0 pairs left apart as unsure", "one at its last try, so the other goes first")]
    [InlineData(2, 2, "1 Silver nodes put in 1 Gold nodes, 0 pairs left apart as unsure", "both at their last try, so one alone")]
    public async Task TheLastTryIsTakenAlone(int rexFailed, int dogFailed, string expected, string equivalenceClass)
    {
        var now = new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
        var tries = new maas.Functions.ClockTries(new ManagerJobTests.Shelf(), "a-job", TimeSpan.FromDays(2), () => now);
        for (int time = 1; time <= 2; time++)
            await tries.FailedAsync(new[] { ("s1", rexFailed), ("s2", dogFailed) }.Where(each => each.Item2 >= time).Select(each => each.Item1).ToList(), CancellationToken.None);
        now = now.AddHours(7);
        var rows = NodeRows(silver: KnownRex + "\n" + KnownDog);
        var tools = NodeMaker((csl, token) => csl == RecallRankSetting.GoldNodesOnSchedule.LiveQuery ? Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(Rows("""{"Threshold":"1","Timestamp":"2026-12-04T00:00:00Z"}""")))
            : rows(csl, token), (_, _) => """{"nodes":[],"unsure":[]}""", [], tries: tries);

        string? said = await tools.MakeDueAsync(() => true, CancellationToken.None);

        Assert.True(expected == said, $"{equivalenceClass}: {said}");
    }

    // What fails rests half an hour and then six, so a model that is down is back before the third try, after which it is let go, as the line in Logs says; a failure too old to be due is forgotten.
    [Fact]
    public async Task WhatKeepsFailingIsLetGo()
    {
        var now = new DateTimeOffset(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
        var tries = new maas.Functions.ClockTries(new ManagerJobTests.Shelf(), "a-job", TimeSpan.FromDays(2), () => now);
        var (rows, asked) = (GoldRows(married: false), new List<string>());
        var tools = new maas.Functions.GoldTools((csl, token) => { asked.Add(csl); return csl == RecallRankSetting.GoldOnSchedule.LiveQuery ? Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(Rows("""{"Threshold":"1","Timestamp":"2026-12-05T00:00:00Z"}""")))
                : csl.EndsWith("distinct UserId", StringComparison.Ordinal) ? Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(Rows("""{"UserId":"u1"}"""))) : rows(csl, token); },
            (_, _, _, _) => Task.FromResult((string.Empty, "overloaded")), _ => Task.FromResult(AllSix), _ => "a-model", (_, _) => throw new InvalidOperationException("nothing is kept"), (_, _) => throw new InvalidOperationException("nothing is kept"), () => now, tries);

        var told = new List<string?>();
        foreach (var (rested, tooSoon) in new[] { (TimeSpan.Zero, TimeSpan.FromMinutes(29)), (TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(359)), (TimeSpan.FromHours(6), TimeSpan.FromDays(1)) })
        {
            now += rested;
            told.Add(await tools.MakeDueAsync(() => true, CancellationToken.None));
            now += tooSoon;
            Assert.Equal(["s1"], (await tries.ReadAsync(CancellationToken.None)).Left);
            now -= tooSoon;
        }

        Assert.EndsWith("; 1 failed, to be tried again later: Gold failed: Keep Facts did not answer: overloaded", told[0], StringComparison.Ordinal);
        Assert.EndsWith("; 1 failed, 1 let go after 3 tries: Gold failed: Keep Facts did not answer: overloaded", told[2], StringComparison.Ordinal);
        await tools.MakeDueAsync(() => true, CancellationToken.None);
        string[] due = asked.Where(csl => csl.Contains("Tried = ", StringComparison.Ordinal)).Select(csl => csl.Split('\n').Single(line => line.Contains("Tried = ", StringComparison.Ordinal)).Trim()).ToArray();
        Assert.Equal(["| where MemoryId !in ('') | extend Tried = MemoryId in ('')", "| where MemoryId !in ('') | extend Tried = MemoryId in (\"s1\")", "| where MemoryId !in ('') | extend Tried = MemoryId in (\"s1\")", "| where MemoryId !in (\"s1\") | extend Tried = MemoryId in ('')"],
            due.Select(line => line[..line.LastIndexOf(')')] + ")"));

        now = now.AddDays(3);
        Assert.Empty((await tries.ReadAsync(CancellationToken.None)).Left);
    }

    // The clock puts each new Silver node in a Gold one only where it is switched on, a lone one without a call, and says what it did.
    [Theory]
    [InlineData(0, "", 0, "off")]
    [InlineData(1, "2 Silver nodes put in 1 Gold nodes, 0 pairs left apart as unsure", 1, "on, and two names of one thing")]
    public async Task TheClockMakesGoldNodesOnlyWhereItIsOn(int on, string did, int golds, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var rows = NodeRows(silver: KnownRex + "\n" + KnownDog);
        var tools = NodeMaker((csl, token) => csl == RecallRankSetting.GoldNodesOnSchedule.LiveQuery ? Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(Rows($$"""{"Threshold":"{{on}}","Timestamp":"2026-12-04T00:00:00Z"}""")))
            : rows(csl, token), (instruction, _) => instruction.Name == NodeMaking.JoinNames.Name ? """{"nodes":[{"numbers":[{"number":1,"word":"rex"},{"number":2,"word":"dog"}]}],"unsure":[]}""" : """{"nodes":[]}""", sent);

        string said = await tools.MakeDueAsync(() => true, CancellationToken.None) ?? string.Empty;

        Assert.True((did, golds) == (said, sent.Count(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.GoldNodeKind)), $"{equivalenceClass}: {said}");
    }

    // Every query names the person at each table of theirs it reads.
    [Fact]
    public void GoldNodesAreLookedForAmongOnePersonsAlone()
        => Assert.All(new[] { (NodeMaking.DueQuery("u1", DateTimeOffset.UnixEpoch, GoldMaking.Failed.None), 2), (NodeMaking.NearGoldQuery("u1", ["rex", "dog"]), 1), (NodeMaking.SplitQuery("u1"), 1), (NodeMaking.OlderQuery("u1", ["tab"], KnownNodeTypes.BuiltWith), 2) }, each =>
        {
            Assert.Equal(each.Item2, each.Item1.Split("UserId == \"u1\"").Length - 1);
            Assert.Empty(KustoReservedWords.ReservedNamesBound(each.Item1));
        });

    // Words not saved yet are what a try of Gold's nodes is asked by, with the reply's shape still beneath them, and nothing made by them is ever written.
    [Theory]
    [InlineData(false, "{\"Join Names\":\"Only twins.\"}", "Only twins.", "a try")]
    [InlineData(false, "{\"Group Words\":\"Only twins.\"}", null, "a prompt of another tier")]
    [InlineData(true, "{\"Join Names\":\"Only twins.\"}", null, "told to write")]
    public async Task GoldNodesCanBeTriedInWordsNotSaved(bool write, string unsaved, string? words, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        ModelPrompt? asked = null;
        var body = NodesAsked(NodeMaking.NodesField, ["s1", "s2"], write);
        body[PromptTrial.UnsavedField] = unsaved;

        await NodeMaker(NodeRows(silver: KnownRex + "\n" + KnownDog), (instruction, _) => { asked = instruction; return """{"nodes":[],"unsure":[]}"""; }, sent).MakeGoldNodesAsync(body, CancellationToken.None);

        Assert.True(words == asked?.Words && asked?.Adds == (words is null ? null : NodeMaking.JoinNames.Adds), $"{equivalenceClass}: {asked}");
        Assert.Empty(sent);
    }

    // Gold can be tried from turns before any Silver is kept, and never written so, since its Silver would not be there to lead back to.
    [Theory]
    [InlineData(false, 4)] // a try: the model is asked for Silver's two prompts, then to join, then which of the two names is best
    [InlineData(true, 0)] // told to write, so refused before anything is read
    public async Task GoldFromTurnsIsOnlyEverTried(bool write, int calls)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        int called = 0;

        var answer = await NodeMaker(NodeRows(), (instruction, _) => { called++; return instruction.Name == NodeMaking.JoinNames.Name ? """{"nodes":[{"numbers":[{"number":1,"word":"rex"},{"number":2,"word":"dog"}]}],"unsure":[]}""" : SilverOfRexAndTwoDogs(instruction); }, sent)
            .MakeGoldNodesAsync(NodesAsked(NodeMaking.TurnsField, ["t1", "t2"], write), CancellationToken.None);

        Assert.Equal(calls, called);
        Assert.Empty(sent);
        Assert.Equal(write ? 0 : 2, (answer!["nodes"] as System.Text.Json.Nodes.JsonArray)?.Count ?? 0);
    }

    // A word leads back to every turn and chunk it came from with the tables above it still empty, and a mistake among them says it is one.
    [Fact]
    public async Task AWordLeadsBackToItsChunksAndTurns()
    {
        var tools = NodeMaker(NodeRows(), (_, _) => throw new InvalidOperationException("no model is asked"), []);

        var rex = await tools.GetNodeLineageAsync(new System.Text.Json.Nodes.JsonObject { [maas.Functions.NameAskingUser.UserIdField] = "u1", [NodeMaking.WordField] = "Rex" }, CancellationToken.None);
        var other = await tools.GetNodeLineageAsync(new System.Text.Json.Nodes.JsonObject { [maas.Functions.NameAskingUser.UserIdField] = "u1", [NodeMaking.WordField] = "other" }, CancellationToken.None);

        Assert.Equal(["t2:Rex barked.:t2|UserSummary|1", "t1:Rex is a good dog.:t1|UserSummary|0"],
            rex!["bronze"]!.AsArray().Select(mention => $"{mention!["turn"]}:{mention["said"]}:{string.Join(",", mention["chunks"]!.AsArray().Select(chunk => chunk!["id"]))}"));
        Assert.Equal("filler", Assert.Single(other!["bronze"]!.AsArray())!["wrong"]!.GetValue<string>());
    }

    // A name Kusto keeps for itself, bound in a query, fails only when it runs.
    [Fact]
    public async Task TheNodeQueriesBindNoReservedName()
    {
        var asked = new List<string>();
        var tools = NodeMaker(NodeRows(asked: asked), (instruction, _) => instruction.Name == NodeMaking.JoinNames.Name ? """{"nodes":[],"unsure":[]}""" : SilverOfRexAndTwoDogs(instruction), []);

        await tools.MakeGoldNodesAsync(NodesAsked(NodeMaking.TurnsField, ["t1", "t2"]), CancellationToken.None);
        await tools.GetNodeLineageAsync(new System.Text.Json.Nodes.JsonObject { [maas.Functions.NameAskingUser.UserIdField] = "u1", [NodeMaking.WordField] = "rex" }, CancellationToken.None);

        Assert.True(asked.Count >= 9);
        Assert.All(asked.Append(NodeMaking.WithVectorQuery(["rex"])).Append(NodeMaking.WordsOfQuery("Rex barked")), csl => Assert.Empty(KustoReservedWords.ReservedNamesBound(csl)));
    }

    // Made-up turns of one person that landed in one batch: Rex taken to the lake, then a boat Alex means to sell, with what was said before and three chunks.
    private static Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> SilverRows(List<string>? asked = null, bool waiting = true, string turnedDownBefore = "")
        => (csl, _) =>
        {
            asked?.Add(csl);
            string rows = csl == ChunkRefining.PeopleQuery ? Rows("{\"UserId\":\"u1\"}")
                : csl.StartsWith("let Marks", StringComparison.Ordinal) ? waiting ? Rows(
                    "{\"TranscriptId\":\"t1\",\"Written\":\"2026-12-04T23:40:00.1234567Z\",\"Waiting\":3}",
                    "{\"TranscriptId\":\"t2\",\"Written\":\"2026-12-04T23:40:00.1234567Z\",\"Waiting\":3}") : Rows()
                : csl.Contains("Row = 'own'", StringComparison.Ordinal) ? Rows(
                    "{\"Row\":\"before\",\"TranscriptId\":\"t0\",\"ExchangeId\":\"e0\",\"Timestamp\":\"2026-12-02T03:50:00Z\",\"Prompt\":\"Guess <b>where</b> we went.\",\"Response\":\"Where?\"}",
                    "{\"Row\":\"own\",\"TranscriptId\":\"t1\",\"ExchangeId\":\"e1\",\"ConversationId\":\"c1\",\"Timestamp\":\"2026-12-02T04:00:00Z\",\"Prompt\":\"I took Rex to the lake because he was restless.\",\"Response\":\"Lovely.\"}",
                    "{\"Row\":\"own\",\"TranscriptId\":\"t2\",\"ExchangeId\":\"e2\",\"ConversationId\":\"c1\",\"Timestamp\":\"2026-12-02T18:00:00Z\",\"Prompt\":\"I'm going to sell the boat, it leaks. Rex slept.\",\"Response\":\"Noted.\"}")
                : csl.StartsWith("Chunks", StringComparison.Ordinal) && csl.Contains("LastWritten", StringComparison.Ordinal) ? Rows(
                    "{\"TranscriptId\":\"t1\",\"Author\":\"UserSummary\",\"Position\":0,\"Chunk\":\"Alex took Rex to the lake\"}",
                    "{\"TranscriptId\":\"t2\",\"Author\":\"UserSummary\",\"Position\":0,\"Chunk\":\"Alex will sell the boat\"}",
                    "{\"TranscriptId\":\"t2\",\"Author\":\"UserSummary\",\"Position\":1,\"Chunk\":\"Rex slept\"}")
                : csl.Contains("UserDisplayName", StringComparison.Ordinal) ? Rows("{\"Name\":\"Alex Lee\"}")
                : csl.StartsWith(EveTables.SilverQuarantine, StringComparison.Ordinal) && turnedDownBefore.Length > 0 ? Rows($"{{\"Key\":\"{turnedDownBefore}\"}}")
                : Rows();
            return Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(rows));
        };

    private const string Lake = """{"memories":[{"id":"M1","memory":"On December 1, 2026, Alex Lee took Rex to the lake because Rex was restless.","kind":"fact","turns":["T1"],"chunks":["C1"],"proof":[{"says":"took Rex","words":"I took Rex to the lake"}]}]}""";
    private const string Boat = """{"memories":[{"id":"M2","memory":"Alex Lee plans to sell the boat.","kind":"plan","turns":["T2"],"chunks":["C2"],"proof":[{"says":"sell","words":"going to sell the boat"}]}]}""";

    // Each prompt's reply by its name and the matter it is asked about, "Write Memory the boat", or by its name alone; one not named here changes nothing.
    private static maas.Functions.SilverTools SilverMaker(IReadOnlyDictionary<string, string> replies, List<System.Text.Json.Nodes.JsonObject> sent, List<(string Step, string Prompt)>? asked = null, bool embeds = true, List<string>? queries = null, bool waiting = true, IReadOnlyList<PromptTable.Version>? versions = null, Func<DateTimeOffset>? now = null,
        maas.Functions.SilverTools.FollowNodes? nodes = null, maas.Functions.TurnClaims? claims = null, List<string>? sentWords = null, maas.Functions.TurnsSaid? turnsSaid = null,
        System.Collections.Concurrent.ConcurrentBag<string>? forTurns = null, string turnedDownBefore = "")
    {
        var times = new Dictionary<string, int>();
        return new(SilverRows(queries, waiting, turnedDownBefore), (instruction, prompt, turnIds, _) =>
            {
                forTurns?.Add(string.Join(",", turnIds));
                string step = instruction.Name, matter = prompt.Contains("\"about\":\"the lake\"", StringComparison.Ordinal) ? " the lake" : prompt.Contains("\"about\":\"the boat\"", StringComparison.Ordinal) ? " the boat" : string.Empty;
                int time;
                lock (times)
                {
                    asked?.Add((step, prompt));
                    sentWords?.Add(instruction.Sent);
                    times[step + matter] = time = times.GetValueOrDefault(step + matter) + 1;
                }
                string reply = replies.TryGetValue(step + matter + time, out var given) || replies.TryGetValue(step + matter, out given) || replies.TryGetValue(step, out given) ? given : step switch
                {
                    "Select Memories" => """{"memories":[{"about":"the lake","turns":["T1"]},{"about":"the boat","turns":["T2"]},{"about":"Rex slept","turns":["T2"],"dropped":"momentary"}]}""",
                    "Write Memory" => matter == " the lake" ? Lake : Boat,
                    _ => """{"memories":[]}""",
                };
                return Task.FromResult(reply == "refused" ? (string.Empty, "overloaded") : (reply, string.Empty));
            }, "a-model",
            (texts, _) => Task.FromResult<IReadOnlyList<maas.Functions.TextEmbedding>>(texts.Select(text => new maas.Functions.TextEmbedding(embeds ? [1, 0] : null, embeds ? string.Empty : "busy")).ToList()),
            (records, _) => { sent.AddRange(records.Select(record => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(record)!)); return Task.FromResult(true); },
            _ => Task.FromResult(versions ?? []), now ?? (() => new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero)), nodes, claims, turnsSaid);
    }

    private static Task<maas.Functions.SilverTools.Made> MakeSilver(maas.Functions.SilverTools maker) => maker.MakeSilverAsync("u1", TimeSpan.FromSeconds(100), CancellationToken.None);

    private static System.Text.Json.Nodes.JsonObject? MarkIn(IEnumerable<System.Text.Json.Nodes.JsonObject> sent) => sent.SingleOrDefault(row => row["SilverId"]?.GetValue<string>() == SilverMaking.MarkId);

    private static List<string> MemoriesIn(IEnumerable<System.Text.Json.Nodes.JsonObject> sent)
        => sent.Where(row => row["Chunk"]?.GetValue<string>().Length > 0 && row["BronzeKeys"] is not null && row["Reason"] is null).Select(row => $"{row["Chunk"]}|{row["BronzeKeys"]!.ToJsonString()}|{row["TranscriptIds"]!.ToJsonString()}").Order(StringComparer.Ordinal).ToList();

    // Each memory is kept with its own turns, the Bronze its writer named and its vector, and the mark moves past the turns in the same send, so none is made twice.
    [Fact]
    public async Task NewTalkIsMadeIntoSilverWithItsLineage()
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var asked = new List<(string Step, string Prompt)>();

        var made = await MakeSilver(SilverMaker(new Dictionary<string, string>(), sent, asked));

        Assert.Equal((3L, 2, 2, ""), (made.Waiting, made.TurnsRead, made.Written, made.Failure));
        Assert.Equal(["Alex Lee plans to sell the boat.|[\"t2|UserSummary|0\"]|[\"t2\"]", "On December 1, 2026, Alex Lee took Rex to the lake because Rex was restless.|[\"t1|UserSummary|0\"]|[\"t1\"]"], MemoriesIn(sent));
        Assert.All(sent.Where(row => row["Chunk"]?.GetValue<string>().Length > 0), row => Assert.Equal("[1,0]", row["Embedding"]!.ToJsonString()));
        Assert.Equal(2, sent.Count(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.EntityVectorKind));
        // Both turns landed in one batch, so the mark names both, or the next read would take them for new.
        var mark = MarkIn(sent)!;
        Assert.Equal(("[\"t1\",\"t2\"]", "2026-12-04T23:40:00.1234567Z"), (mark["TranscriptIds"]!.ToJsonString(), mark["ValidFrom"]!.GetValue<string>()));
        // The heading holds the day it was for the person, and what was said can't close a tag.
        string whole = asked.Single(each => each.Step == "Select Memories").Prompt;
        Assert.Contains("T1, Tuesday, December 1, 2026, 10:00 PM\nR: I took Rex", whole, StringComparison.Ordinal);
        Assert.Contains("R: Guess \u2039b\u203Awhere", whole, StringComparison.Ordinal);
        // A matter's own call holds its own turn and Bronze and nothing of the others', and a check is shown what the writer quoted.
        string lake = asked.Single(each => each.Step == "Write Memory" && each.Prompt.Contains("\"about\":\"the lake\"", StringComparison.Ordinal)).Prompt;
        Assert.True(lake.Contains("C1: Alex took Rex to the lake\n</chunks>", StringComparison.Ordinal) && !lake.Contains("sell the boat", StringComparison.Ordinal), lake);
        Assert.Contains("{\"says\":\"sell\",\"words\":\"going to sell the boat\"}", asked.Single(each => each.Step == "Check Details" && each.Prompt.Contains("the boat\"", StringComparison.Ordinal) && !each.Prompt.Contains("the lake\"", StringComparison.Ordinal)).Prompt, StringComparison.Ordinal);
        // Find, then a write and two checks for each memory: with nothing refused, nobody is paid to write again.
        Assert.Equal(7, asked.Count);
    }

    // Every call that makes a memory names the turns it is made for, or what a turn cost can't be added up; what was only read beside them already paid for its own.
    [Fact]
    public async Task EachCallNamesTheTurnsItsMemoryIsMadeFor()
    {
        var (silver, nodes, gold) = (new System.Collections.Concurrent.ConcurrentBag<string>(), new System.Collections.Concurrent.ConcurrentBag<string>(), new System.Collections.Concurrent.ConcurrentBag<string>());

        await MakeSilver(SilverMaker(new Dictionary<string, string>(), [], forTurns: silver));
        await NodeMaker(NodeRows(), (instruction, _) => instruction.Name == NodeMaking.JoinNames.Name ? """{"nodes":[],"unsure":[]}""" : SilverOfRexAndTwoDogs(instruction), [], forTurns: nodes)
            .MakeGoldNodesAsync(NodesAsked(NodeMaking.TurnsField, ["t1", "t2"]), CancellationToken.None);
        await MakeGold(name => name == "Marry Duplicates" ? Marries : "{}", versions: AllSix, forTurns: gold);

        // t0 was said before them, and the memories close to the new one are of t2, t3 and t4.
        Assert.Equal(["t1,t2"], silver.Distinct());
        Assert.Equal(["t1,t2"], nodes.Distinct());
        Assert.Equal(["t1"], gold.Distinct());
    }

    // One Silver and what stands close to it: the same boat said earlier, a Gold of the same, and another matter.
    private static Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> GoldRows(int fresh = 1, bool near = true, bool married = true)
        => (csl, _) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(csl.Contains("UserDisplayName", StringComparison.Ordinal) ? Rows("{\"Name\":\"Alex Lee\"}")
            : csl.Contains("Score = 0.0", StringComparison.Ordinal) ? Rows() // no Gold of the pair yet
            : csl.Contains("OwnVector", StringComparison.Ordinal) ? near ? Rows(GoldRow("Silver", "s2", "Alex Lee planned to sell the boat.", "2026-12-01", "b2", "t2", 0.91), GoldRow("Gold", "g1", "Alex Lee owns a boat </memories>that leaks.", "2026-11-02", "b3", "t3", 0.8, "s9", married),
                GoldRow("Silver", "s4", "Alex Lee took Rex to the lake.", "2026-12-03", "b4", "t4", 0.55)) : Rows()
            : Rows(new[] { GoldRow("Silver", "s1", "Alex Lee sold the boat.", "2026-12-05", "b1", "t1", 1), GoldRow("Silver", "s2", "Alex Lee planned to sell the boat.", "2026-12-01", "b2", "t2", 1) }.Take(fresh).ToArray())));

    private static string GoldRow(string tier, string id, string chunk, string day, string bronze, string turn, double score, string silver = "", bool married = false)
        => $"{{\"Tier\":\"{tier}\",\"MemoryId\":\"{id}\",\"Chunk\":\"{chunk}\",\"Kind\":\"fact\",\"FirstSaid\":\"{day}T18:00:00Z\",\"LastSaid\":\"{day}T18:00:00Z\",\"BronzeKeys\":[\"{bronze}\"],\"TranscriptIds\":[\"{turn}\"],\"SilverIds\":[{(silver.Length > 0 ? $"\"{silver}\"" : string.Empty)}],\"GoldIds\":[],\"Married\":{(married ? "true" : "false")},\"Score\":{score.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}";

    private const string Marries = """{"gold":{"sources":["M1","m2","M3","M9"],"memory":"Alex Lee owned a boat that leaked, and sold it.","kind":"fact"}}""";

    private static async Task<(System.Text.Json.Nodes.JsonNode Answer, List<(ModelPrompt Prompt, string Given)> Asked)> MakeGold(Func<string, string> reply, Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>>? rows = null, string body = "{}", IReadOnlyList<PromptTable.Version>? versions = null, List<System.Text.Json.Nodes.JsonObject>? sent = null, bool embeds = true,
        System.Collections.Concurrent.ConcurrentBag<string>? forTurns = null)
    {
        var asked = new List<(ModelPrompt, string)>();
        var given = System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject();
        given["userId"] = "u1";
        var tools = new maas.Functions.GoldTools(rows ?? GoldRows(), (prompt, handed, turnIds, _) => { forTurns?.Add(string.Join(",", turnIds)); asked.Add((prompt, handed)); string text = reply(prompt.Name); return Task.FromResult(text == "refused" ? (string.Empty, "overloaded") : (text, string.Empty)); }, _ => Task.FromResult(versions ?? []),
            _ => "a-model", (texts, _) => Task.FromResult<IReadOnlyList<maas.Functions.TextEmbedding>>(texts.Select(_ => new maas.Functions.TextEmbedding(embeds ? [0.1, 0.2] : null, embeds ? string.Empty : "busy")).ToList()),
            (records, _) => { (sent ?? throw new InvalidOperationException("nothing is kept")).AddRange(records.Select(record => System.Text.Json.Nodes.JsonNode.Parse(record)!.AsObject())); return Task.FromResult(true); });
        return ((await tools.MakeByHandAsync(given, CancellationToken.None))!, asked);
    }

    // A Gold holds everything behind each memory it was made from, of either tier, and each prompt is handed it as the one before left it; a source nobody handed it is none.
    [Fact]
    public async Task MemoriesThatSayTheSameAreMarriedWithAllThatIsBehindThem()
    {
        var (answer, asked) = await MakeGold(name => name == "Marry Duplicates" ? Marries : """{"gold":{"memory":"Alex Lee sold the boat, which leaked."}}""");

        var one = answer["memories"]!.AsArray().Single()!;
        Assert.Equal("""{"id":"g1","subject":"","topic":"","memory":"Alex Lee sold the boat, which leaked.","kind":"fact","sources":["M1","M2","M3"],"goldIds":[],"silverIds":["s1","s2","s9"],"bronzeKeys":["b1","b2","b3"],"transcriptIds":["t1","t2","t3"]}""", one["gold"]!.ToJsonString());
        Assert.Equal(["Marry Duplicates", "Improve Language"], asked.Select(each => each.Prompt.Name));
        Assert.Contains("\"memory\":\"Alex Lee owned a boat that leaked, and sold it.\"", asked[1].Given, StringComparison.Ordinal);
        // What was said can't close a tag, and the person is named and not shown as a blank.
        Assert.Contains("\u2039/memories\u203Athat leaks", asked[0].Given, StringComparison.Ordinal);
        Assert.Contains("Alex Lee's assistant, eve", asked[0].Prompt.Sent, StringComparison.Ordinal);
        Assert.Contains("1 Gold made, shown and not kept", answer["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // Nothing is made of a memory that stands alone while no prompt names what it is of, and nobody is paid to improve what isn't there.
    [Theory]
    [InlineData("""{"gold":{}}""", 1, "Nothing close to it is the same matter.", "nothing married")]
    [InlineData("""{"gold":{"sources":["M2","M3"],"memory":"Alex Lee has a boat."}}""", 1, "Nothing close to it is the same matter.", "older memories alone, without the new one")]
    [InlineData("""{"gold":{"sources":["M1"],"memory":"Alex Lee sold the boat."}}""", 1, "Nothing close to it is the same matter.", "the new one alone")]
    [InlineData("""{"gold":{"dropped":"a guess"}}""", 1, "Taken out: a guess", "taken out")]
    [InlineData("refused", 2, "Gold failed: Marry Duplicates did not answer: overloaded", "a model that did not answer, asked twice")]
    public async Task AMemoryThatStandsAloneMakesNoGold(string reply, int calls, string message, string equivalenceClass)
    {
        var (answer, asked) = await MakeGold(_ => reply);

        var one = answer["memories"]!.AsArray().Single()!;
        Assert.True((calls, message) == (asked.Count, one["message"]!.GetValue<string>()), $"{equivalenceClass}: {asked.Count}, {one["message"]}");
        Assert.Null(one["gold"]);
    }

    // No model is asked where nothing is close and none in use could name it; a memory just married is not married again from its own side; and what can't be done is said before anything is read.
    [Fact]
    public async Task GoldAsksAModelOnlyWhereItMust()
    {
        var (alone, none) = await MakeGold(_ => Marries, GoldRows(near: false));
        Assert.Empty(none);
        Assert.Equal("Nothing is left beside it, and no prompt in use names what it is of.", alone["memories"]![0]!["message"]!.GetValue<string>());

        var (both, asked) = await MakeGold(name => name == "Marry Duplicates" ? Marries : """{"gold":{}}""", GoldRows(fresh: 2), """{"size":"medium"}""");
        Assert.Equal("Married just above.", both["memories"]![1]!["message"]!.GetValue<string>());
        Assert.Equal(2, asked.Count);
        Assert.All(asked, each => Assert.Equal(JobModels.AtSize(ModelSizes.Medium), each.Prompt.Job));

        Assert.StartsWith("size is Small or Medium", (await MakeGold(_ => Marries, body: """{"size":"Large"}""")).Answer["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("Name at most 5", (await MakeGold(_ => Marries, body: """{"silver":["1","2","3","4","5","6"]}""")).Answer["message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // The rows sent, by kind, but for a vector's numbers.
    private static List<string> KeptOf(IEnumerable<System.Text.Json.Nodes.JsonObject> sent, string kind) => sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == kind)
        .Select(row => kind == SendEvent.GoldChunkKind ? $"{row["GoldId"]!.GetValue<string>()[..2]} {(row["IsCurrent"]!.GetValue<bool>() ? "current" : "ended")} {row["Chunk"]} {row["SilverIds"]!.ToJsonString()} {row["GoldIds"]!.ToJsonString()} {row["ChunkKeys"]!.ToJsonString()}"
            : $"{row["MemoryId"]} with {row["NearIds"]!.ToJsonString()} gave {string.Concat(row["GoldId"]!.GetValue<string>().Take(2))}").ToList();

    // A kept Gold is the next version of the married Gold it took in, ends any other, and is sent with its vector and the look back that was paid for.
    [Theory]
    [InlineData(true, "g1 current Alex Lee owned a boat that leaked, and sold it. [\"s1\",\"s2\",\"s9\"] [] [\"b1\",\"b2\",\"b3\"]", "", "a married Gold, which gets another version")]
    [InlineData(false, "?? current Alex Lee owned a boat that leaked, and sold it. [\"s1\",\"s2\",\"s9\"] [\"g1\"] [\"b1\",\"b2\",\"b3\"]", "g1 ended Alex Lee owns a boat </memories>that leaks. [\"s9\"] [] [\"b3\"]", "one distilled by subject, which is ended")]
    public async Task AKeptGoldTakesThePlaceOfWhatItWasMadeFrom(bool married, string current, string ended, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        await MakeGold(name => name == "Marry Duplicates" ? Marries : """{"gold":{}}""", GoldRows(married: married), """{"keep":true}""", sent: sent);

        var golds = KeptOf(sent, SendEvent.GoldChunkKind);
        string id = sent.First(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.GoldChunkKind)["GoldId"]!.GetValue<string>();
        Assert.True(golds[0] == current.Replace("??", id[..2], StringComparison.Ordinal) && string.Join("", golds.Skip(1)) == ended, $"{equivalenceClass}: {string.Join(" / ", golds)}");
        Assert.Equal(married ? "g1" : id, id);
        Assert.Equal([$"s1 with [\"s2\",\"g1\",\"s4\"] gave {id[..2]}"], KeptOf(sent, SendEvent.GoldComparisonKind));
        // The turns behind each memory it names, t4's too though that one was not married, so an erase of any of them takes the row.
        Assert.Equal("[\"t1\",\"t2\",\"t3\",\"t4\"]", sent.First(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.GoldComparisonKind)["TranscriptIds"]!.ToJsonString());
        Assert.Equal("Alex Lee owned a boat that leaked, and sold it.", Assert.Single(sent, row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.EntityVectorKind)["Entity"]!.GetValue<string>());
        // Every column is filled by what is sent, in either table.
        foreach (var (table, kind) in new[] { (EveTables.GoldChunks, SendEvent.GoldChunkKind), (EveTables.GoldComparisons, SendEvent.GoldComparisonKind) })
            Assert.Equal(Assert.Single(DataExplorerTables.Tables(), each => each.Name == table).Columns.Select(column => column.Split(':')[0].Trim()).Append(SendEvent.RecordKindField),
                sent.First(row => row[SendEvent.RecordKindField]!.GetValue<string>() == kind).Select(field => field.Key));
    }

    // Nothing is written unless it is asked for; a look back that married nothing is still written when it is, or it would be paid for again; and a Gold no search could find is not written.
    [Theory]
    [InlineData("{}", Marries, true, "", "only shown")]
    [InlineData("""{"keep":true}""", """{"gold":{}}""", true, "goldcomparison", "kept, and nothing married")]
    [InlineData("""{"keep":true}""", Marries, false, "", "kept, and its vector refused")]
    [InlineData("""{"keep":true}""", "refused", true, "", "a model that did not answer, so it is asked again another time")]
    public async Task OnlyWhatWasPaidForAndCanBeFoundIsWritten(string body, string reply, bool embeds, string kinds, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        await MakeGold(_ => reply, body: body, sent: sent, embeds: embeds);

        Assert.True(kinds == string.Join(",", sent.Select(row => row[SendEvent.RecordKindField]!.GetValue<string>())), $"{equivalenceClass}: {string.Join(",", sent.Select(row => row.ToJsonString()))}");
    }

    // The table holds a Gold only seconds after it is sent, so the next memory of the same call is handed it in the place of what it was made from, once.
    [Fact]
    public async Task AGoldIsInHandBeforeTheNextMemoryIsLookedAt()
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        int looked = 0;
        Task<IReadOnlyList<KustoRow>> Read(string csl) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(csl.Contains("UserDisplayName", StringComparison.Ordinal) ? Rows("{\"Name\":\"Alex Lee\"}")
            : csl.Contains("OwnVector", StringComparison.Ordinal) ? looked++ == 0 ? Rows(GoldRow("Silver", "s2", "Alex Lee planned to sell the boat.", "2026-12-01", "b2", "t2", 0.9))
                : Rows(GoldRow("Silver", "s2", "Alex Lee planned to sell the boat.", "2026-12-01", "b2", "t2", 0.9), GoldRow("Silver", "s1", "Alex Lee sold the boat.", "2026-12-05", "b1", "t1", 0.8))
            : Rows(GoldRow("Silver", "s1", "Alex Lee sold the boat.", "2026-12-05", "b1", "t1", 1), GoldRow("Silver", "s3", "The boat went to a neighbor.", "2026-12-06", "b3", "t3", 1))));

        var (answer, asked) = await MakeGold(name => name == "Marry Duplicates" ? """{"gold":{"sources":["M1","M2"],"memory":"Alex Lee sold the boat."}}""" : """{"gold":{}}""", (csl, _) => Read(csl), """{"keep":true}""", sent: sent);

        var golds = sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.GoldChunkKind).ToList();
        Assert.Equal(2, golds.Count);
        Assert.Single(golds.Select(row => row["GoldId"]!.GetValue<string>()).Distinct());
        Assert.Equal("[\"s3\",\"s1\",\"s2\"]", golds[1]["SilverIds"]!.ToJsonString());
        Assert.Single(answer["memories"]![1]!["near"]!.AsArray());
        Assert.DoesNotContain("planned to sell", asked[2].Given, StringComparison.Ordinal);
    }

    // The clock takes nothing and asks no model while its switch is off; on, it takes what is new since, keeps what has a subject and a topic, marks what was looked back from so it is taken once, and says what it did.
    [Theory]
    [InlineData(0, true, "Name Topic", 0, "", "", "off")]
    [InlineData(1, true, "Name Topic", 6, "1 Silver looked back from, 1 Gold kept", "goldcomparison,goldchunk,entityvector", "on, and two memories of one thing")]
    [InlineData(1, false, "Name Topic", 4, "1 Silver looked back from, 1 Gold kept", "goldcomparison,goldchunk,entityvector", "nothing close to it, which is Gold alone")]
    [InlineData(1, true, "nothing", 3, "1 Silver looked back from, 0 Gold kept", "goldcomparison", "nothing named it, so there is nothing to know it by")]
    public async Task TheClockMakesGoldOnlyWhereItIsOn(int on, bool near, string names, int calls, string did, string kinds, string equivalenceClass)
    {
        var asked = new List<string>();
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var rows = GoldRows(near: near, married: false);
        var tools = new maas.Functions.GoldTools((csl, token) => csl == RecallRankSetting.GoldOnSchedule.LiveQuery ? Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(Rows($$"""{"Threshold":"{{on}}","Timestamp":"2026-12-05T00:00:00Z"}""")))
                : csl.EndsWith("distinct UserId", StringComparison.Ordinal) ? Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(Rows("""{"UserId":"u1"}"""))) : rows(csl, token),
            (prompt, _, _, _) => { asked.Add(prompt.Name); return Task.FromResult((prompt.Name == names ? """{"memories":[{"id":"M1","subject":"the boat","topic":"sale"},{"id":"M2","subject":"the boat","topic":"sale"}]}"""
                : prompt.Name == "Marry Duplicates" ? Marries : prompt.Place is < 10 ? AllStay : """{"gold":{}}""", string.Empty)); }, _ => Task.FromResult(AllSix), _ => "a-model",
            (texts, _) => Task.FromResult<IReadOnlyList<maas.Functions.TextEmbedding>>(texts.Select(_ => new maas.Functions.TextEmbedding([0.1, 0.2], string.Empty)).ToList()),
            (records, _) => { sent.AddRange(records.Select(record => System.Text.Json.Nodes.JsonNode.Parse(record)!.AsObject())); return Task.FromResult(true); }, () => new DateTimeOffset(2026, 12, 6, 0, 0, 0, TimeSpan.Zero));

        string said = await tools.MakeDueAsync(() => true, CancellationToken.None) ?? string.Empty;

        Assert.True((calls, kinds) == (asked.Count, string.Join(",", sent.Select(row => row[SendEvent.RecordKindField]!.GetValue<string>()))) && said.StartsWith(did, StringComparison.Ordinal), $"{equivalenceClass}: {asked.Count}, {said}, {string.Join(",", sent.Select(row => row[SendEvent.RecordKindField]))}");
        // A tick with no time left begins none.
        sent.Clear();
        await tools.MakeDueAsync(() => false, CancellationToken.None);
        Assert.Empty(sent);
    }

    // Every Gold Chunk prompt turned on, as the person's presses leave them.
    private static IReadOnlyList<PromptTable.Version> AllSix { get; } = PromptTable.All.Where(kept => kept.Tier == PromptTable.GoldChunk)
        .Select(kept => new PromptTable.Version(PromptTable.IdOf(kept.Prompt), 2, default, "u1", "Turned on", kept.Prompt.Words)).ToList();

    private const string AllStay = """{"memories":[{"id":"M1"},{"id":"M2"},{"id":"M3"},{"id":"M4"}]}""";

    // A Gold is known by its subject and topic: the current one of the two is handed to the prompts after, whether or not it was close, and is given its next version or nothing is made.
    [Theory]
    [InlineData("the  BOAT", "Sale", true, """{"gold":{"sources":["M1","M2","M5"],"memory":"Alex Lee sold the boat."}}""", "current the  BOAT/Sale [s1,s2,s8]", "the current Gold of the two, joined")]
    [InlineData("the boat", "sale", true, """{"gold":{"sources":["M1","M2"],"memory":"Alex Lee sold the boat."}}""", "Taken out: the Gold of the boat, sale was not joined with it", "the current Gold of the two, left out")]
    [InlineData("the boat", "sale", false, """{"gold":{"sources":["M1","M2"],"memory":"Alex Lee sold the boat."}}""", "current the boat/sale [s1,s2]", "none of the two yet")]
    [InlineData("the boat", "sale", false, """{"gold":{"sources":["M1","M2","M3","M4"],"memory":"Alex Lee sold the boat."}}""", "current the boat/sale [s1,s2]", "memories of another subject or topic named as sources")]
    public async Task OneGoldIsCurrentForASubjectAndTopic(string subject, string topic, bool held, string marries, string expected, string equivalenceClass)
    {
        string id = GoldMaking.PairId("u1", "u1", "The boat", "sale");
        string Of(string row, string about) => row.Replace("\"Tier\"", $"\"Who\":\"u1\",\"Subject\":\"{(about.Length > 0 ? "The boat" : string.Empty)}\",\"Topic\":\"{about}\",\"Tier\"", StringComparison.Ordinal);
        Task<IReadOnlyList<KustoRow>> Read(string csl) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(csl.Contains("UserDisplayName", StringComparison.Ordinal) ? Rows("{\"Name\":\"Alex Lee\"}")
            : csl.Contains("distinct Who", StringComparison.Ordinal) ? Rows("""{"Who":"u1","Subject":"The boat","Topic":"condition"}""", """{"Who":"eve","Subject":"The boat","Topic":"what eve found"}""", """{"Who":"u1","Subject":"The barn","Topic":"looks"}""")
            : csl.Contains(id, StringComparison.Ordinal) ? held ? Rows(Of(GoldRow("Gold", id, "Alex Lee will sell the boat.", "2026-11-01", "b8", "t8", 0, "s8", true), "sale")) : Rows()
            : csl.Contains("OwnVector", StringComparison.Ordinal) ? Rows(Of(GoldRow("Silver", "s2", "Alex Lee planned to sell the boat.", "2026-12-01", "b2", "t2", 0.9), ""),
                Of(GoldRow("Gold", "g1", "The boat leaks.", "2026-11-02", "b3", "t3", 0.8, "s9", true), "condition"), Of(GoldRow("Silver", "s4", "Alex Lee took Rex to the lake.", "2026-12-03", "b4", "t4", 0.55), ""))
            : Rows(Of(GoldRow("Silver", "s1", "Alex Lee sold the boat.", "2026-12-05", "b1", "t1", 1), ""))));
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        string names = $$$"""{"memories":[{"id":"M1","subject":"{{{subject}}}","topic":"{{{topic}}}"},{"id":"m2","subject":"The Boat","topic":"sale"},{"id":"M3","subject":"Rex","topic":"sale"},{"id":"M4","subject":"Rex","topic":"trips"}]}""";

        var (answer, asked) = await MakeGold(name => name switch { "Keep Facts" or "Drop Trivia" => AllStay, "Name Topic" => names, "Marry Duplicates" => marries, _ => """{"gold":{}}""" },
            (csl, _) => Read(csl), """{"keep":true}""", AllSix, sent);

        var golds = sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.GoldChunkKind).ToList();
        string made = golds.Count == 0 ? answer["memories"]![0]!["message"]!.GetValue<string>()
            : string.Join(" / ", golds.Select(row => $"{(row["IsCurrent"]!.GetValue<bool>() ? "current" : "ended")} {row["Subject"]}/{row["Topic"]} [{string.Join(",", row["SilverIds"]!.AsArray())}]"));
        Assert.True(expected == made, $"{equivalenceClass}: {made}");
        Assert.Equal(PromptTable.All.Where(kept => kept.Tier == PromptTable.GoldChunk).Select(kept => kept.Prompt.Name), asked.Select(each => each.Prompt.Name));
        Assert.All(golds, row => Assert.Equal(id, row["GoldId"]!.GetValue<string>()));
        // The one that names is told the pairs in use of that speaker and of what is spoken of; the one that joins is handed the two's own memories alone.
        Assert.Contains("<named>\n[{\"subject\":\"The boat\",\"topic\":\"condition\"}]\n</named>", asked[2].Given, StringComparison.Ordinal);
        Assert.DoesNotContain("<named>", asked[3].Given, StringComparison.Ordinal);
        Assert.Equal((held, false, false), (asked[3].Given.Contains("\"id\":\"M5\"", StringComparison.Ordinal), asked[3].Given.Contains("The boat leaks", StringComparison.Ordinal), asked[3].Given.Contains("the lake", StringComparison.Ordinal)));
        // What was looked at and left out counts as compared, or it would be paid for again.
        Assert.Contains("\"s4\"", Assert.Single(sent, row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.GoldComparisonKind)["NearIds"]!.ToJsonString(), StringComparison.Ordinal);
    }

    // A reply that goes past its job is read for its job alone: names given by one that only judges name nothing, and a memory written with a reason beside it is written.
    [Fact]
    public async Task WhatAPromptWasNotAskedForIsLeft()
    {
        const string Early = """{"memories":[{"id":"M1","subject":"the boat","topic":"looks"},{"id":"M2"}]}""", Named = """{"memories":[{"id":"M1","subject":"the boat","topic":"sale"},{"id":"M2","subject":"the boat","topic":"sale"}]}""";
        var (answer, _) = await MakeGold(name => name switch { "Keep Facts" or "Drop Trivia" => Early, "Name Topic" => Named,
            "Marry Duplicates" => """{"gold":{"sources":["M1","M2"],"memory":"Alex Lee sold the boat.","dropped":"the day, which two of them give otherwise"}}""", _ => """{"gold":{}}""" }, versions: AllSix);

        var gold = answer["memories"]![0]!["gold"]!;
        Assert.Equal(("Alex Lee sold the boat.", "the boat", "sale"), (gold["memory"]!.GetValue<string>(), gold["subject"]!.GetValue<string>(), gold["topic"]!.GetValue<string>()));
    }

    // An old Gold, kept before Gold had a topic, is named as Silver is, joined, and ended by the one that takes it in.
    [Fact]
    public async Task AnOldGoldOfTheSamePairIsJoined()
    {
        const string Named = """{"memories":[{"id":"M1","subject":"the boat","topic":"sale"},{"id":"M2","subject":"the boat","topic":"sale"},{"id":"M3","subject":"the boat","topic":"sale"}]}""";
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        await MakeGold(name => name switch { "Keep Facts" or "Drop Trivia" => AllStay, "Name Topic" => Named, "Marry Duplicates" => Marries, _ => """{"gold":{}}""" }, GoldRows(married: false), """{"keep":true}""", AllSix, sent);

        Assert.Equal([$"{GoldMaking.PairId("u1", "", "the boat", "sale")[..2]} current [\"s1\",\"s2\",\"s9\"]", "g1 ended [\"s9\"]"], sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.GoldChunkKind)
            .Select(row => $"{row["GoldId"]!.GetValue<string>()[..2]} {(row["IsCurrent"]!.GetValue<bool>() ? "current" : "ended")} {row["SilverIds"]!.ToJsonString()}"));
    }

    // Each prompt can end it, and no prompt after is paid for; what it said of each memory is shown.
    [Theory]
    [InlineData("Keep Facts", """{"memories":[{"id":"M1","out":"opinion"}]}""", 1, "Left out: opinion", "M1 opinion", "the new memory is no fact")]
    [InlineData("Drop Trivia", """{"memories":[{"id":"M1","subject":"the boat","topic":"looks","out":"can be looked up"},{"id":"M2","subject":"the boat","topic":"looks"}]}""", 2, "Left out: can be looked up", "M1 can be looked up", "anybody could look it up")]
    [InlineData("Name Topic", """{"memories":[{"id":"M2","subject":"the boat","topic":"sale"}]}""", 3, "Left out: it was given no subject and topic", "M1 it was given no subject and topic, M2 the boat/sale", "the new memory was not named")]
    [InlineData("Name Topic", """{"memories":[{"id":"M1"},{"id":"M2"}]}""", 3, "Left out: it was given no subject and topic", "M1 it was given no subject and topic", "nobody was named")]
    [InlineData("Marry Duplicates", """{"gold":{}}""", 4, "Nothing close to it is the same matter.", "", "nothing was written")]
    [InlineData("Check Sources", """{"gold":{"dropped":"two boats"}}""", 6, "Taken out: two boats", "", "the check takes it out")]
    public async Task EachGoldPromptCanEndIt(string prompt, string reply, int calls, string message, string judged, string equivalenceClass)
    {
        const string Named = """{"memories":[{"id":"M1","subject":"the boat","topic":"sale"},{"id":"M2","subject":"the boat","topic":"sale"}]}""";
        var (answer, asked) = await MakeGold(name => name == prompt ? reply : name switch { "Keep Facts" or "Drop Trivia" => AllStay, "Name Topic" => Named, "Marry Duplicates" => Marries, _ => """{"gold":{}}""" }, GoldRows(married: false), versions: AllSix);

        var one = answer["memories"]!.AsArray().Single()!;
        string said = string.Join(", ", one["steps"]!.AsArray().Last()!["memories"]!.AsArray().Select(memory => string.Join(" ", new[] { memory!["label"]!.ToString(), memory["out"]!.ToString(), memory["subject"]!.ToString().Length == 0 ? "" : $"{memory["subject"]}/{memory["topic"]}" }.Where(part => part.Length > 0))));
        Assert.True((calls, message, judged) == (asked.Count, one["message"]!.GetValue<string>(), said), $"{equivalenceClass}: {asked.Count}, {one["message"]}, {said}");
        Assert.Null(one["gold"]);
    }

    // A fact said once is Gold by itself once it is named, whatever left it alone: it keeps its one source and its subject and topic, only the prompt that words it is asked,
    // and one that is no fact, or not theirs, is no Gold however alone it stands.
    [Theory]
    [InlineData(false, "", "", "Keep Facts, Drop Trivia, Name Topic, Improve Language", "the boat/sale Alex Lee sold her boat. [s1]", "Made of it alone", "nothing close to it")]
    [InlineData(true, "Keep Facts", """{"memories":[{"id":"M2","out":"advice"},{"id":"M3","out":"advice"},{"id":"M4","out":"figurative"}]}""", "Keep Facts, Drop Trivia, Name Topic, Improve Language", "the boat/sale Alex Lee sold her boat. [s1]", "Made of it alone", "what is close is no fact")]
    [InlineData(true, "Name Topic", """{"memories":[{"id":"M1","subject":"the boat","topic":"sale"},{"id":"M2","subject":"the boat"},{"id":"M3","subject":"the boat","topic":"leak"}]}""", "Keep Facts, Drop Trivia, Name Topic, Improve Language", "the boat/sale Alex Lee sold her boat. [s1]", "Made of it alone", "what is close is of something else")]
    [InlineData(true, "Marry Duplicates", """{"gold":{"sources":["M1"],"memory":"Alex Lee sold the boat."}}""", "Keep Facts, Drop Trivia, Name Topic, Marry Duplicates, Improve Language, Check Sources", "the boat/sale Alex Lee sold her boat. [s1]", "Made of it alone", "the prompt that joins left the others out")]
    [InlineData(false, "Improve Language", """{"gold":{}}""", "Keep Facts, Drop Trivia, Name Topic, Improve Language", "the boat/sale Alex Lee sold the boat. [s1]", "Made of it alone", "it reads well as it was said")]
    [InlineData(false, "Drop Trivia", """{"memories":[{"id":"M1","out":"nothing of theirs"}]}""", "Keep Facts, Drop Trivia", "", "Left out: nothing of theirs", "a true thing that is not theirs")]
    [InlineData(false, "Name Topic", """{"memories":[{"id":"M1","out":"several things"}]}""", "Keep Facts, Drop Trivia, Name Topic", "", "Left out: several things", "it could not be named")]
    public async Task AFactSaidOnceIsGoldAlone(bool near, string prompt, string reply, string prompts, string expected, string message, string equivalenceClass)
    {
        const string Named = """{"memories":[{"id":"M1","subject":"the boat","topic":"sale"},{"id":"M2","subject":"the boat","topic":"sale"}]}""";
        var (answer, asked) = await MakeGold(name => name == prompt ? reply : name switch { "Keep Facts" or "Drop Trivia" => AllStay, "Name Topic" => Named, "Improve Language" => """{"gold":{"memory":"Alex Lee sold her boat."}}""", _ => """{"gold":{}}""" },
            GoldRows(near: near, married: false), versions: AllSix);

        var one = answer["memories"]!.AsArray().Single()!;
        string made = one["gold"] is { } gold ? $"{gold["subject"]}/{gold["topic"]} {gold["memory"]} [{string.Join(",", gold["silverIds"]!.AsArray())}]" : string.Empty;
        Assert.True((prompts, expected, message) == (string.Join(", ", asked.Select(each => each.Prompt.Name)), made, one["message"]!.GetValue<string>()), $"{equivalenceClass}: {string.Join(", ", asked.Select(each => each.Prompt.Name))}; {made}; {one["message"]}");
        // What is close and was left out says what it is of, or that nobody named it.
        if (near && prompt == "Name Topic")
            Assert.Equal(["", "it was given no subject and topic", "it is of the boat, leak", "it was given no subject and topic"], one["steps"]![2]!["memories"]!.AsArray().Select(memory => memory!["out"]!.GetValue<string>()));
    }

    // A prompt is handed what it works on and no more: one that judges never sees a Gold to write, and one that words the Gold sees no memory to take from. A real model did both when it was shown both.
    [Fact]
    public async Task AGoldPromptIsHandedOnlyWhatItWorksOn()
    {
        const string Named = """{"memories":[{"id":"M1","subject":"the boat","topic":"sale"},{"id":"M2","subject":"the boat","topic":"sale"}]}""";
        var (_, asked) = await MakeGold(name => name switch { "Keep Facts" or "Drop Trivia" => AllStay, "Name Topic" => Named, "Marry Duplicates" => Marries, _ => """{"gold":{}}""" }, GoldRows(married: false), versions: AllSix);

        Assert.Equal(["Keep Facts: memories", "Drop Trivia: memories", "Name Topic: memories", "Marry Duplicates: memories gold", "Improve Language: gold", "Check Sources: memories gold"],
            asked.Select(each => $"{each.Prompt.Name}:{(each.Given.Contains("<memories>", StringComparison.Ordinal) ? " memories" : string.Empty)}{(each.Given.Contains("<gold>", StringComparison.Ordinal) ? " gold" : string.Empty)}"));
        // What it is told of how to reply goes with what it is handed, though its row was changed since.
        Assert.All(asked, each => Assert.Equal(each.Given.Contains("<gold>", StringComparison.Ordinal), each.Prompt.Sent.Contains("{\"gold\":{}}", StringComparison.Ordinal)));

        var (answer, twice) = await MakeGold(_ => Marries, GoldRows(married: false), versions: AllSix);
        Assert.Equal((2, "Gold failed: Keep Facts gave an answer that could not be read"), (twice.Count, answer["memories"]![0]!["message"]!.GetValue<string>()));
    }

    // The four new ones wait, off, for the person's press, yet can be tried before it, by the words they have or by others; and what unsaved words make is never kept.
    [Fact]
    public async Task GoldPromptsThatAreOffCanBeTriedAndNotKept()
    {
        Assert.Equal(["Marry Duplicates", "Improve Language"], PromptTable.InUse(PromptTable.GoldChunk, []).Select(prompt => prompt.Name));
        Assert.Equal(["Keep Facts", "Drop Trivia", "Name Topic", "Marry Duplicates", "Improve Language", "Check Sources"], PromptTable.Standing([]).Where(kept => kept.Tier == PromptTable.GoldChunk).Select(kept => kept.Prompt.Name));

        var (_, asked) = await MakeGold(name => name == "Name Topic" ? """{"memories":[{"id":"M1","subject":"the boat","topic":"sale"},{"id":"M2","subject":"the boat","topic":"sale"}]}""" : """{"gold":{}}""", body: """{"unsaved":"{\"Name Topic\":\"\",\"Marry Duplicates\":\"Join them.\"}"}""");
        Assert.Equal([GoldMaking.NameTopic.Words.Split('\n')[0], "Join them."], asked.Select(each => each.Prompt.Words.Split('\n')[0]));

        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var (kept, none) = await MakeGold(_ => Marries, body: """{"keep":true,"unsaved":"{\"Marry Duplicates\":\"Join them.\"}"}""", sent: sent);
        Assert.True(none.Count == 0 && sent.Count == 0 && kept["message"]!.GetValue<string>().StartsWith("Words that are not saved", StringComparison.Ordinal), kept.ToJsonString());
    }

    // What the person said and what eve said of one thing are two Golds, never versions of one.
    [Fact]
    public void EachSpeakerHasAGoldOfItsOwn() => Assert.NotEqual(GoldMaking.PairId("u1", "u1", "Rex", "looks"), GoldMaking.PairId("u1", "eve", "Rex", "looks"));

    // Every query names the person at each table it reads, and none binds a word the language keeps for itself.
    [Fact]
    public void GoldLooksBackOverOnePersonsMemoriesAlone()
        => Assert.All(new[] { GoldMaking.NewQuery("u1", []), GoldMaking.NewQuery("u1", ["s1"]), GoldMaking.PairQuery("u1", "g1"), GoldMaking.PairsQuery("u1"), GoldMaking.NearWordsQuery("u1", [0.1, 0.2]), GoldMaking.NearQuery("u1", "s1", again: true), GoldMaking.NearQuery("u1", "s1", again: false), GoldMaking.DueQuery("u1", DateTimeOffset.UnixEpoch, GoldMaking.Failed.None), maas.Deploy.TestInstanceUse.PretendGoldQuery, maas.Deploy.TestInstanceUse.PretendDueQuery }, query =>
        {
            Assert.Equal(query.Contains("let Compared", StringComparison.Ordinal) || query.Contains("let Looked", StringComparison.Ordinal) ? 4 : query.Contains("SilverChunks", StringComparison.Ordinal) ? 3 : 1, query.Split("UserId == \"u1\"").Length - 1);
            Assert.Empty(KustoReservedWords.ReservedNamesBound(query));
        });

    // Made-up rows stand in for the tables in both; without them a query reads the copy's own and finds nothing.
    [Fact]
    public void APretendQueryBringsItsOwnRows()
        => Assert.All(new[] { maas.Deploy.TestInstanceUse.PretendGoldQuery, maas.Deploy.TestInstanceUse.PretendDueQuery }, query => Assert.StartsWith("let SilverChunks = datatable", query, StringComparison.Ordinal));

    // A memory whose writer named no turn, or no Bronze of its turns, still leads back to where it came from.
    [Theory]
    [InlineData("""{"memories":[{"id":"M1","memory":"Alex Lee plans to sell the boat.","kind":"plan","turns":[],"chunks":["C2"],"proof":[]}]}""", "[\"t2|UserSummary|0\"]", "no turn named")]
    [InlineData("""{"memories":[{"id":"M1","memory":"Alex Lee plans to sell the boat.","kind":"plan","turns":["T2"],"proof":[]}]}""", "[\"t2|UserSummary|0\",\"t2|UserSummary|1\"]", "no Bronze named")]
    [InlineData("""{"memories":[{"id":"M1","memory":"Alex Lee plans to sell the boat.","kind":"plan","turns":["T2"],"chunks":["C1"],"proof":[]}]}""", "[\"t2|UserSummary|0\",\"t2|UserSummary|1\"]", "another turn's Bronze named")]
    public async Task AMemoryAlwaysLeadsBackToItsTurns(string boat, string keys, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        await MakeSilver(SilverMaker(new Dictionary<string, string> { ["Select Memories"] = """{"memories":[{"about":"the boat","turns":["T2"]}]}""", ["Write Memory"] = boat }, sent));

        Assert.True($"Alex Lee plans to sell the boat.|{keys}|[\"t2\"]" == Assert.Single(MemoriesIn(sent)), $"{equivalenceClass}: {string.Join(" ", MemoriesIn(sent))}");
    }

    private const string Refuses = """{"memories":[{"id":"M2","refused":"nobody said when"}]}""";

    // What was sent but the steps that tell of it.
    private static List<System.Text.Json.Nodes.JsonObject> WhatWasMade(IEnumerable<System.Text.Json.Nodes.JsonObject> sent) => sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() != SendEvent.PromptStepKind).ToList();

    private static List<string> StepsIn(IEnumerable<System.Text.Json.Nodes.JsonObject> sent) => sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.PromptStepKind)
        .Select(row => $"{row["Step"]} {row["Prompt"]} {row["Outcome"]} {row["MemoryId"]} {row["TranscriptIds"]!.ToJsonString()} {row["Before"]}>{row["After"]} {row["Why"]}".Trim()).ToList();

    // What each prompt did goes in the one send with what they made, in the order they ran, and a memory sent back past a check is a step more, not one written over.
    [Fact]
    public async Task EachPromptsEffectIsKeptWithWhatItMade()
    {
        const string plans = "Alex Lee plans to sell the boat.", said = "Alex Lee said the boat leaks.";
        string write = Boat.Replace("M2", "M1", StringComparison.Ordinal);
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        await MakeSilver(SilverMaker(new Dictionary<string, string>
        {
            ["Select Memories"] = """{"memories":[{"about":"the boat","turns":["T2"]},{"about":"Rex slept","turns":["T2"],"dropped":"momentary"},{"about":"the lake","turns":["T9"]}]}""",
            ["Write Memory"] = write, ["Check Details the boat1"] = """{"memories":[{"id":"M1","refused":"nobody said when"}]}""", ["Rewrite Memory"] = write.Replace("plans to sell the boat", "said the boat leaks", StringComparison.Ordinal),
        }, sent, versions: [PromptRow("Breaks", 45)]));

        Assert.Equal(["1 Find Added M1 [\"t2\"] >", "2 Find Dropped M2 [\"t2\"] > momentary", "3 Find Unread M3 [\"t1\",\"t2\"] > it named no turn, or no matter", $"4 Write Written M1 [\"t2\"] >{plans}",
            $"5 Who, What, When Refused M1 [\"t2\"] {plans}>{plans} nobody said when", $"6 Is It Really So Passed M1 [\"t2\"] {plans}>{plans}", $"7 Breaks Passed M1 [\"t2\"] {plans}>{plans}", $"8 Rewrite Rewritten M1 [\"t2\"] {plans}>{said}",
            $"9 Who, What, When Passed M1 [\"t2\"] {said}>{said}", $"10 Is It Really So Passed M1 [\"t2\"] {said}>{said}", $"11 Breaks Passed M1 [\"t2\"] {said}>{said}"], StepsIn(sent));
        // Read back, a row is the step that was sent, so nothing of it is lost on the way to the page.
        var row = sent.First(each => each["Outcome"]?.GetValue<string>() == PromptSteps.Written);
        var columns = Assert.Single(DataExplorerTables.Tables(), table => table.Name == EveTables.PromptSteps).Columns.Select(column => column.Split(':')[0].Trim());
        Assert.Equal(columns.Append(SendEvent.RecordKindField), row.Select(field => field.Key));
        var read = PromptSteps.Read(KustoTable.Read(Rows(row.ToJsonString())).Single());
        Assert.Equal(("Silver Chunk", 20, plans, "plan", "t2|UserSummary|0"), (read.Tier, read.Place, read.After, read.Kind, Assert.Single(read.BronzeKeys)));
        // The steps of one answer carry one call, so its time is counted once; one read before calls were timed carries none.
        var calls = sent.Where(each => each[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.PromptStepKind).Select(each => PromptSteps.Read(KustoTable.Read(Rows(each.ToJsonString())).Single()).Asked).ToList();
        Assert.All(calls, Assert.NotNull);
        Assert.Single(calls.Take(3).Distinct());
        Assert.NotEqual(calls[2], calls[3]);
        row.Remove("AskedAt");
        row.Remove("Milliseconds");
        Assert.Null(PromptSteps.Read(KustoTable.Read(Rows(row.ToJsonString())).Single()).Asked);
        Assert.Empty(KustoReservedWords.ReservedNamesBound(PromptSteps.Query("u1", "t2")));
    }

    // Silver turns down only the Bronze it points at, so a memory taken out keeps the lines its reply names, or those it was found with.
    [Theory]
    [InlineData(""","chunks":["C2"],"dropped":"joke" """, "", "t2|UserSummary|0")] // left out as it was found
    [InlineData(""","dropped":"joke" """, "", "")] // left out, and no line named
    [InlineData(""","chunks":["C9"],"dropped":"joke" """, "", "")] // left out, naming a line that is not there
    [InlineData(""","chunks":["C2"] """, "", "t2|UserSummary|0")] // taken out later, on the line it was found with
    [InlineData(""","chunks":["C2"] """, ""","chunks":[] """, "")] // taken out later, since another memory tells of it
    public async Task AMemoryTakenOutKeepsTheBronzeItWasAbout(string found, string later, string bronze)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        await MakeSilver(SilverMaker(new Dictionary<string, string>
        {
            ["Select Memories"] = $$"""{"memories":[{"about":"the boat","turns":["T2"]{{found}}}]}""",
            ["Write Memory"] = $$"""{"memories":[{"id":"M1","dropped":"joke"{{later}}}]}""",
        }, sent));

        var step = Assert.Single(sent.Where(row => row["Outcome"]?.GetValue<string>() == PromptSteps.Dropped).Select(row => PromptSteps.Read(KustoTable.Read(Rows(row.ToJsonString())).Single())));
        Assert.Equal(("joke", bronze), (step.Why, string.Join(",", step.BronzeKeys)));
    }

    // The Bronze lines one making turns down, each with how and why: those behind a memory dropped or refused to the end, never one a kept memory stands on, and one turned down before that now stands is let back.
    [Theory]
    [InlineData(""","turns":["T2"],"chunks":["C3"],"dropped":"joke" """, "", "", "t2|UserSummary|1 silver dropped it: joke", "dropped, naming its line")]
    [InlineData(""","turns":["T2"],"dropped":"joke" """, "", "", "", "dropped, naming none")]
    [InlineData(""","turns":["T2"],"chunks":["C2"],"dropped":"joke" """, "", "", "", "dropped, on a line a kept memory stands on")]
    [InlineData(""","turns":["T2"],"chunks":["C3"],"dropped":"joke" """, "the boat", "", "t2|UserSummary|0 silver refused it to the end: nobody said when; t2|UserSummary|1 silver dropped it: joke", "one of each")]
    [InlineData(""","turns":["T2"],"dropped":"joke" """, "", "t2|UserSummary|1", "t2|UserSummary|1 silver let it stand, read again", "turned down before, and not now")]
    [InlineData(""","turns":["T2"],"chunks":["C3"],"dropped":"joke" """, "", "t2|UserSummary|1", "t2|UserSummary|1 silver dropped it: joke", "turned down before, and again")]
    public async Task WhatSilverTurnsDownIsKeptWithWhy(string left, string refused, string before, string expected, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var replies = new Dictionary<string, string> { ["Select Memories"] = $$"""{"memories":[{"about":"the lake","turns":["T1"]},{"about":"the boat","turns":["T2"]},{"about":"Rex slept"{{left}}}]}""" };
        if (refused.Length > 0)
            (replies["Check Details " + refused], replies["Rewrite Memory"]) = (Refuses, Boat);

        await MakeSilver(SilverMaker(replies, sent, turnedDownBefore: before));

        var rows = sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.SilverQuarantineKind).ToList();
        Assert.Equal((expected, equivalenceClass), (string.Join("; ", rows.Select(row => $"{row["BronzeKeys"]![0]} {row["Reason"]}").Order(StringComparer.Ordinal)), equivalenceClass));
        // Each goes by its own line's words and its own turn, so a line written again is read afresh and an erased turn takes its row along.
        Assert.All(rows, row => Assert.Equal((row["BronzeKeys"]![0]!.ToString() == "t2|UserSummary|0" ? "Alex will sell the boat" : "Rex slept", "[\"t2\"]"), (row["Chunk"]!.ToString(), row["TranscriptIds"]!.ToJsonString())));
    }

    // A reply that can't be read is a step that says so, and leaves the memory's words as they were.
    [Fact]
    public async Task AReplyThatCouldNotBeReadIsAStep()
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        await MakeSilver(SilverMaker(new Dictionary<string, string> { ["Check Details the boat"] = "no JSON" }, sent));

        Assert.EndsWith("Who, What, When Unread M2 [\"t2\"] Alex Lee plans to sell the boat.>Alex Lee plans to sell the boat. its reply could not be read, so it changed nothing", Assert.Single(StepsIn(sent), step => step.Contains(PromptSteps.Unread, StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    // A making by hand can read several turns, and each turn's steps hold its own words alone, or erasing one would leave its words under another.
    [Fact]
    public async Task EachTurnsWordsAreKeptInItsOwnSteps()
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        await NodeMaker(NodeRows(), (instruction, _) => SilverOfRexAndTwoDogs(instruction), sent).MakeSilverNodesAsync(NodesAsked(NodeMaking.TurnsField, ["t1", "t2"], write: true), CancellationToken.None);

        var steps = sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.PromptStepKind).Select(row => PromptSteps.Read(KustoTable.Read(Rows(row.ToJsonString())).Single())).ToList();
        Assert.All(steps, step => Assert.NotNull(step.Asked));
        Assert.Equal(["Judge Words 10 Dropped t1: dog Thing, fall No Thing action, rex Thing", "Judge Words 10 Passed t2: dog Thing, rex Thing", "Group Words 20 Passed t1: rex Passed animal, dog Passed animal", "Group Words 20 Passed t2: rex Passed animal, dog Passed animal"],
            steps.Select(step => $"{step.Prompt} {step.Place} {step.Outcome} {string.Join("+", step.TranscriptIds)}: {string.Join(", ", step.Words.Select(word => $"{word.Text} {word.Outcome} {word.Why}{word.Type}".Trim()))}"));
    }

    // Steps are worth less than what they tell of: where only they make the send too large, the rest is kept and the line says the steps were not.
    [Theory]
    [InlineData(3, true, "", 3, "room for all of it")]
    [InlineData(1, true, "; 2 steps too large to be kept with it", 1, "room for what was made alone")]
    [InlineData(0, false, "", 0, "no room for what was made")]
    public async Task StepsNeverCostAMemory(int room, bool sent, string unkept, int records, string equivalenceClass)
    {
        var kept = new List<byte[]>();
        var step = new PromptSteps.Step("Silver Chunk", "Select Memories", 10, 1, PromptSteps.Added, ["t1"]);

        var answer = await maas.Functions.SilverTools.SendWithStepsAsync((rows, _) => { if (rows.Count <= room) kept.AddRange(rows); return Task.FromResult(rows.Count <= room); }, [[1]], PromptSteps.Rows("u1", [step, step], DateTime.UnixEpoch), CancellationToken.None);

        Assert.Equal((sent, unkept, records, equivalenceClass), (answer.Sent, answer.Unkept, kept.Count, equivalenceClass));
    }

    // What a check refuses is written again with the reason, and its new words go once more past the checks that read the old ones; what is refused twice is dropped, and what passed is not paid for twice.
    [Theory]
    [InlineData("Check Details the boat1", "", true)]                              // refused by the first check, and right the second time
    [InlineData("Check Claims the boat1", "", true)]                              // by the other check
    [InlineData("Check Details the boat1", "Check Details the boat2", false)]    // refused twice
    public async Task ARefusedMemoryIsWrittenAgainAndCheckedAgain(string check, string second, bool kept)
    {
        var asked = new List<(string Step, string Prompt)>();
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var replies = new Dictionary<string, string> { [check] = Refuses, ["Rewrite Memory"] = Boat.Replace("plans to sell the boat", "said the boat leaks", StringComparison.Ordinal) };
        if (second.Length > 0)
            replies[second] = Refuses;

        await MakeSilver(SilverMaker(replies, sent, asked));

        Assert.Equal(kept, MemoriesIn(sent).Any(memory => memory.StartsWith("Alex Lee said the boat leaks.", StringComparison.Ordinal)));
        Assert.DoesNotContain(MemoriesIn(sent), memory => memory.Contains("plans to sell", StringComparison.Ordinal));
        Assert.Equal(kept ? 2 : 1, MemoriesIn(sent).Count);
        Assert.Contains("\"refused\":[\"nobody said when\"]", asked.Single(each => each.Step == "Rewrite Memory").Prompt, StringComparison.Ordinal);
        // One write again and both checks of it, on top of the seven calls nothing refused would take.
        Assert.Equal(10, asked.Count);
        Assert.DoesNotContain("\"about\":\"the lake\"", asked.Last(each => each.Step == "Check Details").Prompt, StringComparison.Ordinal);
    }

    // A memory no check has passed is never kept, however the replies about it go astray.
    [Theory]
    [InlineData("no JSON", """{"memories":[{"id":"M2","refused":"nobody said when"}]}""", "one first written by the rewrite, whose words no check had read")]
    [InlineData("", """{"memories":[{"refused":"nobody said when"}]}""", "a refusal that names no memory")]
    [InlineData("", """{"memories":[{"id":"M1","refused":"nobody said when"}]}""", "a refusal that names another")]
    public async Task ARefusalAlwaysReachesItsMemory(string write, string refusal, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var replies = new Dictionary<string, string> { ["Check Details the boat"] = refusal, ["Rewrite Memory"] = Boat.Replace("plans to sell the boat", "said the boat leaks", StringComparison.Ordinal) };
        if (write.Length > 0)
            replies["Write Memory the boat"] = write;

        await MakeSilver(SilverMaker(replies, sent));

        Assert.True(MemoriesIn(sent).Count == 1 && MemoriesIn(sent)[0].Contains("the lake", StringComparison.Ordinal), $"{equivalenceClass}: {string.Join(" ", MemoriesIn(sent))}");
    }

    // A matter turned down before it has words goes to no later prompt: handed it, a writer with nothing to write gave the turn's other matters again, and they were kept twice.
    [Theory]
    [InlineData("\"refused\":\"momentary\"", "Dropped", 1, "turned down with no words")]
    [InlineData("\"dropped\":\"momentary\"", "Dropped", 1, "dropped")]
    [InlineData("\"memory\":\"Rex slept.\",\"refused\":\"momentary\"", "Refused", 2, "turned down with words, which can be written again")]
    public async Task AMatterTurnedDownBeforeItHasWordsGoesNoFurther(string turnedDown, string outcome, int written, string equivalenceClass)
    {
        var asked = new List<(string Step, string Prompt)>();
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var replies = new Dictionary<string, string>
        {
            ["Select Memories"] = $$"""{"memories":[{"about":"the boat","turns":["T2"]},{"about":"Rex slept","turns":["T2"],{{turnedDown}}}]}""",
            ["Write Memory the boat"] = Boat.Replace("M2", "M1", StringComparison.Ordinal),
            ["Write Memory"] = """{"memories":[{"about":"selling the boat","memory":"Alex Lee said the boat will be sold."}]}""",
        };

        await MakeSilver(SilverMaker(replies, sent, asked));

        Assert.Equal((written, equivalenceClass), (asked.Count(each => each.Step == "Write Memory"), equivalenceClass));
        Assert.Contains($"2 Find {outcome} M2 [\"t2\"] >{(written == 2 ? "Rex slept." : "")} momentary", StepsIn(sent));
        Assert.Equal(written, MemoriesIn(sent).Count);
    }

    private static PromptTable.Version PromptRow(string name, int position, string reads = "", bool off = false) => new(name.ToLowerInvariant().Replace(' ', '-'), 1, DateTimeOffset.UnixEpoch, "u1", "", $"{name}.")
        { Name = name, Tier = PromptTable.SilverChunk.Name, Position = position, Reads = reads, Off = off };

    // The rows say which prompts run and in what order, with no code naming one: a new one takes its place, one turned off is not asked, and one that can't be read changes nothing and is said.
    [Theory]
    [InlineData("Say Again", 25, """{"memories":[{"id":"M1","memory":"Said again."}]}""", "Select Memories, Write Memory, Say Again, Check Details, Check Claims", "Said again.", "")]
    [InlineData("Say Again", 60, """{"memories":[{"id":"M1","memory":"Said again."}]}""", "Select Memories, Write Memory, Check Details, Check Claims, Say Again, Check Details, Check Claims", "Said again.", "")]
    [InlineData("Split It", 25, """{"memories":[{"about":"the oars","memory":"A second one."}]}""", "Select Memories, Write Memory, Split It, Check Details, Check Details, Check Claims, Check Claims", "A second one.", "")]
    [InlineData("Breaks", 25, "no JSON", "Select Memories, Write Memory, Breaks, Breaks, Check Details, Check Claims", "Alex Lee plans to sell the boat.", "Breaks's reply about \"the boat\" could not be read, so it changed nothing")]
    public async Task ThePromptsInTheTableAreTheOnesThatRun(string name, int position, string reply, string ran, string memory, string says)
    {
        var asked = new List<(string Step, string Prompt)>();
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var replies = new Dictionary<string, string> { ["Select Memories"] = """{"memories":[{"about":"the boat","turns":["T2"]}]}""", ["Write Memory"] = Boat.Replace("M2", "M1", StringComparison.Ordinal), [name] = reply };

        var made = await MakeSilver(SilverMaker(replies, sent, asked, versions: [PromptRow(name, position), PromptRow("Rewrite Memory", 50, off: true)]));

        Assert.Equal(ran, string.Join(", ", asked.Select(each => each.Step)));
        Assert.Contains(MemoriesIn(sent), kept => kept.StartsWith(memory, StringComparison.Ordinal));
        Assert.EndsWith(says, made.Message, StringComparison.Ordinal);
    }

    private static string LandedRecord(string id = "t2", string conversation = "c1") => System.Text.Encoding.UTF8.GetString(SendEvent.Encode(new SilverMaking.Landed("u1", id, conversation, new DateTimeOffset(2026, 12, 2, 18, 0, 0, TimeSpan.Zero),
        "I'm going to sell the boat, it leaks.", "Noted.", [new SilverMaking.Bronze("C1", id, $"{id}|UserSummary|0", "Alex will sell the boat")]), SendEvent.BronzeLandedKind));

    private static readonly Dictionary<string, string> BoatAlone = new() { ["Select Memories"] = """{"memories":[{"about":"the boat","turns":["T1"]}]}""", ["Write Memory"] = Boat.Replace("M2", "M1", StringComparison.Ordinal).Replace("T2", "T1", StringComparison.Ordinal).Replace("C2", "C1", StringComparison.Ordinal) };

    // A turn handed on is made into Silver by itself, with its own mark in the same send, and the other records on the hub are left alone.
    [Fact]
    public async Task ATurnsSilverIsMadeAsItsBronzeLands()
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var (lines, errors, queries) = (new List<string>(), new List<string>(), new List<string>());

        await SilverMaker(BoatAlone, sent, queries: queries).FollowAsync(["{\"RecordKind\":\"log\",\"Message\":\"bronzelanded\"}", "not json bronzelanded", LandedRecord()], lines.Add, errors.Add, CancellationToken.None);

        Assert.Equal(["Alex Lee plans to sell the boat.|[\"t2|UserSummary|0\"]|[\"t2\"]"], MemoriesIn(sent));
        Assert.Contains(sent, row => row["SilverId"]?.GetValue<string>() == SilverMaking.MarkIdOf("t2") && row["TranscriptIds"]!.ToJsonString() == "[\"t2\"]");
        Assert.Contains("1 Silver written", Assert.Single(lines), StringComparison.Ordinal);
        Assert.Empty(errors);
        // Nothing older is looked for: only the turns just before it are read.
        Assert.All(queries, csl => Assert.Empty(KustoReservedWords.ReservedNamesBound(csl)));
        Assert.DoesNotContain(queries, csl => csl.StartsWith("SilverChunks", StringComparison.Ordinal) && !csl.Contains(SilverMaking.MarkIdOf("t2"), StringComparison.Ordinal));
    }

    // A model that is busy is asked again, and a turn given up on is said as an error with what makes it by hand; one with every prompt off is said too, since it is not made later.
    [Theory]
    [InlineData("refused", 2, false, "tried three times, two waits between")]
    [InlineData("", 0, true, "every prompt off")]
    public async Task ATurnThatMakesNoSilverSaysSo(string find, int waits, bool off, string equivalenceClass)
    {
        var (lines, errors, waited) = (new List<string>(), new List<string>(), new List<TimeSpan>());
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var versions = off ? SilverMaking.Prompts.Select(prompt => PromptRow(prompt.Name, 1, off: true) with { PromptId = PromptTable.IdOf(prompt) }).ToList() : null;

        await SilverMaker(new Dictionary<string, string> { ["Select Memories"] = find }, sent, versions: versions).FollowAsync([LandedRecord()], lines.Add, errors.Add, CancellationToken.None, (time, _) => { waited.Add(time); return Task.CompletedTask; });

        Assert.True(waits == waited.Count && sent.Count == 0, $"{equivalenceClass}: {waited.Count} waits, {sent.Count} sent");
        Assert.Equal(off ? PromptTable.NoneInUse(PromptTable.SilverChunk) : "make_silver_chunks makes it by hand", (off ? lines : errors).Single()[^(off ? PromptTable.NoneInUse(PromptTable.SilverChunk).Length : "make_silver_chunks makes it by hand".Length)..]);
    }

    private static readonly Func<TimeSpan, CancellationToken, Task> NoWait = (_, _) => Task.CompletedTask;

    // A turn's nodes are made beside its memories and said on the same line; when one fails the other is still kept, and the line names what makes the failed one by hand.
    [Theory]
    [InlineData("the boat", false, "1 Silver written", "", "both made")]
    [InlineData("the boat", true, "1 Silver written", "make_silver_nodes makes it by hand", "the nodes failed")]
    [InlineData("refused", false, "nodes: 3 made", "make_silver_chunks makes it by hand", "the memories failed")]
    [InlineData("refused", true, "Silver failed", "make_silver_chunks and make_silver_nodes make them by hand", "both failed")]
    public async Task ATurnsNodesAndMemoriesFailApart(string find, bool nodesFail, string kept, string byHand, string equivalenceClass)
    {
        var (lines, errors) = (new List<string>(), new List<string>());
        var replies = find == "refused" ? new Dictionary<string, string> { ["Select Memories"] = find } : BoatAlone;

        await SilverMaker(replies, [], nodes: (_, _, _) => Task.FromResult(new maas.Functions.SilverTools.NodesMade(nodesFail ? "failed: busy" : "3 made", nodesFail))).FollowAsync([LandedRecord()], lines.Add, errors.Add, CancellationToken.None, NoWait);

        string line = Assert.Single(lines.Concat(errors));
        Assert.True(line.Contains(kept, StringComparison.Ordinal) && line.EndsWith(byHand, StringComparison.Ordinal) && (errors.Count == 1) == (byHand.Length > 0), $"{equivalenceClass}: {line}");
    }

    // The hub hands a batch over again before the first making has landed, so what storage says decides: made once, waited for while another has it, and made after all when that one stopped halfway or died.
    [Theory]
    [InlineData("finished", 0, 0, "just made")]
    [InlineData("given back", 1, 1, "stopped halfway, so it is given back")]
    [InlineData("died", 60, 1, "said nothing for ten minutes")]
    [InlineData("", 0, 1, "nobody has had it")]
    public async Task ATurnHandedOverTwiceIsMadeOnce(string other, int looks, int made, string equivalenceClass)
    {
        var time = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
        var claims = new maas.Functions.TurnClaims(new ManagerJobTests.Shelf(), () => time);
        if (other.Length > 0)
            await claims.TakeAsync("t2", null, CancellationToken.None);
        if (other == "finished")
            await claims.EndAsync("t2", true, CancellationToken.None);
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var lines = new List<string>();
        int waited = 0;

        // The waits here are the claim's own, since no model fails.
        await SilverMaker(BoatAlone, sent, claims: claims).FollowAsync([LandedRecord()], lines.Add, _ => { }, CancellationToken.None, async (pause, token) =>
        {
            waited++;
            time += pause;
            if (other == "given back")
                await claims.EndAsync("t2", false, token);
        });

        Assert.True(MemoriesIn(sent).Count() == made && (other == "died" ? waited > looks - 1 : waited == looks), $"{equivalenceClass}: {MemoriesIn(sent).Count()} made, {waited} waits, {string.Join(" ", lines)}");
        Assert.Equal(maas.Functions.TurnClaims.Standing.Finished, await claims.TakeAsync("t2", null, CancellationToken.None));
    }

    // Two holders at one moment, as when two copies of the app are handed the same batch: storage lets one through and the other finds it finished.
    [Fact]
    public async Task TwoCopiesOfTheAppMakeATurnOnce()
    {
        var shelf = new ManagerJobTests.Shelf();
        var (one, other) = (new List<System.Text.Json.Nodes.JsonObject>(), new List<System.Text.Json.Nodes.JsonObject>());
        Task Follow(List<System.Text.Json.Nodes.JsonObject> sent) => SilverMaker(BoatAlone, sent, claims: new maas.Functions.TurnClaims(shelf)).FollowAsync([LandedRecord()], _ => { }, _ => { }, CancellationToken.None, (_, token) => Task.Delay(10, token));

        await Task.WhenAll(Task.Run(() => Follow(one)), Task.Run(() => Follow(other)));

        Assert.Single(MemoriesIn([.. one, .. other]));
    }

    // Storage that can't be reached is said and loses no turn.
    [Fact]
    public async Task ATurnIsMadeWithStorageDown()
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var errors = new List<string>();

        await SilverMaker(BoatAlone, sent, claims: new maas.Functions.TurnClaims(new NoStorage())).FollowAsync([LandedRecord()], _ => { }, errors.Add, CancellationToken.None, NoWait);

        Assert.Single(MemoriesIn(sent));
        Assert.Contains("storage could not say", Assert.Single(errors), StringComparison.Ordinal);
    }

    // Silver reads the turns before its own the way Bronze does: without one that never landed, or without any when storage can't say, and its memories are made all the same.
    [Theory]
    [InlineData(false, "; made without a turn said before it, which never landed", "never landed")]
    [InlineData(true, "; made without what was said before, which could not be told: InvalidOperationException", "storage is down")]
    public async Task SilverSaysWhenATurnBeforeWasLeftOut(bool down, string says, string equivalenceClass)
    {
        // LandedRecord's own moment.
        var at = new DateTimeOffset(2026, 12, 2, 18, 0, 0, TimeSpan.Zero);
        var said = new maas.Functions.TurnsSaid(down ? new NoStorage() : new ManagerJobTests.Shelf(), (_, _) => Task.FromResult<IReadOnlyList<KustoRow>>([]), () => at, NoWait);
        if (!down)
            await said.NoteAsync([("t1", "u1", "c1", at.AddSeconds(-11))], CancellationToken.None);
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var lines = new List<string>();

        await SilverMaker(BoatAlone, sent, turnsSaid: said).FollowAsync([LandedRecord()], lines.Add, lines.Add, CancellationToken.None, NoWait);

        Assert.True(MemoriesIn(sent).Count() == 1 && Assert.Single(lines).Contains(says, StringComparison.Ordinal), $"{equivalenceClass}: {string.Join(" ", lines)}");
    }

    private sealed class NoStorage : maas.Functions.IReadingStore
    {
        public Task<(string Text, string Version)?> ReadAsync(string id, CancellationToken cancellationToken) => throw new InvalidOperationException("away");
        public Task<string?> WriteAsync(string id, string text, string? version, CancellationToken cancellationToken) => throw new InvalidOperationException("away");
    }

    // One turn as it lands: its row at one look, its words at another and its chunk at a third, a look being one wait; 99 is never.
    private static Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> LandingRows(Func<int> looks, int turnAt, int wordsAt, int chunkAt, string words, string silver)
        => (csl, _) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(
            csl.Contains("Row = 'own'", StringComparison.Ordinal) && looks() >= turnAt ? Rows("{\"Row\":\"own\",\"TranscriptId\":\"t2\",\"Timestamp\":\"2026-12-02T18:00:00Z\",\"Prompt\":\"I'm going to sell the boat, it leaks.\",\"Response\":\"\"}")
                : csl.StartsWith("Nodes", StringComparison.Ordinal) && looks() >= wordsAt && words.Length > 0 ? Rows(words.Split(',').Select(word => $"{{\"NodeId\":\"{word.Split(':')[0]}\",\"TranscriptId\":\"t2\",\"Wrong\":\"{(word.Contains(':') ? word.Split(':')[1] : string.Empty)}\"}}").ToArray())
                : csl.StartsWith("Chunks", StringComparison.Ordinal) && looks() >= chunkAt ? Rows("{\"TranscriptId\":\"t2\",\"Position\":0,\"Chunk\":\"Alex will sell the boat\"}")
                : csl.StartsWith("SilverNodes", StringComparison.Ordinal) && silver.Length > 0 ? Rows(silver)
                : Rows()));

    private const string KnownBoat = """{"UserId":"u1","SilverNodeId":"s1","Words":"boat","Forms":["boat"],"Type":"object","BronzeNodeIds":["t2|User|boat"],"ChunkIds":[],"TranscriptIds":["t2"],"Model":"a-model","Made":"2026-12-03T00:00:00Z"}""";

    // A turn's words come from Data Explorer a little after its chunks are made, so they are looked for again; a turn with none, or one made already, asks no model and is no failure.
    [Theory]
    [InlineData(0, 0, 0, "boat,sell", "", 0, 1, "2 words judged, 1 Silver nodes, 1 words no thing", "all there at once")]
    [InlineData(3, 4, 6, "boat,sell", "", 6, 1, "2 words judged, 1 Silver nodes, 1 words no thing", "turn, words and chunk each later")]
    [InlineData(2, 99, 2, "", "", 3, 0, "no word of it is on the graph", "a turn that holds no word")]
    [InlineData(0, 0, 0, "boat,sell:action", KnownBoat, 0, 0, "made already", "handed over again after it landed")]
    [InlineData(0, 0, 99, "boat,sell", "", 24, 1, "2 words judged, 1 Silver nodes, 1 words no thing", "its chunk never lands")]
    [InlineData(99, 99, 99, "", "", 24, 0, "the turn was not in Transcripts", "the turn never lands")]
    public async Task ATurnsNodesAreMadeOnceItsWordsLand(int turnAt, int wordsAt, int chunkAt, string words, string silver, int waits, int nodes, string says, string equivalenceClass)
    {
        int looks = 0;
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var landed = System.Text.Json.JsonSerializer.Deserialize<SilverMaking.Landed>(LandedRecord())!;

        var made = await NodeMaker(LandingRows(() => looks, turnAt, wordsAt, chunkAt, words, silver), (instruction, _) => instruction.Name == NodeJudging.Instruction.Name ? """{"wrong":[{"number":2,"why":"action"}]}"""
            : """{"nodes":[{"words":"boat","type":"object","numbers":[1]}]}""", sent).FollowAsync(landed, (_, _) => { looks++; return Task.CompletedTask; }, CancellationToken.None);

        var kept = sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.SilverNodeKind).ToList();
        Assert.True(waits == looks && nodes == kept.Count && made.Message.StartsWith(says, StringComparison.Ordinal) && made.Failed == (turnAt == 99), $"{equivalenceClass}: {looks} waits, {kept.Count} kept, {made}");
        Assert.All(kept, node => Assert.Equal(chunkAt == 99 ? "[]" : "[\"t2|UserSummary|0\"]", node["ChunkIds"]!.ToJsonString()));
    }

    // With the prompt's names read, Silver is made of those and never of the dictionary's words while they are still to land; they are grouped and not judged. Off, or where the prompt gave nothing, it is made as before.
    [Theory]
    [InlineData(true, true, 2, 2, "Group Words", "its names land after the turn does")]
    [InlineData(true, true, 99, 24, "Judge Words,Group Words", "they never land, so the dictionary's words stand")]
    [InlineData(true, false, 99, 0, "Judge Words,Group Words", "the prompt didn't read this turn")]
    [InlineData(false, true, 99, 0, "Judge Words,Group Words", "the switch is off")]
    public async Task SilverWaitsForTheNamesThePromptGave(bool on, bool named, int namesAt, int waits, string asked, string equivalenceClass)
    {
        int looks = 0;
        var prompts = new List<string>();
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var landing = LandingRows(() => looks, 0, 0, 0, "boat", "");
        Task<IReadOnlyList<KustoRow>> Query(string csl, CancellationToken token)
            => csl == BronzeRows.ReadQuery("t2") ? Task.FromResult(looks >= namesAt ? KustoTable.Read(Rows("{\"TranscriptId\":\"t2\"}")) : [])
                : csl.StartsWith("(union (Nodes", StringComparison.Ordinal) ? Task.FromResult(KustoTable.Read(Rows(looks >= namesAt ? "{\"NodeId\":\"boat sale\",\"TranscriptId\":\"t2\",\"Wrong\":\"\",\"ByPrompt\":true}" : "{\"NodeId\":\"boat\",\"TranscriptId\":\"t2\",\"Wrong\":\"\",\"ByPrompt\":false}")))
                : landing(csl, token);

        var made = await NodeMaker(Query, (instruction, prompt) => { prompts.Add(instruction.Name); return instruction.Name == NodeJudging.Instruction.Name ? """{"wrong":[]}""" : """{"nodes":[{"words":"boat","type":"object","numbers":[1]}]}"""; }, sent, byPrompt: on)
            .FollowAsync(System.Text.Json.JsonSerializer.Deserialize<SilverMaking.Landed>(LandedRecord())! with { Named = named }, (_, _) => { looks++; return Task.CompletedTask; }, CancellationToken.None);

        var node = Assert.Single(sent, row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.SilverNodeKind);
        bool prompted = asked == "Group Words";
        Assert.Equal((waits, asked, equivalenceClass), (looks, string.Join(",", prompts), equivalenceClass));
        // "boat sale" is in no memory by that name, and one says boat.
        Assert.Equal((prompted ? "[\"t2|User|boat sale\"]" : "[\"t2|User|boat\"]", "[\"t2|UserSummary|0\"]"), (node["BronzeNodeIds"]!.ToJsonString(), node["ChunkIds"]!.ToJsonString()));
        // A name the prompt gave is no word for judge_nodes either.
        Assert.Equal(prompted ? 0 : 1, sent.Count(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.NodeVerdictKind));
    }

    private const string EdgeTurn = "Dana's collie Juniper chewed the fence. Juniper is Dana's. I like Dana. Does Sam own the boat?";

    private static string Joined(string source, string verb, string target, string kind = "fact", bool denied = false)
        => $$"""{"TranscriptId":"t2","SourceId":"{{source}}","Type":"{{verb}}","TargetId":"{{target}}","Kind":"{{kind}}","Denied":{{(denied ? "true" : "false")}},"Created":"2026-12-02T18:00:00Z"}""";

    // One turn whose Silver nodes stand already, and the joins the prompt found in it: the fence is no thing there, and the boat is in no node, as a word the person excluded is.
    private static Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> EdgeRows(params string[] joins)
        => (csl, _) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(
            csl.Contains("Row = 'own'", StringComparison.Ordinal) ? Rows($$"""{"Row":"own","TranscriptId":"t2","Timestamp":"2026-12-02T18:00:00Z","Prompt":"{{EdgeTurn}}","Response":""}""")
                : csl == BronzeRows.ReadQuery("t2") ? Rows("""{"TranscriptId":"t2"}""")
                : csl.StartsWith("BronzeEdges", StringComparison.Ordinal) ? Rows(joins)
                : csl.StartsWith("(union (Nodes", StringComparison.Ordinal) ? Rows([.. new[] { "dana", "juniper", "collie", "alex" }.Select(word => $$"""{"NodeId":"{{word}}","TranscriptId":"t2","Wrong":"","ByPrompt":true}"""), """{"NodeId":"fence","TranscriptId":"t2","Wrong":"filler","ByPrompt":false}"""])
                : csl.StartsWith("SilverNodes", StringComparison.Ordinal) ? Rows(new[] { ("dana", "dana"), ("juniper", "juniper\",\"t2|User|collie"), ("alex", "alex") }
                    .Select(node => $$"""{"UserId":"u1","SilverNodeId":"s-{{node.Item1}}","Words":"{{node.Item1}}","Forms":["{{node.Item1}}"],"Type":"person","BronzeNodeIds":["t2|User|{{node.Item2}}"],"ChunkIds":[],"TranscriptIds":["t2"],"Model":"a-model","Made":"2026-12-03T00:00:00Z"}""").ToArray())
                : Rows()));

    // A line is one somebody really said: what was only asked or teased goes, by Bronze's own word for it or by Judge Edges', and so does one whose end was judged no thing; what was denied stays denied. What goes is
    // kept as a row with why, which is never current. One with an end in no node is left Bronze's.
    [Theory]
    [InlineData("""{"wrong":[]}""", "dana>owns>juniper", "", 1, "one true join stays", "dana|owns|juniper|fact")]
    [InlineData("""{"wrong":[{"number":1,"why":"teased"}]}""", "", "dana>owns>juniper:teased", 1, "one the prompt calls a tease", "dana|owns|juniper|fact")]
    [InlineData("", "", "dana>owns>juniper:asked", 0, "a question goes with no model asked", "dana|owns|juniper|question")]
    [InlineData("", "", "juniper>chewed>fence:fence is no thing there: filler", 0, "an end judged no thing takes its join along", "juniper|chewed|fence|fact")]
    [InlineData("", "", "juniper>is>collie:both its ends are one thing", 0, "two words of one node", "juniper|is|collie|fact")]
    [InlineData("""{"wrong":[]}""", "alex>not likes>dana", "", 1, "denied stays denied", "alex|likes|dana|opinion|not")]
    [InlineData("""{"wrong":[{"number":1,"why":"dull"}]}""", "dana>owns>juniper", "", 1, "a reason that is none of the five leaves it", "dana|owns|juniper|fact")]
    [InlineData("""{"wrong":[]}""", "dana>owns>juniper", "", 1, "asked and told at once it is told, and one row", "dana|owns|juniper|question", "dana|owns|juniper|fact")]
    [InlineData("", "", "", 0, "an end in no node yet", "alex|sells|boat|plan")]
    public async Task ASilverEdgeIsOneSomebodyReallySaid(string reply, string kept, string gone, int asks, string equivalenceClass, params string[] joins)
    {
        var (sent, asked) = (new List<System.Text.Json.Nodes.JsonObject>(), new List<string>());
        var tools = NodeMaker(EdgeRows(joins.Select(join => join.Split('|')).Select(part => Joined(part[0], part[1], part[2], part[3], part.Length > 4)).ToArray()), (instruction, given) => { asked.Add(given); return reply; }, sent, byPrompt: true, edgesOn: true);

        var made = await tools.FollowAsync(System.Text.Json.JsonSerializer.Deserialize<SilverMaking.Landed>(LandedRecord())! with { Named = true }, NoWait, CancellationToken.None);

        var edges = sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.SilverEdgeKind).ToList();
        string Told(bool current) => string.Join(",", edges.Where(row => row["IsCurrent"]!.GetValue<bool>() == current)
            .Select(row => $"{row["SourceId"]}>{(row["Denied"]!.GetValue<bool>() ? "not " : string.Empty)}{row["Type"]}>{row["TargetId"]}{(current ? string.Empty : $":{row["Reason"]}")}"));
        Assert.Equal((kept, gone, asks, false, equivalenceClass), (Told(true), Told(false), asked.Count, made.Failed, equivalenceClass));
        Assert.All(asked, given => Assert.Contains($"<message>\n{EdgeTurn}\n</message>\n<joins>\n1. [", given, StringComparison.Ordinal));
        // Each is the table's own row, held by what it was made of, and what the prompt did stands beside it.
        var columns = Assert.Single(DataExplorerTables.Tables(), each => each.Name == EveTables.SilverEdges).Columns.Select(column => column.Split(':')[0].Trim()).Append(SendEvent.RecordKindField);
        Assert.All(edges, row => Assert.Equal(columns, row.Select(field => field.Key)));
        Assert.All(edges, row => Assert.StartsWith("t2|User|", row["BronzeEdgeIds"]![0]!.GetValue<string>(), StringComparison.Ordinal));
        Assert.Equal(edges.Count > 0 ? 1 : 0, sent.Count(row => row["Tier"]?.GetValue<string>() == NodeTiers.SilverEdgeTier));
    }

    // The same join said two ways in one turn is one. Code puts together the same words, and Group Edges is asked only where two joins hold the same two things, whichever way round; what it puts together of other things, or what was denied with what was not, stays apart.
    [Theory]
    [InlineData("""{"same":[[1,2]]}""", "owns+belongs to", 1, "two ways of saying it", "dana|owns|juniper|fact", "juniper|belongs to|dana|fact")]
    [InlineData("""{"same":[[2,1]]}""", "belongs to+owns", 1, "it goes by the plainest, which is given first", "dana|owns|juniper|fact", "juniper|belongs to|dana|fact")]
    [InlineData("""{"same":[]}""", "owns,chases", 1, "two facts of the same two", "dana|owns|juniper|fact", "juniper|chases|dana|fact")]
    [InlineData("", "owns,likes", 0, "two joins of other things are never asked about", "dana|owns|juniper|fact", "alex|likes|dana|fact")]
    [InlineData("", "owns", 0, "a word and its other form are one node, so the same verb is the same join", "dana|owns|juniper|fact", "dana|owns|collie|fact")]
    [InlineData("", "owns,owns", 0, "said to be so and not to be so", "dana|owns|juniper|fact", "dana|owns|juniper|fact|not")]
    [InlineData("""{"same":[[1,2,3]]}""", "owns,chases,likes", 1, "a set that reaches past the two things", "dana|owns|juniper|fact", "juniper|chases|dana|fact", "alex|likes|dana|fact")]
    public async Task OneJoinSaidTwoWaysIsOneSilverEdge(string reply, string verbs, int asks, string equivalenceClass, params string[] joins)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        int grouped = 0;
        var tools = NodeMaker(EdgeRows(joins.Select(join => join.Split('|')).Select(part => Joined(part[0], part[1], part[2], part[3], part.Length > 4)).ToArray()),
            (instruction, _) => { if (instruction.Name != EdgeMaking.GroupEdges.Name) return """{"wrong":[]}"""; grouped++; return reply; }, sent, byPrompt: true, edgesOn: true);

        await tools.FollowAsync(System.Text.Json.JsonSerializer.Deserialize<SilverMaking.Landed>(LandedRecord())! with { Named = true }, NoWait, CancellationToken.None);

        var edges = sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.SilverEdgeKind).ToList();
        Assert.Equal((verbs, asks, equivalenceClass), (string.Join(",", edges.Select(row => string.Join("+", row["Verbs"]!.AsArray().Select(verb => verb!.GetValue<string>().Replace("not ", string.Empty, StringComparison.Ordinal))))), grouped, equivalenceClass));
        Assert.Equal(joins.Length, edges.Sum(row => row["BronzeEdgeIds"]!.AsArray().Count));
    }

    // Off, as it is until it is turned on, nothing is made as a turn lands; by hand it is shown, so it can be tried, and written only once it is on.
    [Theory]
    [InlineData(false, false, 1, 0)]
    [InlineData(false, true, 0, 0)]
    [InlineData(true, true, 1, 1)]
    public async Task SilverEdgesAreMadeOnlyOnceTheyAreTurnedOn(bool on, bool write, int shown, int written)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        maas.Functions.NodeTools Tools() => NodeMaker(EdgeRows(Joined("dana", "owns", "juniper")), (_, _) => """{"wrong":[]}""", sent, byPrompt: true, edgesOn: on);

        var answer = await Tools().MakeSilverNodesAsync(NodesAsked(NodeMaking.TurnsField, ["t2"], write), CancellationToken.None);

        Assert.Equal((shown, written), (answer!["edges"]?.AsArray().Count ?? 0, sent.Count(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.SilverEdgeKind)));
        sent.Clear();
        await Tools().FollowAsync(System.Text.Json.JsonSerializer.Deserialize<SilverMaking.Landed>(LandedRecord())! with { Named = true }, NoWait, CancellationToken.None);
        Assert.Equal(on, sent.Count > 0);
    }

    // What Data Explorer would give for some pairs: Silver edges, each id|from|verb|to|kind|day and not where it was denied, its ends the Gold nodes it stands between now; and Gold edges kept before, each
    // id|from|relation|to|the Silver it holds|those of it turned round|what ended it.
    private static Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> LineRows(string silver, string golds, string none = "")
        => (csl, _) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(
            csl == GoldEdgeMaking.PeopleQuery ? Rows("""{"UserId":"u1"}""")
                : csl.StartsWith("let Ends", StringComparison.Ordinal) ? Rows([.. silver.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(each => each.Split('|')).Select(part =>
                    $$"""{"Pair":"{{GoldEdgeMaking.PairOf(part[1], part[3])}}","SilverEdgeId":"{{part[0]}}","FromGold":"{{part[1]}}","ToGold":"{{part[3]}}","Type":"{{part[2]}}","Verbs":["{{part[2]}}"],"Kind":"{{part[4]}}","Denied":{{(part.Length > 6 ? "true" : "false")}},"BronzeEdgeIds":["b-{{part[0]}}"],"TranscriptIds":["t-{{part[0]}}"],"Said":"2026-12-{{part[5]}}T18:00:00Z"}"""),
                    .. none.Length == 0 ? [] : new[] { $$"""{"Pair":"{{none}}","SilverEdgeId":""}""" }])
                : csl.StartsWith("GoldEdges", StringComparison.Ordinal) ? Rows([.. csl.Contains("Lines = count()", StringComparison.Ordinal) ? ["""{"Relation":"owns"}"""] : golds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(each => each.Split('|')).Select(part =>
                    $$"""{"UserId":"u1","GoldEdgeId":"{{part[0]}}","FromGoldNodeId":"{{part[1]}}","Relation":"{{part[2]}}","ToGoldNodeId":"{{part[3]}}","Kind":"fact","Denied":false,"SilverEdgeIds":["{{part[4].Replace("+", "\",\"", StringComparison.Ordinal)}}"],"TurnedEdgeIds":["{{part[5]}}"],"BronzeEdgeIds":[],"TranscriptIds":["t-{{part[4].Split('+')[0]}}"],"IsCurrent":{{(part[6].Length == 0 ? "true" : "false")}},"ReplacedBy":"{{part[6]}}","Made":"2026-12-03T00:00:00Z"}""")])
                : csl.StartsWith("GoldNodes", StringComparison.Ordinal) ? Rows([.. new[] { "dana", "truck", "boat", "sam" }.Select(node => $$"""{"UserId":"u1","GoldNodeId":"{{node}}","Words":"{{node}}","Names":["{{node}}"],"Type":"object","SilverNodeIds":[],"BronzeNodeIds":[],"ChunkIds":[],"TranscriptIds":[],"Model":"m","Made":"2026-12-03T00:00:00Z"}""")])
                : Rows()));

    // What is said between two things is one line with one name, its later word standing over its earlier, and every row says what it is made of: new or the id it had, its ends and name, its Silver with ~ on
    // those said the other way round, and what ended it. An edge with nothing behind it any more gets a last row.
    [Theory]
    [InlineData("s1|dana|has|truck|fact|02", "", "", "1|dana|owns|truck", "new:dana>owns>truck=s1", "name", "one line said once")]
    [InlineData("s1|dana|owns|truck|fact|02,s2|truck|belongs to|dana|fact|03", "", """{"same":[[1,2]],"changed":[]}""", "1|dana|owns|truck", "new:dana>owns>truck=s1+~s2", "join,name", "said from both ends")]
    [InlineData("s1|truck|belongs to|dana|fact|02", "", "", "1|dana|owns|truck", "new:dana>owns>truck=~s1", "name", "its name reads the other way round")]
    [InlineData("s1|sam|bought|boat|fact|02,s2|sam|sold|boat|fact|05", "", """{"same":[],"changed":[{"before":1,"after":2}]}""", "1|sam|bought|boat;2|sam|sold|boat", "new:sam>bought>boat=s1<new,new:sam>sold>boat=s2", "join,name", "the later ends the earlier, which is kept behind it")]
    [InlineData("s1|sam|sold|boat|fact|02,s2|sam|bought|boat|fact|05", "", """{"same":[],"changed":[{"before":2,"after":1}]}""", "1|sam|sold|boat;2|sam|bought|boat", "new:sam>sold>boat=s1,new:sam>bought>boat=s2", "join,name", "one that looks back is ended by nothing said before it")]
    [InlineData("s1|dana|owns|truck|fact|02,s2|dana|owns|truck|fact|09", "g1|dana|owns|truck|s1||", "", "", "g1:dana>owns>truck=s1+s2", "", "said again in the same words, no model is asked")]
    [InlineData("s1|sam|bought|boat|fact|02,s2|sam|sold|boat|fact|05,s3|sam|bought|boat|fact|09", "g1|sam|bought|boat|s1||g2,g2|sam|sold|boat|s2||", """{"same":[],"changed":[{"before":2,"after":1}]}""", "", "g1:sam>bought>boat=s1+s3,g2:sam>sold>boat=s2<g1", "join", "bought again")]
    [InlineData("s1|sam|bought|boat|fact|02,s2|sam|sold|boat|fact|05,s3|sam|bought|boat|fact|09", "g1|sam|bought|boat|s1||g2,g2|sam|sold|boat|s2||", """{"same":[],"changed":[]}""", "", "g1:sam>bought>boat=s1+s3<g2,g2:sam>sold>boat=s2", "join", "said again, only looking back")]
    [InlineData("s1|sam|owns|boat|fact|02,s2|sam|owns|boat|plan|05", "", """{"same":[[1,2]],"changed":[]}""", "1|sam|owns|boat;2|sam|plans to own|boat", "new:sam>owns>boat=s1,new:sam>plans to own>boat=s2", "join,name", "a plan is never one with what is so")]
    [InlineData("s1|sam|owns|boat|fact|02,s2|sam|owns|boat|fact|05|not", "g1|sam|owns|boat|s1||", """{"same":[],"changed":[]}""", "1|sam|not owns|boat", "g1:sam>owns>boat=s1<new,new:sam>not owns>boat=s2", "join,name", "a no undoes an earlier yes, whatever the prompt says")]
    [InlineData("s1|dana|owns|truck|fact|02,s2|dana|owns|truck|fact|03", "g1|dana|owns|truck|s1||,g2|dana|owns|lorry|s2||", """{"same":[],"changed":[]}""", "", "g1:dana>owns>truck=s1+s2,g2 gone", "join", "two nodes became one, and so do their lines")]
    [InlineData("s1|dana|owns|truck|fact|02,s2|dana|owns|boat|fact|03", "g1|dana|owns|truck|s1+s2||", "", "", "g1:dana>owns>truck=s1,new:dana>owns>boat=s2", "", "one node came apart, and each goes back to its own with the name it had")]
    [InlineData("", "g1|dana|owns|truck|s1||", "", "", "g1 gone", "", "nothing stands between them any more")]
    [InlineData("s1|dana|has|truck|fact|02", "", "", "1|sam|owns|boat", "new:dana>has>truck=s1", "name", "a name given between two other things is not taken")]
    [InlineData("s1|sam|bought|boat|fact|02", "g1|sam|bought|boat|s1||g9", "", "", "g1:sam>bought>boat=s1", "", "what ended it is gone, so it stands again")]
    public async Task WhatIsSaidBetweenTwoThingsIsOneLine(string silver, string golds, string joined, string named, string expected, string asks, string equivalenceClass)
    {
        var (sent, asked) = (new List<System.Text.Json.Nodes.JsonObject>(), new List<string>());
        string names = $$"""{"relations":[{{string.Join(",", named.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(each => each.Split('|')).Select(part => $$"""{"number":{{part[0]}},"from":"{{part[1]}}","relation":"{{part[2]}}","to":"{{part[3]}}"}"""))}}]}""";
        var tools = NodeMaker(LineRows(silver, golds, silver.Length == 0 ? GoldEdgeMaking.PairOf("dana", "truck") : string.Empty),
            (instruction, _) => { bool joins = instruction.Name == GoldEdgeMaking.JoinEdges.Name; asked.Add(joins ? "join" : "name"); return joins ? joined : names; }, sent, byPrompt: true, edgesOn: true);

        string? told = await tools.MakeEdgesDueAsync(() => true, CancellationToken.None);

        var edges = sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.GoldEdgeKind).ToList();
        string Id(System.Text.Json.Nodes.JsonNode? id) => id!.GetValue<string>() is var text && text.StartsWith('g') && text.Length == 2 ? text : "new";
        string Row(System.Text.Json.Nodes.JsonObject row)
        {
            bool current = row["IsCurrent"]!.GetValue<bool>();
            string by = row["ReplacedBy"]!.GetValue<string>();
            return !current && by.Length == 0 ? $"{Id(row["GoldEdgeId"])} gone" : $"{Id(row["GoldEdgeId"])}:{row["FromGoldNodeId"]}>{(row["Denied"]!.GetValue<bool>() ? "not " : string.Empty)}{row["Relation"]}>{row["ToGoldNodeId"]}="
                + string.Join("+", row["SilverEdgeIds"]!.AsArray().Select(id => (row["TurnedEdgeIds"]!.AsArray().Any(turned => turned!.GetValue<string>() == id!.GetValue<string>()) ? "~" : string.Empty) + id)) + (current ? string.Empty : $"<{Id(row["ReplacedBy"])}");
        }
        Assert.Equal((expected, asks, equivalenceClass), (string.Join(",", edges.Select(Row)), string.Join(",", asked), equivalenceClass));
        Assert.EndsWith(", written", told, StringComparison.Ordinal);
        Assert.Equal(edges.Count, edges.Select(row => row["GoldEdgeId"]!.GetValue<string>()).Distinct().Count());
        // Each is the table's own row, and what each prompt did stands beside it.
        var columns = Assert.Single(DataExplorerTables.Tables(), each => each.Name == EveTables.GoldEdges).Columns.Select(column => column.Split(':')[0].Trim()).Append(SendEvent.RecordKindField);
        Assert.All(edges, row => Assert.Equal(columns, row.Select(field => field.Key)));
        Assert.Equal(asked.Count, sent.Count(row => row["Tier"]?.GetValue<string>() == NodeTiers.GoldEdgeTier));
    }

    // Off, as it is until it is turned on, the clock makes none and asks Data Explorer nothing; by hand it is shown, so it can be tried, and written only once it is on.
    [Theory]
    [InlineData(false, false, 1, 0)]
    [InlineData(false, true, 0, 0)]
    [InlineData(true, true, 1, 1)]
    public async Task GoldEdgesAreMadeOnlyOnceTheyAreTurnedOn(bool on, bool write, int shown, int written)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        int read = 0;
        var rows = LineRows("s1|dana|has|truck|fact|02", string.Empty);
        maas.Functions.NodeTools Tools() => NodeMaker((csl, token) => { read++; return rows(csl, token); }, (_, _) => """{"relations":[{"number":1,"from":"dana","relation":"owns","to":"truck"}]}""", sent, byPrompt: true, edgesOn: on);

        var answer = await Tools().MakeGoldNodesAsync(new() { ["userId"] = "u1", [GoldEdgeMaking.EdgesField] = true, [NodeMaking.WriteField] = write }, CancellationToken.None);

        Assert.Equal((shown, written), (answer!["edges"]?.AsArray().Count ?? 0, sent.Count(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.GoldEdgeKind)));
        (sent, read) = ([], 0);
        string? told = await Tools().MakeEdgesDueAsync(() => true, CancellationToken.None);
        Assert.Equal((on, on, on), (told is not null, sent.Count > 0, read > 0));
    }

    // A pair whose reply can't be read is counted and rests, then is asked about by itself, and after its last try is asked about no more.
    [Fact]
    public async Task APairThatFailsIsLetGoAfterAFewTries()
    {
        var now = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
        var tries = new maas.Functions.ClockTries(new ManagerJobTests.Shelf(), "a-job", TimeSpan.FromDays(2), () => now);
        var (told, asked) = (new List<string?>(), new List<string>());
        var rows = LineRows("s1|dana|has|truck|fact|02", string.Empty);
        for (int at = 0; at < maas.Functions.ClockTries.Most; at++)
        {
            var tools = NodeMaker((csl, token) => { if (csl.StartsWith("let Ends", StringComparison.Ordinal)) asked.Add(csl); return rows(csl, token); }, (_, _) => "not JSON", [], byPrompt: true, edgesOn: true, edgeTries: tries);
            told.Add(await tools.MakeEdgesDueAsync(() => true, CancellationToken.None));
            now += TimeSpan.FromHours(7);
        }

        Assert.Equal([false, false, true], told.Select(each => each!.Contains("let go", StringComparison.Ordinal)));
        Assert.Contains("extend Tried = Pair in (\"dana|truck\")", asked[1], StringComparison.Ordinal);
        Assert.Equal(["dana|truck"], (await tries.ReadAsync(CancellationToken.None)).Left);
    }

    // Where a thing was said is found as its memories are, and where nothing says a word of it, all that was said stands.
    [Theory]
    [InlineData("glass", "Alex broke a glass.", "its name said")]
    [InlineData("hand picture", "It was a picture of the hand.", "both its words in one sentence")]
    [InlineData("Designing Oslo", "Alex broke a glass. It was a picture of the hand. He likes pictures.", "no word of it")]
    public void WhereAThingWasSaidIsFoundByItsWords(string name, string expected, string equivalenceClass)
        => Assert.Equal((expected, equivalenceClass), (BronzeNodeMaking.SayingOf(name, "Alex broke a glass. It was a picture of the hand. He likes pictures.", "Alex Lee"), equivalenceClass));

    // A busy model is asked again with waits between, and what is given up on says why, holding none of the person's words.
    [Fact]
    public async Task NodesAModelNeverAnswersForAreSaidToHaveFailed()
    {
        var waited = new List<TimeSpan>();

        var made = await NodeMaker(LandingRows(() => 0, 0, 0, 0, "boat", ""), (_, _) => "no JSON", []).FollowAsync(System.Text.Json.JsonSerializer.Deserialize<SilverMaking.Landed>(LandedRecord())!, (time, _) => { waited.Add(time); return Task.CompletedTask; }, CancellationToken.None);

        Assert.Equal([maas.Functions.SilverTools.BetweenTries, maas.Functions.SilverTools.BetweenTries], waited);
        Assert.Equal((true, "failed: Judge Words gave an answer that could not be read"), (made.Failed, made.Message));
    }

    // A word put in two nodes stands alone and keeps its type where they agree on it, or where it stood alone in one; where they differ no guess is made.
    [Theory]
    [InlineData("""{"nodes":[{"type":"person","numbers":[1]},{"type":"person","numbers":[1]}]}""", "person", "alone twice, one type")]
    [InlineData("""{"nodes":[{"type":"person","numbers":[1,2]},{"type":"person","numbers":[1,3]}]}""", "person", "with others, one type")]
    [InlineData("""{"nodes":[{"type":"person","numbers":[1]},{"type":"event","numbers":[1,2]}]}""", "person", "alone in one of them")]
    [InlineData("""{"nodes":[{"type":"person","numbers":[1]},{"type":"animal","numbers":[1]}]}""", "other", "alone twice, two types")]
    [InlineData("""{"nodes":[{"type":"place","numbers":[2,3]}]}""", "other", "left out")]
    public void AWordInTwoNodesKeepsTheTypeTheyAgreeOn(string reply, string type, string equivalenceClass)
    {
        var mentions = new[] { "bella", "trip", "fun" }.Select(word => new NodeMaking.Mention("t1", word, "", [])).ToList();

        var made = NodeMaking.MakeSilver("u1", NodeMaking.ReadGroups(reply, mentions.Select(mention => mention.Word).ToList(), KnownNodeTypes.BuiltWith)!.Groups, mentions, "a-model", DateTime.UnixEpoch);

        Assert.True(type == Assert.Single(made, node => node.Forms.Contains("bella")).Type, $"{equivalenceClass}: {string.Join(", ", made.Select(node => $"{node.Words} {node.Type}"))}");
    }

    // By hand the same memories come back and nothing is written until it is asked for; too many turns are refused before any is read.
    [Theory]
    [InlineData(false, 1, 0)]
    [InlineData(true, 1, 3)] // the memory, its vector and the turn's mark
    [InlineData(true, SilverMaking.MostTurnsByHand + 1, 0)]
    public async Task SilverIsTriedByHandOnNamedTurns(bool write, int turns, int records)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var body = NodesAsked(SilverMaking.TurnsField, Enumerable.Range(1, turns).Select(at => $"t{at}").ToArray(), write: write);

        var answer = await SilverMaker(BoatAlone, sent).MakeByHandAsync(body, CancellationToken.None);

        Assert.Equal(records, WhatWasMade(sent).Count);
        Assert.Equal(turns == 1, answer!["turns"]?[0]?["silver"]?[0]?["memory"]?.GetValue<string>() == "Alex Lee plans to sell the boat.");
    }

    // Two wordings are set side by side on the same turns by what each left out and why, so the words sent are the ones tried, and what they make is never written.
    [Fact]
    public async Task WordsNotSavedAreTriedOnNamedTurnsAndSayWhatWasLeftOut()
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var asked = new List<string>();
        var maker = SilverMaker(new Dictionary<string, string>
        {
            ["Select Memories"] = "{\"memories\":[{\"about\":\"the boat\",\"turns\":[\"T1\"]},{\"about\":\"Rex slept\",\"turns\":[\"T1\"],\"chunks\":[\"C1\"],\"dropped\":\"momentary\"}]}",
            ["Write Memory"] = BoatAlone["Write Memory"], ["Check Details"] = "{\"memories\":[{\"id\":\"M1\",\"refused\":\"no day\"}]}",
        }, sent, sentWords: asked);
        var body = NodesAsked(SilverMaking.TurnsField, ["t1"]);
        body[PromptTrial.UnsavedField] = "{\"Select Memories\":\"Keep only boats.\"}";

        var turn = (await maker.MakeByHandAsync(body, CancellationToken.None))!["turns"]![0]!;

        Assert.StartsWith("Keep only boats.", asked[0], StringComparison.Ordinal);
        Assert.Equal(["the boat|Check Details|Refused|no day|1", "Rex slept|Select Memories|Dropped|momentary|1"],
            turn["leftOut"]!.AsArray().Select(each => $"{each!["about"]}|{each["prompt"]}|{each["outcome"]}|{each["why"]}|{each["bronze"]!.AsArray().Count}"));
        body[SilverMaking.WriteField] = true;
        Assert.Contains("only tried", (await maker.MakeByHandAsync(body, CancellationToken.None))!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(sent);
    }

    // Turns by hand are made one after another, so when a request's time runs short the rest are named as not begun and what was made still comes back.
    [Fact]
    public async Task TurnsThereIsNoTimeForAreSaidAndNotBegun()
    {
        var queries = new List<string>();
        var time = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
        var maker = SilverMaker(BoatAlone, [], queries: queries, now: () => time += TimeSpan.FromSeconds(60));

        var answer = await maker.MakeByHandAsync(NodesAsked(SilverMaking.TurnsField, ["t1", "t2", "t3", "t4"]), CancellationToken.None);

        var told = answer!["turns"]!.AsArray();
        Assert.Equal(4, told.Count);
        Assert.NotNull(told[0]!["silver"]);
        Assert.Null(told[3]!["silver"]);
        Assert.Contains("ask for it again", told[3]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain(queries, csl => csl.Contains("'t4'", StringComparison.Ordinal));
    }

    // With every prompt off nothing is asked and the turns wait, so what was said meanwhile is not lost.
    [Fact]
    public async Task ATierWithNoPromptInUseMakesNothingAndSaysSo()
    {
        var asked = new List<(string Step, string Prompt)>();
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        var made = await MakeSilver(SilverMaker(new Dictionary<string, string>(), sent, asked, versions: SilverMaking.Prompts.Select(prompt => PromptRow(prompt.Name, 1, off: true) with { PromptId = PromptTable.IdOf(prompt) }).ToList()));

        Assert.Equal((0, 0, "No Silver Chunk prompt is in use, so nothing is made."), (asked.Count, sent.Count, made.Message));
    }

    // Bronze's prompts run the same way: a later one is handed the chunks so far, and one that fails or can't be read leaves them as they were.
    [Theory]
    [InlineData("fact: Rex swims", "", "fact: Rex swims", "", "one that changes them")]
    [InlineData("NONE", "", "", "", "one that leaves none")]
    [InlineData("", "", "fact: Rex swam", "Second changed nothing: its reply could not be read", "an empty reply")]
    [InlineData("", "overloaded", "fact: Rex swam", "Second changed nothing: overloaded", "a call that failed")]
    public async Task ALaterBronzePromptReadsTheChunksSoFar(string reply, string failure, string chunks, string error, string equivalenceClass)
    {
        var given = new List<string>();
        ModelPrompt second = new("Second", "", JobModels.Chunk, "Words");

        var made = await BronzeSteps.RunAsync((prompt, said, _) => { given.Add(said); return Task.FromResult(prompt == second ? (reply, failure) : ("fact: Rex swam", "")); }, [TurnSummary.Instruction, second], "Rex swam", CancellationToken.None);

        Assert.True((chunks, error) == made, $"{equivalenceClass}: {made}");
        Assert.Equal(["Rex swam", "Rex swam\n\n<memories>\nfact: Rex swam\n</memories>"], given);
    }

    // What each Bronze prompt did, told by comparing what it was handed with what it gave back, each memory under one id to the key it is kept by.
    [Theory]
    [InlineData("fact: Rex swam\nfigurative: Rex is a fish", "Passed U1 U|1, Changed U2 U|2", "a kind alone put right")]
    [InlineData("figurative: Rex is a fish\nfact: Rex swam far", "Changed U2 U|1, Rewritten U1 U|2", "one reworded and the order turned round")]
    [InlineData("fact: Rex swam", "Passed U1 U|1, Dropped U2 -", "one taken out")]
    [InlineData("fact: Rex swam\nopinion: Rex is a fish\nfact: Rex is wet", "Passed U1 U|1, Passed U2 U|2, Added U3 U|3", "one added")]
    [InlineData("NONE", "Dropped U1 -, Dropped U2 -", "nothing left")]
    [InlineData("", "Unread  -", "a reply that could not be read")]
    public async Task ABronzePromptsStepsSayWhatItDid(string reply, string expected, string equivalenceClass)
    {
        ModelPrompt second = new("Second", "", JobModels.Chunk, "Words") { Key = "second-first", Place = 20, Version = 3 };
        var side = new BronzeSteps.Side("t-1", TranscriptLanes.UserSummaryAuthor, []);

        var made = await BronzeSteps.RunAsync((prompt, _, _) => Task.FromResult((prompt == second ? reply : "fact: Rex swam\nopinion: Rex is a fish", "")), [TurnSummary.Instruction, second], "said", CancellationToken.None, side);

        var steps = BronzeSteps.Keyed(side, made.Chunks);
        Assert.Equal(["Added U1", "Added U2"], steps.Take(2).Select(step => $"{step.Outcome} {step.MemoryId}"));
        Assert.Equal((expected, equivalenceClass), (string.Join(", ", steps.Skip(2).Select(step => $"{step.Outcome} {step.MemoryId} {(step.BronzeKeys.Count == 0 ? "-" : step.BronzeKeys[0].Replace("t-1|UserSummary", "U", StringComparison.Ordinal))}")), equivalenceClass));
        Assert.All(steps.Skip(2), step => Assert.Equal(("Bronze Chunk", "second-first", 20, 3, "t-1", true), (step.Tier, step.Prompt, step.Place, step.Version, step.TranscriptIds.Single(), step.Asked is not null)));
    }

    // A prompt added from the page or a chat goes last in its tier unless it is given a place, and one that names a size runs on that size.
    [Theory]
    [InlineData("""{"name":"Say Less","tier":"silver chunk","words":"Shorter."}""", "60 Every Memory in use", "nothing said of where")]
    [InlineData("""{"name":"Say Less","tier":"Silver Chunk","words":"Shorter.","position":35,"reads":"Refused Memories","inUse":false}""", "35 Refused Memories off", "its place and its use given")]
    [InlineData("""{"name":"Say Less","tier":"Silver Node","words":"Shorter."}""", "tier is one of", "a tier that doesn't run from the table")]
    [InlineData("""{"name":"Say Less","tier":"Silver Node","words":"Shorter."}""", "tier is one of", "a tier whose steps the code still names")]
    [InlineData("""{"name":"find","tier":"Silver Chunk","words":"Shorter."}""", "was first named Find", "a name taken, by what its rows are kept by")]
    [InlineData("""{"name":"Say Less","tier":"Silver Chunk"}""", "there are no words", "no words")]
    [InlineData("""{"name":"Say Less","tier":"Bronze Chunk","words":"Shorter.","size":"Large"}""", "size chosen for Real-Time Chunk", "a size where the tier has one")]
    public void APromptIsAddedToATier(string body, string expected, string equivalenceClass)
    {
        var (version, refusal) = PromptTable.Add(System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject(), [], DateTimeOffset.UnixEpoch);

        string said = version is null ? refusal! : $"{version.Position} {version.Reads} {(version.Off ? "off" : "in use")}";
        Assert.True(said.Contains(expected, StringComparison.Ordinal), $"{equivalenceClass}: {said}");
        if (version is { Off: false })
            Assert.Equal("Say Less", PromptTable.InUse(PromptTable.SilverChunk, [version with { Size = "Large" }])[^1].Name);
        Assert.Contains("only their words", PromptTable.Change(new System.Text.Json.Nodes.JsonObject { ["inUse"] = false }, PromptTable.Named("Group Words", [])!, [new("group-words", 1, DateTimeOffset.UnixEpoch, "deploy", "", "Words")], DateTimeOffset.UnixEpoch).Refusal, StringComparison.Ordinal);
        Assert.Equal(maas.Functions.EvaluationTools.EmbeddedCatalog().OfSize("Large")!.Model, JobModels.HeldModel(JobModels.AtSize("Large"), maas.Functions.EvaluationTools.EmbeddedCatalog()));
    }

    // One the Memory Rule Set doesn't draw yet can't be turned on, since recall uses nothing that isn't on it, and its words and its name can still be changed.
    [Fact]
    public void APromptNotDrawnStaysOff()
    {
        var tin = PromptTable.Named("Tin Node", [])!;
        var kept = tin with { Tier = tin.Tier with { Drawn = false } };
        PromptTable.Version[] saved = [new(PromptTable.IdOf(kept.Prompt), 1, kept.Written, "deploy", "", kept.Prompt.Words) { Off = true }];
        Assert.Contains("not drawn", PromptTable.Change(new() { ["inUse"] = true }, kept, saved, DateTimeOffset.UnixEpoch).Refusal, StringComparison.Ordinal);
        Assert.True(PromptTable.Change(new() { ["words"] = "Name less." }, kept, saved, DateTimeOffset.UnixEpoch).Version is { Off: true, Words: "Name less." });
    }

    // A tier with one prompt of its own can have it turned on and off, and nothing else of it set; one whose steps the code names can't.
    [Theory]
    [InlineData("Bronze Node", """{"inUse":true}""", "on", "its switch")]
    [InlineData("Tin Node", """{"inUse":true}""", "on", "one the Memory Rule Set draws now")]
    [InlineData("Bronze Node", """{"inUse":true,"position":20}""", "whether they are in use", "a place it doesn't have")]
    [InlineData("Group Words", """{"inUse":false}""", "only their words and their names", "a step the code names")]
    public void OnlyAPromptWithASwitchIsTurnedOn(string name, string body, string expected, string equivalenceClass)
    {
        var kept = PromptTable.Named(name, [])!;
        var (version, refusal) = PromptTable.Change(System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject(), kept, [new(PromptTable.IdOf(kept.Prompt), 1, kept.Written, "deploy", "", kept.Prompt.Words) { Off = !kept.InUse }], DateTimeOffset.UnixEpoch);

        Assert.True(version is null ? refusal!.Contains(expected, StringComparison.Ordinal) : expected == (version.Off ? "off" : "on") && PromptTable.InUse(kept.Tier, [version]).Count == 1, $"{equivalenceClass}: {refusal}");
        Assert.Empty(PromptTable.InUse(PromptTable.BronzeNode, []));
    }

    // A Bronze Node reply is read a line at a time: each thing once, a join only between two things it gave, and what it leaves out said with why; one that can't be read at all is never kept as nothing found.
    [Theory]
    [InlineData("fact: node | Rex | animal\nfact: node | Cedar Hill | place\nfact: edge | Rex | lives in | Cedar Hill", "rex:animal, cedar hill:place / fact rex lives in cedar hill / ", "two things and a join")]
    [InlineData("- fact: node | Rex | wizard\n* fact: node | rex | animal", "rex:other /  / ", "marks before a line, a type there isn't, and one thing named twice")]
    [InlineData("fact: node | Rex | animal\nplan: edge | Alex | may sell | Rex", "rex:animal /  / Alex is no node it gave", "a join with one end")]
    [InlineData("fact: node | Rex | animal\nfact: node | boat | object\nopinion: edge | rex | Not Likes | Boat\nopinion: edge | Rex | not likes | boat", "rex:animal, boat:object / opinion rex not likes boat / ", "one said not to be so, said twice in other letters")]
    [InlineData("fact: node | Rex | animal\nmaybe: edge | Rex | is | Rex\nfact: node", "rex:animal /  / it could not be read, it could not be read", "a way of saying there isn't, and a line cut short")]
    [InlineData("NONE", " /  / ", "nothing found")]
    [InlineData("Here are the things you talked about.", "unread", "no line to read")]
    [InlineData("", "unread", "no answer at all")]
    public void ABronzeNodeReplyIsReadLineByLine(string reply, string expected, string equivalenceClass)
    {
        var read = BronzeNodeMaking.Read([reply], KnownNodeTypes.BuiltWith);

        string said = read is null ? "unread" : string.Join(" / ", string.Join(", ", read.Nodes.Select(node => $"{node.NodeId}:{node.TypeId}")),
            string.Join(", ", read.Edges.Select(edge => $"{edge.Kind} {edge.SourceId} {(edge.Denied ? "not " : "")}{edge.Type} {edge.TargetId}")), string.Join(", ", read.Replies[0].Where(word => word.Outcome == PromptSteps.Dropped).Select(word => word.Why)));
        Assert.True(expected == said, $"{equivalenceClass}: {said}");
    }

    // A long side is asked in pieces, and a join may reach from one to a thing another gave; one piece unread loses the side, or half of it would look whole.
    [Fact]
    public void AJoinReachesAcrossThePiecesOfALongSide()
    {
        const string first = "fact: node | Rex | animal\nfact: edge | Rex | chewed | fence", second = "fact: node | fence | object";

        Assert.Equal((1, 0), BronzeNodeMaking.Read([first, second], KnownNodeTypes.BuiltWith) is { } read ? (read.Edges.Count, read.JoinsDropped) : default);
        Assert.Null(BronzeNodeMaking.Read([first, "I can't say."], KnownNodeTypes.BuiltWith));
    }

    // A node stands on the memories that say its name, or else on those that say the most of its words, since the prompt may name a thing in words nobody said.
    [Theory]
    [InlineData("picture", "0", "its name said")]
    [InlineData("hand picture", "0", "in no memory by that name, and one says both words")]
    [InlineData("glass hands", "0,2", "none says both, so each that says one, a plural as its singular")]
    [InlineData("Alex's kids", "3", "the speaker's own name counts for nothing")]
    [InlineData("Eve", "", "the one spoken to")]
    [InlineData("red tin cup", "", "no word long enough to go by")]
    [InlineData("Designing Oslo", "", "nothing of it in any memory")]
    public void ANodeStandsOnTheMemoriesThatSayTheMostOfIt(string name, string expected, string equivalenceClass)
    {
        string[] chunks = ["Alex wants a picture of the hand", "Alex likes tea", "Alex broke a glass", "Alex's kid is nine"];

        Assert.Equal((expected, equivalenceClass), (string.Join(",", BronzeNodeMaking.ChunksOf(name, chunks, "Alex Lee")), equivalenceClass));
    }

    // A step that never answered leaves the turns to the next run, nothing written and the mark where it stood; one memory's unreadable reply loses that memory alone, or it would hold back every turn after it.
    [Theory]
    [InlineData("Select Memories", "refused", true, -1, "the model did not answer")]
    [InlineData("Write Memory", "refused", true, -1, "one memory's call did not answer")]
    [InlineData("Select Memories", """{"memories":[{"about":"the la""", true, -1, "a reply cut short")]
    [InlineData("Check Claims", "refused", true, -1, "a check that did not answer")]
    [InlineData("Select Memories", "", false, -1, "no vector was had, so recall could never find them")]
    [InlineData("Write Memory the boat1", """{"memories":""", true, 2, "one unreadable reply, read when asked again")]
    [InlineData("Write Memory", """{"memories":""", true, 0, "every write unreadable")]
    [InlineData("Write Memory", """{"memories":[{"id":"M1","dropped":"joke"},{"id":"M2","dropped":"joke"}]}""", true, 0, "nothing worth writing")]
    public async Task AFailedReadIsMadeAgainByTheNextRun(string step, string reply, bool embeds, int written, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();

        var made = await MakeSilver(SilverMaker(reply.Length == 0 ? new Dictionary<string, string>() : new Dictionary<string, string> { [step] = reply }, sent, embeds: embeds));

        Assert.True((written < 0) == (made.Failure.Length > 0) && (written < 0) == made.Message.StartsWith(SilverMaking.FailedPrefix, StringComparison.Ordinal), $"{equivalenceClass}: {made}");
        Assert.Equal(written < 0 ? 0 : 1 + 2 * written, WhatWasMade(sent).Count);
        Assert.Equal(written >= 0, MarkIn(sent) is not null);
    }

    // A prompt changed on the page is the one the next making sends, with the person's name in its place, and the line in Logs says which version of each ran.
    [Fact]
    public async Task SilverIsMadeByTheWordsInForce()
    {
        var asked = new List<(string Step, string Prompt)>();
        var changed = new PromptTable.Version("find", 3, DateTimeOffset.UnixEpoch, "u1", "", $"Finds what {ModelPrompt.Person} said.");

        var made = await MakeSilver(SilverMaker(new Dictionary<string, string>(), [], asked, versions: [changed]));

        Assert.Equal("Finds what Alex Lee said.", PromptTable.InUse(PromptTable.SilverChunk, [changed])[0].For("Alex Lee").Words);
        Assert.Contains(asked, each => each.Step == "Select Memories");
        Assert.EndsWith("prompts Select Memories 3, Write Memory in the code, Check Details in the code, Check Claims in the code, Rewrite Memory in the code", made.Message);
    }

    // Nothing new to read costs one query and no model.
    [Fact]
    public async Task AQuietQuarterHourAsksNobody()
    {
        var asked = new List<(string Step, string Prompt)>();
        var queries = new List<string>();

        var made = await MakeSilver(SilverMaker(new Dictionary<string, string>(), [], asked, queries: queries, waiting: false));

        Assert.Equal((0, 0, 1), (made.TurnsRead, asked.Count, queries.Count));
    }

    // More than one read has room for waits for the next, in the order it landed; one turn longer than the room is still read, or it would stop those behind it.
    [Theory]
    [InlineData("10,10,10", 3)]              // all fit
    [InlineData("8000,8000", 2)]             // long ones, each side cut
    [InlineData("240001", 1)]                // one past the room, cut to a side's length
    public void AReadTakesTheTurnsItHasRoomFor(string lengths, int taken)
    {
        var ids = lengths.Split(',').Select((_, at) => $"t{at}").ToList();
        var rows = KustoTable.Read(Rows(lengths.Split(',').Select((length, at) => $"{{\"Row\":\"own\",\"TranscriptId\":\"t{at}\",\"Prompt\":\"{new string('a', int.Parse(length))}\"}}").ToArray()));
        var many = Enumerable.Range(0, 40).Select(at => $"m{at}").ToList();
        string side = new('a', SilverMaking.MostCharactersOfOneSide);
        var full = KustoTable.Read(Rows(many.Select(id => $"{{\"Row\":\"own\",\"TranscriptId\":\"{id}\",\"Prompt\":\"{side}\",\"Response\":\"{side}\"}}").ToArray()));

        Assert.Equal(taken, SilverMaking.Fitting(ids, rows).Count);
        Assert.Equal(many.Take(SilverMaking.MostCharacters / (2 * SilverMaking.MostCharactersOfOneSide)), SilverMaking.Fitting(many, full));
    }

    // The quarter hour's run makes each person's Silver and, while Gold is paused, asks for no subject to distill.
    [Fact]
    public async Task ARefineRunMakesSilverAndNoGoldWhileGoldIsPaused()
    {
        var queries = new List<string>();
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var tools = new maas.Functions.OperationalTools(SilverRows(queries), now: () => new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero), silver: SilverMaker(new Dictionary<string, string>(), sent));

        var answer = await tools.RefineChunksAsync(new System.Text.Json.Nodes.JsonObject(), CancellationToken.None);

        Assert.Equal("Refined: 2 turns read, 2 Silver written, Gold paused, 1 turns left", answer!["message"]!.GetValue<string>());
        Assert.Equal(2, MemoriesIn(sent).Count);
        Assert.DoesNotContain(ChunkDistilling.PicksQuery("u1", ChunkRefining.MostSubjectsPerRun), queries);
    }

    // A name Kusto keeps for itself, bound in a query, fails only when it runs; and every one of them asks whose turns they are.
    [Fact]
    public async Task TheSilverQueriesBindNoReservedNameAndNameThePerson()
    {
        var queries = new List<string>();

        await MakeSilver(SilverMaker(new Dictionary<string, string>(), [], queries: queries));

        Assert.Equal(6, queries.Count);
        Assert.All(queries.Append(SilverMaking.UnreadCountQuery("u1")), csl => Assert.Empty(KustoReservedWords.ReservedNamesBound(csl)));
        Assert.All(queries.Where(csl => csl != RecallRankSetting.SilverPaddingBefore.LiveQuery), csl => Assert.Contains("\"u1\"", csl, StringComparison.Ordinal));
    }

    // A thumb down takes the memory pressed and what says the same on its line, whatever its tier, and leaves the rest; taken back, it lets go of what went down with it. Nothing is written for words no memory says.
    [Theory]
    [InlineData("down", false, "The bronze node is a chunk.", "turned down by hand, Silver: nonsense>The bronze node is a chunk.|turned down by hand, Bronze: nonsense>Alex says the bronze node is a chunk|turned down by hand, Gold: nonsense>A bronze node is a chunk.", "one pressed in Silver, and the same said in Bronze and in Gold")]
    [InlineData("none", true, "The bronze node is a chunk.", "let back by hand, Silver>The bronze node is a chunk.|let back by hand, Bronze>Alex says the bronze node is a chunk", "the press taken back")]
    [InlineData("none", false, "The bronze node is a chunk.", "let back by hand, Silver>The bronze node is a chunk.|let back by hand, Bronze>Alex says the bronze node is a chunk|let back by hand, Gold>A bronze node is a chunk.", "taken back before the press had landed")]
    [InlineData("down", true, "The bronze node is a chunk.", "turned down by hand, Silver: nonsense>The bronze node is a chunk.|turned down by hand, Bronze: nonsense>Alex says the bronze node is a chunk", "why, given after the press")]
    [InlineData("down", false, "The shed is blue.", "", "words no memory says")]
    [InlineData("up", false, "The bronze node is a chunk.", "", "a thumb there is not")]
    [InlineData("down", false, "  ", "", "no words")]
    public async Task AThumbDownTakesWhatSaysTheSame(string thumb, bool landed, string memory, string written, string equivalenceClass)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var queries = new List<string>();
        static string Row(string tier, string chunk, double score, params string[] keys) => $$"""{"Tier":"{{tier}}","Chunk":"{{chunk}}","Keys":["{{string.Join("\",\"", keys)}}"],"TranscriptIds":["t1"],"Score":{{score.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}""";
        string pressed = Row("Silver", "The bronze node is a chunk.", 1, "t1|UserSummary|4", "t1|UserSummary|5"), bronze = Row("Bronze", "Alex says the bronze node is a chunk", 0.93, "t1|UserSummary|4");
        var tools = new maas.Functions.OperationalTools(
            (csl, _) =>
            {
                queries.Add(csl);
                return Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(memory != "The bronze node is a chunk." ? Rows()
                    : csl.StartsWith("let Thumbs", StringComparison.Ordinal) ? landed ? Rows(pressed, bronze) : Rows()
                    : csl.StartsWith("let Pressed", StringComparison.Ordinal) ? Rows(pressed, bronze, Row("Bronze", "Alex drew two boxes", 0.41, "t1|UserSummary|5"), Row("Gold", "A bronze node is a chunk.", 0.96, "t1|UserSummary|4"), Row("Gold", "Alex drew a diagram in December.", 0.5, "t1|UserSummary|5"))
                    : Rows(pressed)));
            },
            now: () => new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero), sendRecords: (_, _) => throw new InvalidOperationException("sent whole or not at all"),
            sendWhole: (records, _) => { sent.AddRange(records.Select(record => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(record)!)); return Task.FromResult(true); });

        var answer = await tools.SetMemoryThumbAsync(new System.Text.Json.Nodes.JsonObject
        {
            [maas.Functions.NameAskingUser.UserIdField] = "u1", [MemoryThumbs.MemoryField] = memory, [MemoryThumbs.ThumbField] = thumb, [MemoryThumbs.WhyField] = "nonsense",
        }, CancellationToken.None);

        string rows = string.Join("|", sent.Select(row => $"{row["Reason"]}>{row["Chunk"]}"));
        Assert.True(written == rows, $"{equivalenceClass}: {rows}");
        Assert.Equal(sent.Count, answer!["changed"]!.GetValue<int>());
        Assert.All(sent, row => Assert.Equal(("u1", "", SendEvent.SilverQuarantineKind, "[\"t1\"]"), (row["UserId"]!.GetValue<string>(), row["Subject"]!.GetValue<string>(), row[SendEvent.RecordKindField]!.GetValue<string>(), row["TranscriptIds"]!.ToJsonString())));
        Assert.All(queries, csl => { Assert.Empty(KustoReservedWords.ReservedNamesBound(csl)); Assert.Contains("UserId == \"u1\"", csl, StringComparison.Ordinal); });
    }

    // The list of what the person has turned down: what one press took stands together, purest first, with why it went whatever they typed; the newest press first, and nobody's where nobody is named.
    [Fact]
    public async Task WhatWasTurnedDownIsListedAPressAtATime()
    {
        var queries = new List<string>();
        static string Row(string tier, string chunk, string reason, int day) => $$"""{"Tier":"{{tier}}","Chunk":"{{chunk}}","Keys":["t{{day}}|UserSummary|4"],"Reason":"turned down by hand, {{tier}}{{reason}}","Pressed":"2026-12-0{{day}}T00:00:00Z"}""";
        var tools = new maas.Functions.OperationalTools((csl, _) =>
        {
            queries.Add(csl);
            return Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(Rows(Row("Bronze", "Alex says a boat is a coat", ": no: a coat is a coat", 2), Row("Gold", "A kite sings.", "", 3), Row("Silver", "A boat is a coat.", ": no: a coat is a coat", 2))));
        });

        var answer = await tools.ListMemoryThumbsAsync(new System.Text.Json.Nodes.JsonObject { [maas.Functions.NameAskingUser.UserIdField] = "u1" }, CancellationToken.None);
        var nobody = await tools.ListMemoryThumbsAsync(new System.Text.Json.Nodes.JsonObject(), CancellationToken.None);

        Assert.Equal("""{"presses":[{"pressed":"2026-12-03T00:00:00.0000000Z","why":"","memories":[{"tier":"Gold","memory":"A kite sings.","keys":["t3|UserSummary|4"]}]},{"pressed":"2026-12-02T00:00:00.0000000Z","why":"no: a coat is a coat","memories":[{"tier":"Silver","memory":"A boat is a coat.","keys":["t2|UserSummary|4"]},{"tier":"Bronze","memory":"Alex says a boat is a coat","keys":["t2|UserSummary|4"]}]}]}""", answer!.ToJsonString());
        Assert.Empty(nobody!["presses"]!.AsArray());
        string csl = Assert.Single(queries);
        Assert.Empty(KustoReservedWords.ReservedNamesBound(csl));
        Assert.Contains("UserId == \"u1\"", csl, StringComparison.Ordinal);
    }

    // A memory shown cut short is found by how it begins.
    [Fact]
    public void AMemoryCutShortIsFoundByHowItBegins()
    {
        Assert.Contains("startswith_cs \"The bronze node\"", MemoryThumbs.PressedQuery("u1", "The bronze node…", ""), StringComparison.Ordinal);
        Assert.EndsWith("| where Tier == \"Gold\"", MemoryThumbs.PressedQuery("u1", "The bronze node", "Gold"), StringComparison.Ordinal);
    }

    // The one line a memory stands on goes with it however it was worded, but only the line its Silver was made from: a turn chunked again may hold another thought there, and its own elsewhere.
    [Theory]
    [InlineData(ChunkTiers.Silver, 1, 0.4, 0.2, "Silver+Bronze 1", "its line, there before it")]
    [InlineData(ChunkTiers.Silver, 1, 0.4, 0.92, "Silver+Bronze 2", "both there before it, and the place it names is another thought's")]
    [InlineData(ChunkTiers.Silver, 3, 0.4, 0.2, "Silver", "chunked again, and nothing says the same")]
    [InlineData(ChunkTiers.Silver, 3, 0.4, 0.92, "Silver+Bronze 2", "chunked again: another thought in its place, and its own one place on")]
    [InlineData(ChunkTiers.Silver, 0, 0.4, 0.2, "Silver", "a line whose writing has no time")]
    [InlineData(ChunkTiers.Silver, 3, 0.9, 0.92, "Silver+Bronze 1+Bronze 2", "chunked again, and it still says the same")]
    [InlineData(ChunkTiers.Gold, 3, 0.4, 0.92, "Gold+Silver+Bronze 2", "a Gold pressed after the turn was chunked again")]
    [InlineData(ChunkTiers.Gold, 1, 0.4, 0.2, "Gold+Silver+Bronze 1", "a Gold pressed, its Silver's line there before it")]
    public void TheLineAMemoryStandsOnIsTheOneItWasMadeFrom(string pressed, int writtenOn, double score, double elsewhere, string taken, string equivalenceClass)
    {
        static DateTimeOffset? Day(int day) => day == 0 ? null : new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.Zero);
        var silver = new MemoryThumbs.Memory(ChunkTiers.Silver, "A boat leaks.", ["t1|UserSummary|1"], ["t1"], 1, Day(2));
        var gold = new MemoryThumbs.Memory(ChunkTiers.Gold, "The boat leaks.", ["t1|UserSummary|1"], ["t1"], 1);
        MemoryThumbs.Memory[] line = [silver, new(ChunkTiers.Bronze, "Alex mentions water coming in", ["t1|UserSummary|1"], ["t1"], score, Day(writtenOn)),
            new(ChunkTiers.Bronze, "Alex says the boat leaks", ["t1|UserSummary|2"], ["t1"], elsewhere, Day(writtenOn))];

        string took = string.Join("+", MemoryThumbs.Line([pressed == ChunkTiers.Gold ? gold : silver], line).Select(each => each.Tier == ChunkTiers.Bronze ? $"{each.Tier} {each.Keys[0][^1]}" : each.Tier));

        Assert.True(taken == took, $"{equivalenceClass}: {took}");
    }

    // Recall reads a turn's latest writing alone, so a joke filed later goes back with its whole turn, or every true thing said beside it would be forgotten.
    [Theory]
    [InlineData("", "figurative", 1, "fact")]          // filed as a joke, and the Silver standing on it ends
    [InlineData("opinion", "opinion", 0, "fact")] // taken back: the kind alone changes
    [InlineData("statement", "fact", 0, "joke")]  // taken back by the word shown, kept as the word its row holds
    public async Task AChunkFiledAsAJokeTakesItsWholeTurnWithIt(string kind, string filed, int silverEnded, string was)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        const string turn = "\"TranscriptId\":\"t1\",\"Author\":\"EveSummary\",\"Kind\":\"fact\",\"Created\":\"2026-12-01T00:00:00Z\"";
        var tools = new maas.Functions.OperationalTools(
            (csl, _) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(
                csl.StartsWith("let Read", StringComparison.Ordinal) ? Rows("{\"SilverId\":\"s1\",\"Subject\":\"cat\",\"Chunk\":\"The cat fired the mailman.\",\"BronzeKeys\":[\"t1|EveSummary|1\"],\"TranscriptIds\":[\"t1\"]}")
                : csl.Contains(EveTables.GoldChunks, StringComparison.Ordinal) ? Rows("{\"Subject\":\"cat\",\"Chunk\":\"The cat fires people.\"}")
                : csl.Contains("Embedding", StringComparison.Ordinal) ? Rows($"{{{turn.Replace("fact", was, StringComparison.Ordinal)},\"Position\":1,\"Chunk\":\"Eve says the cat fired the mailman\",\"Embedding\":[0.1000001,0.2]}}", $"{{{turn},\"Position\":2,\"Chunk\":\"Eve says the cat is nine\",\"Embedding\":[0.3,0.4]}}")
                : Rows())),
            now: () => new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero),
            sendRecords: (records, _) => { Take(records); return Task.CompletedTask; }, sendWhole: (records, _) => { Take(records); return Task.FromResult(true); });
        void Take(IReadOnlyList<byte[]> records) => sent.AddRange(records.Select(record => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(record)!));

        var answer = await tools.MarkJokesAsync(new System.Text.Json.Nodes.JsonObject
        {
            [maas.Functions.NameAskingUser.UserIdField] = "u1", [KeptJokes.KindField] = kind, [KeptJokes.KeysField] = new System.Text.Json.Nodes.JsonArray("t1|EveSummary|1", "t9|EveSummary|1"),
        }, CancellationToken.None);

        // Filed again is a writing of its own, so its rows are read in place of the old ones.
        Assert.All(sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.ChunkKind), row => Assert.Equal(Chunks.WriteAt(new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero)), row["Write"]!.GetValue<long>()));
        Assert.Equal([$"1:{filed}:[0.1,0.2]:u1", "2:fact:[0.3,0.4]:u1"], sent.Where(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.ChunkKind)
            .Select(row => $"{row["Position"]}:{row["Kind"]}:{row["Embedding"]!.ToJsonString()}:{row["UserId"]}"));
        Assert.Equal(silverEnded, sent.Count(row => row[SendEvent.RecordKindField]!.GetValue<string>() == SendEvent.SilverChunkKind && !row["IsCurrent"]!.GetValue<bool>()));
        Assert.Equal((2 + silverEnded, silverEnded, "t9|EveSummary|1"), (sent.Count, answer!["gold"]!.AsArray().Count, answer["notFound"]!.AsArray().Single()!.GetValue<string>()));
    }

    // Half a turn written hides its other half for good, so each turn goes in one piece; what did not go is named, and its Silver stands until it has.
    [Theory]
    [InlineData("fails", "t1", "t2,t3", 1, 0, "a send that fails stops the call, the turns before it whole")]
    [InlineData("too large", "t1,t3", "t2", 2, 1, "a turn no batch holds is passed over, and the rest are filed")]
    [InlineData("silver fails", "t1,t2,t3", "", 3, 0, "every turn is filed and the Silver is asked for again")]
    public async Task ATurnIsFiledWholeOrNotAtAll(string trouble, string filed, string notFiled, int turnsSent, int silverEnded, string equivalenceClass)
    {
        var sent = new List<string[]>();
        IEnumerable<string> Turn(int turn) => Enumerable.Range(1, 2).Select(position =>
            $"{{\"TranscriptId\":\"t{turn}\",\"Author\":\"EveSummary\",\"Kind\":\"fact\",\"Created\":\"2026-12-01T00:00:00Z\",\"Position\":{position},\"Chunk\":\"c\",\"Embedding\":[0.1]}}");
        string Silver(int turn) => $"{{\"SilverId\":\"s{turn}\",\"Subject\":\"cat\",\"Chunk\":\"silver {turn}\",\"BronzeKeys\":[\"t{turn}|EveSummary|1\"],\"TranscriptIds\":[\"t{turn}\"]}}";
        var tools = new maas.Functions.OperationalTools(
            (csl, _) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(
                csl.StartsWith("let Read", StringComparison.Ordinal) ? Rows(Silver(2), Silver(3))
                : csl.Contains(EveTables.GoldChunks, StringComparison.Ordinal) ? Rows()
                : csl.Contains("Embedding", StringComparison.Ordinal) ? Rows([.. Turn(1), .. Turn(2), .. Turn(3)])
                : Rows())),
            sendRecords: (_, _) => trouble == "silver fails" ? throw new InvalidOperationException("the hub is busy") : Task.CompletedTask,
            sendWhole: (records, _) =>
            {
                var rows = records.Select(record => System.Text.Json.Nodes.JsonNode.Parse(record)!["TranscriptId"]!.GetValue<string>()).ToArray();
                if (rows[0] == "t2" && trouble == "fails")
                    throw new InvalidOperationException("the hub is busy");
                if (rows[0] == "t2" && trouble == "too large")
                    return Task.FromResult(false);
                sent.Add(rows);
                return Task.FromResult(true);
            });

        var answer = await tools.MarkJokesAsync(new System.Text.Json.Nodes.JsonObject
        {
            [maas.Functions.NameAskingUser.UserIdField] = "u1", [KeptJokes.KeysField] = new System.Text.Json.Nodes.JsonArray("t1|EveSummary|1", "t2|EveSummary|1", "t3|EveSummary|1"),
        }, CancellationToken.None);

        Assert.True(sent.Count == turnsSent && sent.All(rows => rows.Length == 2 && rows[0] == rows[1]), equivalenceClass);
        Assert.Equal(filed, string.Join(",", answer!["filedTurns"]!.AsArray().Select(turn => turn!.GetValue<string>())));
        Assert.Equal(notFiled, string.Join(",", answer["notFiledTurns"]!.AsArray().Select(turn => turn!["turn"]!.GetValue<string>())));
        Assert.Equal(silverEnded, answer["endedSilver"]!.AsArray().Count);
        Assert.Equal(trouble != "too large", answer["message"]!.GetValue<string>().Contains("Ask again", StringComparison.Ordinal));
    }

    // The batch a turn goes in is given up the moment it is full, so what no batch holds is never sent in part.
    [Theory]
    [InlineData(3, true)]  // the batch holds them all
    [InlineData(2, false)] // the last one doesn't fit
    public void ABatchHoldsAllOrIsNotSent(int room, bool holds)
    {
        var held = new List<global::Azure.Messaging.EventHubs.EventData>();
        var batch = global::Azure.Messaging.EventHubs.EventHubsModelFactory.EventDataBatch(1000, held, tryAddCallback: _ => held.Count < room);

        Assert.Equal(holds, SendEvent.HoldsAll(batch, [[1], [2], [3]]));
    }

    // Nothing is written for a call that names no chunk, a kind there is not, or more turns than one call holds.
    [Theory]
    [InlineData(0, "joke")]   // no chunk
    [InlineData(1, "gossip")] // no such kind
    [InlineData(41, "joke")]  // more turns than a call holds
    public async Task AWrongAskFilesNothing(int turns, string kind)
    {
        var tools = new maas.Functions.OperationalTools((_, _) => throw new InvalidOperationException("nothing is read"), sendRecords: (_, _) => throw new InvalidOperationException("nothing is written"));

        var answer = await tools.MarkJokesAsync(new System.Text.Json.Nodes.JsonObject
        {
            [maas.Functions.NameAskingUser.UserIdField] = "u1", [KeptJokes.KindField] = kind,
            [KeptJokes.KeysField] = new System.Text.Json.Nodes.JsonArray(Enumerable.Range(0, turns).Select(turn => (System.Text.Json.Nodes.JsonNode)$"t{turn}|EveSummary|1").ToArray()),
        }, CancellationToken.None);

        Assert.EndsWith("nothing is changed.", answer!["message"]!.GetValue<string>());
    }

    // A long sentence is cut to the words around the one judged, which stays in it whole, and a word inside another is not it.
    [Fact]
    public void ALongSayingIsCutAroundItsWord()
    {
        string lengthy = string.Concat(Enumerable.Repeat("very ", 100)) + "light rain " + string.Concat(Enumerable.Repeat("again ", 100));

        string said = NodeJudging.Saying(lengthy, "light");

        Assert.Contains(" light rain ", said, StringComparison.Ordinal);
        Assert.True(said.Length <= 240, said);
        Assert.Empty(NodeJudging.Saying("Lightning struck.", "light"));
    }

    // An answer taken back makes no Silver, and what the person said once with it is read once; the mark still moves past it, or every call would stop there.
    [Theory]
    [InlineData(true, "The reader is blocked.")]  // both turns are read together
    [InlineData(false, null)]                      // the replaced turn alone, its better answer read past the newest: nothing is asked and the mark is all that is written
    public async Task AnAnswerTakenBackMakesNoSilver(bool both, string? silver)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var prompts = new List<string>();
        static string Chunk(string turn, string author, string said, string chunk) => $$"""{"TranscriptId":"{{turn}}","Author":"{{author}}","Position":0,"Kind":"fact","Chunk":"{{chunk}}","Created":"{{said}}"}""";
        static string Turn(string row, string turn, string exchange, string said, string response) => $$"""{"Row":"{{row}}","TranscriptId":"{{turn}}","ExchangeId":"{{exchange}}","Timestamp":"{{said}}","Prompt":"Is the reader awake?","Response":"{{response}}"}""";
        const string first = "2026-12-24T22:48:11Z", second = "2026-12-24T22:48:22Z";
        var bronze = new List<string> { Chunk("t1", "UserSummary", first, "Alex asked of the reader."), Chunk("t1", "EveSummary", first, "The reader is awake.") };
        if (both)
            bronze.Add(Chunk("t2", "EveSummary", second, "The reader is blocked."));
        var tools = new maas.Functions.OperationalTools((csl, _) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(
                csl.StartsWith("let Since", StringComparison.Ordinal) ? Rows(bronze.ToArray())
                : csl.StartsWith("let Own", StringComparison.Ordinal) ? Rows(Turn("own", "t1", "e1", first, ""), Turn("own", "t2", "e2", second, ""),
                    Turn("turn", "", "e1", first, "I just woke the reader."), Turn("turn", "", "e2", second, "I tried to wake the reader, and it is blocked."))
                : Rows())),
            now: () => new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero),
            sendRecords: (records, _) => { sent.AddRange(records.Select(record => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(record)!)); return Task.CompletedTask; },
            rechunk: (_, _, prompt, _) => { prompts.Add(prompt); return Task.FromResult(("""{"facts":[{"subject":"reader","fact":"The reader is blocked.","kind":"fact","lasting":false,"chunks":[1]}]}""", string.Empty)); });

        var answer = await tools.RechunkChunksAsync(new System.Text.Json.Nodes.JsonObject { [maas.Functions.NameAskingUser.UserIdField] = "u1" }, CancellationToken.None);

        Assert.Equal(both ? 1 : 0, prompts.Count);
        Assert.All(prompts, prompt => Assert.DoesNotContain("I just woke", prompt));
        Assert.Equal(silver is null ? [] : new[] { silver }, sent.Where(record => record["Chunk"]?.ToString().Length > 0).Select(record => record["Chunk"]!.ToString()));
        var mark = Assert.Single(sent, record => record["SilverId"]?.ToString() == ChunkRechunking.ReadThroughId);
        Assert.StartsWith(both ? "2026-12-24T22:48:22" : "2026-12-24T22:48:11", mark["ValidFrom"]!.ToString());
        Assert.NotNull(answer!["silver"]);
        Assert.Contains("2 left out, their answer taken back", answer["message"]!.ToString());
    }

    // A subject whose Silver makes no Gold leaves a row of no words, so it waits for new Silver; without it the same five barren subjects took every
    // place of every run. A failed call leaves none, since it is worth asking again, and neither does a word no Silver holds.
    [Theory]
    [InlineData(2, """{"facts":[{"fact":"Rex is a beagle.","statements":[1]}]}""", "", "", "[\"t1\",\"t2\"]")]                      // asked, and nothing passed
    [InlineData(1, "", "", "", "[\"t1\"]")]                                                                                       // too little behind it to ask
    [InlineData(2, """{"facts":[{"fact":"Rex is a beagle.","statements":[1,2]}]}""", "", "Rex is a beagle.", "[\"t1\",\"t2\"]")]   // Gold made, and no mark beside it
    [InlineData(2, "", "Anthropic answered 529", null, null)]                                                                     // the call failed
    [InlineData(0, "", "", null, null)]                                                                                           // no Silver at all
    public async Task ASubjectThatMakesNoGoldIsMarkedDistilled(int facts, string reply, string error, string? chunk, string? turns)
    {
        var sent = new List<System.Text.Json.Nodes.JsonObject>();
        var silver = Enumerable.Range(1, facts).Select(number => $$"""{"SilverId":"s{{number}}","Kind":"fact","Chunk":"Rex is a beagle.","ValidFrom":"2026-12-0{{number}}T00:00:00Z","BronzeKeys":["t{{number}}|UserSummary|0"],"TranscriptIds":["t{{number}}"]}""").ToArray();
        var tools = new maas.Functions.OperationalTools((_, _) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(Rows(silver))),
            now: () => new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero),
            sendRecords: (records, _) => { sent.AddRange(records.Select(record => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(record)!)); return Task.CompletedTask; },
            distill: (_, _, _, _) => Task.FromResult((reply, error)));

        await tools.DistillChunksAsync(new System.Text.Json.Nodes.JsonObject { [maas.Functions.NameAskingUser.UserIdField] = "u1", [ChunkDistilling.SubjectField] = "Rex" }, CancellationToken.None);

        Assert.Equal(chunk is null ? 0 : 1, sent.Count);
        Assert.All(sent, row => Assert.Equal(("rex", chunk, turns), (row["Subject"]!.GetValue<string>(), row["Chunk"]!.GetValue<string>(), row["TranscriptIds"]!.ToJsonString())));
        Assert.All(sent, row => Assert.Equal(chunk!.Length > 0 ? "[\"s1\",\"s2\"]" : "[]", row["SilverIds"]!.ToJsonString()));
        Assert.Equal(2, ChunkDistilling.CurrentQuery.Split("| where isnotempty(Chunk)").Length - 1);
    }

    // A chat that sends back only the Silver ids a Gold row gave is answered with that Silver, not with a page of memories.
    [Fact]
    public async Task SilverIdsAloneReadTheirSilver()
    {
        var asked = new List<string>();
        var tools = new maas.Functions.OperationalTools((csl, _) =>
        {
            asked.Add(csl);
            return Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(Rows("{\"Subject\":\"rex\",\"Kind\":\"fact\",\"Chunk\":\"Rex is a beagle.\"}")));
        });

        var answer = await tools.GetChunksAsync(new System.Text.Json.Nodes.JsonObject { [maas.Functions.NameAskingUser.UserIdField] = "u1", ["sourceSilverIds"] = new System.Text.Json.Nodes.JsonArray("s1") }, CancellationToken.None);

        Assert.Equal([ChunkTiers.SourceSilverQuery(["s1"], [], "u1")], asked);
        Assert.Equal("Rex is a beagle.", answer!["silver"]![0]!["Chunk"]!.GetValue<string>());
    }

    // Rows as Data Explorer's reply carries them, a column for every name any row holds.
    private static string Rows(params string[] rows)
    {
        var read = rows.Select(row => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(row)!).ToList();
        var names = read.SelectMany(row => row.Select(cell => cell.Key)).Distinct().ToList();
        return new System.Text.Json.Nodes.JsonObject
        {
            ["Tables"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
            {
                ["TableKind"] = "PrimaryResult",
                ["Columns"] = new System.Text.Json.Nodes.JsonArray(names.Select(name => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonObject { ["ColumnName"] = name }).ToArray()),
                ["Rows"] = new System.Text.Json.Nodes.JsonArray(read.Select(row => (System.Text.Json.Nodes.JsonNode)new System.Text.Json.Nodes.JsonArray(names.Select(name => row[name]?.DeepClone()).ToArray())).ToArray()),
            }),
        }.ToJsonString();
    }

    // By default Haiku sees only the turns said before a chunk's own, two at most; Silver Padding After adds the turns after it, shown as turns
    // after; and a call marks the newest Bronze it read so the next starts after it, even when every chunk was worth nothing alone.
    [Fact]
    public void ReChunkReadsTheTurnsBeforeEachChunkAndMarksHowFarItRead()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var chunks = new List<ChunkRechunking.Bronze>
        {
            new("t2", TranscriptLanes.UserSummaryAuthor, 0, "fact", "She loves the snow.", day.AddDays(2), []),
            new("t9", TranscriptLanes.UserSummaryAuthor, 0, "fact", "Okay.", day.AddDays(9), []),  // a turn Transcripts does not name: its chunk's Created stands in
        };
        var turns = new List<ChunkRechunking.PriorTurn>
        {
            new("a", "a", day), new("b", "b", day.AddDays(1)), new("c", "c", day.AddDays(1).AddHours(1)), new("d", "d", day.AddDays(3)),
            new("own", "own", day.AddDays(2).AddSeconds(1), "e2"),  // the chunk's own exchange, its row written a moment later, is neither before nor after it
        };

        var given = ChunkRechunking.WithTurnsAround(chunks, new Dictionary<string, ChunkRechunking.OwnTurn> { ["t2"] = new(day.AddDays(2), "e2") }, turns);
        var padded = ChunkRechunking.WithTurnsAround(chunks, new Dictionary<string, ChunkRechunking.OwnTurn> { ["t2"] = new(day.AddDays(2), "e2") }, turns, before: 1, after: 1);
        var mark = ChunkRechunking.ReadThrough("u1", chunks, day.AddDays(10), "a-model");

        Assert.Equal(["b", "c"], given[0].Before.Select(turn => turn.Prompt));
        Assert.Equal(["own", "d"], given[1].Before.Select(turn => turn.Prompt));
        Assert.Equal(("own", null as string), (given[0].Own?.Prompt, given[1].Own?.Prompt));
        Assert.Contains("   Its own words: person: own | eve: own\n1. [person", ChunkRechunking.Prompt(given));
        Assert.Empty(given[0].After);
        Assert.Equal(["c"], padded[0].Before.Select(turn => turn.Prompt));
        Assert.Equal(["d"], padded[0].After.Select(turn => turn.Prompt));
        Assert.Contains("   Turn after, 2026-12-04: person: d | eve: d\n", ChunkRechunking.Prompt(padded));
        Assert.DoesNotContain("Timestamp > Newest", ChunkRechunking.TurnsQuery("u1", ["t2"]));
        Assert.Contains("Timestamp > Newest | top 1 by Timestamp asc", ChunkRechunking.TurnsQuery("u1", ["t2"], 2, 1));
        Assert.Equal((ChunkRechunking.ReadThroughId, "", day.AddDays(9), false), (mark.SilverId, mark.Subject, mark.ValidFrom, mark.IsCurrent));
        // An earlier reading's mark is no fact either.
        Assert.StartsWith(ChunkRechunking.ReadThroughPrefix, ChunkRechunking.ReadThroughId, StringComparison.Ordinal);
        Assert.Contains($"SilverId !startswith '{ChunkRechunking.ReadThroughPrefix}'", ChunkRechunking.CurrentRows);
        string bronze = ChunkRechunking.BronzeQuery("u1");
        Assert.Contains($"| where Through <= {ChunkRechunking.MostChunksPerCall} or Through == Held | take {ChunkRechunking.MostTurnsPerCall} | project Created;", bronze);
        Assert.Empty(KustoReservedWords.ReservedNamesBound(bronze));
    }

    // Six turns of 120 chunks cut the reply off at MaxTokens, nothing was written, and every run after read the same turns again and stopped there: a
    // turn's chunks are asked in parts, a part cut off again in halves, and only an error or one chunk's own cut-off reply fails the call.
    [Theory]
    [InlineData(30, 40, 1, true)]     // fits one call
    [InlineData(100, 40, 3, true)]    // one long turn, asked in parts of forty
    [InlineData(40, 20, 3, true)]     // forty that ran too long, asked again in halves
    [InlineData(2, 0, 2, false)]      // a chunk whose own reply is cut off
    public async Task ALongTurnIsAskedInPartsUntilEachReplyIsWhole(int count, int mostAnswered, int answers, bool made)
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var chunks = Enumerable.Range(0, count).Select(index => new ChunkRechunking.Bronze("t1", TranscriptLanes.UserSummaryAuthor, index, "fact", "Rex loves snow.", day, [])).ToList();
        int asked = 0;
        Task<(string, string)> Ask(string instruction, string prompt, CancellationToken token)
        {
            int given = prompt.Split("[person, fact").Length - 1;
            Interlocked.Increment(ref asked);
            string facts = string.Join(",", Enumerable.Range(1, given).Select(number => $"{{\"subject\":\"Rex\",\"fact\":\"Rex loves snow.\",\"kind\":\"fact\",\"lasting\":true,\"chunks\":[{number}]}}"));
            return Task.FromResult((given <= mostAnswered ? "{\"facts\":[" + facts + "]}" : "{\"facts\":[" + facts + ",{\"subj", string.Empty));
        }

        var (outcome, error) = await ChunkRechunking.AskInPartsAsync("u1", chunks, day, "a-model", Ask, CancellationToken.None);

        Assert.Equal(made, outcome is not null);
        Assert.Equal(made, error.Length == 0);
        if (made)
        {
            Assert.Equal(answers, asked);
            Assert.Equal(count, Assert.Single(outcome!.Rows).Count);  // one fact, every part's chunks behind it
        }
    }

    // One part that fails fails the whole call, so the read-through mark never passes chunks no reply covered.
    [Fact]
    public async Task APartThatFailsFailsTheWholeCall()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var chunks = Enumerable.Range(0, 80).Select(index => new ChunkRechunking.Bronze("t1", TranscriptLanes.UserSummaryAuthor, index, "fact", $"Chunk {index}.", day, [])).ToList();

        var (outcome, error) = await ChunkRechunking.AskInPartsAsync("u1", chunks, day, "a-model",
            (_, prompt, _) => Task.FromResult(prompt.Contains("Chunk 79.", StringComparison.Ordinal) ? (string.Empty, "overloaded") : ("{\"facts\":[]}", string.Empty)), CancellationToken.None);

        Assert.Null(outcome);
        Assert.Equal("overloaded", error);
    }

    // A reply cut off just after a fact's own closing brace looks finished to the eye, and read as an answer its chunks would pass as worth nothing.
    [Theory]
    [InlineData("{\"facts\":[]}", true)]                              // nothing worth keeping, said in full
    [InlineData("```json\n{\"facts\":[]}\n```", true)]                // wrapped in a code fence
    [InlineData("{\"facts\":[{\"subject\":\"Rex\",\"chunks\":[1]}", false)] // cut off after a whole fact
    [InlineData("", false)]                                            // no reply
    public void AReplyIsWholeOnlyWhenItsJsonCloses(string reply, bool whole)
        => Assert.Equal(whole, ChunkRechunking.IsWhole(reply));

    // Haiku wrote "wrong" twice in one reply, and the whole quarter hour's refine_chunks failed on it with nothing written.
    [Theory]
    [InlineData("""{"wrong":[{"chunk":1,"fact":"A."}],"wrong":[{"chunk":2,"fact":"B."}],"facts":[]}""", "1,2", "")]                                            // two lists are one
    [InlineData("""{"wrong":[{"chunk":1,"fact":"A."}],"facts":[],"wrong":[]}""", "1", "")]                                                                      // an empty second list takes nothing away
    [InlineData("""{"wrong":[],"facts":[{"fact":"C.","kind":"plan","kind":"fact","chunks":[1],"chunks":[3]}]}""", "", "C. fact 1 3")]                           // inside a fact, its lists joined and its last word standing
    public void AReplyThatNamesAThingTwiceIsReadWhole(string reply, string wrong, string facts)
    {
        Assert.True(ChunkRechunking.IsWhole(reply));
        Assert.Equal(wrong, string.Join(",", ChunkRechunking.ParseWrong(reply).Select(misreading => misreading.Chunk)));
        Assert.Equal(facts, string.Join(",", ChunkRechunking.Parse(reply).Select(fact => $"{fact.Fact} {fact.Kind} {string.Join(" ", fact.Chunks)}")));
    }

    // Plain facts were refused as two sentences for the full stop in "Mr.": an abbreviation's or an initial's stop ends no sentence.
    [Theory]
    [InlineData("Mr. Lee got the keys in December 2016.", 1)]           // a title
    [InlineData("Mr. J. Lee lives near Mt. Vernon.", 1)]                 // an initial and a place
    [InlineData("Rex is a beagle. Rex was born in March.", 2)]          // two facts
    [InlineData("Rex stays; Fido goes.", 2)]                            // two facts joined by a semicolon
    public void AnAbbreviationEndsNoSentence(string fact, int sentences)
        => Assert.Equal(sentences, ChunkRechunking.Sentences(fact));

    // get_chunks counts the turns beside the tiers, each turn once by its ExchangeId.
    [Fact]
    public void TheChunkCountsStartTheFunnelWithTranscripts()
    {
        string query = ChunkTiers.CountQuery();

        Assert.StartsWith("let ChunkRows = union isfuzzy=true", query);
        Assert.Contains($"(ChunkRows | where Kind != '{ChunkTiers.Quarantined}' | summarize Chunks = count() by Tier)", query);
        Assert.Contains($"{EveTables.Transcripts} | where Role != '{TranscriptRoles.Feedback}' | summarize Chunks = count_distinct(ExchangeId) | extend Tier = '{ChunkTiers.Transcripts}'", query);
    }

    // A benchmark's made-up history is kept under a user of its own, so a page and its counts that name nobody pass it off as the person's memory.
    [Fact]
    public void TheChunksPageReadsOnePersonsAlone()
    {
        string only = "| where UserId == \"alex-1\"";

        // Bronze, read twice to find each turn's last writing, Silver, its quarantine and Gold, each narrowed before it is joined to the rest.
        Assert.Equal(5, ChunkTiers.PageQuery(0, 50, "", ChunkTiers.Everyone, "", "alex-1").Split(only).Length - 1);
        Assert.Equal(5, ChunkTiers.CountQuery("alex-1").Split(only).Length - 1);
        Assert.Contains(TranscriptUser.Is("\"alex-1\""), ChunkTiers.CountQuery("alex-1"));
        Assert.Contains(only, ChunkTiers.PageQuery(0, 50, "", ChunkTiers.Gold, "", "alex-1"));
    }

    // The Chunks page's Sources and Transcript Range read the same columns from every tier, so a tier that left one out would show blank, not fail.
    [Fact]
    public void EveryChunkTierGivesItsSourcesAndTurnRange()
    {
        string query = ChunkTiers.PageQuery(0, 50, "", ChunkTiers.Everyone);

        foreach (string column in new[] { "SourceBronze", "SourceTurns", "FirstTurn", "LastTurn", "SourceKeys", "SourceTurnIds", "Reason" })
        {
            Assert.Contains(column, OperationalAnswer.ChunkColumns);
            Assert.Equal(column == "Reason" ? 3 : 4, query.Split($"{column} = ").Length - 1);
        }
    }

    // Silver once named the person for every row, eve's words among them, since it gave whose memory a row is as who said it; every tier made from
    // Bronze now reads the author in its own keys. The answers themselves need Data Explorer, so this holds the one expression and where it stands.
    [Fact]
    public void EveryTierMadeFromBronzeSaysWhoseWordsItsKeysHold()
    {
        string[] rows = ChunkTiers.PageQuery(0, 50, "", ChunkTiers.Everyone).Split('\n').Where(line => line.Contains($"Tier = '{ChunkTiers.Silver}',") || line.Contains($"Tier = '{ChunkTiers.Gold}',")).ToArray();
        string who = ChunkTiers.KeysWho("BronzeKeys");

        Assert.Equal(3, rows.Length);
        Assert.All(rows, row => Assert.Contains($"Who = {(row.Contains("SourceKeys = ChunkKeys") ? ChunkTiers.KeysWho("ChunkKeys") : who)}, ", row));
        Assert.Contains($"countof(tostring(BronzeKeys), '|{TranscriptLanes.EveSummaryAuthor}|') == array_length(BronzeKeys), 'eve'", who);
        Assert.EndsWith($"'|{TranscriptLanes.TurnSummaryAuthor}|', 'both', UserId)", who);
    }

    // A Gold page counts the Silver behind each row and sorts by any tier's count; no other tier has Silver behind it to sort by.
    [Theory]
    [InlineData(ChunkTiers.Gold, ChunkTiers.MostSilver, "SourceSilver desc, LastTurn desc")]
    [InlineData(ChunkTiers.Gold, ChunkTiers.MostBronze, "SourceBronze desc, LastTurn desc")]
    [InlineData(ChunkTiers.Silver, ChunkTiers.MostSaid, "SourceTurns desc, LastTurn desc")]
    [InlineData(ChunkTiers.Silver, ChunkTiers.MostSilver, "| order by LastTurn desc")]
    [InlineData(ChunkTiers.Gold, "", "| order by LastTurn desc")]
    public void AMemoryPageSortsByWhatIsBehindEachRow(string tier, string sort, string order)
    {
        string page = ChunkTiers.PageQuery(0, 50, "", tier, sort);

        Assert.Contains(order, page);
        Assert.Equal(tier == ChunkTiers.Gold, page.Contains("SourceSilver = coalesce(array_length(SilverIds), SourceSilver, 0)"));
        Assert.Contains("SourceSilver", OperationalAnswer.ChunkColumns);
    }

    // Re-Chunk alone says whether a fact lasts, so a Silver row says it and the other tiers leave it blank rather than guess.
    [Fact]
    public void OnlyASilverRowSaysWhetherItsFactLasts()
    {
        string query = ChunkTiers.PageQuery(0, 50, "", ChunkTiers.Everyone);
        string silver = query.Split('\n').Single(line => line.Contains("Lasting = "));

        Assert.StartsWith($"({ChunkRechunking.CurrentRows} |", silver);
        Assert.Contains("Lasting", OperationalAnswer.ChunkColumns);
    }

    // Re-Chunk's quarantine is shown in the Silver tier as it lands: each subject's latest run only, marked Quarantined with its Reason, and never counted as Silver, as TheChunkCountsStartTheFunnelWithTranscripts checks.
    [Fact]
    public void TheSilverTierShowsEachSubjectsLatestQuarantine()
    {
        string page = ChunkTiers.PageQuery(0, 50, "", ChunkTiers.Silver);

        Assert.Contains($"({ChunkTiers.CurrentQuarantine} | project Tier = '{ChunkTiers.Silver}', Who = {ChunkTiers.KeysWho("BronzeKeys")}, Kind = '{ChunkTiers.Quarantined}'", page);
        Assert.Contains("summarize Rechunked = max(Rechunked) by UserId, Subject) on UserId, Subject, Rechunked", ChunkTiers.CurrentQuarantine);
        // A misread chunk read again and borne out was listed as wrong for good, since the row that says so names no subject to be newest by.
        Assert.Contains($"leftanti ({ChunkRechunking.BorneOutRows} | project UserId, Key, ChunkText)", ChunkTiers.CurrentQuarantine);
        Assert.EndsWith("| project UserId, Subject, Chunk) on UserId, Subject, Chunk", ChunkTiers.CurrentQuarantine);
    }

    // Pressing Sources sends back the lists a row gave, so they must arrive as arrays, not as the JSON text Data Explorer wrote them as.
    [Fact]
    public void AChunkRowGivesItsSourcesAsLists()
    {
        var rows = KustoTable.Read("""[{"TableKind":"PrimaryResult","Columns":[{"ColumnName":"Chunk","ColumnType":"string"},{"ColumnName":"SourceKeys","ColumnType":"dynamic"},{"ColumnName":"SourceTurnIds","ColumnType":"dynamic"}],"Rows":[["A test chunk",["t1|Person|0","t2|Person|1"],["t1","t2"]]]}]""");

        var row = (JsonObject)OperationalAnswer.Rows(rows, 0, ["Chunk", "SourceKeys", "SourceTurnIds"], [], OperationalAnswer.ChunkListColumns)["rows"]![0]!;

        Assert.Equal(new[] { "t1|Person|0", "t2|Person|1" }, ((JsonArray)row["SourceKeys"]!).Select(key => (string)key!));
        Assert.Equal(new[] { "t1", "t2" }, OperationalAnswer.Strings(new JsonObject { ["sourceTurnIds"] = row["SourceTurnIds"]!.DeepClone() }, "sourceTurnIds"));
    }

    // A row's sources are read only for what it names: nothing named asks nothing, and a key's text reaches the query quoted, never as KQL.
    [Theory]
    [InlineData(new string[0], false)] // a Silver row: no Bronze keys
    [InlineData(new[] { "no separator" }, false)] // not a key ChunkDistilling wrote
    [InlineData(new[] { "t1|Person|0" }, true)] // one key
    public void ASourcesPressReadsOnlyTheKeysItNames(string[] keys, bool asks)
    {
        string? query = ChunkTiers.SourceChunksQuery(keys);

        Assert.Equal(asks, query is not null);
        if (query is not null)
            Assert.Contains(KustoText.Quote(keys[0]), query);
    }

    // The turns behind a row are only the person asking's, as get_transcripts reads only theirs, and at most MostSourcesShown of them.
    [Fact]
    public void ASourcesPressReadsOnlyTheAskersTurnsAndNoMoreThanItShows()
    {
        var ids = Enumerable.Range(0, ChunkTiers.MostSourcesShown + 5).Select(index => $"turn{index}").ToList();

        string query = ChunkTiers.SourceTurnsQuery(ids, "person-a")!;

        Assert.Contains(TranscriptUser.Is(KustoText.Quote("person-a")), query);
        Assert.Contains(KustoText.Quote($"turn{ChunkTiers.MostSourcesShown - 1}"), query);
        Assert.DoesNotContain(KustoText.Quote($"turn{ChunkTiers.MostSourcesShown}"), query);
        Assert.Null(ChunkTiers.SourceTurnsQuery([], "person-a"));
    }

    // The hourly trigger keeps the start it has, so a redeploy does not move it, and a new one starts on the next whole hour.
    [Theory]
    [InlineData(null, "2026-12-09T21:14:30Z", "2026-12-09T22:00:00Z")] // a new trigger: the next whole hour
    [InlineData("2026-12-01T03:00:00Z", "2026-12-09T21:14:30Z", "2026-12-01T03:00:00Z")] // an existing start is kept
    public void AnHourlyTriggerStartsOnTheNextWholeHour(string? existingStart, string now, string expected)
    {
        var existing = existingStart is null ? null : new DataFactoryTrigger("Started", "ScheduleTrigger", "Hour", 1, "UTC", existingStart, null);

        Assert.Equal(expected, DataFactoryTriggerRules.HourlyStartTime(existing, DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));
    }

    // ---- helpers -----------------------------------------------------------------------------------

    // One costs activity by name, looking inside each check's two outcomes too.
    private static JsonElement CostsActivity(JsonDocument document, string name)
    {
        static IEnumerable<JsonElement> All(JsonElement activities)
        {
            foreach (var activity in activities.EnumerateArray())
            {
                yield return activity;

                if (!activity.TryGetProperty("typeProperties", out var typeProperties) || typeProperties.ValueKind != JsonValueKind.Object)
                    continue;

                foreach (string branch in new[] { "ifTrueActivities", "ifFalseActivities" })
                {
                    if (typeProperties.TryGetProperty(branch, out var nested) && nested.ValueKind == JsonValueKind.Array)
                        foreach (var child in All(nested))
                            yield return child;
                }
            }
        }

        return All(document.RootElement.GetProperty("properties").GetProperty("activities")).Single(activity => activity.GetProperty("name").GetString() == name);
    }

    // Every string anywhere in a definition, decoded, so an expression is read as the factory will read it.
    private static System.Collections.Generic.IEnumerable<string> Strings(System.Text.Json.JsonElement element)
    {
        switch (element.ValueKind)
        {
            case System.Text.Json.JsonValueKind.String:
                yield return element.GetString()!;
                break;

            case System.Text.Json.JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    foreach (string text in Strings(property.Value))
                        yield return text;
                break;

            case System.Text.Json.JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    foreach (string text in Strings(item))
                        yield return text;
                break;
        }
    }

    private static System.Collections.Generic.IEnumerable<System.Text.Json.JsonElement> Descend(System.Text.Json.JsonElement activities)
    {
        foreach (var activity in activities.EnumerateArray())
        {
            yield return activity;

            if (activity.TryGetProperty("typeProperties", out var typeProperties)
                && typeProperties.ValueKind == System.Text.Json.JsonValueKind.Object
                && typeProperties.TryGetProperty("activities", out var nested)
                && nested.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var child in Descend(nested))
                    yield return child;
            }
        }
    }
}

public sealed class TrialPipelineTests
{
    // ---- the trial pipeline: one Until, one call per step, a Wait as long as the function says ----

    // The loop holds the advance call, the two notes of what it answered, the Wait, and the failure path; it ends when done is true.
    [Fact]
    public void TheTrialLoopAdvancesWaitsAndEndsOnDone()
    {
        using var document = JsonDocument.Parse(TrialContent());
        var until = TrialActivity(document, DataFactoryPipelinePublication.RunUntilDoneActivity);
        var properties = until.GetProperty("typeProperties");

        Assert.Equal("Until", until.GetProperty("type").GetString());
        Assert.Equal("@variables('done')", properties.GetProperty("expression").GetProperty("value").GetString());
        Assert.Equal("90.00:00:00", properties.GetProperty("timeout").GetString());
        Assert.Equal(
            new[] { "Run the next step", "Note whether the trial is done", "Note the trial to run next", "Wait before the next step", "Note the step failed", "Stop after the failed step" },
            properties.GetProperty("activities").EnumerateArray().Select(activity => activity.GetProperty("name").GetString()!).ToArray());
    }

    // Each activity in the loop hangs on the one before it by the edge that says what happened.
    [Theory]
    [InlineData("Start until ready", "Start with the requested trial", "Succeeded")] // the start loop runs first
    [InlineData("Note whether the trial is ready", "Start the trial", "Succeeded")] // ready is read only from a call that answered
    [InlineData("Wait for its turn", "Note whether the trial is ready", "Succeeded")] // the wait follows the answer
    [InlineData("Run until done", "Start until ready", "Succeeded")] // nothing is advanced until the trial has started
    [InlineData("Record the unstarted trial as failed", "Start until ready", "Failed")] // a start that failed is written to Trials
    [InlineData("Fail the unstarted trial", "Record the unstarted trial as failed", "Completed")] // and fails the pipeline by name
    [InlineData("Note whether the trial is done", "Run the next step", "Succeeded")] // done is read only from a call that answered
    [InlineData("Note the trial to run next", "Note whether the trial is done", "Succeeded")] // a finished trial can hand on its next run
    [InlineData("Wait before the next step", "Note the trial to run next", "Succeeded")] // the wait follows the answer
    [InlineData("Note the step failed", "Run the next step", "Failed")] // a refused or failed call is noted
    [InlineData("Stop after the failed step", "Note the step failed", "Succeeded")] // and ends the loop
    [InlineData("Check whether the trial stopped short", "Run until done", "Completed")] // the check runs whether the loop ended or timed out
    public void EachStepOfTheLoopHangsOnTheRightEdge(string activity, string dependsOn, string condition)
    {
        using var document = JsonDocument.Parse(TrialContent());
        var edge = Assert.Single(TrialActivity(document, activity).GetProperty("dependsOn").EnumerateArray().ToArray());

        Assert.Equal((dependsOn, condition), (edge.GetProperty("activity").GetString()!, Assert.Single(edge.GetProperty("dependencyConditions").EnumerateArray().ToArray()).GetString()!));
    }

    // The Wait waits the minutes evaluate-run-step answered, at least a second, so a loop with nothing to wait for never spins.
    [Fact]
    public void TheWaitIsAsLongAsTheFunctionSays()
    {
        using var document = JsonDocument.Parse(TrialContent());
        var wait = TrialActivity(document, DataFactoryPipelinePublication.WaitNextStepActivity);

        Assert.Equal("Wait", wait.GetProperty("type").GetString());
        Assert.Equal("@max(1, mul(int(activity('Run the next step').output.output.waitMinutes), 60))",
            wait.GetProperty("typeProperties").GetProperty("waitTimeInSeconds").GetProperty("value").GetString());
    }

    // The call posts the run to advance as the factory's identity, for the app's audience, and is never retried, because a retry could play a turn twice.
    [Fact]
    public void TheAdvanceCallPostsTheRunAsTheFactory()
    {
        using var document = JsonDocument.Parse(TrialContent());
        var call = TrialActivity(document, DataFactoryPipelinePublication.RunStepActivity);
        var properties = call.GetProperty("typeProperties");

        Assert.Equal(("WebActivity", "POST", 0), (call.GetProperty("type").GetString()!, properties.GetProperty("method").GetString()!, call.GetProperty("policy").GetProperty("retry").GetInt32()));
        Assert.Equal("https://evefunc.azurewebsites.net/api/evaluate/functions/run-step/invoke", properties.GetProperty("url").GetString());
        Assert.Equal("https://evefunc.azurewebsites.net/api/evaluate/functions/start-trial/invoke",
            TrialActivity(document, DataFactoryPipelinePublication.StartTrialActivity).GetProperty("typeProperties").GetProperty("url").GetString());
        Assert.Equal("@{variables('trialId')}", properties.GetProperty("body").GetProperty("trialId").GetString());
        Assert.Equal(("MSI", "api://client-id"), (properties.GetProperty("authentication").GetProperty("type").GetString()!, properties.GetProperty("authentication").GetProperty("resource").GetString()!));
    }

    // A loop that stops short marks the run failed in Trials, unless it had already finished, and fails the pipeline by name.
    [Fact]
    public void ALoopThatStopsShortMarksTheRunFailed()
    {
        using var document = JsonDocument.Parse(TrialContent());
        string command = TrialActivity(document, DataFactoryPipelinePublication.RecordTrialFailedActivity).GetProperty("typeProperties").GetProperty("command").GetString()!;
        var fail = TrialActivity(document, DataFactoryPipelinePublication.FailTrialActivity);

        Assert.StartsWith(".set-or-append Trials <|", command);
        Assert.Contains("| where TrialId == '@{variables('trialId')}'", command);
        Assert.Contains("| where Status !in ('succeeded', 'failed', 'stopped: cap')", command);
        Assert.Equal("TrialStoppedShort", fail.GetProperty("typeProperties").GetProperty("errorCode").GetString());
    }

    private static JsonElement TrialActivity(JsonDocument document, string name)
    {
        static IEnumerable<JsonElement> All(JsonElement activities)
        {
            foreach (var activity in activities.EnumerateArray())
            {
                yield return activity;

                if (!activity.TryGetProperty("typeProperties", out var typeProperties) || typeProperties.ValueKind != JsonValueKind.Object)
                    continue;

                foreach (string branch in new[] { "ifTrueActivities", "ifFalseActivities", "activities" })
                {
                    if (typeProperties.TryGetProperty(branch, out var nested) && nested.ValueKind == JsonValueKind.Array)
                        foreach (var child in All(nested))
                            yield return child;
                }
            }
        }

        return All(document.RootElement.GetProperty("properties").GetProperty("activities")).Single(activity => activity.GetProperty("name").GetString() == name);
    }

    private static string TrialContent()
        => DataFactoryPipelinePublication.BuildTrialContent(
            DeployDataFactoryTrialPipeline.Settings(DeployContexts.Create(), "evefunc.azurewebsites.net", "client-id"));
}

// Every Data Factory pipeline eve deploys, built for one instance as its step builds it, with the trigger its step writes where it has one.
internal static class DataFactoryPipelineDefinitions
{
    public sealed record Definition(string StepId, string Name, string Content, DataFactoryTrigger? Trigger);

    public static IReadOnlyList<Definition> All(DeployContext context)
    {
        string host = $"{context.PermanentPrefix}func.azurewebsites.net";
        const string clientId = "client-id";

        return
        [
            new(DeployDataFactoryCostsPipeline.StepId, DeployDataFactoryCostsPipeline.PipelineName(context),
                DataFactoryPipelinePublication.BuildCostsContent(DeployDataFactoryCostsPipeline.Settings(context)), null),
            new(DeployDataFactoryTrialPipeline.StepId, DeployDataFactoryTrialPipeline.PipelineName(context),
                DataFactoryPipelinePublication.BuildTrialContent(DeployDataFactoryTrialPipeline.Settings(context, host, clientId)), null),
            new(DeployDataFactoryWakePipeline.StepId, DeployDataFactoryWakePipeline.PipelineName(context),
                DataFactoryPipelinePublication.BuildWakeContent(DeployDataFactoryWakePipeline.Settings(context, host, clientId)),
                Trigger(DeployDataFactoryWakePipeline.PipelineName(context), DeployDataFactoryWakePipeline.TriggerParameters(null, DateTimeOffset.UnixEpoch))),
            new(DeployDataFactoryErrorsPipeline.StepId, DeployDataFactoryErrorsPipeline.PipelineName(context),
                DataFactoryPipelinePublication.BuildErrorsContent(DeployDataFactoryErrorsPipeline.Settings(context, host, clientId)), null),
            new(DeployDataFactoryMedallionPipeline.StepId, DeployDataFactoryMedallionPipeline.PipelineName(context),
                DataFactoryPipelinePublication.BuildMedallionContent(DeployDataFactoryMedallionPipeline.Settings(context, host, clientId)), null),
            new(DeployDataFactoryRedoPipeline.StepId, DeployDataFactoryRedoPipeline.PipelineName(context),
                DataFactoryPipelinePublication.BuildRedoContent(DeployDataFactoryRedoPipeline.Settings(context, host, clientId)), null),
            new(DeployDataFactoryAskPipeline.StepId, DeployDataFactoryAskPipeline.PipelineName(context),
                DataFactoryPipelinePublication.BuildAskContent(DeployDataFactoryAskPipeline.Settings(context, host, clientId)), null),
            new(DeployDataFactoryDeployPipeline.StepId, DeployDataFactoryDeployPipeline.PipelineName(context),
                DataFactoryPipelinePublication.BuildDeployContent(DeployDataFactoryDeployPipeline.Settings(context, "owner/repository")), null),
            new(DeployDataFactoryNightlyPipeline.StepId, DeployDataFactoryNightlyPipeline.PipelineName(context),
                DataFactoryPipelinePublication.BuildNightlyContent(DeployDataFactoryNightlyPipeline.Settings(context)),
                Trigger(DeployDataFactoryNightlyPipeline.PipelineName(context), DeployDataFactoryNightlyPipeline.TriggerParameters(null, DateTimeOffset.UnixEpoch)))
        ];
    }

    // The trigger as the factory reports it once the step has written these parameters.
    private static DataFactoryTrigger Trigger(string pipelineName, Dictionary<string, JsonNode?> parameters)
        => new(
            DataFactoryTrigger.Started,
            "ScheduleTrigger",
            parameters["frequency"]!.GetValue<string>(),
            parameters["interval"]!.GetValue<int>(),
            parameters["timeZone"]!.GetValue<string>(),
            parameters["startTime"]!.GetValue<string>(),
            pipelineName);
}

// Guards activity names, KQL bindings, and what a proving run reads from a pipeline's history.
public sealed class ProvingRunGuardTests
{
    // ---- 1. names the factory and Kusto reject without saying which ------------------------------

    // NO ACTIVITY NAME CARRIES AN APOSTROPHE. Every expression names an activity inside single quotes,
    // activity('X'), so an apostrophe in a name ends the literal early and the run fails at expression time.
    [Fact]
    public void NoActivityNameCarriesAnApostrophe()
    {
        foreach ((string pipeline, string content) in Definitions())
        {
            foreach (string name in DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name ?? string.Empty))
            {
                Assert.False(
                    name.Contains('\'', StringComparison.Ordinal),
                    $"{pipeline} has an activity named \"{name}\". An expression naming it as activity('...') "
                    + "would end its literal at the apostrophe and fail the run.");
            }
        }
    }

    // NO GENERATED QUERY BINDS A KQL KEYWORD, because Kusto reports it as "The incomplete fragment is
    // unexpected" without naming the word: platform-kusto-keywords-cannot-be-let-names.
    [Fact]
    public void NoGeneratedQueryBindsAKustoKeyword()
    {
        // The positive case first, so a detector that finds nothing cannot pass the loop below.
        Assert.Equal("last", Assert.Single(KustoReservedWords.ReservedNamesBound("let last = owed | summarize arg_max(Timestamp, *);")));

        foreach ((string pipeline, string content) in Definitions())
        {
            foreach (string text in Strings(JsonDocument.Parse(content).RootElement))
            {
                var bound = KustoReservedWords.ReservedNamesBound(text);

                Assert.True(
                    bound.Count == 0,
                    $"{pipeline} binds `let {string.Join(", ", bound)} =`, a KQL keyword. The query is a "
                    + "syntax error and Kusto's message never names the word.");
            }
        }
    }

    // ---- 2. the proving run in the factory ---------------------------------------------------------

    private const string BuiltPipeline = """{"name":"p","properties":{"description":"one","activities":[]}}""";
    private static readonly string Marked = DeployDataFactoryPipelines.WithDefinitionMark(BuiltPipeline);

    private static string PastRun(string id, int minute, string status, string content = "", string field = "runDimensions")
        => $$$"""{"runId":"{{{id}}}","runStart":"2026-12-24T23:{{{minute:00}}}:00Z","status":"{{{status}}}","message":"why","{{{field}}}":{"Definition":"{{{DeployDataFactoryPipelines.DefinitionMark(content.Length > 0 ? content : Marked)}}}"}}""";

    // Each row is what the factory's history holds when an unchanged definition is deployed again, and whether that proves it. The costs pipeline's proving
    // run of December 24, 2026 outlasted its window, and a success of the definition before it would have passed the next deploy.
    public static TheoryData<string, bool, string> Histories()
    {
        string before = DeployDataFactoryPipelines.WithDefinitionMark(BuiltPipeline.Replace("one", "before"));
        return new()
        {
            { PastRun("a", 1, "Succeeded"), true, "changed, then its run succeeded" },
            { PastRun("a", 1, "Succeeded", field: "runDimension"), true, "the mark under the name Azure's example gives it" },
            { PastRun("a", 1, "Succeeded", before) + "," + PastRun("b", 2, "Failed"), false, "changed, then its run failed" },
            { PastRun("a", 1, "Succeeded", before) + "," + PastRun("b", 2, "InProgress"), false, "changed, then its run is still going" },
            { PastRun("a", 1, "Succeeded", before), false, "changed, and no run of it ever started" },
            { PastRun("b", 2, "Failed") + "," + PastRun("a", 1, "Succeeded"), false, "succeeded once, and a newer run failed" },
            { PastRun("b", 1, "Failed") + "," + PastRun("a", 2, "Succeeded"), true, "failed once, and a newer run succeeded, whatever order they come in" },
            { PastRun("b", 2, "Cancelled") + "," + PastRun("a", 1, "Succeeded"), true, "a cancelled run says nothing either way" },
            { """{"runId":"a","runStart":"2026-12-24T23:01:00Z","status":"Succeeded"}""", false, "a run from before runs were marked" },
        };
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public async Task ADefinitionIsProvenByItsOwnNewestEndedRunAlone(string runs, bool proven, string equivalenceClass)
        => Assert.True(proven == await ProvenAsync(System.Net.HttpStatusCode.OK, $$"""{"value":[{{runs}}]}"""), equivalenceClass);

    // A history that cannot be read proves nothing, so the pipeline is run.
    [Theory]
    [InlineData(System.Net.HttpStatusCode.OK, "not json")] // an answer that is no list
    [InlineData(System.Net.HttpStatusCode.Forbidden, "{}")] // a refusal
    public async Task AHistoryThatCannotBeReadProvesNothing(System.Net.HttpStatusCode status, string body) => Assert.False(await ProvenAsync(status, body));

    private static async Task<bool> ProvenAsync(System.Net.HttpStatusCode status, string body)
    {
        using var http = new System.Net.Http.HttpClient(new RecordingHandler((_, _) => RecordingHandler.Json(status, body)));
        return await DeployDataFactoryPipelines.ProvenByHistoryAsync(http, "/factory", "evepipeline_costs", Marked, new CapturingLog(), CancellationToken.None);
    }

    // The mark follows the definition: the same one marks the same, marked twice included, or every deploy would run every pipeline; a changed one differs.
    [Fact]
    public void TheMarkFollowsTheDefinition()
    {
        string? mark = DeployDataFactoryPipelines.DefinitionMark(Marked);
        Assert.NotNull(mark);
        Assert.Equal(mark, DeployDataFactoryPipelines.DefinitionMark(DeployDataFactoryPipelines.WithDefinitionMark(Marked)));
        Assert.NotEqual(mark, DeployDataFactoryPipelines.DefinitionMark(DeployDataFactoryPipelines.WithDefinitionMark(BuiltPipeline.Replace("one", "two"))));
        Assert.True(DataFactoryPipelinePublication.Covers(Marked, BuiltPipeline));
    }

    // A run still going fails nothing and is a warning, the one level besides an error that Logs keep from a row that went well; it says at what, and
    // asking at what never fails the deploy.
    [Theory]
    [InlineData(System.Net.HttpStatusCode.OK, "3 minutes at Query Azure costs, whose last try answered: Too many requests, so it is unproven", // a refused try waiting to be tried again
        """{"activityName":"Read Anthropic admin key","status":"Succeeded"},{"activityName":"Query Azure costs","status":"Failed","error":{"message":"Too many requests"}}""")]
    [InlineData(System.Net.HttpStatusCode.OK, "3 minutes at Query Azure costs, whose last try answered: Too many requests, so it is unproven", // its second try under way
        """{"activityName":"Query Azure costs","status":"Failed","error":{"message":"Too many requests"}},{"activityName":"Query Azure costs","status":"InProgress"}""")]
    [InlineData(System.Net.HttpStatusCode.OK, "3 minutes at Append Azure costs, so it is unproven", // a try refused and then answered is over; the slow one is named
        """{"activityName":"Query Azure costs","status":"Failed","error":{"message":"Too many requests"}},{"activityName":"Query Azure costs","status":"Succeeded"},{"activityName":"Append Azure costs","status":"InProgress"}""")]
    [InlineData(System.Net.HttpStatusCode.OK, "3 minutes, so it is unproven", "")] // nothing begun yet
    [InlineData(System.Net.HttpStatusCode.Forbidden, "3 minutes, at what could not be read", "")] // the activities refused: still a warning
    public async Task ARunStillGoingIsAWarningThatNamesItAndWhatItWaitsAt(System.Net.HttpStatusCode status, string says, string activities)
    {
        var log = new CapturingLog();
        using var http = new System.Net.Http.HttpClient(new RecordingHandler((_, _) => RecordingHandler.Json(status, $$"""{"value":[{{activities}}]}""")));
        await DeployDataFactoryPipelines.WarnStillGoingAsync(http, "/factory", log, "evepipeline_costs", "run-1", CancellationToken.None);
        string warning = Assert.Single(log.Lines);
        Assert.StartsWith("warning: run run-1 of evepipeline_costs was still going", warning, StringComparison.Ordinal);
        Assert.Contains(says, warning, StringComparison.Ordinal);
    }

    // The history is asked for this pipeline's ended runs, newest first since an answer is one page, with both time bounds the API requires.
    [Fact]
    public void TheRunHistoryIsAskedForThisPipelinesEndedRunsNewestFirst()
    {
        var now = DateTimeOffset.Parse("2026-10-18T03:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var query = DeployDataFactoryPipelines.RunHistoryQuery("evepipeline_costs", now);

        Assert.Equal("2026-10-18T03:00:00.0000000Z", query["lastUpdatedBefore"]!.GetValue<string>());
        Assert.Equal("2026-09-18T03:00:00.0000000Z", query["lastUpdatedAfter"]!.GetValue<string>());

        var filters = query["filters"]!.AsArray().Select(filter => $"{filter!["operand"]} {filter["operator"]} {string.Join(" ", filter["values"]!.AsArray())}").ToArray();
        Assert.Equal(["PipelineName Equals evepipeline_costs", "Status In Succeeded Failed"], filters);
        Assert.Equal("""[{"orderBy":"RunStart","order":"DESC"}]""", query["orderBy"]!.ToJsonString());
    }

    // ---- 3. the costs pipeline's proving run ---------------------------------------------------------

    // A failed capture is judged by its activities; while the admin key is unset the run succeeds with the Anthropic branch skipped, and only the Azure branch proves anything.
    [Theory]
    [InlineData("Succeeded", "", false, false)] // both branches captured their window
    [InlineData("Succeeded", "", true, false)] // key unset: Azure proven, Anthropic skipped without failing the run
    [InlineData("Cancelled", "", false, false)] // a cancelled run proves nothing and fails nothing
    [InlineData("Failed", "Append Azure costs=Succeeded,Read Anthropic admin key=Failed", true, true)] // key unset and the run still Failed over its read alone: the skip did not hold
    [InlineData("Failed", "Query Azure costs=Failed,Read Anthropic admin key=Failed", true, true)] // key unset and Azure failed too: not proven
    [InlineData("Failed", "Append Azure costs=Succeeded,Query Anthropic costs=Failed", false, true)] // key set and Anthropic refused: not proven
    [InlineData("Failed", "Append Azure costs=Succeeded,Query Anthropic costs=Failed", true, true)] // key read as unset yet a later Anthropic call failed: not the expected failure
    public void ACaptureIsProvenByWhatEachBranchAppended(string status, string activityRuns, bool adminKeyUnset, bool fails)
    {
        var runs = activityRuns.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('='))
            .Select(pair => new DataFactoryActivityRun(pair[0], pair[1], pair[1] == "Failed" ? $"{pair[0]} refused" : null))
            .ToArray();

        var verdict = CostCaptureProof.Judge("run-1", status, "the run message", runs, adminKeyUnset);

        Assert.Equal(fails, verdict.Failure is not null);
        Assert.True(fails || verdict.Lines.Count > 0, "a run that passes says what it proved");
    }

    // Logs keep the start of a line, so a check that failed only for what is inside it never stands before the activity that says why.
    [Fact]
    public void AFailedCaptureOpensWithTheActivityThatSaysWhy()
    {
        DataFactoryActivityRun[] runs = [new("Append Azure costs", "Succeeded", null), new("Check Anthropic costs fit one page", "Failed", "Activity failed because an inner activity failed"),
            new("Append Anthropic costs", "Failed", "aborted due to throttling")];

        Assert.StartsWith("Append Anthropic costs: aborted due to throttling", CostCaptureProof.Judge("run-1", "Failed", "", runs, false).Failure, StringComparison.Ordinal);
    }

    // The factory's activity runs are read by name, status and error message, and an unreadable answer proves no branch.
    [Fact]
    public void ActivityRunsAreReadByNameStatusAndError()
    {
        var runs = DeployDataFactoryPipelines.ActivityRunsIn(
            """{"value":[{"activityName":"Append Azure costs","status":"Succeeded"},{"activityName":"Read Anthropic admin key","status":"Failed","error":{"message":"SecretNotFound"}}]}""");

        Assert.Equal(
            new[] { new DataFactoryActivityRun("Append Azure costs", "Succeeded", null), new DataFactoryActivityRun("Read Anthropic admin key", "Failed", "SecretNotFound") },
            runs.ToArray());
        Assert.Empty(DeployDataFactoryPipelines.ActivityRunsIn("not json"));
    }

    // A capture is proven with the pipeline's own defaults: the run is started with no parameters, and its end state is read back.
    [Fact]
    public async Task AProvingCaptureStartsWithTheDefaultsAndReadsTheRunsEnd()
    {
        var handler = new RecordingHandler((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/createRun", StringComparison.Ordinal)
            ? RecordingHandler.Json(System.Net.HttpStatusCode.OK, "{\"runId\":\"run-1\"}")
            : RecordingHandler.Json(System.Net.HttpStatusCode.OK, "{\"status\":\"Failed\",\"message\":\"Fail on the Anthropic cost query\"}"));
        using var http = new System.Net.Http.HttpClient(handler);

        var (runId, status, message) = await DeployDataFactoryPipelines.RunAndWaitAsync(
            http, "/factory", "evepipeline_costs", new System.Text.Json.Nodes.JsonObject(), CancellationToken.None, TimeSpan.Zero, TimeSpan.FromSeconds(5));

        Assert.Equal(("run-1", "Failed", "Fail on the Anthropic cost query"), (runId, status, message));
        Assert.Equal("{}", handler.Requests[0].Body);
        Assert.Equal("https://management.azure.com/factory/pipelineruns/run-1?api-version=2018-06-01", handler.Requests[1].Uri);
    }

    // ---- helpers -----------------------------------------------------------------------------------

    // Prod's shape, since it builds every activity the test copy does and its own beside them.
    private static IEnumerable<(string Pipeline, string Content)> Definitions()
        => DataFactoryPipelineDefinitions.All(DeployContexts.Prod()).Select(definition => (definition.Name, definition.Content));

    // The nightly deploy reads the token as the factory and starts deploy eve on main with it, the token never in an output or a tracked file.
    [Fact]
    public void TheDeployReadsTheTokenThenStartsDeployEveOnMainNightly()
    {
        string content = DataFactoryPipelinePublication.BuildDeployContent(DeployDataFactoryDeployPipeline.Settings(DeployContexts.Create(), "owner/repository"));
        var activities = DataFactoryPipelinePublication.ActivitiesIn(content);
        Assert.Equal([DataFactoryPipelinePublication.ReadGitHubTokenActivity, DataFactoryPipelinePublication.StartDeployActivity], activities.Select(activity => activity.Name));
        Assert.Contains("https://api.github.com/repos/owner/repository/actions/workflows/deploy-eve.yml/dispatches", content, StringComparison.Ordinal);
        Assert.Contains("\"secureOutput\": true", content, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => DeployDataFactoryDeployPipeline.RepositoryOf(_ => null));
    }

    // One schedule runs every nightly job, each behind its own queue item's gate: the costs and the redo side by side, since neither reads what the
    // other writes, then Validate eve once both have finished whatever they did, so a deploy never lands mid-batch and a failed capture still leaves the night validated.
    [Fact]
    public void TheNightlyRunsCostsAndRedoSideBySideThenValidatesEve()
    {
        string content = DataFactoryPipelinePublication.BuildNightlyContent(DeployDataFactoryNightlyPipeline.Settings(DeployContexts.Create()) with { RedoPaused = false });
        var pipelines = DataFactoryPipelinePublication.ActivitiesIn(content).Where(activity => activity.Type == DataFactoryPipelinePublication.ExecutePipelineActivityType);
        Assert.Equal(
            [(DataFactoryPipelinePublication.CaptureCostsActivity, "evepipeline_costs"), (DataFactoryPipelinePublication.SummarizeOutdatedTurnsActivity, "evepipeline_redo"), (DataFactoryPipelinePublication.ValidateEveActivity, "evepipeline_deploy")],
            pipelines.Select(activity => (activity.Name!, activity.Reference!)));
        Assert.Equal([[], ["Read the costs capture on the queue:Completed"], ["Check the costs capture is open on the queue:Failed"],
            [], ["Read the redo on the queue:Completed"], ["Check the redo is open on the queue:Failed"], [],
            ["Read the validation on the queue:Completed", "Check the costs capture is open on the queue:Completed", "Check the redo is open on the queue:Completed"]], DependsOn(content));
    }

    // While summaries are retired the redo is paused: the night runs the costs, then Validate eve after them alone, and pays no model to
    // summarize old turns again.
    [Fact]
    public void ThePausedRedoIsLeftOutOfTheNight()
    {
        string content = DataFactoryPipelinePublication.BuildNightlyContent(DeployDataFactoryNightlyPipeline.Settings(DeployContexts.Create()) with { RedoPaused = true });
        Assert.Equal(
            [DataFactoryPipelinePublication.ReadCostsCaptureItemActivity, DataFactoryPipelinePublication.CheckCostsCaptureOpenActivity, DataFactoryPipelinePublication.CaptureCostsActivity,
             DataFactoryPipelinePublication.RecordCostsCaptureActivity, DataFactoryPipelinePublication.FailCostsCaptureActivity, DataFactoryPipelinePublication.FailNightOnCostsCaptureActivity,
             DataFactoryPipelinePublication.ReadValidationItemActivity, DataFactoryPipelinePublication.CheckValidationOpenActivity,
             DataFactoryPipelinePublication.ValidateEveActivity, DataFactoryPipelinePublication.RecordValidationActivity, DataFactoryPipelinePublication.FailValidationActivity],
            DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name!));
        Assert.Equal([[], ["Read the costs capture on the queue:Completed"], ["Check the costs capture is open on the queue:Failed"], [],
            ["Read the validation on the queue:Completed", "Check the costs capture is open on the queue:Completed"]], DependsOn(content));
    }

    // A failed job fails its own check once its run is recorded, since the record succeeds either way and would hide it; a job that passed skips the Fail.
    [Fact]
    public void AFailedNightlyJobFailsItsCheckOnceItsRunIsRecorded()
    {
        string content = DataFactoryPipelinePublication.BuildNightlyContent(DeployDataFactoryNightlyPipeline.Settings(DeployContexts.Create()) with { RedoPaused = false });
        using var document = JsonDocument.Parse(content);
        var fails = document.RootElement.GetProperty("properties").GetProperty("activities").EnumerateArray()
            .Where(activity => activity.GetProperty("type").GetString() == DataFactoryPipelinePublication.ConditionActivityType)
            .Select(check => check.GetProperty("typeProperties").GetProperty("ifTrueActivities").EnumerateArray().Last())
            .Select(fail => (fail.GetProperty("type").GetString()!, string.Join(", ", fail.GetProperty("dependsOn").EnumerateArray()
                .Select(edge => $"{edge.GetProperty("activity").GetString()}:{edge.GetProperty("dependencyConditions")[0].GetString()}"))));
        Assert.Equal(
            [("Fail", "Record the costs capture on the queue:Completed, Capture costs:Failed"),
             ("Fail", "Record the redo on the queue:Completed, Summarize outdated turns:Failed"),
             ("Fail", "Record the validation on the queue:Completed, Validate eve:Failed")],
            fails);
    }

    // The queue is the schedule: each nightly job runs only while its scheduled-jobs item is Open, the item read by subject and title through the
    // factory's dataset, and every run, failed or not, is saved back onto that item's latest row with its status and run id.
    [Fact]
    public void TheCostsCaptureRunsWhileItsQueueItemIsOpenAndIsRecordedOnIt()
    {
        string content = DataFactoryPipelinePublication.BuildNightlyContent(DeployDataFactoryNightlyPipeline.Settings(DeployContexts.Create()));
        var activities = DataFactoryPipelinePublication.ActivitiesIn(content);

        var read = activities.Single(activity => activity.Name == DataFactoryPipelinePublication.ReadCostsCaptureItemActivity);
        Assert.Equal((DataFactoryPipelinePublication.LookupActivityType, DataFactoryPipelinePublication.DataExplorerSourceType), (read.Type, read.SourceType));
        Assert.Equal(DeployAzureDataFactory.DatasetName(DeployContexts.Create()), read.Reference);
        Assert.Equal(
            "QueueItems | where Subject == \"scheduled-jobs\" and Title == \"Capture costs\" | top 1 by SavedAt desc | project Status",
            ScheduledJobItems.StatusQuery(DataFactoryPipelinePublication.CaptureCostsActivity));

        var record = activities.Single(activity => activity.Name == DataFactoryPipelinePublication.RecordCostsCaptureActivity);
        Assert.Equal(DataFactoryPipelinePublication.CommandActivityType, record.Type);
        string command = ScheduledJobItems.RecordRunCommand("Capture costs", "@{activity('Capture costs').Status}", "@{pipeline().RunId}");
        Assert.StartsWith(".set-or-append QueueItems <| QueueItems | where Subject == \"scheduled-jobs\" and Title == \"Capture costs\" | top 1 by SavedAt desc | extend SavedAt = now(), SavedBy = \"Data Factory\"", command, StringComparison.Ordinal);
        Assert.Contains("\"@{activity('Capture costs').Status}\"", command, StringComparison.Ordinal);

        Assert.Equal(
            "@equals(coalesce(activity('Read the costs capture on the queue').output?.firstRow?.Status, 'Open'), 'Open')",
            DataFactoryPipelinePublication.OpenExpression(DataFactoryPipelinePublication.ReadCostsCaptureItemActivity));

        var validation = activities.Single(activity => activity.Name == DataFactoryPipelinePublication.ReadValidationItemActivity);
        Assert.Equal((DataFactoryPipelinePublication.LookupActivityType, DataFactoryPipelinePublication.DataExplorerSourceType), (validation.Type, validation.SourceType));
        Assert.Equal(DataFactoryPipelinePublication.CommandActivityType,
            activities.Single(activity => activity.Name == DataFactoryPipelinePublication.RecordValidationActivity).Type);
    }

    // The nightly run of December 24, 2026 read Failed though every job passed: the cluster was busy for the one write that says so, sent once.
    [Fact]
    public void AJobsRunIsRecordedOnTheQueueAgainWhenTheClusterIsBusy()
    {
        using var document = JsonDocument.Parse(DataFactoryPipelinePublication.BuildNightlyContent(DeployDataFactoryNightlyPipeline.Settings(DeployContexts.Create())));
        var records = document.RootElement.GetProperty("properties").GetProperty("activities").EnumerateArray()
            .Where(activity => activity.GetProperty("type").GetString() == "IfCondition")
            .SelectMany(gate => gate.GetProperty("typeProperties").GetProperty("ifTrueActivities").EnumerateArray())
            .Where(activity => activity.GetProperty("type").GetString() == DataFactoryPipelinePublication.CommandActivityType).ToArray();

        Assert.NotEmpty(records);
        Assert.All(records, record => Assert.Equal(DataFactoryPipelinePublication.LogWriteRetryCount, record.GetProperty("policy").GetProperty("retry").GetInt32()));
    }

    private static string[][] DependsOn(string content)
    {
        using var document = JsonDocument.Parse(content);
        return document.RootElement.GetProperty("properties").GetProperty("activities").EnumerateArray()
            .Select(activity => activity.GetProperty("dependsOn").EnumerateArray()
                .Select(edge => $"{edge.GetProperty("activity").GetString()}:{edge.GetProperty("dependencyConditions")[0].GetString()}").ToArray())
            .ToArray();
    }

    // The one five-minute clock: a call to run_waiting_jobs as the factory's identity, and beside it, depending on nothing, the quarter hour's pipelines
    // started and not waited for, so a function app that does not answer still has the errors job start and one long job holds up no other. While the
    // medallion is paused the errors job is started alone.
    [Theory]
    [InlineData(false)] // both on the clock
    [InlineData(true)] // Silver and Gold paused
    public void TheClockRunsWhatWaitsEveryFiveMinutesAndStartsTheQuarterHoursJobsBesideIt(bool medallionPaused)
    {
        string content = DataFactoryPipelinePublication.BuildWakeContent(
            DeployDataFactoryWakePipeline.Settings(DeployContexts.Create(), "evefunc.azurewebsites.net", "client-id") with { MedallionPaused = medallionPaused });
        string[] medallion = medallionPaused ? [] : [DataFactoryPipelinePublication.StartMedallionActivity];
        Assert.Equal(
            [DataFactoryPipelinePublication.WakeActivity, DataFactoryPipelinePublication.QuarterHourActivity, DataFactoryPipelinePublication.StartErrorsActivity, .. medallion,
                DataFactoryPipelinePublication.JustApprovedActivity, DataFactoryPipelinePublication.ReadGitHubTokenActivity, DataFactoryPipelinePublication.PutApprovedLiveActivity],
            DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name));
        Assert.Contains("https://evefunc.azurewebsites.net/api/functions/run_waiting_jobs/invoke", content, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(content);
        var activities = document.RootElement.GetProperty("properties").GetProperty("activities").EnumerateArray().ToArray();
        Assert.All(activities.Take(2), activity => Assert.Equal(0, activity.GetProperty("dependsOn").GetArrayLength()));
        var started = activities[1].GetProperty("typeProperties").GetProperty("ifTrueActivities").EnumerateArray().Select(activity => activity.GetProperty("typeProperties")).ToArray();
        string[] medallionPipeline = medallionPaused ? [] : [DeployDataFactoryMedallionPipeline.PipelineName(DeployContexts.Create())];
        Assert.Equal([DeployDataFactoryErrorsPipeline.PipelineName(DeployContexts.Create()), .. medallionPipeline],
            started.Select(job => job.GetProperty("pipeline").GetProperty("referenceName").GetString()));
        Assert.All(started, job => Assert.False(job.GetProperty("waitOnCompletion").GetBoolean()));
        var parameters = DeployDataFactoryWakePipeline.TriggerParameters(null, DateTimeOffset.Parse("2026-12-16T10:14:30Z", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(("Minute", 5), (parameters["frequency"]!.GetValue<string>(), parameters["interval"]!.GetValue<int>()));
        Assert.Equal(RunWaitingJobs.FunctionName, DeployDataFactoryWakePipeline.RunWaitingJobsName);
    }

    // The live eve alone starts the workflow that puts an approved change live, after what counts the presses, with the vault's token kept out of the run's
    // record; a copy holds a copy of the queue, and its clock must start nothing.
    [Theory]
    [InlineData(false, "owner/repository", true)] // the live eve
    [InlineData(true, "owner/repository", false)] // a test copy
    [InlineData(false, "", false)] // a deploy that was given no repository
    public void TheClockStartsWhatPutsAnApprovedChangeLive(bool copy, string repository, bool starts)
    {
        var context = copy ? DeployContexts.Create() with { SharedParentsPrefix = "eve" } : DeployContexts.Create();
        using var document = JsonDocument.Parse(DataFactoryPipelinePublication.BuildWakeContent(DeployDataFactoryWakePipeline.Settings(context, "evefunc.azurewebsites.net", "client-id", repository)));
        var looked = document.RootElement.GetProperty("properties").GetProperty("activities").EnumerateArray()
            .Single(activity => activity.GetProperty("name").GetString() == DataFactoryPipelinePublication.JustApprovedActivity);

        Assert.Equal(starts ? DataFactoryPipelinePublication.JustApprovedCondition : DataFactoryPipelinePublication.NeverCondition,
            looked.GetProperty("typeProperties").GetProperty("expression").GetProperty("value").GetString());
        Assert.Equal(DataFactoryPipelinePublication.WakeActivity, looked.GetProperty("dependsOn")[0].GetProperty("activity").GetString());
        var inside = looked.GetProperty("typeProperties").GetProperty("ifTrueActivities");
        Assert.True(inside[0].GetProperty("policy").GetProperty("secureOutput").GetBoolean());
        Assert.True(inside[1].GetProperty("policy").GetProperty("secureInput").GetBoolean());
        Assert.Equal($"https://api.github.com/repos/{repository}/actions/workflows/put-approved-live.yml/dispatches", inside[1].GetProperty("typeProperties").GetProperty("url").GetString());
    }

    // Data Factory's clock can fire a second early, which once started a quarter hour's jobs twice and could as well have skipped them.
    [Theory]
    [InlineData("03:15:00", true)] // on time on the quarter hour
    [InlineData("03:14:59", true)] // a second early on it
    [InlineData("03:18:30", true)] // late on it
    [InlineData("03:19:59", false)] // a second early on the tick after it, the one that ran both jobs again
    [InlineData("03:25:00", false)] // an ordinary tick
    public void AQuarterHoursJobsStartOnceHoweverTheClockSlips(string tick, bool starts)
    {
        Assert.Equal(starts, DataFactoryPipelinePublication.StartsQuarterHour(DateTimeOffset.Parse($"2026-12-25T{tick}Z", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Contains("less(mod(int(formatDateTime(addMinutes(pipeline().TriggerTime, 1), 'mm')), 15), 5)", DataFactoryPipelinePublication.QuarterHourCondition, StringComparison.Ordinal);
    }

    // The errors job calls triage_errors as the factory's identity every fifteen minutes; only when that call fails is the function app restarted
    // through ARM and called again. Beside it, each schedule's first run that failed in the quarter hour is rerun once, whole: a rerun from
    // the failure takes a secret as already read, and the factory never kept it, so the costs could not finish. The group keeps a rerun from being rerun.
    [Fact]
    public void TheErrorsJobTriagesRestartsOnlyOnFailureAndRerunsFailedScheduledRunsOnce()
    {
        var context = DeployContexts.Create();
        string content = DataFactoryPipelinePublication.BuildErrorsContent(DeployDataFactoryErrorsPipeline.Settings(context, "evefunc.azurewebsites.net", "client-id"));
        var activities = DataFactoryPipelinePublication.ActivitiesIn(content);
        Assert.Equal(
            [DataFactoryPipelinePublication.TriageErrorsActivity, DataFactoryPipelinePublication.RestartFunctionAppActivity, DataFactoryPipelinePublication.TriageAfterRestartActivity,
             DataFactoryPipelinePublication.ReadFailedRunsActivity, DataFactoryPipelinePublication.KeepFirstScheduledRunsActivity, DataFactoryPipelinePublication.RerunEachActivity,
             DataFactoryPipelinePublication.RerunFailedRunActivity, DataFactoryPipelinePublication.KeepFailedRerunsActivity, DataFactoryPipelinePublication.TellEachFailedRerunActivity,
             DataFactoryPipelinePublication.PutFailedRerunActivity],
            activities.Select(activity => activity.Name));
        Assert.Equal(
            [[], ["Put each error on the queue:Failed"], ["Restart the function app:Succeeded"], [], ["Read the failed runs of the factory:Succeeded"], ["Keep each first scheduled run:Succeeded"],
             ["Read the failed runs of the factory:Succeeded"], ["Keep each rerun that failed too:Succeeded"]],
            DependsOn(content));
        Assert.Contains("https://evefunc.azurewebsites.net/api/functions/triage_errors/invoke", content, StringComparison.Ordinal);
        Assert.Contains($"https://management.azure.com{DeployManifest.ArmIdFor("azure-call-handler", context)}/restart?synchronous=true", content, StringComparison.Ordinal);
        string factory = DeployManifest.ArmIdFor("azure-data-factory", context);
        var values = Strings(JsonDocument.Parse(content).RootElement).ToArray();
        Assert.Contains($"https://management.azure.com{factory}/queryPipelineRuns?api-version=2018-06-01", values);
        Assert.Contains($"https://management.azure.com{factory}/pipelines/@{{item().pipelineName}}/createRun?api-version=2018-06-01&referencePipelineRunId=@{{item().runId}}&isRecovery=true", values);
        Assert.Contains(DataFactoryPipelinePublication.FirstScheduledRunCondition, values);
        Assert.Contains(DataFactoryPipelinePublication.FailedRerunCondition, values);
        Assert.Equal(15, DataFactoryPipelinePublication.ErrorsWindowMinutes);
    }

    // Every call the errors job makes signs in as the factory and none reads a secret, since main's failed GitHub runs are rerun by GitHub's own
    // workflow and the factory's quarter hour no longer pays for reading them.
    [Fact]
    public void TheErrorsJobSignsInAsTheFactoryAndReadsNoSecret()
    {
        string content = DataFactoryPipelinePublication.BuildErrorsContent(
            DeployDataFactoryErrorsPipeline.Settings(DeployContexts.Create(), "evefunc.azurewebsites.net", "client-id"));
        var calls = DataFactoryPipelinePublication.ActivitiesIn(content).Where(activity => activity.Type == DataFactoryPipelinePublication.WebActivityType).ToArray();
        Assert.Equal(6, calls.Length);
        Assert.All(calls, call => Assert.Equal("MSI", call.Authentication));
        var values = Strings(JsonDocument.Parse(content).RootElement).ToArray();
        Assert.DoesNotContain(values, value => value.Contains("vault.azure.net", StringComparison.Ordinal) || value.Contains("api.github.com", StringComparison.Ordinal));
    }

    // The medallion is one MCP tool call: the session opened, refine_chunks called in it through Eve Jobs as the factory's identity, and a failure made of an
    // error, which MCP answers with a 200; no function's own route is called.
    [Fact]
    public void TheMedallionCallsRefineChunksAsAnMcpTool()
    {
        var context = DeployContexts.Create();
        string content = DataFactoryPipelinePublication.BuildMedallionContent(DeployDataFactoryMedallionPipeline.Settings(context, "evefunc.azurewebsites.net", "client-id"));
        Assert.Equal(
            new[] { DataFactoryPipelinePublication.OpenMcpActivity, DataFactoryPipelinePublication.RefineActivity, DataFactoryPipelinePublication.RefusedMcpActivity, DataFactoryPipelinePublication.CheckMcpActivity, DataFactoryPipelinePublication.FailMcpActivity },
            DataFactoryPipelinePublication.ActivitiesIn(content).Select(activity => activity.Name));
        Assert.DoesNotContain("evefunc.azurewebsites.net", content, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(content);
        var call = document.RootElement.GetProperty("properties").GetProperty("activities")[1].GetProperty("typeProperties");
        Assert.Equal((JobServer.Endpoint(context), "tools/call", "refine_chunks"),
            (call.GetProperty("url").GetString(), call.GetProperty("body").GetProperty("method").GetString(), call.GetProperty("body").GetProperty("params").GetProperty("name").GetString()));
        Assert.Equal("application/json, text/event-stream", call.GetProperty("headers").GetProperty("Accept").GetString());
        Assert.False(call.GetProperty("headers").TryGetProperty("Mcp-Session-Id", out _));
    }

    // A tool's answer is read as the gateway sends it, JSON or an event, and an error is no answer, or a job that failed would read as done.
    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":2,"result":{"content":[{"type":"text","text":"{\"status\":\"Succeeded\"}"}]},"ADFWebActivityResponseHeaders":{}}""", """{"status":"Succeeded"}""")] // as JSON
    [InlineData("""{"Response":"event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"content\":[{\"type\":\"text\",\"text\":\"done\"}],\"isError\":false}}\n\n"}""", "done")] // as a server-sent event
    [InlineData("""{"jsonrpc":"2.0","id":2,"result":{"isError":true,"content":[{"type":"text","text":"500"}]}}""", null)] // the tool failed
    [InlineData("""{"jsonrpc":"2.0","id":2,"error":{"code":-32602,"message":"unknown tool"}}""", null)] // MCP refused
    [InlineData("""{"status":"Succeeded","output":{}}""", null)] // not MCP at all
    [InlineData(null, null)] // nothing read
    public void AnMcpAnswerIsReadHoweverTheGatewaySentIt(string? output, string? text)
        => Assert.Equal(text, McpAnswer.Text(output));

    // The redo is one call to redo_outdated_turns as the factory's identity, nightly before the deploy, with the night's budget in its body.
    [Fact]
    public void TheRedoCallsRedoOutdatedTurnsAsTheFactoryNightlyWithItsBudget()
    {
        string content = DataFactoryPipelinePublication.BuildRedoContent(DeployDataFactoryRedoPipeline.Settings(DeployContexts.Create(), "evefunc.azurewebsites.net", "client-id"));
        var activity = Assert.Single(DataFactoryPipelinePublication.ActivitiesIn(content));
        Assert.Equal((DataFactoryPipelinePublication.RedoActivity, DataFactoryPipelinePublication.WebActivityType, "MSI"), (activity.Name, activity.Type, activity.Authentication));
        Assert.Contains("https://evefunc.azurewebsites.net/api/functions/redo_outdated_turns/invoke", content, StringComparison.Ordinal);
        Assert.Contains($"\"most\": {RedoTurns.MostPerRun}", content, StringComparison.Ordinal);
    }

    // The ask is what a chat's first call is, as a person with no memory of their own, and its prompt keeps nothing: a deploy must not fill the owner's memory.
    [Fact]
    public void TheAskCallsEnrichPromptAsTheFactoryAndLeavesNothingBehind()
    {
        string content = DataFactoryPipelinePublication.BuildAskContent(DeployDataFactoryAskPipeline.Settings(DeployContexts.Create(), "evefunc.azurewebsites.net", "client-id"));
        var activity = Assert.Single(DataFactoryPipelinePublication.ActivitiesIn(content));
        Assert.Equal((DataFactoryPipelinePublication.AskActivity, DataFactoryPipelinePublication.WebActivityType, "MSI"), (activity.Name, activity.Type, activity.Authentication));
        Assert.Contains("https://evefunc.azurewebsites.net/api/functions/enrich_prompt/invoke", content, StringComparison.Ordinal);
        Assert.Contains($"\"userId\": \"{TestInstanceUse.UserId}\"", content, StringComparison.Ordinal);
        Assert.True(ScheduledRun.Is(DeployDataFactoryAskPipeline.Prompt));
    }

    private static IEnumerable<string> Strings(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                yield return element.GetString()!;
                break;

            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    foreach (string text in Strings(property.Value))
                        yield return text;
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    foreach (string text in Strings(item))
                        yield return text;
                break;
        }
    }

    private static IEnumerable<JsonElement> Descend(JsonElement activities)
    {
        foreach (var activity in activities.EnumerateArray())
        {
            yield return activity;

            if (activity.TryGetProperty("typeProperties", out var typeProperties) &&
                typeProperties.TryGetProperty("activities", out var inner) &&
                inner.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in Descend(inner))
                    yield return child;
            }
        }
    }
}
