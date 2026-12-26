using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// A person's photos on their graph: each a node of its own, joined to who is in it and where, by the node already drawn for a name where there is one.
public static class GraphPhotos
{
    public const string Shows = "shows";
    public const string TakenAt = "taken at";

    // The graph with its photos; with none it is the graph as it was read.
    public static GraphSnapshot Add(GraphSnapshot snapshot, IReadOnlyList<Photo> photos, long held, string? personName, IReadOnlyDictionary<string, string> joined)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(photos);
        ArgumentNullException.ThrowIfNull(joined);
        if (photos.Count == 0 || snapshot.State is not (GraphSnapshotState.Ready or GraphSnapshotState.Empty))
            return snapshot;

        var nodes = snapshot.Nodes.ToList();
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
            ids.TryAdd(node.Id, node.Id);
        var edges = new Dictionary<string, GraphSnapshotEdge>(StringComparer.Ordinal);
        string full = (personName ?? string.Empty).Trim();
        string? you = snapshot.Kinds?.FirstOrDefault(pair => pair.Value == GraphKinds.You).Key;

        // The node a written name is drawn as, made where there is none. The person's full name is their own node, which may wear only its first word.
        string Node(Photo photo, string written, string kind, bool person)
        {
            string key = written.Trim().ToLowerInvariant();
            key = joined.GetValueOrDefault(key, key);
            if (ids.TryGetValue(key, out string? id))
                return id;
            if (person && you is not null && string.Equals(written.Trim(), full, StringComparison.OrdinalIgnoreCase) && ids.TryGetValue(you, out id))
                return id;
            nodes.Add(new GraphSnapshotNode(key, key, "name", key, string.Empty, 0, 0, photo.SavedAt, photo.SavedAt,
                new Dictionary<string, string>(), new GraphRowAuthorship(GraphNodeAuthors.User)) { Kind = kind });
            return ids[key] = key;
        }

        void Link(Photo photo, string target, string words)
        {
            string id = GraphTrailIdentity.ForPair(photo.PhotoId, target);
            edges.TryAdd(id, new GraphSnapshotEdge(id, photo.PhotoId, target, words, string.Empty, 0, 1, photo.SavedAt,
                new Dictionary<string, string>(), new GraphRowAuthorship(GraphNodeAuthors.User), 1));
        }

        foreach (var photo in photos)
        {
            nodes.Add(new GraphSnapshotNode(photo.PhotoId, photo.Name, "photo", string.Empty, string.Empty, 0, 0, photo.SavedAt, photo.SavedAt,
                Attributes(photo), new GraphRowAuthorship(GraphNodeAuthors.User))
            {
                Kind = GraphKinds.Photo,
                SearchText = string.Join("\n", [photo.Description, .. photo.People, .. photo.Pets, photo.Place, PhotosTable.When(photo)])
            });
            foreach (string name in photo.People)
                Link(photo, Node(photo, name, GraphKinds.PhotoName, person: true), Shows);
            foreach (string name in photo.Pets)
                Link(photo, Node(photo, name, GraphKinds.PhotoName, person: false), Shows);
            if (photo.Place.Length > 0)
                Link(photo, Node(photo, photo.Place, GraphKinds.PhotoLocation, person: false), TakenAt);
        }

        return snapshot with
        {
            State = GraphSnapshotState.Ready,
            Nodes = nodes,
            Edges = [.. snapshot.Edges, .. edges.Values],
            NodeOnlyMode = true,
            TrailMode = true,
            Relationships = snapshot.Relationships + edges.Count,
            PhotosDrawn = photos.Count,
            PhotosHeld = held
        };
    }

    // What is known of a photo, in plain words, as its hover and its side panel give it.
    private static Dictionary<string, string> Attributes(Photo photo)
        => new (string Label, string Text)[]
        {
            ("Description", photo.Description),
            ("Who", PhotosTable.Joined([.. photo.People, .. photo.Pets])),
            ("Place", photo.Place),
            ("Taken", PhotosTable.When(photo)),
            ("Kept", photo.StoredIn == PhotosTable.HearthStore ? $"on Hearth, at {photo.StoredAt}"
                : photo.StoredIn == PhotosTable.AzureStore ? "in Azure, shown on the Photos page" : $"in {photo.StoredIn}")
        }.Where(each => each.Text.Length > 0).ToDictionary(each => each.Label, each => each.Text);

    // The photos a node is in, as rows under its details.
    public static IReadOnlyList<GraphNodeDetailRow> Showing(GraphSnapshot snapshot, string node)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var photos = snapshot.Nodes.Where(each => each.Kind == GraphKinds.Photo).ToDictionary(each => each.Id, each => each.Label, StringComparer.Ordinal);
        var rows = snapshot.Edges.Where(edge => edge.TargetNodeId == node && photos.ContainsKey(edge.SourceNodeId))
            .Select(edge => new GraphNodeDetailRow(edge.EdgeType == TakenAt ? "Taken here" : "In", photos[edge.SourceNodeId])).ToList();
        return rows.Count == 0 ? rows : [new(null, "Photos"), .. rows];
    }

    // What the side bar says of a pressed node or line that a photo made, or nothing for one a conversation made.
    public static GraphNodeDetail? Detail(GraphSnapshot snapshot, string node, string edge)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (node.Length > 0)
        {
            if (snapshot.Nodes.FirstOrDefault(each => each.Id == node) is not { Kind.Length: > 0 } made)
                return null;
            return made.Kind == GraphKinds.Photo
                ? new GraphNodeDetail(made.Label, made.Attributes.Select(pair => new GraphNodeDetailRow(pair.Key, pair.Value)).ToArray())
                : new GraphNodeDetail(made.Label, Showing(snapshot, made.Id));
        }
        if (snapshot.Edges.FirstOrDefault(each => each.Id == edge) is not { } line
            || snapshot.Nodes.FirstOrDefault(each => each.Id == line.SourceNodeId) is not { Kind: GraphKinds.Photo } photo)
            return null;
        return new GraphNodeDetail($"{photo.Label} -> {line.TargetNodeId}", [new("Photo", photo.Label), new(line.EdgeType == TakenAt ? "Taken at" : "Shows", line.TargetNodeId)]);
    }
}
