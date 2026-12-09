using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Diagnostics;
using maas.Providers;

namespace maas.Data;

// One step of preparing a conversation, on Prepare's own clock, which starts when the conversation does.
public sealed record PrepareConversationStep(
    string Name, long StartMs, long Ms, bool Succeeded, long? SignInMs, long? InsideMs, string Detail);

// What one step reported: whether it worked, how long its sign-in took, and how long the function said it worked inside.
public sealed record PrepareConversationOutcome(bool Succeeded, long? SignInMs, long? InsideMs, string Detail)
{
    public static PrepareConversationOutcome Done(string detail = "") => new(true, null, null, detail);
}

public enum PrepareConversationItemKind
{
    // Reported when it fails, and nothing waits on it.
    Warming,

    // The conversation cannot work without it, so a turn waits on it and a person is shown its status.
    Blocking
}

public enum PrepareConversationBlockingState
{
    Resolving,
    Ready,
    Failed
}

// What a blocking item is doing now, in the words a person is shown; empty while it is only checking.
public sealed record PrepareConversationBlocking(string Name, PrepareConversationBlockingState State, string Line);

// Readies, from second 0 of a conversation, what its first turn needs; a turn waits only on the blocking items, and each channel only presents them.
// eve-documentation/DECISIONS.md#decision-prepare-is-one-function-with-blocking-and-warming-steps
public sealed class PrepareConversation
{
    public const string WarmAnalyze = "warm Analyze";
    public const string PrepareInTheFunctionApp = "prepare in the function app";

    // Analyze is warmed by running it, all rows, on a sentence with a noun and a time in it; it is pure KQL and costs nothing.
    public const string AnalyzeSentence = "What did we talk about yesterday evening?";

    // A step slower than this is reported as not finished rather than left holding the conversation's clock.
    public static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(120);

    // Blocking items are ones a turn cannot work without, so a person is told while they resolve; warming items are reported and stop nothing.
    public sealed record Work(
        string Name,
        Func<CancellationToken, Task<PrepareConversationOutcome>> Run,
        PrepareConversationItemKind Kind = PrepareConversationItemKind.Warming)
    {
        // How the item says what it is doing; only a blocking item is shown, so only it is given one.
        public Func<Action<string>, CancellationToken, Task<PrepareConversationOutcome>>? RunReporting { get; init; }

        // A blocking item waits on Azure for minutes, longer than a warming outcome is allowed.
        public TimeSpan? Timeout { get; init; }

        public static Work Blocking(
            string name,
            Func<Action<string>, CancellationToken, Task<PrepareConversationOutcome>> run,
            TimeSpan timeout)
            => new(name, token => run(static _ => { }, token), PrepareConversationItemKind.Blocking) { RunReporting = run, Timeout = timeout };
    }

    private readonly Func<long> _now;
    private readonly List<PrepareConversationStep> _steps = [];

    // Each blocking item's latest status and its run in flight, under one lock, so a resolve asked for twice runs once.
    private readonly object _blockingGate = new();
    private readonly Dictionary<string, Work> _blockingWork = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PrepareConversationBlocking> _blocking = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task> _blockingRuns = new(StringComparer.Ordinal);
    private Action<PrepareConversationBlocking>? _onBlockingChanged;
    private AppLog? _log;

    private PrepareConversation(string channel, string conversationId, Func<long> now)
    {
        Channel = channel;
        ConversationId = conversationId;
        _now = now;
    }

    public string Channel { get; }

    public string ConversationId { get; }

    // When the last step ended, on Prepare's clock; null while any step is still running.
    public long? FinishedMs { get; private set; }

    public Task Completion { get; private set; } = Task.CompletedTask;

    // A reconnect keeps a Prepare still running or wholly successful for the same conversation; only a failure is worth running again.
    public bool AlreadyPrepares(string conversationId)
        => string.Equals(ConversationId, conversationId, StringComparison.Ordinal)
           && (FinishedMs is null || Steps.All(step => step.Succeeded));

    public IReadOnlyList<PrepareConversationStep> Steps
    {
        get
        {
            lock (_steps)
                return _steps.OrderBy(step => step.StartMs).ThenBy(step => step.Name, StringComparer.Ordinal).ToArray();
        }
    }

    // Every step at once, since none needs another; the line it logs when done is the record of what it saved.
    public static PrepareConversation Start(
        string channel,
        string conversationId,
        IReadOnlyList<Work> work,
        AppLog? log = null,
        Func<long>? now = null,
        CancellationToken cancellationToken = default,
        Action<PrepareConversationBlocking>? onBlockingChanged = null)
    {
        var clock = Stopwatch.StartNew();
        var prepare = new PrepareConversation(channel ?? string.Empty, conversationId ?? string.Empty, now ?? (() => clock.ElapsedMilliseconds))
        {
            _onBlockingChanged = onBlockingChanged,
            _log = log
        };

        // Registered before anything runs, so a caller asking at once whether Prepare is blocked is told the truth.
        foreach (var item in (work ?? []).Where(item => item.Kind == PrepareConversationItemKind.Blocking))
        {
            prepare._blockingWork[item.Name] = item;
            prepare._blocking[item.Name] = new PrepareConversationBlocking(item.Name, PrepareConversationBlockingState.Resolving, string.Empty);
        }

        // Started here rather than inside one Task.Run, so a blocking run is tracked before a resolve can ask for a second.
        var runs = (work ?? []).Select(step =>
        {
            var run = Task.Run(() => prepare.RunAsync(step, cancellationToken));
            return step.Kind == PrepareConversationItemKind.Blocking ? prepare.TrackBlocking(step.Name, run) : run;
        }).ToArray();

        prepare.Completion = Task.Run(async () =>
        {
            await Task.WhenAll(runs).ConfigureAwait(false);
            prepare.FinishedMs = prepare._now();

            if (log is not null && prepare.Steps.Count > 0)
            {
                using var scope = AppLog.Turn(prepare.Channel, string.Empty);
                log.Info(prepare.Describe(), LogTypes.Prepare);
            }
        });

        return prepare;
    }

    private async Task RunAsync(Work work, CancellationToken cancellationToken)
    {
        long started = _now();
        PrepareConversationOutcome outcome = await RunItemAsync(work, cancellationToken).ConfigureAwait(false);

        lock (_steps)
            _steps.Add(new PrepareConversationStep(work.Name, started, _now() - started, outcome.Succeeded, outcome.SignInMs, outcome.InsideMs, outcome.Detail));
    }

    private async Task<PrepareConversationOutcome> RunItemAsync(Work work, CancellationToken cancellationToken)
    {
        TimeSpan limit = work.Timeout ?? StepTimeout;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);

        PrepareConversationOutcome outcome;
        try
        {
            outcome = work.Kind == PrepareConversationItemKind.Blocking && work.RunReporting is { } reporting
                ? await reporting(line => SetBlocking(work.Name, PrepareConversationBlockingState.Resolving, line), timeout.Token).ConfigureAwait(false)
                : await work.Run(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            outcome = new PrepareConversationOutcome(false, null, null, $"did not finish within {limit.TotalSeconds:0} s");
        }
        catch (Exception ex)
        {
            outcome = new PrepareConversationOutcome(false, null, null, FailureChain.Describe(ex));
        }

        if (work.Kind == PrepareConversationItemKind.Blocking)
            SetBlocking(work.Name, outcome.Succeeded ? PrepareConversationBlockingState.Ready : PrepareConversationBlockingState.Failed, outcome.Detail);

        return outcome;
    }

    // ---- blocking items ----------------------------------------------------------------------------

    // Every blocking item's latest status, in the order they were registered.
    public IReadOnlyList<PrepareConversationBlocking> Blocking
    {
        get
        {
            lock (_blockingGate)
                return _blocking.Values.ToArray();
        }
    }

    public bool HasBlockingItems
    {
        get
        {
            lock (_blockingGate)
                return _blocking.Count > 0;
        }
    }

    // True while any blocking item is still resolving, which is when a turn must wait and a person must be told.
    public bool IsBlocked
    {
        get
        {
            lock (_blockingGate)
                return _blocking.Values.Any(item => item.State == PrepareConversationBlockingState.Resolving);
        }
    }

    // Waits for every blocking item in flight; true when all of them ended ready.
    public async Task<bool> WaitForBlockingAsync(CancellationToken cancellationToken = default)
    {
        Task[] running;
        lock (_blockingGate)
            running = _blockingRuns.Values.ToArray();

        await Task.WhenAll(running).WaitAsync(cancellationToken).ConfigureAwait(false);

        lock (_blockingGate)
            return _blocking.Values.All(item => item.State == PrepareConversationBlockingState.Ready);
    }

    // Asked by a read elsewhere that found what a blocking item guards gone; an item already resolving is left to finish rather than run twice.
    // The re-run is not a new step of the conversation's record, which was written for second 0; it is logged on its own.
    public bool ResolveBlocking(CancellationToken cancellationToken = default)
    {
        var started = new List<Work>();
        lock (_blockingGate)
        {
            foreach (var item in _blockingWork.Values)
            {
                if (_blockingRuns.TryGetValue(item.Name, out var running) && !running.IsCompleted)
                    continue;

                _blocking[item.Name] = new PrepareConversationBlocking(item.Name, PrepareConversationBlockingState.Resolving, string.Empty);
                started.Add(item);
            }
        }

        foreach (var item in started)
        {
            Notify(item.Name);
            TrackBlocking(item.Name, Task.Run(async () =>
            {
                var outcome = await RunItemAsync(item, cancellationToken).ConfigureAwait(false);
                _log?.Info($"Prepare re-resolved {item.Name} for conversation {ConversationId}: {(outcome.Succeeded ? "ok" : "FAILED")} ({outcome.Detail})", LogTypes.Prepare);
            }));
        }

        return HasBlockingItems;
    }

    private Task TrackBlocking(string name, Task run)
    {
        lock (_blockingGate)
            _blockingRuns[name] = run;
        return run;
    }

    private void SetBlocking(string name, PrepareConversationBlockingState state, string line)
    {
        lock (_blockingGate)
            _blocking[name] = new PrepareConversationBlocking(name, state, line ?? string.Empty);
        Notify(name);
    }

    private void Notify(string name)
    {
        PrepareConversationBlocking current;
        lock (_blockingGate)
            current = _blocking[name];

        try
        {
            _onBlockingChanged?.Invoke(current);
        }
        catch (Exception ex)
        {
            // The listener is a window; its failure must not become the item's.
            _log?.Error($"Prepare could not report {name}: {FailureChain.Describe(ex)}");
        }
    }

    // The one line written to Logs per conversation: each step's time, and for a outcome how much of it was the sign-in and how much the function's own work.
    public string Describe()
    {
        var parts = Steps.Select(step =>
        {
            var detail = new List<string>();
            if (step.SignInMs is { } signIn)
                detail.Add($"sign-in {signIn} ms");
            if (step.InsideMs is { } inside)
                detail.Add($"inside the function {inside} ms");
            if (!string.IsNullOrWhiteSpace(step.Detail))
                detail.Add(step.Detail);

            string outcome = step.Succeeded ? "ok" : "FAILED";
            return detail.Count == 0
                ? $"{step.Name} {step.Ms} ms {outcome}"
                : $"{step.Name} {step.Ms} ms {outcome} ({string.Join(", ", detail)})";
        });

        string total = FinishedMs is { } finished ? $"{finished} ms" : "an unfinished time";
        return $"Prepared conversation {ConversationId} on {Channel} in {total}: {string.Join("; ", parts)}";
    }

    // Written into the turn's Payload.Timings, so a first turn says whether Prepare had finished and how far ahead of it.
    public JsonObject ForTurn()
    {
        long turnStartedMs = _now();
        var steps = new JsonArray();
        foreach (var step in Steps)
        {
            steps.Add(new JsonObject
            {
                ["Step"] = step.Name,
                ["StartMs"] = step.StartMs,
                ["Ms"] = step.Ms,
                ["Succeeded"] = step.Succeeded,
                ["SignInMs"] = step.SignInMs,
                ["InsideMs"] = step.InsideMs
            });
        }

        return new JsonObject
        {
            ["Finished"] = FinishedMs is not null,
            ["FinishedMs"] = FinishedMs,
            ["TurnStartedMs"] = turnStartedMs,
            ["Steps"] = steps
        };
    }

    // The steps both channels run: Analyze is warmed where it runs, and everything common is the Prepare function's, called through one client.
    // eve-documentation/DECISIONS.md#decision-what-every-channel-does-runs-once-in-the-function-app
    public static IReadOnlyList<Work> WorkFor(
        AnalyzeStore? analyze,
        string timeZone,
        PrepareClient? prepare)
    {
        var work = new List<Work>();

        // Blocking: every read and every turn's memory goes through the cluster the function starts, so nothing works until it is running.
        if (prepare is not null)
            work.Add(Work.Blocking(
                PrepareInTheFunctionApp,
                (report, cancellationToken) => prepare.PrepareUntilReadyAsync(report, cancellationToken),
                PrepareClient.GiveUpAfter + TimeSpan.FromMinutes(2)));

        // Warming: a slow first Analyze costs a turn time, not its answer.
        if (analyze is not null)
        {
            work.Add(new Work(WarmAnalyze, async cancellationToken =>
            {
                var analysis = await analyze.QueryAsync(AnalyzeSentence, DateTimeOffset.UtcNow, timeZone ?? string.Empty, cancellationToken).ConfigureAwait(false);
                int unread = analysis.Unread?.Count ?? 0;
                return unread == 0
                    ? PrepareConversationOutcome.Done($"{analysis.Findings.Count} findings")
                    : new PrepareConversationOutcome(false, null, null, $"{unread} Analyze rows could not be read");
            }));
        }

        return work;
    }
}
