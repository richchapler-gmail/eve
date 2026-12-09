using System;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace maas.Controls;

// A table's column heading that is also its filter: the heading, a funnel, and what it is filtered to; pressed, it opens one panel, the sorts
// at its top when the table sorts by it, then the column named, how it compares, the list or search box it holds, and Apply and Clear.
[ContentProperty(Name = nameof(Filter))]
public sealed class HeaderFilter : Button
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(HeaderFilter), new PropertyMetadata(string.Empty, (sender, _) => ((HeaderFilter)sender).ShowState()));

    public static readonly DependencyProperty FilterProperty =
        DependencyProperty.Register(nameof(Filter), typeof(FrameworkElement), typeof(HeaderFilter), new PropertyMetadata(null, (sender, _) => ((HeaderFilter)sender).Attach()));

    // The heading's words, "Type".
    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    // The list or search box the heading opens.
    public FrameworkElement? Filter
    {
        get => (FrameworkElement?)GetValue(FilterProperty);
        set => SetValue(FilterProperty, value);
    }

    // When true the heading is what it is set to, as a time range always has one, and there is nothing to clear; otherwise it adds that only once it narrows the rows.
    public bool ShowsValueAlways { get; set; }

    // When true the panel opens with the two sorts; a table offers them only where it can sort by the column.
    public bool Sortable { get; set; }

    // When false a search box compares by contains alone, for a table whose search runs where the other comparisons are not written.
    public bool OffersOperators { get; set; } = true;

    // A sort pressed, true for largest to smallest.
    public event EventHandler<bool>? SortRequested;

    // Apply or Clear pressed, or a search sent from its box; TextFilter then holds what the search box narrows to.
    public event EventHandler? Applied;

    // For a filter that is neither a list nor a search box, such as check boxes for choosing several values: what it is set to, for the heading,
    // and Clear's undoing of it, both the caller's, since the caller owns what is chosen.
    public Func<string>? Chosen { get; set; }
    public event EventHandler? Cleared;

    // The heading said again after the caller's choice changed.
    public void ShowChosen() => ShowState();

    // What a search box narrows to as last applied: how it compares and the words.
    public TextFilter TextFilter { get; private set; } = TextFilter.None;

    private readonly TextBlock _words = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly FontIcon _funnel = new() { Glyph = "\uE71C", VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _operator = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private Flyout? _flyout;

    public HeaderFilter()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        BorderThickness = new Thickness(0);
        Padding = new Thickness(0);
        // The heading fills its column so its words trim at the column's edge rather than running under the next heading.
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Left;
        _words.FontSize = StyleSizes.Body;
        _funnel.FontSize = StyleSizes.Hint;
        _words.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black);
        _funnel.Foreground = StyleBrushes.Named("HintBrush");
        Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { _words, _funnel } };
        SizeChanged += (_, _) => _words.MaxWidth = Math.Max(0, ActualWidth - 24);
    }

    private void Attach()
    {
        if (Filter is not { } filter)
            return;
        filter.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (filter is FrameworkElement { Width: > 0 })
            filter.Width = double.NaN;

        var panel = new StackPanel { Spacing = 8, MinWidth = 280 };
        if (Sortable)
        {
            panel.Children.Add(SortButton("\uE74A", "Sort smallest to largest", descending: false));
            panel.Children.Add(SortButton("\uE74B", "Sort largest to smallest", descending: true));
            panel.Children.Add(new Border { Height = 1, Background = StyleBrushes.Named("RuleBrush") });
        }
        panel.Children.Add(new TextBlock { Text = Title, FontWeight = FontWeights.SemiBold, FontSize = StyleSizes.Body });

        bool compares = filter is AutoSuggestBox && OffersOperators;
        _operator.ItemsSource = compares ? TextFilter.Labels : new[] { filter is AutoSuggestBox ? TextFilter.Label(TextOperator.Contains) : TextFilter.Label(TextOperator.IsEqualTo) };
        _operator.SelectedIndex = 0;
        _operator.IsEnabled = compares;
        // Check boxes say how they compare by being several: any one checked admits a row.
        if (!ShowsValueAlways && filter is ComboBox or AutoSuggestBox)
            panel.Children.Add(_operator);
        panel.Children.Add(filter);

        var apply = StandardButtons.Create("\uE73E", "Apply", $"Apply the {Title} filter", accent: true);
        apply.Click += (_, _) => Apply();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { apply } };
        if (!ShowsValueAlways)
        {
            var clear = StandardButtons.Create("\uE894", "Clear", $"Clear the {Title} filter");
            clear.Click += (_, _) => Clear();
            actions.Children.Add(clear);
        }
        panel.Children.Add(actions);

        _flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        Flyout = _flyout;
        switch (filter)
        {
            case ComboBox list:
                // A list applies as it is chosen, as it always has; the panel stays open for Apply or Clear.
                list.SelectionChanged += (_, _) => ShowState();
                break;
            case AutoSuggestBox search:
                search.TextChanged += (_, _) => ShowState();
                search.QuerySubmitted += (_, _) => Apply();
                break;
        }
        ShowState();
    }

    private Button SortButton(string glyph, string word, bool descending)
    {
        var button = StandardButtons.Create(glyph, word, $"{word} by {Title}");
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Click += (_, _) => { SortRequested?.Invoke(this, descending); _flyout?.Hide(); };
        return button;
    }

    private void Apply()
    {
        if (Filter is AutoSuggestBox search)
            TextFilter = new TextFilter(TextFilter.FromIndex(_operator.IsEnabled ? _operator.SelectedIndex : 0), (search.Text ?? string.Empty).Trim());
        ShowState();
        _flyout?.Hide();
        Applied?.Invoke(this, EventArgs.Empty);
    }

    private void Clear()
    {
        switch (Filter)
        {
            case ComboBox list:
                list.SelectedIndex = 0;
                break;
            case AutoSuggestBox search:
                search.Text = string.Empty;
                _operator.SelectedIndex = 0;
                break;
            default:
                Cleared?.Invoke(this, EventArgs.Empty);
                break;
        }
        Apply();
    }

    // "Type", or "Type: update" once it narrows the rows, "Message: does not contain timeout" when it compares by more than contains; the funnel darkens while a filter holds.
    private void ShowState()
    {
        string value = Filter switch
        {
            ComboBox { SelectedItem: ComboBoxItem { Content: { } content } } list when ShowsValueAlways || list.SelectedIndex > 0 => content.ToString() ?? string.Empty,
            ComboBox { SelectedItem: { } item } list when ShowsValueAlways || list.SelectedIndex > 0 => item.ToString() ?? string.Empty,
            AutoSuggestBox when !TextFilter.IsEmpty => TextFilter.Operator == TextOperator.Contains ? TextFilter.Value : $"{TextFilter.Label(TextFilter.Operator)} {TextFilter.Value}",
            ComboBox or AutoSuggestBox => string.Empty,
            _ => Chosen?.Invoke() ?? string.Empty,
        };
        // A heading says what it filters and what it is set to, "Time: Last Hour" as "Type: update", so no heading is only its value.
        _words.Text = value.Length == 0 ? Title : $"{Title}: {value}";
        _funnel.Foreground = value.Length > 0 && !ShowsValueAlways ? new SolidColorBrush(Microsoft.UI.Colors.Black) : StyleBrushes.Named("HintBrush");
        ToolTipService.SetToolTip(this, value.Length == 0 ? $"Filter {Title}" : $"{Title}: {value}");
    }
}
