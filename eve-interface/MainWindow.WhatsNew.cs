using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace maas;

// What's New in the Version section, each release a rounded card under its build and when, as the web's What's New panel draws them.
public sealed partial class MainWindow
{
    private IReadOnlyList<WhatsNewRelease> _whatsNew = [];

    // Read once from the build, where git wrote it.
    private void ReadWhatsNew()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream(BuildNumber.WhatsNewResource);
        using var reader = stream is null ? null : new StreamReader(stream);
        _whatsNew = BuildNumber.WhatsNew(reader?.ReadToEnd());
        WhatsNewPanel.Children.Clear();
        if (_whatsNew.Count == 0)
            WhatsNewPanel.Children.Add(new TextBlock { Text = "Nothing listed for this build.", Foreground = new SolidColorBrush(Colors.Black) });
        foreach (var release in _whatsNew)
        {
            var card = new StackPanel { Spacing = 2 };
            card.Children.Add(new TextBlock { Text = $"Build {release.Build}", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Colors.Black) });
            card.Children.Add(new TextBlock { Text = release.When, FontSize = 11, Foreground = new SolidColorBrush(Colors.DimGray) });
            foreach (string line in release.Changes.Count > 0 ? release.Changes : new[] { "• Notes only, nothing to try" })
                card.Children.Add(new TextBlock { Text = line.TrimStart('•', ' '), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = new SolidColorBrush(Colors.Black) });
            WhatsNewPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xE8, 0xEC, 0xF1)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Child = card
            });
        }
    }
}
