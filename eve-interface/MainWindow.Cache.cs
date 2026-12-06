using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using eve.Data;
using Microsoft.UI.Xaml;

namespace eve;

// Data's Cache page: what the embedding cache holds, and check_cache asked of any text through the same function enrich_prompt calls.
// eve-documentation/DECISIONS.md#decision-one-embedding-cache-for-every-text
public sealed partial class MainWindow
{
    // A page of the newest texts, enough to see what the last turns cached, read a page at a time rather than the whole table.
    private const int CachePageSize = 50;

    private readonly ObservableCollection<CacheRowView> _cacheRows = new();
    private bool _cacheControlsReady;
    private int _cacheSkip;
    private string _cacheSearch = string.Empty;

    private async void CacheTabButton_Click(object sender, RoutedEventArgs e)
    {
        PrepareCacheControls();
        await TabOpenWork.ShowThenRunAsync(
            () => ShowTab(AppTab.Cache),
            () => RunFooterActivityAsync("Cache", "Reading the embedding cache", () => RefreshCacheAsync()));
    }

    private void PrepareCacheControls()
    {
        if (_cacheControlsReady)
            return;
        CacheListView.ItemsSource = _cacheRows;
        _cacheControlsReady = true;
    }

    private async Task RefreshCacheAsync()
    {
        PrepareCacheControls();
        string? waitLine = PageWaitLine("Cache", _graphStore is not null, () => RefreshCacheAsync(),
            "The cache is not configured: no Data Explorer query URI is recorded or found live. Deploy Azure Data Explorer from the Deploy page.", out string statusLine);
        if (waitLine is not null || _graphStore is null)
        {
            CacheSummaryTextBlock.Text = statusLine;
            CacheSummaryTextBlock.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            var summary = KustoTable.Read(await _graphStore.QueryAsync(TextCache.SummaryQuery, CancellationToken.None).ConfigureAwait(true)).FirstOrDefault();
            var newest = KustoTable.Read(await _graphStore.QueryAsync(TextCache.NewestQuery(_cacheSkip, CachePageSize, _cacheSearch), CancellationToken.None).ConfigureAwait(true));

            long texts = (long)(summary.Number("Texts") ?? 0);
            int dimensions = (int)(newest.FirstOrDefault().Number("Dimensions") ?? 0);
            // How much it holds is the table's, said under it, the vectors' size once rather than on every row.
            CacheFooter.ShowFacts(
                texts == 0 ? "Empty" : $"{texts:N0} texts, {dimensions:N0} dimensions each",
                texts == 0 ? null : $"Newest {DisplayClock.Format(summary.Time("Newest") ?? DateTimeOffset.MinValue, "yyyy-MM-dd HH:mm")}",
                string.IsNullOrEmpty(_cacheSearch) ? null : $"Search: {_cacheSearch}",
                LogQuery.UpdatedLine(DateTimeOffset.Now));
            SetFooterPageLine(AppTab.Cache, string.Empty);
            CacheSummaryTextBlock.Visibility = Visibility.Collapsed;

            _cacheRows.Clear();
            foreach (var row in newest.Take(CachePageSize))
                _cacheRows.Add(new CacheRowView(row.Text("Text") ?? string.Empty, row.Time("Created"), row.Text("Start") ?? string.Empty) { IsAlternate = _cacheRows.Count % 2 == 1 });
            CacheFooter.RowsText = RowPaging.RowsShown(_cacheSkip, _cacheRows.Count);
            CacheFooter.CanGoNewer = _cacheSkip > 0;
            CacheFooter.CanGoOlder = newest.Count > CachePageSize;
        }
        catch (Exception ex)
        {
            string? reason = ReadFailureLine("Cache", ex, () => RefreshCacheAsync());
            CacheSummaryTextBlock.Text = reason is null ? string.Empty : "Unable to read the cache from Data Explorer. " + reason;
            CacheSummaryTextBlock.Visibility = Visibility.Visible;
            if (reason is not null)
                ReportFooterActivityFailure("Unable to read the cache from Data Explorer. " + reason);
        }
    }

    private async void CacheFooter_NewerClick(object? sender, EventArgs e)
    {
        _cacheSkip = Math.Max(0, _cacheSkip - CachePageSize);
        await RefreshCacheAsync();
    }

    private async void CacheFooter_OlderClick(object? sender, EventArgs e)
    {
        _cacheSkip += CachePageSize;
        await RefreshCacheAsync();
    }

    // The search reads every cached text and starts again at the newest page.
    private async void CacheSearchBox_QuerySubmitted(Microsoft.UI.Xaml.Controls.AutoSuggestBox sender, Microsoft.UI.Xaml.Controls.AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _cacheSearch = (args.QueryText ?? string.Empty).Trim();
        _cacheSkip = 0;
        await RefreshCacheAsync();
    }

    private async void CacheCheckButton_Click(object sender, RoutedEventArgs e)
    {
        string text = CacheCheckTextBox.Text.Trim();
        if (text.Length == 0)
        {
            CacheCheckResultTextBlock.Text = "Write a text first.";
            return;
        }
        if (_graphStore is null)
        {
            CacheCheckResultTextBlock.Text = "Data Explorer is not connected yet.";
            return;
        }

        CacheCheckButton.IsEnabled = false;
        try
        {
            var vectors = TextCache.ReadVectors(KustoTable.ReadObjects(await _graphStore.QueryAsync(TextCache.CheckQuery([text]), CancellationToken.None).ConfigureAwait(true)));
            CacheCheckResultTextBlock.Text = vectors.TryGetValue(text, out var vector)
                ? $"Cached: {TextCache.Shown(vector)}"
                : "Not cached: enrich_prompt would embed it and append it.";
        }
        catch (Exception ex)
        {
            CacheCheckResultTextBlock.Text = "check_cache failed. " + ex.Message;
        }
        finally
        {
            CacheCheckButton.IsEnabled = true;
        }
    }
}

// One cached text on the Cache page, a row: the text, when it arrived and its vector's first numbers, and whether it takes the alternate band.
public sealed class CacheRowView(string text, DateTimeOffset? created, string start)
{
    public string Text { get; } = text;
    public string Created { get; } = created is { } at ? DisplayClock.Format(at, "yyyy-MM-dd HH:mm") : "unknown time";
    public string Start { get; } = start.Length > 0 ? start + " …" : string.Empty;
    public bool IsAlternate { get; init; }
}
