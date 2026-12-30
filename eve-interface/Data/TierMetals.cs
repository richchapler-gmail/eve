using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// A tier's metal: its colour, the ink of words on it, and the lighter and darker shades a finish is drawn with, all made from the one colour.
public sealed record TierMetal(string Tier, string Colour, string Ink)
{
    public string Light => Mixed(255, 0.62);
    public string Dark => Mixed(0, 0.52);

    private string Mixed(int toward, double share)
        => "#" + string.Concat(Enumerable.Range(0, 3).Select(at => int.Parse(Colour.AsSpan(1 + at * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture))
            .Select(part => ((int)Math.Round(part + (toward - part) * share)).ToString("x2", CultureInfo.InvariantCulture)));
}

// The three tiers of memory in the metals they are named for, one definition for the page's pills and the graph's nodes and badges alike.
public static class TierMetals
{
    public static TierMetal Bronze { get; } = new(ChunkTiers.Bronze, "#9c5f26", "#ffffff");
    public static TierMetal Silver { get; } = new(ChunkTiers.Silver, "#c0c0c0", "#0f1720");
    public static TierMetal Gold { get; } = new(ChunkTiers.Gold, "#d4af37", "#0f1720");

    // From the first a word is made to the last.
    public static IReadOnlyList<TierMetal> All { get; } = [Bronze, Silver, Gold];

    public static string Css => $"--bronze: {Bronze.Colour}; --bronze-ink: {Bronze.Ink}; --silver: {Silver.Colour}; --gold: {Gold.Colour}; --metal-ink: {Silver.Ink};";
}
