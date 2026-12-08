using System;
using System.Threading;
using System.Threading.Tasks;
using eve.Data;
using eve.Test;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace eve;

// The Governance page's Audits: each of the five audits' newest reading from Logs, one line each, a finding in the failed state's colour.
public sealed partial class MainWindow
{
    private async Task LoadAuditReadingsAsync()
    {
        GovernanceAuditsGrid.Children.Clear();
        GovernanceAuditsGrid.RowDefinitions.Clear();
        if (_graphStore is null)
            return;
        try
        {
            var readings = AuditReadings.Read(KustoTable.Read(await _graphStore.QueryAsync(AuditReadings.LatestQuery, CancellationToken.None).ConfigureAwait(true)));
            if (GovernanceAuditsGrid.ColumnDefinitions.Count == 0)
            {
                GovernanceAuditsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                GovernanceAuditsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                GovernanceAuditsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            }
            var black = new SolidColorBrush(Microsoft.UI.Colors.Black);
            foreach (var reading in readings)
            {
                int row = GovernanceAuditsGrid.RowDefinitions.Count;
                GovernanceAuditsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                AddAuditCell(new TextBlock { Text = reading.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = black }, row, 0);
                AddAuditCell(new TextBlock
                {
                    Text = reading.Detail,
                    Foreground = reading.IsClean || reading.Level.Length == 0 ? black : StyleBrushes.Named("StateFailedTextBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                }, row, 1);
                AddAuditCell(new TextBlock
                {
                    Text = reading.When is { } when ? DisplayClock.Format(when, "yyyy-MM-dd HH:mm") : string.Empty,
                    Foreground = StyleBrushes.Named("LabelTextBrush"),
                }, row, 2);
            }
        }
        catch (Exception exception)
        {
            _log.Warn("Governance could not read the audits: " + exception.Message);
        }
    }

    // Each count as its name and its number, on one line that wraps, read again whenever the page opens.
    private async Task LoadTurnStatisticsAsync()
    {
        GovernanceStatisticsPanel.Children.Clear();
        if (_graphStore is null)
            return;
        try
        {
            var black = new SolidColorBrush(Microsoft.UI.Colors.Black);
            foreach (var (name, value) in TurnStatistics.Read(KustoTable.Read(await _graphStore.QueryAsync(TurnStatistics.Query, CancellationToken.None).ConfigureAwait(true))))
                GovernanceStatisticsPanel.Children.Add(new TextBlock
                {
                    FontSize = StyleSizes.Body,
                    Foreground = black,
                    Inlines =
                    {
                        new Microsoft.UI.Xaml.Documents.Run { Text = name + " ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                        new Microsoft.UI.Xaml.Documents.Run { Text = value },
                    },
                });
        }
        catch (Exception exception)
        {
            _log.Warn("Governance could not count the turns: " + exception.Message);
        }
    }

    // Folds every person's Bronze chunks into Silver in Data Explorer, then counts again, so the change is read where it was pressed.
    private async void FoldChunksButton_Click(object sender, RoutedEventArgs e)
    {
        if (_graphStore is null)
            return;
        FoldChunksButton.IsEnabled = false;
        int activity = BeginFooterActivity("Folding chunks");
        try
        {
            await _graphStore.ExecuteCommandAsync(ChunkFolding.Command, CancellationToken.None).ConfigureAwait(true);
            _log.Info("Folded Bronze chunks into Silver");
            CompleteFooterActivity(activity);
            await LoadTurnStatisticsAsync().ConfigureAwait(true);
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

    private void AddAuditCell(TextBlock text, int row, int column)
    {
        text.FontSize = StyleSizes.Body;
        Grid.SetRow(text, row);
        Grid.SetColumn(text, column);
        GovernanceAuditsGrid.Children.Add(text);
    }

    private void GovernanceAction_Checked(object sender, RoutedEventArgs e) => GovernanceStepsChanged();

    // Each step shows once the one before it is answered, and the button says what it will do: whose turns a backfill sends, what a purge empties.
    private void GovernanceStepsChanged()
    {
        bool backfill = GovernanceBackfillOption.IsChecked == true;
        bool purge = GovernancePurgeOption.IsChecked == true;
        GovernanceWhoseStep.Visibility = backfill || purge ? Visibility.Visible : Visibility.Collapsed;
        GovernanceWhatStep.Visibility = purge ? Visibility.Visible : Visibility.Collapsed;
        // A backfill sends turns to be summarized, so a choice of trial runs to forget means nothing to it.
        foreach (var option in _purgeUserOptions)
            if (ReferenceEquals(option.Tag, UnkeptTrialUsers))
                option.Visibility = backfill ? Visibility.Collapsed : Visibility.Visible;
        if (backfill && ChosenPurgeWhose() == UnkeptTrialUsers && _purgeUserOptions.Count > 0)
            _purgeUserOptions[0].IsChecked = true;
        if (backfill)
            foreach (var option in _purgeUserOptions)
                option.IsEnabled = true;

        string whose = ChosenPurgeUsersText();
        BackfillSummariesButton.Visibility = backfill ? Visibility.Visible : Visibility.Collapsed;
        BackfillSummariesButton.Content = $"Backfill {whose}";
        PurgeDataButton.Visibility = purge ? Visibility.Visible : Visibility.Collapsed;
        var chosen = ChosenPurgeGroups();
        PurgeDataButton.Content = chosen.Count == 0 ? "Purge: choose which records" : $"Purge {string.Join(", ", System.Linq.Enumerable.Select(chosen, group => group.Label))} for {whose}";
    }
}
