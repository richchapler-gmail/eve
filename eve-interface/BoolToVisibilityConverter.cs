using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;

namespace maas;

// Collapses the Logs tab's Detail block when false, so a closed row leaves no gap where its Detail would be.
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, System.Type targetType, object parameter, string language)
        => value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, System.Type targetType, object parameter, string language)
        => throw new System.NotSupportedException("Visibility follows the row and is not set from the view.");
}
