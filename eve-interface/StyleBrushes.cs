using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace maas;

// A colour code needs, taken by name from Styles.xaml, so a view built in code draws with the same brush as one written in markup.
public static class StyleBrushes
{
    public static Brush Named(string key) => (Brush)Application.Current.Resources[key];
}
