using Microsoft.UI.Xaml;

namespace maas;

// The named font sizes and the Gap of Styles.xaml, read from the one place they are set, so code draws on the same sizes as the pages.
public static class StyleSizes
{
    public static double Named(string key) => (double)Application.Current.Resources[key];

    public static double PageTitle => Named("PageTitleFontSize");
    public static double DialogTitle => Named("DialogTitleFontSize");
    public static double SectionHeading => Named("SectionHeadingFontSize");
    public static double Subheading => Named("SubheadingFontSize");
    public static double Body => Named("BodyFontSize");
    public static double Hint => Named("HintFontSize");
    public static double ChartLabel => Named("ChartLabelFontSize");
    public static double ChartLegend => Named("ChartLegendFontSize");
    public static double ChartDataLabel => Named("ChartDataLabelFontSize");

    public static double GapSmall => Named("GapSmall");
    public static double GapMedium => Named("GapMedium");
    public static double GapLarge => Named("GapLarge");
}
