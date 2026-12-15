using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace maas;

// What's New in its own scrolling frame, each release a card drawn as the web's What's New draws it.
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
        // The web's .release card, measure for measure: #e7ecf3 on a #e3e8ef line, radius 10, the build at 13 bold with when at 8 in #5b6b80 at its right, each change
        // at 11, set off by "- " only when there is more than one; pressed, the release is copied whole, as the web copies it.
        var quiet = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x5B, 0x6B, 0x80));
        var ink = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x1B, 0x27, 0x38));
        foreach (var release in _whatsNew)
        {
            var changes = release.Changes.Count > 0 ? release.Changes.Select(line => line.TrimStart('•', ' ')).ToList() : ["Notes only, nothing to try"];
            var card = new StackPanel { Spacing = 1 };
            // The build at the left and when at the right of one row, both on its bottom.
            var heading = new Grid();
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            heading.Children.Add(new TextBlock { Text = $"Build {release.Build}", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = ink, VerticalAlignment = VerticalAlignment.Bottom });
            var when = new TextBlock { Text = release.When, FontSize = 8, Foreground = quiet, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 2) };
            Grid.SetColumn(when, 1);
            heading.Children.Add(when);
            card.Children.Add(heading);
            foreach (string line in changes)
                card.Children.Add(new TextBlock { Text = changes.Count > 1 ? "- " + line : line, FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = ink });
            var frame = new Border
            {
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xE7, 0xEC, 0xF3)),
                BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xE3, 0xE8, 0xEF)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 5, 10, 5),
                Child = card
            };
            string copy = string.Join("\n", new[] { $"Build {release.Build}", release.When }.Concat(changes.Select(line => "- " + line)));
            frame.Tapped += (_, _) =>
            {
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(copy);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                ReportFooterResult($"Copied Build {release.Build}");
            };
            ToolTipService.SetToolTip(frame, "Press to copy");
            WhatsNewPanel.Children.Add(frame);
        }
    }
}
