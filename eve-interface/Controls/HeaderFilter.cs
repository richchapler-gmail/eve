using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace eve.Controls;

// A table's column heading that is also its filter: the heading, a funnel, and what it is filtered to; pressed, it opens the filter it holds, a
// list or a search box, so a table needs no separate bar of filters.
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

    // When true the heading is what it is set to, as a time range always has one; otherwise it adds that only once it narrows the rows.
    public bool ShowsValueAlways { get; set; }

    private readonly TextBlock _words = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly FontIcon _funnel = new() { Glyph = "", VerticalAlignment = VerticalAlignment.Center };

    public HeaderFilter()
    {
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        BorderThickness = new Thickness(0);
        Padding = new Thickness(0);
        HorizontalAlignment = HorizontalAlignment.Left;
        _words.FontSize = StyleSizes.Body;
        _funnel.FontSize = StyleSizes.Hint;
        _words.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black);
        _funnel.Foreground = StyleBrushes.Named("HintBrush");
        Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { _words, _funnel } };
    }

    private void Attach()
    {
        if (Filter is not { } filter)
            return;
        var flyout = new Flyout { Content = filter, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        Flyout = flyout;
        switch (filter)
        {
            case ComboBox list:
                // A choice made closes the filter, as a list's own dropdown would.
                list.SelectionChanged += (_, _) => { ShowState(); flyout.Hide(); };
                break;
            case AutoSuggestBox search:
                search.TextChanged += (_, _) => ShowState();
                search.QuerySubmitted += (_, _) => flyout.Hide();
                break;
        }
        ShowState();
    }

    // "Type", or "Type: update" once it narrows the rows; the funnel darkens while a filter holds.
    private void ShowState()
    {
        string value = Filter switch
        {
            ComboBox { SelectedItem: ComboBoxItem { Content: { } content } } list when ShowsValueAlways || list.SelectedIndex > 0 => content.ToString() ?? string.Empty,
            ComboBox { SelectedItem: { } item } list when ShowsValueAlways || list.SelectedIndex > 0 => item.ToString() ?? string.Empty,
            AutoSuggestBox { Text: { Length: > 0 } text } => text,
            _ => string.Empty,
        };
        // A heading says what it filters and what it is set to, "Time: Last Hour" as "Type: update", so no heading is only its value.
        _words.Text = value.Length == 0 ? Title : $"{Title}: {value}";
        _funnel.Foreground = value.Length > 0 && !ShowsValueAlways ? new SolidColorBrush(Microsoft.UI.Colors.Black) : StyleBrushes.Named("HintBrush");
        ToolTipService.SetToolTip(this, $"Filter {Title}");
    }
}
