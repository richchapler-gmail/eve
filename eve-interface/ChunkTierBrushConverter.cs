using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

namespace maas;

// A chunk's tier badge fill, one colour for each of Bronze, Silver and Gold wherever a chunk is shown; the tier is also written in the badge.
public sealed class ChunkTierBrushConverter : IValueConverter
{
    private static SolidColorBrush Fill(byte r, byte g, byte b) => new(Microsoft.UI.ColorHelper.FromArgb(0xFF, r, g, b));

    private static readonly SolidColorBrush Bronze = Fill(0xF1, 0xD8, 0xC2);
    private static readonly SolidColorBrush Silver = Fill(0xE2, 0xE5, 0xEA);
    private static readonly SolidColorBrush Gold = Fill(0xF6, 0xE7, 0xA8);

    public static Brush Of(string? tier) => tier switch { maas.Data.ChunkTiers.Silver => Silver, maas.Data.ChunkTiers.Gold => Gold, _ => Bronze };

    public object Convert(object value, System.Type targetType, object parameter, string language) => Of(value as string);

    public object ConvertBack(object value, System.Type targetType, object parameter, string language)
        => throw new System.NotSupportedException("A badge's fill is read-only.");
}
