using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace maas.Controls;

// The one box for a running list of steps: a fixed height with its own scroll, the newest step on top so the latest is always in view,
// one selectable text so any run of lines can be selected, and a Copy button that hands the whole list to whoever copies it.
public sealed class StepsBox : UserControl
{
    public static readonly DependencyProperty LinesProperty = DependencyProperty.Register(
        nameof(Lines), typeof(IReadOnlyList<string>), typeof(StepsBox), new PropertyMetadata(null, (box, change) => ((StepsBox)box).Watch(change.NewValue)));

    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(string), typeof(StepsBox), new PropertyMetadata("Steps", (box, change) => ((StepsBox)box)._header.Text = change.NewValue as string ?? string.Empty));

    public static readonly DependencyProperty BoxHeightProperty = DependencyProperty.Register(
        nameof(BoxHeight), typeof(double), typeof(StepsBox), new PropertyMetadata(240.0, (box, change) => ((StepsBox)box)._scroll.Height = (double)change.NewValue));

    private readonly TextBlock _header = new() { Text = "Steps", FontSize = StyleSizes.Body, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _text = new() { FontSize = StyleSizes.Body, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly ScrollViewer _scroll = new() { Height = 240, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Button _copy;

    // Raised with the whole list, newest first as shown; the sender is the Copy button, so the caller's copy can confirm on it.
    public event EventHandler<string>? CopyClick;

    public StepsBox()
    {
        _copy = new Button
        {
            Style = (Style)Application.Current.Resources["StandardButtonStyle"],
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children = { new FontIcon { Glyph = "", FontSize = StyleSizes.Body }, new TextBlock { Text = "Copy", VerticalAlignment = VerticalAlignment.Center } }
            }
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_copy, "Copy the steps");
        _copy.Click += (button, _) => CopyClick?.Invoke(button, Text);

        _text.Foreground = (Brush)Application.Current.Resources["SecondaryTextBrush"];
        _header.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black);
        _scroll.Content = _text;

        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(_header);
        Grid.SetColumn(_copy, 1);
        top.Children.Add(_copy);

        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(top);
        panel.Children.Add(new Border
        {
            BorderBrush = (Brush)Application.Current.Resources["BarBorderBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 6, 10, 6),
            Child = _scroll
        });
        Content = panel;

        // The list it watches outlives the page, so the box lets go of it when it leaves the screen and takes it up again when it returns.
        Unloaded += (_, _) => Watch(null);
        Loaded += (_, _) => Watch(Lines);
    }

    public IReadOnlyList<string>? Lines { get => (IReadOnlyList<string>?)GetValue(LinesProperty); set => SetValue(LinesProperty, value); }

    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }

    public double BoxHeight { get => (double)GetValue(BoxHeightProperty); set => SetValue(BoxHeightProperty, value); }

    // The lines as shown and as copied: newest first.
    public string Text => StepLines.NewestFirst(Lines);

    private INotifyCollectionChanged? _watched;

    // Exactly one list watched at a time, however often Loaded and the binding call this.
    private void Watch(object? next)
    {
        if (_watched is not null)
            _watched.CollectionChanged -= LinesChanged;
        _watched = next as INotifyCollectionChanged;
        if (_watched is not null)
            _watched.CollectionChanged += LinesChanged;
        Show();
    }

    private void LinesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Show();

    // Back to the top on every change, since the top is where the newest step is.
    private void Show()
    {
        _text.Text = Text;
        _copy.IsEnabled = _text.Text.Length > 0;
        _scroll.ChangeView(null, 0, null, true);
    }
}
