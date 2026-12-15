using System;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// A run's own recall settings, carried from its evaluation to Enrich; each one absent is the value saved on Packing, and that one
// absent is the setting's Default, written once on its own class.
public sealed record RecallOverrides(double? Similarity = null, int? PackedTurns = null, double? EveWeight = null, int? TurnsBefore = null)
{
    public const double LeastSimilarity = 0;
    public const double MostSimilarity = 1;
    public const int LeastPackedTurns = 1;
    public const int MostPackedTurns = 25;

    public bool IsEmpty => Similarity is null && PackedTurns is null && EveWeight is null && TurnsBefore is null;

    // What a run's line says it recalled with: each setting it names, then the rest as Packing's; empty when it names none.
    public string Words()
    {
        var culture = CultureInfo.InvariantCulture;
        var named = new[]
        {
            Similarity is { } bar ? $"Similarity {bar.ToString("0.###", culture)}" : null,
            PackedTurns is { } cap ? $"Packed Turns {cap.ToString(culture)}" : null,
            EveWeight is { } weight ? $"eve Weight {weight.ToString("0.###", culture)}" : null,
            TurnsBefore is { } before ? $"Turns Before {before.ToString(culture)}" : null,
        };
        var set = named.OfType<string>().ToArray();
        if (set.Length == 0)
            return string.Empty;
        return "Recall: " + string.Join(", ", set) + (set.Length < named.Length ? ", the rest from Packing" : string.Empty);
    }
}
