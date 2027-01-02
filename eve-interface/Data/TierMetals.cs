using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// A tier's metal in its pastel: its colour, and one dark shade of it for its edge and its icon. Words on every one of them are near black.
public sealed record TierMetal(string Tier, string Colour, string Edge);

// The tiers of memory in the metals they are named for, one definition for the page's boxes and pills and the graph's nodes and badges alike.
public static class TierMetals
{
    public const string Ink = "#0f1720";

    public static TierMetal Tin { get; } = new("Tin", "#cfdce6", "#5f7f96");
    public static TierMetal Bronze { get; } = new(ChunkTiers.Bronze, "#e9c7a6", "#855120");
    public static TierMetal Silver { get; } = new(ChunkTiers.Silver, "#d9dadc", "#6e6e6e");
    public static TierMetal Gold { get; } = new(ChunkTiers.Gold, "#f1de94", "#8a7224");

    // The tiers a thing is kept in, from the first a word is made to the last; Tin keeps nothing, so it is on no graph.
    public static IReadOnlyList<TierMetal> All { get; } = [Bronze, Silver, Gold];

    public static string Css { get; } = string.Concat(All.Prepend(Tin).Select(metal => $"--{metal.Tier.ToLowerInvariant()}: {metal.Colour}; --{metal.Tier.ToLowerInvariant()}-edge: {metal.Edge}; ")) + $"--metal-ink: {Ink};";
}
