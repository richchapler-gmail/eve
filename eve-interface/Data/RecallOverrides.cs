using System;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// A run's own recall settings, carried from its evaluation to Enrich; each one absent is the value saved on Enrich Settings, and that one
// absent is the setting's Default, written once on its own class.
public sealed record RecallOverrides(double? Similarity = null, int? PackedTurns = null, double? EveWeight = null, int? TurnsBefore = null)
{
    public const double LeastSimilarity = 0;
    public const double MostSimilarity = 1;
    public const int LeastPackedTurns = 1;
    public const int MostPackedTurns = 25;

    public bool IsEmpty => Similarity is null && PackedTurns is null && EveWeight is null && TurnsBefore is null;

    // What a run's line says it recalled with: each setting it names, then the rest as Enrich Settings'; empty when it names none.
    public string Words()
    {
        var culture = CultureInfo.InvariantCulture;
        var named = new[]
        {
            Similarity is { } bar ? $"Similarity {bar.ToString("0.###", culture)}" : null,
            PackedTurns is { } cap ? $"Packed Turns {cap.ToString(culture)}" : null,
            EveWeight is { } weight ? $"MaaS Weight {weight.ToString("0.###", culture)}" : null,
            TurnsBefore is { } before ? $"Turns Before {before.ToString(culture)}" : null,
        };
        var set = named.OfType<string>().ToArray();
        if (set.Length == 0)
            return string.Empty;
        return "Recall: " + string.Join(", ", set) + (set.Length < named.Length ? ", the rest from Enrich Settings" : string.Empty);
    }

    // A box left blank is the value saved on Enrich Settings; anything else must be a number in range, or the reason it is not.
    public static string? ReadSimilarity(string? typed, out double? similarity)
    {
        similarity = null;
        string text = (typed ?? string.Empty).Trim();
        if (text.Length == 0)
            return null;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || value < LeastSimilarity || value > MostSimilarity)
            return $"Similarity \"{text}\" is not a number from {LeastSimilarity} to {MostSimilarity}; leave it blank for Enrich Settings'.";
        similarity = value;
        return null;
    }

    public static string? ReadPackedTurns(string? typed, out int? packedTurns)
    {
        packedTurns = null;
        string text = (typed ?? string.Empty).Trim();
        if (text.Length == 0)
            return null;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < LeastPackedTurns || value > MostPackedTurns)
            return $"Packed \"{text}\" is not a whole number from {LeastPackedTurns} to {MostPackedTurns}; leave it blank for Enrich Settings'.";
        packedTurns = value;
        return null;
    }

    public static string? ReadEveWeight(string? typed, out double? eveWeight)
    {
        eveWeight = null;
        string text = (typed ?? string.Empty).Trim();
        if (text.Length == 0)
            return null;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || value < RecallEveWeight.Least || value > RecallEveWeight.Most)
            return $"MaaS Weight \"{text}\" is not a number from {RecallEveWeight.Least} to {RecallEveWeight.Most}; leave it blank for Enrich Settings'.";
        eveWeight = value;
        return null;
    }

    public static string? ReadTurnsBefore(string? typed, out int? turnsBefore)
    {
        turnsBefore = null;
        string text = (typed ?? string.Empty).Trim();
        if (text.Length == 0)
            return null;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < RecallPrecedingTurns.Least || value > RecallPrecedingTurns.Most)
            return $"Turns Before \"{text}\" is not a whole number from {RecallPrecedingTurns.Least} to {RecallPrecedingTurns.Most}; leave it blank for Enrich Settings'.";
        turnsBefore = value;
        return null;
    }
}
