using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Data;

// One photo's row: who is in it, where, when and how sure, what is going on, its fingerprint as it arrived and where the picture is kept.
public sealed record Photo(string PhotoId, DateTimeOffset SavedAt, string UserId, string Name, IReadOnlyList<string> People, IReadOnlyList<string> Pets, string Place,
    string Taken, string TakenSureness, string Description, string Fingerprint, string StoredIn, string StoredAt, long Bytes);

// add_photo's, find_photos' and get_photo's writing and reading of Photos, a row a save and never updated: a photo is its latest row by SavedAt.
// decision-a-photo-is-one-row-found-by-its-words
public static class PhotosTable
{
    public const string AddFunctionName = "add_photo";
    public const string FindFunctionName = "find_photos";
    public const string GetFunctionName = "get_photo";
    public const string ContainerName = "photos";

    // Where a picture is kept is a field of its row, so another store can take the file over and nothing else changes.
    public const string AzureStore = "Azure";
    // The picture stays on the home computer, and StoredAt is its path within that computer's Storage share.
    public const string HearthStore = "Hearth";
    // A photo whose latest row says this is gone: not found and not drawn. A later row naming another store brings it back.
    public const string DeletedStore = "Deleted";
    public const int MostKeptAtCharacters = 260;
    // The most photos the graph draws, the newest, so one of tens of thousands stays quick to read and draw.
    public const int MostDrawn = 500;

    public const string Exact = "Exact";
    public const string About = "About";
    public static readonly string[] Surenesses = [Exact, About];
    public const int MostFound = 100;

    // The least similarity a photo's words need to a search to be an answer to it, so a search no photo fits finds none.
    public const double LeastSimilarity = 0.35;

    private const string Columns = "PhotoId, SavedAt, UserId, Name, People = tostring(People), Pets = tostring(Pets), Place, Taken, TakenSureness, Description, Fingerprint, StoredIn, StoredAt, Bytes";

    private static readonly Regex TakenForm = new(@"^\d{4}(-\d{2}(-\d{2}(T\d{2}:\d{2}(:\d{2})?)?)?)?$", RegexOptions.CultureInvariant);
    private static readonly Regex FingerprintForm = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);

    public static bool IsFingerprint(string? text) => text is not null && FingerprintForm.IsMatch(text);

    // The same picture added again is the same photo, so its words are corrected rather than its row doubled.
    public static string IdOf(string fingerprint) => "photo-" + fingerprint[..16];

    // A date only as exact as is known: a year, a month, a day or a minute.
    public static bool IsTaken(string text)
        => TakenForm.IsMatch(text) && DateTime.TryParseExact(text, ["yyyy", "yyyy-MM", "yyyy-MM-dd", "yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    // A photo's words from a call. An unknown is left empty, never guessed; the camera's own date stands where the call gives none.
    public static (Photo? Photo, string? Refusal) New(JsonObject body, string userId, string fingerprint, string cameraTaken, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(body);
        IReadOnlyList<string> people = Strings(body["people"]), pets = Strings(body["pets"]);
        string place = Text(body, "place"), description = Text(body, "description"), taken = Text(body, "taken"), sureness = Text(body, "takenSureness");
        if (description.Length == 0)
            return (null, "Not added: a photo needs a description, what is going on in it, so it can be found.");
        if (taken.Length > 0 && !IsTaken(taken))
            return (null, "Not added: taken is as much of the date as is known, such as 2026, 2026-12, 2026-12-20 or 2026-12-20T14:30.");
        if (sureness.Length > 0 && !Surenesses.Contains(sureness, StringComparer.Ordinal))
            return (null, $"Not added: takenSureness is one of {string.Join(", ", Surenesses)}.");
        if (taken.Length == 0)
            (taken, sureness) = (cameraTaken, cameraTaken.Length > 0 ? Exact : string.Empty);
        else if (sureness.Length == 0)
            sureness = About;

        string name = Text(body, "name");
        if (name.Length == 0)
            name = string.Join(" - ", new[] { Joined([.. people, .. pets]), place }.Where(part => part.Length > 0));
        if (name.Length == 0)
            name = description.Length <= 60 ? description : description[..60].TrimEnd();
        string id = IdOf(fingerprint);
        return (new Photo(id, now, userId, name, people, pets, place, taken, sureness, description, fingerprint, AzureStore, StoredPath(userId, id), 0), null);
    }

    // Why a path is not one within Hearth's Storage share, or nothing when it is.
    public static string? KeptAtRefusal(string keptAt)
    {
        ArgumentNullException.ThrowIfNull(keptAt);
        bool within = keptAt.Length is > 0 and <= MostKeptAtCharacters && keptAt[0] != '/' && !keptAt.Contains('\\') && !keptAt.Contains(':')
            && !keptAt.Any(char.IsControl) && keptAt.Split('/').All(part => part.TrimEnd('.', ' ').Length > 0);
        return within ? null : $"Not added: keptAt is the file's path within Hearth's Storage share, such as Photos/beach-day.jpg: no drive, no leading or backward slash, no .. and at most {MostKeptAtCharacters} characters.";
    }

    public static string StoredPath(string userId, string photoId) => $"{userId}/{photoId}.jpg";

    // What a photo is found by: every word known of it, as one text with one vector.
    public static string SearchText(Photo photo)
    {
        ArgumentNullException.ThrowIfNull(photo);
        string who = Joined([.. photo.People, .. photo.Pets]);
        return string.Join(". ", new[]
        {
            photo.Name, photo.Description, who.Length > 0 ? "In it: " + who : "", photo.Place.Length > 0 ? "Place: " + photo.Place : "",
            photo.Taken.Length > 0 ? "Taken: " + When(photo) : ""
        }.Where(part => part.Length > 0));
    }

    // When it was taken, said no surer than it is known.
    public static string When(Photo photo)
    {
        ArgumentNullException.ThrowIfNull(photo);
        return photo.Taken.Length > 0 && photo.TakenSureness == About ? "about " + photo.Taken : photo.Taken;
    }

    // The row as the records hub carries it, its columns the ones Photos declares.
    public static JsonObject Row(Photo photo, IReadOnlyList<double> embedding)
    {
        ArgumentNullException.ThrowIfNull(photo);
        return new JsonObject
        {
            ["PhotoId"] = photo.PhotoId,
            ["SavedAt"] = Stamp(photo.SavedAt),
            ["UserId"] = photo.UserId,
            ["Name"] = photo.Name,
            ["People"] = Array(photo.People),
            ["Pets"] = Array(photo.Pets),
            ["Place"] = photo.Place,
            ["Taken"] = photo.Taken,
            ["TakenSureness"] = photo.TakenSureness,
            ["Description"] = photo.Description,
            ["Fingerprint"] = photo.Fingerprint,
            ["StoredIn"] = photo.StoredIn,
            ["StoredAt"] = photo.StoredAt,
            ["Bytes"] = photo.Bytes,
            ["SearchText"] = SearchText(photo),
            ["Embedding"] = new JsonArray(embedding.Select(number => (JsonNode?)JsonValue.Create(number)).ToArray())
        };
    }

    private static string Latest(string userId) => $"{EveTables.Photos} | where UserId == {KustoText.Quote(userId)} | summarize arg_max(SavedAt, *) by PhotoId";

    private static readonly string Kept = $"| where StoredIn != {KustoText.Quote(DeletedStore)}";

    // The person's photos nearest a search by meaning, or their newest when nothing is searched for.
    public static string FindQuery(string userId, IReadOnlyList<double>? search, int count)
    {
        string take = Math.Clamp(count, 1, MostFound).ToString(CultureInfo.InvariantCulture);
        if (search is null)
            return $"{Latest(userId)} {Kept} | order by SavedAt desc | take {take} | project {Columns}, Similarity = real(null)";
        string vector = string.Join(",", search.Select(number => number.ToString("R", CultureInfo.InvariantCulture)));
        return $"{Latest(userId)} {Kept} | extend Similarity = series_cosine_similarity(Embedding, dynamic([{vector}])) | where Similarity >= {LeastSimilarity.ToString(CultureInfo.InvariantCulture)}"
            + $" | order by Similarity desc | take {take} | project {Columns}, Similarity";
    }

    public static string OneQuery(string userId, string photoId)
        => $"{Latest(userId)} | where PhotoId == {KustoText.Quote(photoId)} | project {Columns}";

    // The newest photos the graph draws, each with how many are held; the vectors are left unread, since nothing is searched by them here.
    public static string DrawnQuery(string userId)
        => $"let held = materialize({EveTables.Photos} | where UserId == {KustoText.Quote(userId)} | summarize arg_max(SavedAt, UserId, Name, People, Pets, Place, Taken, TakenSureness, Description, Fingerprint, StoredIn, StoredAt, Bytes) by PhotoId {Kept});\n"
            + $"held | top {MostDrawn.ToString(CultureInfo.InvariantCulture)} by SavedAt desc | extend Held = toscalar(held | count) | project {Columns}, Held";

    public static Photo? Read(KustoRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return string.IsNullOrEmpty(row.Text("PhotoId")) || row.Time("SavedAt") is not { } savedAt ? null
            : new Photo(row.Text("PhotoId")!, savedAt, row.Text("UserId") ?? "", row.Text("Name") ?? "", List(row.Text("People")), List(row.Text("Pets")), row.Text("Place") ?? "",
                row.Text("Taken") ?? "", row.Text("TakenSureness") ?? "", row.Text("Description") ?? "", row.Text("Fingerprint") ?? "", row.Text("StoredIn") ?? "", row.Text("StoredAt") ?? "",
                long.TryParse(row.Text("Bytes"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long bytes) ? bytes : 0);
    }

    // A photo as a chat and the page are given it: its words, and never the picture, which get_photo gives.
    public static JsonObject Json(Photo photo, double? similarity = null)
    {
        ArgumentNullException.ThrowIfNull(photo);
        var json = new JsonObject
        {
            ["photoId"] = photo.PhotoId,
            ["name"] = photo.Name,
            ["people"] = Array(photo.People),
            ["pets"] = Array(photo.Pets),
            ["place"] = photo.Place,
            ["taken"] = photo.Taken,
            ["takenSureness"] = photo.TakenSureness,
            ["description"] = photo.Description,
            ["savedAt"] = Stamp(photo.SavedAt),
            ["bytes"] = photo.Bytes,
            ["storedIn"] = photo.StoredIn
        };
        // Only Hearth's path is told: Azure's names the person's own folder, and get_photo is its way in.
        if (photo.StoredIn == HearthStore)
            json["keptAt"] = photo.StoredAt;
        if (similarity is { } near)
            json["similarity"] = Math.Round(near, 3);
        return json;
    }

    private static string Stamp(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    // Names as a sentence says them.
    public static string Joined(IReadOnlyList<string> names)
        => names.Count <= 1 ? string.Concat(names) : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];

    private static string Text(JsonObject body, string name)
        => body[name] is JsonValue value && value.TryGetValue(out string? text) ? text?.Trim() ?? string.Empty : string.Empty;

    private static JsonArray Array(IReadOnlyList<string> values) => new(values.Select(value => (JsonNode?)value).ToArray());

    private static IReadOnlyList<string> Strings(JsonNode? node)
        => node is JsonArray array ? array.Select(item => item?.ToString().Trim() ?? "").Where(item => item.Length > 0).Distinct(StringComparer.Ordinal).ToList() : [];

    private static IReadOnlyList<string> List(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return Strings(JsonNode.Parse(json)); }
        catch (JsonException) { return []; }
    }
}
