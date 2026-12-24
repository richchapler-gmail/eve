using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas;

// The six font sizes and the Zoom slider's five steps, named once and read by both apps: the web page writes them into its style, the desktop
// into its resources at start. Each app keeps its own Zoom, the middle step the default.
public static class FontScale
{
    public static readonly IReadOnlyList<(string Name, double Pixels)> Sizes =
        [("extra-extra-small", 9), ("extra-small", 11), ("small", 13), ("medium", 14), ("large", 16), ("extra-large", 24)];

    // Two steps either side of the default.
    public static readonly IReadOnlyDictionary<int, double> Magnifications = new Dictionary<int, double>
    {
        [-2] = 0.8, [-1] = 0.9, [0] = 1, [1] = 1.15, [2] = 1.3,
    };

    // Each font resource the desktop's pages name and which of the six it takes, as the web's font roles do.
    public static readonly IReadOnlyDictionary<string, string> DesktopRoles = new Dictionary<string, string>
    {
        ["BrandFontSize"] = "extra-large", ["PageTitleFontSize"] = "extra-large",
        ["DialogTitleFontSize"] = "large", ["SectionHeadingFontSize"] = "large",
        ["SubheadingFontSize"] = "medium", ["BodyFontSize"] = "medium",
        ["HintFontSize"] = "small",
        ["CaptionFontSize"] = "extra-small", ["ChartLabelFontSize"] = "extra-small", ["ChartLegendFontSize"] = "extra-small", ["ChartDataLabelFontSize"] = "extra-small",
    };

    // A kept step that is missing or not one of the five reads as the default.
    public static int Step(string? kept)
        => int.TryParse(kept, NumberStyles.Integer, CultureInfo.InvariantCulture, out int step) && Magnifications.ContainsKey(step) ? step : 0;

    public static double Pixels(string size, int step)
        => Math.Round(Sizes.Single(named => named.Name == size).Pixels * (Magnifications.TryGetValue(step, out double magnification) ? magnification : 1), 1);

    public static IEnumerable<KeyValuePair<string, double>> DesktopResources(int step)
        => DesktopRoles.Select(role => new KeyValuePair<string, double>(role.Key, Pixels(role.Value, step)));

    // The web's six size properties, each a multiple of the page's --magnification.
    public static string CssSizes()
        => string.Join(" ", Sizes.Select(size => $"--font-{size.Name}: calc({size.Pixels.ToString(CultureInfo.InvariantCulture)}px * var(--magnification));"));

    // The web's Zoom steps as the page's script reads them, keyed by step.
    public static string MagnificationsJson()
        => "{ " + string.Join(", ", Magnifications.Select(step => $"\"{step.Key.ToString(CultureInfo.InvariantCulture)}\": {step.Value.ToString(CultureInfo.InvariantCulture)}")) + " }";
}
