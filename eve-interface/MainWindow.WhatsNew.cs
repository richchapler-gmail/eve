using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace maas;

// What's new: the build's newest changes, opened from the build number into a window of their own that stays open beside eve, so the owner
// can work down the list while he tries each one.
public sealed partial class MainWindow
{
    private IReadOnlyList<string> _whatsNew = [];
    private Window? _whatsNewWindow;

    // Read once from the build, where git wrote it; the build number says it can be pressed only when there is something to show.
    private void ReadWhatsNew()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream(BuildNumber.WhatsNewResource);
        using var reader = stream is null ? null : new StreamReader(stream);
        _whatsNew = BuildNumber.WhatsNew(reader?.ReadToEnd());
        if (_whatsNew.Count > 0)
            ToolTipService.SetToolTip(BuildTextBlock, "What's new: press to read");
    }

    private void BuildTextBlock_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (_whatsNew.Count == 0)
            return;
        if (_whatsNewWindow is not null)
        {
            _whatsNewWindow.Activate();
            return;
        }

        var black = new SolidColorBrush(Colors.Black);
        var list = new StackPanel { Spacing = 10 };
        list.Children.Add(new TextBlock
        {
            Text = $"What's new in {BuildTextBlock.Text.Replace("Build: ", "build ", StringComparison.Ordinal)}",
            FontSize = 22,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = black,
            Margin = new Thickness(0, 0, 0, 6)
        });
        foreach (string line in _whatsNew)
            list.Children.Add(new TextBlock { Text = line, FontSize = 16, Foreground = black, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });

        var window = new Window
        {
            Title = "What's new",
            Content = new ScrollViewer
            {
                Background = new SolidColorBrush(Colors.White),
                RequestedTheme = ElementTheme.Light,
                Padding = new Thickness(28, 24, 28, 24),
                Content = list
            }
        };
        window.AppWindow.Resize(new SizeInt32(560, 680));
        window.Closed += (_, _) => _whatsNewWindow = null;
        _whatsNewWindow = window;
        window.Activate();
    }
}
