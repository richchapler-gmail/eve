using Microsoft.UI;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

namespace maas;

// Alternating row shading for the Logs tab: LogRow is linked into eve-tests and cannot carry a Brush, so it exposes a bool.
// The colours are the ones the Transcript Memory list uses, so the two light tabs band identically.
public sealed class AlternateRowBackgroundConverter : IValueConverter
{
    private static readonly SolidColorBrush Even = new(Colors.White);
    // The pale blue of the app's boxes, so the bands read at a glance against the white smoke grid.
    private static readonly SolidColorBrush Odd = new(Microsoft.UI.ColorHelper.FromArgb(0xFF, 0xEE, 0xF2, 0xF7));

    public object Convert(object value, System.Type targetType, object parameter, string language)
        => value is true ? Odd : Even;

    public object ConvertBack(object value, System.Type targetType, object parameter, string language)
        => throw new System.NotSupportedException("Row shading is read-only.");
}
