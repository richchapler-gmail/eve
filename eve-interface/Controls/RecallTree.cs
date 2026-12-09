using System.Collections.Generic;
using System.Linq;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace maas.Controls;

// Why one turn surfaced, drawn as a tree: the prompt, each of its words with its share of turns and weight, what the word met in the turn, then
// the turn with its Word Sum, each line as thick as what that word added. Drawn from what RankTurns returned, so it shows what ran.
public sealed class RecallTree : Canvas
{
    private const double NodeWidth = 150, NodeHeight = 44, RowHeight = 56, Gap = 36;
    private static readonly Color Leading = Color.FromArgb(0xFF, 0xD8, 0x5A, 0x30);
    private static readonly Color Faint = Color.FromArgb(0xFF, 0x88, 0x87, 0x80);

    public RecallTree(string prompt, PackRanking ranking, string turnLine)
    {
        var branches = RecallTreeLayout.Branches(ranking);
        int rows = System.Math.Max(1, branches.Count);
        Height = rows * RowHeight;
        Width = 4 * NodeWidth + 3 * Gap;
        double middle = (Height - NodeHeight) / 2;
        double[] columns = [0, NodeWidth + Gap, 2 * (NodeWidth + Gap), 3 * (NodeWidth + Gap)];

        for (int index = 0; index < branches.Count; index++)
        {
            var branch = branches[index];
            double top = index * RowHeight + (RowHeight - NodeHeight) / 2;
            var ink = branch.Leads ? Leading : Faint;
            Link(columns[0] + NodeWidth, middle + NodeHeight / 2, columns[1], top + NodeHeight / 2, branch.Thickness, ink);
            Link(columns[1] + NodeWidth, top + NodeHeight / 2, columns[2], top + NodeHeight / 2, branch.Thickness, ink);
            Link(columns[2] + NodeWidth, top + NodeHeight / 2, columns[3], middle + NodeHeight / 2, branch.Thickness, ink);
            Node(columns[1], top, branch.Word, branch.WordDetail, branch.Leads);
            Node(columns[2], top, branch.Match, branch.MatchDetail, branch.Leads);
        }
        Node(columns[0], middle, "Prompt", prompt, false);
        Node(columns[3], middle, ranking.WordSum is double sum ? $"{PackRanking.WordSumName} {PackRanking.Score(sum)}" : "Turn", turnLine, true);
        ToolTipService.SetToolTip(this, "Each line is as thick as what its word added to the Word Sum: its score times one over the share of turns it clears the bar in");
    }

    private void Node(double left, double top, string title, string detail, bool strong)
    {
        var box = new Border
        {
            Width = NodeWidth,
            Height = NodeHeight,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(strong ? Leading : Color.FromArgb(0xFF, 0xD3, 0xD1, 0xC7)),
            Background = new SolidColorBrush(strong ? Color.FromArgb(0xFF, 0xFA, 0xEC, 0xE7) : Color.FromArgb(0xFF, 0xF5, 0xF7, 0xFA)),
            Padding = new Thickness(8, 3, 8, 3),
            Child = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = title, FontSize = StyleSizes.Body, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x33, 0x41, 0x55)) },
                    new TextBlock { Text = detail, FontSize = StyleSizes.Hint, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0x5F, 0x5E, 0x5A)) },
                },
            },
        };
        ToolTipService.SetToolTip(box, detail.Length > 0 ? $"{title}\n{detail}" : title);
        SetLeft(box, left);
        SetTop(box, top);
        Children.Add(box);
    }

    // A curve from one node's right edge to the next one's left edge.
    private void Link(double fromX, double fromY, double toX, double toY, double thickness, Color ink)
    {
        double bend = (toX - fromX) / 2;
        var figure = new PathFigure { StartPoint = new Point(fromX, fromY) };
        figure.Segments.Add(new BezierSegment { Point1 = new Point(fromX + bend, fromY), Point2 = new Point(toX - bend, toY), Point3 = new Point(toX, toY) });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Stroke = new SolidColorBrush(ink), StrokeThickness = thickness, Opacity = 0.85 });
    }
}
