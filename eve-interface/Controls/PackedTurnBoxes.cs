using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas.Controls;

// A packed turn drawn as a dark box around white, with the turn before it in a grey box inside, so every page draws packing alike.
internal static class PackedTurnBoxes
{
    public static readonly Color FrameColor = Color.FromArgb(0xFF, 0x1F, 0x44, 0x66);
    public static readonly Color TurnBeforeColor = Color.FromArgb(0xFF, 0xE4, 0xEA, 0xF1);

    // How far each box's content sits in from its edge, left and right, so a page that lines columns up can allow for it.
    public const double FrameInset = 8;
    public const double BodyInset = 10;
    public const double TurnBeforeInset = 10;

    public static Border Packed(FrameworkElement? heading, FrameworkElement body)
    {
        var white = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
            CornerRadius = new CornerRadius(5),
            BorderBrush = RoundedOutline.Brush,
            BorderThickness = RoundedOutline.Thickness,
            Padding = new Thickness(BodyInset, 6, BodyInset, 6),
            Child = body,
        };
        var content = new StackPanel { Spacing = 5 };
        if (heading is not null)
            content.Children.Add(heading);
        content.Children.Add(white);
        return new Border
        {
            Background = new SolidColorBrush(FrameColor),
            CornerRadius = new CornerRadius(6),
            BorderBrush = RoundedOutline.Brush,
            BorderThickness = RoundedOutline.Thickness,
            Padding = new Thickness(FrameInset, heading is null ? FrameInset : 5, FrameInset, FrameInset),
            Child = content,
        };
    }

    // A turn before shown on one line that, pressed, gives way to the whole turn, and pressed again goes back to one line, wherever a turn before is shown.
    public static FrameworkElement OneLineUntilPressed(FrameworkElement oneLine, FrameworkElement whole)
    {
        var chevron = new FontIcon { Glyph = "\uE70D", FontSize = StyleSizes.Hint, Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x6B, 0x72, 0x80)), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) };
        whole.Visibility = Visibility.Collapsed;
        var shown = new Grid();
        shown.Children.Add(oneLine);
        shown.Children.Add(whole);
        var grid = new Grid { ColumnSpacing = 6, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(shown);
        Grid.SetColumn(chevron, 1);
        grid.Children.Add(chevron);
        // Handled here, so a Said expanded inside an expanded Turn Before leaves that Turn Before open.
        grid.Tapped += (_, tapped) =>
        {
            tapped.Handled = true;
            bool expand = whole.Visibility == Visibility.Collapsed;
            whole.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            oneLine.Visibility = expand ? Visibility.Collapsed : Visibility.Visible;
            chevron.Glyph = expand ? "\uE70E" : "\uE70D";
        };
        return grid;
    }

    // How RankTurns ranked a turn, on one line beside its heading: Score By Word, each word's score times its weight, the word that adds most first, then the
    // Word Sum it ranked by; Run draws it. An older record, ranked by Coverage, draws Coverage and Score By Sentence. Each prompt word's match as one pill,
    // its sum worked inside it, "Prompt: 'model' >> Prompt: 'model' · 1.000 × 0.0100 = 0.0100" with what it adds bold, a plus between pills and the turn's
    // score after the last; each pill pressed is picked on its own, and picked tells the page which words to highlight.
    public static WrapPanel MatchTable(maas.Data.PackRanking ranking, Color text, System.Action<System.Collections.Generic.IReadOnlyCollection<string>> picked)
    {
        var flow = new WrapPanel { ColumnGap = 4, RowGap = 3, Margin = new Thickness(0, 2, 0, 2) };
        var chosen = new System.Collections.Generic.HashSet<Border>();
        var pills = new System.Collections.Generic.List<(string Word, Border Pill)>();
        var plain = new SolidColorBrush(Color.FromArgb(0xFF, 0xEE, 0xF2, 0xF6));
        var lit = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xE0, 0x82));
        TextBlock Word(string words, bool strong = false) => new()
        {
            Text = words,
            FontSize = StyleSizes.Hint,
            FontWeight = strong ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = new SolidColorBrush(text),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var terms = ranking.Ordered;
        for (int index = 0; index < terms.Count; index++)
        {
            var term = terms[index];
            if (index > 0)
                flow.Children.Add(Word("+"));
            string found = term.Matched.Trim();
            // Icons for the prompt and the lane, so a pill takes less of the line; its hover says them in words.
            var label = Word(string.Empty);
            label.Inlines.Add(Icon(PromptGlyph));
            label.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $" '{term.Word}' → " });
            label.Inlines.Add(Icon(LaneGlyph(term.Lane)));
            label.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $" '{maas.Data.PackRanking.MatchedOf(term)}' · {maas.Data.PackRanking.PillMath(term)}" });
            if (maas.Data.PackRanking.Weighted(term) is { Length: > 0 } weighted)
            {
                label.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = " = " });
                label.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = weighted, FontWeight = Microsoft.UI.Text.FontWeights.Bold });
            }
            var pill = new Border
            {
                Background = plain,
                BorderBrush = RoundedOutline.Brush,
                BorderThickness = RoundedOutline.Thickness,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 1, 9, 1),
                Opacity = ranking.IsHit(term) ? 1 : 0.6,
                Child = label,
            };
            ToolTipService.SetToolTip(pill, maas.Data.PackRanking.PillExplanation(term));
            if (found.Length > 0)
            {
                pills.Add((found, pill));
                pill.Tapped += (_, _) =>
                {
                    if (!chosen.Remove(pill))
                        chosen.Add(pill);
                    pill.Background = chosen.Contains(pill) ? lit : plain;
                    picked(pills.Where(each => chosen.Contains(each.Pill)).Select(each => each.Word).Distinct(System.StringComparer.OrdinalIgnoreCase).ToArray());
                };
            }
            flow.Children.Add(pill);
        }
        if (ranking.WordSum is double sum && terms.Count > 0)
            flow.Children.Add(Word("= " + sum.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture), strong: true));
        return flow;
    }

    // The prompt's icon, a magnifier for what was looked for, and each lane's: a person for the Prompt, a reply for the Response, a page for a summary.
    private const string PromptGlyph = "\uE721";

    private static string LaneGlyph(string lane) => lane switch
    {
        maas.Data.TranscriptLanes.Prompt => "\uE77B",
        maas.Data.TranscriptLanes.Response => "\uE8BD",
        maas.Data.TranscriptLanes.PromptSummary or maas.Data.TranscriptLanes.ResponseSummary => "\uE8A5",
        _ => "\uE7C3",
    };

    private static Microsoft.UI.Xaml.Documents.Run Icon(string glyph)
        => new() { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets") };

    public static TextBlock RankingLine(maas.Data.PackRanking ranking, Color text, Color dim)
    {
        var line = new TextBlock { FontSize = StyleSizes.Hint, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(text) };
        void Add(string words, bool strong = false, bool faint = false) => line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
        {
            Text = words,
            FontWeight = strong ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = new SolidColorBrush(faint ? dim : text),
        });
        Add(maas.Data.PackRanking.ScoreByWord + " ", strong: true);
        var terms = ranking.Ordered;
        for (int index = 0; index < terms.Count; index++)
        {
            bool hit = ranking.IsHit(terms[index]);
            Add((index > 0 ? ", " : string.Empty) + maas.Data.PackRanking.TermText(terms[index]), strong: hit, faint: !hit);
        }
        if (ranking.WordSum is double sum)
        {
            Add("   " + maas.Data.PackRanking.WordSumName + " ", strong: true);
            Add(maas.Data.PackRanking.Score(sum));
        }
        else
        {
            Add("   " + maas.Data.PackRanking.Coverage + " ", strong: true);
            Add(ranking.CoverageText);
            Add("   " + maas.Data.PackRanking.ScoreBySentence + " ", strong: true);
            Add(ranking.SentenceText);
        }
        ToolTipService.SetToolTip(line, ranking.Text + " · bar " + maas.Data.PackRanking.Score(ranking.Bar) + "\n" + string.Join("\n", ranking.Ordered.Select(term => maas.Data.PackRanking.ShareText(term) + ", found by " + term.Match)));
        return line;
    }

    public static Border TurnBefore(FrameworkElement content) => new()
    {
        Background = new SolidColorBrush(TurnBeforeColor),
        CornerRadius = new CornerRadius(5),
        BorderBrush = RoundedOutline.Brush,
        BorderThickness = RoundedOutline.Thickness,
        Padding = new Thickness(TurnBeforeInset, 4, TurnBeforeInset, 4),
        Margin = new Thickness(0, 4, 0, 0),
        Child = content,
    };
}
