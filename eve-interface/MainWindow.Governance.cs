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

    private void AddAuditCell(TextBlock text, int row, int column)
    {
        text.FontSize = StyleSizes.Body;
        Grid.SetRow(text, row);
        Grid.SetColumn(text, column);
        GovernanceAuditsGrid.Children.Add(text);
    }
}
