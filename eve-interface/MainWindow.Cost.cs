using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using maas.Data;
using maas.Diagnostics;
using maas.Deploy;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace maas;

// Read-only Cost tab in its own file, so this tab does not add more weight to MainWindow.xaml.cs.
// Money is derived on read from token counts plus Rates, so past calls keep the prices that were effective when they ran.
public sealed partial class MainWindow
{
    private DataExplorerCostStore? _costStore;

    // The table under the dashboard: every vendor collapsed, expanded a level at a time; the open keys survive a refresh.
    private readonly ObservableCollection<CostTreeRow> _costTreeRows = [];
    private readonly HashSet<string> _costTreeOpen = new(StringComparer.Ordinal);
    private IReadOnlyList<CostTreeNode> _costTree = [];

    private bool _costRefreshInFlight;

    // The rate table a run's answers are priced with, read once per session: money is derived on
    // read, so a page that shows a dollar figure needs the same rates the Costs tab prices with.
    private CostRateTable? _rates;

    private async void CostTabButton_Click(object sender, RoutedEventArgs e)
    {
        await TabOpenWork.ShowThenRunAsync(
            () =>
            {
                ShowTab(AppTab.Cost);
            },
            () => RunFooterActivityAsync("Budget", "Reading Budget", RefreshCostOverlayAsync));
    }

    // Best effort and never the reason a turn fails: an unreadable rate table leaves the rows unpriced.
    private async Task<CostRateTable> ReadRatesBestEffortAsync()
    {
        if (_rates != null)
            return _rates;

        try
        {
            InitializeCostStore();

            if (_costStore == null)
                return CostRateTable.Empty;

            _rates = await _costStore.QueryRatesAsync();
            return _rates;
        }
        catch (Exception ex)
        {
            _log.Error("The Rates table could not be read, so a run's answers stay unpriced: " + ex.Message);
            return CostRateTable.Empty;
        }
    }

    private async void RefreshCostButton_Click(object sender, RoutedEventArgs e)
        => await RunFooterActivityAsync("Budget", "Reading Budget", RefreshCostOverlayAsync);

    // Copies the table as it is open on screen, so what is pasted is what was being read.
    private void CopyCostButton_Click(object sender, RoutedEventArgs e)
    {
        var text = new StringBuilder();
        text.AppendLine("Level\tName\tMonth to date\tProjected\tDetail");

        foreach (var row in _costTreeRows)
            text.AppendLine(row.ToClipboardLine());

        CopyTextToClipboard(text.ToString(), LogDetail.Plural(_costTreeRows.Count, "cost row"), sender);
    }

    private void InitializeCostStore()
    {
        if (_costStore != null)
            return;

        string? queryUri = GetKustoQueryUri();
        string databaseName = GetKustoDatabase();

        if (string.IsNullOrWhiteSpace(queryUri) || string.IsNullOrWhiteSpace(databaseName))
        {
            _log.Error("Kusto cost queries are not configured; the Cost tab cannot read the ledger. Run the Azure Data Explorer step to capture dataExplorerQueryUri.");
            return;
        }

        if (_authService.Credential is null)
        {
            _log.Error("Data Explorer cost queries need the application registration; the Cost tab cannot read the ledger.");
            return;
        }

        // Table names come from the schema resolver, not a deploy capture, so queries cannot outlive the table names they target.
        _costStore = new DataExplorerCostStore(
            queryUri,
            databaseName,
            CostQuery.ResolveTableName(),
            CostQuery.ResolveRatesTableName(),
            _authService.Credential,
            // Resolved as InitializeTranscriptStore resolves it, so turns are counted from the table the Transcripts tab shows.
            Environment.GetEnvironmentVariable("MAAS_DATA_EXPLORER_TRANSCRIPTS_TABLE") ?? _authService.LocalConfig?.DataExplorerTranscriptsTable ?? EveTables.Transcripts);
    }

    private async Task RefreshCostOverlayAsync()
    {
        // Refreshes do not stack, for the reason RefreshLogOverlayAsync gives: two interleaved
        // reads leave the collections holding half of each.
        if (_costRefreshInFlight)
            return;

        _costRefreshInFlight = true;

        try
        {
            InitializeCostStore();

            string? waitLine = PageWaitLine("Costs", _costStore is not null, RefreshCostOverlayAsync,
                "The Cost tab is not connected to Data Explorer: no query URI is recorded or found live. Deploy Azure Data Explorer from the Deploy page.", out string statusLine);
            if (waitLine is not null || _costStore is null)
            {
                ShowCostReadFailure(statusLine);
                return;
            }

            IReadOnlyList<CostEntry> entries;

            // Costs and Rates are read under separate catches so a Rates failure does not erase a Costs read that already succeeded.
            try
            {
                entries = await _costStore.QueryRecentAsync();
            }
            catch (Exception ex) when (LogQueryFailure.ReadsAsMissingTable(ex, _costStore.TableName))
            {
                // A missing Costs table means no calls yet, not a failure: the table is created by the graph schema when it is deployed.
                // The honest answer is none, and a red FAILED banner would teach a reader to distrust a truthful tab.
                ShowCostSummary(
                    CostSummary.Empty,
                    $"No calls yet. The {_costStore.TableName} table does not exist in {_costStore.DatabaseName}; it is created when the graph schema is deployed.");
                await RefreshCostAnalysisAsync(CostRateTable.Empty);
                return;
            }
            catch (Exception ex)
            {
                // Show the short reason, because LogQueryFailure.Reason is what turns Kusto's undifferentiated 400 into a table-specific sentence.
                string reason = "Cost read FAILED: " + DescribeReadFailure("Budget", ex, RefreshCostOverlayAsync, describe: LogQueryFailure.Reason);
                ShowCostReadFailure(reason);
                ReportFooterActivityFailure(reason);
                return;
            }

            CostRateTable rates;
            bool ratesTableMissing = false;

            try
            {
                // The Rates read is not optional once the table exists, because a full grid of "-" cannot tell an empty Rates table from a broken query.
                rates = await _costStore.QueryRatesAsync();
            }
            catch (Exception ex) when (LogQueryFailure.ReadsAsMissingTable(ex, _costStore.RatesTableName))
            {
                // A missing Rates table is the same kind of nothing as a missing Costs table: the schema has not been deployed.
                rates = CostRateTable.Empty;
                ratesTableMissing = true;
            }
            catch (Exception ex)
            {
                string reason = "Rates read FAILED: " + DescribeReadFailure("Budget", ex, RefreshCostOverlayAsync, describe: LogQueryFailure.Reason);
                ShowCostReadFailure(reason);
                ReportFooterActivityFailure(reason);
                return;
            }

            var summary = new CostLedger(rates).Summarize(entries, DateTimeOffset.Now);

            // Run prices against whatever this read returned, so the two pages cannot
            // disagree once the tab has been opened.
            _rates = rates;

            // An empty Rates table needs a sentence, not a column of dashes, and a missing Rates table needs a different sentence from an empty one.
            // Costs and Rates are created together, so calls plus a missing Rates table means a half-applied schema, not that nothing happened.
            string? note =
                ratesTableMissing && summary.Calls.Count == 0
                    ? $"No calls yet. The {_costStore.RatesTableName} table does not exist in {_costStore.DatabaseName} either; both are created when the graph schema is deployed."
                : ratesTableMissing
                    ? $"Nothing can be priced: the {_costStore.RatesTableName} table does not exist in {_costStore.DatabaseName}. It is created when the graph schema is deployed."
                : summary.HasNoRates && summary.Calls.Count > 0
                    ? $"No rates are entered, so nothing can be priced. Run Model Rates on Deployment, which fills the {_costStore.RatesTableName} table from Configuration's Models group."
                    : null;

            ShowCostSummary(summary, note);
            await RefreshCostAnalysisAsync(rates);
        }
        finally
        {
            _costRefreshInFlight = false;
        }
    }

    // A failed read shows nothing it did not read: the totals say unknown rather than $0.00 or no calls, and the reason is said once, here.
    private void ShowCostReadFailure(string reason)
    {
        ShowCostSummary(CostSummary.Empty, reason);

        ShowCostAnalysisUnread(string.Empty);
        // The spend heading is where the eye lands, so it says why nothing was read rather than "Not read".
        ShowCostSpendUnread(reason);
    }

    private void ShowCostSummary(CostSummary summary, string? note)
    {
        // Display() is used because it carries "at least" and the unpriced and unmeasured counts with the amount.

        CostStatusTextBlock.Text = note ?? string.Empty;
        CostStatusTextBlock.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;

    }

    private CostAnalysis? _costAnalysis;
    private CostSpend? _costSpend;

    private sealed record CostSourceRead<T>(IReadOnlyList<T> Rows, bool Failed);

    // Each source is read under its own catch, so a missing AzureCosts table still leaves the ledger and the turns on screen.
    private async Task RefreshCostAnalysisAsync(CostRateTable rates)
    {
        if (_costStore == null)
        {
            ShowCostAnalysisUnread("Nothing was read: the Cost tab is not connected to Data Explorer.");
            return;
        }

        var store = _costStore;
        DateOnly today = CostAnalysis.DayOf(DateTimeOffset.UtcNow);
        DateOnly floor = CostAnalysis.ReadFloor(today);
        string since = CostAnalysis.DayText(floor);
        var notes = new List<string>();

        var ledger = await ReadCostSourceAsync(
            () => store.QueryWindowAsync(floor),
            store.TableName,
            notes,
            $"{store.TableName} does not exist in {store.DatabaseName}, so the ledger has no calls.",
            emptyNote: null);

        var azure = await ReadCostSourceAsync(
            () => store.QueryAzureCostsAsync(floor),
            store.AzureCostsTableName,
            notes,
            $"{store.AzureCostsTableName} does not exist in {store.DatabaseName}: deploy the costs tables, then run the costs pipeline.",
            $"{store.AzureCostsTableName} is empty since {since}: run the costs pipeline.");

        var anthropic = await ReadCostSourceAsync(
            () => store.QueryAnthropicCostsAsync(floor),
            store.AnthropicCostsTableName,
            notes,
            $"No Anthropic actuals: {store.AnthropicCostsTableName} does not exist in {store.DatabaseName}. Claude figures come from the ledger.",
            $"No Anthropic actuals since {since}: {store.AnthropicCostsTableName} is empty. Set the Anthropic Admin Key row and run the costs pipeline; Claude figures come from the ledger.");

        var turns = await ReadCostSourceAsync(
            () => store.QueryTurnsAsync(floor),
            store.TranscriptsTableName,
            notes,
            $"{store.TranscriptsTableName} does not exist in {store.DatabaseName}, so there are no turns to divide by.",
            $"No turns in {store.TranscriptsTableName} since {since}, so there is nothing to divide per-turn figures by.");

        if (ledger.Rows.Count >= CostQuery.WindowRowCeiling)
            notes.Add($"The {store.TableName} read stopped at {CostQuery.WindowRowCeiling:N0} calls, so the ledger for the earliest days read is incomplete.");

        var manifest = ReadCostManifestResources(notes);

        var analysis = new CostAnalysis(new CostAnalysisInputs(
            ledger.Rows,
            rates,
            azure.Rows,
            anthropic.Rows,
            turns.Rows,
            manifest,
            LedgerRead: !ledger.Failed,
            TurnsRead: !turns.Failed));

        var foreign = analysis.Currencies.Where(currency => !string.Equals(currency, "USD", StringComparison.Ordinal)).ToList();
        if (foreign.Count > 0)
            notes.Add($"Cost rows carry {string.Join(", ", foreign)} as well as or instead of USD; amounts are summed as written.");

        _costAnalysis = analysis;

        ShowCostAnalysis(analysis, today, notes, anthropic.Rows, azure.Rows, manifest, new CostLedger(rates).PriceAll(ledger.Rows));
    }

    private static async Task<CostSourceRead<T>> ReadCostSourceAsync<T>(
        Func<Task<IReadOnlyList<T>>> read,
        string tableName,
        List<string> notes,
        string missingNote,
        string? emptyNote)
    {
        try
        {
            var rows = await read();

            if (rows.Count == 0 && emptyNote != null)
                notes.Add(emptyNote);

            return new CostSourceRead<T>(rows, false);
        }
        catch (Exception ex) when (LogQueryFailure.ReadsAsMissingTable(ex, tableName))
        {
            notes.Add(missingNote);
            return new CostSourceRead<T>(Array.Empty<T>(), false);
        }
        catch (Exception ex)
        {
            notes.Add($"{tableName} read FAILED: {LogQueryFailure.Reason(ex)}.");
            return new CostSourceRead<T>(Array.Empty<T>(), true);
        }
    }

    // The ARM id of every declared resource, as the deploy composes it, so the By resource section matches against the ids the deploy creates.
    private IReadOnlyList<CostManifestResource> ReadCostManifestResources(List<string> notes)
    {
        try
        {
            var context = BuildDeployContext();

            if (string.IsNullOrWhiteSpace(context.SubscriptionId))
                notes.Add("No subscription is selected on Deployment, so no Azure cost can be matched to a manifest resource.");

            var resources = new List<CostManifestResource>();

            foreach (var resource in DeployManifest.Resources(context))
            {
                try
                {
                    resources.Add(new CostManifestResource(
                        resource.Id, resource.Name, DeployManifest.ArmIdFor(resource.Id, context), CostTieOffs.Parse(resource.CostTieOff) ?? CostTieOff.Shared));
                }
                catch (InvalidOperationException)
                {
                    // A resource whose id cannot be composed matches nothing, which reads as "not in the manifest" on its costs.
                }
            }

            return resources;
        }
        catch (Exception ex)
        {
            notes.Add("The manifest could not be resolved, so every resource reads as not in the manifest: " + ex.Message);
            return [];
        }
    }

    private void ShowCostAnalysisUnread(string reason)
    {
        _costAnalysis = null;

        CostAnalysisStatusTextBlock.Text = reason;
        CostAnalysisStatusTextBlock.Visibility = string.IsNullOrEmpty(reason) ? Visibility.Collapsed : Visibility.Visible;

        foreach (var block in new[] { CostDashAnthropicTextBlock, CostDashAzureTextBlock })
            block.Text = "-";
        foreach (var block in new[] { CostDashAnthropicLatestTextBlock, CostDashAzureLatestTextBlock, CostDashPerTurnTextBlock })
            block.Text = string.Empty;
        CostDashChartGrid.Children.Clear();
        CostDashChartAxisGrid.Children.Clear();
        CostDashChartScaleGrid.Children.Clear();
        CostDashShareCanvas.Children.Clear();
        CostDashShareItems.ItemsSource = null;
        CostDashShareCenterTextBlock.Text = string.Empty;
        ShowCostSpendUnread(reason.Length > 0 ? reason : "Not read");

        _costTree = [];
        ShowCostTree();
    }

    private void ShowCostAnalysis(
        CostAnalysis analysis,
        DateOnly today,
        IReadOnlyList<string> notes,
        IReadOnlyList<AnthropicCostRow> anthropic,
        IReadOnlyList<AzureCostRow> azure,
        IReadOnlyList<CostManifestResource> manifest,
        IReadOnlyList<PricedCost> calls)
    {
        CostAnalysisStatusTextBlock.Text = string.Join(" ", notes);
        CostAnalysisStatusTextBlock.Visibility = notes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        var spend = analysis.Spend(today);
        ShowCostSpend(spend);
        ShowCostDashboard(analysis, today);

        _costTree = CostTree.Build(
            new DateOnly(today.Year, today.Month, 1),
            today,
            anthropic,
            azure,
            resourceId => CostAnalysis.MatchManifest(resourceId, manifest)?.Name ?? LastResourceSegment(resourceId),
            calls,
            spend.ClaudeProjected.Display,
            spend.AzureProjected.Display);
        ShowCostTree();
    }

    private static string LastResourceSegment(string resourceId)
    {
        string id = CostAnalysis.NormalizeResourceId(resourceId);
        int slash = id.LastIndexOf('/');
        return slash >= 0 && slash < id.Length - 1 ? id[(slash + 1)..] : id;
    }

    private void ShowCostTree()
    {
        _costTreeRows.Clear();
        foreach (var (node, depth) in CostTree.Visible(_costTree, _costTreeOpen))
            _costTreeRows.Add(new CostTreeRow(node, depth, _costTreeOpen.Contains(node.Key)));

        CostTreeListView.ItemsSource ??= _costTreeRows;
    }

    private void CostTreeListView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not CostTreeRow { CanOpen: true } row)
            return;

        if (!_costTreeOpen.Remove(row.Node.Key))
            _costTreeOpen.Add(row.Node.Key);

        ShowCostTree();
    }

    // The range picked on the spend box; Month To Date unless another is picked.
    private CostRange SelectedCostRange => CostSpendRangeComboBox?.SelectedIndex switch
    {
        1 => CostRange.Last30Days,
        2 => CostRange.Last7Days,
        3 => CostRange.Last2Days,
        _ => CostRange.MonthToDate,
    };

    private void CostSpendRangeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_costSpend is { } spend)
        {
            ShowCostSpend(spend);
            if (_costAnalysis is { } analysis)
                ShowCostDashboard(analysis, spend.Today);
        }
    }

    private void ShowCostSpend(CostSpend spend)
    {
        _costSpend = spend;
        var range = SelectedCostRange;
        if (range == CostRange.MonthToDate || _costAnalysis is not { } analysis)
        {
            CostSpendRangeHeaderTextBlock.Text = CostAnalysis.RangeLabel(CostRange.MonthToDate);
            SetCostFigure(CostSpendAzureMonthTextBlock, spend.AzureMonthToDate);
            SetCostFigure(CostSpendClaudeMonthTextBlock, spend.ClaudeMonthToDate);
            SetCostFigure(CostSpendTotalMonthTextBlock, spend.TotalMonthToDate);
        }
        else
        {
            var spent = analysis.Spent(range, spend.Today);
            CostSpendRangeHeaderTextBlock.Text = spent.Label;
            SetCostFigure(CostSpendAzureMonthTextBlock, spent.Azure);
            SetCostFigure(CostSpendClaudeMonthTextBlock, spent.Claude);
            SetCostFigure(CostSpendTotalMonthTextBlock, spent.Total);
        }
        SetCostFigure(CostSpendAzureProjectedTextBlock, spend.AzureProjected);
        SetCostFigure(CostSpendClaudeProjectedTextBlock, spend.ClaudeProjected);
        SetCostFigure(CostSpendTotalProjectedTextBlock, spend.TotalProjected);

        CostSpendHeaderTextBlock.Text = $"This month, {spend.Today:MMMM}: {spend.RemainingDays} of {spend.DaysInMonth} UTC days left; hover a figure for how it was reached.";
    }

    private void ShowCostSpendUnread(string reason)
    {
        _costSpend = null;
        foreach (var block in new[]
                 {
                     CostSpendAzureMonthTextBlock, CostSpendClaudeMonthTextBlock, CostSpendTotalMonthTextBlock,
                     CostSpendAzureProjectedTextBlock, CostSpendClaudeProjectedTextBlock, CostSpendTotalProjectedTextBlock
                 })
        {
            block.Text = "-";
            ToolTipService.SetToolTip(block, reason);
        }

        CostSpendHeaderTextBlock.Text = reason;
    }

    // ---- the dashboard: what the vendors billed, in three tiles and the month's daily bars ------------------------------------------

    private static readonly SolidColorBrush AzureInk = new(Windows.UI.Color.FromArgb(0xFF, 0x2A, 0x78, 0xD6));
    private static readonly SolidColorBrush AnthropicInk = new(Windows.UI.Color.FromArgb(0xFF, 0xEB, 0x68, 0x34));
    private static readonly SolidColorBrush MutedInk = new(Windows.UI.Color.FromArgb(0xFF, 0x55, 0x55, 0x55));
    private static readonly SolidColorBrush GridInk = new(Windows.UI.Color.FromArgb(0xFF, 0xE6, 0xEA, 0xEF));
    private static readonly SolidColorBrush OtherInk = new(Windows.UI.Color.FromArgb(0xFF, 0x9A, 0xA4, 0xAF));

    // Azure's slices take the palette's next slots after Anthropic's orange, largest resource first: blue, aqua, yellow, magenta.
    private static readonly SolidColorBrush[] AzureSliceInks =
    [
        AzureInk,
        new(Windows.UI.Color.FromArgb(0xFF, 0x1B, 0xAF, 0x7A)),
        new(Windows.UI.Color.FromArgb(0xFF, 0xED, 0xA1, 0x00)),
        new(Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x7B, 0xA4)),
    ];

    // eve-documentation/DECISIONS.md#decision-the-cost-dashboard-shows-only-what-the-vendors-report
    // The vendor tiles and the per-turn line follow the page's range; the daily bars and the shares are a calendar of the month and stay the month's.
    private void ShowCostDashboard(CostAnalysis analysis, DateOnly today)
    {
        var range = SelectedCostRange;
        string label = CostAnalysis.RangeLabel(range);
        var (from, through) = CostAnalysis.RangeDays(range, today);
        var days = Enumerable.Range(0, through.DayNumber - from.DayNumber + 1).Select(offset => analysis.DayOrEmpty(from.AddDays(offset))).ToList();

        var anthropic = VendorDays(days, day => day.AnthropicActual);
        var azure = VendorDays(days, day => day.AzureBilled);

        CostDashAnthropicTitleTextBlock.Text = $"Anthropic, {label}";
        CostDashAzureTitleTextBlock.Text = $"Azure, {label}";
        CostDashAnthropicTextBlock.Text = CostMoney.Format(anthropic.Sum);
        CostDashAnthropicLatestTextBlock.Text = ReportedThrough("Anthropic's cost report", anthropic.Latest, analysis.AnthropicPulledAt, label);
        CostDashAzureTextBlock.Text = CostMoney.Format(azure.Sum);
        CostDashAzureLatestTextBlock.Text = ReportedThrough("Azure Cost Management", azure.Latest, analysis.AzurePulledAt, label);

        int turns = days.Sum(day => day.TurnCount);
        CostDashPerTurnTextBlock.Text = turns > 0
            ? $"Per turn, {label}: {CostMoney.Format((anthropic.Sum + azure.Sum) / turns)}, what both vendors billed divided by {turns} turns"
            : $"Per turn, {label}: no turns yet.";

        var first = new DateOnly(today.Year, today.Month, 1);
        var month = Enumerable.Range(0, today.Day).Select(offset => analysis.DayOrEmpty(first.AddDays(offset))).ToList();
        ShowCostDailyChart(analysis, today);
        ShowCostShares(analysis, today, VendorDays(month, day => day.AnthropicActual).Sum);
    }

    // The sum of one vendor's reported days, and the last day it has reported; a day it has not reported adds nothing.
    private static (decimal Sum, DateOnly? Latest) VendorDays(IEnumerable<CostDay> days, Func<CostDay, decimal?> reported)
    {
        decimal sum = 0m;
        DateOnly? latest = null;
        foreach (var day in days)
        {
            if (reported(day) is not decimal amount)
                continue;
            sum += amount;
            latest = day.Date;
        }

        return (sum, latest);
    }

    private static string ReportedThrough(string source, DateOnly? latest, DateTimeOffset? pulled, string rangeLabel)
        => (latest is DateOnly day
                ? $"{source}, reported through {day:MMM d} (UTC); later days are not billed yet."
                : $"{source} has reported no day in {rangeLabel} yet.")
           + (pulled is { } at ? $" Last pulled {DisplayClock.Format(at, "MMM d")} at {DisplayClock.Clock(at)}." : " Never pulled.");

    // One column per day of the month; a day still to come is an empty column, so the month's shape is visible from its first day.
    private void ShowCostDailyChart(CostAnalysis analysis, DateOnly today)
    {
        CostDashChartGrid.Children.Clear();
        CostDashChartGrid.ColumnDefinitions.Clear();
        CostDashChartAxisGrid.Children.Clear();
        CostDashChartAxisGrid.ColumnDefinitions.Clear();
        CostDashChartScaleGrid.Children.Clear();

        var first = new DateOnly(today.Year, today.Month, 1);
        int days = DateTime.DaysInMonth(today.Year, today.Month);
        var bars = Enumerable.Range(0, days)
            .Select(offset => first.AddDays(offset))
            .Select(date => (Date: date, Day: date <= today ? analysis.DayOrEmpty(date) : null))
            .ToList();

        decimal tallest = bars.Max(bar => bar.Day is null ? 0m : (bar.Day.AnthropicActual ?? 0m) + (bar.Day.AzureBilled ?? 0m));
        var (top, step) = CostShares.Axis(tallest);
        double height = CostDashChartGrid.Height;

        // Gridlines and their dollar labels, recessive, so the bars carry the eye.
        for (decimal tick = 0m; tick <= top; tick += step)
        {
            double y = height - (double)(tick / top) * height;
            var line = new Microsoft.UI.Xaml.Shapes.Rectangle { Height = 1, Fill = GridInk, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(50, y, 0, 0) };
            var label = new TextBlock { Text = CostMoney.Format(tick), FontSize = StyleSizes.Hint, Foreground = MutedInk, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, Math.Max(0, y - 7), 0, 0) };
            CostDashChartScaleGrid.Children.Add(line);
            CostDashChartScaleGrid.Children.Add(label);
        }

        for (int i = 0; i < bars.Count; i++)
        {
            CostDashChartGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            CostDashChartAxisGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var (date, day) = bars[i];
            if (i == 0 || (i + 1) % 5 == 0 || date == today)
            {
                var label = new TextBlock { Text = date.Day.ToString(System.Globalization.CultureInfo.InvariantCulture), FontSize = StyleSizes.Hint, Foreground = MutedInk, HorizontalAlignment = HorizontalAlignment.Center };
                Grid.SetColumn(label, i);
                CostDashChartAxisGrid.Children.Add(label);
            }

            if (day is null)
                continue;

            decimal anthropic = day.AnthropicActual ?? 0m;
            decimal azure = day.AzureBilled ?? 0m;

            // The whole column is the hover target, not only the bars, so a short day is as easy to point at as a tall one.
            var target = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            var column = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Spacing = 2 };
            target.Children.Add(column);
            if (anthropic > 0m)
                column.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Height = Math.Max(1, (double)(anthropic / top) * height), Fill = AnthropicInk, RadiusX = 2, RadiusY = 2 });
            if (azure > 0m)
                column.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Height = Math.Max(1, (double)(azure / top) * height), Fill = AzureInk, RadiusX = 2, RadiusY = 2 });

            ToolTipService.SetToolTip(target,
                $"{date:ddd MMM d} (UTC)\nAnthropic {(day.AnthropicActual is decimal billed ? CostMoney.Format(billed) : "not reported yet")}\nAzure {(day.AzureBilled is decimal azureBilled ? CostMoney.Format(azureBilled) : "not reported yet")}");
            Grid.SetColumn(target, i);
            CostDashChartGrid.Children.Add(target);
        }

        CostDashChartHeaderTextBlock.Text = $"Daily, as billed, {first:MMMM yyyy}: day of the month (UTC) across, dollars up; hover a day for its figures.";
    }

    // The month as billed, split by who was paid: Anthropic and the largest Azure resources, with the rest as one slice.
    private void ShowCostShares(CostAnalysis analysis, DateOnly today, decimal anthropic)
    {
        var first = new DateOnly(today.Year, today.Month, 1);
        var shares = CostShares.Build(anthropic, analysis.ByResource(first, today).Select(resource => (resource.Name, resource.Cost)));

        CostDashShareCanvas.Children.Clear();
        var rows = new List<CostShareRow>();
        double start = -90;
        const double radius = 70, inner = 44, center = 70;
        int azureIndex = 0;

        foreach (var share in shares)
        {
            var fill = share.IsAnthropic ? AnthropicInk : share.IsOther ? OtherInk : AzureSliceInks[Math.Min(azureIndex++, AzureSliceInks.Length - 1)];
            double sweep = Math.Max(0.5, share.Share * 360);
            var slice = DonutSlice(center, radius, inner, start, Math.Min(sweep, 359.99), fill);
            ToolTipService.SetToolTip(slice, $"{share.Name}: {CostMoney.Format(share.Amount)}, {share.Share:P0} of the month");
            CostDashShareCanvas.Children.Add(slice);
            start += sweep;
            rows.Add(new CostShareRow(share.Name, $"{CostMoney.Format(share.Amount)} · {share.Share:P0}", fill));
        }

        CostDashShareItems.ItemsSource = rows;
        CostDashShareCenterTextBlock.Text = shares.Count == 0 ? "Nothing\nbilled yet" : CostMoney.Format(shares.Sum(share => share.Amount));
        CostDashShareHeaderTextBlock.Text = $"{first:MMMM} by who was paid, as billed";
    }

    // A ring segment from startDegrees clockwise through sweep, with a 2px gap left at its end so slices read apart.
    private static Microsoft.UI.Xaml.Shapes.Path DonutSlice(double center, double outer, double inner, double startDegrees, double sweep, Brush fill)
    {
        double gap = sweep > 3 ? 1.2 : 0;
        Windows.Foundation.Point At(double r, double degrees)
            => new(center + r * Math.Cos(degrees * Math.PI / 180), center + r * Math.Sin(degrees * Math.PI / 180));

        double end = startDegrees + sweep - gap;
        bool large = sweep - gap > 180;

        var figure = new PathFigure { StartPoint = At(outer, startDegrees), IsClosed = true };
        figure.Segments.Add(new ArcSegment { Point = At(outer, end), Size = new Windows.Foundation.Size(outer, outer), SweepDirection = SweepDirection.Clockwise, IsLargeArc = large });
        figure.Segments.Add(new LineSegment { Point = At(inner, end) });
        figure.Segments.Add(new ArcSegment { Point = At(inner, startDegrees), Size = new Windows.Foundation.Size(inner, inner), SweepDirection = SweepDirection.Counterclockwise, IsLargeArc = large });

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Fill = fill };
    }

    private static void SetCostFigure(TextBlock block, CostFigure figure)
    {
        block.Text = figure.Display;
        ToolTipService.SetToolTip(block, figure.Tooltip);
    }
}


// One line of the donut's legend: the slice's colour, its name, and its dollars and share.
public sealed record CostShareRow(string Name, string Figures, Brush Fill);

// One row of the Costs table as drawn: the node, how deep it sits, and whether it is open.
public sealed class CostTreeRow
{
    private const string OpenGlyph = "\uE70D";
    private const string CollapsedGlyph = "\uE76C";

    public CostTreeRow(CostTreeNode node, int depth, bool isOpen)
    {
        Node = node;
        Depth = depth;
        IsOpen = isOpen;
    }

    public CostTreeNode Node { get; }

    public int Depth { get; }

    public bool IsOpen { get; }

    public bool CanOpen => Node.Children.Count > 0;

    public Thickness Indent => new(Depth * 20, 0, 0, 0);

    public string Glyph => IsOpen ? OpenGlyph : CollapsedGlyph;

    public double GlyphOpacity => CanOpen ? 0.7 : 0;

    public string Name => Node.Name;

    public string Amount => Node.DisplayAmount;

    public string Projected => Node.Projected;

    public string Detail => Node.Detail;

    public Windows.UI.Text.FontWeight Weight => Node.Level == CostTreeLevel.Vendor ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;

    public string ToClipboardLine() => $"{Node.Level}\t{new string(' ', Depth * 2)}{Name}\t{Amount}\t{Projected}\t{Detail}";
}
