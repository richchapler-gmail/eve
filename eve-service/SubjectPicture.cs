using System.Drawing;
using maas.Deploy;
using Svg;

namespace maas.Service;

// A subject's icon as a picture the panel can hold, each drawn once from the set the web interface shows.
public static class SubjectPicture
{
    public const int Side = 28;

    private static readonly Dictionary<string, Bitmap> Drawn = [];

    public static Bitmap Of(string about)
    {
        if (!Drawn.TryGetValue(about, out var picture))
            Drawn[about] = picture = SvgDocument.FromSvg<SvgDocument>(SubjectIcons.Svg(about, "#ffffff")).Draw(Side, Side);
        return picture;
    }
}
