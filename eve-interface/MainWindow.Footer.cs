using maas.Providers;
using maas.Data;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.ApplicationModel.DataTransfer;
using Azure.Core;
using maas.Azure;
using maas.Diagnostics;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Streams;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace maas;

// The status bar: the build, one status line (what is running, a recent failure, or the log sink's trouble) and the session.
public sealed partial class MainWindow
{
    private readonly FooterProgress _footerProgress = new();
    private DispatcherQueueTimer? _footerFailureExpiryTimer;
    private DispatcherQueueTimer? _logSinkRetryTimer;

    // The status bar names the conversation, because the New Conversation button beside it is what replaces one. The app run's own id stays
    // in the tooltip, where the Logs tab's grouping is explained. Each page's counts, kept while another page is shown and drawn in the
    // footer when it comes back.
    private readonly Dictionary<AppTab, string> _footerPageLines = new();

    private void SetFooterPageLine(AppTab tab, string line)
    {
        _footerPageLines[FooterPageOf(tab)] = line;
        if (_pageShown && FooterPageOf(_selectedTab) == FooterPageOf(tab))
            ShowFooterLine();
    }

    // Evaluation is drawn on History, its side bar's Evaluations button long hidden, so the two keep one page line; lines written for
    // Evaluations were never shown before.
    private static AppTab FooterPageOf(AppTab tab) => tab == AppTab.Evaluations ? AppTab.History : tab;

    private void ShowFooterLine()
    {
        if (AppStatusBar is null)
            return;
        string page = _pageShown && _footerPageLines.TryGetValue(FooterPageOf(_selectedTab), out var kept) ? kept : string.Empty;
        AppStatusBar.Line = FooterStatus.Combined(_footerProgress.Line(DateTimeOffset.Now), page);
    }

    private void UpdateSessionDisplay()
    {
        string shortSessionId = GetShortSessionId();
        if (!_footerPageLines.ContainsKey(AppTab.Logs))
            SetFooterPageLine(AppTab.Logs, $"Current session logs: {shortSessionId}");
    }

    // Every action begun on the footer is a Logs row when it starts, ends and fails, so what a person did is in Logs and not only on the screen.
    // A page's reads are left out, since Logs' own auto refresh would write a row every fifteen seconds; their failures are logged where they are described.
    private readonly Dictionary<int, (string Activity, System.Diagnostics.Stopwatch Clock)> _loggedFooterActivities = new();

    private int BeginFooterActivity(string activity) => BeginFooterActivity(activity, logged: true);

    private int BeginFooterActivity(string activity, bool logged)
    {
        int id = _footerProgress.Begin(activity);
        if (logged)
        {
            _loggedFooterActivities[id] = (activity, System.Diagnostics.Stopwatch.StartNew());
            _log.Info($"{activity}: started", LogTypes.Windows);
        }
        RenderFooterActivityStatus();
        return id;
    }

    private void UpdateFooterActivity(int id, string message)
    {
        _footerProgress.Update(id, message);

        RenderFooterActivityStatus();
    }

    private void CompleteFooterActivity(int id)
    {
        if (_loggedFooterActivities.Remove(id, out var logged))
            _log.Info($"{logged.Activity}: done, elapsed {(int)logged.Clock.Elapsed.TotalMinutes}:{logged.Clock.Elapsed.Seconds:00}s", LogTypes.Windows);
        _footerProgress.Complete(id);
        RenderFooterActivityStatus();
    }

    private void ReportFooterActivityFailure(string reason)
    {
        NoteFooterFailure(null, reason);
        RenderFooterActivityStatus();
    }

    private void FailFooterActivity(int id, string reason)
    {
        if (_loggedFooterActivities.Remove(id, out var logged))
            _log.Error($"{logged.Activity} failed: {reason}", LogTypes.Windows);
        NoteFooterFailure(id, reason);
        RenderFooterActivityStatus();
    }

    // A page's finished verdict, said once on the footer's line rather than again on the page.
    private void ReportFooterResult(string result)
    {
        _footerProgress.Report(result, DateTimeOffset.Now);
        ExpireFooterNews();
        RenderFooterActivityStatus();
    }

    // The bar is drawn again once the failure stops being news, so it clears without waiting for the next activity.
    private void NoteFooterFailure(int? activity, string failure)
    {
        _footerProgress.Fail(activity, failure, DateTimeOffset.Now);
        ExpireFooterNews();
    }

    private void ExpireFooterNews()
    {
        _footerFailureExpiryTimer ??= DispatcherQueue.CreateTimer();
        _footerFailureExpiryTimer.Stop();
        _footerFailureExpiryTimer.Interval = FooterStatus.FailureShownFor + TimeSpan.FromSeconds(1);
        _footerFailureExpiryTimer.IsRepeating = false;
        _footerFailureExpiryTimer.Tick -= FooterFailureExpired;
        _footerFailureExpiryTimer.Tick += FooterFailureExpired;
        _footerFailureExpiryTimer.Start();
    }

    private void FooterFailureExpired(DispatcherQueueTimer sender, object? args) => RenderFooterActivityStatus();

    private async Task RunFooterActivityAsync(string tab, string activity, Func<Task> work)
    {
        int id = BeginFooterActivity(activity, logged: false);
        try
        {
            await work().ConfigureAwait(true);
            CompleteFooterActivity(id);
        }
        catch (Exception ex)
        {
            FailFooterActivity(id, $"Failed: {DescribeReadFailure(tab, ex)}");
            throw;
        }
    }

    // At rest the footer is the dark window's blue a shade lighter, so a light colour on it is always news.
    private static string FooterThemeName(FooterState state) => state switch
    {
        FooterState.Running => StateTheme.Running,
        FooterState.Succeeded => StateTheme.Done,
        FooterState.Failed => StateTheme.Failed,
        _ => StateTheme.Resting,
    };

    // How far along the running work is, or null while it does not know; the bar fills to it.
    private void SetFooterProgress(double? fraction)
    {
        _footerProgress.Fraction = fraction;
        RenderFooterActivityStatus();
    }

    private void RenderFooterActivityStatus()
    {
        ShowFooterLine();
        if (AppStatusBar is null)
            return;
        AppStatusBar.State = FooterThemeName(_footerProgress.State(DateTimeOffset.Now));
        AppStatusBar.IsRunning = _footerProgress.BarShown;
        AppStatusBar.IsIndeterminate = _footerProgress.BarMoving;
        AppStatusBar.Percent = _footerProgress.BarPercent;
    }

    // Said on the screen as well as in the log, because the thing that has failed is the log.
    private void ReportLogSinkUnavailable(string reason)
    {
        _log.Error($"Event Hub capture is not available: {reason}. Transcripts, logs and memory feedback are not being captured.");
        _footerProgress.LogSinkLine = $"Logs are not reaching the Event Hub: {reason}";
        RenderFooterActivityStatus();
    }

    private void ClearLogSinkWarning()
    {
        _sendFailureReported = false;
        _logSinkRetryTimer?.Stop();
        _footerProgress.LogSinkLine = null;
        RenderFooterActivityStatus();
    }

    // A failed log sink can only update the bar; logging it would queue behind the sink that is stuck.
    // LogSinkHealth supplies the wording so every surface names the same condition.
    private void ReportLogSinkSendFailed(Exception failure)
    {
        if (_sendFailureReported)
            return;

        _sendFailureReported = true;
        _footerProgress.LogSinkLine = LogSinkHealth.FooterLine(_log.SinkDestination, failure, _log.Health(DateTimeOffset.Now));
        RenderFooterActivityStatus();
        RetryHeldLogsUntilSent();
    }

    // The log sends only when a line is logged, so a quiet app would keep "Logs held" up after Data Explorer is running;
    // retrying the held lines on a timer lets SinkRecovered clear it on its own.
    private void RetryHeldLogsUntilSent()
    {
        _logSinkRetryTimer ??= DispatcherQueue.CreateTimer();
        _logSinkRetryTimer.Interval = LogSinkHealth.HeldLogsRetryEvery;
        _logSinkRetryTimer.IsRepeating = true;
        _logSinkRetryTimer.Tick -= RetryHeldLogs;
        _logSinkRetryTimer.Tick += RetryHeldLogs;
        _logSinkRetryTimer.Start();
    }

    private void RetryHeldLogs(DispatcherQueueTimer sender, object? args) => _ = _log.DrainAsync();

    // Only the send warning is cleared here; a sink that never attached keeps its own line until it does.
    private void ClearLogSinkSendWarning()
    {
        if (_sendFailureReported)
            ClearLogSinkWarning();
    }

    private bool _sendFailureReported;

    private string GetShortSessionId()
    {
        return _sessionId.Length > 12 ? _sessionId[..12] : _sessionId;
    }
}
