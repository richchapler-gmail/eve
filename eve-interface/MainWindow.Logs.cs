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

// The Logs tab: reading log pages from Data Explorer or the local buffer, the type and level filters, auto refresh and copy.
public sealed partial class MainWindow
{
    private readonly ObservableCollection<LogRow> _logs = new();

    // The read rows stay separate from the expanded view, so opening a line never re-runs the query.
    private readonly List<LogRow> _logSource = new();

    private async void LogsTabButton_Click(object sender, RoutedEventArgs e)
    {
        await TabOpenWork.ShowThenRunAsync(
            () => ShowTab(AppTab.Logs),
            () => RunFooterActivityAsync("Logs", "Reading Logs", () => RefreshLogOverlayAsync()));
    }

    // Logs shown on one Type's lines; choosing the filter reads them, so a filter already on that Type is read again here.
    private void ShowLogsOf(string type)
    {
        ShowTab(AppTab.Logs);
        _logTypeChoice.Clear();
        _logTypeChoice.Add(type);
        FillLogFilters();
        _logTypeFilter = LogFilterJoined(_logTypeChoice, LogTypeChoices.Count);
        _ = RunFooterActivityAsync("Logs", "Reading Logs", () => RefreshLogOverlayAsync(LogRead.FromScratch));
    }

    // Says how current the view is, in the same words as Graph, because a stale view that looks live reads as a broken pipeline.
    private DateTimeOffset _logsReadAt;

    // Every row the tab is holding, newest first, kept across refreshes so a refresh reads only what
    // has landed since and Older reads only what sits below. See LogPage.
    private readonly LogPage _logPage = new();

    // Whether what is held came from Azure Data Explorer. The local buffer is handed over whole on every
    // read, so it is replaced rather than merged; merging it would redraw every line it already had.
    private bool _logsFromDataExplorer;

    private bool _logsRefreshInFlight;

    // A refresh tops up what is already there; Older past the rows held and a filter change say so.
    private enum LogRead
    {
        Newer,
        Older,
        FromScratch
    }

    private async Task RefreshLogOverlayAsync(LogRead direction = LogRead.Newer)
    {
        // Refreshes do not stack: the timer and the button both land here, and two overlapping reads would interleave writes to _logs.
        if (_logsRefreshInFlight)
            return;

        _logsRefreshInFlight = true;

        try
        {
            // Scroll position survives the refresh: rebuilding resets the ListView, so the offset is captured before and restored after. Type selection lives in _logTypeFilter and needs no handling.
            double savedOffset = LogScrollOffset();

            if (direction == LogRead.FromScratch)
            {
                _logSkip = 0;
                _logPage.Reset();
                _logsFromDataExplorer = false;
            }

            // NOTHING HELD MEANS A WHOLE PAGE, whichever way the caller asked. A cursor read against an
            // empty page would ask for rows newer than nothing and return the whole table.
            bool topUp = direction == LogRead.Newer && _logsFromDataExplorer && !_logPage.IsEmpty && !LogTimeRanges.Slides(_logTimeRange);
            bool deepen = direction == LogRead.Older && _logsFromDataExplorer && !_logPage.IsEmpty;

            var result = await GetLogEntriesForDisplayAsync(
                before: deepen ? _logPage.Oldest : null,
                after: topUp ? _logPage.TopUpCursor : null);

            // A top-up that found nothing new leaves the rows as drawn, because a redraw resets the list and the view jumps.
            bool unchanged = false;

            if (!result.FromDataExplorer)
            {
                // The local buffer arrives complete, so it replaces rather than merges.
                _logPage.Replace(result.Entries);
            }
            else if (topUp)
            {
                int added = _logPage.AddNewer(result.Entries);
                unchanged = added == 0;
                // A reader on an older page keeps the rows they were reading; the new ones land on the pages above.
                if (_logSkip > 0)
                    _logSkip += added;
            }
            else if (deepen)
            {
                _logPage.AddOlder(result.Entries);
            }
            else
            {
                _logPage.Replace(result.Entries);
            }

            if (result.Failed)
                ReportFooterActivityFailure("Unable to load logs from Data Explorer. " + result.SourceLabel);

            _logsFromDataExplorer = result.FromDataExplorer;
            _logsReadAt = DateTimeOffset.Now;

            if (!unchanged)
                RebuildLogRows(_logPage.Entries);

            // What is held and how current it is go under the table, at the left of its footer; where it was read from is said only when it is the
            // session's own buffer after a failed read.
            LogsFooter.ShowFacts(
                _logPage.Describe(DateTimeOffset.Now),
                _log.Health(DateTimeOffset.Now).Line,
                result.FromDataExplorer ? LogQuery.UpdatedLine(_logsReadAt) : LogQuery.FooterLine(result.SourceLabel, _logsReadAt).TrimEnd('.'));
            SetFooterPageLine(AppTab.Logs, string.Empty);

            if (!unchanged)
                RestoreLogScrollOffset(savedOffset);
        }
        finally
        {
            _logsRefreshInFlight = false;
        }
    }

    // Repeats are collapsed here rather than in the query, because consecutive is a property of the rendered order and the raw rows stay one query away.
    private void RebuildLogRows(IReadOnlyList<LogEntry> entries)
    {
        _logSource.Clear();
        _logSource.AddRange(LogRowView.CollapseRepeats(entries, _logTypeFilter, _logLevelFilter, _logSearch));
        DrawLogRows();
    }

    // The first row of the page on screen, counted from the newest row held, and how many rows a page holds.
    private int _logSkip;
    private int _logPageSize = RowPaging.UnmeasuredPageSize;
    private int _logRowsHeld;

    // The height a drawn row measured, so the page holds as many as the list really shows; zero until one is drawn.
    private double _logRowHeight;

    private int LogRowsThatFit()
        => RowPaging.RowsThatFit(LogListView.ActualHeight - 4, _logRowHeight > 0 ? _logRowHeight : RowPaging.EstimatedLogRowHeight, DataExplorerLogStore.MaxPageSize);

    // Once the rows are laid out, the first one's height and the list's own set the page; a page that holds too few or too many is drawn again.
    private void FitLogRowsToTheList()
    {
        if ((LogListView.ContainerFromIndex(0) as FrameworkElement)?.ActualHeight is > 0 and double height)
            _logRowHeight = height;
        if (LogRowsThatFit() != _logPageSize)
            DrawLogRows();
    }

    // Expansion changes which rows are drawn but not which were read, so opening a line re-runs this
    // and never the query above it. Only the page on screen is drawn.
    private void DrawLogRows()
    {
        _logs.Clear();
        var rows = LogRowView.Flatten(_logOldestFirst ? Enumerable.Reverse(_logSource) : _logSource).ToList();
        _logRowsHeld = rows.Count;
        _logPageSize = LogRowsThatFit();
        _logSkip = Math.Clamp(_logSkip, 0, Math.Max(0, rows.Count - 1));

        foreach (var row in rows.Skip(_logSkip).Take(_logPageSize))
        {
            // Banding is assigned after collapsing, over the rows actually drawn, so the shading tracks the rows the eye follows.
            row.IsAlternate = _logs.Count % 2 == 1;
            _logs.Add(row);
        }

        // Absorbed rows change DisplayMessage after the binding read it; re-seating the source avoids adding INotifyPropertyChanged to an immutable type.
        LogListView.ItemsSource = null;
        LogListView.ItemsSource = _logs;
        LogsFooter.RowsText = RowPaging.RowsShown(_logSkip, _logs.Count);
        LogsFooter.CanGoNewer = _logSkip > 0;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FitLogRowsToTheList);
    }

    private void LogsFooter_NewerClick(object? sender, EventArgs e)
    {
        _logSkip = Math.Max(0, _logSkip - _logPageSize);
        DrawLogRows();
    }

    // Older turns the page over the rows held, and reads the page below the oldest from Data Explorer only once they run out.
    private async void LogsFooter_OlderClick(object? sender, EventArgs e)
    {
        int next = _logSkip + _logPageSize;
        if (next < _logRowsHeld)
        {
            _logSkip = next;
            DrawLogRows();
            return;
        }
        int held = _logRowsHeld;
        await RunFooterActivityAsync("Logs", "Reading older Logs", () => RefreshLogOverlayAsync(LogRead.Older));
        if (_logRowsHeld > held)
        {
            _logSkip = next;
            DrawLogRows();
        }
    }

    // A taller or shorter list holds more or fewer rows; the page is drawn again from what is held, with no read.
    private void LogListView_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (LogsPanel.Visibility == Visibility.Visible && LogRowsThatFit() != _logPageSize)
            DrawLogRows();
    }

    // A selected summary opens its count, a detail row opens its detail; clearing selection lets the same row close itself.
    // A repeated row opens to its rows in place; any other row is shown whole in the pane below, as a test's detail once was.
    private void LogListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LogListView.SelectedItem is not LogRow row)
            return;

        if (row.CanExpand)
        {
            LogListView.SelectedItem = null;
            row.ToggleOpen();
            DrawLogRows();
            return;
        }
        ShowLogDetail(row);
    }

    private void ShowLogDetail(LogRow row)
    {
        ShowLogDetailHeading($"{row.DisplayTimestamp} · {row.Type} · {row.Level}", chosen: true);
        LogDetailFactsTextBlock.Text = string.Join(" · ", new[] { row.Source, row.Activity, row.Outcome, row.LogId }.Where(part => !string.IsNullOrWhiteSpace(part)));
        LogDetailTextBlock.Text = row.HasDetail ? row.Message + Environment.NewLine + Environment.NewLine + row.DetailText : row.Message;
        CopyLogDetailButton.IsEnabled = true;
        CloseLogDetailButton.IsEnabled = true;
    }

    private const string LogDetailEmpty = "Select row to see detail.";

    // A chosen row's heading is bold; the prompt before one is chosen reads as plain text.
    private void ShowLogDetailHeading(string text, bool chosen)
    {
        LogDetailHeadingTextBlock.Text = text;
        LogDetailHeadingTextBlock.FontWeight = chosen ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
    }

    private void CloseLogDetailButton_Click(object sender, RoutedEventArgs e)
    {
        ShowLogDetailHeading(LogDetailEmpty, chosen: false);
        LogDetailFactsTextBlock.Text = string.Empty;
        LogDetailTextBlock.Text = string.Empty;
        CopyLogDetailButton.IsEnabled = false;
        CloseLogDetailButton.IsEnabled = false;
        LogListView.SelectedItem = null;
    }

    private void CopyLogDetailButton_Click(object sender, RoutedEventArgs e)
        => CopyTextToClipboard(string.Join(Environment.NewLine,
            new[] { LogDetailHeadingTextBlock.Text, LogDetailFactsTextBlock.Text, LogDetailTextBlock.Text }.Where(part => part.Length > 0)), "the row's detail", sender);

    private async void RefreshLogsButton_Click(object sender, RoutedEventArgs e)
        => await RunFooterActivityAsync("Logs", "Reading Logs", () => RefreshLogOverlayAsync());

    // The timer runs only while the tab is on screen; see ShowTab. Short enough to watch a test run or an Update land, since rows reach
    // Data Explorer in ten-second batches.
    private static readonly TimeSpan LogsAutoRefreshInterval = TimeSpan.FromSeconds(15);

    private DispatcherTimer? _logsAutoRefreshTimer;

    private void LogsFooter_AutoRefreshToggled(object? sender, EventArgs e)
    {
        // A switch set on in XAML reports Toggled while the page loads; only a press while it is on screen starts or stops the timer.
        if (!LogsFooter.IsAutoRefreshLoaded)
            return;

        if (LogsFooter.IsAutoRefreshOn)
            StartLogsAutoRefresh();
        else
            StopLogsAutoRefresh();
    }

    private void StartLogsAutoRefresh()
    {
        if (_logsAutoRefreshTimer != null || !LogsFooter.IsAutoRefreshOn)
            return;

        _logsAutoRefreshTimer = new DispatcherTimer { Interval = LogsAutoRefreshInterval };
        // Quiet: a read every few seconds is not work a person waits on, so it never takes the status bar from a deploy or a test; a failed read still says so there.
        _logsAutoRefreshTimer.Tick += async (_, _) => await RefreshLogOverlayAsync();
        _logsAutoRefreshTimer.Start();
    }

    private void StopLogsAutoRefresh()
    {
        if (_logsAutoRefreshTimer == null)
            return;

        _logsAutoRefreshTimer.Stop();
        _logsAutoRefreshTimer = null;
    }

    // Reached through the visual tree because ListView exposes no scroll offset; a null ScrollViewer means the list is not realised and there is nothing to keep.
    private ScrollViewer? LogScrollViewer()
    {
        if (VisualTreeHelper.GetChildrenCount(LogListView) == 0)
            return null;

        var queue = new Queue<DependencyObject>();
        queue.Enqueue(LogListView);

        while (queue.Count > 0)
        {
            DependencyObject current = queue.Dequeue();

            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(current, i);

                if (child is ScrollViewer viewer)
                    return viewer;

                queue.Enqueue(child);
            }
        }

        return null;
    }

    private double LogScrollOffset() => LogScrollViewer()?.VerticalOffset ?? 0;

    private void RestoreLogScrollOffset(double offset)
    {
        if (offset <= 0)
            return;

        // Queued rather than applied inline: the rows are replaced but not laid out, so a scroll now would clamp to the old extent.
        DispatcherQueue.TryEnqueue(() => LogScrollViewer()?.ChangeView(null, offset, null, true));
    }

    // Which type the tab is showing; null is all of them, a nullable rather than an all sentinel so no filter cannot collide with a future Type.
    private string? _logTypeFilter;

    // The values the selector offers, lowercase because they are the literal Type values stored in the table; all first, then the four kinds in the order a row is most likely to be looked for.
    // The store translates the old pipeline value to extract, so nothing above it needs to know.
    private const string LogTypeFilterAll = LogTypes.FilterAll;

    private static readonly IReadOnlyList<string> LogTypeFilterValues = LogTypes.FilterValues;

    private void InitializeLogTypeFilter()
    {
        LogTypeHeaderFilter.Chosen = () => LogFilterFace(_logTypeChoice, LogTypeChoices.Count);
        LogLevelHeaderFilter.Chosen = () => LogFilterFace(_logLevelChoice, LogLevelChoices.Count);
        LogTypeHeaderFilter.Cleared += (_, _) => { _logTypeChoice.Clear(); FillLogFilters(); };
        LogLevelHeaderFilter.Cleared += (_, _) => { _logLevelChoice.Clear(); FillLogFilters(); };
        FillLogFilters();

        _logTimeRange = LogTimeRanges.Parse(LocalSetting.Read(LogTimeRangeSetting));
        LogTimeRangeComboBox.ItemsSource = LogTimeRanges.All.Select(LogTimeRanges.Label).ToArray();
        LogTimeRangeComboBox.SelectedIndex = LogTimeRanges.All.ToList().IndexOf(_logTimeRange);
    }

    // The span the tab reads and Copy carries, remembered per Windows user in LocalSettings.
    private const string LogTimeRangeSetting = "MAAS_LOGS_TIME_RANGE";

    private LogTimeRange _logTimeRange = LogTimeRanges.Default;

    // Where the last page read started, so the query shown is the one that ran, to the tick.
    private DateTimeOffset? _logPageSince;

    // When eve last started, which This session reads from.
    private static readonly DateTimeOffset LogSessionStartedAt = new(System.Diagnostics.Process.GetCurrentProcess().StartTime);

    // Where the chosen range starts now; read fresh on every query, so Last hour keeps moving.
    private DateTimeOffset? LogRangeSince()
        => LogTimeRanges.Since(_logTimeRange, DateTimeOffset.Now, LogSessionStartedAt,
            DisplayTimeZoneSettings.ResolveZone(DisplayClock.TimeZone) ?? TimeZoneInfo.Local);

    private async void LogTimeRangeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int index = LogTimeRangeComboBox.SelectedIndex;
        if (index < 0 || LogTimeRanges.All[index] == _logTimeRange)
            return;

        _logTimeRange = LogTimeRanges.All[index];
        LocalSetting.Write(LogTimeRangeSetting, _logTimeRange.ToString());

        // Paging resets with the range, because depth was measured against a different set of rows.
        await RunFooterActivityAsync("Logs", "Reading Logs", () => RefreshLogOverlayAsync(LogRead.FromScratch));
    }

    // Which level the tab is showing; null is all of them, the same nullable-not-sentinel shape as the type filter.
    private string? _logLevelFilter;

    private const string LogLevelFilterAll = LogLevels.FilterAll;

    private static readonly IReadOnlyList<string> LogLevelFilterValues = LogLevels.FilterValues;

    // What each multi-select holds, read into the filters only when Apply is pressed, so checking three boxes reads once.
    private readonly HashSet<string> _logTypeChoice = new(StringComparer.Ordinal);
    private readonly HashSet<string> _logLevelChoice = new(StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyList<string> LogTypeChoices => LogTypeFilterValues.Where(value => value != LogTypeFilterAll).ToArray();
    private static IReadOnlyList<string> LogLevelChoices => LogLevelFilterValues.Where(value => value != LogLevelFilterAll).ToArray();

    private void FillLogFilters()
    {
        Controls.CheckList.FillPane(LogTypeFilterPanel, "Every type", LogTypeChoices.Select(value => (value, value)).ToArray(), _logTypeChoice, () => LogTypeHeaderFilter.ShowChosen());
        Controls.CheckList.FillPane(LogLevelFilterPanel, "Every level", LogLevelChoices.Select(value => (value, value)).ToArray(), _logLevelChoice, () => LogLevelHeaderFilter.ShowChosen());
        LogTypeHeaderFilter.ShowChosen();
        LogLevelHeaderFilter.ShowChosen();
    }

    // None checked or all checked is no filter; otherwise the values joined as LogQuery reads them.
    private static string? LogFilterJoined(IReadOnlyCollection<string> chosen, int total)
        => chosen.Count == 0 || chosen.Count == total ? null : string.Join(",", chosen.OrderBy(value => value, StringComparer.Ordinal));

    // "ERROR, WARN" on the heading, "3 of 18" past two, nothing when it holds every row.
    private static string LogFilterFace(IReadOnlyCollection<string> chosen, int total)
        => chosen.Count == 0 || chosen.Count == total ? string.Empty : chosen.Count <= 2 ? string.Join(", ", chosen.OrderBy(value => value, StringComparer.Ordinal)) : $"{chosen.Count} of {total}";

    private async void LogFilterHeader_Applied(object? sender, EventArgs e)
    {
        _logTypeFilter = LogFilterJoined(_logTypeChoice, LogTypeChoices.Count);
        _logLevelFilter = LogFilterJoined(_logLevelChoice, LogLevelChoices.Count);

        // Paging resets with the filter, because depth was measured against a different set of rows.
        await RunFooterActivityAsync("Log", "Reading filtered logs from Data Explorer", () => RefreshLogOverlayAsync(LogRead.FromScratch));
    }

    // Search narrows the rows already read rather than reading again, so it answers as fast as it is applied.
    private TextFilter _logSearch = TextFilter.None;

    private void LogMessageHeaderFilter_Applied(object? sender, EventArgs e)
    {
        _logSearch = LogMessageHeaderFilter.TextFilter;
        RebuildLogRows(_logPage.Entries);
    }

    // Sorting reorders the rows already read, oldest first or newest first; paging still reads by time from the newest.
    private bool _logOldestFirst;

    private void LogTimeHeaderFilter_SortRequested(object? sender, bool descending)
    {
        _logOldestFirst = !descending;
        DrawLogRows();
    }

    // `before` reads the page below what is held and `after` reads what has landed above it; both null
    // is the first read of a page, which takes the newest screenful.
    private async Task<LogDisplayResult> GetLogEntriesForDisplayAsync(
        DateTimeOffset? before = null,
        DateTimeOffset? after = null)
    {
        string shortSessionId = GetShortSessionId();

        // The local buffer is always worth showing; a store not yet built, or a cluster starting, says so in the source line and reloads.
        string? waitLine = DataExplorerWaitLine("Log", _logStore is not null, () => RefreshLogOverlayAsync(LogRead.FromScratch),
            "Data Explorer logs are not configured");
        if (waitLine is not null || _logStore is null)
        {
            return new LogDisplayResult($"Local session logs: {shortSessionId}{(string.IsNullOrEmpty(waitLine) ? string.Empty : $" ({waitLine})")}", LocalBufferNewestFirst());
        }

        try
        {
            // No session scope: a log of what the system did is not scoped by who is reading it. See DataExplorerLogStore.QueryRecentAsync.
            var entries = await _logStore.QueryRecentAsync(
                rowCount: after is null ? DataExplorerLogStore.DefaultPageSize : LogPage.TopUpRowCount,
                type: _logTypeFilter,
                before: before,
                levelFilter: _logLevelFilter,
                after: after,
                since: _logPageSince = LogRangeSince());

            // A first empty read of the whole table shows the local buffer while batched rows catch up; an empty range is an answer, so it stays Data Explorer's.
            if (entries.Count == 0)
                return before == null && after == null && _logTimeRange == LogTimeRange.Everything
                    ? new LogDisplayResult($"Local session logs: {shortSessionId} (Data Explorer has no rows yet)", LocalBufferNewestFirst())
                    : new LogDisplayResult("Data Explorer logs", [], FromDataExplorer: true);

            return new LogDisplayResult("Data Explorer logs", entries, FromDataExplorer: true);
        }
        catch (Exception ex)
        {
            // The row keeps the whole message, which names the database, table and query; the banner takes the short form because the message is too long to read across the top.
            // Not logged: a persistent failure would add a line a minute and push out the narration it sits beside.
            string reason = DescribeReadFailure("Log", ex, () => RefreshLogOverlayAsync(LogRead.FromScratch), log: false, describe: LogQueryFailure.Reason);
            var entries = new List<LogEntry>
            {
                new(DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N"), LogLevels.Error, "Unable to load logs from Data Explorer. Showing local log buffer. " + ex.Message)
            };
            entries.AddRange(LocalBufferNewestFirst());

            // Not also written to _log: a persistent failure would add a line a minute and push out the narration it sits beside.
            string sourceLabel = LogQueryFailure.Banner(reason, shortSessionId);

            return new LogDisplayResult(
                sourceLabel,
                entries,
                reason);
        }
    }

    // The buffer is kept oldest-first as written; the fallback is reversed here rather than at the source, so no other reader sees a changed order.
    private IReadOnlyList<LogEntry> LocalBufferNewestFirst()
    {
        DateTimeOffset? since = LogRangeSince();
        var entries = _log.GetEntries().Where(entry => since is null || entry.Timestamp >= since).ToList();
        entries.Reverse();
        return entries;
    }

    private void LogCopyAccelerator_Invoked(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;

        if (LogListView.SelectedItem is LogRow row)
            CopyTextToClipboard(row.ToClipboardBlock(), "the selected log row");
        else
            CopyLogRun(null);
    }

    private void CopyLogButton_Click(object sender, RoutedEventArgs e)
    {
        CopyLogRun(sender);
    }

    private void CopyLogErrorsButton_Click(object sender, RoutedEventArgs e)
    {
        CopyLogRun(sender, LogLevels.Error);
    }

    // Copy reads the table at the moment it is pressed, every row in the range for the filters on screen, rather than the rows
    // already drawn, so a run logged after the tab opened is in the paste; the list is not touched, so the view stays put.
    private async void CopyLogRun(object? sender, string? level = null)
    {
        string? levelFilter = level ?? _logLevelFilter;
        try
        {
            var store = _logStore;
            Func<Task<IReadOnlyList<LogEntry>>> read = store is not null && _logsFromDataExplorer
                ? () => LogRowView.ReadAllAsync(
                    before => store.QueryRecentAsync(DataExplorerLogStore.MaxPageSize, _logTypeFilter, before, levelFilter: levelFilter, since: LogRangeSince()),
                    DataExplorerLogStore.MaxPageSize)
                : () => Task.FromResult(_logPage.Entries);

            var (text, count) = await LogRowView.CopyAsync(read, _logTypeFilter, levelFilter, _logSearch);
            CopyTextToClipboard(text, LogDetail.Plural(count, "log row"), sender);
        }
        catch (Exception ex)
        {
            ReportFooterActivityFailure("Copy could not write the logs to the clipboard. " + ex.Message);
            ConfirmCopy(sender, "Copy failed");
        }
    }
}
