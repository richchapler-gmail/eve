using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace eve.Controls;

// The one footer under every table: at the left what the rows are, how current and how many, at the right Newer, the rows shown, Older and Auto Refresh.
// What a table holds is said under the table, not on the window's status line, which is for what is running.
public sealed class TableFooter : UserControl
{
    private readonly TextBlock _facts = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
    private readonly Button _newer = StandardButtons.Create("", "Newer", "Newer");
    private readonly Button _older = StandardButtons.Onward("Older", "Older");
    private readonly TextBlock _rows = new() { MinWidth = 80, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleSwitch _autoRefresh = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _pager;

    public event EventHandler? NewerClick;
    public event EventHandler? OlderClick;
    public event EventHandler? AutoRefreshToggled;

    public TableFooter()
    {
        _facts.FontSize = StyleSizes.Body;
        _facts.Foreground = StyleBrushes.Named("LabelTextBrush");
        _rows.FontSize = StyleSizes.Body;
        _rows.Foreground = StyleBrushes.Named("LabelTextBrush");
        _autoRefresh.Style = (Style)Application.Current.Resources["AutoRefreshSwitchStyle"];
        _autoRefresh.Margin = new Thickness(6, 0, 0, 0);
        _newer.Click += (_, _) => NewerClick?.Invoke(this, EventArgs.Empty);
        _older.Click += (_, _) => OlderClick?.Invoke(this, EventArgs.Empty);
        _autoRefresh.Toggled += (_, _) => AutoRefreshToggled?.Invoke(this, EventArgs.Empty);
        HorizontalAlignment = HorizontalAlignment.Stretch;
        // The footer is the table's last row, on the heading's bar under a hairline, so the table is framed top and bottom; a UserControl
        // draws no Background of its own, so the bar is a Border round the layout.
        _pager = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _newer, _rows, _older, _autoRefresh } };
        Grid.SetColumn(_pager, 1);
        var layout = new Grid { ColumnSpacing = 12 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.Children.Add(_facts);
        layout.Children.Add(_pager);
        Content = new Border
        {
            Background = StyleBrushes.Named("BarBrush"),
            BorderBrush = StyleBrushes.Named("RuleBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(6, 3, 6, 3),
            Child = layout,
        };
    }

    // The table's facts, each a status part, "2,765 texts | Newest 10:02 | Read 10:58:26", set apart the way the status rules say.
    public void ShowFacts(params string?[] parts)
    {
        _facts.Text = eve.Data.FooterStatus.Join(parts);
        ToolTipService.SetToolTip(_facts, _facts.Text.Length > 0 ? _facts.Text : null);
    }

    // "Rows 1–23", what the page shows.
    public string RowsText { get => _rows.Text; set => _rows.Text = value; }

    public bool CanGoNewer { get => _newer.IsEnabled; set => _newer.IsEnabled = value; }

    public bool CanGoOlder { get => _older.IsEnabled; set => _older.IsEnabled = value; }

    // Shown only on a table that watches something writing on its own clock.
    public bool ShowsAutoRefresh
    {
        get => _autoRefresh.Visibility == Visibility.Visible;
        set => _autoRefresh.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool IsAutoRefreshOn { get => _autoRefresh.IsOn; set => _autoRefresh.IsOn = value; }

    public bool IsAutoRefreshLoaded => _autoRefresh.IsLoaded;
}
