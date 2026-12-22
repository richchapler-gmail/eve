using System.Globalization;

namespace maas.Data;

// What recall ranks with: the settings' lets, the names its rows carry, and fnPack's name, kept only so Deploy can drop the KQL function
// RankTurns replaced. eve-documentation/DECISIONS.md#decision-enrich-calls-fnpack
public static class PackFunction
{
    public const string Name = "fnPack";

    // How many of the closest come back beyond the packed ones, so a test can see the turn that just missed.
    public const int MeaningShown = 50;

    // A setting passed below zero is the value saved on Packing, read from Heuristics, as a run that names none recalls with.
    public const double ConfigureValue = -1;

    // The rows that carry each of the prompt's nouns and its vector, ahead of the turns, so a page can show what embed_text embedded.
    public const string NounOutcome = "noun";

    private static string Number(double value) => value.ToString("0.0###", CultureInfo.InvariantCulture);

    // The bar, the cap, Eve's weight, the count of turns before, the rarity bar and the pack deviations, each the call's own or Packing's when below zero, as enrich_prompt reads
    // them before ranking.
    public static string SettingsKql => string.Join("\n",
        $"let SimilarityBar = iff(similarity >= 0.0, similarity, coalesce({RecallSetting.LiveThresholdKql(RecallSimilarity.HeuristicId)}, {Number(RecallSimilarity.Default)}));",
        $"let PackedTurnCap = max_of(1, iff(packedTurns > 0, packedTurns, toint(round(coalesce({RecallSetting.LiveThresholdKql(RecallPackedTurns.HeuristicId)}, {Number(RecallPackedTurns.Default)})))));",
        $"let EveWeighting = iff(eveWeight >= 0.0, eveWeight, coalesce({RecallSetting.LiveThresholdKql(RecallEveWeight.HeuristicId)}, {Number(RecallEveWeight.Default)}));",
        $"let TurnsBefore = iff(turnsBefore >= 0, turnsBefore, {RecallPrecedingTurns.LiveValueKql});",
        $"let RarityBar = iff(rarityBar >= 0.0, rarityBar, coalesce({RecallSetting.LiveThresholdKql(RecallRankSetting.RarityBar.HeuristicId)}, {Number(RecallRankSetting.RarityBar.Default)}));",
        $"let PackDeviations = iff(packDeviations >= 0.0, packDeviations, coalesce({RecallSetting.LiveThresholdKql(RecallRankSetting.PackDeviations.HeuristicId)}, {Number(RecallRankSetting.PackDeviations.Default)}));");

    // The pair a place inside the prompt's place is found by, "Location>Within".
    public const string WithinMatch = "Within";

    // The pair a whole text is found by, "Noun>Sentence", which RankTurns names a turn's Sentence score from.
    public const string SentenceMatch = "Sentence";
}
