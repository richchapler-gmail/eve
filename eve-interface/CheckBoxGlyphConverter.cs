using Microsoft.UI.Xaml.Data;

namespace maas;

// The mark inside the app's one check box, from its IsChecked, so the box needs no visual states to show it.
public sealed class CheckBoxGlyphConverter : IValueConverter
{
    public object Convert(object value, System.Type targetType, object parameter, string language)
        => Controls.CheckedRows.Glyph(value as bool?);

    public object ConvertBack(object value, System.Type targetType, object parameter, string language)
        => throw new System.NotSupportedException("The mark follows IsChecked and is not set from the view.");
}
