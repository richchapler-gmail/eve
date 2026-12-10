using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Deploy;
using maas.Import;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas;

// The Lexicons and Words pages under Parse: the tagging lists this build carries beside what Data Explorer holds, and a sentence tagged by the deployed
// fnParse. The rules are in maas.Data.LexiconTagging.
public sealed partial class MainWindow
{
    private WordListData? _treebank;
    private WordListData? _wordNet;
    private readonly Dictionary<string, WordListData?> _downloaded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LexiconSourceView> _lexiconViews = new(StringComparer.Ordinal);
    // The lexicons checked, the step each is running with its latest progress, and the ones whose last step failed, kept by key so a redraw keeps them.
    private readonly HashSet<string> _checkedLexicons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Controls.SourceStep Step, string Progress)> _lexiconRunning = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failedLexicons = new(StringComparer.Ordinal);
    private bool _lexiconsBarWired;
    // Most lexicons first, then A to Z, so the words every source agrees on lead.
    private WordsColumn _wordsColumn = WordsColumn.Lexicons;
    private bool _wordsDescending = true;
    // Every part chosen at first, so Words opens on every word.
    private readonly HashSet<string> _wordsTypes = WordTypes.All.Select(part => part.Value).ToHashSet(StringComparer.Ordinal);
    private bool _wordsTypesFilled;
    private readonly HashSet<string> _wordsLexicons = LexiconSources.Keys.ToHashSet(StringComparer.Ordinal);
    private int _wordsPage;
    private int _wordsTotal;

    private WordListData Treebank() => _treebank ??= WordListPublication.ReadEmbedded();

    private WordListData WordNet() => _wordNet ??= WordListPublication.ReadEmbeddedWordNet();

    // Wiktionary's and Brown's lists are on this machine only after a Download, Wiktionary's large, so each is read once and again only after a
    // Download or Purge.
    private WordListData? Downloaded(string key)
    {
        if (!_downloaded.TryGetValue(key, out var list))
        {
            try { list = DownloadLexicon.ReadDownloaded(DownloadsFolder(), key); }
            catch (Exception exception) { _log.Error($"{key}'s converted list could not be read: {exception.Message}"); }
            _downloaded[key] = list;
        }
        return list;
    }

    private WordListData? Wiktionary() => Downloaded(LexiconSources.Wiktionary);

    private WordListData? Brown() => Downloaded(LexiconSources.Brown);

    private IReadOnlyList<LexiconSource> Lexicons() => LexiconSources.All(Treebank(), WordNet(), Wiktionary(), Brown());

    // Grafana's drawing of a piece where Deploy All recorded it, else the app's own chart.
    private static void ShowPanelOrChart(Controls.GrafanaPanel panel, FrameworkElement chart, string? address)
    {
        panel.Address = address;
        panel.Visibility = address is null ? Visibility.Collapsed : Visibility.Visible;
        chart.Visibility = address is null ? Visibility.Visible : Visibility.Collapsed;
    }

    // A box per lexicon: where it stands, and its stacked bar of types counted from the list on this machine.
    private void ShowLexiconLists(IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>>? deployed)
    {
        IReadOnlyDictionary<string, long>? Held(LexiconSource source) => deployed is null ? null : deployed.GetValueOrDefault(source.Key) ?? new Dictionary<string, long>();
        var sources = Lexicons();
        var local = CountLexicons(sources);
        var parts = _tableParts ?? local;
        if (ShowsLexiconOverlaps)
        {
            LexiconsVennFrame.Visibility = Visibility.Visible;
            LexiconsVenn.Show(sources.Select(source => source.Key).ToArray(), _tableOverlaps ?? _lexiconCounts!.Value.Overlaps);
            ShowMostTypes(_tableMostTypes ?? _lexiconCounts!.Value.MostTypes);
        }
        LexiconCombinedChart.Parts = LexiconCounts.Combine(parts);
        ShowPanelOrChart(LexiconCombinedPanel, LexiconCombinedChart, GrafanaPanelAddress.For(GetGrafanaEndpoint(), GrafanaPanelAddress.WordsDashboard, GrafanaPanelAddress.WordsTotalPanel));
        LexiconSourcesItems.ItemsSource = sources.Select((source, index) =>
        {
            var standing = LexiconTagging.Standing(source.Rows, Held(source));
            bool? imported = standing == LexiconTagging.ListStanding.NotRead ? null : standing == LexiconTagging.ListStanding.Imported;
            var running = _lexiconRunning.GetValueOrDefault(source.Key);
            var view = new LexiconSourceView(source, parts[index], DownloadLexicon.IsDownloaded(DownloadsFolder(), source.Key), imported, _checkedLexicons.Contains(source.Key),
                (key, isChecked) =>
                {
                    if (isChecked) _checkedLexicons.Add(key); else _checkedLexicons.Remove(key);
                    ShowCheckedLexiconsWords();
                })
            {
                Running = running.Step,
                Progress = running.Progress ?? string.Empty,
                Failed = _failedLexicons.Contains(source.Key),
                // Grafana draws each lexicon's bar where Deploy All recorded it: eve-documentation/DECISIONS.md#decision-dashboards-are-grafana-files-deploy-all-publishes
                PanelAddress = GrafanaPanelAddress.ForLexicon(GetGrafanaEndpoint(), source.Key)
            };
            _lexiconViews[source.Key] = view;
            return view;
        }).ToArray();
        if (!_lexiconsBarWired)
        {
            _lexiconsBarWired = true;
            LexiconsBar.DownloadClick += async (_, _) => await RunCheckedLexiconsAsync(DownloadLexiconAsync);
            LexiconsBar.ImportClick += async (_, _) => await RunCheckedLexiconsAsync(ImportLexiconAsync);
            LexiconsBar.PurgeClick += async (_, _) => await PurgeCheckedLexiconsAsync();
        }
        LexiconsBar.Rows = _lexiconViews.Values.Where(view => sources.Any(source => source.Key == view.Key)).Cast<Controls.ICheckableRow>().ToArray();
    }

    // What Data Explorer's Words holds, counted there, drawn in place of this machine's lists once read: eve-interface/Data/LexiconCounts.cs, LexiconTableCounts.
    // Each held on its own, so a count Data Explorer refuses leaves the other two drawn from the tables.
    private IReadOnlyList<IReadOnlyList<TypeCount>>? _tableParts;
    private IReadOnlyList<int>? _tableOverlaps;

    // The Venn diagram of the four lexicons' overlaps and its words of most types, kept but not shown or counted: the page reads well without them.
    private static readonly bool ShowsLexiconOverlaps = false;
    private IReadOnlyList<WordAndTypes>? _tableMostTypes;

    // Counted once per set of lists, since Wiktionary's million words take a moment and the page is drawn again after every step.
    private (IReadOnlyList<PosTagEntry>[] Lists, IReadOnlyList<IReadOnlyList<TypeCount>> Parts, IReadOnlyList<int> Overlaps, IReadOnlyList<WordAndTypes> MostTypes)? _lexiconCounts;

    private IReadOnlyList<IReadOnlyList<TypeCount>> CountLexicons(IReadOnlyList<LexiconSource> sources)
    {
        var lists = sources.Select(source => source.Rows).ToArray();
        if (_lexiconCounts is not { } kept || !kept.Lists.SequenceEqual(lists, ReferenceEqualityComparer.Instance))
        {
            var entries = sources.Select(source => new LexiconEntries(source.Key, source.Rows)).ToArray();
            kept = (lists, entries.Select(each => LexiconCounts.ByType(each)).ToArray(), LexiconCounts.Overlaps(entries), LexiconCounts.MostTypes(entries, 10));
            _lexiconCounts = kept;
        }
        return kept.Parts;
    }

    // Beside the Venn diagram, the ten words the four give the most types, a row each.
    private void ShowMostTypes(IReadOnlyList<WordAndTypes> words)
    {
        LexiconsMostTypesPanel.Children.Clear();
        LexiconsMostTypesPanel.Children.Add(new TextBlock { Text = "Most types", FontSize = StyleSizes.Body, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = StyleBrushes.Named("TextBrush") });
        foreach (var word in words)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = word.Word, FontSize = StyleSizes.Body, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = StyleBrushes.Named("TableNameBrush") });
            var types = new TextBlock { Text = $"{word.Types.Count} · {string.Join(", ", word.Types)}", FontSize = StyleSizes.Hint, Foreground = StyleBrushes.Named("SecondaryTextBrush"), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(types, 1);
            row.Children.Add(types);
            LexiconsMostTypesPanel.Children.Add(row);
        }
    }

    private async Task RefreshLexiconsAsync(CancellationToken cancellationToken = default)
    {
        // Read and counted off the window's thread, once, so the page opens at once; Wiktionary's list alone is over a million rows.
        // The footer's bar says it is reading, so the page's own line stays for purges, imports and Data Explorer's wait.
        if (_lexiconCounts is null)
        {
            // Said while it counts, so the page is not blank for the first open of a session.
            ShowLexiconStatus("Counting the four lexicons' words, once a session; Wiktionary alone is over a million.");
            await Task.Run(() => CountLexicons(Lexicons())).ConfigureAwait(true);
            ShowLexiconStatus(string.Empty);
        }
        ShowLexiconLists(null);
        string? waitLine = DataExplorerWaitLine("Lexicons", _graphStore is not null, () => RefreshLexiconsAsync(),
            "Data Explorer is not configured, so only this build's own lists are shown.");
        if (waitLine is not null || _graphStore is null)
        {
            ShowLexiconStatus(waitLine ?? string.Empty);
            return;
        }

        try
        {
            string body = await _graphStore.QueryAsync(LexiconTagging.CountsQuery, cancellationToken).ConfigureAwait(true);
            var deployed = LexiconTagging.ReadCounts(KustoTable.Read(body));
            ShowLexiconLists(deployed);

            // Each count is read on its own and a refusal names which, so one query Data Explorer turns down says where rather than blanking the rest.
            var keys = Lexicons().Select(source => source.Key).ToArray();
            async Task<IReadOnlyList<KustoRow>?> CountAsync(string what, string query)
            {
                try { return KustoTable.Read(await _graphStore.QueryAsync(query, cancellationToken).ConfigureAwait(true)); }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _log.Error($"Sources could not count {what} in Data Explorer: {exception.Message} Query: {query}");
                    ShowLexiconStatus($"Sources could not count {what} in Data Explorer: {exception.Message}");
                    return null;
                }
            }
            // Asked together, since each reads Wiktionary's million rows and none waits on another.
            var byTypeRead = CountAsync("words per type", LexiconTableCounts.ByTypeQuery());
            var overlapsRead = ShowsLexiconOverlaps ? CountAsync("the lexicons' overlaps", LexiconTableCounts.OverlapsQuery()) : Task.FromResult<IReadOnlyList<KustoRow>?>(null);
            var mostTypesRead = ShowsLexiconOverlaps ? CountAsync("the words of most types", LexiconTableCounts.MostTypesQuery(10)) : Task.FromResult<IReadOnlyList<KustoRow>?>(null);
            await Task.WhenAll(byTypeRead, overlapsRead, mostTypesRead).ConfigureAwait(true);
            var byType = byTypeRead.Result;
            var overlaps = overlapsRead.Result;
            var mostTypes = mostTypesRead.Result;
            if (byType is not null)
                _tableParts = LexiconTableCounts.ReadByType(byType, keys);
            if (overlaps is not null)
                _tableOverlaps = LexiconTableCounts.ReadOverlaps(overlaps, keys);
            if (mostTypes is not null)
                _tableMostTypes = LexiconTableCounts.ReadMostTypes(mostTypes);
            ShowLexiconLists(deployed);
        }
        catch (Exception exception)
        {
            string? reason = ReadFailureLine("Lexicons", exception, () => RefreshLexiconsAsync());
            ShowLexiconStatus(reason is null ? string.Empty : $"Data Explorer's lists could not be read: {reason}");
        }
    }

    // The last step's line sits at the top of the page, where it is seen without scrolling.
    private void ShowLexiconStatus(string line)
    {
        LexiconImportStatusTextBlock.Text = line;
        LexiconImportStatusTextBlock.Visibility = line.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // A lexicon out of Data Explorer and the folder, as a benchmark's Purge takes a set, after a question that says what fnParse does without it.
    // Each checked lexicon in turn, the next starting when the last finishes, the page redrawn once at the end.
    private async Task RunCheckedLexiconsAsync(Func<string, Task> step)
    {
        var keys = LexiconsBar.Checked.OfType<LexiconSourceView>().Select(view => view.Key).ToArray();
        LexiconsBar.IsWorking = true;
        try
        {
            foreach (string key in keys)
                await step(key);
        }
        finally
        {
            LexiconsBar.IsWorking = false;
        }
        if (keys.Length > 0)
            await RefreshLexiconsAsync();
    }

    // One question for every lexicon checked, then each purged in turn.
    private async Task PurgeCheckedLexiconsAsync()
    {
        var sources = Lexicons().Where(source => LexiconsBar.Checked.OfType<LexiconSourceView>().Any(view => view.Key == source.Key)).ToArray();
        if (sources.Length == 0)
            return;
        var warnings = sources.Select(source => (Name: LexiconSources.ShortName(source.Name), Warning: LexiconSources.PurgeWarning(source.Key))).ToList();
        var dialog = new Microsoft.UI.Xaml.Controls.ContentDialog
        {
            Title = warnings.Count == 1 ? $"Purge {sources[0].Name}?" : $"Purge {warnings.Count} sources?",
            Content = string.Join("\n\n", warnings.Select(each => warnings.Count == 1 ? each.Warning : $"{each.Name}: {each.Warning}")),
            PrimaryButtonText = "Purge",
            CloseButtonText = "Cancel",
            DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot
        };
        if (await dialog.ShowAsync() != Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary)
            return;
        await RunCheckedLexiconsAsync(PurgeLexiconAsync);
    }

    // A lexicon's step begun, its progress shown in its badge as it runs, and its failure kept on the badge until the next step.
    private void BeginLexiconStep(string key, Controls.SourceStep step)
    {
        _failedLexicons.Remove(key);
        ShowLexiconProgress(key, string.Empty, step);
    }

    private void EndLexiconStep(string key, bool failed)
    {
        _lexiconRunning.Remove(key);
        if (failed)
            _failedLexicons.Add(key);
        if (_lexiconViews.TryGetValue(key, out var view))
        {
            view.Running = Controls.SourceStep.None;
            view.Failed = failed;
        }
    }

    private async Task PurgeLexiconAsync(string key)
    {
        if (Lexicons().FirstOrDefault(source => source.Key == key) is not { } source)
            return;
        string? queryUri = GetKustoQueryUri();
        string database = GetKustoDatabase();
        LexiconImportStatusTextBlock.Visibility = Visibility.Visible;
        if (string.IsNullOrWhiteSpace(queryUri) || _authService.Credential is not { } credential)
        {
            LexiconImportStatusTextBlock.Text = DataExplorerNotReady;
            return;
        }
        BeginLexiconStep(key, Controls.SourceStep.Purge);
        bool failed = false;
        var log = new SourceStepLog(line => DispatcherQueue.TryEnqueue(() => ShowLexiconProgress(key, line, Controls.SourceStep.Purge)), _log, $"Lexicons Purge {key}");
        int footer = BeginFooterActivity($"Purging {key}");
        try
        {
            var kusto = new DataExplorerClient(queryUri, database, credential, log);
            foreach (string command in LexiconSources.PurgeCommands(source))
                await kusto.ExecuteAsync($"emptying {command.Split(' ')[2]}", command, CancellationToken.None).ConfigureAwait(true);
            string folder = DownloadLexicon.Folder(DownloadsFolder(), key);
            if (System.IO.Directory.Exists(folder))
                System.IO.Directory.Delete(folder, recursive: true);
            _downloaded.Remove(key);
            LexiconImportStatusTextBlock.Text = !LexiconSources.IsBuiltIn(key)
                ? $"Purged {source.Name}; Download then Import brings it back."
                : $"Purged {source.Name}; Import brings it back.";
            CompleteFooterActivity(footer);
        }
        catch (Exception exception)
        {
            string reason = BulkIngestCommands.RemoveSignatures(exception.Message);
            _log.Error($"Lexicons Purge {key} failed: {BulkIngestCommands.RemoveSignatures(exception.ToString())}");
            LexiconImportStatusTextBlock.Text = $"Purge failed: {reason}";
            FailFooterActivity(footer, $"Purge {key} failed: {reason}");
            failed = true;
        }
        finally
        {
            EndLexiconStep(key, failed);
        }
    }

    // A lexicon's source files fetched into the benchmarks folder and converted, the summary saying whether they give this build's lists.
    private async Task DownloadLexiconAsync(string key)
    {
        LexiconImportStatusTextBlock.Visibility = Visibility.Visible;
        BeginLexiconStep(key, Controls.SourceStep.Download);
        bool failed = false;
        var log = new SourceStepLog(line => DispatcherQueue.TryEnqueue(() => ShowLexiconProgress(key, line, Controls.SourceStep.Download)), _log, $"Lexicons Download {key}");
        int footer = BeginFooterActivity($"Downloading {key}");
        try
        {
            string root = DownloadsFolder();
            var treebank = Treebank();
            var wordNet = WordNet();
            LexiconImportStatusTextBlock.Text = await Task.Run(() => DownloadLexicon.RunAsync(key, root, treebank, wordNet, log, CancellationToken.None)).ConfigureAwait(true);
            _downloaded.Remove(key);
            CompleteFooterActivity(footer);
        }
        catch (Exception exception)
        {
            _log.Error($"Lexicons Download {key} failed: {exception}");
            LexiconImportStatusTextBlock.Text = $"Download failed: {exception.Message}";
            FailFooterActivity(footer, $"Download {key} failed: {exception.Message}");
            failed = true;
        }
        finally
        {
            EndLexiconStep(key, failed);
        }
    }

    // A running step's latest line, short in its lexicon's badge, and whole on the line under the title.
    private void ShowLexiconProgress(string key, string line, Controls.SourceStep step)
    {
        string shortLine = line.Length == 0 ? string.Empty : LexiconProgress.Short(line);
        _lexiconRunning[key] = (step, shortLine);
        if (_lexiconViews.TryGetValue(key, out var view))
        {
            view.Running = step;
            view.Progress = shortLine;
        }
        if (line.Length > 0)
            LexiconImportStatusTextBlock.Text = $"{key}: {line}";
    }

    // The one way a lexicon's rows reach Data Explorer, signed in as the person, as a benchmark's Import is; Deploy All only makes the tables.
    private async Task ImportLexiconAsync(string key)
    {
        string? queryUri = GetKustoQueryUri();
        string database = GetKustoDatabase();
        LexiconImportStatusTextBlock.Visibility = Visibility.Visible;
        if (string.IsNullOrWhiteSpace(queryUri) || _authService.Credential is not { } credential)
        {
            LexiconImportStatusTextBlock.Text = DataExplorerNotReady;
            return;
        }
        if (CurrentPrepare() is { IsBlocked: true })
        {
            LexiconImportStatusTextBlock.Text = "Azure Data Explorer is still starting; import once the footer says it is running.";
            return;
        }

        BeginLexiconStep(key, Controls.SourceStep.Import);
        bool failed = false;
        var log = new SourceStepLog(line => DispatcherQueue.TryEnqueue(() => ShowLexiconProgress(key, line, Controls.SourceStep.Import)), _log, $"Lexicons Import {key}");
        int footer = BeginFooterActivity($"Importing {key}");
        try
        {
            var kusto = new DataExplorerClient(queryUri, database, credential, log);
            string done;
            if (!LexiconSources.IsBuiltIn(key))
            {
                var ingestion = new DataExplorerClient(BulkIngestCommands.IngestionEndpoint(queryUri), database, credential, log);
                string root = DownloadsFolder();
                done = await Task.Run(() => ImportDownloadedLexicon.RunAsync(key, kusto, ingestion, root, log, CancellationToken.None)).ConfigureAwait(true);
            }
            else if (key == LexiconSources.WordNet)
            {
                var data = WordNet();
                var skipped = await Task.Run(() => LoadWordList.LoadWordNetAsync(kusto, data, database, log, CancellationToken.None)).ConfigureAwait(true);
                done = skipped?.Summary ?? $"Imported {data.Words.Count:N0} WordNet words into {database}.";
            }
            else
            {
                var data = Treebank();
                var skipped = await Task.Run(() => LoadWordList.LoadAsync(kusto, data, database, log, CancellationToken.None)).ConfigureAwait(true);
                done = skipped?.Summary ?? $"Imported {data.Words.Count:N0} words into {database}.";
            }
            LexiconImportStatusTextBlock.Text = done;
            CompleteFooterActivity(footer);
        }
        catch (Exception exception)
        {
            string reason = BulkIngestCommands.RemoveSignatures(exception.Message);
            _log.Error($"Lexicons Import {key} failed: {BulkIngestCommands.RemoveSignatures(exception.ToString())}");
            LexiconImportStatusTextBlock.Text = $"Import failed: {reason}";
            FailFooterActivity(footer, $"Import {key} failed: {reason}");
            failed = true;
        }
        finally
        {
            EndLexiconStep(key, failed);
        }
    }

    private async void WordsTabButton_Click(object sender, RoutedEventArgs e) => await OpenWordsAsync();

    // Parse's last page, what fnParse makes of a sentence; it reads nothing until a sentence is tagged.

    // The words below are the checked lexicons', or every lexicon's while none is checked.
    private void ShowCheckedLexiconsWords()
    {
        _wordsLexicons.Clear();
        foreach (string key in _checkedLexicons.Count > 0 ? (IEnumerable<string>)_checkedLexicons : LexiconSources.Keys)
            _wordsLexicons.Add(key);
        RefilterWords();
    }

    private async Task OpenWordsAsync()
    {
        _wordsPage = 0;
        if (!_wordsTypesFilled)
        {
            _wordsTypesFilled = true;
            Controls.CheckList.FillPane(WordsTypePane, "Type", WordTypes.All, _wordsTypes, RefilterWords);
        }
        await TabOpenWork.ShowThenRunAsync(
            () => ShowTab(AppTab.Words),
            () => RunFooterActivityAsync("Words", "Reading the lexicons and their words", () => Task.WhenAll(RefreshLexiconsAsync(), RefreshWordsAsync())));
    }

    // One read at a time: boxes checked while a read runs ask for one more read after it, so quick clicks never stack reads in the footer.
    private bool _wordsFiltering;
    private bool _wordsFilterAgain;

    private async void RefilterWords()
    {
        _wordsPage = 0;
        if (_wordsFiltering)
        {
            _wordsFilterAgain = true;
            return;
        }
        _wordsFiltering = true;
        try
        {
            do
            {
                _wordsFilterAgain = false;
                await RunFooterActivityAsync("Words", "Filtering the lexicons' words", () => RefreshWordsAsync());
            }
            while (_wordsFilterAgain);
        }
        finally
        {
            _wordsFiltering = false;
        }
    }

    private IReadOnlyList<string> SelectedWordsLexicons() => LexiconSources.Keys.Where(_wordsLexicons.Contains).ToArray();

    // Enter or the magnifier searches.
    private async void WordsSearchTextBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _wordsPage = 0;
        await RunFooterActivityAsync("Words", "Searching the lexicons' words", () => RefreshWordsAsync());
    }

    private async void WordsHeading_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string heading } || !Enum.TryParse(heading, out WordsColumn pressed))
            return;
        (_wordsColumn, _wordsDescending) = LexiconWords.Press(_wordsColumn, _wordsDescending, pressed);
        _wordsPage = 0;
        await RunFooterActivityAsync("Words", "Sorting the lexicons' words", () => RefreshWordsAsync());
    }

    private IReadOnlyList<string> SelectedWordsTags() => WordTypes.Tags(_wordsTypes);

    private async void WordsPreviousButton_Click(object sender, RoutedEventArgs e)
    {
        _wordsPage = Math.Max(0, _wordsPage - 1);
        await RunFooterActivityAsync("Words", "Reading the previous page", () => RefreshWordsAsync());
    }

    private async void WordsNextButton_Click(object sender, RoutedEventArgs e)
    {
        _wordsPage = Math.Min(LexiconWords.Pages(_wordsTotal) - 1, _wordsPage + 1);
        await RunFooterActivityAsync("Words", "Reading the next page", () => RefreshWordsAsync());
    }

    // The sorted heading carries an arrow pointing the way it runs; the others carry none.
    private void ShowWordsSort()
    {
        string arrow = _wordsDescending ? "\uE70D" : "\uE70E";
        WordsWordSortGlyph.Glyph = _wordsColumn == WordsColumn.Word ? arrow : string.Empty;
        WordsTagSortGlyph.Glyph = _wordsColumn == WordsColumn.Tag ? arrow : string.Empty;
        WordsLexiconsSortGlyph.Glyph = _wordsColumn == WordsColumn.Lexicons ? arrow : string.Empty;
    }

    // The pager reads the page under the table; a tagged sentence is one page, so its pager rests.
    private void ShowWordsPage(int shown, bool paged)
    {
        WordsPageTextBlock.Text = paged ? $"page {_wordsPage + 1:N0} of {LexiconWords.Pages(_wordsTotal):N0}" : string.Empty;
        WordsPreviousButton.IsEnabled = paged && _wordsPage > 0;
        WordsNextButton.IsEnabled = paged && (_wordsPage + 1) * LexiconWords.PageSize < _wordsTotal;
    }

    private void ShowWordsHeadings()
    {
        // The name alone in the heading, the full source with its version in the tooltip, so a commit such as 9b6aca7 does not read as a count.
        WordsTreebankHeading.Text = LexiconSources.ShortName(Treebank().Source);
        WordsWordNetHeading.Text = LexiconSources.ShortName(WordNet().Source);
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(WordsTreebankHeading, Treebank().Source);
        Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(WordsWordNetHeading, WordNet().Source);
    }

    private async Task RefreshWordsAsync(CancellationToken cancellationToken = default)
    {
        string? waitLine = DataExplorerWaitLine("Words", _graphStore is not null, () => RefreshWordsAsync(),
            "Data Explorer is not configured, so its lexicons cannot be read.");
        if (waitLine is not null || _graphStore is null)
        {
            SetFooterPageLine(AppTab.Words, waitLine ?? string.Empty);
            return;
        }

        string search = WordsSearchTextBox.Text ?? string.Empty;
        ShowWordsHeadings();
        try
        {
            string body = await _graphStore.QueryAsync(LexiconWords.Query(search, _wordsColumn, _wordsDescending, _wordsPage, SelectedWordsTags(), SelectedWordsLexicons()), cancellationToken).ConfigureAwait(true);
            var (words, total) = LexiconWords.Read(KustoTable.Read(body), WordTypes.CountsEdges(SelectedWordsTags()));
            _wordsTotal = total;
            WordsItems.ItemsSource = words.Select((word, index) => new WordSourcesView(word, index, SelectedWordsTags())).ToArray();
            ShowWordsSort();
            ShowWordsPage(words.Count, paged: true);
            SetFooterPageLine(AppTab.Words, LexiconWords.Line(_wordsPage, words.Count, total, search));
        }
        catch (Exception exception)
        {
            string? reason = ReadFailureLine("Words", exception, () => RefreshWordsAsync());
            SetFooterPageLine(AppTab.Words, reason is null ? string.Empty : $"The lexicons' words could not be read: {reason}");
        }
    }

    // fnParse's answer for a sentence, each word as every lexicon gives it, and its line, for enrich_prompt's Parse box.
    private static async Task<(string Status, WordSourcesView[] Rows)> ParseSentenceAsync(string text, KustoStore graphStore)
    {
        // The two reads are independent, so they run together rather than one after the other.
        var bodyRead = graphStore.QueryAsync(LexiconTagging.Query(text), CancellationToken.None);
        var sourcesRead = graphStore.QueryAsync(LexiconWords.SentenceQuery(text), CancellationToken.None);
        await Task.WhenAll(bodyRead, sourcesRead).ConfigureAwait(true);
        var parsed = LexiconTagging.Read(KustoTable.Read(await bodyRead.ConfigureAwait(true)));
        var graphed = LexiconTagging.Rows(parsed);
        string sources = await sourcesRead.ConfigureAwait(true);
        var words = LexiconWords.ReadSentence(KustoTable.Read(sources), parsed, graphed);
        int nodes = graphed.Count(row => row.Role.StartsWith("a node", StringComparison.Ordinal));
        int edges = graphed.Count(row => row.Role.Contains("an edge", StringComparison.Ordinal));
        return ($"{graphed.Count} words: {nodes} would be nodes and {edges} edges, the rest not used, each with why.",
            words.Select((word, index) => new WordSourcesView(word, index)).ToArray());
    }

}

// One word's row on Words: every part fnParse gives it by name, every part each lexicon gives it by name, or ✗, every other row shaded, and a word the
// graph leaves out fainter.
public sealed class WordSourcesView(WordSources word, int index, IReadOnlyList<string>? parts = null)
{
    public string Word => word.Word;
    public WordSources Source => word;
    public string TagName => QuestionWords.TagNames(WordSources.Split(word.Tag));
    // Among nouns a word some call a verb says so, and among verbs one some call a noun: a word can be a node and an edge both.
    public string Role => string.Join(" · ", new[] { word.Role, WordTypes.Also(parts ?? [], word) }.Where(part => part.Length > 0));
    public string Why => word.Why.Length > 0 ? word.Why : $"{TagName}, every part the lexicons give it";
    public string Treebank => Cell(word.Treebank);
    public string WordNet => Cell(word.WordNet);
    public string Wiktionary => Cell(word.Wiktionary);
    public string Brown => Cell(word.Brown);
    // A lexicon's cell in enrich_prompt's Parse box is coloured as the part it gave that made the word a node or an edge, the colour Lexicons charts it in.
    public Microsoft.UI.Xaml.Media.Brush TreebankHighlight => Highlight(word.Treebank);
    public Microsoft.UI.Xaml.Media.Brush WordNetHighlight => Highlight(word.WordNet);
    public Microsoft.UI.Xaml.Media.Brush WiktionaryHighlight => Highlight(word.Wiktionary);
    public Microsoft.UI.Xaml.Media.Brush BrownHighlight => Highlight(word.Brown);
    public Microsoft.UI.Xaml.Media.Brush TreebankText => HighlightText(word.Treebank);
    public Microsoft.UI.Xaml.Media.Brush WordNetText => HighlightText(word.WordNet);
    public Microsoft.UI.Xaml.Media.Brush WiktionaryText => HighlightText(word.Wiktionary);
    public Microsoft.UI.Xaml.Media.Brush BrownText => HighlightText(word.Brown);

    // One light highlight for the part that made the word a node or an edge, whichever part it is.
    private Microsoft.UI.Xaml.Media.Brush Highlight(string tags)
        => word.UsedPartIn(tags).Length > 0 ? StyleBrushes.Named("CalloutBrush") : new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);

    private Microsoft.UI.Xaml.Media.Brush HighlightText(string tags)
        => StyleBrushes.Named(word.UsedPartIn(tags).Length > 0 ? "TableNameBrush" : "TextBrush");
    // "3 of 4", how many of the four lexicons hold the word.
    public string Lexicons => $"{word.Lexicons} of 4";
    public double Opacity => word.Used ? 1.0 : 0.6;
    public Microsoft.UI.Xaml.Media.Brush Background => RowShading.Background(index);

    // Every part the lexicon gives the word, by name, or ✗ where it holds none.
    private static string Cell(string tags)
        => tags.Length > 0 ? string.Join(", ", WordSources.Split(tags).Select(QuestionWords.TagName).Distinct(StringComparer.Ordinal)) : "✗";
}

// One lexicon as its dark box draws it, with Import tagged by its key.
// A lexicon's bar: its name with its citation and license in the tooltip, its count and where it stands, and the line under each action.
public sealed class LexiconSourceView(LexiconSource source, IReadOnlyList<TypeCount> parts, bool downloaded, bool? imported, bool isChecked, Action<string, bool> onChecked)
    : Controls.ICheckableRow
{
    private bool _isChecked = isChecked;
    private Controls.SourceStep _running;
    private string _progress = string.Empty;
    private bool _failed;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public string Key => source.Key;
    public string Name => source.Name;
    public string Tip => TipOf(source);
    public IReadOnlyList<TypeCount> Parts => parts;
    public Visibility CountsVisibility => parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    // Where Grafana draws this lexicon's types, in place of the app's own bar, when Deploy All has published it.
    public string? PanelAddress { get; init; }
    public Visibility ChartVisibility => PanelAddress is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PanelVisibility => PanelAddress is null ? Visibility.Collapsed : Visibility.Visible;

    public bool IsChecked
    {
        get => _isChecked;
        set { if (_isChecked == value) return; _isChecked = value; onChecked(source.Key, value); Changed(nameof(IsChecked)); }
    }

    // Changed while a step runs, so the badge moves without the page being redrawn.
    public Controls.SourceStep Running { get => _running; set { _running = value; ChangedBadge(); } }

    public string Progress { get => _progress; set { _progress = value; ChangedBadge(); } }

    public bool Failed { get => _failed; set { _failed = value; ChangedBadge(); } }

    public Controls.BadgeState BadgeState => Controls.CheckedRows.SourceBadge(downloaded, imported, _running, _progress, _failed).State;

    public string BadgeText => Controls.CheckedRows.SourceBadge(downloaded, imported, _running, _progress, _failed).Text;

    public bool IsBusy => _running != Controls.SourceStep.None;

    private void ChangedBadge()
    {
        Changed(nameof(BadgeState));
        Changed(nameof(BadgeText));
        Changed(nameof(IsBusy));
    }

    private void Changed(string name) => PropertyChanged?.Invoke(this, new(name));

    // The citation and the license line of its facts, for the academics; the rest of the facts stay in the record and DECISIONS.
    public static string TipOf(LexiconSource source) => $"{source.Reference}\n{source.Facts}";
}

// Every other row of a list shaded, so a long row is followed across.
public static class RowShading
{
    public static Microsoft.UI.Xaml.Media.Brush Background(int index)
        => new Microsoft.UI.Xaml.Media.SolidColorBrush(index % 2 == 0 ? Microsoft.UI.Colors.White : Windows.UI.Color.FromArgb(0xFF, 0xF3, 0xF7, 0xFB));
}
