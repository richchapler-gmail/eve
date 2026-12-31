using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using maas.Data;
using maas.Diagnostics;

namespace maas.Functions;

// eve's evaluations over MCP, so she lists, writes, runs and reads them herself: the same tables, checks and trial pipeline the desktop's
// Evaluations page uses, and the page's Run calls run_evaluation too. decision-eve-runs-evaluations-over-mcp
public sealed class EvaluationTools
{
    public const string ListFunctionName = EvaluationToolNames.List;
    public const string CreateFunctionName = EvaluationToolNames.Create;
    public const string RunFunctionName = EvaluationToolNames.Run;
    public const string ReadFunctionName = EvaluationToolNames.Read;

    // A run asked for over MCP is held to Smoke Test sizes, so a chat cannot start an expensive one.
    public const int MostQuestionsOverMcp = 20;
    public const int MostTrialsOverMcp = 4;

    // Enough for the web's Evaluations page to group every recent run under its evaluation.
    public const int RunsListed = 50;

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<TrialRow, CancellationToken, Task<string?>> _startTrial;
    private readonly ModelCatalog _catalog;
    private readonly string _functionBuild;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<CancellationToken, Task<string>>? _judge;

    public EvaluationTools(
        Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query,
        Func<string, CancellationToken, Task> command,
        Func<TrialRow, CancellationToken, Task<string?>> startTrial,
        ModelCatalog catalog,
        string functionBuild,
        Func<DateTimeOffset>? utcNow = null,
        Func<CancellationToken, Task<string>>? judge = null)
    {
        _judge = judge;
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _startTrial = startTrial ?? throw new ArgumentNullException(nameof(startTrial));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _functionBuild = functionBuild ?? string.Empty;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    // MCP tool: every evaluation, a line each; with an id, that one written as the editor writes it, ready to copy into create_evaluation.
    public async Task<JsonNode?> ListAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var (evaluations, unreadable) = EvaluationTable.Read(await _query(EvaluationTable.LatestQuery, cancellationToken).ConfigureAwait(false));
        if (Text(body, "id") is { } id)
        {
            var chosen = evaluations.FirstOrDefault(evaluation => evaluation.Id == id);
            return chosen is null ? $"No evaluation has the id {id}." : EvaluationJson.WriteEditable(chosen);
        }
        var lines = evaluations.Select(Line).ToList();
        if (unreadable.Count > 0)
            lines.Add("Unreadable: " + string.Join("; ", unreadable));
        return lines.Count == 0 ? "No evaluations yet." : string.Join("\n", lines);
    }

    public static string Line(Evaluation evaluation)
        => $"{evaluation.Id} v{evaluation.Version}: {evaluation.Name}, {EvaluationWords.Category(evaluation.Category)}, {PlayedSteps.QuestionCount(evaluation)} questions, model {evaluation.Model}, {evaluation.PlayedTrials.Count} trials";

    // MCP tool: saves an evaluation from its JSON, as the editor's paste box takes it, checked as the editor checks it, a new version when the
    // id is one already saved.
    public async Task<JsonNode?> CreateAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var pasted = EvaluationJson.ReadPasted(Text(body, "evaluation"));
        if (pasted.Evaluation is not { } evaluation)
            return $"Not saved: {pasted.Problem}";
        // A benchmark named with no questions draws them at random from the set's staged questions, one for a Smoke Test and five for a Mega.
        if (evaluation.Benchmark is { QuestionIds.Count: 0, Flavor.Length: > 0 } benchmark)
        {
            int count = benchmark.Size == LongMemEvalSize.MegaSmokeTest ? LongMemEvalSizes.MegaSmokeTestQuestions : 1;
            var drawn = await _query(LongMemEvalPublication.RandomQuestionsQuery(benchmark.Flavor, count, includeContested: benchmark.IncludeContested == true, readyOnly: true), cancellationToken).ConfigureAwait(false);
            var ids = drawn.Select(row => row.Text("QuestionId") ?? string.Empty).Where(questionId => questionId.Length > 0).ToArray();
            if (ids.Length == 0)
                return $"Not saved: {benchmark.Flavor} has no staged question to draw; stage_benchmark it first.";
            evaluation = evaluation with
            {
                Benchmark = benchmark with
                {
                    QuestionIds = ids,
                    Revision = benchmark.Revision.Length > 0 ? benchmark.Revision : drawn.Select(row => row.Text("Revision") ?? string.Empty).FirstOrDefault(revision => revision.Length > 0) ?? string.Empty
                }
            };
        }
        var problems = EvaluationValidation.Problems(evaluation, _catalog.Families.ToArray());
        if (problems.Count > 0)
            return "Not saved: " + string.Join(" ", problems);

        var rows = await _query(EvaluationTable.HighestVersionQuery(evaluation.Id.Trim()), cancellationToken).ConfigureAwait(false);
        var saving = evaluation with
        {
            Version = EvaluationTable.ReadHighestVersion(rows) + 1,
            SavedAt = _utcNow(),
            SavedBy = Asking(body),
        };
        await _command(EvaluationTable.AppendCommand(saving), cancellationToken).ConfigureAwait(false);
        return $"Saved {saving.Id} version {saving.Version}: {Line(saving)}";
    }

    // MCP tool: queues every trial of an evaluation's latest version and starts the trial pipeline for each, as the desktop's Run does, held to
    // Smoke Test sizes; a trial whose job cannot start is marked failed with the reason, never left queued.
    public async Task<JsonNode?> RunAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string id = Text(body, "evaluationId") ?? string.Empty;
        var (evaluations, _) = EvaluationTable.Read(await _query(EvaluationTable.LatestQuery, cancellationToken).ConfigureAwait(false));
        if (evaluations.FirstOrDefault(evaluation => evaluation.Id == id) is not { } evaluation)
            return $"Not run: no evaluation has the id {id}.";

        if (ContestedQuestionsTable.Skips(evaluation))
        {
            var contested = ContestedQuestionsTable.ReadIds(await _query(ContestedQuestionsTable.ContestedIdsQuery(), cancellationToken).ConfigureAwait(false));
            evaluation = ContestedQuestionsTable.WithoutContested(evaluation, contested);
            if (evaluation.Benchmark is { QuestionIds.Count: 0 })
                return $"Not run: every question in {id} is contested.";
        }

        var problems = EvaluationValidation.Problems(evaluation, _catalog.Families.ToArray());
        if (problems.Count > 0)
            return "Not run: " + string.Join(" ", problems);
        if (Refused(evaluation) is { } tooBig)
            return tooBig;

        var now = _utcNow();
        string runOrder = Text(body, "runOrder") == RunOrders.Serial ? RunOrders.Serial : RunOrders.Parallel;
        var first = TrialRequests.QueuedRun(evaluation, TrialRequests.NewTrialId(), TrialRequests.NewRunId(), _catalog.ModelFor(evaluation.Model),
                Asking(body), _functionBuild, Text(body, "timeZone") ?? "UTC", now, trials: evaluation.PlayedTrials)
            with
            {
                Source = "mcp",
                // The judge the evaluation names, or the one chosen on Settings, Prompts.
                JudgeModel = evaluation.JudgeModel is { Length: > 0 } || _judge is null ? _catalog.JudgeModelFor(evaluation.JudgeModel is { Length: > 0 } named ? named : ResponseJudge.DefaultFamily) : await _judge(cancellationToken).ConfigureAwait(false),
                RunOrder = runOrder,
            };
        var every = TrialRequests.EveryTrial(first, TrialRequests.NewTrialId, now);
        foreach (var row in every)
            await _command(TrialTable.AppendTrialCommand(row), cancellationToken).ConfigureAwait(false);
        await _command(RunsTable.AppendCommand(RunsTable.Queued(every, now)), cancellationToken).ConfigureAwait(false);

        var failures = new List<string>();
        foreach (var row in every)
            if (await _startTrial(row, cancellationToken).ConfigureAwait(false) is { } reason)
            {
                failures.Add($"{row.TrialId}: {reason}");
                await _command(TrialTable.AppendTrialCommand(TrialRequests.WithStatus(row, TrialStatuses.Failed, "the job could not be started: " + reason, _utcNow(), ended: true)), cancellationToken).ConfigureAwait(false);
            }

        string started = $"Run {first.RunId}: {evaluation.Id} v{evaluation.Version} on {first.Model}, {every.Count - failures.Count} of {every.Count} trials started, {runOrder}; read_run with this id to watch it.";
        return failures.Count == 0 ? started : started + "\nNot started: " + string.Join("; ", failures);
    }

    // Held to Smoke Test sizes over MCP, so a chat cannot start an expensive run.
    public static string? Refused(Evaluation evaluation)
    {
        int questions = PlayedSteps.QuestionCount(evaluation);
        int trials = evaluation.PlayedTrials.Count;
        return questions > MostQuestionsOverMcp || trials > MostTrialsOverMcp
            ? $"Not run: {evaluation.Id} asks {questions} questions in {trials} trials, past the {MostQuestionsOverMcp} questions and {MostTrialsOverMcp} trials a run started over MCP may play; start it on the desktop."
            : null;
    }

    // MCP tool: one run's trials, each with its status, memory, model and how it ended, then each memory's score and every question's verdicts;
    // with no run named, the newest runs of every evaluation.
    public async Task<JsonNode?> ReadAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Text(body, "runId") is not { } runId)
        {
            var runs = RunsTable.ReadRuns(await _query(RunsTable.LatestQuery(RunsListed), cancellationToken).ConfigureAwait(false));
            if (runs.Count == 0)
                return "No runs yet.";
            var scores = RunsTable.ReadScores(await _query(RunsTable.ScoresQuery(runs.Select(run => run.RunId)), cancellationToken).ConfigureAwait(false));
            return string.Join("\n", runs.Select(run => RunLine(run, scores.GetValueOrDefault(run.RunId))));
        }
        var trials = TrialTable.ReadTrials(await _query(RunsTable.RunTrialsQuery(runId), cancellationToken).ConfigureAwait(false));
        if (trials.Count == 0)
            return $"No trials belong to run {runId} yet.";
        int ended = trials.Count(trial => trial.EndedAt is not null);
        string status = $"Run {runId}: {ended} of {trials.Count} trials ended\n" + string.Join("\n", trials.Select(TrialLine));
        var steps = TrialTable.ReadSteps(await _query(TrialTable.StepsForTrialsQuery(trials.Select(trial => trial.TrialId)), cancellationToken).ConfigureAwait(false));
        var run = RunTable.Group(trials, DateTimeOffset.UtcNow).FirstOrDefault();
        return run is null ? status : status + "\n\n" + RunReview.ResultText(RunTable.Questions(run, steps));
    }

    // A run's line, with its Benchmark Score once any answer is judged, so a run that played to the end and missed every question does not read as a success.
    public static string RunLine(RunRow run, string? score = null)
        => $"{run.RunId}: {run.EvaluationId} v{run.EvaluationVersion}, {run.Status}, {run.Passes} passes on {run.Model}, started {Stamp(run.StartedAt)}"
            + (run.JudgeModel.Length > 0 ? $", judged by {run.JudgeModel}" : string.Empty)
            + (run.EndedAt is { } ended ? $", ended {Stamp(ended)}" : string.Empty)
            + (score is { Length: > 0 } ? $", Benchmark Score {score}" : string.Empty)
            + (run.Note.Length > 0 ? $": {run.Note}" : string.Empty);

    // MCP tool: one run as the web's Run tab draws it, its tallies and each question, misses first, with every answer as data.
    public async Task<JsonNode?> DetailAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Text(body, "runId") is not { } runId)
            return "Name the run: get_run_detail reads one run, by the id read_run gives.";
        var trials = TrialTable.ReadTrials(await _query(RunsTable.RunTrialsQuery(runId), cancellationToken).ConfigureAwait(false));
        if (trials.Count == 0)
            return RunDetail.Build(runId, trials, []);
        return RunDetail.Build(runId, trials, await QuestionsAsync(trials, cancellationToken).ConfigureAwait(false));
    }

    // A run's questions, each answer with the thumb in force on it.
    private async Task<IReadOnlyList<RunQuestion>> QuestionsAsync(IReadOnlyList<TrialRow> trials, CancellationToken cancellationToken)
    {
        var steps = TrialTable.ReadSteps(await _query(TrialTable.StepsForTrialsQuery(trials.Select(trial => trial.TrialId)), cancellationToken).ConfigureAwait(false));
        var run = RunTable.Group(trials, DateTimeOffset.UtcNow).FirstOrDefault();
        var thumbs = AnswerThumbs.Read(await _query(AnswerThumbs.LatestQuery(trials.Select(trial => trial.TrialId)), cancellationToken).ConfigureAwait(false));
        return (run is null ? Array.Empty<RunQuestion>() : RunTable.Questions(run, steps))
            .Select(question => question with
            {
                Answers = question.Answers.Select(answer => answer with { Thumb = thumbs.TryGetValue((answer.TrialId, question.QuestionId), out string? thumb) ? thumb : string.Empty }).ToList()
            })
            .ToList();
    }

    // MCP tool: every answer whose thumb in force is down, or up when asked, across the newest runs that hold one, each with its question, what
    // was expected, what was answered and the judges' line, so the bad answers are read together for what they share.
    public async Task<JsonNode?> ListThumbsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string thumb = (Text(body, "thumb") ?? AnswerThumbs.Down).ToLowerInvariant();
        if (thumb is not (AnswerThumbs.Up or AnswerThumbs.Down))
            return "Name the thumb as up or down; list_thumbs reads the answers that hold it.";
        var answers = new JsonArray();
        foreach (var row in await _query(AnswerThumbs.RunsWithQuery(thumb), cancellationToken).ConfigureAwait(false))
        {
            if (row.Text("RunId") is not { Length: > 0 } runId)
                continue;
            var trials = TrialTable.ReadTrials(await _query(RunsTable.RunTrialsQuery(runId), cancellationToken).ConfigureAwait(false));
            foreach (var question in await QuestionsAsync(trials, cancellationToken).ConfigureAwait(false))
                foreach (var answer in question.Answers.Where(answer => answer.Thumb == thumb))
                    answers.Add(new JsonObject
                    {
                        ["runId"] = runId,
                        ["trialId"] = answer.TrialId,
                        ["questionId"] = question.QuestionId,
                        ["question"] = question.Prompt.Trim(),
                        ["expected"] = question.ExpectedAnswer.Trim(),
                        ["memory"] = answer.MemoryLabel,
                        ["response"] = MarkdownPlainText.Strip(answer.Response).Trim(),
                        ["judges"] = RunReview.Judges(answer)
                    });
        }
        return new JsonObject { ["thumb"] = thumb, ["answers"] = answers };
    }

    // MCP tool: a thumb up or down on one answer, a trial's answer to one question, or none to clear it; nothing more is asked of the person.
    public async Task<JsonNode?> SetThumbAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? trialId = Text(body, "trialId");
        string? questionId = Text(body, "questionId");
        string thumb = (Text(body, "thumb") ?? string.Empty).ToLowerInvariant();
        if (trialId is null || questionId is null || !AnswerThumbs.IsThumb(thumb))
            return new JsonObject { ["saved"] = false, ["message"] = "Not saved: name the answer by trialId and questionId, as get_run_detail gives them, and the thumb as up, down or none." };
        await _command(AnswerThumbs.AppendCommand(trialId, questionId, thumb, Asking(body), _utcNow()), cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["saved"] = true, ["trialId"] = trialId, ["questionId"] = questionId, ["thumb"] = thumb };
    }

    public static string TrialLine(TrialRow trial)
        => $"{trial.TrialId}: {trial.Status}, memory {trial.MemoryType}, model {trial.Model}"
            + (trial.EndedAt is { } ended ? $", ended {Stamp(ended)}" : string.Empty)
            + (trial.Reason.Length > 0 ? $": {trial.Reason}" : string.Empty);

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    // The trial pipeline beside the cluster, by the one prefix every permanent resource is named from, so the function app needs no setting
    // of its own to find it: {prefix}dec's factory is {prefix}df and its pipeline {prefix}pipeline_trial.
    public const string DataFactoryApiVersion = "2018-06-01";
    private const string ClusterSuffix = "dec";

    public static (string FactoryId, string PipelineName)? TrialPipeline(string? clusterId)
    {
        const string marker = "/providers/Microsoft.Kusto/clusters/";
        int at = clusterId?.IndexOf(marker, StringComparison.OrdinalIgnoreCase) ?? -1;
        if (at < 0)
            return null;
        string name = clusterId![(at + marker.Length)..].TrimEnd('/');
        if (!name.EndsWith(ClusterSuffix, StringComparison.OrdinalIgnoreCase) || name.Length == ClusterSuffix.Length)
            return null;
        string prefix = name[..^ClusterSuffix.Length];
        return ($"{clusterId[..at]}/providers/Microsoft.DataFactory/factories/{prefix}df", $"{prefix}pipeline_trial");
    }

    // createRun on the trial pipeline as the function app's own identity, which Role Assignment Call Handler Data Factory grants; the reason
    // when it cannot start, which run_evaluation writes onto the trial.
    public static async Task<string?> StartTrialAsync(HttpClient http, TokenCredential credential, string? clusterId, TrialRow trial, CancellationToken cancellationToken)
    {
        if (TrialPipeline(clusterId) is not { } pipeline)
            return $"the function app's {FunctionSettings.DataExplorerClusterIdSetting} names no cluster, so the trial pipeline cannot be found";
        var token = await credential.GetTokenAsync(new TokenRequestContext([PrepareEntryPoints.ArmScope]), cancellationToken).ConfigureAwait(false);
        using var request = new HttpRequestMessage(HttpMethod.Post, TrialRequests.CreateRunUri(pipeline.FactoryId, pipeline.PipelineName, DataFactoryApiVersion))
        {
            Content = new StringContent(TrialRequests.CreateRunBody(trial).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        using var response = await http.SendAsync(request, deadline.Token).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? null
            : $"{(int)response.StatusCode} {JsonKinds.Truncate(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false), 300)}";
    }

    // Each scheduled pipeline's latest run, its steps and its trigger's next time, read as the function app's own identity, which Data Factory
    // Contributor already grants for createRun; a pipeline or trigger that cannot be read says why in its place.
    public static async Task<JsonNode?> ReadNightlyAsync(HttpClient http, TokenCredential credential, string? clusterId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (TrialPipeline(clusterId) is not { } pipeline)
            return new JsonObject { ["message"] = $"the function app's {FunctionSettings.DataExplorerClusterIdSetting} names no cluster, so the factory cannot be found" };
        string prefix = pipeline.PipelineName[..^"pipeline_trial".Length];
        var token = (await credential.GetTokenAsync(new TokenRequestContext([PrepareEntryPoints.ArmScope]), cancellationToken).ConfigureAwait(false)).Token;
        Task<(JsonNode? Node, string? Error)> Send(HttpMethod method, string uri, JsonObject? body) => AskFactoryAsync(http, token, method, uri, body, cancellationToken);
        var schedules = new JsonArray();
        foreach (var (suffix, triggerSuffix, purpose) in NightlyRuns.Scheduled)
        {
            string name = prefix + suffix;
            var item = new JsonObject { ["pipeline"] = name, ["purpose"] = purpose };
            var (trigger, triggerError) = await Send(HttpMethod.Get, NightlyRuns.TriggerUri(pipeline.FactoryId, prefix + triggerSuffix, DataFactoryApiVersion), null).ConfigureAwait(false);
            item["trigger"] = prefix + triggerSuffix;
            item["triggerState"] = triggerError ?? NightlyRuns.TriggerState(trigger);
            string? paused = NightlyRuns.Paused(name);
            if (paused is not null)
                item["paused"] = paused;
            item["next"] = paused is not null ? null : NightlyRuns.NextRun(trigger, now)?.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            var (runs, runsError) = await Send(HttpMethod.Post, NightlyRuns.QueryRunsUri(pipeline.FactoryId, DataFactoryApiVersion), NightlyRuns.QueryRunsBody(name, now)).ConfigureAwait(false);
            if (runsError is not null)
                item["error"] = runsError;
            else if (NightlyRuns.LatestRun(runs) is { } latest)
            {
                var run = NightlyRuns.Run(latest);
                var started = DateTimeOffset.TryParse((string?)run["start"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : now - NightlyRuns.Window;
                var (steps, stepsError) = await Send(HttpMethod.Post, NightlyRuns.QueryActivitiesUri(pipeline.FactoryId, (string)run["runId"]!, DataFactoryApiVersion), NightlyRuns.QueryActivitiesBody(started, now)).ConfigureAwait(false);
                run["steps"] = stepsError is null ? NightlyRuns.Steps(steps) : new JsonArray();
                if (stepsError is not null)
                    run["stepsError"] = stepsError;
                item["latest"] = run;
            }
            schedules.Add(item);
        }
        return new JsonObject { ["schedules"] = schedules };
    }

    // Each request only reads, so one that lost its connection is asked once more, and one lost twice is that pipeline's error rather than the page's.
    private static async Task<(JsonNode? Node, string? Error)> AskFactoryAsync(HttpClient http, string token, HttpMethod method, string uri, JsonObject? body, CancellationToken cancellationToken)
    {
        try { return await Ask(method, uri, body).ConfigureAwait(false); }
        catch (Exception exception) when (Lost(exception)) { }
        try { return await Ask(method, uri, body).ConfigureAwait(false); }
        catch (Exception exception) when (Lost(exception)) { return (null, FailureChain.Describe(exception)); }

        // The caller giving up is not a lost connection; the thirty seconds running out is.
        bool Lost(Exception exception) => !cancellationToken.IsCancellationRequested && (exception is OperationCanceledException || FailureChain.IsConnectionFailure(exception));
        async Task<(JsonNode? Node, string? Error)> Ask(HttpMethod method, string uri, JsonObject? body)
        {
            using var request = new HttpRequestMessage(method, uri);
            if (body is not null)
                request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await http.SendAsync(request, deadline.Token).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? (JsonNode.Parse(text), null) : (null, $"{(int)response.StatusCode} {JsonKinds.Truncate(text, 200)}");
        }
    }

    // Every run of the quarter hour's jobs in the last two hours, for triage_errors to look for one that never started or left no line in Logs; why, when they cannot be read.
    public static async Task<(IReadOnlyList<JobRun> Runs, string? Error)> ReadJobRunsAsync(HttpClient http, TokenCredential credential, string? clusterId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (TrialPipeline(clusterId) is not { } pipeline)
            return ([], $"the function app's {FunctionSettings.DataExplorerClusterIdSetting} names no cluster, so the factory cannot be found");
        string prefix = pipeline.PipelineName[..^"pipeline_trial".Length];
        var token = (await credential.GetTokenAsync(new TokenRequestContext([PrepareEntryPoints.ArmScope]), cancellationToken).ConfigureAwait(false)).Token;
        string uri = NightlyRuns.QueryRunsUri(pipeline.FactoryId, DataFactoryApiVersion);
        return await QuietJobs.ReadRunsAsync(body => AskFactoryAsync(http, token, HttpMethod.Post, uri, body, cancellationToken), prefix, now).ConfigureAwait(false);
    }

    // The model catalog the desktop reads from the deploy manifest, embedded in the function app, so both resolve a family to the same model.
    public const string ManifestResource = "maas.deploy-manifest.json";

    public static ModelCatalog EmbeddedCatalog()
    {
        using var stream = typeof(EvaluationTools).Assembly.GetManifestResourceStream(ManifestResource)
            ?? throw new InvalidOperationException($"The function app was built without {ManifestResource}.");
        using var manifest = JsonDocument.Parse(stream);
        return ModelCatalog.Read(manifest.RootElement, ManifestResource);
    }

    private static string? Text(JsonObject body, string name)
        => body[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    // Who asked, as the gateway named them, so a run and a save say who started them.
    private static string Asking(JsonObject body) => Text(body, NameAskingUser.UserIdField) ?? "eve";
}
