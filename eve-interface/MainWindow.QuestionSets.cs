using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas;

// The Question Sets page: one source and one version's ten sets, the breakdown that shows each mirrors the benchmark, and the questions of the set selected.
public sealed partial class MainWindow
{
    private bool _questionSetsReady;
    private bool _questionSetsLoading;
    private IReadOnlyList<LongMemEvalQuestion> _questionSetsQuestions = [];
    private IReadOnlyDictionary<string, int> _questionSetsAssigned = new Dictionary<string, int>();
    private IReadOnlyList<LongMemEvalStratumBreakdown> _questionSetsBreakdown = [];
    private int _questionSetsSelected = 1;

    private static readonly Color QuestionSetNavy = Color.FromArgb(0xFF, 0x0E, 0x27, 0x40);
    private static readonly Color QuestionSetHeaderGray = Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF2);
    private static readonly Color QuestionSetText = Color.FromArgb(0xFF, 0x1F, 0x29, 0x37);

    // v1 and every version a regenerate has saved, newest first; read again whenever the page or the evaluation editor opens.
    private IReadOnlyList<string> _questionSetVersions = [LongMemEvalQuestionSets.Version];

    private async Task ReadQuestionSetVersionsAsync()
    {
        if (_graphStore is null)
            return;
        _questionSetVersions = QuestionSetVersionTable.Read(KustoTable.Read(await _graphStore.QueryAsync(QuestionSetVersionTable.Query, CancellationToken.None).ConfigureAwait(true)));
    }

    // For the evaluation editor, which opens whether or not the versions can be read: it offers the versions it last knew, and Logs says why.
    private async Task ReadQuestionSetVersionsForEditorAsync()
    {
        try
        {
            await ReadQuestionSetVersionsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.Warn("The question set versions could not be read, so the editor offers the ones last read: " + DescribeReadFailure("Question Sets", ex));
        }
    }

    // A fresh shuffle saved as the next version and shown; the versions before it, and the evaluations drawn from them, are untouched.
    private async void NewQuestionSetVersionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_graphStore is null)
            return;

        NewQuestionSetVersionButton.IsEnabled = false;
        try
        {
            await ReadQuestionSetVersionsAsync().ConfigureAwait(true);
            string version = LongMemEvalQuestionSets.NextVersion(_questionSetVersions);
            await _graphStore.ExecuteCommandAsync(QuestionSetVersionTable.CreateCommand, CancellationToken.None).ConfigureAwait(true);
            await _graphStore.ExecuteCommandAsync(QuestionSetVersionTable.AppendCommand(version, DateTimeOffset.UtcNow, SignedInAuthor()), CancellationToken.None).ConfigureAwait(true);
            _log.Info($"Saved question set version {version}.");
            await ReadQuestionSetVersionsAsync().ConfigureAwait(true);
            ShowQuestionSetVersions(version);
            await RefreshQuestionSetsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ShowQuestionSetsStatus("No new version was saved: " + DescribeReadFailure("Question Sets", ex));
        }
        finally
        {
            NewQuestionSetVersionButton.IsEnabled = true;
        }
    }

    // Filled without reading the page twice: the choice changes only once the list is in place.
    private void ShowQuestionSetVersions(string chosen)
    {
        bool ready = _questionSetsReady;
        _questionSetsReady = false;
        QuestionSetsVersionComboBox.ItemsSource = _questionSetVersions.ToList();
        QuestionSetsVersionComboBox.SelectedIndex = Math.Max(0, _questionSetVersions.ToList().IndexOf(chosen));
        _questionSetsReady = ready;
    }

    private void PrepareQuestionSetsControls()
    {
        if (_questionSetsReady)
            return;

        QuestionSetsVersionComboBox.ItemsSource = _questionSetVersions.ToList();
        QuestionSetsVersionComboBox.SelectedIndex = 0;
        _questionSetsReady = true;
    }

    private async void QuestionSetsTabButton_Click(object sender, RoutedEventArgs e)
    {
        await TabOpenWork.ShowThenRunAsync(
            () =>
            {
                ShowTab(AppTab.QuestionSets);
                PrepareQuestionSetsControls();
            },
            () => RunFooterActivityAsync("Question Sets", "Reading the question sets", () => RefreshQuestionSetsAsync()));
    }

    private async void RefreshQuestionSetsButton_Click(object sender, RoutedEventArgs e)
        => await RunFooterActivityAsync("Question Sets", "Reading the question sets", () => RefreshQuestionSetsAsync());

    // Setting the first choices while the controls are prepared also raises this, so it waits until they are ready.
    private async void QuestionSetsChoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_questionSetsReady && !_fillingLoadedSets)
            await RunFooterActivityAsync("Question Sets", "Reading the question sets", () => RefreshQuestionSetsAsync());
    }

    private async Task RefreshQuestionSetsAsync()
    {
        PrepareQuestionSetsControls();
        string? waitLine = PageWaitLine("Question Sets", _graphStore is not null, () => RefreshQuestionSetsAsync(),
            "Question sets are not configured: no Data Explorer query URI is recorded or found live. Deploy Azure Data Explorer from the Deploy page.", out string statusLine);
        if (waitLine is not null || _graphStore is null)
        {
            ShowQuestionSetsStatus(statusLine);
            return;
        }

        if (_questionSetsLoading)
            return;

        _questionSetsLoading = true;
        RefreshQuestionSetsButton.IsEnabled = false;
        ShowQuestionSetsStatus(string.Empty);

        try
        {
            string shown = QuestionSetsVersionComboBox.SelectedItem as string ?? LongMemEvalQuestionSets.Version;
            await ReadQuestionSetVersionsAsync().ConfigureAwait(true);
            ShowQuestionSetVersions(shown);
            FillLoadedSets(QuestionSetsFlavorComboBox, await ReadLoadedSetsAsync().ConfigureAwait(true));
            if (ChosenSet(QuestionSetsFlavorComboBox) is not { } flavor)
            {
                QuestionSetsTablePanel.Children.Clear();
                QuestionSetsBarsPanel.Children.Clear();
                QuestionSetDetailsPanel.Children.Clear();
                ShowQuestionSetsStatus("No benchmark is loaded yet; download and import one on Data, Benchmarks.");
                return;
            }
            string version = QuestionSetsVersionComboBox.SelectedItem as string ?? LongMemEvalQuestionSets.Version;

            string body = await _graphStore.QueryAsync(LongMemEvalPublication.QuestionsQuery(flavor.Id, null), CancellationToken.None).ConfigureAwait(true);
            _questionSetsQuestions = LongMemEvalPublication.ReadQuestions(KustoTable.Read(body));
            var keys = _questionSetsQuestions.Select(question => new LongMemEvalQuestionKey(question.QuestionId, question.QuestionType, question.IsAbstention)).ToArray();
            _questionSetsAssigned = LongMemEvalQuestionSets.Assign(keys, version);
            var breakdown = LongMemEvalQuestionSets.Breakdown(keys, version);

            _questionSetsBreakdown = breakdown;
            if (breakdown.Count == 0)
            {
                QuestionSetsTablePanel.Children.Clear();
                QuestionSetsBarsPanel.Children.Clear();
                QuestionSetDetailsPanel.Children.Clear();
                ShowQuestionSetsStatus($"{flavor.Title} is not loaded; import it on Data, Benchmarks.");
                return;
            }

            DrawQuestionSetsBars();
            DrawQuestionSetsTable();
            ShowQuestionSetQuestions();
            ShowQuestionSetsStatus($"{LongMemEvalQuestionSets.TotalLine(breakdown, version)} (read {DisplayClock.Clock(DateTimeOffset.Now)}).");
        }
        catch (Exception ex)
        {
            string? reason = ReadFailureLine("Question Sets", ex, () => RefreshQuestionSetsAsync());
            ShowQuestionSetsStatus(reason is null ? string.Empty : "Unable to read the questions from Data Explorer. " + reason);
            if (reason is not null)
                ReportFooterActivityFailure("Unable to read the questions from Data Explorer. " + reason);
        }
        finally
        {
            _questionSetsLoading = false;
            RefreshQuestionSetsButton.IsEnabled = true;
        }
    }

    // The table: the strata across the top, the benchmark's count and share under them, then one row per set; a row is clicked to show its questions.
    private void DrawQuestionSetsTable()
    {
        QuestionSetsTablePanel.Children.Clear();
        var rows = _questionSetsBreakdown;

        QuestionSetsTablePanel.Children.Add(QuestionSetsRow("Set", rows.Select(row => row.Stratum).Append("total"), QuestionSetHeaderGray, QuestionSetText, header: true, null));
        QuestionSetsTablePanel.Children.Add(QuestionSetsRow("Benchmark", rows.Select(row => Whole(row.Benchmark)).Append(Whole(rows.Sum(row => row.Benchmark))), Colors.White, QuestionSetText, header: false, null));
        QuestionSetsTablePanel.Children.Add(QuestionSetsRow("Share", rows.Select(row => (row.Share * 100).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "%").Append("100%"), Colors.White, QuestionSetText, header: false, null));
        QuestionSetsTablePanel.Children.Add(QuestionSetsRow("Left over", rows.Select(row => Whole(row.LeftOut)).Append(Whole(rows.Sum(row => row.LeftOut))), Colors.White, QuestionSetText, header: false, null));

        for (int set = 1; set <= LongMemEvalQuestionSets.Count; set++)
        {
            int number = set;
            bool chosen = number == _questionSetsSelected;
            QuestionSetsTablePanel.Children.Add(QuestionSetsRow($"Set {number}",
                rows.Select(row => Whole(row.PerSet[number - 1])).Append(Whole(rows.Sum(row => row.PerSet[number - 1]))),
                chosen ? QuestionSetNavy : Color.FromArgb(0xFF, 0xE8, 0xF1, 0xFA), chosen ? Colors.White : QuestionSetText, header: false,
                () => { _questionSetsSelected = number; DrawQuestionSetsTable(); ShowQuestionSetQuestions(); }));
        }
    }

    private static string Whole(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // One row of the table, fixed column widths so the rows line up; a header wraps its type names.
    private static Border QuestionSetsRow(string first, IEnumerable<string> cells, Color background, Color foreground, bool header, Action? clicked)
    {
        var grid = new Grid { ColumnSpacing = 4 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
        var values = cells.ToList();
        foreach (var _ in values)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(header ? 84 : 84) });

        TextBlock Cell(string text, int column, bool left)
        {
            var block = new TextBlock
            {
                Text = text,
                FontSize = header ? 11 : 13,
                FontWeight = header || column == 0 ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = new SolidColorBrush(foreground),
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Center,
                TextAlignment = left ? TextAlignment.Left : TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(block, column);
            return block;
        }

        grid.Children.Add(Cell(first, 0, left: true));
        for (int index = 0; index < values.Count; index++)
            grid.Children.Add(Cell(values[index], index + 1, left: false));

        var box = new Border { Background = new SolidColorBrush(background), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 5, 8, 5), Child = grid };
        if (clicked is not null)
            box.Tapped += (_, _) => clicked();
        return box;
    }

    // The benchmark's mix as one bar per type, its name, count and share written on the row, so nothing rests on telling colours apart.
    private void DrawQuestionSetsBars()
    {
        QuestionSetsBarsPanel.Children.Clear();
        double widest = _questionSetsBreakdown.Select(row => row.Share).DefaultIfEmpty(0).Max();
        foreach (var row in _questionSetsBreakdown)
        {
            // The bar takes the space the name and the figures leave, so the figures are never cut off at the right.
            var line = new Grid { ColumnSpacing = 8 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 40 });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(new TextBlock { Text = row.Stratum, FontSize = StyleSizes.Body, Foreground = new SolidColorBrush(QuestionSetText), VerticalAlignment = VerticalAlignment.Center });
            double filled = widest <= 0 ? 0 : row.Share / widest;
            var track = new Grid { VerticalAlignment = VerticalAlignment.Center };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(filled, 0.01), GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - filled, 0.0001), GridUnitType.Star) });
            track.Children.Add(new Border { Height = 14, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(QuestionSetNavy) });
            Grid.SetColumn(track, 1);
            line.Children.Add(track);
            var figures = new TextBlock
            {
                Text = $"{Whole(row.Benchmark)} · {(row.Share * 100).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}% · {Whole(row.PerSet.FirstOrDefault())} per set",
                FontSize = StyleSizes.Body,
                Foreground = new SolidColorBrush(QuestionSetText),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(figures, 2);
            line.Children.Add(figures);
            QuestionSetsBarsPanel.Children.Add(line);
        }
    }

    // The selected set's questions under a heading per type, in the strata's order, each a smaller bullet.
    private void ShowQuestionSetQuestions()
    {
        QuestionSetDetailsPanel.Children.Clear();
        int set = _questionSetsSelected;
        var inSet = _questionSetsQuestions
            .Where(question => _questionSetsAssigned.TryGetValue(question.QuestionId, out int assigned) && assigned == set)
            .ToArray();
        if (inSet.Length == 0)
            return;

        QuestionSetDetailsPanel.Children.Add(new TextBlock { Text = $"Set {set}", FontSize = StyleSizes.DialogTitle, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(QuestionSetNavy) });
        foreach (var row in _questionSetsBreakdown)
        {
            var questions = inSet.Where(question => LongMemEvalQuestionSets.StratumOf(question.QuestionType, question.IsAbstention) == row.Stratum)
                .OrderBy(question => question.QuestionId, StringComparer.Ordinal).ToArray();
            if (questions.Length == 0)
                continue;

            QuestionSetDetailsPanel.Children.Add(new TextBlock
            {
                Text = $"{row.Stratum} ({questions.Length})",
                FontSize = StyleSizes.SectionHeading,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(QuestionSetText),
                Margin = new Thickness(0, 10, 0, 2)
            });
            foreach (var question in questions)
                QuestionSetDetailsPanel.Children.Add(new TextBlock
                {
                    Text = "• " + question.Question + (row.Stratum == LongMemEvalPublication.AbstentionFilter ? $" ({question.QuestionType})" : string.Empty),
                    FontSize = StyleSizes.Body,
                    Foreground = StyleBrushes.Named("SecondaryTextBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(12, 1, 0, 1),
                    IsTextSelectionEnabled = true
                });
        }
    }

    // The page's line goes to the footer, where it has the window's width and can be selected; on the bar it ran off the edge.
    private void ShowQuestionSetsStatus(string line) => SetFooterPageLine(AppTab.QuestionSets, line);
}
