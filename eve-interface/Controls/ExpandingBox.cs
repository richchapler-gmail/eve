using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas.Controls;

// The dark box that expands when its title is pressed and collapses when pressed again, as Benchmarks and Lexicons draw a source.
// Actions sit at the right of the title line and never expand or collapse the box, so a button inside it only does its own work.
[ContentProperty(Name = nameof(Body))]
public sealed class ExpandingBox : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(ExpandingBox),
        new PropertyMetadata(string.Empty, (box, e) => ((ExpandingBox)box)._title.Text = e.NewValue as string ?? string.Empty));

    public static readonly DependencyProperty ReferenceProperty = DependencyProperty.Register(nameof(Reference), typeof(string), typeof(ExpandingBox),
        new PropertyMetadata(string.Empty, (box, e) => ((ExpandingBox)box)._reference.Text = e.NewValue as string ?? string.Empty));

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(nameof(IsExpanded), typeof(bool), typeof(ExpandingBox),
        new PropertyMetadata(false, (box, _) => ((ExpandingBox)box).ShowExpanded()));

    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(nameof(Body), typeof(object), typeof(ExpandingBox),
        new PropertyMetadata(null, (box, e) => ((ExpandingBox)box)._body.Content = e.NewValue));

    public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(nameof(Actions), typeof(object), typeof(ExpandingBox),
        new PropertyMetadata(null, (box, e) => ((ExpandingBox)box)._actions.Content = e.NewValue));

    // Trimmed to the cap height and the baseline, so a name and the words beside it share one line whatever their sizes, and the box is as tall
    // as its letters and its padding with no line spacing above them.
    private readonly TextBlock _title = new() { FontSize = StyleSizes.SectionHeading, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Bottom, TextLineBounds = TextLineBounds.Tight };
    private readonly TextBlock _reference = new() { FontSize = StyleSizes.Hint, Foreground = StyleBrushes.Named("BoxHintBrush"), VerticalAlignment = VerticalAlignment.Bottom, TextLineBounds = TextLineBounds.Tight, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly FontIcon _chevron = new() { FontSize = StyleSizes.Body, Foreground = new SolidColorBrush(Colors.White), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
    private readonly ContentPresenter _actions = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentPresenter _body = new() { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    // A box inside another box reads a point under its parent's heading.
    public double TitleSize { get => _title.FontSize; set => _title.FontSize = value; }

    public string Reference { get => (string)GetValue(ReferenceProperty); set => SetValue(ReferenceProperty, value); }

    public bool IsExpanded { get => (bool)GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }

    public object? Body { get => GetValue(BodyProperty); set => SetValue(BodyProperty, value); }

    public object? Actions { get => GetValue(ActionsProperty); set => SetValue(ActionsProperty, value); }

    public ExpandingBox()
    {
        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { _title, _reference } };
        // The title and the chevron take the press; the actions between them do not.
        var pressable = new Grid { Background = new SolidColorBrush(Colors.Transparent), Children = { name } };
        var chevron = new Grid { Background = new SolidColorBrush(Colors.Transparent), Children = { _chevron } };
        pressable.Tapped += (_, _) => IsExpanded = !IsExpanded;
        chevron.Tapped += (_, _) => IsExpanded = !IsExpanded;
        ToolTipService.SetToolTip(pressable, "Press to expand; press again to collapse");

        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_actions, 1);
        Grid.SetColumn(chevron, 2);
        header.Children.Add(pressable);
        header.Children.Add(_actions);
        header.Children.Add(chevron);

        Content = new Border
        {
            Background = StyleBrushes.Named("RowBoxBrush"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 6, 8, 6),
            Child = new StackPanel { Children = { header, _body } }
        };
        ShowExpanded();
    }

    // Down while collapsed, up while expanded, as every box that expands draws it.
    public static string Chevron(bool expanded) => expanded ? "" : "";

    private void ShowExpanded()
    {
        _chevron.Glyph = Chevron(IsExpanded);
        _body.Visibility = IsExpanded ? Visibility.Visible : Visibility.Collapsed;
    }
}
