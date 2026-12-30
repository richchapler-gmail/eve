using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;

namespace maas.Service;

// A picture drawn again as a smaller JPEG, the right way up. It is made from the picture alone, so nothing the file records, such as where it was taken, goes with it.
[SupportedOSPlatform("windows")]
public static class DrawPhoto
{
    private const int Orientation = 0x0112, DateTaken = 0x9003;
    private const long MostPixels = 200_000_000;
    private static readonly long[] Qualities = [85, 75, 65, 50];

    public static DrawnPhoto Draw(Stream file, int across, int mostBytes)
    {
        using var picture = Image.FromStream(file, useEmbeddedColorManagement: false, validateImageData: false);
        if ((long)picture.Width * picture.Height > MostPixels)
            throw new InvalidDataException("The picture has too many pixels to draw.");
        // Smaller until it fits, since a busy picture stays large at any quality.
        for (int longest = across; ; longest = longest * 3 / 4)
        {
            using var small = Smaller(picture, longest);
            foreach (long quality in Qualities)
                if (Jpeg(small, quality) is { } jpeg && (jpeg.Length <= mostBytes || longest < 64))
                    return new DrawnPhoto(jpeg, Taken(picture));
        }
    }

    private static Bitmap Smaller(Image picture, int longest)
    {
        double scale = Math.Min(1, (double)longest / Math.Max(picture.Width, picture.Height));
        var small = new Bitmap(Math.Max(1, (int)(picture.Width * scale)), Math.Max(1, (int)(picture.Height * scale)), PixelFormat.Format24bppRgb);
        using (var canvas = Graphics.FromImage(small))
        {
            canvas.Clear(Color.White);
            canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
            canvas.PixelOffsetMode = PixelOffsetMode.HighQuality;
            canvas.DrawImage(picture, new Rectangle(0, 0, small.Width, small.Height));
        }
        small.RotateFlip(Turn(picture));
        return small;
    }

    // How the camera was held, which it writes beside the picture instead of turning it.
    private static RotateFlipType Turn(Image picture)
        => Value(picture, Orientation) is not { Length: >= 2 } held ? RotateFlipType.RotateNoneFlipNone : BitConverter.ToUInt16(held) switch
        {
            2 => RotateFlipType.RotateNoneFlipX,
            3 => RotateFlipType.Rotate180FlipNone,
            4 => RotateFlipType.Rotate180FlipX,
            5 => RotateFlipType.Rotate90FlipX,
            6 => RotateFlipType.Rotate90FlipNone,
            7 => RotateFlipType.Rotate270FlipX,
            8 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone,
        };

    private static string Taken(Image picture)
        => Value(picture, DateTaken) is { } written && DateTime.TryParseExact(Encoding.ASCII.GetString(written).TrimEnd('\0', ' '), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var taken)
            ? taken.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) : "";

    private static byte[]? Value(Image picture, int id) => picture.PropertyIdList.Contains(id) ? picture.GetPropertyItem(id)?.Value : null;

    private static byte[] Jpeg(Bitmap picture, long quality)
    {
        using var settings = new EncoderParameters(1);
        settings.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        using var written = new MemoryStream();
        picture.Save(written, ImageCodecInfo.GetImageEncoders().Single(encoder => encoder.FormatID == ImageFormat.Jpeg.Guid), settings);
        return written.ToArray();
    }
}
