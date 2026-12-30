using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Service;

// A picture drawn small enough to send, and when its camera says it was taken; empty when it doesn't say.
public sealed record DrawnPhoto(byte[] Jpeg, string Taken);

// Hearth's side of list_hearth_photos and get_hearth_photo: the pictures standing in C:\Hearth\Photos itself, each opened to be read and never written. A folder
// beneath it is not looked in, so what the owner sets aside there is never shown. decision-nothing-of-eves-changes-his-photos-videos-or-files
public sealed class ShowPhotos(string root, Func<Stream, int, int, DrawnPhoto> draw)
{
    private static readonly string[] Drawable = [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff"];
    private static readonly string[] NotDrawable = [".heic", ".heif", ".webp", ".avif", ".dng"];
    private const long MostFileBytes = 100L * 1024 * 1024;

    private static readonly EnumerationOptions InTheOpen = new()
    {
        IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
    };

    public JsonObject Answer(string job, JsonObject work)
    {
        var request = HearthPhotos.Request(job, work);
        return job == HearthPhotos.ListFunctionName ? List(request[HearthPhotos.PageField]!.GetValue<int>()) : Get(request[HearthWork.NameField]!.GetValue<string>());
    }

    private List<FileInfo> Held()
    {
        var folder = new DirectoryInfo(Path.Combine(root, HearthPhotos.Folder));
        if (!folder.Exists)
            throw new ArgumentException($"Hearth has no {HearthPhotos.Folder} folder yet.");
        if (folder.LinkTarget is not null)
            throw new ArgumentException($"The folder {HearthPhotos.Folder} on Hearth leads to another place, so it is not looked in.");
        // By the file's own time, which a copy keeps, since reading every camera's date would open every picture for one page.
        return folder.EnumerateFiles("*", InTheOpen).Where(file => Is(file, Drawable) || Is(file, NotDrawable))
            .OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool Is(FileInfo file, string[] kinds) => kinds.Contains(file.Extension, StringComparer.OrdinalIgnoreCase);

    private JsonObject List(int page)
    {
        var held = Held();
        int pages = Math.Max(1, (held.Count + HearthPhotos.PhotosPerPage - 1) / HearthPhotos.PhotosPerPage);
        return new JsonObject
        {
            ["photos"] = new JsonArray(held.Skip((page - 1) * HearthPhotos.PhotosPerPage).Take(HearthPhotos.PhotosPerPage)
                .Select(file => (JsonNode?)Shown(file, HearthPhotos.SmallAcross, HearthPhotos.SmallBytes)).ToArray()),
            [HearthPhotos.PageField] = page, ["pages"] = pages, ["through"] = Math.Min(page * HearthPhotos.PhotosPerPage, held.Count), ["held"] = held.Count,
        };
    }

    // The name is matched against what the folder lists and never made into a path, so it can reach nothing else.
    private JsonObject Get(string name)
        => Shown(Held().FirstOrDefault(file => file.Name == name) ?? throw new ArgumentException($"Hearth has no picture of that name; {HearthPhotos.ListFunctionName} names them."),
            HearthPhotos.LargeAcross, HearthPhotos.LargeBytes);

    // One that can't be drawn is still listed, with why, so a page never looks whole when it isn't.
    private JsonObject Shown(FileInfo file, int across, int mostBytes)
    {
        var said = new JsonObject
        {
            [HearthWork.NameField] = file.Name, ["bytes"] = file.Length, ["changed"] = file.LastWriteTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        };
        if (Is(file, NotDrawable))
            said["why"] = $"Hearth can't draw a {file.Extension.TrimStart('.').ToUpperInvariant()} picture yet";
        else if (file.Length > MostFileBytes)
            said["why"] = "Too large to draw";
        else
            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var drawn = draw(stream, across, mostBytes);
                said["taken"] = drawn.Taken;
                said["picture"] = Convert.ToBase64String(drawn.Jpeg);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { said["why"] = "Hearth can't open this file"; }
            // Windows says out of memory of a picture it can't read, whatever memory there is.
            catch (Exception exception) when (exception is ArgumentException or InvalidDataException or ExternalException or OutOfMemoryException) { said["why"] = "Hearth can't read this picture"; }
        return said;
    }
}
