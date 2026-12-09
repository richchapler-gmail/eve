using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// Who established a row, as a colour and a word, defined once and sent with the snapshot so the page builds legend and fill from the same mapping.
// Buckets rather than the raw column, backfill is its own bucket, and unknown is never drawn as the user: eve-documentation/DECISIONS.md#decision-authorship-is-projected-on-read.
public static class GraphAuthorPalette
{
    public const string UserBucket = "user";
    public const string AssistantBucket = "assistant";
    public const string BackfillBucket = "backfill";
    public const string UnknownBucket = "unknown";
    private const string BackfillOrigin = "backfill";
    private const string AssistantAuthor = "assistant";

    // Order is the definition: backfill is tested before author, because a backfilled row also reads Author=user.
    public static string BucketFor(string author, string origin)
    {
        if (string.Equals(origin, BackfillOrigin, StringComparison.OrdinalIgnoreCase))
            return BackfillBucket;

        if (string.Equals(author, AssistantAuthor, StringComparison.OrdinalIgnoreCase))
            return AssistantBucket;

        return string.IsNullOrWhiteSpace(author) ? UnknownBucket : UserBucket;
    }

    // The legend says what the colour means rather than what the column is called.
    public static readonly IReadOnlyList<GraphAuthorSwatch> Swatches =
    [
        new(UserBucket, "#4FC3F7", "the person said it"),
        new(AssistantBucket, "#FFB74D", "MaaS supplied it"),
        new(BackfillBucket, "#8E9BAA", "assumed, never witnessed"),
        new(UnknownBucket, "#B04A5A", "no author recorded")
    ];

    public static string ColorFor(string bucket) =>
        Swatches.FirstOrDefault(swatch => string.Equals(swatch.Bucket, bucket, StringComparison.OrdinalIgnoreCase))?.Color
        ?? Swatches[^1].Color;
}

public sealed record GraphAuthorSwatch(string Bucket, string Color, string Meaning);
