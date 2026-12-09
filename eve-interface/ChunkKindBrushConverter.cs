using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

namespace maas;

// A chunk pill's fill by its kind, so a row of pills reads as facts, opinions, preferences, plans and questions at a glance; the kind is also written in the
// pill, so the hue is never the only sign of it.
public sealed class ChunkKindBrushConverter : IValueConverter
{
    private static SolidColorBrush Fill(byte r, byte g, byte b) => new(Microsoft.UI.ColorHelper.FromArgb(0xFF, r, g, b));

    private static readonly SolidColorBrush Fact = Fill(0xEE, 0xF2, 0xF7);
    private static readonly SolidColorBrush Opinion = Fill(0xFF, 0xF3, 0xDC);
    private static readonly SolidColorBrush Preference = Fill(0xE6, 0xF4, 0xE8);
    private static readonly SolidColorBrush Plan = Fill(0xF0, 0xEA, 0xFA);
    private static readonly SolidColorBrush Question = Fill(0xE3, 0xF2, 0xFB);

    public object Convert(object value, System.Type targetType, object parameter, string language) => (value as string) switch
    {
        maas.Data.ChunkKinds.Opinion => Opinion,
        maas.Data.ChunkKinds.Preference => Preference,
        maas.Data.ChunkKinds.Plan => Plan,
        maas.Data.ChunkKinds.Question => Question,
        _ => Fact,
    };

    public object ConvertBack(object value, System.Type targetType, object parameter, string language)
        => throw new System.NotSupportedException("A pill's fill is read-only.");
}
