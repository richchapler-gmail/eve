using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace maas.Data;

// A photo's words written inside the JPEG itself, in the photo standard's own fields, so they go wherever the picture goes; and the date its
// camera wrote there. Only the text segments change: the picture is copied byte for byte.
public static class PhotoMetadata
{
    private const int StartOfScan = 0xDA, EndOfImage = 0xD9, App0 = 0xE0, App1 = 0xE1;

    // A JPEG segment's length is two bytes and counts itself.
    private const int MostSegmentBytes = 65535 - 2;

    private static readonly byte[] XmpHeader = Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0");
    private static readonly byte[] ExifHeader = Encoding.ASCII.GetBytes("Exif\0\0");

    private static readonly XNamespace X = "adobe:ns:meta/", Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#", Dc = "http://purl.org/dc/elements/1.1/",
        Photoshop = "http://ns.adobe.com/photoshop/1.0/", IptcCore = "http://iptc.org/std/Iptc4xmpCore/1.0/xmlns/", IptcExt = "http://iptc.org/std/Iptc4xmpExt/2008-02-29/";

    private sealed record Segment(int Start, int Length, int Marker);

    public static bool IsJpeg(byte[] picture) => Segments(picture) is not null;

    // The picture with the photo's words in it; an unknown is left out, and what the file already held in other fields stays.
    public static byte[] Write(byte[] picture, Photo photo)
    {
        ArgumentNullException.ThrowIfNull(photo);
        var segments = Segments(picture) ?? throw new InvalidDataException("The picture is not a whole JPEG.");
        var kept = segments.FirstOrDefault(segment => Holds(picture, segment, XmpHeader));
        byte[] packet = Encoding.UTF8.GetBytes(Packet(kept is null ? null : Xmp(picture, kept), photo));
        if (XmpHeader.Length + packet.Length > MostSegmentBytes)
            throw new InvalidDataException("The photo's words are too long to be written inside it.");

        // The standard puts the words after the leading JFIF and Exif segments.
        int at = segments.TakeWhile(segment => segment.Marker == App0 || Holds(picture, segment, ExifHeader)).Select(segment => segment.Start + segment.Length).DefaultIfEmpty(2).Max();
        using var written = new MemoryStream(picture.Length + packet.Length + 64);
        void Copy(int from, int to)
        {
            if (kept is not null && kept.Start >= from && kept.Start < to)
            {
                written.Write(picture, from, kept.Start - from);
                from = kept.Start + kept.Length;
            }
            written.Write(picture, from, to - from);
        }
        Copy(0, at);
        Span<byte> head = [0xFF, App1, 0, 0];
        BinaryPrimitives.WriteUInt16BigEndian(head[2..], (ushort)(2 + XmpHeader.Length + packet.Length));
        written.Write(head);
        written.Write(XmpHeader);
        written.Write(packet);
        Copy(at, picture.Length);
        return written.ToArray();
    }

    // The date the camera wrote, DateTimeOriginal, never the file's own; empty when there is none.
    public static string CameraTaken(byte[] picture)
    {
        var exif = Segments(picture)?.FirstOrDefault(segment => Holds(picture, segment, ExifHeader));
        if (exif is null)
            return string.Empty;
        var tiff = picture.AsSpan(exif.Start + 4 + ExifHeader.Length, exif.Length - 4 - ExifHeader.Length);
        if (tiff.Length < 8 || !(tiff[0] == tiff[1] && tiff[0] is (byte)'I' or (byte)'M'))
            return string.Empty;
        bool little = tiff[0] == (byte)'I';
        long exifFolder = Entry(tiff, little, Number(tiff, little, 4), 0x8769);
        long text = exifFolder < 0 ? -1 : Entry(tiff, little, exifFolder, 0x9003);
        if (text < 0 || text + 19 > tiff.Length)
            return string.Empty;
        return DateTime.TryParseExact(Encoding.ASCII.GetString(tiff.Slice((int)text, 19)), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var taken)
            ? taken.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
            : string.Empty;
    }

    // The words inside a picture, as the packet they are kept in; empty when it holds none.
    public static string Read(byte[] picture)
        => Segments(picture)?.FirstOrDefault(segment => Holds(picture, segment, XmpHeader)) is { } segment ? Xmp(picture, segment) : string.Empty;

    private static string Xmp(byte[] picture, Segment segment)
        => Encoding.UTF8.GetString(picture, segment.Start + 4 + XmpHeader.Length, segment.Length - 4 - XmpHeader.Length);

    // Every segment before the picture itself, or null when it is not a JPEG that reaches one.
    private static List<Segment>? Segments(byte[] picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        if (picture.Length < 4 || picture[0] != 0xFF || picture[1] != 0xD8)
            return null;
        var segments = new List<Segment>();
        for (int at = 2; at + 4 <= picture.Length;)
        {
            if (picture[at] != 0xFF)
                return null;
            // Any number of FF bytes may pad a segment's start.
            if (picture[at + 1] == 0xFF)
            {
                at++;
                continue;
            }
            int marker = picture[at + 1];
            if (marker == StartOfScan)
                return segments;
            int length = 2 + BinaryPrimitives.ReadUInt16BigEndian(picture.AsSpan(at + 2));
            if (marker == EndOfImage || length < 4 || at + length > picture.Length)
                return null;
            segments.Add(new Segment(at, length, marker));
            at += length;
        }
        return null;
    }

    private static bool Holds(byte[] picture, Segment segment, byte[] header)
        => segment.Marker == App1 && segment.Length >= 4 + header.Length && picture.AsSpan(segment.Start + 4, header.Length).SequenceEqual(header);

    private static long Number(ReadOnlySpan<byte> tiff, bool little, long at)
        => at < 0 || at + 4 > tiff.Length ? -1 : little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[(int)at..]) : BinaryPrimitives.ReadUInt32BigEndian(tiff[(int)at..]);

    private static int Short(ReadOnlySpan<byte> tiff, bool little, long at)
        => at < 0 || at + 2 > tiff.Length ? 0 : little ? BinaryPrimitives.ReadUInt16LittleEndian(tiff[(int)at..]) : BinaryPrimitives.ReadUInt16BigEndian(tiff[(int)at..]);

    // Where a tag of an Exif folder points, each of its entries twelve bytes with the pointer in the last four; -1 when the folder has none.
    private static long Entry(ReadOnlySpan<byte> tiff, bool little, long folder, int tag)
    {
        int count = Short(tiff, little, folder);
        for (int index = 0; index < count; index++)
            if (Short(tiff, little, folder + 2 + index * 12L) == tag)
                return Number(tiff, little, folder + 2 + index * 12L + 8);
        return -1;
    }

    private static string Packet(string? kept, Photo photo)
    {
        XElement meta = Parsed(kept) ?? new XElement(X + "xmpmeta", new XAttribute(XNamespace.Xmlns + "x", X), new XElement(Rdf + "RDF", new XAttribute(XNamespace.Xmlns + "rdf", Rdf)));
        XElement rdf = meta.DescendantsAndSelf(Rdf + "RDF").First();

        var words = new XElement(Rdf + "Description", new XAttribute(Rdf + "about", string.Empty),
            new XAttribute(XNamespace.Xmlns + "dc", Dc), new XAttribute(XNamespace.Xmlns + "photoshop", Photoshop),
            new XAttribute(XNamespace.Xmlns + "Iptc4xmpCore", IptcCore), new XAttribute(XNamespace.Xmlns + "Iptc4xmpExt", IptcExt));
        void Set(XName name, params object[] value)
        {
            // A field is written once, so the one the file already held gives way, whether it was an element or an attribute.
            rdf.Descendants(name).Remove();
            rdf.Descendants(Rdf + "Description").Attributes(name).Remove();
            words.Add(new XElement(name, value));
        }
        XElement Bag(IEnumerable<string> values) => new(Rdf + "Bag", values.Select(value => new XElement(Rdf + "li", Clean(value))));
        XElement Alternatives(string value) => new(Rdf + "Alt", new XElement(Rdf + "li", new XAttribute(XNamespace.Xml + "lang", "x-default"), Clean(value)));

        Set(Dc + "title", Alternatives(photo.Name));
        Set(Dc + "description", Alternatives(photo.Description));
        // People are PersonInImage and pets are keywords, since the standard's person field is for people.
        if (photo.People.Count > 0) Set(IptcExt + "PersonInImage", Bag(photo.People));
        if (photo.Pets.Count > 0)
        {
            var keywords = rdf.Descendants(Dc + "subject").Descendants(Rdf + "li").Select(item => item.Value).Concat(photo.Pets).Distinct(StringComparer.Ordinal).ToArray();
            Set(Dc + "subject", Bag(keywords));
        }
        if (photo.Place.Length > 0) Set(IptcCore + "Location", Clean(photo.Place));
        if (photo.Taken.Length > 0) Set(Photoshop + "DateCreated", photo.Taken);
        // A block left with nothing in it goes, so writing the words again never grows the file.
        rdf.Elements(Rdf + "Description").Where(block => !block.HasElements && block.Attributes().All(attribute => attribute.IsNamespaceDeclaration || attribute.Name == Rdf + "about")).Remove();
        rdf.Add(words);

        return "<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n" + meta.ToString(SaveOptions.DisableFormatting) + "\n<?xpacket end=\"w\"?>";
    }

    // The packet a file already held, or null when it cannot be read as one.
    private static XElement? Parsed(string? packet)
    {
        if (string.IsNullOrWhiteSpace(packet))
            return null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(packet.Trim('\0', '\uFEFF', ' ', '\r', '\n')), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XElement.Load(reader);
            return root.DescendantsAndSelf(Rdf + "RDF").Any() ? root : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    // A control character no XML may hold would lose the whole packet.
    private static string Clean(string value) => new(value.Where(XmlConvert.IsXmlChar).ToArray());
}
