using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Deploy;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace maas;

// Data's Chunks page: the medallion, every chunk with its tier, newest said first, a page at a time.
public sealed partial class MainWindow
{
    private const int ChunksPageSize = 50;

    private readonly ObservableCollection<ChunkRowView> _chunkRows = new();
    private bool _chunksControlsReady;
    private int _chunksSkip;
    private string _chunksSearch = string.Empty;

    private async void ChunksTabButton_Click(object sender, RoutedEventArgs e)
    {
        PrepareChunksControls();
        await TabOpenWork.ShowThenRunAsync(
            () => ShowTab(AppTab.Chunks),
            () => RunFooterActivityAsync("Chunks", "Reading the chunks", () => RefreshChunksAsync()));
    }

    private void PrepareChunksControls()
    {
        if (_chunksControlsReady)
            return;
        ChunksListView.ItemsSource = _chunkRows;
        ChunksTierComboBox.ItemsSource = ChunkTiers.Choices;
        ChunksTierComboBox.SelectedIndex = 0;
        _chunksControlsReady = true;
    }

    // Starts a run of the fold pipeline, the same the Data Factory runs hourly, so a fold by hand is the scheduled one run now.
    // eve-documentation/DECISIONS.md#decision-silver-chunks-fold-hourly-a-few-at-a-time-in-the-data-factory
    private async void FoldChunksButton_Click(object sender, RoutedEventArgs e)
    {
        FoldChunksButton.IsEnabled = false;
        int activity = BeginFooterActivity("Folding chunks");
        try
        {
            var context = BuildDeployContext();
            var credential = await GetDeploymentUserCredentialAsync(context, CancellationToken.None).ConfigureAwait(true);
            using var http = await DeployArmCredential.CreateClientAsync(credential, TimeSpan.FromSeconds(60), CancellationToken.None).ConfigureAwait(true);
            string uri = TrialRequests.CreateRunUri(DeployDataFactoryPipelines.FactoryId(context), DeployDataFactoryFoldPipeline.PipelineName(context), DeployDataFactoryPipelines.ApiVersion);
            using var response = await http.PostAsync(uri, new System.Net.Http.StringContent("{}", System.Text.Encoding.UTF8, "application/json")).ConfigureAwait(true);
            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"{(int)response.StatusCode} {response.ReasonPhrase}: {DeployArm.Trim(body)}"
                    + (response.StatusCode == System.Net.HttpStatusCode.NotFound ? " Run the Data Factory Fold Pipeline row on Deploy." : string.Empty));
            _log.Info($"Fold chunks started in {context.DataFactoryName}: {DeployArm.Trim(body)}");
            CompleteFooterActivity(activity);
            SetFooterPageLine(AppTab.Chunks, $"Folding chunks: started, at most {ChunkFolding.NewPerRun} new Silver, Refresh in a minute");
        }
        catch (Exception exception)
        {
            _log.Error("Folding chunks failed: " + exception.Message);
            FailFooterActivity(activity, "Folding chunks failed: " + exception.Message);
        }
        finally
        {
            FoldChunksButton.IsEnabled = true;
        }
    }

    private async Task RefreshChunksAsync()
    {
        PrepareChunksControls();
        string? waitLine = PageWaitLine("Chunks", _graphStore is not null, () => RefreshChunksAsync(),
            "Chunks are not configured: no Data Explorer query URI is recorded or found live. Deploy Azure Data Explorer from the Deploy page.", out string statusLine);
        if (waitLine is not null || _graphStore is null)
        {
            ChunksSummaryTextBlock.Text = statusLine;
            ChunksSummaryTextBlock.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            var counts = KustoTable.Read(await _graphStore.QueryAsync(ChunkTiers.CountQuery, CancellationToken.None).ConfigureAwait(true))
                .ToDictionary(row => row.Text("Tier") ?? string.Empty, row => (long)(row.Number("Chunks") ?? 0), StringComparer.Ordinal);
            var page = KustoTable.Read(await _graphStore.QueryAsync(ChunkTiers.PageQuery(_chunksSkip, ChunksPageSize, _chunksSearch, _chunksTier), CancellationToken.None).ConfigureAwait(true));

            ChunksFooter.ShowFacts(
                ChunkTiers.CountsLine(counts),
                string.IsNullOrEmpty(_chunksSearch) ? null : $"Search: {_chunksSearch}",
                LogQuery.UpdatedLine(DateTimeOffset.Now));
            SetFooterPageLine(AppTab.Chunks, string.Empty);
            ChunksSummaryTextBlock.Visibility = Visibility.Collapsed;

            _chunkRows.Clear();
            foreach (var row in page.Take(ChunksPageSize))
                _chunkRows.Add(new ChunkRowView(row.Text("Tier") ?? string.Empty, row.Text("Who") ?? string.Empty, row.Text("Kind") ?? string.Empty, row.Text("Chunk") ?? string.Empty,
                    (long)(row.Number("Folded") ?? 0), row.Time("LastTurn"), (long)(row.Number("Turns") ?? 0)) { IsAlternate = _chunkRows.Count % 2 == 1 });
            ChunksFooter.RowsText = RowPaging.RowsShown(_chunksSkip, _chunkRows.Count);
            ChunksFooter.CanGoNewer = _chunksSkip > 0;
            ChunksFooter.CanGoOlder = page.Count > ChunksPageSize;
        }
        catch (Exception ex)
        {
            string? reason = ReadFailureLine("Chunks", ex, () => RefreshChunksAsync());
            ChunksSummaryTextBlock.Text = reason is null ? string.Empty : "Unable to read the chunks from Data Explorer. " + reason;
            ChunksSummaryTextBlock.Visibility = Visibility.Visible;
            if (reason is not null)
                ReportFooterActivityFailure("Unable to read the chunks from Data Explorer. " + reason);
        }
    }

    private async void ChunksFooter_NewerClick(object? sender, EventArgs e)
    {
        _chunksSkip = Math.Max(0, _chunksSkip - ChunksPageSize);
        await RefreshChunksAsync();
    }

    private async void ChunksFooter_OlderClick(object? sender, EventArgs e)
    {
        _chunksSkip += ChunksPageSize;
        await RefreshChunksAsync();
    }

    private string _chunksTier = ChunkTiers.Everyone;

    private async void ChunksTierComboBox_SelectionChanged(object sender, Microsoft.UI.Xaml.Controls.SelectionChangedEventArgs e)
    {
        string chosen = ChunksTierComboBox.SelectedItem as string ?? ChunkTiers.Everyone;
        if (!_chunksControlsReady || chosen == _chunksTier)
            return;
        _chunksTier = chosen;
        _chunksSkip = 0;
        await RunFooterActivityAsync("Chunks", "Reading the chunks", () => RefreshChunksAsync());
    }

    private async void ChunksTextHeaderFilter_Applied(object? sender, EventArgs e)
    {
        _chunksSearch = ChunksTextHeaderFilter.TextFilter.Value;
        _chunksSkip = 0;
        await RefreshChunksAsync();
    }
}

// One chunk on the Chunks page: its tier as a badge in the tier's colour, whose words it reads, its kind and words, how many Bronze chunks it
// stands for, its newest turn, and its turns.
public sealed class ChunkRowView(string tier, string who, string kind, string chunk, long folded, DateTimeOffset? lastTurn, long turns)
{
    public string Tier { get; } = tier;
    public Brush TierBrush { get; } = ChunkTierBrushConverter.Of(tier);
    public string Who { get; } = who;
    public string Kind { get; } = kind;
    public string Chunk { get; } = chunk;
    public string Folded { get; } = folded.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    public string LastTurn { get; } = lastTurn is { } at ? DisplayClock.Format(at, "yyyy-MM-dd HH:mm") : string.Empty;
    public string Turns { get; } = turns.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    public bool IsAlternate { get; init; }
}
