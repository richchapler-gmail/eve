using System;
using System.Collections.Generic;
using System.IO;

namespace maas.Data;

public static class GraphNodeAuthors
{
    public const string User = "User";
    public const string Eve = "Eve";
    public const string Both = "Both";

    public static readonly IReadOnlyList<GraphNodeAuthorSwatch> Swatches =
    [
        new(User, "#4FC3F7"),
        new(Eve, "#FFB74D"),
        // Green rather than lavender: lavender sat at the same brightness as the User blue and the two read alike once shaded.
        new(Both, "#81C784")
    ];

    public static string Normalize(string author)
    {
        if (string.IsNullOrWhiteSpace(author) || string.Equals(author, User, StringComparison.OrdinalIgnoreCase))
            return User;

        if (string.Equals(author, Eve, StringComparison.OrdinalIgnoreCase))
            return Eve;

        if (string.Equals(author, Both, StringComparison.OrdinalIgnoreCase))
            return Both;

        throw new InvalidDataException($"The Graph nodes query returned an unknown author group: {author}");
    }

    public static string BucketFor(string author) => Normalize(author).ToLowerInvariant();
}

public sealed record GraphNodeAuthorSwatch(string Author, string Color);
