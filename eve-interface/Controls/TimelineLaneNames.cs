using System.Linq;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace maas.Controls;

// A turn's timeline lanes named on the blue, Real-Time and Async with their totals, as every transcript box is labelled at its left, each name
// level with its lane in the TimelineChart beside it.
public sealed class TimelineLaneNames : UserControl
{
    public static readonly DependencyProperty TimelineProperty = DependencyProperty.Register(nameof(Timeline), typeof(TurnTimeline), typeof(TimelineLaneNames),
        new PropertyMetadata(null, (names, _) => ((TimelineLaneNames)names).Draw()));

    public TurnTimeline? Timeline { get => (TurnTimeline?)GetValue(TimelineProperty); set => SetValue(TimelineProperty, value); }

    private void Draw()
    {
        var names = new StackPanel { Margin = new Thickness(0, TimelineChart.LanesTop, 0, 0) };
        var style = (Style)Application.Current.Resources["TranscriptLabelStyle"];
        var rows = Timeline?.Rows ?? [];
        for (int index = 0; index < rows.Count; index++)
            names.Children.Add(new TextBlock
            {
                Text = rows[index].Title, Style = style, Height = TimelineChart.LaneHeight, Padding = new Thickness(0, 3, 0, 0),
                Margin = new Thickness(0, index == 1 ? TimelineChart.TickStripHeight : 0, 0, 0),
            });
        Content = names;
    }
}
