using System;
using System.Threading.Tasks;
using maas.Data;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas.Controls;

// The one place a question is contested or its contest withdrawn, on Questions: where it stands, the reason, two presses.
// The page that holds it writes the row through Write and then calls Show again, so the box never decides what stands.
public sealed class ContestBox : UserControl
{
    private readonly TextBlock _standing = new() { FontSize = StyleSizes.Body, Foreground = new SolidColorBrush(Colors.Black), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly TextBox _reason = new() { FontSize = StyleSizes.Body, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 48, PlaceholderText = "Why the expected answer is wrong, in plain words" };
    // The standard icon-and-word buttons.
    private readonly Button _contest = StandardButtons.Create("\uE7BA", "Contest", "Contest: set this question aside from every draw");
    private readonly Button _withdraw = StandardButtons.Create("\uE7A7", "Withdraw", "Withdraw the contest: bring this question back into every draw");

    // Writes one row, contested or withdrawn, with the reason given; the holder reads the table again and calls Show.
    public Func<bool, string, Task>? Write { get; set; }

    public ContestBox()
    {
        _contest.Click += async (_, _) => await PressAsync(contested: true).ConfigureAwait(true);
        _withdraw.Click += async (_, _) => await PressAsync(contested: false).ConfigureAwait(true);
        var presses = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        presses.Children.Add(_contest);
        presses.Children.Add(_withdraw);
        var inside = new StackPanel { Spacing = 6 };
        // No heading: the Contest button names the box.
        inside.Children.Add(_standing);
        inside.Children.Add(_reason);
        inside.Children.Add(presses);
        Content = new Border
        {
            Background = StyleBrushes.Named("CalloutBrush"),
            BorderBrush = StyleBrushes.Named("CalloutBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 7, 10, 7),
            Child = inside
        };
    }

    // Where the question stands, and only the press that changes it enabled.
    public void Show(string standingLine, bool contested)
    {
        _standing.Text = standingLine;
        _contest.IsEnabled = !contested;
        _withdraw.IsEnabled = contested;
    }

    // A line in place of the standing, such as why a write failed; the presses stay as they were.
    public void Say(string line) => _standing.Text = line;

    public void ClearReason() => _reason.Text = string.Empty;

    private async Task PressAsync(bool contested)
    {
        if (ContestedQuestionsTable.MissingReason(contested, _reason.Text) is { } missing)
        {
            _standing.Text = missing;
            return;
        }
        if (Write is null)
            return;
        _contest.IsEnabled = false;
        _withdraw.IsEnabled = false;
        await Write(contested, _reason.Text.Trim()).ConfigureAwait(true);
    }
}
