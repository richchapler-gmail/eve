using eve.Providers;
using eve.Data;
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
using eve.Azure;
using eve.Diagnostics;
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

namespace eve;

// The Transcripts tab: search, paging, auto refresh and copy of recorded turns, and copying the current chat as a transcript.
public sealed partial class MainWindow
{
    // Set from the list's height on every read, so a page never runs past the fold; Older and Newer page through the rest.
    private int _transcriptsPageSize = RowPaging.UnmeasuredPageSize;
    private int _transcriptsSkip;
    private bool _transcriptsHasMore;
    // Set after InitializeComponent because markup initial values raise events mid-parse, while later controls are still null.
    // See eve-documentation/DECISIONS.md#platform-winui-surprises-that-cost-a-launch-or-a-keystroke.
    private bool _transcriptsControlsReady;
    private bool _transcriptsLoading;
    private DispatcherQueueTimer? _transcriptsAutoRefreshTimer;
    private readonly ObservableCollection<TranscriptRow> _transcripts = new();

    // The longest headline on a page is drawn across the row, less its margins, and every other row's bar to the same scale.
    private double TranscriptBarWidth() => Math.Max(300, TranscriptsListView.ActualWidth - 44);


    // Every channel's turns:
    private void PrepareTranscriptTimingControls()
    {
    }

    private static string TranscriptsChannel() => string.Empty;

    private async void TranscriptsTabButton_Click(object sender, RoutedEventArgs e)
    {
        await TabOpenWork.ShowThenRunAsync(
            () => ShowTab(AppTab.Transcripts),
            async () =>
            {
                // Tab entry is a fresh look at the table, so it starts at the newest page rather than
                // wherever the last visit left off.
                _transcriptsSkip = 0;
                await RunFooterActivityAsync("Transcript", "Reading recent transcript turns", () => RefreshTranscriptsAsync());
            });
    }

    // Auto-refresh runs only while the tab is on screen, since a hidden timer is a Kusto query nobody reads; ShowTab stops it.
    private void StartTranscriptsAutoRefresh()
    {
        if (TranscriptsFooter?.IsAutoRefreshOn != true)
            return;

        _transcriptsAutoRefreshTimer ??= DispatcherQueue.CreateTimer();
        _transcriptsAutoRefreshTimer.Interval = TimeSpan.FromSeconds(20);
        _transcriptsAutoRefreshTimer.IsRepeating = true;
        _transcriptsAutoRefreshTimer.Tick -= TranscriptsAutoRefreshTimer_Tick;
        _transcriptsAutoRefreshTimer.Tick += TranscriptsAutoRefreshTimer_Tick;
        _transcriptsAutoRefreshTimer.Start();
    }

    private void StopTranscriptsAutoRefresh() => _transcriptsAutoRefreshTimer?.Stop();

    private async void TranscriptsAutoRefreshTimer_Tick(DispatcherQueueTimer sender, object? args)
    {
        // Only the newest page auto-refreshes, because refreshing an older page would renumber or change the rows under the reader.
        if (_transcriptsSkip != 0 || _transcriptsLoading)
            return;

        await RunFooterActivityAsync("Transcript", "Refreshing transcript turns", () => RefreshTranscriptsAsync(quiet: true));
    }

    private async void TranscriptsFooter_AutoRefreshToggled(object? sender, EventArgs e)
    {
        if (!_transcriptsControlsReady)
            return;

        if (TranscriptsFooter.IsAutoRefreshOn)
        {
            StartTranscriptsAutoRefresh();
            await RunFooterActivityAsync("Transcript", "Reading recent transcript turns", () => RefreshTranscriptsAsync());
        }
        else
        {
            StopTranscriptsAutoRefresh();
        }
    }

    private async void RefreshTranscriptsButton_Click(object sender, RoutedEventArgs e)
    {
        // The user list's turn counts are read with the turns, or they lag behind the page.
        _ = FillOutputsUsersAsync();
        await RunFooterActivityAsync("Transcript", "Reading recent transcript turns", () => RefreshTranscriptsAsync());
    }

    private string _transcriptSearch = string.Empty;

    private async void TranscriptSearchBox_QuerySubmitted(Microsoft.UI.Xaml.Controls.AutoSuggestBox sender, Microsoft.UI.Xaml.Controls.AutoSuggestBoxQuerySubmittedEventArgs args)
        => await SearchTranscriptsAsync();

    private async Task SearchTranscriptsAsync()
    {
        if (_transcriptsLoading)
        {
            SetFooterPageLine(AppTab.Transcripts, "A transcript query is still running; search again when it finishes.");
            return;
        }
        _transcriptSearch = TranscriptSearchBox.Text.Trim();
        _transcriptsSkip = 0;
        await RunFooterActivityAsync("Transcript", "Searching all transcript turns", () => RefreshTranscriptsAsync());
    }

    // The row height last measured on screen, the tallest row on the page; zero until a page has been drawn.
    private double _transcriptRowHeight;

    private int TranscriptsRowsThatFit()
        => RowPaging.RowsThatFit(
            TranscriptsListView.ActualHeight - 4,
            _transcriptRowHeight > 0 ? _transcriptRowHeight : RowPaging.EstimatedTranscriptRowHeight,
            TranscriptStore.MaxPageSize);

    // After a page is drawn, its tallest row sets the page size; one more read follows only if the rows ran past the fold or left room for another.
    private void FitTranscriptsToTheList(bool afterRefit)
    {
        double tallest = Enumerable.Range(0, _transcripts.Count)
            .Select(index => (TranscriptsListView.ContainerFromIndex(index) as FrameworkElement)?.ActualHeight ?? 0)
            .DefaultIfEmpty(0)
            .Max();

        if (tallest <= 0)
            return;

        _transcriptRowHeight = tallest + 6;
        int fits = TranscriptsRowsThatFit();
        bool overflows = _transcripts.Count > fits;
        bool roomForMore = _transcripts.Count < fits && _transcriptsHasMore;

        if (!afterRefit && (overflows || roomForMore))
            _ = RunFooterActivityAsync("Transcript", "Fitting transcript rows to the page", () => RefreshTranscriptsAsync(quiet: true, refit: true));
    }

    private DispatcherQueueTimer? _transcriptsResizeTimer;

    // The list's width when the page was last drawn, so a resize that changes the bars' scale draws them again.
    private double _transcriptsReadWidth;

    // A resized window changes how many rows fit; the page is read again once the resizing has settled.
    private void TranscriptsListView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_transcriptsControlsReady || TranscriptsPanel.Visibility != Visibility.Visible)
            return;

        _transcriptsResizeTimer ??= DispatcherQueue.CreateTimer();
        _transcriptsResizeTimer.Interval = TimeSpan.FromMilliseconds(400);
        _transcriptsResizeTimer.IsRepeating = false;
        _transcriptsResizeTimer.Tick -= TranscriptsResizeTimer_Tick;
        _transcriptsResizeTimer.Tick += TranscriptsResizeTimer_Tick;
        _transcriptsResizeTimer.Start();
    }

    private async void TranscriptsResizeTimer_Tick(DispatcherQueueTimer sender, object? args)
    {
        // A new height changes how many rows fit; a new width changes the bars' scale.
        bool rowsChanged = TranscriptsRowsThatFit() != _transcriptsPageSize;
        bool widthChanged = Math.Abs(TranscriptsListView.ActualWidth - _transcriptsReadWidth) > 40;
        if ((rowsChanged || widthChanged) && !_transcriptsLoading)
            await RefreshTranscriptsAsync(quiet: true);
    }

    private async void TranscriptsFooter_NewerClick(object? sender, EventArgs e)
    {
        if (_transcriptsSkip == 0)
            return;

        _transcriptsSkip = Math.Max(_transcriptsSkip - _transcriptsPageSize, 0);
        await RefreshTranscriptsAsync();
    }

    private async void TranscriptsFooter_OlderClick(object? sender, EventArgs e)
    {
        if (!_transcriptsHasMore)
            return;

        _transcriptsSkip += _transcriptsPageSize;
        await RefreshTranscriptsAsync();
    }

    // Sends the turn back through send_event under its own ids and person, so embed_turn summarizes and embeds it; the row fills in on the next read.
    private async void TranscriptSummarizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TranscriptRow row } button)
            return;
        if (_transcribeClient is not { } client)
        {
            SetFooterPageLine(AppTab.Transcripts, "Summarize: sign in first");
            return;
        }
        button.IsEnabled = false;
        int activity = BeginFooterActivity("Summarizing");
        try
        {
            var outcome = await client.RecordAsync(TurnRecord.SentAgain(row.Timestamp, row.ConversationId, row.ExchangeId, row.TurnId, row.Channel, row.UserId,
                row.UserDisplayName, row.Prompt, row.PackedPrompt, row.Response, row.Model, row.AppVersion)).ConfigureAwait(true);
            if (outcome.Recorded)
            {
                _log.Info($"Summarize sent turn {row.TurnId} to embed_turn.");
                TranscriptRow.MarkSentToSummarize(row.ExchangeId);
                CompleteFooterActivity(activity);
                SetFooterPageLine(AppTab.Transcripts, "Summarize: sent, refresh in a minute");
            }
            else
            {
                _log.Error($"Summarize could not send turn {row.TurnId}: {outcome.Error}");
                FailFooterActivity(activity, $"Summarize failed: {outcome.Error}");
            }
        }
        catch (Exception ex)
        {
            _log.Error($"Summarize could not send turn {row.TurnId}: {ex.Message}");
            FailFooterActivity(activity, $"Summarize failed: {ex.Message}");
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async Task RefreshTranscriptsAsync(bool quiet = false, bool refit = false)
    {
        string? waitLine = PageWaitLine("Transcript", _transcriptStore is not null, () => RefreshTranscriptsAsync(),
                "Transcripts are not configured: no Data Explorer query URI is recorded or found live. Deploy Azure Data Explorer from the Deploy page.", out string statusLine);
        if (waitLine is not null || _transcriptStore is null)
        {
            _transcripts.Clear();
            _transcriptsHasMore = false;
            UpdateTranscriptsPagingButtons();
            SetFooterPageLine(AppTab.Transcripts, statusLine);
            return;
        }

        if (_transcriptsLoading)
            return;

        _transcriptsLoading = true;
        _transcriptsPageSize = TranscriptsRowsThatFit();
        TranscriptSearchBox.IsEnabled = false;
        RefreshTranscriptsButton.IsEnabled = false;
        TranscriptsFooter.CanGoNewer = false;
        TranscriptsFooter.CanGoOlder = false;

        // Quiet leaves rows and status alone until the new page arrives, so a timer tick never blanks the list.
        if (!quiet)
        {
            SetFooterPageLine(AppTab.Transcripts, string.Empty);
        }

        try
        {
            string channel = TranscriptsChannel();
            var userIds = OutputsUserIds();
            var page = await _transcriptStore.QueryTurnPageAsync(_transcriptsSkip, _transcriptsPageSize, search: _transcriptSearch, channel: channel, userIds: userIds);

            // A page beyond the end of the table would otherwise show an empty list with no
            // explanation. Walk back to the last page that has rows and say so.
            if (page.Items.Count == 0 && _transcriptsSkip > 0)
            {
                _transcriptsSkip = 0;
                page = await _transcriptStore.QueryTurnPageAsync(0, _transcriptsPageSize, search: _transcriptSearch, channel: channel, userIds: userIds);
            }

            long longest = page.Items.Select(turn => TurnTimingAnalysis.AnswerMs(turn.Timing) ?? 0).DefaultIfEmpty(0).Max();
            _transcriptsReadWidth = TranscriptsListView.ActualWidth;
            double pixelsPerSecond = longest > 0 ? TranscriptBarWidth() / (longest / 1000.0) : 0;

            var usualSummarizing = TranscriptExchange.UsualSummarizing(page.Items);
            _transcripts.Clear();
            foreach (var turn in page.Items)
                _transcripts.Add(TranscriptRow.From(turn, pixelsPerSecond, usualSummarizing));

            _transcriptsHasMore = page.HasMore;

            // Rows can lag a capture by a batching interval, so the footer says when this was read; the rows shown are the pager's.
            TranscriptsFooter.ShowFacts(
                page.Items.Count == 0 ? "No turns found" : "Newest first",
                page.Items.Count > 0 && !page.HasMore ? (string.IsNullOrEmpty(_transcriptSearch) ? "End of table" : "End of matches") : null,
                string.IsNullOrEmpty(_transcriptSearch) ? null : $"Search: {_transcriptSearch}",
                LogQuery.UpdatedLine(DateTimeOffset.Now));
            SetFooterPageLine(AppTab.Transcripts, string.Empty);
        }
        catch (Exception ex)
        {
            _transcripts.Clear();
            _transcriptsHasMore = false;
            string reason = DescribeReadFailure("Transcript", ex, () => RefreshTranscriptsAsync());
            // The table's own footer says the read failed, so an earlier "No turns found" is never left standing over an error.
            TranscriptsFooter.ShowFacts($"Not read: {reason}", null, null, LogQuery.UpdatedLine(DateTimeOffset.Now));
            SetFooterPageLine(AppTab.Transcripts, "Unable to load transcripts from Data Explorer. " + reason);
            ReportFooterActivityFailure("Unable to load transcripts from Data Explorer. " + reason);
        }
        finally
        {
            _transcriptsLoading = false;
            TranscriptSearchBox.IsEnabled = true;
            RefreshTranscriptsButton.IsEnabled = true;
            UpdateTranscriptsPagingButtons();
        }

        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => FitTranscriptsToTheList(refit));
    }

    private void UpdateTranscriptsPagingButtons()
    {
        TranscriptsFooter.CanGoNewer = _transcriptsSkip > 0;
        TranscriptsFooter.CanGoOlder = _transcriptsHasMore;
        TranscriptsFooter.RowsText = RowPaging.RowsShown(_transcriptsSkip, _transcripts.Count);
    }

    private void TranscriptCopyAccelerator_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;

        if (TranscriptsListView.SelectedItem is TranscriptRow row)
            CopyTextToClipboard(row.ToClipboardLine(), "the selected transcript row");
        else
            CopyTranscriptsRun(null);
    }

    private void CopyTranscriptsButton_Click(object sender, RoutedEventArgs e)
    {
        CopyTranscriptsRun(sender);
    }

    private void CopyTranscriptsRun(object? sender)
    {
        var builder = new StringBuilder();

        foreach (TranscriptRow row in _transcripts)
            builder.AppendLine(row.ToClipboardLine());

        CopyTextToClipboard(builder.ToString(), LogDetail.Plural(_transcripts.Count, "transcript row"), sender);
    }

    private static string FormatTranscriptTimestamp(DateTimeOffset timestamp)
    {
        return DisplayClock.Format(timestamp, "yyyy-MM-dd h:mm:ss tt");
    }
}
