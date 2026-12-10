using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Providers;
using maas.Deploy;
using maas.Import;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas;

// Locations, every place GeoNames holds nested by what holds it, and GeoNames, their source, drawn on Sources beside the lexicons.
// eve-documentation/DECISIONS.md#decision-locations-are-recognized-offline-from-a-lexicon
public sealed partial class MainWindow
{
    private async void LocationsTabButton_Click(object sender, RoutedEventArgs e)
    {
        WireGeoNamesBar();
        await TabOpenWork.ShowThenRunAsync(
            () => ShowTab(AppTab.Locations),
            () => RunFooterActivityAsync("Locations", "Reading GeoNames and its places", () => Task.WhenAll(RefreshGeoNamesSourceAsync(), RefreshLocationsAsync())));
    }

    private async Task RefreshGeoNamesSourceAsync(CancellationToken cancellationToken = default)
    {
        string? waitLine = DataExplorerWaitLine("Sources", _graphStore is not null, () => RefreshGeoNamesSourceAsync(),
            "Data Explorer is not configured, so GeoNames cannot be read.");
        if (waitLine is not null || _graphStore is null)
        {
            ShowGeoNamesStatus(waitLine ?? "Data Explorer is not configured, so GeoNames cannot be read.");
            return;
        }
        try
        {
            var counts = KustoTable.Read(await _graphStore.QueryAsync(GeoNamesLocations.LevelCountsQuery, cancellationToken).ConfigureAwait(true))
                .Select(row => new TypeCount(row.Text("Level") ?? string.Empty, int.TryParse(row.Text("Names"), out int names) ? names : 0)).ToList();
            ShowGeoNamesBox(counts);
        }
        catch (Exception exception)
        {
            string? reason = ReadFailureLine("Sources", exception, () => RefreshGeoNamesSourceAsync());
            ShowGeoNamesStatus(reason is null ? string.Empty : $"GeoNames could not be read: {reason}");
        }
    }

    private async Task RefreshLocationsAsync(CancellationToken cancellationToken = default)
    {
        string? waitLine = DataExplorerWaitLine("Locations", _graphStore is not null, () => RefreshLocationsAsync(),
            "Data Explorer is not configured, so the places cannot be read.");
        if (waitLine is not null || _graphStore is null)
        {
            LocationsStatusTextBlock.Text = waitLine ?? "Data Explorer is not configured, so the places cannot be read.";
            return;
        }
        try
        {
            var places = KustoTable.Read(await _graphStore.QueryAsync(GeoNamesLocations.EveryPlaceQuery, cancellationToken).ConfigureAwait(true))
                .Select(row => new PlaceCount(row.Text("Location") ?? string.Empty, row.Text("Level") ?? string.Empty, row.Text("Country") ?? string.Empty,
                    row.Text("Continent") ?? string.Empty)).ToList();
            LocationsTreeHost.Children.Clear();
            LocationsStatusTextBlock.Text = places.Count == 0
                ? "GeoNames is not imported; Import it on Sources, and every place it holds is listed here."
                : $"{places.Count:N0} places GeoNames holds; press a place for what it holds.";
            ShowPlaceLevel(GeoNamesLocations.Nest(places), 0);
        }
        catch (Exception exception)
        {
            string? reason = ReadFailureLine("Locations", exception, () => RefreshLocationsAsync());
            LocationsStatusTextBlock.Text = reason is null ? string.Empty : $"The places could not be read: {reason}";
        }
    }

    // One line of pills a level: the continents, then the countries of the continent pressed, then the regions of the country pressed; pressing a
    // place shows what it holds on the line beneath and closes any deeper line.
    private void ShowPlaceLevel(IReadOnlyList<PlaceNest> places, int level)
    {
        while (LocationsTreeHost.Children.Count > level)
            LocationsTreeHost.Children.RemoveAt(LocationsTreeHost.Children.Count - 1);
        if (places.Count == 0)
            return;
        var line = new Controls.WrapPanel { ColumnGap = 6, RowGap = 6, Margin = new Thickness(level * 16, 0, 0, 0) };
        foreach (var place in places)
        {
            var pill = Pill(place.Holds.Count > 0 ? $"{place.Name} ›" : place.Name);
            if (place.Holds.Count > 0)
                pill.Tapped += (_, _) =>
                {
                    foreach (var other in line.Children.OfType<Border>())
                        ShowPlaceChosen(other, false);
                    ShowPlaceChosen(pill, true);
                    ShowPlaceLevel(place.Holds, level + 1);
                };
            line.Children.Add(pill);
        }
        LocationsTreeHost.Children.Add(line);
    }

    // The place pressed on each line is filled, so the path from continent to region reads at a glance.
    private static void ShowPlaceChosen(Border pill, bool chosen)
    {
        pill.Background = StyleBrushes.Named(chosen ? "RowBoxBrush" : "CalloutBrush");
        if (pill.Child is TextBlock text)
            text.Foreground = chosen ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White) : StyleBrushes.Named("TableNameBrush");
    }

    // GeoNames' box, drawn as a lexicon's: its names by kind, and its badge from what is on this machine and in Data Explorer.
    private void ShowGeoNamesBox(IReadOnlyList<TypeCount> counts)
    {
        GeoNamesCountsChart.Parts = counts;
        ShowPanelOrChart(GeoNamesCountsPanel, GeoNamesCountsChart, GrafanaPanelAddress.For(GetGrafanaEndpoint(), GrafanaPanelAddress.LocationsDashboard, GrafanaPanelAddress.GeoNamesPanel));
        GeoNamesCountsBorder.Visibility = counts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _geoNamesImported = counts.Count > 0;
        ShowGeoNamesBadge();
    }

    private void ShowGeoNamesBadge()
    {
        var (state, text) = Controls.CheckedRows.SourceBadge(ImportGeoNames.IsDownloaded(DownloadsFolder()), _geoNamesImported, _geoNamesRunning, string.Empty, _geoNamesFailed);
        GeoNamesBadge.State = state;
        GeoNamesBadge.Text = text;
        GeoNamesBadge.IsBusy = _geoNamesRunning != Controls.SourceStep.None;
    }

    private bool? _geoNamesImported;
    private Controls.SourceStep _geoNamesRunning;
    private bool _geoNamesFailed;
    private readonly GeoNamesRow _geoNamesRow = new();

    // The box's check box and the bar's: one row, so the bar's Download, Import and Purge act on GeoNames as Words' bar acts on a lexicon.
    private void GeoNamesCheckBox_Click(object sender, RoutedEventArgs e) => _geoNamesRow.IsChecked = GeoNamesCheckBox.IsChecked == true;

    private bool _geoNamesBarWired;

    private void WireGeoNamesBar()
    {
        if (_geoNamesBarWired)
            return;
        _geoNamesBarWired = true;
        GeoNamesBar.Rows = [_geoNamesRow];
        _geoNamesRow.PropertyChanged += (_, _) => GeoNamesCheckBox.IsChecked = _geoNamesRow.IsChecked;
        GeoNamesBar.DownloadClick += async (_, _) => await RunGeoNamesBarAsync(DownloadGeoNamesAsync);
        GeoNamesBar.ImportClick += async (_, _) => await RunGeoNamesBarAsync(ImportGeoNamesAsync);
        GeoNamesBar.PurgeClick += async (_, _) => await PurgeGeoNamesCheckedAsync();
    }

    private async Task RunGeoNamesBarAsync(Func<Task> step)
    {
        if (!_geoNamesRow.IsChecked)
            return;
        GeoNamesBar.IsWorking = true;
        try { await step(); }
        finally { GeoNamesBar.IsWorking = false; }
        await RefreshGeoNamesSourceAsync();
    }

    private async Task PurgeGeoNamesCheckedAsync()
    {
        if (!_geoNamesRow.IsChecked)
            return;
        var dialog = new ContentDialog
        {
            Title = "Purge GeoNames?",
            Content = "Its place names leave Data Explorer and this machine, so no new turn's places are recognized until it is imported again; the places already recognized stay.",
            PrimaryButtonText = "Purge",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await RunGeoNamesBarAsync(PurgeGeoNamesAsync);
    }

    // A step on GeoNames from the bar, its badge saying what runs, its failure kept on the badge until the next step.
    private async Task RunGeoNamesStepAsync(Controls.SourceStep step, string activity, Func<DataExplorerClient?, DataExplorerClient?, SourceStepLog, Task<string>> run, bool needsDataExplorer)
    {
        string? queryUri = GetKustoQueryUri();
        string database = GetKustoDatabase();
        if (needsDataExplorer && (string.IsNullOrWhiteSpace(queryUri) || _authService.Credential is null))
        {
            ShowGeoNamesStatus(DataExplorerNotReady);
            return;
        }
        _geoNamesRunning = step;
        _geoNamesFailed = false;
        ShowGeoNamesBadge();
        var log = new SourceStepLog(line => DispatcherQueue.TryEnqueue(() => ShowGeoNamesStatus(line)), _log, $"Sources {activity}");
        int footer = BeginFooterActivity(activity);
        try
        {
            DataExplorerClient? kusto = needsDataExplorer ? new DataExplorerClient(queryUri!, database, _authService.Credential!, log) : null;
            DataExplorerClient? ingestion = needsDataExplorer ? new DataExplorerClient(BulkIngestCommands.IngestionEndpoint(queryUri!), database, _authService.Credential!, log) : null;
            string done = await Task.Run(() => run(kusto, ingestion, log)).ConfigureAwait(true);
            CompleteFooterActivity(footer);
            ShowGeoNamesStatus(done);
        }
        catch (Exception exception)
        {
            string reason = BulkIngestCommands.RemoveSignatures(exception.Message);
            _log.Error($"Sources {activity} failed: {BulkIngestCommands.RemoveSignatures(exception.ToString())}");
            ShowGeoNamesStatus($"{activity} failed: {reason}");
            _geoNamesFailed = true;
            FailFooterActivity(footer, $"{activity} failed: {reason}");
        }
        finally
        {
            _geoNamesRunning = Controls.SourceStep.None;
            ShowGeoNamesBadge();
        }
    }

    private Task DownloadGeoNamesAsync()
    {
        string root = DownloadsFolder();
        return RunGeoNamesStepAsync(Controls.SourceStep.Download, "Download GeoNames", async (_, _, log) =>
        {
            await ImportGeoNames.DownloadAsync(root, log, CancellationToken.None);
            return $"GeoNames' files are in {ImportGeoNames.Folder(root)}.";
        }, needsDataExplorer: false);
    }

    private Task ImportGeoNamesAsync()
    {
        string root = DownloadsFolder();
        return RunGeoNamesStepAsync(Controls.SourceStep.Import, "Import GeoNames",
            (kusto, ingestion, log) => ImportGeoNames.RunAsync(kusto!, ingestion!, root, log, CancellationToken.None), needsDataExplorer: true);
    }

    private Task PurgeGeoNamesAsync()
    {
        string root = DownloadsFolder();
        return RunGeoNamesStepAsync(Controls.SourceStep.Purge, "Purge GeoNames", async (kusto, _, _) =>
        {
            await kusto!.ExecuteAsync($"emptying {EveTables.LexiconGeoNames}", ImportGeoNames.PurgeCommand(), CancellationToken.None);
            if (System.IO.Directory.Exists(ImportGeoNames.Folder(root)))
                System.IO.Directory.Delete(ImportGeoNames.Folder(root), recursive: true);
            return "GeoNames is out of Data Explorer and this machine; the places turns already named stay in the graph.";
        }, needsDataExplorer: true);
    }

    private void ShowGeoNamesStatus(string line)
    {
        GeoNamesStatusTextBlock.Text = line;
        GeoNamesStatusTextBlock.Visibility = line.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // GeoNames fetched when it is not on this machine and loaded into Locations_GeoNames, signed in as the person, as a lexicon's Import is.

    // One value as a pill, the Inputs, Metadata and embed_text's nouns alike, one step under body text as every pill is; one with more to show (a noun's whole vector) expands when pressed and
    // collapses when pressed again.
    private static Border Pill(string line, string expanded = "", double maxWidth = double.PositiveInfinity)
    {
        var oneLine = new TextBlock { Text = line, FontSize = StyleSizes.Hint, Foreground = StyleBrushes.Named("TableNameBrush"), MaxWidth = maxWidth, TextTrimming = TextTrimming.CharacterEllipsis };
        var whole = new TextBlock { Text = expanded, FontSize = StyleSizes.Hint, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"), Foreground = StyleBrushes.Named("TextBrush"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxWidth = 900 };
        return new Border
        {
            Background = StyleBrushes.Named("CalloutBrush"),
            BorderBrush = Controls.RoundedOutline.Brush,
            BorderThickness = Controls.RoundedOutline.Thickness,
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(10, 3, 10, 3),
            Child = expanded.Length > 0 ? Controls.PackedTurnBoxes.OneLineUntilPressed(oneLine, whole) : oneLine,
        };
    }
}

public sealed class GeoNamesRow : Controls.ICheckableRow
{
    private bool _isChecked;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public bool IsChecked
    {
        get => _isChecked;
        set { if (_isChecked == value) return; _isChecked = value; PropertyChanged?.Invoke(this, new(nameof(IsChecked))); }
    }
}
