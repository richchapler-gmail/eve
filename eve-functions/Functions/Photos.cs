using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// Where the pictures are kept: a private store reached by name, so eve's tools are the only way to one.
public interface IPhotoStore
{
    Task WriteAsync(string name, byte[] content, CancellationToken cancellationToken);
    Task<byte[]?> ReadAsync(string name, CancellationToken cancellationToken);
    Task<IReadOnlyList<(string Name, byte[] Content)>> ReadFolderAsync(string folder, CancellationToken cancellationToken);
    Task DeleteAsync(string name, CancellationToken cancellationToken);
}

// MCP tool: add_photo, a picture taken in pieces small enough for one call, checked against its fingerprint, its words written inside it and its
// row sent through the Event Hub, or left on Hearth with only its words and path taken; MCP tool: find_photos, photos by the meaning of their words; MCP tool: get_photo, the picture in pieces; and MCP tool: set_portrait, a node's picture.
public sealed class Photos
{
    // What one answer of get_photo holds, and the most a picture may come in and weigh.
    public const int PieceBytes = 256 * 1024;
    public const int MostPieces = 1000;
    public const int MostBytes = 25 * 1024 * 1024;

    // The picture exactly as it arrived is kept apart from the one with words written in it, so nothing done to a photo is past undoing.
    private const string OriginalsFolder = "originals/", PhotosFolder = "photos/", PiecesFolder = "pieces/";

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly IPhotoStore _store;
    private readonly EmbedTexts _embed;
    private readonly Func<byte[], CancellationToken, Task> _send;
    private readonly Func<DateTimeOffset> _now;

    public Photos(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, IPhotoStore store, EmbedTexts embed, Func<byte[], CancellationToken, Task> send, Func<DateTimeOffset>? now = null)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _embed = embed ?? throw new ArgumentNullException(nameof(embed));
        _send = send ?? throw new ArgumentNullException(nameof(send));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<JsonNode?> AddAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } person)
            return Refused("Not added: no person was named.");
        string fingerprint = (Text(body, "fingerprint") ?? string.Empty).ToLowerInvariant();
        if (!PhotosTable.IsFingerprint(fingerprint))
            return Refused("Not added: fingerprint is the whole picture's SHA-256 in hexadecimal, 64 digits.");
        if (Text(body, "keptAt") is { Length: > 0 } keptAt)
            return await AddKeptOnHearthAsync(body, person, fingerprint, keptAt, cancellationToken).ConfigureAwait(false);
        int piece = Integer(body, "piece") ?? 1, pieces = Integer(body, "pieces") ?? 1;
        if (pieces is < 1 or > MostPieces || piece < 1 || piece > pieces)
            return Refused($"Not added: piece counts from 1 to pieces, at most {MostPieces}.");
        byte[] content;
        try { content = Convert.FromBase64String(Text(body, "content") ?? string.Empty); }
        catch (FormatException) { return Refused("Not added: content is this piece of the picture in Base64."); }
        if (content.Length == 0)
            return Refused("Not added: content is empty.");

        // The person's own folder and the count of pieces are in the name, so two people's or two sizes of pieces are never put together.
        string Name(int number) => $"{PiecesFolder}{person}/{fingerprint}/{pieces.ToString(CultureInfo.InvariantCulture)}/{number.ToString(CultureInfo.InvariantCulture)}";
        if (piece < pieces)
        {
            await _store.WriteAsync(Name(piece), content, cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["added"] = false, ["piece"] = piece, ["pieces"] = pieces, ["message"] = $"Piece {piece} of {pieces} kept" };
        }

        using var whole = new MemoryStream();
        for (int number = 1; number < pieces; number++)
        {
            byte[]? earlier = await _store.ReadAsync(Name(number), cancellationToken).ConfigureAwait(false);
            if (earlier is null)
                return Refused($"Not added: piece {number} of {pieces} has not arrived; send it, then the last piece again.");
            whole.Write(earlier);
            if (whole.Length > MostBytes)
                return Refused($"Not added: the picture is over {MostBytes / 1024 / 1024} MB.");
        }
        whole.Write(content);
        byte[] picture = whole.ToArray();
        if (picture.Length > MostBytes)
            return Refused($"Not added: the picture is over {MostBytes / 1024 / 1024} MB.");
        if (Convert.ToHexString(SHA256.HashData(picture)).ToLowerInvariant() != fingerprint)
            return Refused("Not added: the pieces do not make the picture the fingerprint names; send them again.");
        if (!PhotoMetadata.IsJpeg(picture))
            return Refused("Not added: only a JPEG can be added now.");

        var (photo, refusal) = PhotosTable.New(body, person, fingerprint, PhotoMetadata.CameraTaken(picture), _now());
        if (photo is null)
            return Refused(refusal!);
        byte[] worded = PhotoMetadata.Write(picture, photo);
        photo = photo with { Bytes = worded.Length };

        var (embedding, unfound) = await VectorOfAsync(photo, cancellationToken).ConfigureAwait(false);
        if (embedding is null)
            return Refused(unfound);

        await _store.WriteAsync(OriginalsFolder + photo.StoredAt, picture, cancellationToken).ConfigureAwait(false);
        await _store.WriteAsync(PhotosFolder + photo.StoredAt, worded, cancellationToken).ConfigureAwait(false);
        await _send(SendEvent.Encode(PhotosTable.Row(photo, embedding), SendEvent.PhotoKind), cancellationToken).ConfigureAwait(false);
        for (int number = 1; number < pieces; number++)
            await _store.DeleteAsync(Name(number), cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["added"] = true, ["photo"] = PhotosTable.Json(photo), ["message"] = $"Added {photo.Name}; it can be found within a minute" };
    }

    // A photo whose picture stays on Hearth: its words are embedded and sent as any photo's are, and no picture is read or stored.
    private async Task<JsonNode?> AddKeptOnHearthAsync(JsonObject body, string person, string fingerprint, string keptAt, CancellationToken cancellationToken)
    {
        if (Text(body, "content") is { Length: > 0 })
            return Refused("Not added: send keptAt for a picture that stays on Hearth, or content for one eve keeps, not both.");
        if (PhotosTable.KeptAtRefusal(keptAt) is { } outside)
            return Refused(outside);
        var (photo, refusal) = PhotosTable.New(body, person, fingerprint, string.Empty, _now());
        if (photo is null)
            return Refused(refusal!);
        // The stored file says Azure holds it before its row can be read; only a later row saying otherwise lets Hearth's take its place.
        if (await _store.ReadAsync(PhotosFolder + photo.StoredAt, cancellationToken).ConfigureAwait(false) is not null
            && (await ReadOneAsync(person, photo.PhotoId, cancellationToken).ConfigureAwait(false))?.StoredIn is not (PhotosTable.HearthStore or PhotosTable.DeletedStore))
            return Refused("Not added: eve already keeps this picture in Azure, and naming it on Hearth would lose that; to correct its words, add it again with content.");
        photo = photo with { StoredIn = PhotosTable.HearthStore, StoredAt = keptAt };

        var (embedding, unfound) = await VectorOfAsync(photo, cancellationToken).ConfigureAwait(false);
        if (embedding is null)
            return Refused(unfound);
        await _send(SendEvent.Encode(PhotosTable.Row(photo, embedding), SendEvent.PhotoKind), cancellationToken).ConfigureAwait(false);
        return new JsonObject { ["added"] = true, ["photo"] = PhotosTable.Json(photo), ["message"] = $"Added {photo.Name}, its picture left on Hearth; it can be found within a minute" };
    }

    private async Task<(IReadOnlyList<double>? Embedding, string Refusal)> VectorOfAsync(Photo photo, CancellationToken cancellationToken)
    {
        var vector = (await _embed([PhotosTable.SearchText(photo)], cancellationToken).ConfigureAwait(false))[0];
        return vector.Vector is { Count: > 0 } embedding ? (embedding, string.Empty) : (null, "Not added: its words got no vector, so it could not be found. " + vector.Refusal);
    }

    private async Task<Photo?> ReadOneAsync(string person, string photoId, CancellationToken cancellationToken)
        => (await _query(PhotosTable.OneQuery(person, photoId), cancellationToken).ConfigureAwait(false)) is [var row, ..] ? PhotosTable.Read(row) : null;

    public async Task<JsonNode?> FindAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } person)
            return new JsonObject { ["photos"] = new JsonArray(), ["message"] = "No person was named, so no photos are read." };
        IReadOnlyList<double>? near = null;
        if (Text(body, "search") is { Length: > 0 } search)
        {
            var vector = (await _embed([search], cancellationToken).ConfigureAwait(false))[0];
            near = vector.Vector ?? throw new InvalidOperationException("The search got no vector: " + vector.Refusal);
        }
        var rows = await _query(PhotosTable.FindQuery(person, near, Integer(body, "count") ?? 20), cancellationToken).ConfigureAwait(false);
        var found = rows.Select(row => (Photo: PhotosTable.Read(row), Similarity: double.TryParse(row.Text("Similarity"), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : (double?)null))
            .Where(each => each.Photo is not null).Select(each => (JsonNode?)PhotosTable.Json(each.Photo!, each.Similarity)).ToArray();
        return new JsonObject { ["photos"] = new JsonArray(found) };
    }

    public async Task<JsonNode?> GetAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } person || Text(body, "photoId") is not { Length: > 0 } photoId)
            return new JsonObject { ["message"] = "Name the photo by its photoId, as find_photos gives it." };
        if (await ReadOneAsync(person, photoId, cancellationToken).ConfigureAwait(false) is not { } photo)
            return new JsonObject { ["message"] = $"No photo {photoId}." };
        if (photo.StoredIn == PhotosTable.DeletedStore)
            return new JsonObject { ["message"] = $"{photo.Name} was deleted." };
        if (photo.StoredIn == PhotosTable.HearthStore)
            return new JsonObject { ["message"] = $"{photo.Name}'s picture is kept on Hearth, at {photo.StoredAt} in its Storage share; eve holds its words, not the picture.", ["keptAt"] = photo.StoredAt };
        if (photo.StoredIn != PhotosTable.AzureStore)
            return new JsonObject { ["message"] = $"{photo.Name} is kept in {photo.StoredIn}, which cannot be read from here." };
        if (await _store.ReadAsync(PhotosFolder + photo.StoredAt, cancellationToken).ConfigureAwait(false) is not { } picture)
            return new JsonObject { ["message"] = $"{photo.Name}'s picture is missing from its place." };
        int pieces = (picture.Length + PieceBytes - 1) / PieceBytes, piece = Integer(body, "piece") ?? 1;
        if (piece < 1 || piece > pieces)
            return new JsonObject { ["message"] = $"piece counts from 1 to {pieces}." };
        int from = (piece - 1) * PieceBytes;
        return new JsonObject
        {
            ["photoId"] = photo.PhotoId,
            ["contentType"] = "image/jpeg",
            ["piece"] = piece,
            ["pieces"] = pieces,
            ["content"] = Convert.ToBase64String(picture, from, Math.Min(PieceBytes, picture.Length - from))
        };
    }

    // A node's picture put on the graph, or taken off it when no content is given; the photo it was cut from is untouched either way.
    public async Task<JsonNode?> SetPortraitAsync(JsonObject body, CancellationToken cancellationToken)
    {
        static JsonObject Answer(bool set, string message) => new() { ["set"] = set, ["message"] = message };
        if (Person(body) is not { } person)
            return Answer(false, "Not set: no person was named.");
        string node = GraphPortraits.Node(Text(body, "node"));
        byte[] picture;
        try { picture = Convert.FromBase64String(Text(body, "content") ?? string.Empty); }
        catch (FormatException) { return Answer(false, "Not set: content is a small JPEG in Base64."); }
        if (picture.Length == 0 && node.Length is > 0 and <= GraphPortraits.MostNodeCharacters)
        {
            await _store.DeleteAsync(GraphPortraits.PathOf(person, node), cancellationToken).ConfigureAwait(false);
            return Answer(true, $"{node} shows its icon again");
        }
        if (GraphPortraits.Refusal(node, picture) is { } refusal)
            return Answer(false, refusal);
        await _store.WriteAsync(GraphPortraits.PathOf(person, node), picture, cancellationToken).ConfigureAwait(false);
        return Answer(true, $"{node} shows this picture on the graph");
    }

    // The person's portraits, each under its node, for get_graph_drawing to draw.
    public async Task<IReadOnlyDictionary<string, string>> ReadPortraitsAsync(string person, CancellationToken cancellationToken)
        => GraphPortraits.Pictures((await _store.ReadFolderAsync(GraphPortraits.FolderOf(person), cancellationToken).ConfigureAwait(false))
            .Select(file => (GraphPortraits.NodeOf(file.Name), file.Content)));

    private static JsonObject Refused(string message) => new() { ["added"] = false, ["message"] = message };

    // The person's id is a folder's name, so one that could name another folder is no one.
    private static string? Person(JsonObject body)
        => Text(body, NameAskingUser.UserIdField) is { Length: > 0 } person && person.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_') ? person : null;

    private static string? Text(JsonObject body, string name) => body[name] is JsonValue value && value.TryGetValue(out string? text) ? text?.Trim() : null;

    private static int? Integer(JsonObject body, string name) => body[name] is JsonValue value && value.TryGetValue(out int number) ? number : null;
}
