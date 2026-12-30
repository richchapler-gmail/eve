using System.Drawing;
using maas.Deploy;
using Svg;

namespace maas.Service;

// A category's icon as a picture the panel can hold, about as tall as a line of its words, each drawn once from the set the web interface shows.
public static class SubjectPicture
{
    public const int Side = 16;

    private static readonly Dictionary<string, Bitmap> Drawn = [];

    public static Bitmap Of(string about)
    {
        if (!Drawn.TryGetValue(about, out var picture))
            Drawn[about] = picture = SvgDocument.FromSvg<SvgDocument>(SubjectIcons.Svg(about, "#ffffff")).Draw(Side, Side);
        return picture;
    }
}
