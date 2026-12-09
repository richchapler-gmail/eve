using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using maas.Data;
using maas.Diagnostics;
using maas.Providers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas;

// The desktop's view of Prepare's blocking items: the footer's line while they resolve, and the one door a failed read uses to ask for them again.
// No popup: the footer says it.
public sealed partial class MainWindow
{
    // After a blocking item fails, a read does not ask again for this long, since auto-refreshing tabs would ask every minute.
    private static readonly TimeSpan BlockingRetryQuietPeriod = TimeSpan.FromMinutes(10);

    private DateTimeOffset _blockingFailedAt = DateTimeOffset.MinValue;

    // Only a prompt waits on memory; everything else carries on with Prepare's progress in the footer.
    // eve-documentation/DECISIONS.md#decision-only-a-waiting-prompt-is-held-while-data-explorer-starts
    private bool _promptWaitingOnMemory;
    private int? _prepareFooterActivity;
    private readonly Dictionary<string, Func<Task>> _refreshWhenPrepareReady = new(StringComparer.Ordinal);

    // The Prepare route beside fnGenerate on the same function app, signed in as the person; null when fnGenerate is not configured.
    private PrepareClient? CreatePrepareClient()
    {
        if (_generateClient is null || CreateFunctionAppTokenProvider() is not { } tokenProvider)
            return null;

        try
        {
            return new PrepareClient(PrepareClient.InvokeUriBeside(_generateClient.InvokeUri), tokenProvider);
        }
        catch (ArgumentException ex)
        {
            _log.Error($"Prepare is not configured: {ex.Message}");
            return null;
        }
    }

    // Called on Prepare's threads; read through a function because the first report can arrive before Start has returned.
    private void OnPrepareBlockingChanged(Func<PrepareConversation?> prepare, PrepareConversationBlocking item)
        => _ = DispatcherQueue.TryEnqueue(() => ShowPrepareBlocking(prepare(), item));

    private void ShowPrepareBlocking(PrepareConversation? prepare, PrepareConversationBlocking item)
    {
        // A conversation already replaced has nothing to show.
        if (prepare is null || !ReferenceEquals(prepare, _prepareConversation))
            return;

        switch (item.State)
        {
            case PrepareConversationBlockingState.Resolving when item.Line.Length > 0:
                ShowPrepareProgress(item.Line);
                break;

            case PrepareConversationBlockingState.Ready when !prepare.IsBlocked:
                // Refreshed only after a start was seen: a cluster found running means the failure was something else, and refreshing would loop on it.
                bool shown = _prepareFooterActivity is not null;
                EndPrepareProgress();
                if (shown)
                    _ = RefreshAfterPrepareReadyAsync();
                else
                    _refreshWhenPrepareReady.Clear();
                _ = RefreshViewsWaitingOnDataExplorerAsync();
                break;

            case PrepareConversationBlockingState.Failed:
                EndPrepareProgress();
                _blockingFailedAt = DateTimeOffset.Now;
                _refreshWhenPrepareReady.Clear();
                _log.Error($"Prepare could not resolve {item.Name}: {item.Line}");
                _ = ReportPrepareFailureAsync(prepare, item);
                break;
        }
    }

    // The store is asked before anyone is stopped: one that answers makes the failure a quiet footer line, and only one that does not holds a waiting prompt.
    // eve-documentation/DECISIONS.md#decision-a-desktop-turn-never-runs-without-memory-because-the-store-was-not-ready
    private async Task ReportPrepareFailureAsync(PrepareConversation prepare, PrepareConversationBlocking item)
    {
        try
        {
            var probe = await ProbeDataExplorerAsync(patient: false).ConfigureAwait(true);

            // A newer conversation, or a resolve asked since, has its own say.
            if (!ReferenceEquals(prepare, _prepareConversation)
                || !prepare.Blocking.Any(current => current.Name == item.Name && current.State == PrepareConversationBlockingState.Failed))
                return;

            switch (DataExplorerReadiness.ForPrepareFailure(probe, _promptWaitingOnMemory))
            {
                case PrepareFailureNotice.Quiet:
                    _log.Info($"Azure Data Explorer answers, so Prepare's failure to resolve {item.Name} blocks nothing.");
                    ReportFooterActivityFailure(DataExplorerReadiness.QuietPrepareFailureLine(item.Line));
                    break;

                case PrepareFailureNotice.Footer:
                    ReportFooterActivityFailure(item.Line);
                    break;

                case PrepareFailureNotice.HoldPrompt:
                    ShowBlockingFailure(item.Line);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Error($"Prepare's failure could not be weighed against a read of Azure Data Explorer: {FailureChain.Describe(ex)}");
            if (_promptWaitingOnMemory)
                ShowBlockingFailure(item.Line);
            else
                ReportFooterActivityFailure(item.Line);
        }
        finally
        {
            _ = RefreshViewsWaitingOnDataExplorerAsync();
        }
    }

    // True when the turn may run; otherwise the store did not answer even after Prepare was asked, and the prompt is held.
    // eve-documentation/DECISIONS.md#decision-a-desktop-turn-never-runs-without-memory-because-the-store-was-not-ready
    private async Task<bool> EnsureMemoryReadyForTurnAsync()
    {
        bool asked = false;
        _promptWaitingOnMemory = true;

        try
        {
            while (true)
            {
                var prepare = CurrentPrepare();
                var state = PrepareBlockingState(prepare);

                var probe = DataExplorerReadiness.ProbeBeforeTurn(state)
                    ? await ProbeDataExplorerAsync(patient: asked && state == PrepareConversationBlockingState.Ready).ConfigureAwait(true)
                    : DataExplorerProbe.NotConfigured;

                switch (DataExplorerReadiness.ForTurn(state, probe, asked))
                {
                    case TurnMemoryAction.Proceed:
                        return true;

                    case TurnMemoryAction.WaitForPrepare:
                        ShowBlockingLine(CurrentBlockingLine(prepare!));
                        await prepare!.WaitForBlockingAsync().ConfigureAwait(true);
                        asked = true;
                        break;

                    case TurnMemoryAction.ResolvePrepare:
                        prepare!.ResolveBlocking();
                        asked = true;
                        ShowBlockingLine(CurrentBlockingLine(prepare));
                        await prepare.WaitForBlockingAsync().ConfigureAwait(true);
                        break;

                    case TurnMemoryAction.Hold:
                        string line = prepare is null
                            ? PrepareStatusText.NoPrepareSentence
                            : prepare.Blocking.FirstOrDefault(item => item.State == PrepareConversationBlockingState.Failed)?.Line is { Length: > 0 } failed
                                ? failed
                                : DataExplorerReadiness.HoldLine;
                        _blockingFailedAt = DateTimeOffset.Now;
                        ShowBlockingFailure(line);
                        _log.Error($"The turn was held because Azure Data Explorer was not ready: {line}");
                        return false;
                }
            }
        }
        catch (Exception ex)
        {
            // Holding is the safe failure: the prompt goes back in the box, and nothing is answered without memory.
            _log.Error($"The turn could not confirm Azure Data Explorer was ready, so it was held: {ex}");
            ShowBlockingFailure(DataExplorerReadiness.HoldLine);
            return false;
        }
        finally
        {
            _promptWaitingOnMemory = false;
        }
    }

    // This conversation's Prepare; null when it has none, as when the Prepare route is not configured.
    private PrepareConversation? CurrentPrepare()
        => _prepareConversation is { HasBlockingItems: true } prepare && prepare.ConversationId == _conversationId ? prepare : null;

    // Resolving if any blocking item is, failed if any failed, ready otherwise; null with no Prepare.
    private static PrepareConversationBlockingState? PrepareBlockingState(PrepareConversation? prepare)
    {
        if (prepare is null)
            return null;

        var items = prepare.Blocking;
        if (items.Any(item => item.State == PrepareConversationBlockingState.Resolving))
            return PrepareConversationBlockingState.Resolving;

        return items.Any(item => item.State == PrepareConversationBlockingState.Failed)
            ? PrepareConversationBlockingState.Failed
            : PrepareConversationBlockingState.Ready;
    }

    private static string CurrentBlockingLine(PrepareConversation prepare)
        => prepare.Blocking.FirstOrDefault(item => item.State == PrepareConversationBlockingState.Resolving && item.Line.Length > 0)?.Line
            ?? PrepareStatusText.Checking;

    // How many times, and how far apart, a turn reads the store again after Prepare says it is running, since the started host's name can take a while to resolve.
    private const int PatientProbeAttempts = 6;
    private static readonly TimeSpan PatientProbeInterval = TimeSpan.FromSeconds(10);

    // One cheap read of the store before a turn; the stopped classifier decides whether Prepare can help.
    private async Task<DataExplorerProbe> ProbeDataExplorerAsync(bool patient)
    {
        if (_graphStore is not { } store)
            return DataExplorerProbe.NotConfigured;

        int attempts = patient ? PatientProbeAttempts : 1;
        var result = DataExplorerProbe.Failed;

        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30));
                await store.QueryAsync(DataExplorerReadiness.ProbeQuery, timeout.Token).ConfigureAwait(true);
                return DataExplorerProbe.Answered;
            }
            catch (Exception ex)
            {
                result = DataExplorerStoppedFailure.Matches(ex) ? DataExplorerProbe.Stopped : DataExplorerProbe.Failed;
                if (result != DataExplorerProbe.Stopped)
                {
                    _log.Error($"The readiness read of Azure Data Explorer failed, and not because the cluster is stopped: {FailureChain.Describe(ex)}");
                    return result;
                }
            }

            if (attempt < attempts)
                await Task.Delay(PatientProbeInterval).ConfigureAwait(true);
        }

        return result;
    }

    // ---- views that read Data Explorer ------------------------------------------------------------------

    // Set once the first sign-in has ended either way, and the live read's reconnect is still to come while this is set.
    private bool _signInSettled;
    private volatile bool _liveReadReconnectPending;

    // Views waiting for the store to be built or for Prepare to finish; each is read again then, and decides again.
    private readonly Dictionary<string, Func<Task>> _refreshWhenStoresReady = new(StringComparer.Ordinal);

    private bool IsStartupSettled
        => _signInSettled && !_liveDeploymentValues.IsRefreshing && !_liveReadReconnectPending && !_runtimeReconnectPending;

    // Null when the view may read; otherwise the one line it shows, having arranged to be read again. The not-configured line is the view's own.
    private string? DataExplorerWaitLine(string view, bool storeBuilt, Func<Task> refresh, string notConfiguredLine)
        => DataExplorerWaitLine(view, storeBuilt, refresh, notConfiguredLine, out _);

    private string? DataExplorerWaitLine(string view, bool storeBuilt, Func<Task> refresh, string notConfiguredLine, out DataExplorerViewState state)
    {
        var prepare = CurrentPrepare();
        state = DataExplorerReadiness.ForView(storeBuilt, prepare is { IsBlocked: true }, IsStartupSettled, _authService.Credential is not null);

        switch (state)
        {
            case DataExplorerViewState.Read:
                return null;

            case DataExplorerViewState.WaitForPrepare:
                _refreshWhenStoresReady[view] = refresh;
                ShowPrepareProgress(CurrentBlockingLine(prepare!));
                break;

            case DataExplorerViewState.WaitForStartup:
                _refreshWhenStoresReady[view] = refresh;
                _startupWaitFooterActivity ??= BeginFooterActivity(DataExplorerReadiness.WaitingForStartupLine);
                break;
        }

        // Empty while waiting: the footer's bar says so, so the page's line stays clear for its result.
        return DataExplorerReadiness.PageStatusLine(state, DataExplorerReadiness.LineFor(state, notConfiguredLine));
    }

    // Startup's wait on the footer, said once however many pages are waiting on it.
    private int? _startupWaitFooterActivity;

    // The same wait, with the page's status line handed back for a page that writes it somewhere other than where it returns.
    private string? PageWaitLine(string view, bool storeBuilt, Func<Task> refresh, string notConfiguredLine, out string statusLine)
    {
        string? line = DataExplorerWaitLine(view, storeBuilt, refresh, notConfiguredLine);
        statusLine = line ?? string.Empty;
        return line;
    }

    // Called when the stores are rebuilt and when Prepare is ready; a view still waiting registers itself again.
    private async Task RefreshViewsWaitingOnDataExplorerAsync()
    {
        if (_startupWaitFooterActivity is int startup)
            CompleteFooterActivity(startup);
        _startupWaitFooterActivity = null;

        if (_refreshWhenStoresReady.Count == 0 || CurrentPrepare() is { IsBlocked: true })
            return;

        var refreshes = _refreshWhenStoresReady.ToArray();
        _refreshWhenStoresReady.Clear();

        foreach (var (view, refresh) in refreshes)
        {
            try
            {
                await refresh().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _log.Error($"{view} could not be read again once Data Explorer was ready: {ex}");
            }
        }
    }

    // The one line a tab shows for a failed read; the whole exception goes to the log, never the screen.
    // A stopped cluster is handed to Prepare's blocking item, and the tab is refreshed when it is running.
    private string DescribeReadFailure(string tab, Exception exception, Func<Task>? refresh = null, bool log = true, Func<Exception, string>? describe = null)
    {
        if (log)
            _log.Error($"{tab} read failed: {exception}");

        if (!DataExplorerStoppedFailure.Matches(exception))
            return describe is not null ? describe(exception) : FailureChain.Describe(exception);

        if (!DispatcherQueue.HasThreadAccess)
        {
            _ = DispatcherQueue.TryEnqueue(() => AskPrepareForDataExplorer(tab, refresh));
            return DataExplorerStoppedFailure.Sentence;
        }

        return AskPrepareForDataExplorer(tab, refresh);
    }

    // Null when the read failed only because Data Explorer is stopped and Prepare is starting it: the footer's bar says so, and the page reads again
    // once it runs, so the page's own line stays clear rather than saying the wait a second time.
    private string? ReadFailureLine(string tab, Exception exception, Func<Task> refresh, Func<Exception, string>? describe = null)
    {
        string reason = DescribeReadFailure(tab, exception, refresh, describe: describe);
        return reason == DataExplorerStoppedFailure.Sentence ? null : reason;
    }

    private string AskPrepareForDataExplorer(string tab, Func<Task>? refresh)
    {
        if (refresh is not null)
            _refreshWhenPrepareReady[tab] = refresh;

        bool quiet = DateTimeOffset.Now - _blockingFailedAt < BlockingRetryQuietPeriod;

        if (_prepareConversation is not { HasBlockingItems: true } prepare)
        {
            if (!quiet)
            {
                _blockingFailedAt = DateTimeOffset.Now;
                ReportFooterActivityFailure(PrepareStatusText.NoPrepareSentence);
            }

            return PrepareStatusText.NoPrepareSentence;
        }

        if (!prepare.IsBlocked && !quiet)
            prepare.ResolveBlocking();

        return prepare.IsBlocked
            ? DataExplorerStoppedFailure.Sentence
            : prepare.Blocking.FirstOrDefault(item => item.State == PrepareConversationBlockingState.Failed)?.Line ?? DataExplorerStoppedFailure.Sentence;
    }

    private async Task RefreshAfterPrepareReadyAsync()
    {
        var refreshes = _refreshWhenPrepareReady.ToArray();
        _refreshWhenPrepareReady.Clear();

        foreach (var (tab, refresh) in refreshes)
        {
            try
            {
                await refresh().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                _log.Error($"{tab} could not be refreshed after Azure Data Explorer started: {ex}");
            }
        }
    }

    // ---- the footer line -----------------------------------------------------------------------------------

    // Progress goes to the footer, and to Deploy's banner.
    private void ShowPrepareProgress(string line)
    {
        if (_prepareFooterActivity is { } id)
            UpdateFooterActivity(id, line);
        else
            _prepareFooterActivity = BeginFooterActivity(line);

        // Deploy works while the cluster starts, so it says so above the list rather than covering it, and never over a failure's banner.
        if (DeployBannerBorder.Visibility == Visibility.Collapsed || _deployBannerShowsPrepare)
        {
            ShowDeployBanner(DataExplorerStoppedFailure.Sentence, line, DeployBannerTone.Waiting, () => _prepareFooterActivity is not null);
            _deployBannerShowsPrepare = true;
        }
    }

    private void EndPrepareProgress()
    {
        if (_prepareFooterActivity is not { } id)
            return;

        _prepareFooterActivity = null;
        CompleteFooterActivity(id);
        ClearDeployBannerIfCauseIsGone();
    }

    private void ShowBlockingLine(string line) => ShowPrepareProgress(line);

    // A prompt held, or a failure only a waiting prompt is told of, ends the progress line in the footer's red failure line.
    private void ShowBlockingFailure(string sentence)
    {
        EndPrepareProgress();
        ReportFooterActivityFailure(sentence);
    }

    // Second 0 of the conversation: the Prepare function readies what the turn needs, as the function app's identity, and this window only shows it.
    private void StartPrepareConversation()
    {
        // A reconnect joins this conversation's Prepare rather than starting a second, whose popup the first would leave stranded.
        if (_prepareConversation?.AlreadyPrepares(_conversationId) == true)
            return;

        var work = PrepareConversation.WorkFor(_analysisStore, SpeakerTimeZone(), CreatePrepareClient());

        PrepareConversation? started = null;
        started = PrepareConversation.Start(
            CostChannels.Windows, _conversationId, work, _log,
            onBlockingChanged: item => OnPrepareBlockingChanged(() => started, item));
        _prepareConversation = started;
    }
}
