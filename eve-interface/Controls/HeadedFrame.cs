using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas.Controls;

// Light is white on the page; Dark is the run box's blue, with its words in white.
public enum FrameTone
{
    Light,
    Dark
}

// The one rounded rectangle a page draws a piece in, its name as a header over its content, light or dark. Named HeadedFrame because
// WinUI's Frame is its page navigator.
public static class HeadedFrame
{
    private static readonly Color DarkFill = Color.FromArgb(0xFF, 0x1F, 0x44, 0x66);
    private static readonly Color LightEdge = Color.FromArgb(0xFF, 0xDD, 0xE4, 0xEE);
    private static readonly Color LightInk = Color.FromArgb(0xFF, 0x11, 0x18, 0x27);

    public static Border Create(string? header, FrameworkElement content, FrameTone tone)
    {
        // A grid rather than a stack, so content that stretches, as the cost chart does, takes the frame's height below its header.
        // No header, no gap: an empty first row with spacing set the content 6 pixels lower than the frame's bottom edge sits below it.
        var panel = new Grid { RowSpacing = header is { Length: > 0 } ? 6 : 0 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        if (header is { Length: > 0 })
            panel.Children.Add(new TextBlock
            {
                Text = header,
                FontSize = StyleSizes.Body,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(tone == FrameTone.Dark ? Colors.White : LightInk)
            });
        Grid.SetRow(content, 1);
        panel.Children.Add(content);
        return new Border
        {
            Background = new SolidColorBrush(tone == FrameTone.Dark ? DarkFill : Colors.White),
            BorderBrush = new SolidColorBrush(tone == FrameTone.Dark ? DarkFill : LightEdge),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Child = panel
        };
    }
}
