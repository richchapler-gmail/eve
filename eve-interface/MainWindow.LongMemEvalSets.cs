using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Diagnostics;
using maas.Deploy;
using maas.Import;
using maas.Purge;
using Microsoft.UI.Xaml;
using Windows.Storage;

namespace maas;

// The top of the Questions tab: each LongMemEval set as Hugging Face serves it, as the chosen folder holds it and as Data Explorer holds it,
// with a person choosing when to download and when to import. eve-documentation/DECISIONS.md#decision-longmemeval-is-downloaded-and-imported-at-the-top-of-questions
public sealed partial class MainWindow
{
    // What a source step that needs Data Explorer says when it cannot reach it, on every Sources and Benchmarks page alike.
    private const string DataExplorerNotReady = "Data Explorer is not configured or you are not signed in; deploy it and sign in first.";

    // The stored key keeps its first name, so a folder a person already chose is still found.
    private const string DownloadsFolderSetting = "LongMemEvalFolder";

    private readonly ObservableCollection<LongMemEvalSetItem> _longMemEvalSets = [];
    private bool _longMemEvalSetsReady;
    // Each running set's cancel; downloads run side by side, since each only writes its own file.
    private readonly System.Collections.Generic.Dictionary<LongMemEvalSetItem, CancellationTokenSource> _longMemEvalSetWork = new();

    // Imports run one at a time, since every import writes the same Questions and Conversations tables.
    private bool _longMemEvalImporting;

    // The one folder every source downloads into, benchmarks, lexicons and GeoNames, as a person chose it, remembered per Windows user;
    // temp until one is chosen, because Windows does not redirect a packaged app's temp.
    private string DownloadsFolder()
    {
        try
        {
            if (LocalSetting.Read(DownloadsFolderSetting) is { Length: > 0 } folder)
                return folder;
        }
        catch (Exception ex)
        {
            _log.Error($"The downloads folder setting could not be read: {ex.Message}");
        }
        return LongMemEvalLocalFiles.DefaultFolderMovingTheFormer();
    }

    private void PrepareLongMemEvalSets()
    {
        if (_longMemEvalSetsReady)
            return;

        foreach (var flavor in LongMemEvalPublication.Flavors)
            _longMemEvalSets.Add(new LongMemEvalSetItem(flavor));
        BenchmarkGroupsItems.ItemsSource = _longMemEvalSets.GroupBy(item => item.Flavor.Benchmark)
            .Select(group => new BenchmarkSetGroup(group.Key, BenchmarkSources.ShortReference(group.Key), group.ToArray(),
                group.Key == LoCoMoConversion.Benchmark ? [_locomoAuditSource] : null)).ToArray();
        BenchmarksBar.Rows = [.. _longMemEvalSets, _locomoAuditSource];
        BenchmarksBar.DownloadClick += BenchmarksBar_DownloadClick;
        BenchmarksBar.ImportClick += BenchmarksBar_ImportClick;
        BenchmarksBar.PurgeClick += BenchmarksBar_PurgeClick;
        BenchmarksBar.ShowsStage = true;
        BenchmarksBar.StorageAddress = StorageContainersAddress();
        BenchmarksBar.StageClick += BenchmarksBar_StageClick;
        BenchmarkStepsBox.CopyClick += (button, steps) => CopyTextToClipboard(steps, "the benchmark's steps", button);
        SelectBenchmarkSet(_longMemEvalSets.FirstOrDefault());
        _longMemEvalSetsReady = true;
    }

    private async void RefreshLongMemEvalSetsButton_Click(object sender, RoutedEventArgs e)
        => await RefreshLongMemEvalSetsAsync();

    // Reads all three places for every set; a place that cannot be read says why on its own line and leaves the others standing.
    private async Task RefreshLongMemEvalSetsAsync()
    {
        string folder = DownloadsFolder();
        LongMemEvalFolderTextBox.Text = folder;

        foreach (var item in _longMemEvalSets)
        {
            item.Folder = DescribeLocalCopy(folder, item.Flavor);
            item.IsDownloaded = File.Exists(LongMemEvalLocalFiles.FilePath(folder, item.Flavor));
        }

        string? waitLine = DataExplorerWaitLine("Benchmarks", _graphStore is not null, () => RefreshLongMemEvalSetsAsync(),
            "Data Explorer is not configured: no query URI is recorded or found live. Deploy Azure Data Explorer first.");
        if (waitLine is not null || _graphStore is null)
        {
            foreach (var item in _longMemEvalSets)
                item.Stored = waitLine ?? string.Empty;
        }
        else
        {
            try
            {
                var rows = await _graphStore.TableExistsAsync(EveTables.Questions, CancellationToken.None).ConfigureAwait(true)
                    ? KustoTable.Read(await _graphStore.QueryAsync(LongMemEvalPublication.LoadedQuery, CancellationToken.None).ConfigureAwait(true))
                    : [];
                var ready = await _graphStore.TableExistsAsync(EveTables.StagedBenchmarkTurns, CancellationToken.None).ConfigureAwait(true)
                    ? KustoTable.Read(await _graphStore.QueryAsync(StagedBenchmarkTurns.ReadyByFlavorQuery, CancellationToken.None).ConfigureAwait(true))
                        .ToDictionary(row => row.Text("Flavor") ?? string.Empty, row => (long)row.Int("Ready"))
                    : new Dictionary<string, long>();
                foreach (var item in _longMemEvalSets)
                {
                    var held = rows.Where(row => row.Text("Flavor") == item.Flavor.Id).ToArray();
                    long heldQuestions = held.Sum(row => (long)row.Int("Questions"));
                    // Imported means every question the folder's record counts, so a cancelled import is imported again, not staged as it stands.
                    int counted = LongMemEvalLocalFiles.ReadRecordFrom(LongMemEvalLocalFiles.FilePath(folder, item.Flavor))?.Questions ?? 0;
                    bool partial = held.Length > 0 && counted > 0 && heldQuestions < counted;
                    item.IsLoaded = held.Length > 0 && !partial;
                    item.Ready = held.Length == 0 ? string.Empty
                        : StagedBenchmarkTurns.ReadyLine(ready.GetValueOrDefault(item.Flavor.Id), heldQuestions);
                    item.Stored = held.Length == 0
                        ? "Not loaded."
                        : (partial ? $"Part loaded, {heldQuestions} of {counted} questions; Import loads the rest. " : string.Empty)
                          + string.Join("; ", held.Select(row => $"{row.Int("Questions")} questions, revision {Short(row.Text("Revision") ?? string.Empty)}"));
                }
            }
            catch (Exception ex) when (ex.Message.Contains("Failed to resolve table", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains(EveTables.Questions + "'", StringComparison.Ordinal))
            {
                foreach (var item in _longMemEvalSets)
                    item.Stored = "Not loaded; the first import creates the tables.";
            }
            catch (Exception ex)
            {
                string reason = ReadFailureLine("Benchmarks", ex, () => RefreshLongMemEvalSetsAsync()) ?? string.Empty;
                foreach (var item in _longMemEvalSets)
                    item.Stored = reason;
            }
        }

        // Every source read at once, so a slow one, such as GitHub's, does not hold the others' lines on "Reading".
        await Task.WhenAll(_longMemEvalSets.Select(async item =>
        {
            try
            {
                var served = await Task.Run(() => DownloadLongMemEval.ReadServedAsync(item.Flavor, CancellationToken.None)).ConfigureAwait(true);
                item.Served = $"{(item.Flavor.PublishedQuestions > 0 ? $"{item.Flavor.PublishedQuestions:N0} questions" : "questions counted on import")}, revision {Short(served.Revision ?? "(not named)")}, {(served.Bytes is > 0 ? FormatBytes(served.Bytes.Value) : "size not named")}.";
            }
            catch (Exception ex)
            {
                item.Served = "The source could not be read: " + ex.Message;
            }
        })).ConfigureAwait(true);
        await RefreshContestSourcesAsync().ConfigureAwait(true);
    }

    private static string DescribeLocalCopy(string folder, LongMemEvalFlavor flavor)
    {
        string path = LongMemEvalLocalFiles.FilePath(folder, flavor);
        var record = LongMemEvalLocalFiles.ReadRecordFrom(path);
        if (!File.Exists(path))
            return "Not downloaded.";
        return record is null
            ? $"{FormatBytes(new FileInfo(path).Length)} with no download record; download again to check it."
            : $"{record.Questions} questions, revision {Short(record.Revision)}, {FormatBytes(record.Bytes)}, downloaded {record.DownloadedAt.ToLocalTime():yyyy-MM-dd HH:mm}.";
    }

    private async void BrowseLongMemEvalFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var chosen = await picker.PickSingleFolderAsync();
            if (chosen is null)
                return;

            LocalSetting.Write(DownloadsFolderSetting, chosen.Path);
            _log.Info($"Downloads are kept in {chosen.Path}");
            await RefreshLongMemEvalSetsAsync();
        }
        catch (Exception ex)
        {
            _log.Error($"The downloads folder could not be chosen: {ex}");
            LongMemEvalSetsStatusTextBlock.Text = "The folder could not be chosen: " + ex.Message;
        }
    }

    private async void OpenLongMemEvalFolderButton_Click(object sender, RoutedEventArgs e)
    {
        string folder = DownloadsFolder();
        Directory.CreateDirectory(folder);
        await Windows.System.Launcher.LaunchFolderPathAsync(folder);
    }

    private void CopyLongMemEvalFolderButton_Click(object sender, RoutedEventArgs e)
        => CopyTextToClipboard(DownloadsFolder(), "the downloads folder", sender);

    private void CancelLongMemEvalSetButton_Click(object sender, RoutedEventArgs e)
    {
        foreach (var cancel in _longMemEvalSetWork.Values)
            cancel.Cancel();
    }

    private async Task DownloadSetAsync(LongMemEvalSetItem item)
    {
        string folder = DownloadsFolder();
        await RunLongMemEvalSetWorkAsync(item, "Download", importing: false, async (log, token) =>
        {
            var (record, downloaded) = await DownloadLongMemEval.RunAsync(item.Flavor, folder, log, token);
            return downloaded
                ? $"Downloaded: {record.Questions} questions, revision {Short(record.Revision)}."
                : $"Already current: {record.Questions} questions, revision {Short(record.Revision)}; not downloaded again.";
        });
        item.Folder = DescribeLocalCopy(folder, item.Flavor);
        item.IsDownloaded = File.Exists(LongMemEvalLocalFiles.FilePath(folder, item.Flavor));
    }

    // Only the import reads the cluster, so only it waits for Data Explorer; it uses the signed-in person's own access, as Deploy does.
    private async Task ImportSetAsync(LongMemEvalSetItem item)
    {
        string? queryUri = GetKustoQueryUri();
        string database = GetKustoDatabase();
        if (string.IsNullOrWhiteSpace(queryUri) || _authService.Credential is not { } credential)
        {
            item.Problem = item.Status = DataExplorerNotReady;
            return;
        }

        if (CurrentPrepare() is { IsBlocked: true })
        {
            item.Problem = item.Status = "Data Explorer is still starting; import once the footer says it is running.";
            return;
        }

        string folder = DownloadsFolder();
        await RunLongMemEvalSetWorkAsync(item, "Import", importing: true, async (log, token) =>
        {
            var kusto = new DataExplorerClient(queryUri, database, credential, log);
            var ingestion = new DataExplorerClient(BulkIngestCommands.IngestionEndpoint(queryUri), database, credential, log);
            return await WithClusterCostAsync(kusto, async () => (await ImportLongMemEval.RunAsync(kusto, ingestion, item.Flavor, folder, log, token)).Summary, log, token);
        });
        await RefreshLongMemEvalSetsAsync();
    }

    // Each checked set and contest source in turn, the next starting when the last finishes.
    private async Task RunCheckedBenchmarksAsync(Func<LongMemEvalSetItem, Task> set, Func<Task> contest)
    {
        var rows = BenchmarksBar.Checked;
        BenchmarksBar.IsWorking = true;
        try
        {
            foreach (var row in rows)
            {
                if (row is LongMemEvalSetItem item)
                {
                    SelectBenchmarkSet(item);
                    await set(item);
                }
                else if (row is ContestSourceItem)
                    await contest();
            }
        }
        finally
        {
            BenchmarksBar.IsWorking = false;
        }
    }

    private async void BenchmarksBar_DownloadClick(object? sender, EventArgs e)
        => await RunCheckedBenchmarksAsync(DownloadSetAsync, DownloadContestSourceAsync);

    private async void BenchmarksBar_ImportClick(object? sender, EventArgs e)
        => await RunCheckedBenchmarksAsync(ImportSetAsync, ImportContestSourceAsync);

    // A contest source has no questions to stage, so only the sets checked are staged.
    private async void BenchmarksBar_StageClick(object? sender, EventArgs e)
        => await RunCheckedBenchmarksAsync(StageSetAsync, () => Task.CompletedTask);

    // stage_benchmark for one imported set, run in Data Explorer as the signed-in person, as Import is.
    private async Task StageSetAsync(LongMemEvalSetItem item)
    {
        string? queryUri = GetKustoQueryUri();
        string database = GetKustoDatabase();
        if (string.IsNullOrWhiteSpace(queryUri) || _authService.Credential is not { } credential)
        {
            item.Problem = item.Status = DataExplorerNotReady;
            return;
        }
        // Stage does what is missing first, Download then Import.
        if (!await DownloadAndImportWhatIsMissingAsync(item))
            return;

        await RunLongMemEvalSetWorkAsync(item, "Stage", importing: true, async (log, token) =>
        {
            var kusto = new DataExplorerClient(queryUri, database, credential, log);
            return await WithClusterCostAsync(kusto, async () => (await StageBenchmark.RunAsync(kusto, item.Flavor, log, token)).Summary, log, token);
        });
        await RefreshLongMemEvalSetsAsync();
    }

    // One question for everything checked, then each purged in turn.
    private async void BenchmarksBar_PurgeClick(object? sender, EventArgs e)
    {
        var rows = BenchmarksBar.Checked;
        if (rows.Count == 0)
            return;
        string Warning(Controls.ICheckableRow row) => row is LongMemEvalSetItem item
            ? $"{item.Title}: its questions and the sessions no other set uses go from Data Explorer, and its files from the folder. Contests and question sets drawn from it stay. Import brings it back."
            : $"The Penfield Labs audit: {ContestSourcePurgeWarning}";
        var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog
        {
            Title = rows.Count == 1 ? "Purge this?" : $"Purge these {rows.Count}?",
            Content = string.Join("\n\n", rows.Select(Warning)),
            PrimaryButtonText = "Purge",
            CloseButtonText = "Cancel",
            DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot
        };
        if (await dialog.ShowAsync() != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary)
            return;
        await RunCheckedBenchmarksAsync(PurgeSetAsync, PurgeContestSourceAsync);
    }

    private async Task PurgeSetAsync(LongMemEvalSetItem item)
    {
        string? queryUri = GetKustoQueryUri();
        if (string.IsNullOrWhiteSpace(queryUri) || _authService.Credential is not { } credential)
        {
            item.Problem = item.Status = DataExplorerNotReady;
            return;
        }
        string folder = DownloadsFolder();
        string database = GetKustoDatabase();
        await RunLongMemEvalSetWorkAsync(item, "Purge", importing: true, async (log, token) =>
        {
            var kusto = new DataExplorerClient(queryUri, database, credential, log);
            return await WithClusterCostAsync(kusto, () => PurgeBenchmarkSet.RunAsync(kusto, item.Flavor, folder, log, token), log, token);
        });
        await RefreshLongMemEvalSetsAsync();
    }

    // The base five, one set from each benchmark, downloaded and imported in turn, each skipped where it is already done; a set that fails stops
    // the rest, so the next press starts where it stopped.
    private async void GetBaseSetsButton_Click(object sender, RoutedEventArgs e)
    {
        GetBaseSetsButton.IsEnabled = false;
        try
        {
            foreach (var item in _longMemEvalSets.Where(item => item.Flavor.IsBase))
            {
                SelectBenchmarkSet(item);
                if (!await DownloadAndImportWhatIsMissingAsync(item))
                    return;
            }
        }
        finally
        {
            GetBaseSetsButton.IsEnabled = true;
        }
    }

    // A set downloaded and imported where it is not yet, each step skipped where it is done; false when a step failed, so the caller stops there.
    private async Task<bool> DownloadAndImportWhatIsMissingAsync(LongMemEvalSetItem item)
    {
        // An earlier press's failure is not this one's.
        item.Problem = string.Empty;
        if (!item.IsDownloaded)
            await DownloadSetAsync(item);
        if (!item.IsDownloaded || item.Problem.Length > 0)
            return false;
        if (!item.IsLoaded)
            await ImportSetAsync(item);
        return item.IsLoaded && item.Problem.Length == 0;
    }

    // One set's work at a time, off the window's thread; its progress is the card's status line and the app log.
    private async Task RunLongMemEvalSetWorkAsync(LongMemEvalSetItem item, string action, bool importing, Func<IDeployStepLog, CancellationToken, Task<string>> work)
    {
        if (_longMemEvalSetWork.ContainsKey(item))
        {
            item.Problem = item.Status = "This set is already working; wait for it, or cancel it.";
            return;
        }
        if (importing && _longMemEvalImporting)
        {
            item.Problem = item.Status = "Another set is importing; imports run one at a time.";
            return;
        }

        using var cancel = new CancellationTokenSource();
        _longMemEvalSetWork[item] = cancel;
        item.Action = action;
        item.IsIdle = false;
        if (importing)
            _longMemEvalImporting = true;
        CancelLongMemEvalSetButton.IsEnabled = true;
        item.Problem = string.Empty;

        item.Steps.Clear();
        var log = new SourceStepLog(line => DispatcherQueue.TryEnqueue(() => item.Status = line), _log, $"Benchmarks {item.Flavor.Name} {action}");
        int footer = BeginFooterActivity(item.Flavor.ActivityLine(action));
        try
        {
            string done = await Task.Run(() => work(log, cancel.Token)).ConfigureAwait(true);
            item.Status = done;
            CompleteFooterActivity(footer);
        }
        catch (OperationCanceledException)
        {
            item.Problem = item.Status = $"{action} cancelled; the copy in the folder and Data Explorer are as they were.";
            CompleteFooterActivity(footer);
        }
        catch (Exception ex)
        {
            string reason = BulkIngestCommands.RemoveSignatures(ex.Message);
            _log.Error($"Benchmarks {item.Flavor.Name} {action} failed: {BulkIngestCommands.RemoveSignatures(ex.ToString())}");
            item.Problem = item.Status = $"{action} failed: {reason}";
            FailFooterActivity(footer, $"{item.Flavor.ActivityLine(action)} failed: {reason}");
        }
        finally
        {
            _longMemEvalSetWork.Remove(item);
            item.IsIdle = true;
            item.Action = string.Empty;
            if (importing)
                _longMemEvalImporting = false;
            CancelLongMemEvalSetButton.IsEnabled = _longMemEvalSetWork.Count > 0;
        }
    }

    // A step that works in Data Explorer ends by saying what its hours there cost, at the cluster's rate on the last whole day Azure billed;
    // a rate that cannot be read yet, as on a new subscription before the costs pipeline's first day, is said so rather than guessed.
    private static async Task<string> WithClusterCostAsync(DataExplorerClient kusto, Func<Task<string>> step, IDeployStepLog log, CancellationToken token)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string done = await step();
        decimal? hourly = null;
        try
        {
            foreach (var rate in KustoTable.Read(await kusto.QueryAsync(CostQuery.BuildClusterHourly(EveTables.AzureCosts, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-7))), token)).Take(1))
                hourly = rate.Money("HourlyCost");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Detail($"The cluster's rate could not be read: {ex.Message}");
        }
        string cost = CostQuery.ClusterTimeLine(clock.Elapsed, hourly);
        log.Success(cost);
        return $"{done} | {cost}";
    }

    private static string Short(string revision) => revision.Length > 12 ? revision[..12] : revision;

    private static string FormatBytes(long bytes)
        => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB"
         : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0.0} MB"
         : $"{bytes:N0} bytes";
}

// One set's card: what its source serves, what the folder holds, what Data Explorer holds, and the last thing done to it.
public sealed class LongMemEvalSetItem(LongMemEvalFlavor flavor) : Controls.ICheckableRow
{
    private bool _isChecked;
    private string _served = $"Reading {flavor.SourceName}...";
    private string _folder = string.Empty;
    private string _stored = string.Empty;
    private string _status = string.Empty;
    private bool _isIdle = true;
    private bool _isDownloaded;
    private bool _isLoaded;
    private bool _isSelected;
    private string _action = string.Empty;
    private string _problem = string.Empty;
    private string _ready = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public LongMemEvalFlavor Flavor => flavor;
    public string Title => flavor.Title;

    // Inside its benchmark's box a card needs only its own name: "Oracle" under LongMemEval, the benchmark's name when it has one set.
    public string Name => flavor.Name;

    public bool IsSelected { get => _isSelected; set { Set(ref _isSelected, value); Changed(nameof(SelectionBrush)); } }

    public Microsoft.UI.Xaml.Media.SolidColorBrush SelectionBrush => new(_isSelected ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Transparent);
    public string Description => $"{flavor.FileName}: {flavor.Description}.";

    public string Served { get => _served; set => Set(ref _served, value); }
    public string Folder { get => _folder; set => Set(ref _folder, value); }
    public string Stored { get => _stored; set => Set(ref _stored, value); }
    // Every status a step reports is kept in order for the details below the cards, so the whole of the last download or import can be read.
    public string Status
    {
        get => _status;
        set
        {
            Set(ref _status, value);
            if (value.Length > 0 && (Steps.Count == 0 || Steps[^1] != value))
                Steps.Add(value);
        }
    }

    public ObservableCollection<string> Steps { get; } = [];

    public bool IsBusy => !_isIdle;

    public string SourceName => flavor.SourceName;

    public string Address => LongMemEvalPublication.FileUrl(flavor);

    public bool IsIdle { get => _isIdle; set { Set(ref _isIdle, value); Changed(nameof(Line)); Changed(nameof(IsBusy)); } }

    public bool IsDownloaded { get => _isDownloaded; set { Set(ref _isDownloaded, value); Changed(nameof(Line)); } }

    // Beside the name, only what is happening now: the step under way, or a step that failed until the next one starts; where the set stands is the badge's.
    public string Line => !_isIdle && _status.Length > 0 ? _status : _problem;

    // Where the set stands, and while a step runs, that step, so the line never says "Not downloaded" alone while it downloads.
    public string Standing => (_isLoaded ? (_isDownloaded ? "Downloaded and in Data Explorer" : "In Data Explorer")
        : _isDownloaded ? "Downloaded, not yet in Data Explorer"
        : "Not downloaded") + (_isIdle || _action.Length == 0 ? string.Empty : $", {Controls.CheckedRows.Doing(_action)} now");

    // A step that failed, was cancelled or could not start, kept on the first line until the next step starts.
    public string Problem { get => _problem; set => Set(ref _problem, value); }

    // The source is named once, on its benchmark's box, so a card gives only what it serves.
    public string SourceFacts => Trimmed(_served) + (_ready.Length > 0 ? " · " + _ready : string.Empty);

    // How many of the set's questions stage_benchmark has made ready, of how many it holds; empty until it is imported.
    public string Ready { get => _ready; set => Set(ref _ready, value); }

    // The step running now, so the badge says which.
    public string Action { get => _action; set => Set(ref _action, value); }

    public bool IsLoaded { get => _isLoaded; set => Set(ref _isLoaded, value); }

    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }

    // The one badge hanging off the card's corner, as a lexicon's: the step under way with its latest words, a failure until the next step, or how far it has got.
    private (Controls.BadgeState State, string Text) Badge => Controls.CheckedRows.SourceBadge(_isDownloaded, _isLoaded,
        _isIdle ? Controls.SourceStep.None : Controls.CheckedRows.StepOf(_action),
        _isIdle ? string.Empty : LexiconProgress.Short(_status), _isIdle && _problem.Length > 0);

    public Controls.BadgeState BadgeState => Badge.State;

    public string BadgeText => Badge.Text;

    // The whole of each part, for the tooltip, since the line is cut at the card's edge.
    public string LineDetail => $"{Description}\n{flavor.SourceName}: {_served}\nFolder: {_folder}\nData Explorer: {_stored}" + (_status.Length > 0 ? $"\nLast: {_status}" : string.Empty);

    private static string Trimmed(string part) => part.Length == 0 ? "nothing" : part.TrimEnd('.');

    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Line)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SourceFacts)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Standing)));
        foreach (string badge in new[] { nameof(BadgeState), nameof(BadgeText), nameof(IsBusy) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(badge));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LineDetail)));
    }
}

// Where a source's download, import, stage or purge says what it is doing, for a benchmark set, a lexicon and GeoNames alike: the line on
// screen as it happens, and every line in the app log.
public sealed class SourceStepLog(Action<string> show, AppLog log, string prefix) : IDeployStepLog
{
    public void Step(string message) => Say(message, error: false);

    public void Detail(string message) => Say(message, error: false);

    public void Success(string message) => Say(message, error: false);

    public void Error(string message) => Say(message, error: true);

    private void Say(string message, bool error)
    {
        string line = BulkIngestCommands.RemoveSignatures(message);
        show(line);
        // Under Import, a narrated Type, so every step reaches Logs and read_logs, not only a failure.
        if (error)
            log.Error($"{prefix}: {line}");
        else
            log.Info($"{prefix}: {line}", LogTypes.Import);
    }
}

// A benchmark's box on Benchmarks: its name, where it comes from in a few words, and its sets, drawn by ExpandingBox and collapsed until pressed.
public sealed class BenchmarkSetGroup(string name, string reference, IReadOnlyList<LongMemEvalSetItem> sets, IReadOnlyList<ContestSourceItem>? contests = null) : INotifyPropertyChanged
{
    private bool _isExpanded;

    public string Name => name;

    public string Reference => reference;

    public IReadOnlyList<LongMemEvalSetItem> Sets => sets;

    // The contests a published or audited source makes on this benchmark's questions, under its sets.
    public IReadOnlyList<ContestSourceItem> Contests => contests ?? [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
                return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
