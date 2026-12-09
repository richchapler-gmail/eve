namespace maas.Data;

// What a keyword match looks like, defined once on this side of the wire so the page builds fill and legend from the same value.
// A match is drawn red and a little larger so the node the keyword named stands out, and red is outside the author palette.
public static class GraphMatchHighlight
{
    // Deliberately outside GraphAuthorPalette.Swatches, and asserted to differ from all four so red never collides with a bucket.
    public const string Color = "#FF3B30";

    // A radius multiple rather than a volume one, because a radius is what a reader perceives as size; the page cubes it for force-graph.
    // One and a half, because the red already marks the match and a larger multiple buries a busy node's neighbours and edge labels.
    public const double RadiusMultiple = 1.5;
}
