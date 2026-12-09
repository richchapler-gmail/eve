using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas.Controls;

// Check boxes over a set of values: in a drop-down with All, None and a search once the list is long, as Graph's node and edge types are, or laid
// open in a pane under a heading that checks them all, as Words' filters are. The caller owns the set; the boxes start as the set holds them.
public static class CheckList
{
    // Above this many values the list grows a search box; below it a search is one more control to read past.
    private const int SearchableCount = 9;

    public static void Fill(DropDownButton button, string label, IReadOnlyList<(string Value, string Label)> items, HashSet<string> selection, Action changed)
    {
        if (items.Count == 0)
        {
            button.Content = $"{label} - none here";
            button.IsEnabled = false;
            button.Flyout = null;
            return;
        }

        button.IsEnabled = true;
        var body = Body(items, selection, changed, chosen => button.Content = $"{label}: " + Face(chosen, items.Count));
        body.MinWidth = 220;
        button.Flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom, Content = body };
    }

    // The same list laid open under its heading, so what is chosen is seen without opening anything. Its heading is itself a check box
    // standing for every box under it, so no All or None is needed.
    public static void FillPane(Panel host, string label, IReadOnlyList<(string Value, string Label)> items, HashSet<string> selection, Action changed)
    {
        host.Children.Clear();
        var heading = new CheckBox { Content = label, IsThreeState = false, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, MinHeight = 0, Padding = new Thickness(8, 0, 0, 0) };
        var boxes = new List<CheckBox>(items.Count);
        var list = new StackPanel { Spacing = 2, Margin = new Thickness(14, 0, 0, 0) };
        bool settingAll = false;
        foreach (var (value, text) in items)
        {
            var box = new CheckBox { Content = text, IsChecked = selection.Contains(value), MinHeight = 0, Padding = new Thickness(8, 0, 0, 0), Tag = value };
            box.Checked += OnChanged;
            box.Unchecked += OnChanged;
            boxes.Add(box);
            list.Children.Add(box);
        }
        heading.Click += (_, _) =>
        {
            bool check = boxes.Any(box => box.IsChecked != true);
            settingAll = true;
            foreach (var box in boxes)
                box.IsChecked = check;
            settingAll = false;
            UpdateHeading();
            changed();
        };
        UpdateHeading();
        host.Children.Add(heading);
        host.Children.Add(list);

        void OnChanged(object sender, RoutedEventArgs e)
        {
            if (sender is not CheckBox { Tag: string value } box)
                return;
            if (box.IsChecked == true)
                selection.Add(value);
            else
                selection.Remove(value);
            if (settingAll)
                return;
            UpdateHeading();
            changed();
        }

        void UpdateHeading() => heading.IsChecked = CheckedRows.AllState(boxes.Select(box => box.IsChecked == true).ToArray());
    }

    // What is chosen, by name, so "Lexicon: Brown" says what the page shows.
    private static string Face(IReadOnlyList<string> chosen, int total)
        => chosen.Count == total ? "all" : chosen.Count == 0 ? "none" : chosen.Count <= 2 ? string.Join(", ", chosen) : $"{chosen.Count} of {total}";

    private static StackPanel Body(IReadOnlyList<(string Value, string Label)> items, HashSet<string> selection, Action changed, Action<IReadOnlyList<string>> face)
    {
        var list = new StackPanel { Spacing = 2 };
        var boxes = new List<CheckBox>(items.Count);
        foreach (var (value, text) in items)
        {
            var box = new CheckBox { Content = text, IsChecked = selection.Contains(value), MinHeight = 0, Padding = new Thickness(8, 0, 0, 0), Tag = value };
            box.Checked += OnChanged;
            box.Unchecked += OnChanged;
            boxes.Add(box);
            list.Children.Add(box);
        }

        var all = StandardButtons.Create("", "All", "Choose every one");
        var none = StandardButtons.Create("", "None", "Choose none");
        all.Click += (_, _) => SetAll(true);
        none.Click += (_, _) => SetAll(false);

        // Typing hides rows and never touches the selection, so clearing a search leaves the choice as it found it.
        var empty = new TextBlock { Text = "Nothing matches that.", FontSize = StyleSizes.Body, Visibility = Visibility.Collapsed };
        var search = new TextBox { PlaceholderText = "Search", FontSize = StyleSizes.Body, MinHeight = 0, Visibility = items.Count >= SearchableCount ? Visibility.Visible : Visibility.Collapsed };
        search.TextChanged += (_, _) => ApplySearch();

        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(search);
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { all, none } });
        body.Children.Add(empty);
        // The cap keeps the open flyout bounded; past it the list scrolls rather than grows.
        body.Children.Add(new ScrollViewer { MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });
        UpdateFace();
        return body;

        void ApplySearch()
        {
            string term = search.Text.Trim();
            int matched = 0;
            foreach (var box in boxes)
            {
                bool match = term.Length == 0 || (box.Content as string ?? string.Empty).Contains(term, StringComparison.OrdinalIgnoreCase);
                box.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                if (match)
                    matched++;
            }
            // A list that goes blank looks broken; saying so is one line.
            empty.Visibility = matched == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // All and None act on the rows shown, and set IsChecked so the handler stays the one path that changes the selection.
        void SetAll(bool chosen)
        {
            foreach (var box in boxes.Where(box => box.Visibility == Visibility.Visible))
                box.IsChecked = chosen;
        }

        void OnChanged(object sender, RoutedEventArgs e)
        {
            if (sender is not CheckBox { Tag: string value } box)
                return;
            if (box.IsChecked == true)
                selection.Add(value);
            else
                selection.Remove(value);
            UpdateFace();
            changed();
        }

        void UpdateFace() => face(boxes.Where(box => box.IsChecked == true).Select(box => box.Content as string ?? string.Empty).ToArray());
    }
}
