using System;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Test;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace maas;

// The Governance page: Purge, which empties what turns recorded, and Backfill, which summarizes them again.
public sealed partial class MainWindow
{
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
