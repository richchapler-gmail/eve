using Microsoft.UI.Xaml.Data;

namespace maas;

// A control drawn by its own template has no disabled state of its own, so it fades by this when it cannot be pressed.
public sealed class EnabledOpacityConverter : IValueConverter
{
    public object Convert(object value, System.Type targetType, object parameter, string language)
        => value is false ? 0.45 : 1.0;

    public object ConvertBack(object value, System.Type targetType, object parameter, string language)
        => throw new System.NotSupportedException("The opacity follows IsEnabled and is not set from the view.");
}
