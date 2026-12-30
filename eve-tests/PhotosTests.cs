using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;
using maas.Data;
using maas.Deploy;
using maas.Functions;

namespace maas.Tests;

// Photos: the words written inside a picture, the pieces it is sent in, and the row it is found by. The picture is drawn and every name invented.
public sealed class PhotosTests
{
    // A drawn 24 by 16 picture whose camera date is 2026-12-20 14:30:05.
    internal static readonly byte[] Drawn = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQAAAQABAAD/4QBURXhpZgAATU0AKgAAAAgAAgESAAMAAAABAAEAAIdpAAQAAAABAAAAJgAAAAAAAZADAAIAAAAUAAAAOAAAAAAyMDI2OjEyOjIwIDE0OjMwOjA1AP/bAEMAGx"
        + "IUFxQRGxcWFx4cGyAoQisoJSUoUTo9MEJgVWVkX1VdW2p4mYFqcZBzW12FtYaQnqOrratngLzJuqbHmairpP/bAEMBHB4eKCMoTisrTqRuXW6kpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSkpKSk"
        + "pKSkpKSkpKSkpKSkpKSkpKSkpP/AABEIABAAGAMBIgACEQEDEQH/xAAfAAABBQEBAQEBAQAAAAAAAAAAAQIDBAUGBwgJCgv/xAC1EAACAQMDAgQDBQUEBAAAAX0BAgMABBEFEiExQQYTUWEHInEUMo"
        + "GRoQgjQrHBFVLR8CQzYnKCCQoWFxgZGiUmJygpKjQ1Njc4OTpDREVGR0hJSlNUVVZXWFlaY2RlZmdoaWpzdHV2d3h5eoOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK"
        + "0tPU1dbX2Nna4eLj5OXm5+jp6vHy8/T19vf4+fr/xAAfAQADAQEBAQEBAQEBAAAAAAAAAQIDBAUGBwgJCgv/xAC1EQACAQIEBAMEBwUEBAABAncAAQIDEQQFITEGEkFRB2FxEyIygQgUQpGhscEJIz"
        + "NS8BVictEKFiQ04SXxFxgZGiYnKCkqNTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqCg4SFhoeIiYqSk5SVlpeYmZqio6Slpqeoqaqys7S1tre4ubrCw8TFxsfIycrS09TV1tfY"
        + "2dri4+Tl5ufo6ery8/T19vf4+fr/2gAMAwEAAhEDEQA/ANS5uY7ZA0hPPQDqapDWBkZgIHfDf/WqxqFmbtF2sA69M9DmswabdkgGMD3LDilJyvoOKjbU2oJknjEkZyD+Y9qKZZW32WDYW3MTk+maK0"
        + "V7ambtfQ//2Q==");

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 23, 0, 0, TimeSpan.Zero);

    private sealed class HeldPhotos : IPhotoStore
    {
        public readonly Dictionary<string, byte[]> Files = new();
        public Task WriteAsync(string name, byte[] content, CancellationToken cancellationToken) { Files[name] = content; return Task.CompletedTask; }
        public Task<byte[]?> ReadAsync(string name, CancellationToken cancellationToken) => Task.FromResult(Files.TryGetValue(name, out var content) ? content : null);
        public Task<IReadOnlyList<(string Name, byte[] Content)>> ReadFolderAsync(string folder, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<(string, byte[])>>(Files.Where(file => file.Key.StartsWith(folder, StringComparison.Ordinal)).Select(file => (file.Key, file.Value)).ToArray());
        public Task DeleteAsync(string name, CancellationToken cancellationToken) { Files.Remove(name); return Task.CompletedTask; }
    }

    private static string Fingerprint(byte[] picture) => Convert.ToHexString(SHA256.HashData(picture)).ToLowerInvariant();

    private static Photo Words(string place = "Test Beach", string taken = "2026-12")
        => new("photo-1", Now, "person-1", "Biscuit and Waffle - Test Beach", ["Alex Example"], ["Biscuit", "Waffle"], place, taken, PhotosTable.About, "Two dogs & a <ball>", "f", PhotosTable.AzureStore, "person-1/photo-1.jpg", 0);

    private static JsonObject OnHearth(string keptAt)
        => new() { ["userId"] = "person-1", ["fingerprint"] = Fingerprint(Drawn), ["keptAt"] = keptAt, ["description"] = "Two dogs on the dock", ["pets"] = new JsonArray("Biscuit") };

    private static (Photos Photos, HeldPhotos Store, List<JsonObject> Sent, List<string> Queries) Eve(Func<JsonObject?>? row = null)
    {
        var store = new HeldPhotos();
        var sent = new List<JsonObject>();
        var queries = new List<string>();
        var photos = new Photos(
            (query, _) =>
            {
                queries.Add(query);
                if (row?.Invoke() is not { } held)
                    return Task.FromResult<IReadOnlyList<KustoRow>>([]);
                // Data Explorer hands a dynamic column back as its text, as the queries ask for it.
                var cells = held.Where(pair => pair.Key is not ("Embedding" or "RecordKind")).ToDictionary(pair => pair.Key, pair => pair.Value is JsonArray ? JsonValue.Create(pair.Value.ToJsonString()) : pair.Value?.DeepClone());
                string reply = new JsonObject { ["Tables"] = new JsonArray(new JsonObject
                {
                    ["Columns"] = new JsonArray(cells.Keys.Select(name => (JsonNode)new JsonObject { ["ColumnName"] = name }).ToArray()),
                    ["Rows"] = new JsonArray(new JsonArray(cells.Values.ToArray()))
                }) }.ToJsonString();
                return Task.FromResult(KustoTable.Read(reply));
            },
            store,
            (texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding([0.5, 0.25], string.Empty)).ToArray()),
            (body, _) => { sent.Add(JsonNode.Parse(body)!.AsObject()); return Task.CompletedTask; },
            () => Now);
        return (photos, store, sent, queries);
    }

    private static JsonObject Piece(byte[] picture, int piece, int pieces, string fingerprint)
    {
        int size = (picture.Length + pieces - 1) / pieces;
        return new JsonObject
        {
            ["userId"] = "person-1", ["fingerprint"] = fingerprint, ["piece"] = piece, ["pieces"] = pieces,
            ["content"] = Convert.ToBase64String(picture.Skip((piece - 1) * size).Take(size).ToArray())
        };
    }

    // A photo's whole road: sent in three pieces, kept as it arrived and with its words inside, its row on the hub, found, and its picture given back.
    [Fact]
    public async Task APhotoSentInPiecesIsKeptFoundAndGivenBack()
    {
        JsonObject? row = null;
        var (photos, store, sent, queries) = Eve(() => row);
        string fingerprint = Fingerprint(Drawn);
        await photos.AddAsync(Piece(Drawn, 1, 3, fingerprint), CancellationToken.None);
        await photos.AddAsync(Piece(Drawn, 2, 3, fingerprint), CancellationToken.None);
        Assert.Empty(sent);
        var last = Piece(Drawn, 3, 3, fingerprint);
        last["description"] = "Two dogs asleep on the sand";
        last["pets"] = new JsonArray("Biscuit", "Waffle");
        last["place"] = "Test Beach";

        var added = await photos.AddAsync(last, CancellationToken.None);

        Assert.True(added!["added"]!.GetValue<bool>(), added.ToJsonString());
        row = Assert.Single(sent);
        string id = PhotosTable.IdOf(fingerprint);
        Assert.Equal(new[] { $"originals/person-1/{id}.jpg", $"photos/person-1/{id}.jpg" }, store.Files.Keys.Order()); // the pieces are gone
        Assert.Equal(Drawn, store.Files[$"originals/person-1/{id}.jpg"]);
        Assert.Equal(("photo", "Biscuit and Waffle - Test Beach", "2026-12-20T14:30:05", PhotosTable.Exact), // named from who and where, dated by the camera
            (row["RecordKind"]!.ToString(), row["Name"]!.ToString(), row["Taken"]!.ToString(), row["TakenSureness"]!.ToString()));

        var found = await photos.FindAsync(new JsonObject { ["userId"] = "person-1", ["search"] = "dogs asleep" }, CancellationToken.None);
        Assert.Equal(id, found!["photos"]![0]!["photoId"]!.ToString());
        Assert.Equal(new[] { "Biscuit", "Waffle" }, found["photos"]![0]!["pets"]!.AsArray().Select(pet => pet!.ToString()));
        Assert.Contains("series_cosine_similarity(Embedding, dynamic([0.5,0.25]))", queries[^1]);
        Assert.Contains("UserId == \"person-1\"", queries[^1]);

        var given = await photos.GetAsync(new JsonObject { ["userId"] = "person-1", ["photoId"] = id }, CancellationToken.None);
        Assert.Equal(store.Files[$"photos/person-1/{id}.jpg"], Convert.FromBase64String(given!["content"]!.ToString()));
    }

    // A picture left on Hearth is found by its words like any other, and no picture is stored; asked for, it says where it is.
    [Fact]
    public async Task APhotoKeptOnHearthTakesItsWordsAndPathAndNoPicture()
    {
        JsonObject? row = null;
        var (photos, store, sent, _) = Eve(() => row);

        var added = await photos.AddAsync(OnHearth("Photos/beach-day.jpg"), CancellationToken.None);

        Assert.True(added!["added"]!.GetValue<bool>(), added.ToJsonString());
        row = Assert.Single(sent);
        Assert.Empty(store.Files);
        Assert.Equal(("Hearth", "Photos/beach-day.jpg", 0L), (row["StoredIn"]!.ToString(), row["StoredAt"]!.ToString(), row["Bytes"]!.GetValue<long>()));
        var found = await photos.FindAsync(new JsonObject { ["userId"] = "person-1" }, CancellationToken.None);
        Assert.Equal(("Hearth", "Photos/beach-day.jpg"), (found!["photos"]![0]!["storedIn"]!.ToString(), found["photos"]![0]!["keptAt"]!.ToString()));
        var given = await photos.GetAsync(new JsonObject { ["userId"] = "person-1", ["photoId"] = PhotosTable.IdOf(Fingerprint(Drawn)) }, CancellationToken.None);
        Assert.Equal("Biscuit's picture is kept on Hearth, at Photos/beach-day.jpg in its Storage share; eve holds its words, not the picture.", given!["message"]!.ToString());
        Assert.Null(given["content"]);
        Assert.True((await photos.AddAsync(OnHearth("Photos/moved.jpg"), CancellationToken.None))!["added"]!.GetValue<bool>()); // moved on Hearth
    }

    // A path that could name a file outside Hearth's Storage share is refused, as is a call that sends both a path and a picture.
    [Theory]
    [InlineData("/srv/beach.jpg", "", "a rooted path")]
    [InlineData("C:/beach.jpg", "", "a drive letter")]
    [InlineData("\\\\hearth\\storage\\beach.jpg", "", "a network path")]
    [InlineData("Photos/../../beach.jpg", "", "a step up")]
    [InlineData("Photos//beach.jpg", "", "an empty part")]
    [InlineData("Photos/bea\u0007ch.jpg", "", "a control character")]
    [InlineData("long", "", "a path past the longest")]
    [InlineData("beach.jpg", "AAAA", "a picture sent with a path")]
    public async Task APathOutsideHearthsStorageIsRefused(string keptAt, string content, string equivalenceClass)
    {
        var (photos, store, sent, _) = Eve();
        var body = OnHearth(keptAt == "long" ? new string('a', PhotosTable.MostKeptAtCharacters + 1) : keptAt);
        body["content"] = content;

        var answer = await photos.AddAsync(body, CancellationToken.None);

        Assert.False(answer!["added"]!.GetValue<bool>(), equivalenceClass);
        Assert.Empty(store.Files);
        Assert.Empty(sent);
    }

    // Naming a picture eve already keeps as one on Hearth would lose eve's copy, so it is refused, even before its row can be read.
    [Theory]
    [InlineData(null, false, "its row not yet readable")]
    [InlineData("Azure", false, "kept in Azure")]
    [InlineData("Deleted", true, "deleted, then found on Hearth again")]
    public async Task AKeptPictureIsNotLostToAPathOnHearth(string? latest, bool taken, string equivalenceClass)
    {
        var (photos, store, sent, _) = Eve(() => latest is null ? null : PhotosTable.Row(Words() with { StoredIn = latest }, [0.5]));
        var azure = Piece(Drawn, 1, 1, Fingerprint(Drawn));
        azure["description"] = "Two dogs";
        await photos.AddAsync(azure, CancellationToken.None);
        sent.Clear();

        var answer = await photos.AddAsync(OnHearth("beach.jpg"), CancellationToken.None);

        Assert.True(taken == answer!["added"]!.GetValue<bool>(), $"{equivalenceClass}: {answer.ToJsonString()}");
        Assert.Equal(taken ? 1 : 0, sent.Count);
        Assert.Equal(2, store.Files.Count);
    }

    // A deleted photo is gone by its latest row: left out after the latest is taken, so a later row brings it back, and get_photo says it went.
    [Fact]
    public async Task ADeletedPhotoIsNeitherFoundNorGivenUntilALaterRow()
    {
        var latest = Words() with { StoredIn = PhotosTable.DeletedStore };
        var (photos, _, _, queries) = Eve(() => PhotosTable.Row(latest, [0.5]));
        var ask = new JsonObject { ["userId"] = "person-1", ["photoId"] = "photo-1" };

        var gone = await photos.GetAsync((JsonObject)ask.DeepClone(), CancellationToken.None);
        await photos.FindAsync(new JsonObject { ["userId"] = "person-1" }, CancellationToken.None);
        await photos.FindAsync(new JsonObject { ["userId"] = "person-1", ["search"] = "dogs" }, CancellationToken.None);

        Assert.Equal("Biscuit and Waffle - Test Beach was deleted.", gone!["message"]!.ToString());
        foreach (string query in new[] { queries[^2], queries[^1], PhotosTable.DrawnQuery("person-1") })
            Assert.True(query.IndexOf("StoredIn != \"Deleted\"", StringComparison.Ordinal) > query.IndexOf("arg_max(SavedAt", StringComparison.Ordinal), query);
        latest = Words() with { StoredIn = PhotosTable.HearthStore, StoredAt = "beach.jpg" };
        Assert.Equal("beach.jpg", (await photos.GetAsync(ask, CancellationToken.None))!["keptAt"]!.ToString());
    }

    // A portrait is its own person's alone, stands on the node named whatever case it was said in, and comes off when no picture is sent.
    [Fact]
    public async Task APortraitIsPutOnItsPersonsNodeAndTakenOff()
    {
        var (photos, _, _, _) = Eve();
        Task<JsonNode?> Set(string person, string? content) => photos.SetPortraitAsync(new JsonObject { ["userId"] = person, ["node"] = "../Biscuit", ["content"] = content }, CancellationToken.None);

        Assert.True((await Set("person-1", Convert.ToBase64String(Drawn)))!["set"]!.GetValue<bool>());

        Assert.Equal("data:image/jpeg;base64," + Convert.ToBase64String(Drawn), Assert.Single(await photos.ReadPortraitsAsync("person-1", CancellationToken.None), pair => pair.Key == "../biscuit").Value);
        Assert.Empty(await photos.ReadPortraitsAsync("person-10", CancellationToken.None));
        Assert.True((await Set("person-1", null))!["set"]!.GetValue<bool>());
        Assert.Empty(await photos.ReadPortraitsAsync("person-1", CancellationToken.None));
    }

    // What could not be drawn on the graph, or would weigh it down, is refused and nothing is kept.
    [Theory]
    [InlineData("", 0, "node is a word")]                    // no node named
    [InlineData("biscuit", 70, "at most 64 KB")]             // a whole photo rather than a face cut from one
    [InlineData("biscuit", 1, "is a JPEG")]                  // not a picture
    public async Task APortraitThatCannotBeDrawnIsRefused(string node, int kilobytes, string reason)
    {
        var (photos, store, _, _) = Eve();
        byte[] content = kilobytes == 0 ? Drawn : new byte[kilobytes * 1024];

        var answer = await photos.SetPortraitAsync(new JsonObject { ["userId"] = "person-1", ["node"] = node, ["content"] = Convert.ToBase64String(content) }, CancellationToken.None);

        Assert.False(answer!["set"]!.GetValue<bool>());
        Assert.Contains(reason, answer["message"]!.ToString());
        Assert.Empty(store.Files);
    }

    // The row a photo sends is typed by name from the hub, so a column it names otherwise would land empty.
    [Fact]
    public void APhotosRowHasTheColumnsPhotosDeclares()
        => Assert.Equal(GraphSchemaScript.DeclaredTableColumns(EveTables.Photos).Select(column => column.Split(':')[0].Trim()), PhotosTable.Row(Words(), [0.5]).Select(pair => pair.Key));

    // What would add a wrong or unfindable photo is refused, and nothing is kept or sent.
    [Theory]
    [InlineData("""{"fingerprint":"abc"}""", "SHA-256", "a fingerprint that is not one")]
    [InlineData("""{"fingerprint":"0000000000000000000000000000000000000000000000000000000000000000"}""", "do not make the picture", "a picture that is not the one named")]
    [InlineData("""{"description":""}""", "needs a description", "no words to find it by")]
    [InlineData("""{"taken":"last summer"}""", "taken is as much", "a date that is not one")]
    [InlineData("""{"taken":"2026-13"}""", "taken is as much", "a month there is not")]
    [InlineData("""{"takenSureness":"Maybe"}""", "takenSureness is one of", "a sureness outside the two")]
    [InlineData("""{"piece":2,"pieces":2}""", "piece 1 of 2 has not arrived", "the last piece before the first")]
    [InlineData("""{"content":"!"}""", "Base64", "content that is not Base64")]
    [InlineData("""{"userId":"../other"}""", "no person", "a person's id that names another folder")]
    public async Task APhotoThatCannotBeKeptWellIsRefused(string change, string reason, string equivalenceClass)
    {
        var (photos, store, sent, _) = Eve();
        var body = Piece(Drawn, 1, 1, Fingerprint(Drawn));
        body["description"] = "Two dogs";
        foreach (var (name, value) in JsonNode.Parse(change)!.AsObject())
            body[name] = value?.DeepClone();

        var answer = await photos.AddAsync(body, CancellationToken.None);

        Assert.False(answer!["added"]!.GetValue<bool>());
        Assert.True(answer["message"]!.ToString().Contains(reason, StringComparison.Ordinal), $"{equivalenceClass}: {answer["message"]}");
        Assert.Empty(store.Files);
        Assert.Empty(sent);
    }

    // The words are in the standard's own fields, the picture itself is untouched, and writing again replaces them rather than doubling them.
    [Fact]
    public void APhotosWordsAreWrittenInsideItAndThePictureIsUntouched()
    {
        byte[] once = PhotoMetadata.Write(Drawn, Words(place: "Old Beach", taken: "2025"));
        byte[] twice = PhotoMetadata.Write(once, Words());

        var packet = XDocument.Parse(PhotoMetadata.Read(twice)[(PhotoMetadata.Read(twice).IndexOf("?>", StringComparison.Ordinal) + 2)..]);
        string[] Field(string name) => packet.Descendants().Where(element => element.Name.LocalName == name).Select(element => element.Value).ToArray();
        Assert.Equal(new[] { "Alex Example" }, Field("PersonInImage"));
        Assert.Equal(new[] { "BiscuitWaffle" }, Field("subject"));
        Assert.Equal(new[] { "Test Beach" }, Field("Location"));
        Assert.Equal(new[] { "2026-12" }, Field("DateCreated"));
        Assert.Equal(new[] { "Two dogs & a <ball>" }, Field("description"));

        int scan = Drawn.AsSpan().IndexOf(new byte[] { 0xFF, 0xDA });
        Assert.True(twice.AsSpan().EndsWith(Drawn.AsSpan(scan)));
        Assert.Equal("2026-12-20T14:30:05", PhotoMetadata.CameraTaken(twice)); // what the camera wrote stays
        Assert.Equal(twice.Length, PhotoMetadata.Write(twice, Words()).Length);
        Assert.DoesNotContain("Location", PhotoMetadata.Read(PhotoMetadata.Write(Drawn, Words(place: "")))); // an unknown is left out
    }

    // A file that is not a whole JPEG is known before anything is written into it.
    [Theory]
    [InlineData(0, "nothing")]
    [InlineData(1, "a cut-off header")]
    [InlineData(2, "another kind of file")]
    public void OnlyAWholeJpegIsOne(int kind, string equivalenceClass)
        => Assert.False(PhotoMetadata.IsJpeg(kind == 0 ? [] : kind == 1 ? Drawn[..40] : [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]), equivalenceClass);
}
