using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Providers;
using maas.Purge;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas;

// Configure's Data group: empties the ticked kinds of record in Azure Data Explorer for everyone or for one chosen user, after a typed confirmation,
// each through its shared-purge-<kind> function in the function app.
// eve-documentation/DECISIONS.md#decision-purge-is-a-shared-function-per-kind-of-record
public sealed partial class MainWindow
{
    // Typed rather than clicked, so a purge needs a deliberate act a stray click or Enter cannot supply.
    private const string PurgeConfirmationWord = "PURGE";

    // The box ticked for each group, so the button and the purge read the same choice.
    private readonly System.Collections.Generic.Dictionary<PurgeGroup, CheckBox> _purgeBoxes = new();

    // Ticks or clears every row; it shows a dash when only some are ticked.
    private CheckBox? _purgeAllBox;

    // One option per choice of users, each carrying its PurgeWhose; All users is first and is the default.
    private readonly System.Collections.Generic.List<RadioButton> _purgeUserOptions = new();

    // The choice of every trial user no kept evaluation holds; a prefix no user id can start with, so it is never mistaken for a real one.
    private static readonly PurgeWhose UnkeptTrialUsers = PurgeWhose.UsersStartingWith("trial users no kept evaluation holds");

    // The trials of the trial users no kept evaluation holds, read with the users, so the choice's counts can name their turns.
    private System.Collections.Generic.IReadOnlyList<string> _unkeptTrialIds = [];

    // Each row's count of what a purge for the chosen users would take, All's first; a newer read replaces an older one still running.
    private readonly System.Collections.Generic.Dictionary<PurgeGroup, TextBlock> _purgeCounts = new();
    private TextBlock? _purgeAllCount;
    private int _purgeCountsRead;

    private PurgeWhose ChosenPurgeWhose()
        => _purgeUserOptions.FirstOrDefault(option => option.IsChecked == true)?.Tag as PurgeWhose ?? PurgeWhose.Everyone;

    // How the confirmation and the status name the choice.
    private string ChosenPurgeUsersText()
    {
        var whose = ChosenPurgeWhose();
        if (whose.IsEveryone)
            return "all users";
        return _purgeUserOptions.FirstOrDefault(option => option.IsChecked == true)?.Content as string ?? "the chosen users";
    }

    // All users, All users but me, Me, then every other user the transcripts name, most recent first.
    // Back on All users after each read unless the same choice is still there, so a purge never quietly aims at someone new.
    private async Task LoadPurgeUsersAsync()
    {
        PurgeUsersReadingTextBlock.Visibility = Visibility.Visible;
        var kept = ChosenPurgeWhose();
        System.Collections.Generic.IReadOnlyList<PurgeUser> users = [];
        System.Collections.Generic.IReadOnlyDictionary<string, TrialUserOrigin> origins = new System.Collections.Generic.Dictionary<string, TrialUserOrigin>();
        System.Collections.Generic.IReadOnlyList<string> keptTrialIds = [];
        string? failure = null;
        try
        {
            if (_graphStore is not null)
            {
                users = await NamePeopleAsync(PurgeUser.Read(KustoTable.Read(await _graphStore.QueryAsync(PurgeRecordedData.UsersQuery, CancellationToken.None).ConfigureAwait(true))));
                origins = TrialUserNames.ReadOrigins(KustoTable.Read(await _graphStore.QueryAsync(TrialUserNames.OriginsQuery, CancellationToken.None).ConfigureAwait(true)));
                keptTrialIds = KustoTable.Read(await _graphStore.QueryAsync(EvaluationDeletion.KeptTrialIdsQuery, CancellationToken.None).ConfigureAwait(true))
                    .Select(row => row.Text("TrialId") ?? string.Empty).ToArray();
            }
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            _log.Warn("Purge could not list users: " + ex.Message);
        }

        var me = ActingUser.SignedIn(_authService.SignedInObjectId, _authService.FoundrySignedInUser);
        var choices = new System.Collections.Generic.List<(string Label, PurgeWhose Whose)> { ("All users", PurgeWhose.Everyone) };
        if (me.UserId.Length > 0)
        {
            var mine = users.FirstOrDefault(user => user.UserId == me.UserId) ?? new PurgeUser(me.UserId, me.DisplayName, 0);
            choices.Add(("All users but me", PurgeWhose.AllBut(me.UserId)));
            choices.Add(("Me: " + mine.Label, PurgeWhose.Only(me.UserId)));
        }
        var others = users.Where(user => user.UserId != me.UserId).ToArray();
        foreach (var user in others.Where(user => !TrialUserNames.IsTrialUser(user.UserId)))
            choices.Add((user.Label, PurgeWhose.Only(user.UserId)));
        // Trial users are one choice that empties them all, and each by its test under a box that starts collapsed, so they no longer bury the
        // people.
        var trialUsers = others.Where(user => TrialUserNames.IsTrialUser(user.UserId)).ToArray();
        if (trialUsers.Length > 0)
        {
            choices.Add((TrialUserNames.AllTrialUsersLabel(trialUsers), PurgeWhose.UsersStartingWith(TrialRequests.TrialIdPrefix)));
            var unkept = EvaluationDeletion.UnkeptTrialIds(trialUsers.Select(user => TrialUserNames.TrialIdOf(user.UserId)), keptTrialIds);
            var unkeptUsers = trialUsers.Where(user => unkept.Contains(TrialUserNames.TrialIdOf(user.UserId))).ToArray();
            _unkeptTrialIds = unkept;
            if (failure is null && unkeptUsers.Length > 0)
                choices.Add((TrialUserNames.UnkeptTrialUsersLabel(unkeptUsers), UnkeptTrialUsers));
        }

        PurgeUsersReadingTextBlock.Visibility = Visibility.Collapsed;
        PurgeUsersPanel.Children.Clear();
        _purgeUserOptions.Clear();
        foreach (var (label, whose) in choices)
            PurgeUsersPanel.Children.Add(PurgeUserOption(label, whose, kept));
        if (trialUsers.Length > 0)
        {
            var each = new StackPanel { Spacing = 0 };
            foreach (var user in trialUsers.OrderBy(user => TrialUserNames.Label(user, origins), StringComparer.Ordinal))
                each.Children.Add(PurgeUserOption(TrialUserNames.Label(user, origins), PurgeWhose.Only(user.UserId), kept));
            PurgeUsersPanel.Children.Add(new Expander
            {
                Header = new TextBlock { Text = $"Each trial user ({trialUsers.Length})", FontSize = StyleSizes.Body },
                Content = each,
                IsExpanded = each.Children.OfType<RadioButton>().Any(option => option.IsChecked == true),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left
            });
        }
        if (_purgeUserOptions.All(option => option.IsChecked != true))
            _purgeUserOptions[0].IsChecked = true;

        PurgeUsersHeaderTextBlock.Text = "2. Whose turns?";
        PurgeChoiceChanged();
        if (failure is not null)
            PurgeDataStatusTextBlock.Text = "Only All users and Me can be chosen: the users could not be read. " + failure;
        await ReadPurgeCountsAsync().ConfigureAwait(true);
    }

    private RadioButton PurgeUserOption(string label, PurgeWhose whose, PurgeWhose kept)
    {
        var option = new RadioButton
        {
            Content = label,
            Tag = whose,
            GroupName = "PurgeUsers",
            FontSize = StyleSizes.Body,
            Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black),
            IsChecked = whose == kept
        };
        option.Checked += (_, _) => { GovernanceStepsChanged(); _ = ReadPurgeCountsAsync(); };
        _purgeUserOptions.Add(option);
        return option;
    }

    private System.Collections.Generic.IReadOnlyCollection<PurgeGroup> ChosenPurgeGroups()
        => _purgeBoxes.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToArray();

    // Built once as a table, every box unticked, so a purge only ever empties what was chosen on purpose.
    private void DescribePurgeScope()
    {
        if (_purgeBoxes.Count == 0)
        {
            var table = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _purgeAllBox = PurgeBox();
            _purgeAllBox.Click += (_, _) =>
            {
                bool all = _purgeAllBox.IsChecked == true;
                foreach (var box in _purgeBoxes.Values)
                    box.IsChecked = all;
                PurgeChoiceChanged();
            };
            _purgeAllCount = AddPurgeRow(table, _purgeAllBox, "All", "every row below", bold: true);

            foreach (PurgeGroup group in PurgeRecordedData.Groups)
            {
                var box = PurgeBox();
                box.Click += (_, _) => PurgeChoiceChanged();
                _purgeBoxes[group] = box;
                _purgeCounts[group] = AddPurgeRow(table, box, group.Label, group.Loses, bold: false);
            }

            PurgeGroupsPanel.Children.Add(table);
        }

        PurgeDataScopeTextBlock.Text = "Never touched: instructions, heuristics, evaluations and their runs, benchmark sets and contests, prices and bills. "
            + "Costs go only for all users. For any other choice, only rows tied to turns go, so logs tied to no turn stay.";
    }

    private static CheckBox PurgeBox()
        => new() { MinWidth = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };

    // Returns the row's count, filled in once the rows are read.
    private static TextBlock AddPurgeRow(Grid table, CheckBox box, string label, string detail, bool bold)
    {
        int row = table.RowDefinitions.Count;
        table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var black = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Black);
        var name = new TextBlock
        {
            Text = label,
            Foreground = black,
            FontSize = StyleSizes.Body,
            FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var what = new TextBlock { Text = detail, Foreground = black, FontSize = StyleSizes.Body, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

        Grid.SetRow(box, row);
        Grid.SetRow(name, row);
        Grid.SetColumn(name, 1);
        Grid.SetRow(what, row);
        Grid.SetColumn(what, 2);
        var count = new TextBlock
        {
            Foreground = black,
            FontSize = StyleSizes.Body,
            FontWeight = bold ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetRow(count, row);
        Grid.SetColumn(count, 3);
        table.Children.Add(box);
        table.Children.Add(name);
        table.Children.Add(what);
        table.Children.Add(count);
        return count;
    }

    // Fills each row with how many rows a purge for the chosen users would take; a group the choice cannot purge, Costs for one user, shows a dash.
    private async Task ReadPurgeCountsAsync()
    {
        if (_graphStore is null || _purgeCounts.Count == 0)
            return;
        int read = ++_purgeCountsRead;
        var whose = ChosenPurgeWhose();
        var (turnsQuery, except) = whose == UnkeptTrialUsers
            ? (TrialUserNames.TrialsTurnsQuery(_unkeptTrialIds), false)
            : PurgeRecordedData.TurnsFor(whose);
        foreach (var count in _purgeCounts.Values.Append(_purgeAllCount!))
            count.Text = "…";
        try
        {
            var rows = KustoTable.Read(await _graphStore.QueryAsync(PurgeRecordedData.CountsQuery(turnsQuery, except), CancellationToken.None).ConfigureAwait(true))
                .Select(row => (Table: row.Text("TableName") ?? string.Empty, Records: (long)row.Money("Records")));
            if (read != _purgeCountsRead)
                return;
            var groups = PurgeRecordedData.GroupCounts(rows, everyone: turnsQuery is null);
            foreach (var (group, text) in _purgeCounts)
                text.Text = groups.TryGetValue(group, out long records) ? records.ToString("N0", CultureInfo.CurrentCulture) : "—";
            _purgeAllCount!.Text = groups.Values.Sum().ToString("N0", CultureInfo.CurrentCulture);
        }
        catch (Exception exception)
        {
            if (read != _purgeCountsRead)
                return;
            foreach (var count in _purgeCounts.Values.Append(_purgeAllCount!))
                count.Text = string.Empty;
            _log.Warn("Purge could not count the rows: " + exception.Message);
        }
    }

    // A ticked kind kept whole for everyone, such as Costs, leaves All users as the only choice.
    private void PurgeChoiceChanged()
    {
        bool everyoneOnly = GovernancePurgeOption.IsChecked == true && ChosenPurgeGroups().Any(group => !group.ByUser);
        foreach (var option in _purgeUserOptions.Skip(1))
            option.IsEnabled = !everyoneOnly;
        if (everyoneOnly && _purgeUserOptions.Count > 0)
            _purgeUserOptions[0].IsChecked = true;

        int ticked = ChosenPurgeGroups().Count;
        if (_purgeAllBox is not null)
            _purgeAllBox.IsChecked = ticked == _purgeBoxes.Count ? true : ticked == 0 ? false : null;
        PurgeDataButton.IsEnabled = ticked > 0;
        GovernanceStepsChanged();
    }

    private async void PurgeData_Click(object sender, RoutedEventArgs e)
    {
        var chosen = ChosenPurgeGroups();
        var users = ChosenPurgeWhose();
        string whose = ChosenPurgeUsersText();
        var tables = PurgeRecordedData.TablesToClear(chosen);
        bool graph = chosen.Contains(PurgeRecordedData.Graph);
        bool transcripts = chosen.Contains(PurgeRecordedData.Transcripts);
        string emptied = graph ? $"{string.Join(", ", tables)} and {PurgeRecordedData.NodesView}" : string.Join(", ", tables);

        if (tables.Count == 0 || !await ConfirmPurgeAsync(emptied, whose))
        {
            PurgeDataStatusTextBlock.Text = "Nothing was purged.";
            return;
        }

        PurgeDataButton.IsEnabled = false;
        PurgeDataStatusTextBlock.Text = "Purging...";

        if (users == UnkeptTrialUsers)
        {
            try
            {
                await PurgeUnkeptRunsAsync(line => PurgeDataStatusTextBlock.Text = line, PurgeRecordedData.UserGroups.Where(chosen.Contains).ToArray()).ConfigureAwait(true);
                if (graph)
                {
                    _graphSnapshot = null;
                    _graphNodesSnapshot = null;
                }
                string status = PurgeDataStatusTextBlock.Text;
                await LoadPurgeUsersAsync().ConfigureAwait(true);
                PurgeDataStatusTextBlock.Text = status;
            }
            finally
            {
                PurgeDataButton.IsEnabled = ChosenPurgeGroups().Count > 0;
            }
            return;
        }

        try
        {
            _log.Info($"Purge started for {whose}: {emptied}");
            var failures = new System.Collections.Generic.List<string>();

            // Each kind is emptied by its own shared function, as the function app's identity; nothing is purged from here.
            var order = users.IsEveryone ? PurgeRecordedData.Groups : PurgeRecordedData.UserGroups;
            var functions = order.Where(chosen.Contains).Select(SharedPurgeClient.FunctionFor).ToArray();

            if (_generateClient is null || CreateFunctionAppTokenProvider() is not { } tokenProvider)
                failures.Add("Nothing was purged: the function app is not configured, so the shared purge functions cannot be called. Run Deploy All.");
            else
            {
                var client = SharedPurgeClient.Beside(_generateClient.InvokeUri, tokenProvider);
                foreach (string function in functions)
                    failures.AddRange((await client.PurgeAsync(function, users, CancellationToken.None)).Failures);
            }

            if (failures.Count == 0)
            {
                PurgeDataStatusTextBlock.Text = $"Purged {emptied} for {whose} at {DateTimeOffset.Now:HH:mm:ss}.";
                _log.Info("Purge finished; every chosen table emptied");

                // Cleared after a clean purge, so a second click cannot purge again without a new choice.
                foreach (var box in _purgeBoxes.Values)
                    box.IsChecked = false;
                PurgeChoiceChanged();
            }
            else
            {
                PurgeDataStatusTextBlock.Text = $"Purge finished with {LogDetail.Plural(failures.Count, "failure")}; the other tables were emptied:\n{string.Join("\n", failures)}";
                _log.Error("Purge finished with failures: " + string.Join("; ", failures));
            }

            // The tabs hold what they last read, so they are told to read again rather than show what no longer exists.
            if (graph)
            {
                _graphSnapshot = null;
                _graphNodesSnapshot = null;
            }

            // The users come from Transcripts, so the list is read again once any of them may have gone; the counts are read again either way.
            if (transcripts)
            {
                string status = PurgeDataStatusTextBlock.Text;
                await LoadPurgeUsersAsync().ConfigureAwait(true);
                PurgeDataStatusTextBlock.Text = status;
            }
            else
                await ReadPurgeCountsAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            PurgeDataStatusTextBlock.Text = "Purge failed: " + ex.Message;
            _log.Error("Purge failed: " + ex.Message);
        }
        finally
        {
            PurgeDataButton.IsEnabled = ChosenPurgeGroups().Count > 0;
        }
    }

    private async Task<bool> ConfirmPurgeAsync(string emptied, string whose)
    {
        if (Content is not FrameworkElement { XamlRoot: not null } root)
            return false;

        var typed = new TextBox { PlaceholderText = $"Type {PurgeConfirmationWord} to confirm" };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = whose == "all users"
                ? $"Every row in {emptied} will be deleted from Azure Data Explorer, for all users. This cannot be undone."
                : $"The rows in {emptied} for {whose} will be deleted from Azure Data Explorer. Everyone else keeps theirs. This cannot be undone."
        });
        body.Children.Add(typed);

        var dialog = new ContentDialog
        {
            Title = "Purge?",
            Content = body,
            PrimaryButtonText = "Purge",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
            XamlRoot = root.XamlRoot
        };
        typed.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = string.Equals(typed.Text.Trim(), PurgeConfirmationWord, StringComparison.Ordinal);

        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
