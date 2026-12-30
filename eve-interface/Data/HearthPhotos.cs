using System;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// What eve's web page may ask of the pictures in C:\Hearth\Photos: a page of small ones, or one large, checked before Hearth is asked and again by Hearth.
// decision-a-picture-from-hearth-crosses-the-cloud-locked
public static class HearthPhotos
{
    public const string ListFunctionName = "list_hearth_photos";
    public const string GetFunctionName = "get_hearth_photo";
    public const string Folder = "Photos";
    public const string PageField = "page";

    // A page is drawn and sent well within the time a chat or a page waits for Hearth.
    public const int PhotosPerPage = 8;
    public const int MostPages = 100_000;
    public const int SmallAcross = 360, SmallBytes = 28 * 1024;
    public const int LargeAcross = 1600, LargeBytes = 256 * 1024;
    private const int MostNameCharacters = 200;

    public static bool IsJob(string? job) => job is ListFunctionName or GetFunctionName;

    // The request Hearth is handed, made only of what the job takes.
    public static JsonObject Request(string job, JsonObject body)
    {
        var request = new JsonObject { [HearthWork.JobField] = job };
        if (job == ListFunctionName)
            request[PageField] = body[PageField] is null ? 1
                : body[PageField] is JsonValue value && value.TryGetValue(out int page) && page is >= 1 and <= MostPages ? page
                : throw new ArgumentException($"{PageField} is a whole number from 1.");
        else
            request[HearthWork.NameField] = Name(body);
        return request;
    }

    private static string Name(JsonObject body)
    {
        string name = MemoryFileRules.Text(body, HearthWork.NameField);
        return name.Length is > 0 and <= MostNameCharacters && !name.Any(letter => char.IsControl(letter) || letter is '/' or '\\' or ':') ? name
            : throw new ArgumentException($"{HearthWork.NameField} is a picture's file name as {ListFunctionName} gives it.");
    }
}
