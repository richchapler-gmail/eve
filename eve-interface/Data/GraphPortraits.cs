using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace maas.Data;

// The picture a person chose for a node of their graph: a small square cut from one of their photos by their own press, never by eve from a face,
// kept beside the photos in the same private store, one a node. decision-a-portrait-is-chosen-by-its-person
public static class GraphPortraits
{
    public const string SetFunctionName = "set_portrait";

    // A 160 pixel JPEG is about 10 KB; every portrait is sent with the graph, so one is held to a size that keeps it light.
    public const int MostBytes = 64 * 1024;
    public const int MostNodeCharacters = 60;

    private const string Folder = "portraits/";

    public static string FolderOf(string userId) => $"{Folder}{userId}/";

    // The node is written in hexadecimal, so no name can be a path.
    public static string PathOf(string userId, string node) => FolderOf(userId) + Convert.ToHexString(Encoding.UTF8.GetBytes(Node(node))) + ".jpg";

    // Nodes keeps its words lowercased.
    public static string Node(string? node) => (node ?? string.Empty).Trim().ToLowerInvariant();

    public static string NodeOf(string path) => Encoding.UTF8.GetString(Convert.FromHexString(Path.GetFileNameWithoutExtension(path)));

    // Why a picture cannot be a node's, or nothing when it can.
    public static string? Refusal(string node, byte[] picture)
        => Node(node).Length is 0 or > MostNodeCharacters ? $"Not set: node is a word on the graph, at most {MostNodeCharacters} characters."
            : picture.Length > MostBytes ? $"Not set: a portrait is at most {MostBytes / 1024} KB."
            : !PhotoMetadata.IsJpeg(picture) ? "Not set: a portrait is a JPEG."
            : null;

    // A picture chosen for a plural is its singular's once the two are one node, unless the singular has its own.
    public static IReadOnlyDictionary<string, string>? Under(IReadOnlyDictionary<string, string> joined, IReadOnlyDictionary<string, string>? pictures)
        => pictures?.GroupBy(picture => joined.GetValueOrDefault(picture.Key, picture.Key), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(picture => picture.Key == group.Key).First().Value, StringComparer.Ordinal);

    // As the graph's page draws them, each under its node.
    public static IReadOnlyDictionary<string, string> Pictures(IEnumerable<(string Node, byte[] Picture)> portraits)
        => portraits.ToDictionary(portrait => portrait.Node, portrait => "data:image/jpeg;base64," + Convert.ToBase64String(portrait.Picture), StringComparer.Ordinal);
}
