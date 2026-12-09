using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace maas.Controls;

// Every rounded rectangle in the prompt bubble takes one outline, a hairline of black, Office's 0 pt line, so rows, pills and packed turns read alike.
internal static class RoundedOutline
{
    public static Brush Brush => new SolidColorBrush(Microsoft.UI.Colors.Black);

    public static readonly Thickness Thickness = new(0.5);
}
